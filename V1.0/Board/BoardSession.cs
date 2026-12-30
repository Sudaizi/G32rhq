using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace FusionDesk.Board;

internal sealed record SessionStatus(BoardReport? Report, string? Fault, bool Waiting,
    ClickReport? Click=null, ClickTiming? Timing=null)
{
    public bool Connected => Report != null && Fault == null;
    public bool Enabled => Connected && (Report!.Enabled || Click?.Enabled==true);
    public bool Matches(BoardSelection? selection) => selection!=null && Connected && Report!.Attached &&
        Report.Profile==selection.Track && Report.Enabled==(selection.Track!=null) && Click?.Profile==selection.Click;
}

/// <summary>一个会话只使用一个已连接的 UDP 套接字。保活和配置确认共用串行序号。</summary>
internal sealed class BoardSession : IAsyncDisposable
{
    private const int TimeoutMs = 175;
    private readonly UdpClient udp;
    private readonly BoardIndex index;
    private readonly SemaphoreSlim wire = new(1,1);
    private readonly CancellationTokenSource heartbeatStop = new();
    private Task heartbeat = Task.CompletedTask;
    private uint sequence;
    private Guid? uuid;
    private int closing;
    private bool timingSupported = true;
    private volatile SessionStatus status = new(null,null,false);
    public SessionStatus Status => status;
    public string LocalEndpoint { get; }

    private BoardSession(BoardEndpoint endpoint,BoardIndex index)
    {
        endpoint.Validate();
        this.index = index;
        var address = endpoint.LocalAddress=="" ? IPAddress.Any : IPAddress.Parse(endpoint.LocalAddress);
        udp = new UdpClient(new IPEndPoint(address,0));
        try
        {
            udp.Connect(new IPEndPoint(IPAddress.Parse(endpoint.Address),endpoint.Port));
            LocalEndpoint = udp.Client.LocalEndPoint!.ToString()!;
        }
        catch { udp.Dispose(); throw; }
    }

    public static async Task<BoardSession> ConnectAsync(BoardEndpoint endpoint,BoardIndex index,
        CancellationToken cancellation = default)
    {
        var link = new BoardSession(endpoint,index);
        try
        {
            BoardReport hello;
            for (int i=0;;i++)
            {
                try { hello=await link.Exchange(BoardProtocol.Query,cancellation).ConfigureAwait(false); break; }
                catch (BoardException ex) when (ex.Code=="TIMEOUT" && i<2) { }
            }
            if (hello.Enabled) throw new BoardException("BUSY");
            link.uuid=hello.Uuid;
            ClickReport? clicks=null;
            // 仅重试握手阶段的只读查询。Exchange 每次使用新序号，忽略上一轮的迟到回包。
            for (int i=0;;i++)
            {
                try { clicks=await link.ReadClick(cancellation).ConfigureAwait(false); break; }
                catch (BoardException ex) when (ex.Code=="COMMAND") { break; } // 兼容旧固件。
                catch (BoardException ex) when (ex.Code=="TIMEOUT" && i<2) { }
            }
            if (clicks?.Enabled==true) throw new BoardException("BUSY");
            link.status=new(hello,null,false,clicks);
            link.heartbeat=Task.Run(link.Poll);
            return link;
        }
        catch
        {
            link.udp.Dispose();
            link.heartbeatStop.Dispose();
            throw;
        }
    }

    private Task<BoardReport> Exchange(Func<uint,byte[]> encode,CancellationToken token,bool stopping=false) =>
        Exchange(encode,(bytes,seq)=>BoardProtocol.Parse(bytes,seq,stopping),token);

    private Task<ClickReport> ReadClick(CancellationToken token) =>
        Exchange(BoardProtocol.QueryClick,BoardProtocol.ParseClick,token);

    private async Task<T> Exchange<T>(Func<uint,byte[]> encode,Func<byte[],uint,T?> parse,CancellationToken token)
        where T : class
    {
        uint seq=unchecked(++sequence);
        byte[] packet=encode(seq);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeoutMs);
        try
        {
            await udp.SendAsync(packet.AsMemory(),deadline.Token).ConfigureAwait(false);
            while (true)
            {
                deadline.Token.ThrowIfCancellationRequested();
                var reply = await udp.ReceiveAsync(deadline.Token).ConfigureAwait(false);
                var parsed = parse(reply.Buffer,seq);
                if (parsed == null) continue;
                if (parsed is BoardReport report && uuid.HasValue && uuid.Value != report.Uuid)
                    throw new BoardException("UUID");
                return parsed;
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new BoardException("TIMEOUT"); }
    }

    private static bool CommunicationError(Exception ex) => ex is BoardException or SocketException or IOException;

