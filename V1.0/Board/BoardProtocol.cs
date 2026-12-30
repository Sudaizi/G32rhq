using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace FusionDesk.Board;

// 字段按固件应答的整数精度保存。输入是用户设置的自然单位，序列化不使用预览换算值。
public sealed record BoardProfile(int Id, string Version, int Mode, int Dpi, int Yaw, int Pitch,
    int Ads, int Unit, int Fov, int TrimX, int TrimY, int ReferenceDpi)
{
    public static BoardProfile Create(int id,string version,string scope,Sensitivity s,SlotConfig settings)
    {
        s.Validate();
        settings.Validate();
        double ads = !s.Specific ? s.GlobalAds : scope switch { "2.5x"=>s.Ads25, "3.5x"=>s.Ads35, _=>s.Ads1 };
        static int Fixed(double value, int factor) =>
            checked((int)Math.Round((decimal)value * factor, MidpointRounding.AwayFromZero));
        var profile = new BoardProfile(id,version,settings.Mode,s.Dpi,Fixed(s.Yaw,1000),Fixed(s.Pitch,1000),
            Fixed(ads,1000),Fixed(s.Multiplier,100000000),Fixed(s.Fov,1000),settings.TrimX,settings.TrimY,settings.ReferenceDpi);
        profile.Validate();
        return profile;
    }

    public void Validate()
    {
        if (Id is <0 or >=65535 || !BoardProtocol.ValidVersion(Version) || Mode is <0 or >1 ||
            Dpi is <100 or >32000 || Yaw is <10 or >1000000 || Pitch is <10 or >1000000 ||
            Ads is <10 or >1000000 || Unit is <100000 or >100000000 || Fov is <60000 or >90000 ||
            TrimX is <10 or >400 || TrimY is <10 or >400 ||
            (ReferenceDpi != 0 && ReferenceDpi is <100 or >32000))
            throw new InvalidDataException("配置参数超出板卡支持范围。");
    }

    public string Summary => FormattableString.Invariant(
        $"DPI {Dpi}   ·   水平 {Yaw/1000m:0.###}   ·   垂直 {Pitch/1000m:0.###}   ·   ADS {Ads/1000m:0.###}");
    public string Details => FormattableString.Invariant(
        $"乘数 {Unit/100000000m:0.########}   ·   FOV {Fov/1000m:0.###}°");
}

// 板卡全局参数独立于配装。空字段保留板卡当时的值，避免覆盖按键刚调过的另一项。
internal readonly record struct TuneRequest(int? NoisePercent, int? DelayMs)
{
    public void Validate()
    {
        if ((NoisePercent==null && DelayMs==null) || NoisePercent is <0 or >100 || DelayMs is <1 or >10)
            throw new InvalidDataException("抖动率为 0–100%，开始时机为 1–10 ms，至少调整一项。");
    }

    public bool Matches(BoardReport r) =>
        (!NoisePercent.HasValue || NoisePercent==r.NoisePercent) && (!DelayMs.HasValue || DelayMs==r.DelayMs);
}

internal sealed record BoardReport(Guid Uuid,bool Enabled,bool Attached,uint Usb1,uint Usb5,int Count,
    string Version, BoardProfile? Profile, int NoisePercent=0, int DelayMs=1, int SaveState=0, bool Firing=false)
{
    public bool Compatible(BoardIndex index) => Count==index.Count && Version==index.Version;
    public bool Confirmed(BoardProfile profile) => Enabled && Attached && Profile == profile;
}

internal sealed class BoardException : Exception
{
    public string Code { get; }
    public BoardException(string code) : base(Describe(code)) => Code=code;
    private static string Describe(string code) => code switch
    {
        "SESSION" => "会话已失效，请重新连接后手动下发。",
        "STALE" => "请求序号已过期，请重新连接。",
        "BUSY" => "板卡正由其他客户端使用。",
        "MOUSE" => "设备未就绪，请检查 USB1 和 USB5。",
        "BUTTONS" => "当前设备不支持所选触发方式。",
        "MODE" => "连点与压枪的触发方式不一致。",
        "CLICK" => "板卡固件不支持连点，请更新固件。",
        "FORMAT" or "RANGE" => "配置格式或取值超出固件范围。",
        "VERSION" => "板卡库与本机编号表不一致，已阻止下发。",
        "ID" => "配置编号无效。",
        "EMPTY" => "板卡无法启用这套配置，请更换编号或参数。",
        "LIBRARY" or "DATA" => "板载库缺失或校验失败。",
        "CAPACITY" => "配置超出板卡支持范围。",
        "COMMAND" => "板卡固件不支持此命令。",
        "TIMEOUT" => "未收到板卡应答，请检查地址、网卡和 USB2。",
        "UUID" => "板卡标识改变，已断开。请核对设备后重新连接。",
        "VERIFY" => "板卡回读与下发配置不一致，未确认启用。",
        "TUNE_VERIFY" => "参数已变化，已显示板卡回读值。",
        "STOP" => "停止未获确认，已关闭连接并停止保活。",
        "LINK" => "通信已中断，请重新连接并手动下发。",
        _ => "板卡返回错误 " + code
    };
}

