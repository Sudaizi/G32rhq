using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace FusionDesk;

public sealed record AuditFinding(string Name, string Value, bool Suspicious, string Note = "");

public sealed record AuditReport(string Scope, int Pid, IReadOnlyList<AuditFinding> Findings)
{
    public int SuspiciousCount => Findings.Count(finding => finding.Suspicious);
    public bool Clean => SuspiciousCount == 0;
    public string Summary => Clean ? $"{Scope}：未发现可疑项" : $"{Scope}：{SuspiciousCount} 项可疑";
}

// 自检：模拟 ACE / EasyAntiCheat / BattlEye 常见的用户态扫描项，检查本进程伪装与注入载荷是否还会被识别。
// 仅覆盖用户态可见信息；内核驱动能读取的 EPROCESS / VAD 细节不在范围内。
internal static class StealthAudit
{
    public static AuditReport InspectProcess(int pid)
    {
        var findings = new List<AuditFinding>();
        string name = "", window = "";
        try
        {
            using Process process = Process.GetProcessById(pid);
            name = process.ProcessName;
            window = process.MainWindowTitle;
        }
        catch (Exception) { }
        bool nameExposed = name.Length == 0 || name.Contains("fusion", StringComparison.OrdinalIgnoreCase);
        findings.Add(new("进程名", name, nameExposed, nameExposed ? "进程名直接暴露 FusionDesk" : ""));

        string image = StealthInjector.ReadPebImagePath(pid);
        bool imageExposed = image.Length == 0 || ContainsFusion(image) || image.Contains("caches", StringComparison.OrdinalIgnoreCase);
        findings.Add(new("PEB 映像路径", image, imageExposed, imageExposed ? "PEB ImagePathName 仍暴露原路径" : ""));

        string command = StealthInjector.ReadPebCommandLine(pid);
        bool commandExposed = command.Length == 0 || ContainsFusion(command) || command.Contains("caches", StringComparison.OrdinalIgnoreCase) ||
            command.Contains(SelfDisguise.DisguisedFlag, StringComparison.OrdinalIgnoreCase);
        findings.Add(new("PEB 命令行", command, commandExposed, commandExposed ? "命令行仍暴露 FusionDesk/缓存目录" : ""));

        string module = StealthInjector.ReadPebMainModuleName(pid);
        bool moduleExposed = module.Length == 0 || ContainsFusion(module) || module.Contains("caches", StringComparison.OrdinalIgnoreCase);
        findings.Add(new("LDR 主模块", module, moduleExposed, moduleExposed ? "模块链仍显示真实文件名" : ""));

        string real = RealImagePath(pid);
        bool realExposed = ContainsFusion(real);
        findings.Add(new("真实映像路径", real, realExposed,
            realExposed ? "" : real.Contains("caches", StringComparison.OrdinalIgnoreCase) ? "映像文件仍位于隐藏缓存目录（用户态无法改写）" : ""));

        findings.Add(new("窗口标题", window, ContainsFusion(window), ContainsFusion(window) ? "标题仍含 Fusion Desk" : ""));

        int parentPid = StealthInjector.GetParentPid(pid);
        string parent = "";
        if (parentPid > 0)
        {
            try { using Process process = Process.GetProcessById(parentPid); parent = process.ProcessName; }
            catch (Exception) { }
        }
        findings.Add(new("父进程", parent.Length == 0 ? $"PID {parentPid}（已退出）" : $"{parent}（PID {parentPid}）", parent.Length == 0,
            parent.Length == 0 ? "父进程已退出，容易被进程树分析注意" : ""));
        return new("进程伪装", pid, findings);
    }