    private void Fail(Exception error)
    {
        status = new(null,error.Message,false);
        heartbeatStop.Cancel();
        udp.Dispose();
    }

    private async Task<ClickTiming?> ReadTiming(CancellationToken token)
    {
        if (!timingSupported) return null;
        try { return await Exchange(BoardProtocol.QueryTiming,BoardProtocol.ParseTiming,token).ConfigureAwait(false); }
        catch (BoardException ex) when (ex.Code=="COMMAND") { timingSupported=false; return null; }
        catch (BoardException ex) when (ex.Code=="TIMEOUT") { return null; } // 诊断查询丢包不改变配置。
    }

    // TRACK GET 单独无法区分“仅连点”和“全部关闭”。只有启用连点时才额外轮询。
    private async Task AcceptStatus(BoardReport actual,CancellationToken token=default)
    {
        var old=status;
        if (actual.Enabled && (!actual.Compatible(index) || actual.Profile!=old.Report?.Profile))
        {
            await StopLocked().ConfigureAwait(false);
            throw new BoardException("VERIFY");
        }
        var clicks=old.Click;
        ClickTiming? timing=null;
        if (clicks?.Enabled==true)
        {
            clicks=await ReadClick(token).ConfigureAwait(false);
            if (clicks.Enabled ? !actual.Attached || actual.Profile!=old.Report?.Profile || clicks.Profile!=old.Click!.Profile
                               : actual.Enabled)
            {
                await StopLocked().ConfigureAwait(false);
                throw new BoardException("VERIFY");
            }
            if (clicks.Enabled)
                timing=clicks.Count!=old.Click!.Count || old.Timing==null
                    ? await ReadTiming(token).ConfigureAwait(false) : old.Timing;
        }
        status=new(actual,null,false,clicks,timing);
    }

