using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FusionDesk;
using FusionDesk.Views;

internal static partial class Program
{
    private static void TestTrayMenu()
    {
        var folder = Path.Combine(Scratch,"shell");
        var settings = new DesktopOptions
        {
            ShowOverlay=false,GlobalKeys=false,WatchImages=false,RemoveImages=false,
            ImageDirectory=folder,CacheDirectory=folder,Beep=false,Announce=false,HideSelf=false,AutoInject=false
        };
        settings.Save(folder);
        var w = new MainWindow(folder,[],true)
        {
            Left=-26000,Top=-26000,ShowActivated=false,ShowInTaskbar=false,
            WindowStartupLocation=WindowStartupLocation.Manual
        };
        w.Show();
        Pump();
        var menu=w.TrayMenu!;
        Check(w.CloseToTray && menu!=null && !w.Watching,"real NotifyIcon menu initialized without enabling a live watcher");
        w.Close();
        Pump();
        Check(!w.IsVisible,"X hides in shell mode");
        menu!.Items[0].PerformClick();
        Pump();
        Check(w.IsVisible,"restore menu command");
        w.Close();
        Pump();
        menu.Items[menu.Items.Count-1].PerformClick();
        Pump();
        Check(!w.IsLoaded && w.TrayMenu==null,"tray exit disposes background services");
        Console.WriteLine("NotifyIcon menu restore and exit OK");
    }

