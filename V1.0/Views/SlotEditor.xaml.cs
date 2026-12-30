using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace FusionDesk.Views;

public partial class SlotEditor : UserControl
{
    private Catalog catalog = null!;
    private Slot slot = null!;
    private DeskConfig data = null!;
    private bool updating, isSecondary;
    public event Action? Edited;

    public SlotEditor() => InitializeComponent();

    public void SetActive(bool current, bool animate)
    {
        CurrentMark.Visibility = current ? Visibility.Visible : Visibility.Collapsed;
        CardFrame.BorderBrush = (Brush)FindResource(current ? "Mint" : "Line");
        CardFrame.Background = current ? new SolidColorBrush(Color.FromRgb(24,42,46)) : (Brush)FindResource("Surface");
        Heading.Foreground = (Brush)FindResource(current ? "Mint" : "Ink");
        if (!current || !animate || !IsVisible) return;
        var flash = new DoubleAnimation(.97,1,TimeSpan.FromMilliseconds(185))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        Emphasis.BeginAnimation(ScaleTransform.ScaleXProperty,flash);
        Emphasis.BeginAnimation(ScaleTransform.ScaleYProperty,flash);
    }

    public void ShowSlot(Catalog source, DeskConfig config, OperatorInfo op, Slot value, bool secondary)
    {
        catalog = source;
        data = config;
        isSecondary=secondary;
        slot = value;
        updating = true;
        Heading.Text = secondary ? "副武器" : "主武器";
        Number.Text = secondary ? "2" : "1";
        if (secondary)
        {
            Number.Foreground = new SolidColorBrush(Color.FromRgb(159,192,255));
            NumberTag.Background = new SolidColorBrush(Color.FromRgb(37,53,79));
        }
        Fill(Weapon, op.Options(secondary), slot.Weapon);
        FillOptions();
        updating = false;
    }

    private static void Fill(ComboBox box, string[] values, string selected)
    {
        box.ItemsSource = values;
        box.SelectedItem = selected;
        box.IsEnabled = values.Length > 1;
        box.ToolTip = values.Length == 1 ? (selected == WeaponInfo.None ? "此武器不支持该类配件" : "仅有一个可用选项") : null;
    }

    private void FillOptions()
    {
        var info = catalog.Weapons[slot.Weapon];
        var saved = slot.Read(catalog);
        Fill(Scope, info.ScopeOptions, saved.Scope);
        Fill(Barrel, info.BarrelOptions, saved.Barrel);
        Fill(Grip, info.GripOptions, saved.Grip);
        RefreshClick();
    }

    internal void RefreshClick()
    {
        if (slot==null) return;
        var settings=data.ClickFor(catalog,slot.Weapon,isSecondary);
        ClickEnabled.IsChecked=settings.Enabled;
        ClickSummary.Text=!ClickEnabled.IsEnabled ? "固件不支持" : !settings.Enabled ? "已关闭" :
            (settings.Only ? "仅连点   " : "")+$"{settings.Rpm} RPM  ·  {settings.HoldMs} ms";
        ClickSummary.ToolTip=settings.LimitMs==0 ? "按住期间不限时" : $"每次限时 {settings.LimitMs} ms";
    }

    private void ChangeClick(object sender,RoutedEventArgs e)
    {
        if (updating || !ClickEnabled.IsEnabled) return;
        var value=data.ClickFor(catalog,slot.Weapon,isSecondary);
        bool enabled=ClickEnabled.IsChecked==true;
        data.SetClick(slot.Weapon,isSecondary,value with {Enabled=enabled,Only=enabled && value.Only});
        RefreshClick();
        Edited?.Invoke();
    }

    private void WeaponChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updating || Weapon.SelectedItem is not string name) return;
        slot.Weapon = name;
        updating = true;
        FillOptions();
        updating = false;
        Edited?.Invoke();
    }

    private void OptionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updating || Scope.SelectedItem is not string scope || Barrel.SelectedItem is not string barrel ||
            Grip.SelectedItem is not string grip) return;
        slot.Set(catalog, new Attachments(scope, barrel, grip));
        Edited?.Invoke();
    }

    private void Reset(object sender, RoutedEventArgs e)
    {
        slot.Saved.Remove(slot.Weapon);
        updating = true;
        FillOptions();
        updating = false;
        Edited?.Invoke();
    }
}
