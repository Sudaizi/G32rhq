namespace FusionDesk;

// 用户主动保存的一张新截图即可触发。没有足够把握时仅供预览，保留原图。
internal static class StableReading
{
    public static bool Reliable(Reading? frame)
    {
        if (frame?.Operator == null || frame.Conflict || frame.Fields[0].Match is not { Score: >= .86 }) return false;
        return (frame.Primary == null || Clear(1,3)) && (frame.Secondary == null || Clear(2,4));

        bool Clear(int a, int b) => frame.Fields[a].Match is {Score: >= .78} ||
            frame.Fields[b].Match is {Score: >= .78};
    }
}
