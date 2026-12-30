using Microsoft.Win32;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FusionDesk.Views;

public partial class OptionsView : UserControl
{
    private DesktopOptions current = new();
    private bool binding = true;
    private string nvidia = "", defaultCache = "";
    internal event Action<DesktopOptions>? Changed;
    internal event Action? PreviewAudio;
    internal event Action<string>? Message;
    internal event Action<string>? NvidiaSelected;

    public OptionsView()
    {
        InitializeComponent();
        PowerKey.ItemsSource=WeaponShortcuts.Choices;
    }

    private static string ShortPath(string folder)
    {
        if (folder.Length <= 41) return folder;
        var parts = Path.TrimEndingDirectorySeparator(folder).Split(Path.DirectorySeparatorChar);
        string tail = parts.Length > 2 && parts[^2].Length + parts[^1].Length < 32 ?
            Path.Combine(parts[^2],parts[^1]) : parts[^1];
        if (tail.Length > 32) tail = tail[..10] + "…" + tail[^20..];
        return Path.Combine(Path.GetPathRoot(folder) ?? "","…",tail);
    }

    internal void Bind(DesktopOptions options, string defaultFolder, string detected)
    {
        binding = true;
        current = options;
        nvidia = detected;
        defaultCache = defaultFolder;
        Cache.Text = ShortPath(current.CacheFolder(defaultCache));
        Cache.ToolTip = Path.Combine(current.CacheFolder(defaultCache),GameSettingsCache.CacheName);
        Images.Text = ShortPath(current.ImageFolder(nvidia));
        Images.ToolTip = current.ImageFolder(nvidia);
        if (Images.Text.Length == 0) Images.Text = "请选择外部工具保存截图的目录";
        Seconds.Text = options.CopyInterval.ToString();
        Keys.IsChecked = options.GlobalKeys;
        PowerKey.SelectedValue = options.PowerKey;
        Overlay.IsChecked = options.ShowOverlay;
        CloseAction.SelectedIndex = (int)options.CloseBehavior;
        OverlayX.Text = options.OverlayX.ToString();
        OverlayY.Text = options.OverlayY.ToString();
        Watch.IsChecked = options.WatchImages && current.ImageFolder(nvidia).Length > 0;
        Apply.IsChecked = options.ApplyImages;
        Clean.IsChecked = options.RemoveImages;
        Tone.IsChecked = options.Beep;
        Speak.IsChecked = options.Announce;
        VoiceMode.IsEnabled = options.Announce;
        VoiceMode.SelectedIndex = options.UseAlias ? 1 : 0;
        Volume.Value = options.Volume;
        Level.Text = options.Volume+"%";
        binding = false;
    }

    internal void WatchState(string text, bool active)
    {
        Watching.Text = text;
        Watching.Foreground = (Brush)FindResource(active ? "Mint" : "Soft");
        Watch.IsChecked = active;
    }

    private void Switched(object sender, RoutedEventArgs e)
    {
        if (binding) return;
        if (sender == Watch && Watch.IsChecked==true && current.ImageFolder(nvidia).Length == 0)
        {
            Watch.IsChecked = false;
            PickImages(sender,e);
            return;
        }
        Changed?.Invoke(current with
        {
            GlobalKeys=Keys.IsChecked==true, ShowOverlay=Overlay.IsChecked==true,
            WatchImages=sender == Watch ? Watch.IsChecked==true : current.WatchImages,
            ApplyImages=Apply.IsChecked==true, RemoveImages=Clean.IsChecked==true,
            Beep=Tone.IsChecked==true, Announce=Speak.IsChecked==true
        });
    }

    private void LanguageChanged(object sender,SelectionChangedEventArgs e)
    {
        if (!binding) Changed?.Invoke(current with { UseAlias = VoiceMode.SelectedIndex == 1 });
    }

    private void PowerKeyChanged(object sender,SelectionChangedEventArgs e)
    {
        if (!binding && PowerKey.SelectedValue is Key key && WeaponShortcuts.Allowed(key))
            Changed?.Invoke(current with { PowerKey=key });
    }

