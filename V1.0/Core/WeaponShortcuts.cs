using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace FusionDesk;

// 只轮询被启用的快捷键，按下沿触发，不阻拦或模拟前台应用的按键。
internal sealed class WeaponShortcuts : IDisposable
{
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    internal sealed record Choice(Key Key,string Label);
    public static Choice[] Choices { get; } = BuildChoices().ToArray();

    private static IEnumerable<Choice> BuildChoices()
    {
        yield return new(Key.None,"停用");
        for (var key=Key.F1;key<=Key.F24;key++) yield return new(key,key.ToString());
        foreach (var key in new[]{Key.Insert,Key.Home,Key.End,Key.PageUp,Key.PageDown,Key.Pause,Key.Scroll})
            yield return new(key,key.ToString());
        for (var key=Key.NumPad0;key<=Key.NumPad9;key++) yield return new(key,"小键盘 "+(key-Key.NumPad0));
        for (var key=Key.D0;key<=Key.D9;key++)
            if (key is not (Key.D1 or Key.D2)) yield return new(key,(key-Key.D0).ToString());
        for (var key=Key.A;key<=Key.Z;key++) yield return new(key,key.ToString());
    }

    public static string Label(Key key) => Choices.First(v=>v.Key==key).Label;
    public static bool Allowed(Key key) => Choices.Any(v=>v.Key==key);

    private readonly Window owner;
    private readonly Func<int,bool> pressed;
    private readonly DispatcherTimer timer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(12) };
    private bool weapons, one, two, power;
    private Key toggle;
    private int vk;
    public event Action<bool>? Selected;
    public event Action? ToggleRequested;

    public WeaponShortcuts(Window owner, Func<int,bool>? readKey=null)
    {
        this.owner = owner;
        pressed = readKey ?? (key=>GetAsyncKeyState(key)<0);
        timer.Tick += Poll;
    }

    public void Configure(bool enabled,bool useWeapons,Key key)
    {
        bool run=enabled && (useWeapons || key!=Key.None);
        if (timer.IsEnabled==run && weapons==useWeapons && toggle==key) return;
        weapons=useWeapons;
        toggle=key;
        vk=KeyInterop.VirtualKeyFromKey(key);
        one=run && weapons && pressed(0x31);
        two=run && weapons && pressed(0x32);
        power=run && vk!=0 && pressed(vk);
        timer.IsEnabled=run;
    }

    private void Poll(object? sender, EventArgs e)
    {
        bool typing=owner.IsActive && Keyboard.FocusedElement is TextBoxBase;
        bool blocked=!owner.IsEnabled || Keyboard.Modifiers!=ModifierKeys.None;
        Update(weapons && pressed(0x31),weapons && pressed(0x32),blocked,vk!=0 && pressed(vk),typing);
    }

    internal void Update(bool primary,bool secondary,bool blocked,bool toggleDown=false,bool typing=false)
    {
        bool selectOne=primary && !one, selectTwo=secondary && !two, switchPower=toggleDown && !power;
        one=primary;
        two=secondary;
        power=toggleDown;
        if (blocked) return;
        if (weapons && !typing && selectOne!=selectTwo) Selected?.Invoke(selectTwo);
        if (switchPower && toggle!=Key.None && (!typing || toggle is >= Key.F1 and <= Key.F24))
            ToggleRequested?.Invoke();
    }

    public void Dispose()
    {
        timer.Stop();
        timer.Tick -= Poll;
    }
}