internal static partial class BoardProtocol
{
    // 仅通过下列入口生成 UDP 请求，不接受自定义报文文本。
    public static byte[] Query(uint seq) => Ascii(FormattableString.Invariant($"F2 {seq} TRACK GET"));
    public static byte[] Stop(uint seq) => Ascii(FormattableString.Invariant($"F2 {seq} STOP"));
    public static byte[] Tune(uint seq, TuneRequest request)
    {
        request.Validate();
        static string Field(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "-";
        return Ascii(FormattableString.Invariant($"F2 {seq} TUNE SET {Field(request.NoisePercent)} {Field(request.DelayMs)}"));
    }
    public static byte[] Set(uint seq,BoardProfile p,ClickProfile? click=null)
    {
        new BoardSelection(p,click).Validate();
        string frame = FormattableString.Invariant(
            $"F2 {seq} TRACK SET {p.Id} {p.Mode} {p.Dpi} {p.Yaw/1000m:0.###} {p.Pitch/1000m:0.###} {p.Ads/1000m:0.###} {p.Unit/100000000m:0.########} {p.Fov/1000m:0.###} {p.TrimX} {p.TrimY} {p.ReferenceDpi} {p.Version}");
        if (click != null) frame += FormattableString.Invariant($" CLICK {click.Rpm} {click.HoldMs} {click.LimitMs}");
        return Ascii(frame);
    }
    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);
    public static bool ValidVersion(string version) => version is {Length:8} && version.All(char.IsAsciiHexDigit);

    private static string[]? Fields(byte[] bytes,uint seq)
    {
        if (bytes.Length is < 8 or > 1472 || bytes.Any(b=>b is <32 or >126)) return null;
        var p = Encoding.ASCII.GetString(bytes).Split(' ');
        if (p.Length < 4 || p.Any(s=>s.Length==0) || p[0]!="F2" || p[1]!=seq.ToString(CultureInfo.InvariantCulture)) return null;
        if (p[2]=="ERR" && p.Length==4) throw new BoardException(p[3]);
        return p;
    }

    public static BoardReport? Parse(byte[] bytes,uint seq,bool stopping)
    {
        var p=Fields(bytes,seq);
        if (p==null) return null;
        if (p.Length!=(stopping ? 12 : 31) || p[2]!="OK" || !Guid.TryParseExact(p[3],"D",out var uuid) ||
            uuid==Guid.Empty || p[4] is not ("0" or "1") || p[5] is not ("0" or "1")) return null;
        Span<uint> numbers = stackalloc uint[31];
        for (int i=4; i<p.Length; ++i)
        {
            if (i is 12 or 14) continue;
            if (!uint.TryParse(p[i],NumberStyles.None,CultureInfo.InvariantCulture,out numbers[i])) return null;
        }
        bool enabled = p[4]=="1", attached = p[5]=="1";
        if (stopping) return enabled ? null : new BoardReport(uuid,false,attached,numbers[8],numbers[9],0,"",null);
        if (p[12]!="TRACK" || !ValidVersion(p[14]) || numbers[13]>65535 || numbers[15]>65535 ||
            numbers[27]>1 || numbers[28]>100 || numbers[29] is <1 or >10 || numbers[30]>2) return null;
        string version=p[14].ToUpperInvariant();
        BoardProfile? active = null;
        if (numbers[15]!=65535)
        {
            if (numbers[15]>=numbers[13] || !enabled || !attached) return null;
            active = new BoardProfile((int)numbers[15],version,(int)numbers[16],(int)numbers[17],
                (int)numbers[18],(int)numbers[19],(int)numbers[20],(int)numbers[21],(int)numbers[22],
                (int)numbers[23],(int)numbers[24],(int)numbers[25]);
            try { active.Validate(); } catch (InvalidDataException) { return null; }
        }
        else if (enabled) throw new BoardException("BUSY");
        else for (int i=16; i<=27; i++) if (numbers[i]!=0) return null;
        return new BoardReport(uuid,enabled,attached,numbers[8],numbers[9],(int)numbers[13],version,active,
            (int)numbers[28], (int)numbers[29], (int)numbers[30], numbers[27]==1);
    }
}