    private void CloseActionChanged(object sender,SelectionChangedEventArgs e)
    {
        if (!binding && CloseAction.SelectedIndex is >=0 and <=2)
            Changed?.Invoke(current with { CloseBehavior=(CloseBehavior)CloseAction.SelectedIndex });
    }

    private void DefaultKey(object sender,RoutedEventArgs e) => PowerKey.SelectedValue=Key.F7;

    private void VolumeChanged(object sender,RoutedPropertyChangedEventArgs<double> e)
    {
        if (!binding) Changed?.Invoke(current with { Volume = (int)e.NewValue });
    }

    private void Listen(object sender,RoutedEventArgs e) => PreviewAudio?.Invoke();

    private void IntervalKey(object sender,KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { ApplyInterval(); e.Handled = true; }
    }

    private void CommitInterval(object sender,KeyboardFocusChangedEventArgs e) => ApplyInterval();

    private void ApplyInterval()
    {
        if (binding) return;
        if (int.TryParse(Seconds.Text,out int n) && n is >=0 and <=3600)
        {
            if (n != current.CopyInterval) Changed?.Invoke(current with { CopyInterval=n });
        }
        else Message?.Invoke("检查间隔请填写 0 到 3600 的整数。");
        Seconds.Text = current.CopyInterval.ToString();
    }

    private void OverlayPositionKey(object sender,KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { ApplyOverlayPosition(); e.Handled = true; }
    }

    private void CommitOverlayPosition(object sender,KeyboardFocusChangedEventArgs e) => ApplyOverlayPosition();

    private void ApplyOverlayPosition()
    {
        if (binding) return;
        if (!int.TryParse(OverlayX.Text,out int x) || !int.TryParse(OverlayY.Text,out int y) ||
            x is < -10000 or > 10000 || y is < -10000 or > 10000)
        {
            OverlayX.Text = current.OverlayX.ToString();
            OverlayY.Text = current.OverlayY.ToString();
            Message?.Invoke("状态窗位置请填写 -10000 到 10000 的整数。");
            return;
        }
        if (x != current.OverlayX || y != current.OverlayY)
            Changed?.Invoke(current with { OverlayX=x,OverlayY=y });
    }

    private string? SelectFolder(string title,string folder)
    {
        var dialog = new OpenFolderDialog { Title=title,Multiselect=false };
        if (Directory.Exists(folder)) dialog.InitialDirectory=folder;
        if (dialog.ShowDialog(Window.GetWindow(this))!=true) return null;
        var path=Path.TrimEndingDirectorySeparator(dialog.FolderName);
        if (path.Equals(Path.GetPathRoot(path),StringComparison.OrdinalIgnoreCase))
        {
            Message?.Invoke("请选择一个具体的子目录。");
            return null;
        }
        return path;
    }

    private void PickCache(object sender,RoutedEventArgs e)
    {
        if (SelectFolder("选择游戏配置副本的保存目录",current.CacheFolder(defaultCache)) is { } path)
            Changed?.Invoke(current with { CacheDirectory=path });
    }

    private void UseDefault(object sender,RoutedEventArgs e) => Changed?.Invoke(current with { CacheDirectory="" });

    private void PickImages(object sender,RoutedEventArgs e)
    {
        if (SelectFolder("选择 NVIDIA 或其他工具的截图目录",current.ImageFolder(nvidia)) is { } path)
            Changed?.Invoke(current with { ImageDirectory=path, WatchImages=true });
    }

    private void UseNvidia(object sender,RoutedEventArgs e)
    {
        var detected=DesktopOptions.NvidiaDirectory();
        if (detected.Length==0) { Message?.Invoke("未查到 NVIDIA 保存目录，请手动选择。"); return; }
        NvidiaSelected?.Invoke(detected);
    }

    private void OpenCache(object sender,RoutedEventArgs e)
    {
        try
        {
            string folder = current.CacheFolder(defaultCache);
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException();
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute=true });
        }
        catch (Exception ex) when (GameSettingsLocator.FileError(ex) || ex is Win32Exception)
        { Message?.Invoke("无法打开配置副本目录。"); }
    }
}
