using System;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Threading.Tasks;
using FusionDesk;

internal static partial class Program
{
    static void TestBoardUi(Func<MainWindow> create,Application app)
    {
        var b=new LocalBoard { Scenario="echo" };
        var w=create();
        w.Show();
        var board=w.Device;
        try
        {
            w.BoardTab.IsChecked=true;
            board.Address.Text="127.0.0.1";
            board.Local.Text="127.0.0.1";
            board.Port.Text=b.Endpoint.Port.ToString();
            WaitFor(board.ConnectAsync());
            Check(board.Connected && board.Submit.IsEnabled && !b.Log.Any(r=>r.Text.Contains(" SET ")),"query only");
            Check(!board.PowerOn && board.ActivityText=="功能已关闭","connection alone is off");
            board.TrimX.Text="9";
            Check(!board.Submit.IsEnabled,"trim invalid");
            board.TrimX.Text="98";
            board.TrimY.Text="112";
            WaitFor(board.SendAsync(true));
            Check(b.Log.Any(r=>r.Text.EndsWith(" TRACK SET 629 0 800 25 50 50 0.02 84 98 112 0 16918324")),"GUI -> original values");
            Check(board.AckState.Text.Contains("已确认") && w.QuickStop.IsEnabled,"visible acknowledgement");
            Check(board.PowerOn && board.ActivityText=="压枪已开启","confirmed configuration is green while idle");
            SavePreview(w,"board-loopback");
            int sent() => b.Log.Count(r=>r.Text.Contains(" SET "));
            int stops() => b.Log.Count(r=>r.Text.EndsWith(" STOP"));
            board.Follow.IsChecked=true;
            w.Vision.Presets.SelectedIndex=5;
            WaitFor(Task.Delay(630));
            Check(sent()==1 && b.Log.All(p=>p.Text.EndsWith(" TRACK GET") || p.Text.EndsWith(" CLICK GET") ||
                p.Text.Contains(" TRACK SET ")),"local layout changes stay local");
            var report=b.Reply.Split(' ');
            report[27]="1";
            b.Reply=string.Join(' ',report);
            WaitFor(Task.Delay(430));
            Check(board.PowerOn && board.ActivityText=="压枪已开启" && sent()==1,"instantaneous firing does not change power state");
            report[27]="0";
            b.Reply=string.Join(' ',report);
            WaitFor(Task.Delay(430));
            Check(board.PowerOn && board.ActivityText=="压枪已开启","release stays green while configured");
            w.Sense.Ads25.Text="90";
            Check(board.PowerOn && board.ActivityText.Contains("待同步"),"pending edits identified while board remains on");
            WaitUntil(()=>sent()==2 && board.AckState.Text.Contains("已确认"));
            Check(b.Log.Any(r=>r.Text.EndsWith(" 25 50 90 0.02 84 98 112 0 16918324")),"auto ADS update");
            w.Keys.Update(false,true,false);
            w.Keys.Update(false,true,false);
            w.Keys.Update(false,false,false);
            WaitUntil(()=>sent()==3 && board.AckState.Text.Contains("已确认"));
            Check(w.Manager.Data.Loadouts["ASH"].SecondaryActive && board.Choice.SelectedIndex==1 && w.Loadouts.ActiveSlot.SelectedIndex==1,
                "global 2 selects secondary in board and loadout views");
            Check(b.Log.Any(r=>r.Text.EndsWith(" 25 50 50 0.02 84 100 100 0 16918324 CLICK 600 20 0")),"per-slot settings");
            WaitFor(board.StopAsync());
            Check(stops()==1 && !w.QuickStop.Content.ToString()!.Contains("已启用"),"manual stop");
            board.Choice.SelectedIndex=0;
            WaitFor(Task.Delay(680));
            Check(sent()==3,"no automatic send following stop");
            WaitFor(board.SendAsync(true));
            w.Loadouts.Search.Text="BLITZ";
            w.Loadouts.Roster.SelectedIndex=0;
            WaitUntil(()=>stops()==2);
            WaitFor(Task.Delay(150));
            Check(sent()==4 && !board.Submit.IsEnabled,"unmatched selection stops old board config");
            board.Number.SelectedIndex=board.Number.Items.Count-1;
            Check(board.Submit.IsEnabled && board.Number.SelectedItem.ToString()!.Contains("810"),"manual example");
            WaitFor(board.SendAsync(true));
            Check(sent()==5,"explicit send required for test configuration");
            w.VisionTab.IsChecked = true;
            w.Vision.Presets.SelectedIndex=0;
            string folder=Path.Combine(Scratch,"NVIDIA-test");
            Directory.CreateDirectory(folder);
            string path=Path.Combine(folder,"old.png");
            using (var image=Frames.Sample(Lib.Resolve("",1920,1080,new()),"ACE","AK-12","P9",false,false))
                image.Save(path,System.Drawing.Imaging.ImageFormat.Png);
            WaitFor(w.Vision.LoadImage(path));
            Check(w.Vision.Current?.Operator?.Id=="ACE" && w.Manager.Data.Current=="BLITZ","manual imports preview only");
            w.Vision.AdjustRegion.SelectedIndex=1;
            var box = w.Vision.Preview;
            box.PickCorner(new Point(box.ActualWidth*.48,box.ActualHeight*.12));
            box.PickCorner(new Point(box.ActualWidth*.61,box.ActualHeight*.19));
            WaitUntil(()=>!w.Vision.IsBusy);
            Check(w.Manager.Data.Regions.ContainsKey("1920*1080 16:9"),"two corner calibration");
            w.Vision.Restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(()=>!w.Vision.IsBusy);
            Check(w.Manager.Data.Regions.Count==0 && w.Vision.Current?.Operator?.Id=="ACE","restore layout");
            Check(sent()==5,"calibration is local");
            w.ChangeOptions(w.Options with { ImageDirectory=folder, WatchImages=true, ApplyImages=true, RemoveImages=true });
            WaitFor(Task.Delay(180));
            Check(w.Watching && w.Manager.Data.Current=="BLITZ" && sent()==5,"watcher skips existing files");
            string fresh=Path.Combine(folder,"new.png");
            File.WriteAllBytes(fresh,File.ReadAllBytes(path));
            WaitUntil(()=>w.Manager.Data.Current=="ACE" && sent()==6 && !File.Exists(fresh));
            Check(File.Exists(path),"manual import and old files retained");
            Check(!w.Vision.IsBusy && b.Log.Any(p=>p.Text.EndsWith(" TRACK SET 94 0 800 25 50 50 0.02 84 100 100 0 16918324")),"OCR → loadout → confirmed board parameters");
            Check(b.Log.All(p=>p.Text.EndsWith(" TRACK GET") || p.Text.EndsWith(" STOP") || p.Text.EndsWith(" CLICK GET") ||
                p.Text.EndsWith(" CLICK TIMING") || (p.Text.Contains(" TRACK SET ") &&
                (p.Text.Split(' ').Length==16 && p.Text.EndsWith(" 16918324") ||
                p.Text.Split(' ').Length==20 && p.Text.EndsWith(" 16918324 CLICK 600 20 0")))),"only allowed packet types");
            Console.WriteLine("OCR -> active slot #94 -> UDP OK");
            int beforeClose = b.Log.Count;
            int beforeStops = stops();
            w.CloseToTray=true;
            w.Close(); Pump();
            WaitUntil(()=>b.Log.Count>=beforeClose+2);
            Check(!w.IsVisible && w.Device.HasSession && stops()==beforeStops && b.Log.Last().Text.EndsWith(" TRACK GET"),
                "tray keeps current session alive");
            w.RequestExit();
            WaitUntil(()=>!w.IsVisible && !w.Device.HasSession);
            Check(b.Log.Last().Text.EndsWith(" STOP"),"application exits after stop");
            Console.WriteLine("Board UI + UDP loopback OK");
        }
        finally
        {
            if (w.IsLoaded || board.HasSession) { WaitFor(board.DisconnectAsync()); w.RequestExit(); }
            WaitFor(b.DisposeAsync().AsTask());
        }
    }
}