    private static void TestDesktopUi()
    {
        string root=Path.Combine(Scratch,"desktop");
        string folder=Path.Combine(root,"prefs");
        string docs=Path.Combine(root,"docs");
        string input=Path.Combine(root,"NVIDIA");
        string game=Path.Combine(input,"Rainbow Six Siege");
        Directory.CreateDirectory(game);
        var ini=AccountIni(docs,"12345678-0000-0000-0000-000000000000",Ini(16),14);
        var path=Path.Combine(game,"existing.png");
        using (var img=Frames.Sample(Lib.Resolve("",1920,1080,new()),"ACE","AK-12","P9",false))
            img.Save(path,System.Drawing.Imaging.ImageFormat.Png);
        var bytes=File.ReadAllBytes(path);
        File.SetCreationTimeUtc(path,DateTime.UtcNow.AddDays(-2));
        var config=new DesktopOptions { ImageDirectory=input,CopyInterval=0,RemoveImages=true };
        config.Save(folder);
        MainWindow Start()
        {
            var app=new MainWindow(folder,[docs])
            {
                Left=-26000,Top=-26000,ShowActivated=false,ShowInTaskbar=false,
                WindowStartupLocation=WindowStartupLocation.Manual,Width=1150,Height=805
            };
            app.Show(); Pump();
            WaitUntil(()=>!app.Sense.ReadingFiles);
            app.CloseToTray=true;
            return app;
        }
        var w=Start();
        try
        {
            Check(w.Sense.Yaw.Text=="16" && w.Watching && File.Exists(w.Sense.Locator.Cache.FilePath),"launch reads snapshot and starts watching");
            Check(!w.Device.HasSession,"no connection at startup");
            w.SettingsTab.IsChecked=true;
            SavePreview(w,"settings");
            w.Width=954; w.Height=640;
            SavePreview(w,"small-settings");
            w.Width=1150; w.Height=805;
            var settings=w.Preferences;
            settings.Volume.Value=28;
            settings.VoiceMode.SelectedIndex=1;
            Check(w.Options.Volume==28 && w.Options.UseAlias && settings.Level.Text=="28%","settings volume and speech mode");
            settings.CloseAction.SelectedIndex=1;
            Check(w.Options.CloseBehavior==CloseBehavior.Minimize,"close behavior setting");
            settings.CloseAction.SelectedIndex=2;
            Check(w.Options.CloseBehavior==CloseBehavior.Tray,"tray behavior setting");
            int cues=0;
            AudioCue? last=null;
            w.AudioRequested+=cue=>{cues++; last=cue;};
            File.WriteAllText(ini,Ini(18));
            WaitFor(Task.Delay(650));
            Check(w.Sense.Yaw.Text=="16" && File.ReadAllText(w.Sense.Locator.Cache.FilePath)==Ini(16),"zero interval stops both polling and change watch");
            string blocked=Path.Combine(root,"blocked-cache");
            Directory.CreateDirectory(Path.Combine(blocked,GameSettingsCache.CacheName));
            w.ChangeOptions(w.Options with { CacheDirectory=blocked });
            Check(w.Options.CacheDirectory=="" && w.Sense.Yaw.Text=="16" && !w.Sense.ReadingFiles &&
                  File.ReadAllText(w.Sense.Locator.Cache.FilePath)==Ini(16),"failed destination leaves active account and cache intact");
            w.ChangeOptions(w.Options with { CacheDirectory=Path.Combine(root,"new-cache"),CopyInterval=42 });
            WaitUntil(()=>!w.Sense.ReadingFiles);
            Check(w.Sense.Yaw.Text=="18" && File.Exists(Path.Combine(root,"new-cache",GameSettingsCache.CacheName)) &&
                  Directory.GetFiles(Path.Combine(root,"new-cache")).Length==1,"custom copy directory takes effect without leftover probes");
            File.WriteAllText(ini,Ini(23));
            WaitUntil(()=>w.Sense.Yaw.Text=="23");
            Check(w.Options.CopyInterval==42,"file event updates ahead of long fallback interval");
            w.LoadoutsTab.IsChecked=true;
            var loadouts=w.Loadouts;
            w.Keys.Update(false,true,true);
            w.Keys.Update(false,true,false);
            Check(loadouts.ActiveSlot.SelectedIndex==0,"blocked key held down does not switch");
            w.Keys.Update(false,false,false);
            w.Keys.Update(false,true,false);
            Check(loadouts.ActiveSlot.SelectedIndex==1 &&
                  loadouts.SecondaryColumn.Width.Value>loadouts.PrimaryColumn.Width.Value &&
                  loadouts.Secondary.CurrentMark.Visibility==Visibility.Visible && w.Device.Choice.SelectedIndex==1,
                  "2 highlights and enlarges secondary and refreshes board");
            SavePreview(w,"secondary");
            PreviewOverlay();
            w.ChangeOptions(w.Options with {GlobalKeys=false});
            w.Keys.Update(true,false,false);
            Check(loadouts.ActiveSlot.SelectedIndex==1,"keys disabled");
            w.Keys.Update(false,false,false);
            w.ChangeOptions(w.Options with {GlobalKeys=true});
            w.Vision.Presets.SelectedIndex=Array.FindIndex(Lib.Layouts,p=>p.Id=="1920*1080 16:9")+1;
            w.ChangeOptions(w.Options with {CloseBehavior=CloseBehavior.Minimize});
            w.Close(); Pump();
            Check(w.IsVisible && w.WindowState==WindowState.Minimized,"close minimizes when selected");
            w.RestoreWindow(); Pump();
            Check(w.WindowState==WindowState.Normal && w.IsVisible,"restore after minimize");
            w.ChangeOptions(w.Options with {CloseBehavior=CloseBehavior.Tray});
            w.Close(); Pump();
            Check(!w.IsVisible && w.Watching,"close hides without stopping services");
            w.Keys.Update(true,false,false);
            w.Keys.Update(false,false,false);
            Check(loadouts.ActiveSlot.SelectedIndex==0,"global 1 operates while window is hidden");
            Check(File.Exists(path) && cues==0,"old screenshots are neither processed nor removed");
            var renamed=Path.Combine(game,"old-renamed.png");
            File.Move(path,renamed);
            WaitFor(Task.Delay(420));
            Check(File.Exists(renamed) && cues==0,"renaming an existing screenshot is not new input");

            string fresh=Path.Combine(game,"new.png");
            using (var output=File.Create(fresh))
            {
                output.Write(bytes,0,bytes.Length/2);
                output.Flush();
                WaitFor(Task.Delay(400));
                Check(cues==0 && File.Exists(fresh),"partial file stays intact");
                output.Write(bytes,bytes.Length/2,bytes.Length-bytes.Length/2);
            }
            WaitUntil(()=>cues==1 && !File.Exists(fresh));
            Check(!w.IsVisible && w.Manager.Data.Current=="ACE" && last is { Chinese:true,Volume:28 } && last.Text==Lib.Get("ACE").Alias,
                "one recognition and one audio cue in tray mode");
            var f1=Path.Combine(game,"capture-2.png");
            var f2=Path.Combine(game,"capture-3.png");
            File.WriteAllBytes(f1,bytes);
            File.WriteAllBytes(f2,bytes);
            WaitUntil(()=>cues==3 && !File.Exists(f1) && !File.Exists(f2));
            Check(w.Manager.Data.Current=="ACE" && !w.Device.HasSession,"successive screenshots play once each, no board connection");
            var fail=Path.Combine(game,"empty.png");
            using (var blank=new System.Drawing.Bitmap(1280,720))
                blank.Save(fail,System.Drawing.Imaging.ImageFormat.Png);
            WaitUntil(()=>w.Vision.WatchStatus.Text.Contains("未能可靠匹配"));
            Check(File.Exists(fail) && cues==3,"unrecognized image retained with no feedback");
            w.ChangeOptions(w.Options with { RemoveImages=false,ApplyImages=false });
            var keep=Path.Combine(game,"keep.png");
            File.WriteAllBytes(keep,bytes);
            WaitUntil(()=>cues==4 && !w.Vision.IsBusy);
            Check(File.Exists(keep),"cleanup toggle respected");
            w.RestoreWindow(); Pump();
            Check(w.IsVisible && w.Watching,"restore from tray");
            w.VisionTab.IsChecked=true;
            SavePreview(w,"vision-external");
            w.ChangeOptions(w.Options with {WatchImages=false});
            var ignored=Path.Combine(game,"ignored.png");
            File.WriteAllBytes(ignored,bytes);
            WaitFor(Task.Delay(440));
            Check(File.Exists(ignored) && cues==4 && !w.Watching,"stopped watcher ignores new files");
            WaitFor(w.Vision.LoadImage(ignored));
            Check(File.Exists(ignored) && cues==5,"manual image remains on disk");
            var ticket=ScreenshotFile.Inspect(input,ignored)!;
            using (var image=ticket.Load()) { }
            bytes[^10]^=42;
            File.WriteAllBytes(ignored,bytes);
            File.SetLastWriteTimeUtc(ignored,ticket.Written);
            Check(!ticket.RemoveRecognized() && File.Exists(ignored),"replacement file with the same size and time is protected");
            Check(ScreenshotFile.Inspect(folder,ignored)==null,"cleanup cannot leave the configured tree");
            w.RequestExit(); Pump();
            Check(!w.IsVisible && !w.Watching,"explicit exit stops watching");
            w=Start();
            Check(!w.Watching && w.Options is {Volume:28,UseAlias:true,CopyInterval:42,RemoveImages:false} &&
                w.Sense.Yaw.Text=="23","desktop settings survive restart");
            Console.WriteLine("Tray, file events, independent cache, slot keys, overlay, screenshot cleanup and sound events OK");
        }
        finally { if (w.IsLoaded) w.RequestExit(); Pump(); }
    }

