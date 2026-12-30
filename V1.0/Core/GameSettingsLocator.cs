using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace FusionDesk;

internal sealed record GameSettingsFile(string FullPath, DateTime ModifiedUtc, long Size, GameSettingsValues Values, string Sha256)
{
    internal bool FromDialog { get; init; }
    public string Account => Path.GetFileName(Path.GetDirectoryName(FullPath)) ?? "";
    public string Label => $"{(Guid.TryParse(Account, out _) ? "账号 " + Account[..8] : Account)}   ·   {ModifiedUtc.ToLocalTime():yyyy-MM-dd HH:mm}";
    public bool At(string? path) => FullPath.Equals(path, StringComparison.OrdinalIgnoreCase);
}

// 手选文件和账号是两个独立的偏好。手选文件失效时仍可恢复原账号。
internal sealed record GameSettingsChoice(string? LastManualConfigPath = null, string? LastAccountFolder = null,
    bool ManualSensitivityMode = false);

internal sealed record GameSettingsSearch(GameSettingsFile[] Files, GameSettingsChoice Choice, int Offline, int Unreadable)
{
    public GameSettingsFile? Preferred => Files.FirstOrDefault(f => f.At(Choice.LastManualConfigPath))
        ?? Files.FirstOrDefault(f => f.Account.Equals(Choice.LastAccountFolder, StringComparison.OrdinalIgnoreCase))
        ?? Files.FirstOrDefault();
}

internal sealed class GameSettingsLocator(string configFolder, IEnumerable<string> documents, string? cacheFolder = null)
{
    internal GameSettingsCache Cache { get; } = new(cacheFolder ?? configFolder);
    internal const string FileName = "GameSettings.ini";
    // 仅在本机记住来源，账号和路径不进入导出的配装。
    private readonly string preference = Path.Combine(configFolder, "game-settings-source.json");
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    public static IEnumerable<string> DocumentFolders()
    {
        string? personal = null;
        try
        {
            personal = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\OneDrive\Accounts\Personal",
                "UserFolder", null) as string;
        }
        catch (Exception e) when (FileError(e)) { }

        // V8 的个人 OneDrive 和用户 Documents 优先，随后兼容 Windows 重定向及中文文档目录。
        if (!string.IsNullOrWhiteSpace(personal)) yield return Path.Combine(personal, "Documents");
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home)) yield return Path.Combine(home, "Documents");
        yield return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify);
        foreach (var root in new[] { personal, home, Path.Combine(home,"OneDrive"), Environment.GetEnvironmentVariable("OneDrive"),
                                    Environment.GetEnvironmentVariable("OneDriveConsumer"), Environment.GetEnvironmentVariable("OneDriveCommercial") })
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            yield return Path.Combine(root, "Documents");
            yield return Path.Combine(root, "文档");
        }
    }

    internal static bool FileError(Exception e) => e is IOException or InvalidDataException or JsonException
        or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException;

    private GameSettingsChoice LoadChoice()
    {
        try
        {
            var info = new FileInfo(preference);
            if (info.Exists && info.Length <= 32768)
                return JsonSerializer.Deserialize<GameSettingsChoice>(File.ReadAllText(preference)) ?? new();
        }
        catch (Exception e) when (FileError(e)) { }
        return new();
    }

    public bool Remember(GameSettingsChoice choice)
    {
        try
        {
            Directory.CreateDirectory(configFolder);
            File.WriteAllText(preference + ".tmp", JsonSerializer.Serialize(choice));
            File.Move(preference + ".tmp", preference, true);
            return true;
        }
        catch (Exception e) when (FileError(e)) { return false; }
    }

    // 不主动下载 OneDrive 的占位文件。
    private const FileAttributes CloudOnly = FileAttributes.Offline | (FileAttributes)0x00400000; // RECALL_ON_DATA_ACCESS

    public GameSettingsFile Read(string path, GameSettingsFile? previous = null, bool publish = true)
    {
        var file = new FileInfo(path);
        if (!Paths.Equals(file.Name, FileName)) throw new InvalidDataException("请选择名为 GameSettings.ini 的配置文件。");
        if (!file.Exists) throw new IOException("配置文件不存在或无法访问。");
        if ((file.Attributes & CloudOnly) != 0) throw new IOException("该配置仅在云端，请先下载到本机。");
        return Cache.Copy(file, previous, publish);
    }

    public GameSettingsSearch Find()
    {
        var choice = LoadChoice();
        var candidates = new List<(string Path, string Folder, int Rank)>();
        var seen = new HashSet<string>(Paths);
        int offline = 0, unreadable = 0;
        void TryAdd(string path)
        {
            try
            {
                var file = new FileInfo(path);
                if (!seen.Add(file.FullName) || !file.Exists) return;
                if ((file.Attributes & CloudOnly) != 0) { offline++; return; }
                string account = file.Directory!.Name;
                int rank = Paths.Equals(file.FullName, choice.LastManualConfigPath) ? 0 :
                    Paths.Equals(account, choice.LastAccountFolder) ? 1 : 2;
                candidates.Add((file.FullName, account, rank));
            }
            catch (Exception e) when (FileError(e)) { unreadable++; }
        }

        if (choice.LastManualConfigPath is string manual && Path.IsPathFullyQualified(manual)
            && Paths.Equals(Path.GetFileName(manual), FileName)) TryAdd(manual);
        foreach (string folder in documents.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(Paths))
        {
            try
            {
                var root = new DirectoryInfo(Path.Combine(folder, "My Games", "Rainbow Six - Siege"));
                if (!root.Exists) continue;
                foreach (var account in root.EnumerateDirectories().OrderByDescending(d => d.LastWriteTimeUtc).ThenBy(d => d.Name, Paths))
                    TryAdd(Path.Combine(account.FullName, FileName));
            }
            catch (Exception e) when (FileError(e)) { unreadable++; }
        }

        // 按上次选择优先验证，界面保留原顺序。其他账号只用临时副本生成预览。
        var matches = new GameSettingsFile?[candidates.Count];
        var accepted = new HashSet<string>(Paths);
        foreach (int index in Enumerable.Range(0,candidates.Count).OrderBy(i => candidates[i].Rank))
        {
            var item = candidates[index];
            if (accepted.Contains(item.Folder)) continue;
            try
            {
                matches[index] = Read(item.Path, publish: accepted.Count == 0) with { FromDialog = item.Rank == 0 };
                accepted.Add(item.Folder);
            }
            catch (Exception e) when (FileError(e)) { unreadable++; }
        }
        return new(matches.OfType<GameSettingsFile>().ToArray(), choice, offline, unreadable);
    }
}
