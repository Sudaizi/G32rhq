using System.IO;

namespace FusionDesk.Board;

// 本地保存开关和输入值。关闭开关不会清空这把武器原有的参数。
public sealed record ClickSettings(bool Enabled = false, int Rpm = 600, int HoldMs = 20, int LimitMs = 0,
    bool Only = false)
{
    public void Validate()
    {
        if (Rpm is <1 or >3000) throw new InvalidDataException("连点上限应为 1 到 3000 RPM。");
        int maximum = 60000 / Rpm - 8;
        if (HoldMs < 1 || HoldMs > maximum)
            throw new InvalidDataException($"在 {Rpm} RPM 下，按下时长应为 1 到 {maximum} ms。");
        if (LimitMs is <0 or >65535)
            throw new InvalidDataException("连点限时应为 0 到 65535 ms，0 表示不限时。");
        if (Only && !Enabled) throw new InvalidDataException("选择仅连点时需要开启连点。");
    }

    internal ClickProfile? ForMode(int mode) => Enabled ? new(mode,Rpm,HoldMs,LimitMs) : null;
}

internal sealed record ClickProfile(int Mode, int Rpm, int HoldMs, int LimitMs)
{
    public void Validate()
    {
        if (Mode is not (0 or 1)) throw new InvalidDataException("请选择连点触发方式。");
        new ClickSettings(true,Rpm,HoldMs,LimitMs).Validate();
    }
}

internal sealed record ClickReport(ClickProfile? Profile, bool Active, bool Down, uint Count)
{
    public static ClickReport Off { get; } = new(null,false,false,0);
    public bool Enabled => Profile != null;
}

internal sealed record ClickTiming(uint MinimumMs, uint MaximumMs, uint LastMs);

// 只有明确选择“仅连点”时才允许不带板载编号。组合配置共用同一触发方式。
internal sealed record BoardSelection(BoardProfile? Track, ClickProfile? Click)
{
    public void Validate()
    {
        if (Track == null && Click == null) throw new InvalidDataException("未选择可用的板载配置。");
        Track?.Validate();
        Click?.Validate();
        if (Track != null && Click != null && Track.Mode != Click.Mode)
            throw new InvalidDataException("连点和压枪须使用相同的触发方式。");
    }
}
