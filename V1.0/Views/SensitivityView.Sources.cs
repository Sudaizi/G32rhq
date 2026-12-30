using Microsoft.Win32;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace FusionDesk.Views;

public partial class SensitivityView : IDisposable
{
    internal GameSettingsLocator Locator { get; set; } = null!;
    internal event Action? DisplayChanged;
    internal event Action<string>? CopyStatus;
    private GameSettingsSearch sources = new([], new(), 0, 0);
    private readonly DispatcherTimer watcher = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DispatcherTimer changeDelay = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private FileSystemWatcher? notifications;
    private int interval = 5;
    private GameSettingsFile? active;
    private bool listing, polling, interrupted, disposed;
    private int revision;
    internal bool ReadingFiles => !FindIni.IsEnabled;

    internal void ConfigureCopies(GameSettingsLocator locator, int seconds)
    {
        revision++;
        Busy(false);
        Locator = locator;
        interval = seconds;
        UpdateWatcher();
        if (data != null) RefreshSource();
    }

    private void UpdateWatcher()
    {
        watcher.Stop();
        changeDelay.Stop();
        notifications?.Dispose();
        notifications = null;
        if (disposed || interval <= 0 || active == null) return;
        watcher.Interval = TimeSpan.FromSeconds(interval);
        watcher.Start();
        try
        {
            var folder = Path.GetDirectoryName(active.FullPath)!;
            notifications = new FileSystemWatcher(folder,GameSettingsLocator.FileName)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite
            };
            notifications.Changed += FileChanged;
            notifications.Created += FileChanged;
            notifications.Deleted += FileChanged;
            notifications.Renamed += FileChanged;
            notifications.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (GameSettingsLocator.FileError(ex))
        {
            notifications?.Dispose();
            notifications = null; // 目录不可监听时仍按设定间隔检查。
        }
    }

