using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json.Serialization;

namespace FusionDesk;

public readonly record struct ScalePair(double X, double Y)
{
    public ScalePair Times(double factor) => new(X * factor, Y * factor);
}

public sealed record Sensitivity
{
    public bool Enabled { get; init; } = true;
    public bool Specific { get; init; } = true;
    public double Multiplier { get; init; } = 0.02;
    public double Yaw { get; init; } = 50;
    public double Pitch { get; init; } = 50;
    public double GlobalAds { get; init; } = 50;
    public double Ads1 { get; init; } = 50;
    public double Ads25 { get; init; } = 50;
    public double Ads35 { get; init; } = 50;
    public double Fov { get; init; } = 84;
    public int Dpi { get; init; } = 800;

    public void Validate()
    {
        static void Range(double value, double min, double max, string name)
        {
            if (!double.IsFinite(value) || value < min || value > max)
                throw new InvalidDataException($"{name}需在 {min} 到 {max} 之间。");
        }
        Range(Multiplier, .001, 1, "鼠标乘数");
        Range(Yaw, .01, 1000, "水平灵敏度");
        Range(Pitch, .01, 1000, "垂直灵敏度");
        Range(GlobalAds, .01, 1000, "统一开镜灵敏度");
        Range(Ads1, .01, 1000, "1.0× 灵敏度");
        Range(Ads25, .01, 1000, "2.5× 灵敏度");
        Range(Ads35, .01, 1000, "3.5× 灵敏度");
        Range(Fov, 60, 90, "视野");
        Range(Dpi, 100, 32000, "DPI ");
    }

    // V8 配置层的换算和 FOV 修正分开。DPI 只作为配置项记录。
    public ScalePair Convert(string scope)
    {
        Validate();
        if (!Enabled) return new(1, 1);
        double ads = scope switch
        {
            "1.0x" => Specific ? Ads1 : GlobalAds,
            "2.5x" => Specific ? Ads25 : GlobalAds,
            "3.5x" => Specific ? Ads35 : GlobalAds,
            _ => 50
        };
        double common = .2 * (.02 / Multiplier) * (50 / ads);
        return new(common * 50 / Yaw, common * 50 / Pitch);
    }

    [JsonIgnore]
    public double FovScale => 1 - .1 * (1 / Math.Tan(Fov * Math.PI / 360) - 1) / (Math.Sqrt(3) - 1);

}

// 保留“文件中未设置”的状态，预览时不借用当前参数，应用时才合并。
internal sealed record GameSettingsValues
{
    internal GameDisplay Display { get; init; } = new();
    public double? Yaw { get; init; }
    public double? Pitch { get; init; }
    public double? Multiplier { get; init; }
    public double? Fov { get; init; }
    public int? Dpi { get; init; }
    public bool? Specific { get; init; }
    public double? GlobalAds { get; init; }
    public double? Ads1 { get; init; }
    public double? Ads25 { get; init; }
    public double? Ads35 { get; init; }

    public Sensitivity ApplyTo(Sensitivity current) => current with
    {
        Yaw = Yaw ?? current.Yaw, Pitch = Pitch ?? current.Pitch,
        Multiplier = Multiplier ?? current.Multiplier,
        Fov = Fov ?? current.Fov, Dpi = Dpi ?? current.Dpi,
        Specific = Specific ?? current.Specific,
        GlobalAds = GlobalAds ?? current.GlobalAds,
        Ads1 = Ads1 ?? current.Ads1, Ads25 = Ads25 ?? current.Ads25, Ads35 = Ads35 ?? current.Ads35
    };

    internal static GameSettingsValues ReadSnapshot(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length > 2_000_000) throw new InvalidDataException("INI 文件过大。");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var result = new GameSettingsValues();
        double? legacyAds = null;
        string section = "";
        int count = 0;
        while (reader.ReadLine() is string raw)
        {
            string line = raw.Split(';', '#')[0].Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1].Trim().ToUpperInvariant();
                continue;
            }
            int eq = line.IndexOf('=');
            if (eq < 1) continue;
            string key = line[..eq].Trim().ToUpperInvariant(), value = line[(eq + 1)..].Trim();
            double Number() => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                && double.IsFinite(n) ? n : throw new InvalidDataException($"无法读取 {key} 的数值。");
            bool Flag() => bool.TryParse(value, out bool flag) ? flag : Number() != 0;
            if (section == "DISPLAY_SETTINGS")
            {
                switch (key)
                {
                    case "DEFAULTFOV": result = result with { Fov = Number() }; break;
                    case "RESOLUTIONWIDTH" when int.TryParse(value, out int w) && w > 0:
                        result = result with { Display = result.Display with { Width = w } }; continue;
                    case "RESOLUTIONHEIGHT" when int.TryParse(value, out int h) && h > 0:
                        result = result with { Display = result.Display with { Height = h } }; continue;
                    case "ASPECTRATIO":
                        result = result with { Display = result.Display with { AspectRatio = value } }; continue;
                    default: continue;
                }
            }
            else if (section == "INPUT")
            {
                switch (key)
                {
                    case "MOUSESENSITIVITYMULTIPLIERUNIT": result = result with { Multiplier = Number() }; break;
                    case "MOUSEYAWSENSITIVITY": result = result with { Yaw = Number() }; break;
                    case "MOUSEPITCHSENSITIVITY": result = result with { Pitch = Number() }; break;
                    case "ADSMOUSEUSESPECIFIC": result = result with { Specific = Flag() }; break;
                    case "ADSMOUSESENSITIVITYGLOBAL": result = result with { GlobalAds = Number() }; break;
                    case "ADSMOUSESENSITIVITY1X": result = result with { Ads1 = Number() }; break;
                    case "ADSMOUSESENSITIVITY2XHALF":
                    case "ADSMOUSESENSITIVITY2P5X": result = result with { Ads25 = Number() }; break;
                    case "ADSMOUSESENSITIVITY4X": legacyAds = Number(); break;
                    case "ADSMOUSESENSITIVITY3XHALF":
                    case "ADSMOUSESENSITIVITY3P5X": result = result with { Ads35 = Number() }; break;
                    case "DPI":
                    case "MOUSEDPI":
                        double dpi = Number();
                        if (dpi is < 100 or > 32000 || dpi != Math.Truncate(dpi))
                            throw new InvalidDataException("DPI 需为 100 到 32000 之间的整数。");
                        result = result with { Dpi = (int)dpi };
                        break;
                    default: continue;
                }
            }
            else continue;
            count++;
        }
        if (count == 0) throw new InvalidDataException("没有找到可用的 INPUT 或 DISPLAY_SETTINGS 参数。");
        if (result.Ads35 == null) result = result with { Ads35 = legacyAds };
        result.ApplyTo(new Sensitivity()).Validate();
        return result;
    }
}
