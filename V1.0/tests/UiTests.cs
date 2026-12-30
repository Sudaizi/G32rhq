using FusionDesk;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static partial class Program
{
    private static void Pump()
    {
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static void WaitFor(Task task)
    {
        Task timeout = Task.Delay(TimeSpan.FromSeconds(15));
        while (!task.IsCompleted && !timeout.IsCompleted)
        {
            Pump();
            System.Threading.Thread.Sleep(8);
        }
        if (!task.IsCompleted) throw new TimeoutException("UI timeout");
        task.GetAwaiter().GetResult();
        Pump();
    }

    private static void SavePreview(MainWindow w,string file, double scale=1)
    {
        Pump();
        w.Root.UpdateLayout();
        int width = (int)Math.Ceiling(w.Root.ActualWidth*scale), height = (int)Math.Ceiling(w.Root.ActualHeight*scale);
        var target = new RenderTargetBitmap(width,height,96*scale,96*scale,PixelFormats.Pbgra32);
        target.Render(w.Root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(target));
        var root = Path.Combine(Directory.GetCurrentDirectory(),"artifacts");
        Directory.CreateDirectory(root);
        using var stream = File.Create(Path.Combine(root,file+".png"));
        png.Save(stream);
    }

    private static Application CreateTestApplication()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/FusionDesk;component/Views/Controls.xaml",UriKind.Absolute)
        });
        return app;
    }

    private static void TestUi(bool detect)
    {
        var app=CreateTestApplication();
        string folder = Path.Combine(Scratch,"ui");
        MainWindow TestWindow() => new(folder)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -26000, Top = -26000, ShowInTaskbar = false, ShowActivated = false,
            Width = 1150, Height = 805
        };
        var w = TestWindow();
        w.Show();
        Pump();
        SavePreview(w,"loadouts");
        w.BoardTab.IsChecked=true;
        SavePreview(w,"board");
        w.StealthTab.IsChecked=true;
        Pump();
        Check(w.Stealth.Visibility==Visibility.Visible && w.Stealth.CandidateCount + w.Stealth.ExcludedCount > 0,"stealth tab scan");
        SavePreview(w,"stealth");
        w.LoadoutsTab.IsChecked=true;
        var loadouts = w.Loadouts;
        Check(loadouts.Roster.Items.Count==78,"UI roster");
        Check((string)loadouts.Primary.Weapon.SelectedItem=="R4-C","default slot");
        loadouts.Primary.Scope.SelectedIndex=1;
        loadouts.Primary.Barrel.SelectedItem="补偿";
        loadouts.Primary.Grip.SelectedItem="垂直";
        loadouts.Primary.Weapon.SelectedIndex=1;
        loadouts.Primary.Weapon.SelectedIndex=0;
        Check((string)loadouts.Primary.Grip.SelectedItem=="垂直","remember weapon attachments");
        loadouts.ActiveSlot.SelectedIndex=1;
        Check(w.Manager.Data.Loadouts["ASH"].SecondaryActive,"switch to secondary");
        loadouts.ActiveSlot.SelectedIndex=0;
        loadouts.Search.Text="医生";
        Check(loadouts.Roster.Items.Count==1,"Chinese alias search");
        loadouts.Roster.SelectedIndex=0;
        Check(w.Manager.Data.Current=="DOC","select operator");
        loadouts.Search.Clear();
        w.SenseTab.IsChecked=true;
        Pump();
        w.Sense.Yaw.Text="0";
        Check(w.Sense.HasInvalidInput && w.Manager.Data.Sensitivity.Yaw==50,"ignore invalid edits");
        w.Sense.Yaw.Text="25";
        Check(!w.Sense.HasInvalidInput && w.Manager.Data.Sensitivity.Yaw==25,"edit sensitivity");
        SavePreview(w,"sensitivity-manual");
        w.VisionTab.IsChecked=true;
        SavePreview(w,"vision-start");
        WaitFor(w.Vision.Demo());
        Check(w.Vision.Current?.Operator?.Id=="ASH" && w.Vision.Apply.IsEnabled,"demo recognition");
        SavePreview(w,"vision");
        SavePreview(w,"vision-150",1.5);
        w.Vision.Override.SelectedIndex=Array.FindIndex(Lib.Operators,o=>o.Id=="ACE")+1;
        Check(w.Vision.Current?.Operator?.Id=="ACE" && w.Vision.Current?.Primary==null,"manual correction");
        w.Vision.Override.SelectedIndex=0;
        w.Vision.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        Check(w.LoadoutsTab.IsChecked==true && w.Manager.Data.Current=="ASH","apply result");
        Check((string)loadouts.Secondary.Weapon.SelectedItem=="5.7 USG","apply secondary");
        Check((string)loadouts.Primary.Barrel.SelectedItem=="补偿","recognition keeps attachments");
        w.VisionTab.IsChecked=true;
        foreach (var format in new[] {System.Drawing.Imaging.ImageFormat.Png,System.Drawing.Imaging.ImageFormat.Jpeg,System.Drawing.Imaging.ImageFormat.Bmp})
        {
            var path=Path.Combine(Scratch,"测试图 🖼."+format.ToString().ToLowerInvariant());
            using (var im=Frames.Sample(Lib.Resolve("",1920,1080,new()),"ACE","AK-12","P9",false,false)) im.Save(path,format);
            WaitFor(w.Vision.LoadImage(path));
            Check(w.Vision.Current is {Operator.Id:"ACE", Primary:"AK-12", Secondary:"P9"},"image import "+format);
            File.Delete(path);
        }
        w.Vision.Weapons.IsChecked=false;
        w.Vision.Weapons.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitUntil(()=>!w.Vision.IsBusy);
        Check(w.Vision.Current is {Operator.Id:"ACE", Primary:null, Secondary:null},"operator only");
        w.Vision.Weapons.IsChecked=true;
        w.Vision.Weapons.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitUntil(()=>!w.Vision.IsBusy);
        Check(w.Vision.Current?.Primary=="AK-12","enable weapons");
        WaitFor(w.Vision.LoadImage(Path.Combine(Scratch,"NoSuchFile.png")));
        Check(!w.Vision.Apply.IsEnabled && w.Vision.Current==null,"invalid image clears stale result");
        WaitFor(w.Vision.Demo());
        w.LoadoutsTab.IsChecked=true;
        w.Width=954; w.Height=630;
        SavePreview(w,"small-loadouts");
        w.VisionTab.IsChecked=true;
        SavePreview(w,"small-vision");
        w.SenseTab.IsChecked=true;
        SavePreview(w,"small-sensitivity");
        SavePreview(w,"small-125",1.25);
        w.BoardTab.IsChecked=true;
        SavePreview(w,"small-board");
        w.Close();
        Pump();
        var recovered = TestWindow();
        recovered.Show();
        Pump();
        Check(recovered.Manager.Data.Sensitivity.Yaw==25 && (string)recovered.Loadouts.Primary.Grip.SelectedItem=="垂直","restart");
        recovered.Close();
        TestDesktopUi();
        TestTrayMenu();
        TestPowerUi();
        TestSettingsUi();
        if (detect) TestLocalGameUi();
        TestBoardUi(TestWindow,app);
        TestNoDataWeaponUi(app);
        app.Shutdown();
        Console.WriteLine("UI & restart OK");
    }
    private static void WaitUntil(Func<bool> condition)
    {
        Task timeout=Task.Delay(15000);
        while (!condition() && !timeout.IsCompleted) { Pump(); System.Threading.Thread.Sleep(8); }
        if (!condition()) throw new TimeoutException("UI condition not met");
    }
}
