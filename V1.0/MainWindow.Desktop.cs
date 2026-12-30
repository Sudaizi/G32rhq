using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using FusionDesk.Views;
using Forms = System.Windows.Forms;

namespace FusionDesk;

public partial class MainWindow
{
    private string localFolder = "", defaultCache = "", nvidiaFolder = "";
    private IEnumerable<string> documentFolders = [];
    private DesktopOptions options = new();
    private readonly DispatcherTimer optionsTimer = new() { Interval=TimeSpan.FromMilliseconds(320) };
    private readonly RecognitionAudio audio = new();
    private ScreenshotInbox? inbox;
    private Forms.NotifyIcon? tray;
    private bool desktopEnabled, servicesReady, stopped, exitRequested, shownTip;
    private string? initialWarning;
    private string imageStatus = "";

    internal WeaponShortcuts Keys { get; private set; } = null!;
    internal DesktopOptions Options => options;
    internal bool CloseToTray { get; set; }
    internal bool Watching => inbox != null;
    internal Forms.ContextMenuStrip? TrayMenu => tray?.ContextMenuStrip;
    internal event Action<AudioCue>? AudioRequested;

    private void InitializeDesktop(string configFolder,IEnumerable<string> documents,bool desktop,Func<int,bool>? readKey)
    {
        desktopEnabled = desktop;
        localFolder = configFolder;
        documentFolders = documents;
        defaultCache = desktop ? AppContext.BaseDirectory : Path.Combine(configFolder,"cache");
        nvidiaFolder = desktop ? DesktopOptions.NvidiaDirectory() : "";
        options = DesktopOptions.Load(localFolder,out initialWarning);
        Sense.ConfigureCopies(NewLocator(),options.CopyInterval);
        Sense.CopyStatus += text => Preferences.CopyStatus.Text = text;
        Keys = new WeaponShortcuts(this,readKey);
        Keys.Selected += secondary =>
        {
            if (!stopped && options.GlobalKeys && IsEnabled) Loadouts.SelectWeapon(secondary);
        };
        Keys.ToggleRequested += async () =>
        {
            if (!stopped && IsEnabled && options.PowerKey!=System.Windows.Input.Key.None)
                await Device.ToggleAsync();
        };
        optionsTimer.Tick += (_,_) => SaveOptions();
        Device.SyncPreference += enabled => ChangeOptions(options with {SyncChanges=enabled});
        Preferences.Changed += ChangeOptions;
        Preferences.NvidiaSelected += folder =>
        {
            nvidiaFolder = folder;
            ChangeOptions(options with { ImageDirectory="",WatchImages=true });
        };
        Preferences.Message += Notify;
        Preferences.PreviewAudio += () =>
        {
            if (options.Volume==0 || !options.Announce && !options.Beep) { Notify("请开启提示音或播报，并调高音量。"); return; }
            PlayFeedback(catalog.Get(Manager.Data.Current));
        };
        Vision.OpenSettings += () => SettingsTab.IsChecked = true;
        Vision.WatchChanged += () =>
        {
            if (Vision.Watch.IsChecked==true && options.ImageFolder(nvidiaFolder).Length==0)
            {
                Vision.Watch.IsChecked=false;
                SettingsTab.IsChecked=true;
                Notify("先选择外部工具的截图目录。");
                return;
            }
            ChangeOptions(options with { WatchImages=Vision.Watch.IsChecked==true, ApplyImages=Vision.AutoApply.IsChecked==true });
        };
        Vision.Recognized += PlayFeedback;
        audio.Failed += text =>
        {
            if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(() => { if (!stopped) Notify(text); }));
        };
    }

    private GameSettingsLocator NewLocator() => new(localFolder,documentFolders,options.CacheFolder(defaultCache));

    private async void StartDesktop(object sender,RoutedEventArgs e)
    {
        if (servicesReady || stopped) return;
        servicesReady=true;
        var initialCopy = Sense.FindFilesAsync();
        if (desktopEnabled) CreateTray();
        UpdateOptions(null);
        if (initialWarning != null) Notify(initialWarning);
        await initialCopy;
        if (desktopEnabled && options.HideSelf && !SelfDisguise.IsDisguised)
        {
            // 交接成功后旧进程退出，由隐藏副本在新进程里自动注入，避免重复注入。
            if (SelfDisguise.HandoffAttempted || await HideOwnProcessAsync()) return;
        }
        if (desktopEnabled && options.AutoInject) Stealth.AutoInjectOne();
    }

    internal void ChangeOptions(DesktopOptions next)
    {
        if (stopped) return;
        var old = options;
        if (next.CacheDirectory != old.CacheDirectory)
        {
            try { new GameSettingsCache(next.CacheFolder(defaultCache)).CheckDestination(); }
            catch (Exception ex) when (GameSettingsLocator.FileError(ex))
            {
                Preferences.Bind(old,defaultCache,nvidiaFolder);
                Notify("无法写入新的副本目录，已保留原目录和参数。");
                return;
            }
        }
        options = next;
        UpdateOptions(old);
        if (next == old) return;
        optionsTimer.Stop();
        optionsTimer.Start();
    }

    private void UpdateOptions(DesktopOptions? old)
    {
        Preferences.Bind(options,defaultCache,nvidiaFolder);
        Stealth.SetAutoHide(options.HideSelf);
        Stealth.SetAutoInject(options.AutoInject);
        Keys.Configure(desktopEnabled,options.GlobalKeys,options.PowerKey);
        string shortcut=options.PowerKey==System.Windows.Input.Key.None ? "" : WeaponShortcuts.Label(options.PowerKey);
        Device.SetShortcut(shortcut);
        Loadouts.KeysHint.Text = (shortcut.Length==0 ? "" : shortcut+"  总开关      ")+
            (options.GlobalKeys ? "1  主武器    ·    2  副武器" : "按干员和武器自动保存");
        KeysToggle.Content = options.GlobalKeys ? "停用全局切换    1 / 2" : "启用全局切换    1 / 2";
        PanelToggle.Content = options.ShowOverlay ? "隐藏左上角状态窗" : "显示左上角状态窗";
        if (desktopEnabled) ShowPanel(options.ShowOverlay);

        if (old != null && (old.CacheDirectory!=options.CacheDirectory || old.CopyInterval!=options.CopyInterval))
        {
            Sense.ConfigureCopies(NewLocator(),options.CopyInterval);
            if (old.CacheDirectory!=options.CacheDirectory || Sense.IniFiles.Items.Count==0)
                _ = Sense.FindFilesAsync();
        }
        string folder = options.ImageFolder(nvidiaFolder);
        if (inbox!=null && (!options.WatchImages || !inbox.Folder.Equals(Path.TrimEndingDirectorySeparator(folder),StringComparison.OrdinalIgnoreCase)))
            StopInbox();
        if (options.WatchImages && folder.Length!=0)
        {
            if (inbox==null)
            {
                try
                {
                    inbox = new ScreenshotInbox(folder,options.RemoveImages,Vision.ProcessScreenshot,ShowImageStatus);
                    inbox.Interrupted += () => ChangeOptions(options with { WatchImages=false });
                    imageStatus = "正在监听新截图，已存在的图片不受影响。";
                }
                catch (Exception e) when (GameSettingsLocator.FileError(e))
                { imageStatus = "截图目录不可用，请重新选择。"; }
            }
            else inbox.RemoveRecognized=options.RemoveImages;
        }
        else imageStatus = folder.Length==0 ? "请选择截图目录，或在 NVIDIA 中设置保存位置。" : "已暂停监听，仍可手动导入图片。";
        ShowImageStatus(imageStatus);
    }

    private void ShowImageStatus(string status)
    {
        imageStatus = status;
        Preferences.WatchState(status,Watching);
        Vision.ShowSource(options.ImageFolder(nvidiaFolder),Watching,options.ApplyImages,status);
    }

    private void StopInbox()
    {
        inbox?.Dispose();
        inbox=null;
    }

    private void SaveOptions()
    {
        if (!optionsTimer.IsEnabled) return;
        optionsTimer.Stop();
        try { options.Save(localFolder); }
        catch (Exception ex) when (GameSettingsLocator.FileError(ex)) { Notify("运行设置保存失败，请检查本机配置目录。"); }
    }

    private void PlayFeedback(OperatorInfo op)
    {
        if (stopped) return;
        var cue = AudioCue.From(op,options);
        if (cue.Volume==0 || !cue.Tone && cue.Text=="") return;
        AudioRequested?.Invoke(cue);
        if (desktopEnabled) audio.Play(cue);
    }

    private void ShowPanel(bool show)
    {
        if (!show) { statusWindow?.Close(); return; }
        if (statusWindow!=null)
        {
            statusWindow.SetPosition(options.OverlayX,options.OverlayY);
            return;
        }
        statusWindow = new StatusWindow();
        statusWindow.SetPosition(options.OverlayX,options.OverlayY);
        statusWindow.Closed += (_,_) =>
        {
            statusWindow = null;
            if (!stopped && options.ShowOverlay) ChangeOptions(options with { ShowOverlay=false });
        };
        RefreshPanel();
        statusWindow.Show();
    }

    private void TogglePanel(object sender,RoutedEventArgs e)
    {
        ConfigMenu.IsOpen = false;
        ChangeOptions(options with { ShowOverlay=!options.ShowOverlay });
    }

    private void ToggleKeys(object sender,RoutedEventArgs e)
    {
        ConfigMenu.IsOpen = false;
        ChangeOptions(options with { GlobalKeys=!options.GlobalKeys });
    }

    private void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(SelfDisguise.IsDisguised ? "打开 Runtime Broker" : "打开 Fusion Desk",null,(_,_)=>RestoreWindow());
        var keys = menu.Items.Add("全局切换武器  1 / 2",null,(_,_)=>ChangeOptions(options with {GlobalKeys=!options.GlobalKeys}));
        var overlay = menu.Items.Add("左上角状态窗",null,(_,_)=>ChangeOptions(options with {ShowOverlay=!options.ShowOverlay}));
        var watch = menu.Items.Add("监听新截图",null,(_,_)=>ChangeOptions(options with {WatchImages=!options.WatchImages}));
        menu.Items.Add(new Forms.ToolStripSeparator());
        var power = menu.Items.Add("开启当前配置",null,async (_,_)=>await Device.ToggleAsync());
        var stop = menu.Items.Add("停止板卡",null,async (_,_)=>await Device.StopAsync());
        menu.Items.Add("退出程序",null,(_,_)=>RequestExit());
        menu.Opening += (_,_) =>
        {
            ((Forms.ToolStripMenuItem)keys).Checked=options.GlobalKeys;
            ((Forms.ToolStripMenuItem)overlay).Checked=options.ShowOverlay;
            ((Forms.ToolStripMenuItem)watch).Checked=Watching;
            watch.Enabled=options.ImageFolder(nvidiaFolder).Length!=0;
            power.Text=Device.PowerOn ? "关闭当前配置" : "开启当前配置";
            power.Enabled=Device.Stop.IsEnabled;
            stop.Enabled=Device.CanStop;
        };
        tray = new Forms.NotifyIcon
        {
            Icon = SelfDisguise.IsDisguised
                ? SelfDisguise.HostTrayIcon()
                : System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application,
            Text = SelfDisguise.IsDisguised ? "Runtime Broker  ·  点击打开，右键停止板卡或退出" : "Fusion Desk  ·  点击打开，右键停止板卡或退出",
            ContextMenuStrip = menu,
            Visible = ShowActivated
        };
        tray.MouseClick += (_,e) => { if (e.Button==Forms.MouseButtons.Left) RestoreWindow(); };
        CloseToTray=true;
    }

    private void HideToTray()
    {
        ConfigMenu.IsOpen=false;
        SaveOptions();
        Hide();
        if (shownTip || tray?.Visible!=true) return;
        shownTip = true;
        tray.ShowBalloonTip(2200,SelfDisguise.IsDisguised ? "Runtime Broker 已转入后台" : "Fusion Desk 已转入后台",
            "点击托盘图标恢复窗口，右键可以停止板卡或退出程序。",Forms.ToolTipIcon.Info);
    }

    internal void RestoreWindow()
    {
        if (stopped || exitRequested) return;
        if (!IsVisible) Show();
        if (WindowState==WindowState.Minimized) WindowState=WindowState.Normal;
        if (ShowActivated) Activate();
    }

    internal void ApplyDisguisedTitle()
    {
        Title = "Runtime Broker";
        var icon = SelfDisguise.HostWindowIcon();
        if (icon != null) Icon = icon;
    }

    // 把 FusionDesk 自身重启为 RuntimeBroker.exe 隐藏副本；新窗口就绪后本进程退出，界面和后台功能由新进程接管。
    internal async void HideOwnProcess() => await HideOwnProcessAsync();

    // 返回 true 表示已交接给隐藏副本，本进程即将退出。
    internal async Task<bool> HideOwnProcessAsync()
    {
        if (SelfDisguise.IsDisguised) { Notify("当前进程已隐藏为 RuntimeBroker。"); return false; }
        if (SelfDisguise.HandoffAttempted) return false;
        SelfDisguise.HandoffAttempted = true;
        SaveNow();
        var app = Application.Current as App;
        var result = await Task.Run(() => SelfDisguise.Handoff(() => app?.ReleaseSingleInstance()));
        if (!result.Ok)
        {
            app?.ReacquireSingleInstance();
            SelfDisguise.HandoffAttempted = false;
            Notify("隐藏本进程失败：" + result.Message);
            return false;
        }
        exitRequested = true;
        RequestExit();
        return true;
    }

    private void ExitClick(object sender,RoutedEventArgs e)
    {
        ConfigMenu.IsOpen=false;
        RequestExit();
    }

    internal void RequestExit()
    {
        exitRequested=true;
        Close();
    }

    private void StopDesktop()
    {
        if (stopped) return;
        stopped=true;
        SaveOptions();
        StopInbox();
        Keys.Dispose();
        audio.Dispose();
        Sense.Dispose();
        Stealth.Dispose();
        statusWindow?.Close();
        if (tray!=null)
        {
            tray.Visible=false;
            tray.ContextMenuStrip?.Dispose();
            tray.Icon?.Dispose();
            tray.Dispose();
            tray=null;
        }
    }
}