    public static AuditReport InspectInjection(int pid, ulong moduleBase)
    {
        var findings = new List<AuditFinding>();
        bool hidden = StealthInjector.IsModuleHidden(pid, moduleBase);
        findings.Add(new("PEB 模块链", hidden ? "不包含注入模块" : $"包含 0x{moduleBase:X}", !hidden,
            hidden ? "" : "EnumProcessModules / Toolhelp 可见注入模块"));
        bool erased = StealthInjector.HeadersErased(pid, moduleBase);
        findings.Add(new("镜像 PE 头", erased ? "MZ/PE 已清零" : "仍为 MZ", !erased, erased ? "" : "内存扫描器可按 MZ 定位载荷"));

        int hiddenThreads = 0;
        try
        {
            using Process process = Process.GetProcessById(pid);
            foreach (ProcessThread thread in process.Threads)
                if (IsThreadHidden(thread.Id)) hiddenThreads++;
        }
        catch (Exception) { }
        findings.Add(new("隐藏线程", hiddenThreads.ToString(), hiddenThreads > 0,
            hiddenThreads > 0 ? "存在 ThreadHideFromDebugger 线程，反作弊可能关注" : ""));

        MemoryScan memory = ScanPrivateExecutable(pid);
        findings.Add(new("私有可执行内存", $"{memory.PrivateExecutable} 个区域", memory.MzRegions > 0,
            memory.MzRegions > 0 ? $"其中 {memory.MzRegions} 个区域带 MZ 头" : "无 MZ 头，外观与 JIT 代码一致"));
        findings.Add(new("RWX 区域", memory.Rwx.ToString(), false, memory.Rwx > 0 ? "目标自身已有 RWX 区域（仅供参考）" : ""));
        return new("注入载荷", pid, findings);
    }

    private static bool ContainsFusion(string text) => text.Contains("fusion", StringComparison.OrdinalIgnoreCase);

    public static string RealImagePath(int pid)
    {
        IntPtr process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process == IntPtr.Zero) return "";
        try
        {
            var buffer = new StringBuilder(1024);
            uint size = (uint)buffer.Capacity;
            return QueryFullProcessImageNameW(process, 0, buffer, ref size) ? buffer.ToString(0, (int)size) : "";
        }
        finally { CloseHandle(process); }
    }

    public static bool IsThreadHidden(int threadId)
    {
        IntPtr thread = OpenThread(0x0040, false, (uint)threadId);
        if (thread == IntPtr.Zero) return false;
        try
        {
            byte hidden = 0;
            return NtQueryInformationThread(thread, 0x11, out hidden, 1, out _) >= 0 && hidden != 0;
        }
        finally { CloseHandle(thread); }
    }

    private readonly record struct MemoryScan(int PrivateExecutable, int MzRegions, int Rwx);

    private static MemoryScan ScanPrivateExecutable(int pid)
    {
        var result = new MemoryScan(0, 0, 0);
        IntPtr process = OpenProcess(0x0400 | 0x0010, false, pid);
        if (process == IntPtr.Zero) return result;
        try
        {
            ulong address = 0;
            while (address < 0x7FFFFFFF0000UL && VirtualQueryEx(process, (IntPtr)address, out MEMORY_BASIC_INFORMATION info,
                (nuint)Marshal.SizeOf<MEMORY_BASIC_INFORMATION>()) != 0)
            {
                ulong baseAddress = (ulong)info.BaseAddress.ToInt64();
                ulong size = (ulong)info.RegionSize;
                if (size == 0) break;
                if (info.State == 0x1000 && info.Type == 0x20000) // MEM_COMMIT && MEM_PRIVATE
                {
                    uint protection = info.Protect & 0xFF;
                    bool executable = protection is 0x10 or 0x20 or 0x40 or 0x80;
                    if (executable)
                    {
                        result = result with { PrivateExecutable = result.PrivateExecutable + 1 };
                        if ((info.Protect & 0x100) != 0) result = result with { Rwx = result.Rwx + 1 };
                        byte[] head = new byte[2];
                        if (ReadProcessMemory(process, info.BaseAddress, head, 2, out nuint read) && read == 2 &&
                            head[0] == (byte)'M' && head[1] == (byte)'Z')
                            result = result with { MzRegions = result.MzRegions + 1 };
                    }
                }
                address = baseAddress + size;
            }
        }
        finally { CloseHandle(process); }
        return result;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenThread(uint access, bool inheritHandle, uint threadId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr process, IntPtr address, byte[] buffer, nuint size, out nuint read);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nuint VirtualQueryEx(IntPtr process, IntPtr address, out MEMORY_BASIC_INFORMATION info, nuint length);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationThread(IntPtr thread, int informationClass, out byte value, int length, out int returnLength);

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORY_BASIC_INFORMATION
    {
        public IntPtr BaseAddress;
        public IntPtr AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public ushort Padding;
        public nuint RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
        public uint Padding2;
    }
}
