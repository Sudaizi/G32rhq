using FusionDesk.Board;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace FusionDesk.Views;

public partial class BoardView : UserControl
{
    private readonly BoardIndex index = BoardIndex.Load();
    private readonly DispatcherTimer watch = new() { Interval = TimeSpan.FromMilliseconds(130) };
    private readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private Catalog catalog = null!;
    private DeskConfig data = null!;
    private BoardSession? link;
    private CancellationTokenSource? opening;
    private Task? teardown;
    private BoardEntry[] available = [];
    private BoardSelection? candidate;
    private (string Operator,bool Secondary,string Weapon)? lastWeapon;
    private SessionStatus? displayed;
    private bool binding, sending, stopping, disconnecting, followAllowed;
    private bool validNetwork, validParams;
    private int operation;
    private string? validation, feedback;
    private bool feedbackError;
    private Loadout Current => data.For(catalog.Get(data.Current));
    private Slot Slot => Current.Active();
    public bool Connected => link?.Status.Connected==true;
    public bool HasSession => link!=null || opening!=null || disconnecting;
    public bool CanStop => Connected && !disconnecting && !stopping;
    internal bool PowerOn { get; private set; }
    private string powerKey="F7";
    internal string ActivityText { get; private set; } = "板卡未连接";
    public Func<bool>? InvalidSensitivity { get; set; }
    public event Action? Edited;
    public event Action? SlotSwitched;
    public event Action? OpenLoadouts;
    public event Action? OpenSense;
    public event Action<bool,bool,bool>? StateChanged;
    internal event Action<bool>? SyncPreference;
    public event Action<string>? Message;

    public BoardView()
    {
        InitializeComponent();
        Choice.ItemsSource = new[]{"主武器","副武器"};
        Mode.ItemsSource = new[]{"先右键后左键","按住左键"};
        watch.Tick += Watch;
        debounce.Tick += Sync;
        tuneDebounce.Tick += CommitTuning;
        StartDelay.ValueChanged += TuneChanged;
        NoiseRate.ValueChanged += TuneChanged;
    }

    public void Bind(Catalog source,DeskConfig config)
    {
        catalog=source;
        data=config;
        binding=true;
        Address.Text=data.Device.Address;
        Port.Text=data.Device.Port.ToString(CultureInfo.InvariantCulture);
        Local.Text=data.Device.LocalAddress;
        binding=false;
        CheckNetwork();
        Reload();
    }

    public void Reload()
    {
        binding=true;
        var slot=Slot;
        var identity=(data.Current,Current.SecondaryActive,slot.Weapon);
        bool switching=lastWeapon!=identity;
        lastWeapon=identity;
        var parts=slot.Read(catalog);
        CurrentWeapon.Text=$"{data.Current}   /   {slot.Weapon}";
        CurrentWeapon.ToolTip=CurrentWeapon.Text;
        CurrentParts.Text=$"瞄准镜 {parts.Scope}   ·   枪口 {parts.Barrel}   ·   握把 {parts.Grip}";
        Choice.SelectedIndex=Current.SecondaryActive ? 1 : 0;
        var config=slot.Board;
        Mode.SelectedIndex=config.Mode;
        TrimX.Text=config.TrimX.ToString();
        TrimY.Text=config.TrimY.ToString();
        RefDpi.Text=config.ReferenceDpi.ToString();
        string key=BoardIndex.Key(slot.Weapon,parts);
        var automatic=index.Match(key);
        available=index.Choices(slot.Weapon).ToArray();
        string autoLabel=automatic==null ? "自动  ·  未匹配板载编号" : "自动  ·  "+automatic.Label;
        Number.ItemsSource=new[]{autoLabel}.Concat(available.Select(a=>"手选  ·  "+a.Label)).ToArray();
        int manual=config.ManualFor==key ? Array.FindIndex(available,a=>a.Name==config.ManualName)+1 : 0;
        Number.SelectedIndex=manual;
        LoadClicks();
        binding=false;
        validParams=true;
        RefreshProfile(switching);
    }

    public void RefreshProfile() => RefreshProfile(false);

