using FusionDesk.Board;
using System;
using System.IO;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace FusionDesk.Views;

public partial class BoardView
{
    private readonly DispatcherTimer tuneDebounce = new() { Interval=TimeSpan.FromMilliseconds(180) };
    private int? pendingNoise, pendingDelay;
    private bool updatingTune, tuneBusy, tuneUnsupported;
    private string? tuneError;
    private int tuneGeneration;

    private void DisplayTuning(SessionStatus? state)
    {
        var r=state?.Report;
        bool online=state?.Connected==true;
        TuneFields.IsEnabled=online && !state!.Waiting && !stopping && !disconnecting && !tuneUnsupported;
        // 保活回包仅更新未编辑的项。设置控件值时禁止将回读再次发回板卡。
        updatingTune=true;
        try
        {
            StartDelay.Value=pendingDelay ?? r?.DelayMs ?? 1;
            NoiseRate.Value=pendingNoise ?? r?.NoisePercent ?? 0;
        }
        finally { updatingTune=false; }
        DelayValue.Text=online ? $"{StartDelay.Value:0} ms" : "—";
        NoiseValue.Text=online ? $"{NoiseRate.Value:0}%" : "—";
        string text;
        string color="Soft";
        if (!online) text="连接后读取";
        else if (state!.Waiting) { text="等待板卡应答"; color="Amber"; }
        else if (tuneUnsupported) { text="仅可回读，请更新固件"; color="Amber"; }
        else if (tuneError!=null) { text=tuneError; color="Amber"; }
        else if (tuneBusy) text="等待确认…";
        else if (pendingNoise.HasValue || pendingDelay.HasValue) text="调节后自动下发";
        else if (r!.SaveState==2) { text="已生效 · 板卡保存失败"; color="Error"; }
        else if (r.SaveState==1) { text="已生效 · 等待保存"; color="Amber"; }
        else { text="自动同步 · 已保存"; color="Mint"; }
        TuneStatus.Text=text;
        TuneStatus.ToolTip=text;
        TuneStatus.Foreground=(Brush)FindResource(color);
    }

    private void TuneChanged(object sender, RoutedPropertyChangedEventArgs<double> args)
    {
        if (updatingTune || !TuneFields.IsEnabled || link?.Status.Connected!=true) return;
        int value=(int)Math.Round(args.NewValue);
        if (sender==StartDelay) pendingDelay=value;
        else pendingNoise=value;
        tuneError=null;
        tuneDebounce.Stop();
        tuneDebounce.Start();
        DisplayTuning(link.Status);
    }

    private void CancelTuning()
    {
        ++tuneGeneration;
        tuneDebounce.Stop();
        pendingNoise=pendingDelay=null;
        tuneBusy=false;
        tuneError=null;
    }

    private async void CommitTuning(object? sender,EventArgs e)
    {
        if (tuneBusy || TuneFields.IsMouseCaptureWithin) return;
        tuneDebounce.Stop();
        var session=link;
        if (session==null || !TuneFields.IsEnabled || session.Status.Waiting || !session.Status.Connected)
        {
            CancelTuning();
            DisplayTuning(session?.Status);
            return;
        }
        if (!pendingNoise.HasValue && !pendingDelay.HasValue) return;
        int generation=tuneGeneration;
        var request=new TuneRequest(pendingNoise,pendingDelay);
        tuneBusy=true;
        DisplayTuning(session.Status);
        try { await session.TuneAsync(request); }
        catch (Exception ex) when (ex is BoardException or SocketException or IOException)
        {
            if (generation!=tuneGeneration || session!=link) return;
            if (session.Status.Fault!=null) { await DisconnectAsync(ex.Message); return; }
            tuneUnsupported=ex is BoardException {Code:"COMMAND"};
            tuneError=ex.Message;
        }
        finally
        {
            if (generation==tuneGeneration && session==link)
            {
                tuneBusy=false;
                // 等待应答期间用户仍可以调节。只清除这一帧对应的编辑值。
                if (request.NoisePercent==pendingNoise || tuneUnsupported) pendingNoise=null;
                if (request.DelayMs==pendingDelay || tuneUnsupported) pendingDelay=null;
                Display();
            }
        }
    }
}
