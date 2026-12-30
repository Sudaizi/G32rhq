using FusionDesk.Board;
using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;

namespace FusionDesk.Views;

public partial class BoardView
{
    private string? clickError;
    private ClickSettings CurrentClick => data.ClickFor(catalog,Slot.Weapon,Current.SecondaryActive);
    internal bool ClickSupported => !Connected || link!.Status.Click!=null;
    internal event Action<bool>? ClickOptionsChanged;

    private void LoadClicks()
    {
        var settings=CurrentClick;
        ClickEnabled.IsChecked=settings.Enabled;
        ClickOnly.IsChecked=settings.Only;
        ClickRpm.Text=settings.Rpm.ToString(CultureInfo.InvariantCulture);
        ClickHold.Text=settings.HoldMs.ToString(CultureInfo.InvariantCulture);
        ClickLimit.Text=settings.LimitMs.ToString(CultureInfo.InvariantCulture);
        clickError=null;
        UpdateClickInputs();
    }

    private void UpdateClickInputs()
    {
        bool enabled=ClickEnabled.IsChecked==true;
        bool only=enabled && ClickOnly.IsChecked==true;
        ClickOptions.IsEnabled=ClickSupported;
        ClickFields.IsEnabled=ClickSupported && enabled;
        ClickFields.Opacity=ClickFields.IsEnabled ? 1 : .48;
        ClickOnly.IsEnabled=enabled;
        Number.IsEnabled=TrimFields.IsEnabled=!only;
        int rpm=Int(ClickRpm);
        ClickHold.ToolTip=rpm is >=1 and <=3000 ? $"当前射速允许 1 到 {60000/rpm-8} ms" : "请先输入有效射速";
        ClickOptionsChanged?.Invoke(ClickSupported);
    }

    private void ClickChanged(object sender,RoutedEventArgs e)
    {
        if (binding || data==null || !ClickSupported) return;
        var stored=CurrentClick;
        bool enabled=ClickEnabled.IsChecked==true;
        var next=enabled
            ? new ClickSettings(true,Int(ClickRpm),Int(ClickHold),Int(ClickLimit),ClickOnly.IsChecked==true)
            : stored with {Enabled=false,Only=false};
        try
        {
            data.SetClick(Slot.Weapon,Current.SecondaryActive,next);
            clickError=null;
            if (!enabled)
            {
                binding=true;
                LoadClicks();
                binding=false;
            }
            if (next.Only && !validParams)
            {
                binding=true;
                TrimX.Text=Slot.Board.TrimX.ToString(CultureInfo.InvariantCulture);
                TrimY.Text=Slot.Board.TrimY.ToString(CultureInfo.InvariantCulture);
                RefDpi.Text=Slot.Board.ReferenceDpi.ToString(CultureInfo.InvariantCulture);
                binding=false;
                validParams=true;
            }
            if (next!=stored) Edited?.Invoke();
        }
        catch (InvalidDataException ex) { clickError=ex.Message; }
        UpdateClickInputs();
        RefreshProfile();
    }

    private BoardSelection ComposeSelection()
    {
        if (clickError!=null) throw new InvalidDataException(clickError);
        var settings=CurrentClick;
        var clicks=ClickSupported ? settings.ForMode(Slot.Board.Mode) : null;
        if (settings.Only)
        {
            if (!ClickSupported) throw new InvalidDataException("当前固件不支持仅连点，请更新固件。");
            return new(null,clicks);
        }
        if (InvalidSensitivity?.Invoke()==true) throw new InvalidDataException("请先修正灵敏度页的无效输入。");
        if (!validParams) throw new InvalidDataException("请核对触发方式、微调和参考 DPI。");
        if (Slot.Board.ManualFor==BoardIndex.Key(Slot.Weapon,Slot.Read(catalog)) && Number.SelectedIndex==0)
            throw new InvalidDataException("手选编号已不在当前库，请重新指定。");
        return new(index.Compose(Slot,catalog,data.EffectiveSensitivity),clicks);
    }

    private void DisplayClickStatus(SessionStatus? state)
    {
        var clicks=state?.Click;
        bool online=state?.Connected==true;
        ClickState.Foreground=(Brush)FindResource(!online || state!.Waiting ? "Soft" :
            clicks==null ? "Amber" : clicks.Enabled ? "Mint" : "Soft");
        ClickState.Text=!online ? "连接后读取" : state!.Waiting ? "等待回包" :
            clicks==null ? "固件不支持" : clicks.Profile is not { } profile ? "未开启" :
            $"{(clicks.Active ? "连点中" : "已开启")}  ·  {profile.Rpm} RPM  ·  {clicks.Count} 次";
        ClickState.ToolTip=clicks?.Profile is { } p
            ? $"按下 {p.HoldMs} ms    "+(p.LimitMs==0 ? "不限时" : $"限时 {p.LimitMs} ms") : null;
        var timing=state?.Timing;
        ClickTimingText.Visibility=clicks?.Enabled==true && timing!=null && !state!.Waiting
            ? Visibility.Visible : Visibility.Collapsed;
        ClickTimingText.Text=timing==null ? "" :
            $"计划间隔 {timing.MinimumMs}–{timing.MaximumMs} ms     最近一次 "+
            (timing.LastMs==0 ? "—" : $"{timing.LastMs} ms");
    }
}
