using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FusionDesk;

internal static partial class Program
{
    private static void TestFirmwareUi(int port)
    {
        var app=CreateTestApplication();
        string folder=Path.Combine(Scratch,"firmware-window");
        var store=new ConfigManager(Lib,folder);
        store.Data.Device=new("127.0.0.1",port,"127.0.0.1");
        store.Save();
        var w=new MainWindow(folder) { ShowActivated=false,ShowInTaskbar=false,
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-26000,Top=-26000,
            Width=1150,Height=805 };
        var board=w.Device;
        void Press(bool one=false,bool two=false)
        {
            w.Keys.Update(one,two,false,!one && !two);
            w.Keys.Update(false,false,false);
        }
        try
        {
            w.Show(); Pump();
            w.CloseToTray=true;
            w.Close();
            Press();
            WaitUntil(()=>board.PowerOn || !board.HasSession);
            Check(board.PowerOn && board.AckState.Text.Contains("#618"),"C firmware confirms main slot from F7");
            Press(two:true);
            WaitUntil(()=>board.AckState.Text.Contains("#409") && board.ClickState.Text.Contains("600 RPM"));
            Check(board.ActivityText=="压枪和连点已开启" && board.ClickTimingText.Text.Contains("100–105 ms"),
                "C firmware confirms secondary and timing");
            WaitFor(Task.Delay(1200));
            w.RestoreWindow();
            w.BoardTab.IsChecked=true;
            SavePreview(w,"board-click-firmware");
            board.ClickEnabled.IsChecked=false;
            board.ClickEnabled.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            WaitUntil(()=>board.ActivityText=="压枪已开启");
            Check(board.AckState.Text.Contains("#409"),"C firmware CLICK OFF kept selection");
            board.Mode.SelectedIndex=1;
            board.ClickEnabled.IsChecked=true;
            board.ClickEnabled.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            board.ClickOnly.IsChecked=true;
            board.ClickOnly.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            WaitUntil(()=>board.ActivityText=="仅连点已开启");
            Press(one:true);
            WaitUntil(()=>board.AckState.Text.Contains("#618") && board.ClickState.Text=="未开启");
            Press();
            WaitUntil(()=>board.ActivityText=="功能已关闭");
            Check(!board.PowerOn && board.Connected,"C firmware F7 STOP retains connection");
            Console.WriteLine("WPF F7 -> C firmware #618 -> #409 + CLICK -> OFF -> only -> #618 -> STOP OK");
        }
        catch
        {
            Console.WriteLine($"{board.ActivityText}, {board.AckState.Text}, {board.Tip.Text}");
            throw;
        }
        finally
        {
            w.RequestExit();
            WaitUntil(()=>!board.HasSession);
            app.Shutdown();
        }
    }

