using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace FusionDesk;

// 一条通知只保存路径和文件信息。图片在轮到它识别时才解码。
internal sealed record ScreenshotFile(string Root, string FullPath, DateTime Created, DateTime Written, long Size)
{
    private byte[]? digest;

    internal static bool Supported(string path) => Path.GetExtension(path).ToLowerInvariant()
        is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".jxr" or ".wdp" or ".avif";

    internal static ScreenshotFile? Inspect(string root,string path)
    {
        var file = new FileInfo(path);
        if (!Supported(path) || !file.Exists || file.Length is <=0 or >80_000_000 ||
            (file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) return null;
        var folder = file.Directory;
        while (folder != null && !string.Equals(folder.FullName,root,StringComparison.OrdinalIgnoreCase))
        {
            if ((folder.Attributes & FileAttributes.ReparsePoint) != 0) return null;
            folder = folder.Parent;
        }
        if (folder == null) return null;
        return new(root,file.FullName,file.CreationTimeUtc,file.LastWriteTimeUtc,file.Length);
    }

    private bool SameFile() => Inspect(Root,FullPath) is { } f && f.Created == Created && f.Written == Written && f.Size == Size;

    public Bitmap Load()
    {
        using var stream = File.Open(FullPath,FileMode.Open,FileAccess.Read,FileShare.Read);
        if (!SameFile()) throw new IOException("截图仍在保存，已保留原图。");
        digest = SHA256.HashData(stream);
        stream.Position = 0;
        return Frames.FromStream(stream);
    }

    // 仅处理实际解码过的同一份文件。期间被编辑、替换、移动的图片一律保留。
    internal bool RemoveRecognized()
    {
        if (digest == null || !SameFile()) return false;
        using (var current = File.Open(FullPath,FileMode.Open,FileAccess.Read,FileShare.Read))
            if (!SHA256.HashData(current).AsSpan().SequenceEqual(digest)) return false;
        if (!SameFile()) return false;
        File.Delete(FullPath);
        return true;
    }
}

internal sealed class ScreenshotInbox : IDisposable
{
    private readonly FileSystemWatcher watcher;
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly CancellationTokenSource stop = new();
    private readonly Queue<string> pending = new();
    private readonly HashSet<string> queued = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<ScreenshotFile,CancellationToken,Task<bool>> process;
    private readonly Action<string> status;
    private readonly DateTime started;
    private bool draining, disposed;
    public string Folder { get; }
    public bool RemoveRecognized { get; set; }
    public event Action? Interrupted;

    public ScreenshotInbox(string path, bool remove, Func<ScreenshotFile,CancellationToken,Task<bool>> process, Action<string> status)
    {
        Folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!Directory.Exists(Folder) || Folder.Equals(Path.GetPathRoot(Folder),StringComparison.OrdinalIgnoreCase))
            throw new IOException("请选择可用的截图子目录。");
        RemoveRecognized = remove;
        this.process = process;
        this.status = status;
        watcher = new FileSystemWatcher(Folder)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName,
            InternalBufferSize = 32768
        };
        watcher.Created += NewFile;
        watcher.Renamed += NewFile;
        watcher.Error += Failed;
        started = DateTime.UtcNow;
        try { watcher.EnableRaisingEvents = true; }
        catch { watcher.Dispose(); stop.Dispose(); throw; }
    }

    private void NewFile(object sender, FileSystemEventArgs e)
    {
        if (!ScreenshotFile.Supported(e.FullPath) || dispatcher.HasShutdownStarted) return;
        dispatcher.BeginInvoke(new Action(() =>
        {
            if (disposed || !queued.Add(e.FullPath)) return;
            pending.Enqueue(e.FullPath);
            if (!draining) _ = Drain();
        }));
    }

    private void Failed(object sender,ErrorEventArgs e)
    {
        if (!dispatcher.HasShutdownStarted) dispatcher.BeginInvoke(new Action(() =>
        {
            if (disposed) return;
            Interrupted?.Invoke();
            status("目录监听中断，请检查目录后重新开启。");
        }));
    }

    private async Task Drain()
    {
        draining = true;
        var token = stop.Token;
        try
        {
            while (!disposed && pending.TryDequeue(out var path))
            {
                try
                {
                    var file = await Task.Run(() => WaitUntilSaved(path,token),token);
                    if (disposed || file == null) continue;
                    bool remove = RemoveRecognized;
                    bool accepted = await process(file,token);
                    if (disposed) break;
                    if (!accepted) status("未能可靠匹配，原图已保留");
                    else if (!remove || !RemoveRecognized) status("已识别，原图已保留");
                    else
                    {
                        bool deleted = await Task.Run(() => !token.IsCancellationRequested && file.RemoveRecognized(),token);
                        if (!disposed) status(deleted ? "已识别并清理本次截图" : "文件有变化，原图已保留");
                    }
                }
                catch (OperationCanceledException) when (disposed) { break; }
                catch (Exception ex) when (GameSettingsLocator.FileError(ex) || ex is InvalidOperationException)
                {
                    if (!disposed) status("文件占用或格式异常，原图已保留");
                }
                finally { queued.Remove(path); }
            }
        }
        finally
        {
            draining = false;
            if (disposed) stop.Dispose();
        }
    }

    private async Task<ScreenshotFile?> WaitUntilSaved(string path,CancellationToken token)
    {
        ScreenshotFile? prior = null;
        for (int attempt=0;attempt<40;attempt++)
        {
            await Task.Delay(125,token);
            try
            {
                var file = ScreenshotFile.Inspect(Folder,path);
                if (file == null)
                {
                    if (!File.Exists(path)) return null;
                    prior = null;
                    continue;
                }
                // 旧图改名、移动进来不会成为本次新截图。
                if (file.Created < started) return null;
                if (file == prior)
                {
                    using var ready = File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                    return file;
                }
                prior = file;
            }
            catch (IOException) { prior = null; }
        }
        throw new IOException("截图未写完。");
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        watcher.Dispose();
        stop.Cancel();
        pending.Clear();
        if (!draining) stop.Dispose();
    }
}
