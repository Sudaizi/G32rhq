using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using FusionDesk.Board;

namespace FusionDesk;

public sealed record Attachments(string Scope, string Barrel, string Grip);

public sealed class Slot
{
    public string Weapon { get; set; } = "";
    public Dictionary<string, Attachments> Saved { get; init; } = new();
    public SlotConfig Board { get; set; } = new();

    public Attachments Read(Catalog catalog) => Saved.GetValueOrDefault(Weapon) ?? catalog.Weapons[Weapon].Defaults;
    public void Set(Catalog catalog, Attachments attachments)
    {
        if (!catalog.Weapons[Weapon].Supports(attachments))
            throw new InvalidDataException($"{Weapon} 不支持这套配件。");
        Saved[Weapon] = attachments;
    }
}

public sealed class Loadout
{
    public Slot Primary { get; init; } = new();
    public Slot Secondary { get; init; } = new();
    public bool SecondaryActive { get; set; }
    public Slot Get(bool secondary) => secondary ? Secondary : Primary;
    public Slot Active() => Get(SecondaryActive);
    public bool SetActive(bool secondary)
    {
        if (!secondary && WeaponRules.IsShield(Primary.Weapon)) secondary=true;
        if (SecondaryActive==secondary) return false;
        SecondaryActive=secondary;
        return true;
    }
    public bool NormalizeActive() => SetActive(SecondaryActive);
}

public sealed class DeskConfig
{
    public int Version { get; init; } = 1;
    public string Current { get; set; } = "ASH";
    public Dictionary<string, Loadout> Loadouts { get; init; } = new();
    // 同型号同槽位跨干员共用，兼任主副武器的型号仍有两份独立设置。
    public Dictionary<string,ClickSettings> PrimaryClicks { get; init; } = new();
    public Dictionary<string,ClickSettings> SecondaryClicks { get; init; } = new();
    public ClickSettings ClickFor(Catalog catalog, string weapon, bool secondary) =>
        (secondary ? SecondaryClicks : PrimaryClicks).GetValueOrDefault(weapon)
            ?? new(Enabled: secondary && catalog.Weapons[weapon].SingleShot);

    public void SetClick(string weapon, bool secondary, ClickSettings settings)
    {
        settings.Validate();
        (secondary ? SecondaryClicks : PrimaryClicks)[weapon] = settings;
    }
    public HashSet<string> Favorites { get; init; } = new();
    public Sensitivity Sensitivity { get; set; } = new();
    // 保留手动值。外部游戏参数仅在本次关联期间生效，导出时取当前可见值。
    internal GameSettingsValues? GameValues { get; set; }
    internal Sensitivity EffectiveSensitivity => GameValues?.ApplyTo(Sensitivity) ?? Sensitivity;
    internal DeskConfig ExportSnapshot()
    {
        var copy = (DeskConfig)MemberwiseClone();
        copy.Sensitivity = EffectiveSensitivity;
        copy.GameValues = null;
        return copy;
    }
    public string LayoutId { get; set; } = "";
    public bool RecognizeWeapons { get; set; } = true;
    public BoardEndpoint Device { get; set; } = new();
    public Dictionary<string, Area[]> Regions { get; init; } = new();

    public Loadout For(OperatorInfo op)
    {
        if (!Loadouts.TryGetValue(op.Id, out var pair))
        {
            pair = new Loadout
            {
                Primary = new Slot { Weapon = op.Primary[0] },
                Secondary = new Slot { Weapon = op.Secondary[0] }
            };
            Loadouts.Add(op.Id, pair);
        }
        return pair;
    }

    // 先验证整个候选，再切换。未识别的武器槽保留该干员的上次选择。
    public void Apply(OperatorInfo op, string? primary, string? secondary)
    {
        if ((primary != null && !op.Primary.Contains(primary)) ||
            (secondary != null && !op.Secondary.Contains(secondary)))
            throw new InvalidDataException("识别结果和可用武器不一致。");
        var pair = For(op);
        if (primary != null) pair.Primary.Weapon = primary;
        if (secondary != null) pair.Secondary.Weapon = secondary;
        pair.NormalizeActive();
        Current = op.Id;
    }

