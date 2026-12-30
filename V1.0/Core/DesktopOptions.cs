using Microsoft.Win32;
using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;

namespace FusionDesk;

internal enum CloseBehavior
{
    Exit,
    Minimize,
    Tray
}

// 目录、按键和提示均属于本机。导入配装时不改变这些选项。
internal sealed record DesktopOptions
{
    public string CacheDirectory { get; init; } = "";
    public int CopyInterval { get; init; } = 5;
    public bool GlobalKeys { get; init; } = true;
    [JsonConverter(typeof(JsonStringEnumConverter<Key>))]
    public Key PowerKey { get; init; } = Key.F7;
    public bool SyncChanges { get; init; } = true;
    public bool ShowOverlay { get; init; } = true;
    public int OverlayX { get; init; } = 14;
    public int OverlayY { get; init; } = 14;
    public string ImageDirectory { get; init; } = "";
    public bool WatchImages { get; init; } = true;
    public bool ApplyImages { get; init; } = true;
    public bool RemoveImages { get; init; } = true;
    public bool Beep { get; init; } = true;
    public bool Announce { get; init; } = true;
    public bool UseAlias { get; init; }
    public int Volume { get; init; } = 45;
    public bool HideSelf { get; init; } = true;
    public bool AutoInject { get; init; } = true;
    [JsonConverter(typeof(JsonStringEnumConverter<CloseBehavior>))]
    public CloseBehavior CloseBehavior { get; init; } = CloseBehavior.Tray;

    internal static string NvidiaDirectory()
    {
        try
        {
            object? setting = Registry.GetValue(@"HKEY_CURRENT_USER\SOFTWARE\NVIDIA Corporation\Global\ShadowPlay\NVSPCAPS",
                "DefaultPathW", null);
            string path = setting switch
            {
                byte[] bytes => Encoding.Unicode.GetString(bytes).Split('\0')[0],
                string s => s.TrimEnd('\0'),
                _ => ""
            };
            if (Path.IsPathFullyQualified(path) && Directory.Exists(path)) return Path.GetFullPath(path);
        }
        catch (Exception ex) when (GameSettingsLocator.FileError(ex)) { }
        string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        string fallback = Path.Combine(videos,"NVIDIA");
        return videos.Length != 0 && Directory.Exists(fallback) ? fallback : "";
    }

    internal string CacheFolder(string defaultFolder) => CacheDirectory.Length == 0 ? defaultFolder : CacheDirectory;
    internal string ImageFolder(string detected) => ImageDirectory.Length == 0 ? detected : ImageDirectory;

    internal static DesktopOptions Load(string folder, out string? warning)
    {
        warning = null;
        try
        {
            var file = new FileInfo(Path.Combine(folder,"desktop.json"));
            if (!file.Exists) return new();
            if (file.Length > 65536) throw new InvalidDataException();
            var options = JsonSerializer.Deserialize<DesktopOptions>(File.ReadAllText(file.FullName))
                ?? throw new InvalidDataException();
            foreach (string? path in new[]{options.CacheDirectory,options.ImageDirectory})
                if (path == null || (path.Length != 0 && !Path.IsPathFullyQualified(path))) throw new InvalidDataException();
            return options with { CopyInterval = Math.Clamp(options.CopyInterval,0,3600), Volume = Math.Clamp(options.Volume,0,100),
                OverlayX = Math.Clamp(options.OverlayX,-10000,10000), OverlayY = Math.Clamp(options.OverlayY,-10000,10000),
                CloseBehavior = Enum.IsDefined(options.CloseBehavior) ? options.CloseBehavior : CloseBehavior.Tray,
                PowerKey = WeaponShortcuts.Allowed(options.PowerKey) ? options.PowerKey : Key.F7 };
        }
        catch (Exception e) when (GameSettingsLocator.FileError(e))
        {
            warning = "运行设置无法读取，已暂停目录监听。请在设置中核对路径。";
            return new() { WatchImages=false, RemoveImages=false, PowerKey=Key.None };
        }
    }

    internal void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder,"desktop.json");
        string tmp = path + ".tmp";
        File.WriteAllText(tmp,JsonSerializer.Serialize(this,new JsonSerializerOptions {WriteIndented=true}));
        File.Move(tmp,path,true);
    }
}