    private async Task Poll()
    {
        var token = heartbeatStop.Token;
        using var ticks = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        int misses=0;
        try
        {
            while (await ticks.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                // TUNE 不续期。若正在等待写入确认，随后立即补上本次保活。
                await wire.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    token.ThrowIfCancellationRequested();
                    var actual=await Exchange(BoardProtocol.Query,token).ConfigureAwait(false);
                    await AcceptStatus(actual,token).ConfigureAwait(false);
                    misses=0;
                }
                catch (BoardException ex) when (ex.Code=="TIMEOUT" && ++misses<3)
                { status=status with {Waiting=true}; }
                catch (Exception ex) when (CommunicationError(ex))
                {
                    Fail(ex);
                    return;
                }
                finally { wire.Release(); }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    // 如果确认丢失，只读取实际状态，避免重发时覆盖期间的按键修改。
    private async Task<BoardReport> SendOrQuery(Func<uint,byte[]> encode)
    {
        try { return await Exchange(encode,CancellationToken.None).ConfigureAwait(false); }
        catch (BoardException e) when (e.Code=="TIMEOUT")
        {
            return await Exchange(BoardProtocol.Query,CancellationToken.None).ConfigureAwait(false);
        }
    }

    public async Task TuneAsync(TuneRequest request)
    {
        request.Validate();
        await wire.WaitAsync().ConfigureAwait(false);
        try
        {
            var current=status;
            if (closing!=0 || !current.Connected || current.Waiting) throw new BoardException("LINK");
            if (request.Matches(current.Report!)) return;
            try
            {
                var actual=await SendOrQuery(seq=>BoardProtocol.Tune(seq,request)).ConfigureAwait(false);
                await AcceptStatus(actual).ConfigureAwait(false);
                if (!request.Matches(actual)) throw new BoardException("TUNE_VERIFY");
            }
            catch (BoardException e) when (e.Code is "COMMAND" or "FORMAT" or "RANGE" or "TUNE_VERIFY")
            {
                // 保留已确认的轨迹和会话。旧固件仍可回读按键参数。
                throw;
            }
            catch (Exception ex) when (CommunicationError(ex)) { Fail(ex); throw; }
        }
        finally { wire.Release(); }
    }

    public Task SendAsync(BoardProfile config) => SendAsync(new BoardSelection(config,null));

    // 切换武器时优先使用组合帧。连点应答没有 UUID，须同轨迹回读一起核对。
    private async Task<SessionStatus> ApplyLocked(BoardSelection next)
    {
        var old=status;
        BoardReport track;
        ClickReport? clicks=null;
        var token=CancellationToken.None;
        if (next.Track==null || (old.Click?.Enabled==true && next.Click==null && old.Report!.Profile==next.Track))
        {
            if (next.Track==null && old.Report!.Enabled)
            {
                await StopLocked().ConfigureAwait(false);
                var idle=await Exchange(BoardProtocol.Query,token).ConfigureAwait(false);
                if (idle.Enabled || !idle.Attached) throw new BoardException("VERIFY");
            }
            Func<uint,byte[]> command=next.Click is { } p
                ? seq=>BoardProtocol.SetClick(seq,p) : BoardProtocol.ClickOff;
            try { clicks=await Exchange(command,BoardProtocol.ParseClick,token).ConfigureAwait(false); }
            catch (BoardException ex) when (ex.Code=="TIMEOUT") { }
            track=await Exchange(BoardProtocol.Query,token).ConfigureAwait(false);
            clicks ??= await ReadClick(token).ConfigureAwait(false);
        }
        else
        {
            track=await SendOrQuery(seq=>BoardProtocol.Set(seq,next.Track,next.Click)).ConfigureAwait(false);
            if (old.Click!=null)
            {
                try { clicks=await ReadClick(token).ConfigureAwait(false); }
                catch (BoardException ex) when (ex.Code=="TIMEOUT")
                {
                    track=await Exchange(BoardProtocol.Query,token).ConfigureAwait(false);
                    clicks=await ReadClick(token).ConfigureAwait(false);
                }
            }
        }
        var result=new SessionStatus(track,null,false,clicks);
        if (track.Enabled && !track.Compatible(index) || !result.Matches(next))
            throw new BoardException("VERIFY");
        if (clicks?.Enabled==true) result=result with { Timing=await ReadTiming(token).ConfigureAwait(false) };
        return result;
    }

    public async Task SendAsync(BoardSelection config)
    {
        config.Validate();
        await wire.WaitAsync().ConfigureAwait(false);
        try
        {
            var current=status;
            if (closing!=0 || !current.Connected || current.Waiting) throw new BoardException("LINK");
            var previous=current.Report!;
            if (config.Track is { } track)
            {
                if (!previous.Compatible(index) || track.Version!=index.Version) throw new BoardException("VERSION");
                if (track.Id>=index.Count) throw new BoardException("ID");
            }
            if (config.Click!=null && current.Click==null) throw new BoardException("CLICK");
            if (!previous.Attached) throw new BoardException("MOUSE");
            try
            {
                try { status=await ApplyLocked(config).ConfigureAwait(false); }
                catch (BoardException e) when (e.Code is not ("SESSION" or "BUSY" or "STALE" or "UUID" or "STOP"))
                {
                    // 失败不能保留上一把枪的配置。丢失确认时查询，禁止重放 SET。
                    var report=await Exchange(BoardProtocol.Query,CancellationToken.None).ConfigureAwait(false);
                    var clicks=current.Click==null ? null : await ReadClick(CancellationToken.None).ConfigureAwait(false);
                    if (report.Enabled || clicks?.Enabled==true) await StopLocked().ConfigureAwait(false);
                    else status=new(report,null,false,clicks);
                    throw;
                }
            }
            catch (Exception ex) when (ex is SocketException ||
                ex is BoardException {Code:"LINK" or "SESSION" or "BUSY" or "STALE" or "UUID" or "TIMEOUT" or "STOP" or "COMMAND"})
            {
                Fail(ex);
                throw;
            }
        }
        finally { wire.Release(); }
    }

    private async Task StopLocked()
    {
        var old=status.Report;
        if (old==null) return;
        for (int attempt=0; ;attempt++)
        {
            try
            {
                var ack=await Exchange(BoardProtocol.Stop,CancellationToken.None,stopping:true).ConfigureAwait(false);
                status=new(old with {Enabled=false, Firing=false, Attached=ack.Attached, Usb1=ack.Usb1, Usb5=ack.Usb5,Profile=null},
                    null,false,status.Click==null ? null : ClickReport.Off);
                return;
            }
            catch (BoardException e) when (e.Code=="TIMEOUT" && attempt==0) { }
            catch (Exception e) when (CommunicationError(e)) { throw new BoardException("STOP"); }
        }
    }

    public async Task StopAsync()
    {
        await wire.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!status.Connected || closing!=0) throw new BoardException("LINK");
            await StopLocked().ConfigureAwait(false);
        }
        catch (Exception ex) when (CommunicationError(ex)) { Fail(ex); throw; }
        finally { wire.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref closing,1)!=0) return;
        heartbeatStop.Cancel();
        await heartbeat.ConfigureAwait(false);
        await wire.WaitAsync().ConfigureAwait(false);
        try
        {
            if (status.Connected) await StopLocked().ConfigureAwait(false);
            status=new(null,status.Fault,false);
        }
        catch (Exception ex) when (CommunicationError(ex)) { Fail(ex); }
        finally
        {
            udp.Dispose();
            heartbeatStop.Dispose();
            wire.Release();
        }
    }
}