    private void FileChanged(object sender,FileSystemEventArgs args)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (disposed || notifications != sender) return;
            changeDelay.Stop();
            changeDelay.Start();
        }));
    }

    private async void FindAgain(object sender, RoutedEventArgs e) => await FindFilesAsync();

    private void Busy(bool busy)
    {
        FindIni.IsEnabled = IniFiles.IsEnabled = FollowIni.IsEnabled = !busy;
        if (!busy) ManualIni.IsEnabled = true;
    }

    internal async Task FindFilesAsync()
    {
        if (ReadingFiles || disposed) return;
        int request = ++revision, before = editVersion;
        Busy(true);
        FileStatus.Text = "正在查找…";
        try
        {
            var found = await Task.Run(Locator.Find);
            if (request != revision) return;
            sources = found;
            var selected = found.Preferred;
            ListFiles(selected);
            // 搜索期间用户已改过参数时，不能拿后台结果覆盖手填值。
            bool follow = selected != null && !found.Choice.ManualSensitivityMode && before == editVersion && !HasInvalidInput;
            SetActive(follow ? selected : null);
            if (follow && selected is { FromDialog: false } &&
                !selected.Account.Equals(found.Choice.LastAccountFolder, StringComparison.OrdinalIgnoreCase))
                Remember(found.Choice with { LastAccountFolder = selected.Account });
        }
        catch (Exception e) when (GameSettingsLocator.FileError(e))
        {
            if (request != revision) return;
            Message?.Invoke("查找失败，请手动选择游戏配置文件。");
            RefreshSource();
        }
        finally { if (request == revision) Busy(false); }
    }

    private void ListFiles(GameSettingsFile? selected)
    {
        listing = true;
        IniFiles.ItemsSource = sources.Files;
        IniFiles.SelectedItem = selected;
        listing = false;
        bool hasFiles = selected != null;
        NoFiles.Visibility = hasFiles ? Visibility.Collapsed : Visibility.Visible;
        IniFiles.Visibility = FollowIni.Visibility = FilePreview.Visibility = hasFiles ? Visibility.Visible : Visibility.Collapsed;
        NoFiles.Text = sources.Offline > 0 ? "请先把云端配置下载到本机，再重新查找。也可以手动选择文件。"
            : sources.Unreadable > 0 ? "文件正在使用、格式异常或无法访问。请稍后重新查找，或手动选择文件。"
            : "请手动选择 GameSettings.ini，或保存游戏设置后重新查找。";
    }

    private void RefreshSource()
    {
        bool linked = active != null;
        FollowIni.IsChecked = linked;
        OpenDirectory.Visibility = linked ? Visibility.Visible : Visibility.Collapsed;
        ResetDefaults.Visibility = linked ? Visibility.Collapsed : Visibility.Visible;
        ResetDefaults.IsEnabled = Specific.IsEnabled = !linked;
        Yaw.IsReadOnly = Pitch.IsReadOnly = Fov.IsReadOnly = Unit.IsReadOnly = linked;
        Global.IsReadOnly = Ads1.IsReadOnly = Ads25.IsReadOnly = Ads35.IsReadOnly = linked;
        Dpi.IsReadOnly = active?.Values.Dpi != null;
        int count = sources.Files.Length;
        FileStatus.Text = interrupted ? "同步暂停 · 重试中" : count == 0 ? "未找到可用配置"
            : (linked ? "已同步" : "手动输入") + $" · 共 {count} 份";
        FileStatus.Foreground = (Brush)FindResource(interrupted ? "Amber" : linked ? "Mint" : "Soft");
        FileStatus.ToolTip = $"可用 {count} 份，云端离线 {sources.Offline} 份，无法读取 {sources.Unreadable} 份。\n优先使用上次手选的文件，其次是上次选择的账号。";
        FollowIni.Content = interval == 0 ? "使用副本" : "实时同步";
        SourceHint.Text = interrupted ? "无法更新副本，保留上次有效参数。文件恢复后会自动重试。"
            : linked && interval == 0 ? "使用启动时的副本。需要更新时点击重新查找。"
            : linked ? $"只解析本地副本，每 {interval} 秒检查更新。关闭同步可手动输入。"
            : "所有干员共用这组参数。可自动读取游戏配置，也可手动输入。";
        SourceHint.ToolTip = Locator.Cache.FilePath;
        CopyStatus?.Invoke(interrupted ? "更新失败，保留上次有效副本" :
            active != null ? $"副本已就绪    ·    SHA-256   {active.Sha256[..12]}…" :
            sources.Unreadable > 0 && count == 0 ? "无法更新，请检查源文件和副本目录权限" :
            count == 0 ? "未找到游戏配置" : "正在使用手填参数");
        if (IniFiles.SelectedItem is not GameSettingsFile selected) return;
        var v = selected.Values;
        static string Number(double? n) => n?.ToString("0.###", Invariant) ?? "—";
        FileBasics.Text = $"水平 {Number(v.Yaw)}    垂直 {Number(v.Pitch)}    FOV {Number(v.Fov)}";
        FileZoom.Text = (v.Specific ?? data.Sensitivity.Specific)
            ? $"1.0×  {Number(v.Ads1)}     2.5×  {Number(v.Ads25)}     3.5×  {Number(v.Ads35)}"
            : $"统一开镜  {Number(v.GlobalAds)}";
        FilePreview.ToolTip = $"{FileBasics.Text}\n{FileZoom.Text}\n鼠标乘数 {Number(v.Multiplier)}    DPI {Number(v.Dpi)}\n缺失项以 — 表示，沿用手动值。";
        IniFiles.ToolTip = selected.FullPath;
    }

    private void SetActive(GameSettingsFile? file)
    {
        bool sameFile = active?.At(file?.FullPath) == true;
        bool keepDpi = sameFile && !Dpi.IsReadOnly && file?.Values.Dpi == null;
        var old = data.EffectiveSensitivity;
        var oldDisplay = data.GameValues?.Display;
        bool invalid = HasInvalidInput;
        bool changed = active != file;
        active = file;
        interrupted = false;
        data.GameValues = file?.Values;
        if (!sameFile) UpdateWatcher();
        if (changed) Populate(keepDpi);
        else RefreshSource();
        if (oldDisplay != data.GameValues?.Display) DisplayChanged?.Invoke();
        if (old != data.EffectiveSensitivity || invalid != HasInvalidInput) Validated?.Invoke();
    }

    private void Remember(GameSettingsChoice choice)
    {
        sources = sources with { Choice = choice };
        if (!Locator.Remember(choice)) Message?.Invoke("本次设置已生效，文件选择未能保存。");
    }

    private void UseManual()
    {
        revision++;
        Remember(sources.Choice with { ManualSensitivityMode = true });
        SetActive(null);
    }

    private async void PreviewSource(object sender, SelectionChangedEventArgs e)
    {
        if (listing || IniFiles.SelectedItem is not GameSettingsFile file) return;
        if (active == null) RefreshSource();
        else await ReadSourceAsync(file.FullPath, file.FromDialog);
    }

    private async void ChangeFollow(object sender, RoutedEventArgs e)
    {
        if (FollowIni.IsChecked != true) UseManual();
        else if (IniFiles.SelectedItem is GameSettingsFile file)
            await ReadSourceAsync(file.FullPath, file.FromDialog);
    }

    private async void ImportIni(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "选择游戏配置文件", Filter = "游戏配置 (GameSettings.ini)|GameSettings.ini", FileName = GameSettingsLocator.FileName };
        if (IniFiles.SelectedItem is GameSettingsFile selected)
            dialog.InitialDirectory = Path.GetDirectoryName(selected.FullPath);
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await ReadSourceAsync(dialog.FileName, true);
    }

    private void OpenSourceDirectory(object sender, RoutedEventArgs e)
    {
        if (active == null) return;
        try
        {
            string folder = Path.GetDirectoryName(active.FullPath)!;
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException();
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception || GameSettingsLocator.FileError(ex))
        { Message?.Invoke("无法打开所选账号的目录，请重新查找。"); }
    }

    private void ReplaceFile(GameSettingsFile file)
    {
        var files = sources.Files;
        int index = Array.FindIndex(files, f => f.At(file.FullPath));
        if (index < 0) files = [file, ..files];
        else { files = files.ToArray(); files[index] = file; }
        sources = sources with { Files = files };
        ListFiles(file);
        SetActive(file);
    }

    internal async Task ReadSourceAsync(string path, bool manual)
    {
        if (disposed) return;
        int request = ++revision, before = editVersion;
        Busy(true);
        ManualIni.IsEnabled = false;
        try
        {
            var file = await Task.Run(() => Locator.Read(path));
            if (request != revision) return;
            if (editVersion != before)
            {
                Message?.Invoke("读取期间参数已编辑，请重新选择。");
                ListFiles(active ?? sources.Preferred);
                return;
            }
            ReplaceFile(file with { FromDialog = manual });
            Remember(manual
                ? sources.Choice with { LastManualConfigPath = file.FullPath, ManualSensitivityMode = false }
                : new GameSettingsChoice(LastAccountFolder: file.Account));
        }
        catch (Exception ex) when (GameSettingsLocator.FileError(ex))
        {
            if (request != revision) return;
            ListFiles(active ?? sources.Preferred);
            Message?.Invoke("未切换配置  " + ex.Message);
        }
        finally
        {
            if (request == revision) { Busy(false); RefreshSource(); }
        }
    }

    private async void WatchFile(object? sender, EventArgs e)
    {
        changeDelay.Stop();
        await CheckFileAsync();
    }

    internal async Task CheckFileAsync()
    {
        if (interval <= 0 || polling || ReadingFiles || disposed || active is not GameSettingsFile previous) return;
        int request = revision;
        polling = true;
        try
        {
            var file = await Task.Run(() => Locator.Read(previous.FullPath, interrupted ? null : previous));
            if (request != revision) return;
            if (file != previous) ReplaceFile(file with { FromDialog = previous.FromDialog });
            else if (interrupted) { interrupted = false; RefreshSource(); }
        }
        catch (Exception e) when (GameSettingsLocator.FileError(e))
        {
            if (request != revision || interrupted) return;
            // 游戏换文件或云端断开时保留最后一次有效值，禁止悄悄改用其他账号。
            interrupted = true;
            RefreshSource();
        }
        finally { polling = false; }
    }

    private void StopForImport()
    {
        // 显式导入本地 JSON 时，先停止旧账号的联动。
        revision++;
        active = null;
        UpdateWatcher();
        interrupted = false;
        Busy(false);
        Remember(sources.Choice with { ManualSensitivityMode = true });
    }

    public void Dispose()
    {
        disposed = true;
        revision++;
        UpdateWatcher();
        changeDelay.Tick -= WatchFile;
        watcher.Tick -= WatchFile;
    }
}
