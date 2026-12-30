using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using FusionDesk;

internal static partial class Program
{
    private static void TestLocalGameUi()
    {
        string folder = Path.Combine(Scratch,"live-ui");
        var actual = new GameSettingsLocator(folder,GameSettingsLocator.DocumentFolders()).Find();
        var w = new MainWindow(folder, GameSettingsLocator.DocumentFolders())
        {
            WindowStartupLocation=WindowStartupLocation.Manual, Left=-26000, Top=-26000,
            ShowInTaskbar=false, ShowActivated=false
        };
        w.Show();
        Pump();
        WaitUntil(()=>!w.Sense.ReadingFiles);
        Check(w.Sense.IniFiles.Items.Count==actual.Files.Length,"real WPF account count");
        for (int i=0;i<actual.Files.Length;i++)
        {
            w.Sense.IniFiles.SelectedIndex=i;
            WaitUntil(()=>!w.Sense.ReadingFiles);
            Check(w.Manager.Data.EffectiveSensitivity==actual.Files[i].Values.ApplyTo(new()) &&
                !w.Device.HasSession && w.Sense.Yaw.IsReadOnly,"real local INI into WPF, no board connection");
        }
        Console.WriteLine($"Read-only local WPF verification: {actual.Files.Length} accounts.");
        w.Close();
        Pump();
    }

    private static void TestSettingsUi()
    {
        string docs = Path.Combine(Scratch, "自动读取", "文档"), folder = Path.Combine(Scratch,"settings-ui");
        string ini = AccountIni(docs,"12345678-aaaa-4444-bbbb-012345678912",Ini(10),19);
        string other = AccountIni(docs,"6789abcd-aaaa-4444-bbbb-012345678912",Ini(11,12,37),12);
        AccountIni(docs,"76543210-aaaa-4444-bbbb-012345678912",Ini(10,10,35),9);
        AccountIni(docs,"34567890-aaaa-4444-bbbb-012345678912",Ini(9,11,43),4);
        string custom = AccountIni(Path.Combine(Scratch,"自选"),"外部账号",Ini(31,32,39,false),15);
        var manager = new ConfigManager(Lib,folder);
        manager.Data.Current = "TWITCH";
        manager.Data.Sensitivity = new() { Yaw=42, Pitch=43 };
        manager.Save();
        MainWindow Start()
        {
            var w = new MainWindow(folder,[docs])
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -26000, Top = -26000,
                ShowInTaskbar = false, ShowActivated = false, Width=1150, Height=805
            };
            w.Show();
            Pump();
            WaitUntil(()=>!w.Sense.ReadingFiles);
            return w;
        }

        var w = Start();
        var s = w.Sense;
        Check(s.FollowIni.IsChecked==true && s.Yaw.Text=="10" && s.Yaw.IsReadOnly && !s.Dpi.IsReadOnly,"startup follows first account");
        Check(s.IniFiles.Items.Count==4 && ((GameSettingsFile)s.IniFiles.SelectedItem).At(ini),"account list");
        var selection = new GameSettingsLocator(folder,[docs]).Find();
        Check(selection.Choice.LastAccountFolder==selection.Preferred!.Account, "first autoload remembers the selected account");
        Check(!w.Device.HasSession && w.Device.Parameters.Text.Contains("水平 10"), "detected parameters, no connection");
        w.SenseTab.IsChecked = true;
        SavePreview(w,"sensitivity");
        SavePreview(w,"sensitivity-150",1.5);
        w.Width=954; w.Height=630;
        SavePreview(w,"small-sensitivity");
        w.Width=1150; w.Height=805;
        w.VisionTab.IsChecked = true;
        var path=Path.Combine(Scratch,"from-game.png");
        using (var image=Frames.Sample(Lib.Resolve("1920*1080 4:3",1920,1080,new()),"ACE","AK-12","P9",false))
            image.Save(path,System.Drawing.Imaging.ImageFormat.Png);
        WaitFor(w.Vision.LoadImage(path));
        Check(w.Vision.FrameHint.Text.Contains("游戏配置") && w.Vision.FrameHint.Text.Contains("4:3") &&
            w.Vision.Current?.Operator?.Id=="ACE","game display hint drives name matching");
        w.Vision.Presets.SelectedIndex=Array.FindIndex(Lib.Layouts,l=>l.Id=="1920*1080 16:9")+1;
        WaitUntil(()=>!w.Vision.IsBusy);
        Check(w.Vision.FrameHint.Text.Contains("16:9") && !w.Vision.FrameHint.Text.Contains("游戏配置"),"manual layout takes priority");
        w.SenseTab.IsChecked = true;
        Check(w.Manager.Data.Sensitivity.Yaw==42 && w.Manager.Data.EffectiveSensitivity.Yaw==10, "saved manual parameters untouched");
        s.Dpi.Text="1600";
        s.IniFiles.SelectedIndex=1;
        WaitUntil(()=>!s.ReadingFiles);
        Check(s.Yaw.Text=="11" && s.Pitch.Text=="12" && s.Dpi.Text=="1600" && s.Ads25.Text=="37","switch account and preserve DPI");
        Check(File.ReadAllText(other)==Ini(11,12,37),"file stayed unchanged");
        w.Close(); Pump();