    private static void PreviewOverlay()
    {
        var data=new DeskConfig {Current="ALIBI"};
        var loadout=data.For(Lib.Get(data.Current));
        loadout.SecondaryActive=true;
        var overlay=new StatusWindow {Left=-25000,Top=-25000};
        overlay.Refresh(Lib,data,false);
        overlay.Show(); Pump();
        try
        {
            Check(overlay.Topmost && !overlay.ShowActivated && overlay.Weapon2.FontSize>overlay.Weapon1.FontSize &&
                overlay.ClickThrough && !overlay.IsHitTestVisible && overlay.Parts2.Text.Contains("握把") &&
                overlay.OperatorLabel.Text.Contains("ALIBI"),"overlay is click-through and shows active equipment");
            overlay.SetPosition(31,47);
            Check(Math.Abs(overlay.Left-(SystemParameters.WorkArea.Left+31))<1.5 &&
                Math.Abs(overlay.Top-(SystemParameters.WorkArea.Top+47))<1.5,"overlay position follows settings");
            void SaveOverlay(string name)
            {
                Pump();
                var child=(FrameworkElement)overlay.Content;
                double bottom=overlay.Parts2.TranslatePoint(new Point(0,overlay.Parts2.ActualHeight),child).Y;
                Check(child.ActualHeight-bottom is >=0 and <=9,"overlay ends after secondary attachments without a status line or reserved space");
                var target=new RenderTargetBitmap((int)Math.Ceiling(child.ActualWidth*1.5),(int)Math.Ceiling(child.ActualHeight*1.5),144,144,PixelFormats.Pbgra32);
                target.Render(child);
                byte[] pixels=new byte[target.PixelWidth*target.PixelHeight*4];
                target.CopyPixels(pixels,target.PixelWidth*4,0);
                Check(pixels[3]==0 && Enumerable.Range(0,pixels.Length/4).Count(i=>pixels[i*4+3]==0)>pixels.Length/8,"overlay background is fully transparent");
                var png=new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(target));
                Directory.CreateDirectory("artifacts");
                using var output=File.Create("artifacts/"+name+".png");
                png.Save(output);
            }
            Check(((SolidColorBrush)overlay.Weapon2.Foreground).Color.R==255,"unconnected text is red");
            SaveOverlay("overlay");
            overlay.Refresh(Lib,data,true);
            Check(((SolidColorBrush)overlay.Weapon2.Foreground).Color.G>240,"confirmed configuration is green");
            SaveOverlay("overlay-active");
            loadout.SecondaryActive=false;
            overlay.Refresh(Lib,data,true);
            Check(overlay.Weapon1.FontSize>overlay.Weapon2.FontSize && overlay.Weapon1.Foreground==overlay.OperatorLabel.Foreground &&
                overlay.Weapon2.Foreground!=overlay.OperatorLabel.Foreground,"primary selection moves overlay emphasis to the first slot");
        }
        finally { overlay.Close(); Pump(); }
    }
}