    public void Validate(Catalog catalog)
    {
        if (Version != 1) throw new InvalidDataException("无法读取此版本的配置。");
        if (Sensitivity == null || Loadouts == null || Regions == null || Favorites == null || LayoutId == null)
            throw new InvalidDataException("配置缺少必要字段。");
        if (Device == null || PrimaryClicks==null || SecondaryClicks==null) throw new InvalidDataException("缺少板卡配置。");
        Device.Validate();
        foreach (var (weapon,settings) in PrimaryClicks.Concat(SecondaryClicks))
        {
            if (!catalog.Weapons.ContainsKey(weapon) || settings == null)
                throw new InvalidDataException("连点配置中的武器或参数无效。");
            settings.Validate();
        }
        Sensitivity.Validate();
        var names = catalog.Operators.ToDictionary(o => o.Id);
        if (string.IsNullOrEmpty(Current) || !names.ContainsKey(Current) ||
            Favorites.Any(id => id == null || !names.ContainsKey(id)))
            throw new InvalidDataException("干员名称不在当前目录中。");
        if (LayoutId != "" && !catalog.Layouts.Any(p => p.Id == LayoutId))
            throw new InvalidDataException("没有对应的分辨率模板。");
        foreach (var (id, regions) in Regions)
        {
            var layout = catalog.Layouts.FirstOrDefault(p => p.Id == id);
            if (layout == null || regions == null || regions.Length != ScreenLayout.Labels.Length ||
                regions.Any(area => !area.Fits(layout.Width, layout.Height)))
                throw new InvalidDataException("自定义识别区域无效。");
        }
        foreach (var (id, pair) in Loadouts)
        {
            if (pair == null || !names.TryGetValue(id, out var op))
                throw new InvalidDataException("配装所属干员无效。");
            Check(pair.Primary, op.Primary);
            Check(pair.Secondary, op.Secondary);
            void Check(Slot slot, string[] allowed)
            {
                if (slot == null || !allowed.Contains(slot.Weapon) || slot.Saved == null || slot.Board==null)
                    throw new InvalidDataException($"{id} 的武器配置无效。");
                slot.Board.Validate();
                foreach (var (weapon, attachments) in slot.Saved)
                    if (!allowed.Contains(weapon) || attachments == null || !catalog.Weapons[weapon].Supports(attachments))
                        throw new InvalidDataException($"{id} 的 {weapon} 配件无效。");
            }
        }
    }
}

public sealed class ConfigManager
{
    private static readonly JsonSerializerOptions Format = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All),
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };
    private readonly Catalog catalog;
    public string FilePath { get; }
    public DeskConfig Data { get; private set; } = new();
    public string? StartupWarning { get; private set; }

    public ConfigManager(Catalog catalog, string folder)
    {
        this.catalog = catalog;
        FilePath = Path.Combine(folder, "config.json");
        if (!File.Exists(FilePath)) return;
        try { Data = Read(FilePath); }
        catch (Exception e) when (e is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
        {
            // 旧文件损坏时保存原件，禁止默认配置覆盖唯一副本。
            string copy = Path.Combine(folder, $"unreadable-{DateTime.Now:yyyyMMdd-HHmmss-fff}.json");
            File.Copy(FilePath, copy);
            StartupWarning = "原配置无法读取，已保留副本。";
            if (File.Exists(FilePath + ".bak"))
            {
                try
                {
                    Data = Read(FilePath + ".bak");
                    StartupWarning = "已从备份恢复，原配置已另存。";
                }
                catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException) { }
            }
        }
    }

    public DeskConfig Read(string path)
    {
        if (new FileInfo(path).Length > 4_000_000) throw new InvalidDataException("配置文件过大。");
        string json = File.ReadAllText(path);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("Version", out _) ||
            !doc.RootElement.TryGetProperty("Current", out _) || !doc.RootElement.TryGetProperty("Loadouts", out _) ||
            !doc.RootElement.TryGetProperty("Sensitivity", out _))
            throw new InvalidDataException("请选择 Fusion Desk 导出的 JSON 配置。");
        var data = doc.Deserialize<DeskConfig>(Format) ?? throw new InvalidDataException("配置为空。");
        data.Validate(catalog);
        return data;
    }

    public void Replace(DeskConfig data)
    {
        Write(data, FilePath, true);
        Data = data;
    }

    public void Save() => Replace(Data);
    public void Export(string path) => Write(Data.ExportSnapshot(), path, false);

    private void Write(DeskConfig data, string path, bool keepBackup)
    {
        data.Validate(catalog);
        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(folder);
        string tmp = Path.Combine(folder, $".{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, data, Format);
                stream.Flush(true);
            }
            if (File.Exists(path) && keepBackup) File.Replace(tmp, path, path + ".bak");
            else File.Move(tmp, path, true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}
