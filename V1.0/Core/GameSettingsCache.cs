using System;
using System.IO;
using System.Security.Cryptography;

namespace FusionDesk;

// 只有文件复制操作接触游戏配置的内容。校验和解析都使用本机副本。
internal sealed class GameSettingsCache(string folder)
{
    public const string CacheName = "FusionDesk.GameSettings.cache.ini";
    public string Folder { get; } = Path.GetFullPath(folder);
    public string FilePath => Path.Combine(Folder, CacheName);
    private readonly object copyLock = new();

    // 只有用户更换位置时才测试新目录。失败时继续使用原目录和当前账号。
    public void CheckDestination()
    {
        Directory.CreateDirectory(Folder);
        if (Directory.Exists(FilePath) || File.Exists(FilePath) &&
            (File.GetAttributes(FilePath) & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("目标副本不可替换。");
        string probe = Path.Combine(Folder, $"FusionDesk.check.{Guid.NewGuid():N}.tmp");
        using var file = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            1, FileOptions.DeleteOnClose);
    }

    internal static string Digest(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input));
    }

    public GameSettingsFile Copy(FileInfo source, GameSettingsFile? previous, bool publish)
    {
        lock (copyLock)
        {
            source.Refresh();
            if (!source.Exists) throw new IOException("游戏配置文件暂时不可用。");
            long size = source.Length;
            var modified = source.LastWriteTimeUtc;
            if (size is <= 0 or > 2_000_000) throw new InvalidDataException("配置文件为空或超过 2 MB。");
            Directory.CreateDirectory(Folder);
            string staging = Path.Combine(Folder, $"FusionDesk.GameSettings.{Guid.NewGuid():N}.tmp");
            try
            {
                File.Copy(source.FullName, staging);
                File.SetAttributes(staging, FileAttributes.Normal);
                source.Refresh();
                if (!source.Exists || source.LastWriteTimeUtc != modified || source.Length != size ||
                    new FileInfo(staging).Length != size)
                    throw new IOException("游戏正在写入配置，请稍后重试。");

                string digest = Digest(staging);
                var values = previous?.Sha256 == digest ? previous.Values : GameSettingsValues.ReadSnapshot(staging);
                if (values.Yaw == null && values.Pitch == null)
                    throw new InvalidDataException("未找到 INPUT 中的游戏灵敏度，请检查文件是否保存完整。");

                // 临时文件和保留的副本处于同一目录。只有完整、有效且内容改变的文件才会替换。
                if (publish && (!File.Exists(FilePath) || Digest(FilePath) != digest))
                    File.Move(staging, FilePath, true);

                if (previous != null && previous.At(source.FullName) && previous.Sha256 == digest &&
                    previous.ModifiedUtc == modified && previous.Size == size) return previous;
                return new(source.FullName, modified, size, values, digest) { FromDialog = previous?.FromDialog == true };
            }
            finally
            {
                if (File.Exists(staging)) File.Delete(staging);
            }
        }
    }
}