    private void RefreshProfile(bool switching)
    {
        var previous=candidate;
        candidate=null;
        validation=null;
        try { candidate=ComposeSelection(); }
        catch (InvalidDataException ex) { validation=ex.Message; }
        bool only=candidate is {Track:null,Click:not null};
        Parameters.Text=only ? "仅连点   ·   不启用压枪" : candidate?.Track?.Summary ?? "没有可下发的配置";
        Optics.Text=only ? "不需要板载编号和灵敏度" : candidate?.Track?.Details ?? "请核对配装与参数";
        if (candidate!=previous)
        {
            feedback=null;
            // 在同一把枪上取消唯一开启的功能时，不要顺带开启压枪。
            if (!switching && previous is {Track:null,Click:not null} && !CurrentClick.Enabled &&
                Follow.IsChecked==true && (sending || link?.Status.Enabled==true))
                _=StopAsync();
            else ScheduleSync(switching);
        }
        Display();
    }

    private static int Int(TextBox box) =>
        int.TryParse(box.Text.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out int n) ? n : -1;

    private void CheckNetwork()
    {
        LocalHint.Visibility=Local.Text.Length==0 ? Visibility.Visible : Visibility.Collapsed;
        var endpoint=new BoardEndpoint(Address.Text.Trim(), Int(Port), Local.Text.Trim());
        try
        {
            endpoint.Validate();
            validNetwork=true;
            NetworkNote.Text="USB2 直连时建议使用 192.168.77.2 / 24";
            NetworkNote.Foreground=(Brush)FindResource("Soft");
            if (endpoint!=data.Device) { data.Device=endpoint; Edited?.Invoke(); }
        }
        catch (InvalidDataException ex)
        {
            validNetwork=false;
            NetworkNote.Text=ex.Message;
            NetworkNote.Foreground=(Brush)FindResource("Error");
        }
    }

    private void NetworkChanged(object sender,TextChangedEventArgs e)
    {
        if (binding || data==null) return;
        feedback=null;
        CheckNetwork();
        Display();
    }

    private void SlotChanged(object sender,SelectionChangedEventArgs e)
    {
        if (binding || data==null || Choice.SelectedIndex<0) return;
        Current.SetActive(Choice.SelectedIndex == 1);
        Reload();
        SlotSwitched?.Invoke();
        Edited?.Invoke();
    }

    private void NumberChanged(object sender,SelectionChangedEventArgs e)
    {
        if (binding || data==null || Number.SelectedIndex<0) return;
        int i=Number.SelectedIndex-1;
        var slot=Slot;
        slot.Board=slot.Board with
        {
            ManualFor=i<0 ? "" : BoardIndex.Key(slot.Weapon,slot.Read(catalog)),
            ManualName=i<0 ? "" : available[i].Name
        };
        Edited?.Invoke();
        RefreshProfile();
    }

    private void ParamChanged(object sender,RoutedEventArgs e)
    {
        if (binding || data==null) return;
        var next=Slot.Board with { Mode=Mode.SelectedIndex,TrimX=Int(TrimX),TrimY=Int(TrimY),ReferenceDpi=Int(RefDpi) };
        try
        {
            next.Validate();
            Slot.Board=next;
            validParams=true;
            Edited?.Invoke();
        }
        catch (InvalidDataException) { validParams=false; }
        RefreshProfile();
    }

