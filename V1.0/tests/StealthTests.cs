using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using FusionDesk;

internal static partial class Program
{
    private static int RunStealthTarget()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var window = new Window { Title = "FusionDesk Stealth Target", Width = 260, Height = 140 };
        var busy = new Thread(() => { while (true) Busy = unchecked(Busy + 1); }) { IsBackground = true };
        busy.Start();
        app.Run(window);
        return 0;
    }

    private static volatile int Busy;

    // 本进程伪装探针：改写自身 PEB/LDR 后发出就绪信号，等待父测试结束。
    private static int RunDisguiseProbe(string[] args)
    {
        int index = Array.IndexOf(args, "--disguise-probe");
        string token = index + 1 < args.Length ? args[index + 1] : "";
        SelfDisguise.ApplyToCurrentProcess();
        using var ready = new EventWaitHandle(false, EventResetMode.AutoReset, token);
        using var stop = new EventWaitHandle(false, EventResetMode.AutoReset, token + ".stop");
        ready.Set();
        stop.WaitOne(15000);
        return 0;
    }

    private static void TestStealth()
    {
        const string windows = @"C:\Windows";
        var service = ProcessScanner.Classify(600, "svchost", windows + @"\System32\svchost.exe", 0, false, 100, windows);
        Check(service.IsSystem && service.Reason.Length > 0, "system service excluded");
        var system32 = ProcessScanner.Classify(601, "notepad", windows + @"\System32\notepad.exe", 1, true, 100, windows);
        Check(system32.IsSystem, "Windows directory excluded");
        var self = ProcessScanner.Classify(100, "FusionDesk", @"C:\Apps\FusionDesk.exe", 1, true, 100, windows);
        Check(self.IsSystem && self.Reason == "当前程序", "self excluded");
        var selfCached = ProcessScanner.Classify(612, "SomeApp", System.IO.Path.Combine(StealthInjector.WorkerDirectory, "host", "SomeApp.exe"), 1, true, 100, windows);
        Check(selfCached.IsSystem && selfCached.Reason == "隐藏副本", "hidden copy excluded");
        var app = ProcessScanner.Classify(602, "ChatApp", @"C:\Apps\ChatApp\ChatApp.exe", 1, true, 100, windows);
        Check(!app.IsSystem && app.HasWindow, "ordinary application accepted");
        var hidden = ProcessScanner.Classify(603, "ChatApp", @"C:\Apps\ChatApp\ChatApp.exe", 1, false, 100, windows);
        Check(hidden.IsSystem, "windowless process excluded");
        var unknown = ProcessScanner.Classify(604, "ChatApp", "", 1, true, 100, windows);
        Check(unknown.IsSystem, "unreadable path excluded");
        var game = ProcessScanner.Classify(605, "RainbowSix", @"D:\SteamLibrary\steamapps\common\Rainbow Six Siege\RainbowSix.exe", 1, true, 100, windows);
        Check(game.IsSystem && game.Reason == "游戏或启动器", "installed game excluded");
        var shipping = ProcessScanner.Classify(606, "DeltaForceClient-Win64-Shipping", @"D:\Apps\DeltaForce\DeltaForceClient-Win64-Shipping.exe", 1, true, 100, windows);
        Check(shipping.IsSystem && shipping.Reason == "游戏或启动器", "unreal shipping game excluded");
        var launcher = ProcessScanner.Classify(607, "Steam", @"C:\Program Files (x86)\Steam\Steam.exe", 1, true, 100, windows);
        Check(launcher.IsSystem && launcher.Reason == "游戏或启动器", "game launcher excluded");
        var ace = ProcessScanner.Classify(608, "SGuard64", @"C:\Program Files\AntiCheatExpert\SGuard64.exe", 1, true, 100, windows);
        Check(ace.IsSystem && ace.Reason == "反作弊相关", "ACE excluded");
        var eac = ProcessScanner.Classify(609, "EasyAntiCheat_EOS", @"C:\Program Files (x86)\EasyAntiCheat_EOS\EasyAntiCheat_EOS.exe", 1, true, 100, windows);
        Check(eac.IsSystem && eac.Reason == "反作弊相关", "EasyAntiCheat excluded");
        var be = ProcessScanner.Classify(610, "BEService_x64", @"C:\Program Files (x86)\Common Files\BattlEye\BEService_x64.exe", 1, true, 100, windows);
        Check(be.IsSystem && be.Reason == "反作弊相关", "BattlEye excluded");
        var live = ProcessScanner.Scan();
        Check(live.Any(e => e.Pid == Environment.ProcessId && e.IsSystem), "live scan excludes self");
        using (var trayIcon = SelfDisguise.HostTrayIcon())
            Check(trayIcon.Width > 0, "host tray icon available");
        Check(SelfDisguise.HostWindowIcon() != null, "host window icon available");
        string hostCopy = Path.Combine(Path.GetTempPath(), "FusionDesk.Tests.HostIcon." + Guid.NewGuid().ToString("N") + ".exe");
        try
        {
            File.Copy(Environment.ProcessPath!, hostCopy, true);
            Check(SelfDisguise.PatchHostIcon(hostCopy, Environment.ProcessPath!), "host exe icon patched");
            using var patchedIcon = System.Drawing.Icon.ExtractAssociatedIcon(hostCopy);
            Check(patchedIcon != null && patchedIcon.Width > 0, "patched host exe icon readable");
            Check(IsSignedByWindows(hostCopy), "patched host exe signed");
        }
        finally { try { File.Delete(hostCopy); } catch (IOException) { } }

        // 用本测试程序另开一个带窗口的普通应用，作为真实注入目标。
        var start = new ProcessStartInfo(Environment.ProcessPath!, "--stealth-target") { UseShellExecute = false };
        using var target = Process.Start(start)!;
        int? workerPid = null;
        try
        {
            for (int i = 0; i < 200; i++)
            {
                target.Refresh();
                if (target.MainWindowHandle != IntPtr.Zero) break;
                Thread.Sleep(50);
            }
            Check(target.MainWindowHandle != IntPtr.Zero, "target window");
            var candidate = ProcessScanner.Scan().FirstOrDefault(e => e.Pid == target.Id);
            Check(candidate is { IsSystem: false }, "target classified as ordinary application");

            int threadsBefore = target.Threads.Count;
            InjectionResult result = StealthInjector.Inject(target.Id, new StealthOptions());
            Check(result.Ok, "manual map inject: " + result.Message);
            Check(result.ModuleBase != 0, "module base");
            Check(result.Method == "hijack", "thread hijack preferred: " + result.Message);
            Check(StealthInjector.IsModuleHidden(target.Id, result.ModuleBase), "module not in PEB module list");
            Check(StealthInjector.HeadersErased(target.Id, result.ModuleBase), "PE headers erased");
            target.Refresh();
            Check(target.Threads.Count == threadsBefore, $"hijack leaves thread count unchanged ({threadsBefore} -> {target.Threads.Count})");
            AuditReport injectionAudit = StealthAudit.InspectInjection(target.Id, result.ModuleBase);
            Check(injectionAudit.Findings.Where(f => f.Name is "PEB 模块链" or "镜像 PE 头" or "隐藏线程" or "私有可执行内存").All(f => !f.Suspicious),
                "payload audit not suspicious");
            Console.WriteLine("Injection audit  " + string.Join(" | ", injectionAudit.Findings.Select(f => $"{f.Name}={f.Value}{(f.Suspicious ? "[!]" : "")}")));
            Check(result.WorkerPid != 0 && result.WorkerPid != target.Id, "hidden worker started: " + result.Message);
            workerPid = result.WorkerPid;
            using (Process worker = Process.GetProcessById(result.WorkerPid))
            {
                Check(worker.ProcessName == "RuntimeBroker", "worker disguised as RuntimeBroker");
                Check(worker.MainWindowHandle == IntPtr.Zero, "worker has no window");
            }
            Check(StealthInjector.GetParentPid(result.WorkerPid) == target.Id, "worker parent spoofed to target");
            string command = "";
            for (int i = 0; i < 40; i++)
            {
                command = StealthInjector.ReadPebCommandLine(result.WorkerPid);
                if (command.Contains(@"C:\Windows\System32\RuntimeBroker.exe")) break;
                Thread.Sleep(50);
            }
            Check(command.Contains(@"C:\Windows\System32\RuntimeBroker.exe"), "worker command line disguised: " + command);
            string ldr = "";
            for (int i = 0; i < 40; i++)
            {
                ldr = StealthInjector.ReadPebMainModuleName(result.WorkerPid);
                if (ldr == SelfDisguise.DisplayImagePath) break;
                Thread.Sleep(50);
            }
            Check(ldr == SelfDisguise.DisplayImagePath, "worker LDR main module disguised: " + ldr);
            Check(File.Exists(StealthInjector.EnsureWorker()), "worker extracted to cache");
            Check(IsSignedByWindows(StealthInjector.EnsureWorker()), "worker Authenticode signed");

            // 自注入：主进程自身也注入载荷，不新增线程、不拉工作子进程、擦除镜像 PE 头。
            int spinStop = 0, spinReady = 0;
            var spinner = new Thread(() =>
            {
                Volatile.Write(ref spinReady, 1);
                int spin = 0;
                while (Volatile.Read(ref spinStop) == 0) { spin = unchecked(spin + 1); Thread.SpinWait(10); }
            }) { IsBackground = true };
            spinner.Start();
            while (Volatile.Read(ref spinReady) == 0) Thread.Sleep(1);
            Thread.Sleep(20);
            InjectionResult selfInject;
            try { selfInject = Task.Run(() => StealthInjector.Inject(Environment.ProcessId, new StealthOptions { HideChild = false })).GetAwaiter().GetResult(); }
            finally { Volatile.Write(ref spinStop, 1); spinner.Join(1000); }
            Check(selfInject.Ok && selfInject.Method == "hijack" && selfInject.WorkerPid == 0, "self inject: " + selfInject.Message);
            Check(StealthInjector.IsModuleHidden(Environment.ProcessId, selfInject.ModuleBase), "self payload not in module list");
            Check(StealthInjector.HeadersErased(Environment.ProcessId, selfInject.ModuleBase), "self payload PE header erased");

            // 本进程隐藏：在子进程内改写 PEB/LDR，父进程用反作弊视角检查。
            string token = "FusionDesk.Tests.Disguise." + Guid.NewGuid().ToString("N");
            using var ready = new EventWaitHandle(false, EventResetMode.AutoReset, token);
            using var stop = new EventWaitHandle(false, EventResetMode.AutoReset, token + ".stop");
            using var probe = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--disguise-probe {token}") { UseShellExecute = false })!;
            try
            {
                Check(ready.WaitOne(10000), "disguise probe ready");
                AuditReport selfAudit = StealthAudit.InspectProcess(probe.Id);
                Check(StealthInjector.ReadPebImagePath(probe.Id) == SelfDisguise.DisplayImagePath, "PEB image path disguised");
                Check(StealthInjector.ReadPebCommandLine(probe.Id) == SelfDisguise.DisplayCommandLine, "PEB command line disguised");
                Check(StealthInjector.ReadPebMainModuleName(probe.Id) == SelfDisguise.DisplayImagePath, "LDR main module disguised");
                Check(selfAudit.Findings.Where(f => f.Name is "PEB 映像路径" or "PEB 命令行" or "LDR 主模块").All(f => !f.Suspicious),
                    "self audit PEB/LDR not suspicious");
                Console.WriteLine("Self audit  " + string.Join(" | ", selfAudit.Findings.Select(f => $"{f.Name}={f.Value}{(f.Suspicious ? "[!]" : "")}")));
            }
            finally
            {
                stop.Set();
                if (!probe.WaitForExit(3000)) probe.Kill();
            }

            target.Kill();
            target.WaitForExit(3000);
            bool exited = false;
            for (int i = 0; i < 60; i++)
            {
                try { using Process worker = Process.GetProcessById(result.WorkerPid); exited = worker.HasExited; }
                catch (ArgumentException) { exited = true; }
                if (exited) break;
                Thread.Sleep(50);
            }
            Check(exited, "worker exits with host");
            Console.WriteLine($"Stealth: {candidate!.Name} PID {target.Id} injected, module 0x{result.ModuleBase:X}, " +
                $"hidden worker PID {result.WorkerPid} (RuntimeBroker, PPID {target.Id})");
        }
        finally
        {
            if (workerPid is int pid)
            {
                try { using Process worker = Process.GetProcessById(pid); if (!worker.HasExited) worker.Kill(); }
                catch (ArgumentException) { }
            }
            if (!target.HasExited) { target.Kill(); target.WaitForExit(2000); }
        }
    }

    private static bool IsSignedByWindows(string path)
    {
        try
        {
            using var cert = System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(path);
            return cert.Subject.Contains("Microsoft Windows", StringComparison.Ordinal);
        }
        catch (Exception) { return false; }
    }
}
