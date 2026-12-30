using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FusionDesk;

public sealed record OperatorInfo(string Id, string Alias, string[] Primary, string[] Secondary)
{
    public string[] Options(bool secondary) => secondary ? Secondary : Primary;
    public string ShortName => Id.Contains(' ') ? string.Concat(Id.Split(' ').Select(s => s[0])) : Id[..Math.Min(2, Id.Length)];
    public string Caption => Alias == "" ? Id : Alias;
}

public sealed record WeaponInfo(string[] Scopes, string[] Barrels, string[] Grips, bool SingleShot = false)
{
    public const string None = "无";
    public string[] ScopeOptions => Scopes.Length == 0 ? [None] : Scopes;
    public string[] BarrelOptions => [None, .. Barrels];
    public string[] GripOptions => [None, .. Grips];
    public Attachments Defaults => new(ScopeOptions[0], None, None);
    public bool Supports(Attachments a) => ScopeOptions.Contains(a.Scope) &&
        BarrelOptions.Contains(a.Barrel) && GripOptions.Contains(a.Grip);
}

public static class WeaponRules
{
    public static bool IsShield(string weapon) =>
        weapon.Contains("Shield", StringComparison.OrdinalIgnoreCase);
}

// 统一在原始模板的物理像素坐标中保存区域。只有取图时才换算成当前帧的像素。
public readonly record struct Area(int X, int Y, int Width, int Height)
{
    public bool Fits(int w, int h) => X >= 0 && Y >= 0 && Width >= 4 && Height >= 4 &&
        X <= w - Width && Y <= h - Height;

    public Rectangle Scale(int srcWidth, int srcHeight, int dstWidth, int dstHeight)
    {
        int left = Math.Clamp((int)Math.Round(X * (double)dstWidth / srcWidth), 0, dstWidth - 1);
        int top = Math.Clamp((int)Math.Round(Y * (double)dstHeight / srcHeight), 0, dstHeight - 1);
        int right = Math.Clamp((int)Math.Round((X + Width) * (double)dstWidth / srcWidth), left + 1, dstWidth);
        int bottom = Math.Clamp((int)Math.Round((Y + Height) * (double)dstHeight / srcHeight), top + 1, dstHeight);
        return Rectangle.FromLTRB(left, top, right, bottom);
    }
}

public sealed record ScreenLayout(string Id, int Width, int Height, string Aspect, Area[] Regions)
{
    public static readonly string[] Labels = ["干员名称", "主武器 A", "副武器 A", "主武器 B", "副武器 B"];
    public string DisplayName => $"{Width} × {Height}    {Aspect}";
    public Rectangle[] Scale(int width, int height) =>
        Regions.Select(a => a.Scale(Width, Height, width, height)).ToArray();
}

// 仅用于本地文字区域。优先按当前屏幕或图片的像素数选模板，其次使用配置里的分辨率。
internal sealed record GameDisplay(int Width = 0, int Height = 0, string AspectRatio = "")
{
    public string? Match(ScreenLayout[] layouts, int width, int height)
    {
        string? aspect = AspectRatio switch
        {
            "3" => "4:3", "4" => "3:2", "5" => "16:10", "7" => "16:9",
            "1" when Width > 0 && Height > 0 => layouts.Select(l => l.Aspect).FirstOrDefault(a =>
            {
                string[] sides = a.Split(':');
                return (long)Width * int.Parse(sides[1]) == (long)Height * int.Parse(sides[0]);
            }),
            _ => layouts.FirstOrDefault(l => l.Aspect == AspectRatio)?.Aspect
        };
        string? Find(int w, int h) => layouts.FirstOrDefault(l => l.Width == w && l.Height == h && l.Aspect == aspect)?.Id;
        return aspect == null ? null : Find(width, height) ?? Find(Width, Height);
    }
}

public sealed record Catalog(OperatorInfo[] Operators, Dictionary<string, WeaponInfo> Weapons, ScreenLayout[] Layouts)
{
    public static Catalog Load()
    {
        using var stream = typeof(Catalog).Assembly.GetManifestResourceStream("Fusion.Catalog")!;
        return JsonSerializer.Deserialize<Catalog>(stream) ?? throw new InvalidDataException("未找到干员配置。");
    }

    public OperatorInfo Get(string id) => Operators.First(o => o.Id == id);

    public ScreenLayout Resolve(string id, int width, int height, Dictionary<string, Area[]> edits)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        double ratio = (double)width / height;
        double Distance(ScreenLayout p)
        {
            var parts = p.Aspect.Split(':');
            double aspect = double.Parse(parts[0]) / double.Parse(parts[1]);
            return Math.Abs(Math.Log(aspect / ratio)) + Math.Abs(Math.Log((double)p.Width / p.Height / ratio))
                + 0.05 * Math.Abs(Math.Log((double)p.Width / width));
        }
        var exact = Layouts.Where(p => p.Width == width && p.Height == height);
        var layout = Layouts.FirstOrDefault(p => p.Id == id) ?? exact.MinBy(Distance) ?? Layouts.MinBy(Distance)!;
        return edits.TryGetValue(layout.Id, out var areas) ? layout with { Regions = areas } : layout;
    }
}