    // 用离屏窗口和假键态跑实际调度器、托盘、配置及 UDP。测试不向系统注入任何按键。
    private static void TestPowerUi()
    {
        var b=new LocalBoard {Scenario="echo"};
        string folder=Path.Combine(Scratch,"hotkeys");
        new DesktopOptions {ShowOverlay=false,CacheDirectory=folder,ImageDirectory=folder,
            WatchImages=false,RemoveImages=false,Announce=false,Beep=false,GlobalKeys=false,HideSelf=false,AutoInject=false}.Save(folder);
        var store=new ConfigManager(Lib,folder);
        store.Data.Device=b.Endpoint;
        store.Save();
        int held=0;
        var polled=new HashSet<int>();
        bool Input(int vk) { polled.Add(vk); return vk==held; }
        var w=new MainWindow(folder,[],true,Input)
        {
            ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,
            Left=-26000,Top=-26000,Width=1150,Height=805
        };
        int Count(string fragment) => b.Log.Count(r=>r.Text.Contains(fragment));
        static void Set(CheckBox c,bool value)
        {
            c.IsChecked=value;
            c.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        }
        void Hold(Key key,int duration=70)
        {
            held=KeyInterop.VirtualKeyFromKey(key);
            WaitFor(Task.Delay(duration));
        }
        void Release() => Hold(Key.None,60);
        void Tap(Key key) { Hold(key); Release(); }
        var board=w.Device;
        try
        {
            w.Show(); Pump();
            WaitUntil(()=>!w.Sense.ReadingFiles);
            Check(w.Options.PowerKey==Key.F7 && w.Preferences.PowerKey.SelectedValue is Key.F7 &&
                !board.PowerOn && b.Log.IsEmpty,"F7 default and no writes at startup");
            Check(!WeaponShortcuts.Allowed(Key.D1) && !WeaponShortcuts.Allowed(Key.D2),"reserved weapon keys");
            Check(w.Loadouts.Primary.ClickEnabled.IsChecked==false && w.Loadouts.Secondary.ClickEnabled.IsChecked==true,
                "per-weapon checkbox defaults");
            w.Close(); Pump();
            Hold(Key.F7);
            WaitUntil(()=>board.PowerOn);
            WaitFor(Task.Delay(350));
            Check(!w.IsVisible && Count(" TRACK SET ")==1 && Count(" STOP")==0 &&
                board.ActivityText=="压枪已开启" && !b.Log.Any(r=>r.Text.Contains(" CLICK 600")),
                "background held F7 connects, enables once and stays green");
            Release();
            Tap(Key.D2);
            Check(polled.SetEquals([0x76]) && w.Loadouts.ActiveSlot.SelectedIndex==0,"weapon toggle independent from F7");
            w.ChangeOptions(w.Options with {GlobalKeys=true});
            Tap(Key.D2);
            WaitUntil(()=>board.ActivityText=="压枪和连点已开启");
            Check(Count(" CLICK 600 20 0")==1 && board.ClickEnabled.IsChecked==true && board.ClickState.Text.Contains("已开启"),
                "2 switches to confirmed pistol with click while hidden");
            Tap(Key.D1);
            WaitUntil(()=>board.ActivityText=="压枪已开启");
            Check(b.ClickReply==LocalBoard.ClickIdle && Count(" TRACK SET ")==3,"returning to automatic weapon removes previous click");
            Tap(Key.D2);
            WaitUntil(()=>board.ActivityText=="压枪和连点已开启");
            w.RestoreWindow();
            w.BoardTab.IsChecked=true;
            b.ClickReply="F2 0 CLICK 1 0 600 20 0 1 0 4";
            b.TimingReply="F2 0 TIMING 100 105 101";
            WaitUntil(()=>board.ClickState.Text.Contains("4 次") && board.ClickTimingText.Text.Contains("101 ms"));
            Check(board.PowerOn && board.ClickState.Text.Contains("连点中"),"observed click state and interval");
            SavePreview(w,"board-click");
            w.Width=954;w.Height=640;
            SavePreview(w,"small-click");
            w.Width=1150;w.Height=805;
            Set(board.Follow,false);
            board.ClickHold.Text="93";
            Check(!board.Submit.IsEnabled && board.Tip.Text.Contains("92") && board.PowerOn,"invalid click duration cannot be submitted");
            board.ClickHold.Text="18";
            board.ClickRpm.Text="750";
            board.ClickLimit.Text="1500";
            board.Mode.SelectedIndex=1;
            b.TimingReply="F2 0 TIMING 80 84 0";
            Check(board.Submit.IsEnabled && w.Loadouts.Secondary.ClickSummary.Text.Contains("750"),"parameters visible in loadout");
            Set(board.Follow,true);
            WaitUntil(()=>Count(" CLICK 750 18 1500")==1 && board.ActivityText=="压枪和连点已开启");
            Check(b.ClickReply=="F2 0 CLICK 1 1 750 18 1500 0 0 0","combination inherits trigger mode");
            Set(w.Loadouts.Secondary.ClickEnabled,false);
            WaitUntil(()=>board.ActivityText=="压枪已开启");
            Check(Count(" CLICK OFF")==1 && board.ClickEnabled.IsChecked==false && !board.ClickFields.IsEnabled,
                "unchecking click alone keeps board enabled");
            w.Loadouts.Secondary.Weapon.SelectedItem="5.7 USG";
            WaitUntil(()=>board.ActivityText=="压枪和连点已开启");
            Check(board.ClickRpm.Text=="600" && board.ClickHold.Text=="20","second pistol has its own defaults");
            w.Loadouts.Secondary.Weapon.SelectedItem="M45 MEUSOC";
            WaitUntil(()=>board.ActivityText=="压枪已开启");
            Check(board.ClickEnabled.IsChecked==false && board.ClickRpm.Text=="750" && board.ClickLimit.Text=="1500",
                "restored pistol overrides after switching");
            Set(board.ClickEnabled,true);
            Set(board.ClickOnly,true);
            WaitUntil(()=>board.ActivityText=="仅连点已开启");
            Check(Count(" CLICK SET 1 750 18 1500")==1 && !board.Number.IsEnabled && board.PowerOn,"explicit click-only operation");
            SavePreview(w,"board-click-only");
            int priorTracks=Count(" TRACK SET ");
            Set(w.Loadouts.Secondary.ClickEnabled,false);
            WaitUntil(()=>!board.PowerOn && board.ActivityText=="功能已关闭");
            WaitFor(Task.Delay(515));
            Check(Count(" TRACK SET ")==priorTracks && b.ClickReply==LocalBoard.ClickIdle,
                "clearing the only enabled feature must not implicitly turn on tracking");
            Set(board.ClickEnabled,true);
            Set(board.ClickOnly,true);
            WaitFor(board.ToggleAsync());
            Check(board.ActivityText=="仅连点已开启","explicit re-enable");
            w.SettingsTab.IsChecked=true;
            w.Preferences.PowerKey.SelectedValue=Key.F8;
            Check(w.Options.PowerKey==Key.F8 && board.Stop.Content.ToString()!.Contains("F8"),"custom shortcut");
            int before=Count(" STOP");
            Tap(Key.F7);
            Check(Count(" STOP")==before && board.PowerOn,"old binding is inactive");
            Tap(Key.F8);
            WaitUntil(()=>!board.PowerOn && board.ActivityText=="功能已关闭");
            Check(Count(" STOP")==before+1 && b.ClickReply==LocalBoard.ClickIdle,"custom toggle stops both");
            w.Preferences.PowerKey.SelectedValue=Key.None;
            Tap(Key.F8);
            Check(!board.PowerOn && Count(" STOP")==before+1,"shortcut disabled");
            w.Preferences.PowerKey.SelectedValue=Key.F8;
            Set(board.ClickOnly,false);
            int sets=Count(" TRACK SET ");
            WaitFor(Task.Delay(530));
            Check(Count(" TRACK SET ")==sets,"edits cannot re-enable after stopping");
            b.Scenario="slow-set";
            var enable=board.ToggleAsync();
            WaitUntil(()=>Count(" TRACK SET ")>sets);
            var disable=board.ToggleAsync();
            WaitFor(Task.WhenAll(enable,disable));
            Check(!board.PowerOn && b.Reply==Idle &&
                b.ClickReply==LocalBoard.ClickIdle,"stop during pending write wins");
            WaitFor(board.DisconnectAsync());
            b.Scenario="silent";
            var connecting=board.ToggleAsync();
            WaitUntil(()=>board.HasSession);
            WaitFor(board.ToggleAsync());
            WaitFor(connecting);
            Check(!board.HasSession && !board.PowerOn && Count(" TRACK SET ")==sets+1,"cancel a pending connection");
            b.Scenario="no-click";
            WaitFor(board.ConnectAsync());
            Check(!board.ClickSupported && !board.ClickEnabled.IsEnabled && !w.Loadouts.Primary.ClickEnabled.IsEnabled &&
                board.ClickState.Text.Contains("不支持"),"old firmware disables click controls");
            WaitFor(board.ToggleAsync());
            Check(board.PowerOn && b.Log.Last(r=>r.Text.Contains(" TRACK SET ")).Text.EndsWith(" 16918324"),
                "old board never receives an unverified suffix");
            WaitFor(board.DisconnectAsync());
            Check(board.ClickEnabled.IsEnabled && board.ClickEnabled.IsChecked==true,"old board does not erase preferences");
            Set(board.Follow,false);
            w.RequestExit(); Pump();
            var saved=new ConfigManager(Lib,folder);
            Check(DesktopOptions.Load(folder,out _) is {PowerKey:Key.F8,SyncChanges:false} &&
                saved.Data.ClickFor(Lib,"M45 MEUSOC",true)==new FusionDesk.Board.ClickSettings(true,750,18,1500),
                "local custom shortcut and weapon preferences survive exit");
            var restored=new MainWindow(folder) { ShowActivated=false,ShowInTaskbar=false,
                WindowStartupLocation=WindowStartupLocation.Manual,Left=-26000,Top=-26000 };
            restored.Show(); Pump();
            Check(restored.Device.Follow.IsChecked==false && restored.Preferences.PowerKey.SelectedValue is Key.F8 &&
                !restored.Device.HasSession && !restored.Device.PowerOn,"restart respects shortcut and manual sync without automatic activation");
            restored.RequestExit();
            Console.WriteLine("Power key, timer in tray, remapping, hold/release, clicks, stop races and fallback UI OK");
        }
        finally
        {
            if (board.HasSession) WaitFor(board.DisconnectAsync());
            if (w.IsLoaded) w.RequestExit();
            WaitFor(b.DisposeAsync().AsTask());
        }
    }
}
