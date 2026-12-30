using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace FusionDesk.Board;

public sealed record BoardEndpoint(string Address = "192.168.77.1", int Port = 4759, string LocalAddress = "")
{
    public void Validate()
    {
        static bool Valid(string text) => !string.IsNullOrWhiteSpace(text) && IPAddress.TryParse(text, out var address)
            && address.AddressFamily == AddressFamily.InterNetwork && text == address.ToString()
            && address.GetAddressBytes()[0] is > 0 and < 224 && address.GetAddressBytes()[3]!=255;
        if (!Valid(Address)) throw new InvalidDataException("请输入完整的板卡 IPv4 地址。");
        if (Port is < 1 or > 65535) throw new InvalidDataException("UDP 端口范围为 1 到 65535。");
        if (LocalAddress != "" && !Valid(LocalAddress)) throw new InvalidDataException("本机 IPv4 地址无效，留空可自动选择。");
    }
}

public sealed record SlotConfig(int Mode = 0, int TrimX = 100, int TrimY = 100, int ReferenceDpi = 0,
    string ManualFor = "", string ManualName = "")
{
    public void Validate()
    {
        if (Mode is not (0 or 1)) throw new InvalidDataException("请选择触发方式。");
        if (TrimX is < 10 or > 400 || TrimY is < 10 or > 400) throw new InvalidDataException("微调必须为 10 至 400 的整数。");
        if (ReferenceDpi != 0 && ReferenceDpi is < 100 or > 32000)
            throw new InvalidDataException("参考 DPI 应为 0 或 100 至 32000 的整数。");
        if (ManualFor == null || ManualName == null || ManualFor.Length > 255 || ManualName.Length > 255 ||
            (ManualFor.Length == 0) != (ManualName.Length == 0))
            throw new InvalidDataException("手选配置名称无效。");
    }
}

public sealed record BoardEntry(int Id, string Name)
{
    public string Label => Name == "default.json" ? $"#{Id}   示例配置" :
        $"#{Id}   {Name.Split('/')[^1].Replace(".json","").Replace("1p0x","1.0×").Replace("2p5x","2.5×").Replace("3p5x","3.5×")
            .Replace("Base","基础").Replace("Comp","补偿").Replace("Flash","消焰").Replace("Muzzle","制退")
            .Replace("Std","标准").Replace("Vert","垂直").Replace("_","  ")}";
}

// 只有名称、编号和版本。数组下标与固件编号一一对应，不载入其他文件。
public sealed class BoardIndex
{
    private sealed record IndexFile(string Version,string[] Names);
    private readonly Dictionary<string, BoardEntry> lookup;
    public string Version { get; }
    public BoardEntry[] Entries { get; }
    public int Count => Entries.Length;
    public static BoardIndex Load()
    {
        using var stream = typeof(BoardIndex).Assembly.GetManifestResourceStream("Fusion.BoardIndex")!;
        var raw = JsonSerializer.Deserialize<IndexFile>(stream) ?? throw new InvalidDataException("缺少板卡编号表。");
        return new BoardIndex(raw.Version,raw.Names);
    }
    private BoardIndex(string version,string[] names)
    {
        Version = version;
        Entries = names.Select((name,id)=>new BoardEntry(id,name)).ToArray();
        lookup = Entries.ToDictionary(e=>e.Name,StringComparer.OrdinalIgnoreCase);
    }

    public static string Key(string weapon,Attachments setup)
    {
        string scope = setup.Scope switch { "2.5x"=>"2p5x", "3.5x"=>"3p5x", _=>"1p0x" };
        string barrel = setup.Barrel switch { "消焰"=>"Flash", "补偿"=>"Comp", "制退"=>"Muzzle", _=>"Base" };
        string grip = setup.Grip=="垂直" ? "Vert" : "Std";
        return $"{weapon}/{scope}_{barrel}_{grip}.json";
    }
    public BoardEntry? Match(string key)
    {
        if (lookup.TryGetValue(key,out var exact)) return exact;
        if (key.StartsWith("COMMANDO 9/",StringComparison.OrdinalIgnoreCase))
            return lookup.GetValueOrDefault("Commando9/"+key.Split('/')[1]);
        return null;
    }
    public IEnumerable<BoardEntry> Choices(string weapon) =>
        Entries.Where(e=>e.Name.StartsWith(weapon+"/",StringComparison.OrdinalIgnoreCase) ||
            (weapon.Equals("COMMANDO 9",StringComparison.OrdinalIgnoreCase) &&
             e.Name.StartsWith("Commando9/",StringComparison.OrdinalIgnoreCase)) || e.Name=="default.json");

    public BoardEntry? Resolve(Slot slot,Catalog catalog)
    {
        string key = Key(slot.Weapon,slot.Read(catalog));
        if (slot.Board.ManualFor != key) return Match(key);
        return Choices(slot.Weapon).FirstOrDefault(e => e.Name == slot.Board.ManualName);
    }

    public BoardProfile Compose(Slot slot, Catalog catalog, Sensitivity input)
    {
        var entry = Resolve(slot,catalog) ?? throw new InvalidDataException("没有匹配编号，请核对配件、手选编号或选择仅连点。");
        return BoardProfile.Create(entry.Id,Version,slot.Read(catalog).Scope,input,slot.Board);
    }
}
