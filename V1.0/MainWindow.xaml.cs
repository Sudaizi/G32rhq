using Microsoft.Win32;
using FusionDesk.Views;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FusionDesk;

public partial class MainWindow : Window
{
    private readonly Catalog catalog = Catalog.Load();
    internal readonly ConfigManager Manager;
    private readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(380) };
    private readonly DispatcherTimer noticeTimer = new() { Interval = TimeSpan.FromSeconds(3.4) };
    private bool dirty;
    private bool shuttingDown, deviceClosed;
    private string boardStatus = "板卡未连接";
    private StatusWindow? statusWindow;

    public MainWindow() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FusionDesk", "V1"), GameSettingsLocator.DocumentFolders(),true) { }

    internal MainWindow(string configFolder, IEnumerable<string>? documents = null, bool desktop = false, Func<int,bool>? readKey = null)
    {
        InitializeComponent();
        InitializeDesktop(configFolder,documents ?? [],desktop,readKey);
        MinWidth = Math.Min(MinWidth, SystemParameters.WorkArea.Width);
        MinHeight = Math.Min(MinHeight, SystemParameters.WorkArea.Height);
        SizeChanged += (_,_) =>
        {
            VersionBadge.Visibility = ActualWidth < 1010 ? Visibility.Collapsed : Visibility.Visible;
            double scale = Math.Clamp((ActualWidth - 17) / 935, .65, 1);
            Root.LayoutTransform = scale == 1 ? Transform.Identity : new ScaleTransform(scale,scale);
        };
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Manager = new ConfigManager(catalog, configFolder);
        saveTimer.Tick += (_,_) => SaveNow();
        noticeTimer.Tick += (_,_) => { Notice.Visibility = Visibility.Collapsed; noticeTimer.Stop(); };
        Loadouts.OpenSense += () => SenseTab.IsChecked = true;
        Loadouts.OpenVision += () => VisionTab.IsChecked = true;
        Loadouts.Edited += () => { Device.Reload(); Sense.Refresh(); Edited(); };
        Sense.Edited += Edited;
        Sense.Validated += () => { Loadouts.UpdateScale(); Device.RefreshProfile(); };
        Sense.DisplayChanged += Vision.RefreshGameLayout;
        Loaded += StartDesktop;
        Device.InvalidSensitivity = () => Sense.HasInvalidInput;
        Device.OpenLoadouts += () => LoadoutsTab.IsChecked = true;
        Device.OpenSense += () => SenseTab.IsChecked = true;
        Device.Edited += () => { Loadouts.UpdateScale(); Edited(); };
        Device.ClickOptionsChanged += Loadouts.RefreshClicks;
        Device.SlotSwitched += () => { Loadouts.RefreshSlot(true); Sense.Refresh(); };
        Device.Message += Notify;
        Device.StateChanged += ShowBoardState;
        Sense.Message += Notify;
        Vision.Edited += Edited;
        Vision.SelectionApplied += () =>
        {
            Loadouts.Bind(catalog,Manager.Data);
            Device.Reload();
            Sense.Refresh();
        };
        Vision.Message += Notify;
        Stealth.Message += Notify;
        Stealth.HideSelfRequested += HideOwnProcess;
        Stealth.AutoHideChanged += enabled => ChangeOptions(options with { HideSelf = enabled });
        Stealth.AutoInjectChanged += enabled => ChangeOptions(options with { AutoInject = enabled });
        Vision.Applied += () =>
        {
            Loadouts.Bind(catalog,Manager.Data);
            Device.Reload();
            Edited();
            LoadoutsTab.IsChecked = true;
            Notify("已应用 " + Manager.Data.Current + " 的配装");
        };
        Bind();
        LoadoutsTab.IsChecked = true;
        SaveStatus.ToolTip = Manager.FilePath;
        if (File.Exists(Manager.FilePath)) SaveStatus.Text = "已载入";
        if (Manager.StartupWarning != null) Notify(Manager.StartupWarning);
    }

    private void Bind()
    {
        Loadouts.Bind(catalog,Manager.Data);
        Sense.Bind(Manager.Data, catalog);
        Vision.Bind(catalog,Manager.Data);
        Device.Bind(catalog,Manager.Data);
        Device.Follow.IsChecked=options.SyncChanges;
        RefreshPanel();
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd,int attr,ref int value,int size);
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        int dark = 1;
        DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(this).Handle,20,ref dark,4);
    }

    private void Navigate(object sender, RoutedEventArgs e)
    {
        if (Vision == null) return;
        Loadouts.Visibility = sender == LoadoutsTab ? Visibility.Visible : Visibility.Collapsed;
        Vision.Visibility = sender == VisionTab ? Visibility.Visible : Visibility.Collapsed;
        Sense.Visibility = sender == SenseTab ? Visibility.Visible : Visibility.Collapsed;
        Device.Visibility = sender == BoardTab ? Visibility.Visible : Visibility.Collapsed;
        Stealth.Visibility = sender == StealthTab ? Visibility.Visible : Visibility.Collapsed;
        Preferences.Visibility = sender == SettingsTab ? Visibility.Visible : Visibility.Collapsed;
        if (sender == StealthTab) Stealth.RefreshList();
        if (sender == SenseTab)
        {
            Sense.Refresh();
            if (Sense.IniFiles.Items.Count == 0 && options.CopyInterval != 0) _ = Sense.FindFilesAsync();
        }
        Notice.Visibility = Visibility.Collapsed;
    }

    private void Notify(string message)
    {
        NoticeText.Text = message;
        Notice.Visibility = Visibility.Visible;
        noticeTimer.Stop();
        noticeTimer.Start();
    }

    private void Edited()
    {
        RefreshPanel();
        dirty = true;
        SaveStatus.Text = "待保存";
        SaveMark.Fill = (Brush)FindResource("Amber");
        saveTimer.Stop();
        saveTimer.Start();
    }

    internal bool SaveNow()
    {
        saveTimer.Stop();
        if (!dirty) return true;
        try
        {
            Manager.Save();
            SaveStatus.Text = "已保存";
            SaveMark.Fill = (Brush)FindResource("Mint");
            dirty = false;
            return true;
        }
        catch (Exception e) when (FileError(e))
        {
            SaveMark.Fill = (Brush)FindResource("Error");
            SaveStatus.Text = "未保存";
            Notify("保存失败  " + e.Message);
            return false;
        }
    }

    private static bool FileError(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or Win32Exception;
    private void ToggleMenu(object sender, RoutedEventArgs e) => ConfigMenu.IsOpen = !ConfigMenu.IsOpen;

    private void RefreshPanel() => statusWindow?.Refresh(catalog,Manager.Data,Device.PowerOn);

    private void ShowBoardState(bool online,bool enabled,bool pending)
    {
        boardStatus = !online ? "板卡未连接" : !enabled ? "板卡已连接" : pending ? "有待下发更改" : "板卡已启用";
        BoardDot.Fill = (Brush)FindResource(Device.PowerOn ? "Mint" : "Error");
        BoardTab.ToolTip = boardStatus;
        Title = SelfDisguise.IsDisguised ? (enabled ? $"Runtime Broker  ·  {boardStatus}" : "Runtime Broker") : enabled ? $"Fusion Desk  ·  {boardStatus}" : "Fusion Desk  ·  V1.4.6";
        QuickStop.Visibility = online && enabled ? Visibility.Visible : Visibility.Collapsed;
        QuickStop.Content = pending ? "待同步 · 停止" : enabled ? "已启用 · 停止" : "停止";
        QuickStop.IsEnabled = Device.CanStop;
        SavePanel.Visibility = online && enabled ? Visibility.Collapsed : Visibility.Visible;
        RefreshPanel();
    }
    private async void EmergencyStop(object sender,RoutedEventArgs e) => await Device.StopAsync();

    private async void Import(object sender, RoutedEventArgs e)
    {
        ConfigMenu.IsOpen = false;
        if (Vision.IsBusy) { Notify("完成本次识别后再导入配置"); return; }
        var dialog = new OpenFileDialog { Title = "导入 Fusion Desk 配置", Filter = "Fusion Desk 配置 (*.json)|*.json" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var next = Manager.Read(dialog.FileName);
            if (MessageBox.Show(this, $"将载入 {next.Current} 和 {next.Loadouts.Count} 位干员的配置，替换当前设置。是否继续？",
                "导入配置",MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            if (!SaveNow()) return;
            if (Device.HasSession) await Device.DisconnectAsync();
            Manager.Replace(next);
            Bind();
            SaveStatus.Text = "已保存";
            Notify("配置已导入");
        }
        catch (Exception ex) when (FileError(ex)) { Notify("未导入配置  " + ex.Message); }
    }

    private void Export(object sender, RoutedEventArgs e)
    {
        ConfigMenu.IsOpen = false;
        var dialog = new SaveFileDialog { Title = "导出配置", Filter = "JSON 配置 (*.json)|*.json", FileName = "FusionDesk-配装.json" };
        if (dialog.ShowDialog(this) != true) return;
        try { Manager.Export(dialog.FileName); Notify("配置已导出"); }
        catch (Exception ex) when (FileError(ex)) { Notify("导出失败  " + ex.Message); }
    }

    private void OpenFolder(object sender, RoutedEventArgs e)
    {
        ConfigMenu.IsOpen = false;
        try
        {
            string folder = Path.GetDirectoryName(Manager.FilePath)!;
            Directory.CreateDirectory(folder);
            if (!File.Exists(Manager.FilePath)) Manager.Save();
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex) when (FileError(ex)) { Notify(ex.Message); }
    }

    private void OnDrag(object sender,DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }
    private async void OnImageDropped(object sender,DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files) return;
        VisionTab.IsChecked = true;
        e.Handled = true;
        await Vision.LoadImage(files[0]);
    }
    private async void Shortcuts(object sender, KeyEventArgs e)
    {
        if (e.Key==Key.Escape && Device.CanStop)
        {
            e.Handled=true;
            await Device.StopAsync();
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        if (e.Key == Key.S)
        {
            e.Handled = true;
            dirty = true;
            if (SaveNow()) Notify(Sense.HasInvalidInput ? "已保存配装，灵敏度保留上次有效值" : "当前配装已保存");
        }
        if (e.Key == Key.F) { e.Handled = true; LoadoutsTab.IsChecked = true; Loadouts.Search.Focus(); }
        if (e.Key == Key.V && Keyboard.FocusedElement is not TextBox)
        {
            e.Handled = true;
            VisionTab.IsChecked = true;
            await Vision.PasteImage();
        }
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (shuttingDown && !deviceClosed) { e.Cancel=true; return; }
        if (CloseToTray && !exitRequested)
        {
            if (options.CloseBehavior==CloseBehavior.Exit) { SaveNow(); }
            else if (options.CloseBehavior==CloseBehavior.Minimize)
            {
                e.Cancel=true;
                SaveNow();
                WindowState=WindowState.Minimized;
                return;
            }
            else
            {
                e.Cancel = true;
                SaveNow();
                HideToTray();
                return;
            }
        }
        if (!SaveNow() && MessageBox.Show(this, "设置尚未保存，仍要退出吗？", "保存失败",
            MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            e.Cancel = true;
            exitRequested=false;
            RestoreWindow();
        }
        if (!e.Cancel && !deviceClosed && Device.HasSession)
        {
            e.Cancel=true;
            shuttingDown=true;
            IsEnabled=false;
            StopDesktop();
            Vision.Dispose();
            await Device.DisconnectAsync();
            deviceClosed=true;
            _ = Dispatcher.BeginInvoke(new Action(Close));
            return;
        }
        if (!e.Cancel) StopDesktop();
        base.OnClosing(e);
    }
    protected override void OnClosed(EventArgs e)
    {
        saveTimer.Stop();
        noticeTimer.Stop();
        StopDesktop();
        Vision.Dispose();
        base.OnClosed(e);
    }
}