    private void Display()
    {
        var state=link?.Status;
        if (state?.Enabled==false && displayed?.Enabled==true && !sending && !stopping && !disconnecting)
        {
            Disarm();
            feedback="板卡已停用，请确认后手动重新下发。";
            feedbackError=true;
        }
        displayed=state;
        var r=state?.Report;
        bool online=state?.Connected==true;
        bool compatible=r?.Compatible(index)==true || candidate is {Track:null,Click:not null};
        bool enabled=state?.Enabled==true;
        bool waiting=state?.Waiting==true;
        bool noBoardData=candidate==null && validation==null;
        bool idle=!sending && !disconnecting && !stopping && opening==null;
        var active=r?.Profile;
        bool pending=enabled && candidate!=null && !state!.Matches(candidate);
        // 总开关反映经回读确认的功能状态，与按键瞬时状态无关。
        PowerOn=enabled && !waiting && !stopping && !disconnecting && r!.Attached;
        string running=active==null ? "仅连点已开启" : state?.Click?.Enabled==true ? "压枪和连点已开启" : "压枪已开启";
        ActivityText=opening!=null ? "正在连接" : !online || disconnecting ? (feedbackError ? "板卡连接异常" : "板卡未连接") : stopping ? "正在关闭" :
            waiting ? "等待回包" : !r!.Attached ? "USB 未就绪" : PowerOn ? running+(pending ? " · 待同步" : noBoardData ? " · 当前武器无板载数据" : "") :
            !compatible ? "版本不符" : sending ? "等待确认" : "功能已关闭";

        NetworkFields.IsEnabled=!HasSession;
        DisplayTuning(state);
        DisplayClickStatus(state);
        Connect.Content=opening!=null ? "连接中…" : disconnecting ? "断开中…" : online ? "断开连接" : "连接板卡";
        Connect.IsEnabled=idle && (online || validNetwork);
        DisplayPower(enabled);
        Submit.IsEnabled=idle && online && !waiting && compatible && r!.Attached && candidate!=null;
        Submit.Content=sending ? "等待确认…" : enabled ? "下发配置" : "下发并启用";
        ConnectionState.Text=waiting ? "等待回包" : online ? (enabled ? "已启用" : "已连接") : "未连接";
        Light.Fill=(Brush)FindResource(PowerOn ? "Mint" : "Error");
        AckState.Text=r==null ? "未查询" : !compatible ? "版本不符" : !r.Attached ? "USB 未就绪" :
            !enabled ? "未启用" : pending ? "已开启 · 待同步" : active==null ? "仅连点 · 已确认" : $"#{active.Id} · 已确认";
        AckState.Foreground=(Brush)FindResource(r==null ? "Soft" : !compatible || pending || !r.Attached ? "Amber" : enabled ? "Mint" : "Soft");
        Library.Text=r==null ? $"本机 {index.Count}  /  {index.Version}" : $"{r.Count}  /  {r.Version}";
        Ports.Text=r==null ? "—" : $"{r.Usb1}  /  {r.Usb5} Mb/s";
        Endpoint.Text=online ? link!.LocalEndpoint : "—";
        BoardId.Text=r?.Uuid.ToString() ?? "—";
        BoardId.ToolTip=BoardId.Text;
        Readback.Text=active!=null
            ? $"{active.Summary}\n{active.Details}\n模式 {active.Mode}   ·   微调 {active.TrimX}% / {active.TrimY}%   ·   参考 DPI {active.ReferenceDpi}"
            : enabled ? "仅连点已开启，压枪已关闭。" : online ? "当前未启用。已连接时每 250 ms 查询一次状态。" : "连接后显示设备标识、配置库版本和已确认的参数。";
        Readback.ToolTip=Readback.Text;

        string? blocker = validation ?? (online && !compatible ? "版本不符，请更新编号表后再下发。" :
            online && r?.Attached==false ? "USB 设备尚未就绪，请检查 USB1 和 USB5。" :
            online && enabled && noBoardData ? "当前武器没有板载数据，保留现有压枪配置。" : null);
        Tip.Text=blocker ?? (waiting ? "正在等待板卡回包，暂停下发。" : feedback ??
            (pending ? "板卡仍使用上一套配置，本地更改尚未下发。" :
            !ClickSupported ? "此固件不支持连点，只能下发压枪配置。" :
            online ? enabled ? "配置已确认，正在保活。" : "板卡已连接，开启后使用当前武器配置。" :
            "开启时将自动连接。分辨率和比例仅用于本机识别。"));
        Tip.Foreground=(Brush)FindResource(blocker!=null || waiting || feedback!=null && feedbackError || pending ?
            "Amber" : enabled ? "Mint" : "Soft");
        StateChanged?.Invoke(online,enabled,pending);
    }

    private void Watch(object? sender,EventArgs e)
    {
        var current=link?.Status;
        if (current==null || disconnecting) return;
        if (current.Fault!=null)
        {
            _=DisconnectAsync(current.Fault);
            return;
        }
        if (current==displayed) return;
        bool profileChanged=current.Report?.Profile!=displayed?.Report?.Profile ||
            current.Click?.Profile!=displayed?.Click?.Profile || current.Waiting!=displayed?.Waiting;
        Display();
        if (!current.Waiting && profileChanged) ScheduleSync();
    }