        w = Start();
        s = w.Sense;
        Check(s.IniFiles.SelectedIndex==1 && s.Yaw.Text=="11" && s.Dpi.Text=="1600","restart restores previous account");
        WaitFor(s.ReadSourceAsync(custom,true));
        Check(s.Yaw.Text=="31" && !s.Specific.IsEnabled && s.Unified.Visibility==Visibility.Visible && s.Global.Text=="66","manual selection, uniform ADS");
        WaitFor(s.ReadSourceAsync(Path.Combine(Scratch,"wrong.ini"),true));
        Check(s.Yaw.Text=="31" && s.FollowIni.IsChecked==true,"failed manual selection retains active source");
        w.Close(); Pump();
        w = Start();
        s = w.Sense;
        Check(s.Yaw.Text=="31" && ((GameSettingsFile)s.IniFiles.SelectedItem).At(custom),"manual file wins on restart");
        File.Delete(custom);
        WaitFor(s.CheckFileAsync());
        Check(s.FileStatus.Text.Contains("暂停") && s.Yaw.Text=="31", "lost file retains last valid values");
        WaitFor(s.FindFilesAsync());
        Check(s.Yaw.Text=="11" && s.IniFiles.SelectedIndex==1,"rescan falls back to last account");
        w.SenseTab.IsChecked=true;
        s.Dpi.Text="";
        File.WriteAllText(other, Ini(23,21,51));
        File.SetLastWriteTimeUtc(other,DateTime.UtcNow.AddMinutes(1));
        WaitUntil(()=>s.Yaw.Text=="23");
        Check(s.Ads25.Text=="51" && s.HasInvalidInput && s.Dpi.Text=="", "live update preserves DPI edit");
        s.Dpi.Text="1200";
        File.WriteAllText(other,"[INPUT]\nMousePitchSensitivity=NaN");
        WaitFor(s.CheckFileAsync());
        Check(s.Yaw.Text=="23" && s.FileStatus.Text.Contains("暂停"),"invalid change not applied");
        File.WriteAllText(other,Ini(27,22,57));
        WaitFor(s.CheckFileAsync());
        Check(s.Yaw.Text=="27" && s.FileStatus.Text.Contains("已同步") && s.Dpi.Text=="1200","recovery after incomplete write");
        w.SaveNow();
        string export = Path.Combine(folder,"export.json");
        w.Manager.Export(export);
        Check(w.Manager.Read(export).Sensitivity is { Yaw:27, Dpi:1200 } &&
            !File.ReadAllText(export).Contains("6789abcd") && !File.ReadAllText(export).Contains("GameSettings"), "export current values only");
        Check(w.Manager.Read(w.Manager.FilePath).Sensitivity is { Yaw:42, Dpi:1200 },"manual profile survives autosave");
        s.FollowIni.IsChecked=false;
        s.FollowIni.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        Check(!s.Yaw.IsReadOnly && s.Yaw.Text=="42" && s.Pitch.Text=="43","manual input restores values");
        s.Yaw.Text="36";
        File.WriteAllText(other, Ini(20));
        WaitFor(s.CheckFileAsync());
        Check(s.Yaw.Text=="36","manual input stays independent");
        w.Close(); Pump();
        w = Start();
        s = w.Sense;
        Check(s.Yaw.Text=="36" && s.FollowIni.IsChecked==false && s.IniFiles.Items.Count==4,"manual preference persists");
        w.SenseTab.IsChecked = true;
        s.FollowIni.IsChecked=true;
        s.FollowIni.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        WaitUntil(()=>!s.ReadingFiles);
        Check(s.Yaw.Text=="20" && s.Yaw.IsReadOnly && s.Dpi.Text=="1200", "re-enable follow reads current file");
        TestLinkedBoard(w,other);
        w.Close(); Pump();
        Console.WriteLine("GameSettings GUI, watcher, account selection, restart and recovery OK");
    }

    private static void TestLinkedBoard(MainWindow w, string file)
    {
        var mock = new LocalBoard {Scenario="echo"};
        try
        {
            var board = w.Device;
            w.BoardTab.IsChecked=true;
            board.Address.Text="127.0.0.1";
            board.Local.Text="127.0.0.1";
            board.Port.Text=mock.Endpoint.Port.ToString();
            WaitFor(board.ConnectAsync());
            int Sent() => mock.Log.Count(p=>p.Text.Contains(" SET "));
            Check(board.Connected && board.Submit.IsEnabled && Sent()==0,"linked settings never activate the board on connect");
            board.Follow.IsChecked=false;
            WaitFor(board.SendAsync(true));
            Check(mock.Log.Any(p=>p.Text.EndsWith(" 0 1200 20 10 32 0.02 90 100 100 0 16918324")), "initial profile from selected file");
            File.WriteAllText(file,Ini(14,13));
            WaitFor(w.Sense.CheckFileAsync());
            WaitFor(Task.Delay(540));
            Check(Sent()==1 && w.Sense.Yaw.Text=="14", "automatic file update alone cannot submit");
            board.Follow.IsChecked=true;
            File.WriteAllText(file,Ini(15,16));
            WaitFor(w.Sense.CheckFileAsync());
            WaitUntil(()=>mock.Log.Any(p=>p.Text.EndsWith(" 0 1200 15 16 32 0.02 90 100 100 0 16918324")));
            int count = Sent();
            File.WriteAllText(file,Ini(15,16).Replace("1440","1920").Replace("AspectRatio=3","AspectRatio=7"));
            WaitFor(w.Sense.CheckFileAsync());
            WaitFor(Task.Delay(600));
            Check(Sent()==count && mock.Log.Where(p=>p.Text.Contains(" SET ")).All(p=>p.Text.Split(' ').Length==16
                && !p.Text.Contains("GameSettings") && !p.Text.Contains("1920")), "display settings and paths stay local");
            WaitFor(board.DisconnectAsync());
        }
        finally
        {
            if (w.Device.HasSession) WaitFor(w.Device.DisconnectAsync());
            WaitFor(mock.DisposeAsync().AsTask());
        }
    }
}
