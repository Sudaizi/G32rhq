using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace FusionDesk;

public sealed record ProcessEntry(int Pid, string Name, string Path, int SessionId, bool HasWindow, bool IsSystem, string Reason)
{
    public string PidText => "PID " + Pid;
    public string SessionText => "会话 " + SessionId;
}

// 枚举进程并区分系统组件与普通应用（跳过系统、游戏与反作弊进程）。只有普通应用才会进入注入候选。
internal static class ProcessScanner
{
    private static readonly HashSet<string> SystemNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "Memory Compression", "Secure System", "smss", "csrss", "wininit", "services",
        "lsass", "winlogon", "fontdrvhost", "dwm", "spoolsv", "svchost", "taskhostw", "sihost", "conhost", "dllhost",
        "RuntimeBroker", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "SearchIndexer", "TextInputHost",
        "ApplicationFrameHost", "backgroundTaskHost", "LockApp", "UserInit", "LogonUI", "explorer", "ctfmon", "audiodg",
        "MsMpEng", "NisSrv", "SecurityHealthService", "SecurityHealthSystray", "WmiPrvSE", "WidgetService", "Widgets"
    };

    // 反作弊客户端、服务与驱动配套进程：不注入，避免在其眼皮底下留下痕迹。
    private static readonly string[] AntiCheatTokens =
    {
        "anticheat", "anti-cheat", "easyanticheat", "startprotectedgame", "battleye", "beservice", "beclient",
        "sguard", "ace-base", "ace-guard", "ace-tray", "aceservice", "vanguard", "vgc", "nprotect", "gameguard",
        "gamemon", "xigncode", "faceit", "hackshield", "denuvo", "mhyprot"
    };

    // 游戏安装目录与常见启动平台：不注入游戏本体和启动器。
    private static readonly string[] GamePathTokens =
    {
        @"\steamapps\", @"\steam\", @"\epic games\", @"\wegame\", @"\riot games\", @"\battle.net\", @"\ubisoft game launcher\",
        @"\ea games\", @"\origin games\", @"\gog galaxy\", @"\gog games\", @"\xboxgames\", @"\games\", @"\game\", @"\minecraft\",
        @"\tencent games\"
    };

    private static readonly string[] GameNameTokens =
    {
        "steam", "wegame", "epicgames", "epicwebhelper", "riotclient", "battle.net", "ubisoftconnect", "uplay", "eadesktop",
        "ealauncher", "eaapp", "goggalaxy", "galaxyclient", "xboxpcapp", "gamebar"
    };

    public static ProcessEntry Classify(int pid, string name, string path, int sessionId, bool hasWindow, int selfPid, string windowsDirectory)
    {
        bool system = IsSystem(pid, name, path, sessionId, hasWindow, selfPid, windowsDirectory, out string reason);
        return new ProcessEntry(pid, name, path, sessionId, hasWindow, system, reason);
    }

    public static bool IsSystem(int pid, string name, string path, int sessionId, bool hasWindow, int selfPid, string windowsDirectory, out string reason)
    {
        if (pid <= 4) { reason = "内核进程"; return true; }
        if (pid == selfPid) { reason = "当前程序"; return true; }
        if (IsUnder(path, StealthInjector.WorkerDirectory)) { reason = "隐藏副本"; return true; }
        if (sessionId == 0) { reason = "服务会话"; return true; }
        if (SystemNames.Contains(name)) { reason = "系统组件"; return true; }
        if (string.IsNullOrEmpty(path)) { reason = "路径不可读"; return true; }
        if (IsUnder(path, windowsDirectory)) { reason = "Windows 目录"; return true; }
        if (ContainsToken(name + "|" + path, AntiCheatTokens)) { reason = "反作弊相关"; return true; }
        if (IsGame(name, path)) { reason = "游戏或启动器"; return true; }
        if (!hasWindow) { reason = "无可见窗口"; return true; }
        reason = "";
        return false;
    }

    private static bool IsGame(string name, string path)
    {
        string file = Path.GetFileNameWithoutExtension(path);
        if (file.EndsWith("-Shipping", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.Equals("Game", StringComparison.OrdinalIgnoreCase)) return true;
        if (ContainsToken(path.Replace('/', '\\'), GamePathTokens)) return true;
        return ContainsToken(name + "|" + file, GameNameTokens);
    }

    private static bool ContainsToken(string text, string[] tokens)
    {
        foreach (string token in tokens)
            if (text.Contains(token, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static bool IsUnder(string path, string folder)
    {
        if (string.IsNullOrEmpty(folder)) return false;
        string root = Path.TrimEndingDirectorySeparator(folder);
        return path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
               path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<ProcessEntry> Scan(int selfPid = 0)
    {
        if (selfPid == 0) selfPid = Environment.ProcessId;
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var result = new List<ProcessEntry>();
        foreach (Process process in Process.GetProcesses())
        {
            try
            {
                string name = process.ProcessName;
                string path = "";
                try { path = process.MainModule?.FileName ?? ""; }
                catch (Win32Exception) { }
                catch (InvalidOperationException) { }
                bool window;
                try { window = process.MainWindowHandle != IntPtr.Zero; } catch { window = false; }
                int session;
                try { session = process.SessionId; } catch { session = -1; }
                result.Add(Classify(process.Id, name, path, session, window, selfPid, windows));
            }
            catch (Exception) { }
            finally { process.Dispose(); }
        }
        return result.OrderBy(e => e.IsSystem)
                     .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(e => e.Pid)
                     .ToArray();
    }
}
