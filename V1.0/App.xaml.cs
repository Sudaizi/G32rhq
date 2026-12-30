using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace FusionDesk;

public partial class App : Application
{
    private Mutex? single;
    private EventWaitHandle? restore;
    private RegisteredWaitHandle? listener;
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // 检查发布包内的 WPF 资源与原生 OCR 依赖，不显示界面或接触用户配置。
        if (e.Args is ["--self-test"])
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                var window = new MainWindow(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
                await window.Vision.Demo();
                var result = window.Vision.Current;
                window.RequestExit();
                Shutdown(result is { Operator.Id: "ASH", Primary:"R4-C", Secondary:"5.7 USG" } ? 0 : 2);
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); Shutdown(3); }
            return;
        }
        SelfDisguise.EnsureSignerTrusted();
        string? handoffToken = null;
        int disguisedAt = Array.IndexOf(e.Args, SelfDisguise.DisguisedFlag);
        if (disguisedAt >= 0 && disguisedAt + 1 < e.Args.Length) handoffToken = e.Args[disguisedAt + 1];
        bool hideSelf = e.Args.Contains(SelfDisguise.HideSelfFlag);
        if (handoffToken != null) SelfDisguise.MarkHandoffPending();

        single = new Mutex(true, SelfDisguise.WorkspaceMutexName, out bool first);
        // 交接时旧进程在副本启动前释放互斥量；副本稍等片刻即可接管。
        if (!first && handoffToken != null)
        {
            try { first = single.WaitOne(5000); }
            catch (AbandonedMutexException) { first = true; }
        }
        restore = new EventWaitHandle(false,EventResetMode.AutoReset,SelfDisguise.RestoreEventName,out bool created);
        if (!first)
        {
            if (!created) restore.Set();
            else MessageBox.Show("Fusion Desk 已在运行，请先退出旧版本。", "Fusion Desk");
            Shutdown();
            return;
        }
        try
        {
            var main = new MainWindow();
            MainWindow = main;
            if (SelfDisguise.IsDisguised) main.ApplyDisguisedTitle();
            listener = ThreadPool.RegisterWaitForSingleObject(restore,(_,_) =>
            {
                if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(main.RestoreWindow));
            },null,Timeout.Infinite,false);
            main.Show();
            if (handoffToken != null)
            {
                SelfDisguise.CompleteHandoff(handoffToken);
                if (SelfDisguise.IsDisguised) main.ApplyDisguisedTitle();
            }
            else if (hideSelf)
            {
                _ = Dispatcher.BeginInvoke(new Action(main.HideOwnProcess), DispatcherPriority.ApplicationIdle);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show("启动失败，请检查配置目录和运行环境。\n" + ex.GetBaseException().Message,
                "Fusion Desk", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }
    internal void ReleaseSingleInstance()
    {
        if (single == null) return;
        try { single.ReleaseMutex(); }
        catch (ApplicationException) { }
        single.Dispose();
        single = null;
    }
    internal void ReacquireSingleInstance()
    {
        if (single != null) return;
        single = new Mutex(true, SelfDisguise.WorkspaceMutexName, out _);
    }
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        if (MainWindow is MainWindow main) main.CloseToTray=false;
        base.OnSessionEnding(e);
    }
    protected override void OnExit(ExitEventArgs e)
    {
        listener?.Unregister(null);
        restore?.Dispose();
        single?.Dispose();
        base.OnExit(e);
    }
}
