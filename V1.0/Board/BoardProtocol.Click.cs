using System;
using System.Globalization;
using System.IO;

namespace FusionDesk.Board;

internal static partial class BoardProtocol
{
    public static byte[] QueryClick(uint seq) => Ascii(FormattableString.Invariant($"F2 {seq} CLICK GET"));
    public static byte[] QueryTiming(uint seq) => Ascii(FormattableString.Invariant($"F2 {seq} CLICK TIMING"));
    public static byte[] ClickOff(uint seq) => Ascii(FormattableString.Invariant($"F2 {seq} CLICK OFF"));

    public static byte[] SetClick(uint seq,ClickProfile p)
    {
        p.Validate();
        return Ascii(FormattableString.Invariant($"F2 {seq} CLICK SET {p.Mode} {p.Rpm} {p.HoldMs} {p.LimitMs}"));
    }

    private static bool ReadNumbers(byte[] bytes,uint seq,string label,Span<uint> fields)
    {
        var tokens=Fields(bytes,seq);
        if (tokens==null || tokens.Length!=fields.Length+3 || tokens[2]!=label) return false;
        for (int i=0;i<fields.Length;i++)
            if (!uint.TryParse(tokens[i+3],NumberStyles.None,CultureInfo.InvariantCulture,out fields[i])) return false;
        return true;
    }

    public static ClickReport? ParseClick(byte[] bytes,uint seq)
    {
        Span<uint> n=stackalloc uint[8];
        if (!ReadNumbers(bytes,seq,"CLICK",n) || n[0]>1 || n[1]>1 || n[5]>1 || n[6]>n[5]) return null;
        if (n[0]==0)
        {
            foreach (uint value in n) if (value!=0) return null;
            return ClickReport.Off;
        }
        var profile=new ClickProfile((int)n[1],(int)n[2],(int)n[3],(int)n[4]);
        try { profile.Validate(); } catch (InvalidDataException) { return null; }
        return new(profile,n[5]==1,n[6]==1,n[7]);
    }

    public static ClickTiming? ParseTiming(byte[] bytes,uint seq)
    {
        Span<uint> n=stackalloc uint[3];
        if (!ReadNumbers(bytes,seq,"TIMING",n)) return null;
        // USB 忙时实际间隔可以超过板卡计划的最大值。
        if (n[0]==0 ? n[1]!=0 || n[2]!=0 : n[0] is <80 or >60000 || n[1]<n[0] || n[1]>n[0]+8) return null;
        return new(n[0],n[1],n[2]);
    }
}