    internal async Task ConnectAsync()
    {
        if (HasSession || !validNetwork) return;
        feedback=null;
        feedbackError=false;
        using var cancellation=new CancellationTokenSource();
        opening=cancellation;
        Display();
        try
        {
            var ready=await BoardSession.ConnectAsync(data.Device,index,cancellation.Token);
            if (cancellation.IsCancellationRequested) { await ready.DisposeAsync(); return; }
            link=ready;
            tuneUnsupported=false;
            tuneError=null;
            watch.Start();
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is BoardException or SocketException or InvalidDataException)
        {
            feedback="连接失败  " + e.Message;
            feedbackError=true;
            Message?.Invoke(feedback);
        }
        finally { opening=null; UpdateClickInputs(); RefreshProfile(); }
    }

    private void Disarm()
    {
        ++operation;
        debounce.Stop();
        followAllowed=false;
        sending=false;
    }

    internal Task DisconnectAsync(string? fault = null)
    {
        if (teardown is { IsCompleted:false }) return teardown;
        return teardown=CloseSession(fault);
    }

    private async Task CloseSession(string? fault)
    {
        opening?.Cancel();
        if (link==null || disconnecting) return;
        disconnecting=true;
        CancelTuning();
        Disarm();
        watch.Stop();
        Display();
        var session=link;
        await session.DisposeAsync();
        link=null;
        disconnecting=false;
        UpdateClickInputs();
        RefreshProfile();
        feedback=fault ?? session.Status.Fault ?? "已停止并断开连接。";
        feedbackError=fault!=null || session.Status.Fault!=null;
        Display();
        if (feedbackError) Message?.Invoke(feedback);
    }

    internal async Task StopAsync()
    {
        if (!CanStop) return;
        CancelTuning();
        Disarm();
        stopping=true;
        Display();
        try
        {
            await link!.StopAsync();
            feedback="板卡已确认关闭。可使用总开关重新启用。";
            feedbackError=false;
        }
        catch (Exception e) when (e is BoardException or SocketException)
        { await DisconnectAsync(e.Message); }
        finally { stopping=false; Display(); }
    }

    internal async Task SendAsync(bool manual)
    {
        if (link==null || !Submit.IsEnabled || candidate==null || (!manual && !followAllowed)) return;
        var profile=candidate;
        int op=++operation;
        sending=true;
        debounce.Stop();
        feedback=null;
        Display();
        try
        {
            await link.SendAsync(profile);
            if (op!=operation) return;
            followAllowed=true;
            feedback=candidate!=profile ? null : profile.Track==null ? "板卡已确认仅连点，压枪已关闭。" :
                $"板卡已确认 #{profile.Track.Id}   ·   "+(profile.Click!=null ? "压枪和连点已开启" :
                    ClickSupported ? "压枪已开启" : "压枪已开启，固件不支持连点");
            feedbackError=false;
        }
        catch (Exception e) when (e is BoardException or SocketException or InvalidDataException)
        {
            if (op!=operation) return;
            followAllowed=false;
            feedback=e.Message;
            feedbackError=true;
            if (link?.Status.Fault!=null) await DisconnectAsync(e.Message);
            else Message?.Invoke(e.Message);
        }
        finally
        {
            if (op==operation) { sending=false; Display(); ScheduleSync(); }
        }
    }

    private void ScheduleSync(bool switching=false)
    {
        debounce.Stop();
        if (candidate==null || !followAllowed || Follow.IsChecked!=true || sending || stopping || !Connected ||
            link!.Status.Waiting || !link.Status.Enabled || link.Status.Matches(candidate)) return;
        debounce.Interval=TimeSpan.FromMilliseconds(switching ? 65 : 450);
        debounce.Start();
    }
    private async void Sync(object? sender,EventArgs e)
    {
        debounce.Stop();
        if (!followAllowed || Follow.IsChecked!=true || link?.Status.Enabled!=true || link.Status.Waiting) return;
        if (candidate!=null && !link.Status.Matches(candidate)) await SendAsync(false);
    }
    private void FollowChanged(object sender,RoutedEventArgs e)
    {
        SyncPreference?.Invoke(Follow.IsChecked==true);
        ScheduleSync();
    }
    private async void ConnectClick(object sender,RoutedEventArgs e)
    {
        if (link!=null) await DisconnectAsync();
        else await ConnectAsync();
    }
    private async void ToggleClick(object sender,RoutedEventArgs e) => await ToggleAsync();
    private async void SendClick(object sender,RoutedEventArgs e) => await SendAsync(true);
    private void GoLoadouts(object sender,RoutedEventArgs e) => OpenLoadouts?.Invoke();
    private void GoSense(object sender,RoutedEventArgs e) => OpenSense?.Invoke();
}
