using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace FusionDesk.Views;

public partial class StatusWindow : Window
{
    private (string Operator,bool Secondary)? last;

    public StatusWindow()
    {
        InitializeComponent();
        Left = SystemParameters.WorkArea.Left + 14;
        Top = SystemParameters.WorkArea.Top + 14;
    }

    public void Refresh(Catalog catalog,DeskConfig config,bool enabled)
    {
        var op = catalog.Get(config.Current);
        var current = config.For(op);
        OperatorLabel.Text = op.Id + (op.Alias.Length > 0 ? "    " + op.Alias : "");
        OperatorLabel.ToolTip = OperatorLabel.Text;
        var accent = (Brush)FindResource(enabled ? "InUse" : "Off");
        OperatorLabel.Foreground = accent;
        var selection = (op.Id,current.SecondaryActive);
        bool changed = last != selection;
        last = selection;
        ShowSlot(FirstSlot,Weapon1,Parts1,current.Primary,"1   主",!current.SecondaryActive);
        ShowSlot(SecondSlot,Weapon2,Parts2,current.Secondary,"2   副",current.SecondaryActive);

        void ShowSlot(StackPanel group,TextBlock label,TextBlock parts,Slot slot,string key,bool active)
        {
            var a = slot.Read(catalog);
            label.Text = $"{key}    {slot.Weapon}";
            parts.Text = $"瞄具 {a.Scope.Replace("x","×")}    枪口 {a.Barrel}    握把 {a.Grip}";
            group.ToolTip = $"{label.Text}\n{parts.Text}";
            label.FontSize = active ? 19 : 14;
            parts.FontSize = active ? 13 : 12;
            label.Foreground = parts.Foreground = active ? accent : (Brush)FindResource("Inactive");
            group.Margin = new Thickness(0,active ? 8 : 6,0,0);
            if (!changed || !active || !IsVisible) return;
            var scale = new ScaleTransform();
            group.RenderTransform = scale;
            var pulse = new DoubleAnimation(.94,1,TimeSpan.FromMilliseconds(210))
                { EasingFunction = new BackEase {Amplitude=.45,EasingMode=EasingMode.EaseOut} };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty,pulse);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty,pulse);
        }
    }

    private void MoveWindow(object sender, MouseButtonEventArgs e)
    {
        if (!e.Handled && e.LeftButton==MouseButtonState.Pressed) DragMove();
    }

    private void HidePanel(object sender,RoutedEventArgs e) => Close();
}
