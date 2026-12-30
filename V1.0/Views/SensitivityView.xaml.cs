using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FusionDesk.Views;

public partial class SensitivityView : UserControl
{
    private DeskConfig data = null!;
    private Catalog catalog = null!;
    private bool binding;
    private int editVersion;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    public event Action? Edited;
    public event Action? Validated;
    public event Action<string>? Message;
    public bool HasInvalidInput => ErrorText.Text.Length != 0;

    public SensitivityView()
    {
        InitializeComponent();
        watcher.Tick += WatchFile;
        changeDelay.Tick += WatchFile;
    }

    public void Bind(DeskConfig config, Catalog source)
    {
        if (data != null) StopForImport();
        data = config;
        catalog = source;
        Populate();
    }
    private void Populate(bool keepDpiEdit = false)
    {
        var s = data.EffectiveSensitivity;
        binding = true;
        Enabled.IsChecked = s.Enabled;
        Specific.IsChecked = s.Specific;
        Yaw.Text = s.Yaw.ToString(Invariant);
        Pitch.Text = s.Pitch.ToString(Invariant);
        Unit.Text = s.Multiplier.ToString(Invariant);
        Fov.Text = s.Fov.ToString(Invariant);
        if (!keepDpiEdit)
        {
            Dpi.Text = s.Dpi.ToString(Invariant);
            ErrorText.Text = "";
        }
        Global.Text = s.GlobalAds.ToString(Invariant);
        Ads1.Text = s.Ads1.ToString(Invariant);
        Ads25.Text = s.Ads25.ToString(Invariant);
        Ads35.Text = s.Ads35.ToString(Invariant);
        binding = false;
        ZoomEntries.Visibility = s.Specific ? Visibility.Visible : Visibility.Collapsed;
        Unified.Visibility = s.Specific ? Visibility.Collapsed : Visibility.Visible;
        Refresh();
    }

    private void Changed(object sender, RoutedEventArgs e)
    {
        if (binding || data == null) return;
        editVersion++;
        bool individual = Specific.IsChecked == true;
        bool wasInvalid = HasInvalidInput;
        var original = data.Sensitivity;
        ZoomEntries.Visibility = individual ? Visibility.Visible : Visibility.Collapsed;
        Unified.Visibility = individual ? Visibility.Collapsed : Visibility.Visible;
        double Parse(TextBox box, string label)
        {
            if (!double.TryParse(box.Text.Trim(),NumberStyles.AllowDecimalPoint,Invariant,out var n) || !double.IsFinite(n))
                throw new InvalidDataException("请填写有效的" + label + "。");
            return n;
        }
        try
        {
            var old = data.Sensitivity;
            if (!int.TryParse(Dpi.Text.Trim(),NumberStyles.None,Invariant,out int dpi))
                throw new InvalidDataException("DPI 需要填写整数。");
            var next = new Sensitivity
            {
                Enabled = Enabled.IsChecked == true, Specific = individual,
                Yaw = Parse(Yaw, "水平灵敏度"), Pitch = Parse(Pitch, "垂直灵敏度"),
                Fov = Parse(Fov, "视野"), Multiplier = Parse(Unit, "鼠标乘数"), Dpi = dpi,
                GlobalAds = individual ? old.GlobalAds : Parse(Global, "统一开镜灵敏度"),
                Ads1 = individual ? Parse(Ads1, "1.0× 灵敏度") : old.Ads1,
                Ads25 = individual ? Parse(Ads25, "2.5× 灵敏度") : old.Ads25,
                Ads35 = individual ? Parse(Ads35, "3.5× 灵敏度") : old.Ads35
            };
            next.Validate();
            ErrorText.Text = "";
            data.Sensitivity = data.GameValues == null ? next : old with
            {
                Enabled = next.Enabled, Dpi = data.GameValues.Dpi == null ? next.Dpi : old.Dpi
            };
            if (old != data.Sensitivity) Edited?.Invoke();
        }
        catch (InvalidDataException ex) { ErrorText.Text = ex.Message + " 当前显示上次有效结果。"; }
        Refresh();
        if (original != data.Sensitivity || wasInvalid != HasInvalidInput) Validated?.Invoke();
    }

    private static string Format(double n) => n.ToString(n is >= 1000 or < .0001 ? "0.###E+0" : "0.0000", Invariant);

    public void Refresh()
    {
        RefreshSource();
        var s = data.EffectiveSensitivity;
        Mode.Text = HasInvalidInput ? "上次有效结果" : s.Enabled ? "换算已开启" : "换算已关闭";
        Mode.Foreground = (Brush)FindResource(HasInvalidInput ? "Amber" : "Mint");
        Results.ItemsSource = new[] { "基础", "1.0x", "2.5x", "3.5x" }.Select(scope => {
            var pair = s.Convert(scope);
            return new { Zoom = scope.Replace("x","×"), X = Format(pair.X), Y = Format(pair.Y) };
        }).ToArray();
        FovResult.Text = s.FovScale.ToString("0.000000",Invariant);
        var pair = data.For(catalog.Get(data.Current));
        CurrentSlot.Text = pair.SecondaryActive ? "当前副武器" : "当前主武器";
        var slot = pair.Active();
        var zoom = slot.Read(catalog).Scope;
        Selection.Text = $"{data.Current}   /   {slot.Weapon}   ·   {(zoom == WeaponInfo.None ? "基础" : zoom.Replace("x","×"))}";
        var preview = slot.Board.Mode==1 ? "基础" : zoom==WeaponInfo.None ? "1.0x" : zoom;
        var final = s.Convert(preview).Times(s.FovScale);
        FinalScale.Text = $"含视野修正     X   {Format(final.X)}      Y   {Format(final.Y)}";
    }

    private void Reset(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(Window.GetWindow(this),"将恢复基础输入和开镜灵敏度，保留干员配装。","恢复默认参数",
            MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        editVersion++;
        data.Sensitivity = new();
        Populate();
        Edited?.Invoke();
        Validated?.Invoke();
    }
}
