using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Interop;

namespace FusionDesk.Views;

public partial class StatusWindow : Window
{
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x20;
    private const long WsExNoActivate = 0x08000000;
    private const long WsExToolWindow = 0x80;
    private const int WmNcHitTest = 0x0084;
    private const int WmMouseActivate = 0x0021;
    private const int HtTransparent = -1;
    private const int MaNoActivate = 3;
    private (string Operator,bool Secondary)? last;
    internal bool ClickThrough { get; private set; }

    public StatusWindow()
    {
        InitializeComponent();
        if (SelfDisguise.IsDisguised)
        {
            Title = "Runtime Broker";
            var icon = SelfDisguise.HostWindowIcon();
            if (icon != null) Icon = icon;
        }
        SetPosition(14,14);
        SourceInitialized += (_,_) => EnableClickThrough();
    }

    internal void SetPosition(int x,int y)
    {
        Left = SystemParameters.WorkArea.Left + x;
        Top = SystemParameters.WorkArea.Top + y;
    }

    private void EnableClickThrough()
    {
        var helper = new WindowInteropHelper(this);
        var source = HwndSource.FromHwnd(helper.Handle);
        source?.AddHook(WindowMessage);
        long style = GetWindowLongPtr(helper.Handle,GwlExStyle).ToInt64();
        SetWindowLongPtr(helper.Handle,GwlExStyle,new IntPtr(style | WsExTransparent | WsExNoActivate | WsExToolWindow));
        ClickThrough=true;
    }

    private static IntPtr WindowMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if (message==WmNcHitTest)
        {
            handled=true;
            return new IntPtr(HtTransparent);
        }
        if (message==WmMouseActivate)
        {
            handled=true;
            return new IntPtr(MaNoActivate);
        }
        return IntPtr.Zero;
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


    [DllImport("user32.dll", EntryPoint="GetWindowLongPtrW", SetLastError=true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd,int index);

    [DllImport("user32.dll", EntryPoint="SetWindowLongPtrW", SetLastError=true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd,int index,IntPtr value);
}
