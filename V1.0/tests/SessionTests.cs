using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FusionDesk.Board;

internal static partial class Program
{
    private sealed class LocalBoard : IAsyncDisposable
    {
        private readonly UdpClient socket=new(new IPEndPoint(IPAddress.Loopback,0));
        private readonly CancellationTokenSource stop=new();
        private readonly Task task;
        public BoardEndpoint Endpoint { get; }
        public ConcurrentQueue<(int Port,string Text,long At)> Log { get; } = new();
        public volatile string Reply = Idle;
        public const string ClickIdle="F2 0 CLICK 0 0 0 0 0 0 0 0";
        public volatile string ClickReply=ClickIdle;
        public volatile string TimingReply="F2 0 TIMING 100 105 0";
        public volatile string Scenario = "";
        public LocalBoard()
        {
            Endpoint=new("127.0.0.1",((IPEndPoint)socket.Client.LocalEndPoint!).Port,"127.0.0.1");
            task=Task.Run(Serve);
        }
        private async Task Serve()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    var packet=await socket.ReceiveAsync(stop.Token);
                    string text=Encoding.ASCII.GetString(packet.Buffer);
                    var fields=text.Split(' ');
                    Log.Enqueue((packet.RemoteEndPoint.Port,text,Environment.TickCount64));
                    string seq=fields[1];
                    string response;
                    if (Scenario=="silent") continue;
                    if (text.EndsWith(" STOP"))
                    {
                        Reply=Idle;
                        ClickReply=ClickIdle;
                        if (Scenario=="drop-stop") continue;
                        response=Stopped;
                    }
                    else if (text.Contains(" TRACK SET "))
                    {
                        ClickReply=fields.Length==20 ? $"F2 0 CLICK 1 {fields[5]} {fields[17]} {fields[18]} {fields[19]} 0 0 0" : ClickIdle;
                        if (Scenario=="reject") { Reply=Idle; response="F2 0 ERR EMPTY"; }
                        else
                        {
                            Reply=Scenario=="mismatch"?Active.Replace(" 800 "," 801 "):Echo(fields);
                            if (Scenario=="drop-set") continue;
                            if (Scenario=="slow-set") await Task.Delay(125);
                            response=Reply;
                        }
                    }
                    else if (fields[2]=="CLICK")
                    {
                        if (Scenario=="no-click" || Scenario=="no-timing" && fields[3]=="TIMING")
                            response="F2 0 ERR COMMAND";
                        else if (fields[3]=="TIMING") response=TimingReply;
                        else
                        {
                            if (fields[3]=="OFF") ClickReply=ClickIdle;
                            if (fields[3]=="SET") ClickReply=$"F2 0 CLICK 1 {fields[4]} {fields[5]} {fields[6]} {fields[7]} 0 0 0";
                            if ((Scenario=="drop-click-off" && fields[3]=="OFF") ||
                                (Scenario=="drop-click-get" && fields[3]=="GET"))
                            { Scenario="echo"; continue; }
                            response=Scenario=="wrong-click" ? ClickIdle : ClickReply;
                        }
                    }
                    else if (text.EndsWith(" TRACK GET")) response=Scenario=="busy"?"F2 0 ERR BUSY":Reply;
                    else throw new Exception("Unexpected UDP request " + text);
                    if (Scenario=="stale") await socket.SendAsync(Encoding.ASCII.GetBytes("F2 0 ERR SESSION"),packet.RemoteEndPoint);
                    await socket.SendAsync(Encoding.ASCII.GetBytes("F2 "+seq+" "+response.Split(' ',3)[2]),packet.RemoteEndPoint);
                }
            }
            catch(OperationCanceledException) when (stop.IsCancellationRequested) {}
        }
        private static string Echo(string[] words)
        {
            int Milli(int i, int factor=1000) => (int)(decimal.Parse(words[i],CultureInfo.InvariantCulture)*factor);
            return $"F2 0 OK {Uuid} 1 1 0 0 480 480 0 0 TRACK 811 16918324 {words[4]} {words[5]} {words[6]} {Milli(7)} {Milli(8)} {Milli(9)} {Milli(10,100000000)} {Milli(11)} {words[12]} {words[13]} {words[14]} 0 0 0 1 0";
        }
        public async ValueTask DisposeAsync()
        {
            stop.Cancel();
            await task;
            socket.Dispose();
            stop.Dispose();
        }
    }

    static async Task ExpectCode(Func<Task> func, string code)
    {
        try { await func(); } catch(BoardException error) { Check(error.Code==code,"error "+code+" actual "+error.Code);return; }
        throw new Exception("expected "+code);
    }
    static async Task TestSession()
    {
        await using(var b=new LocalBoard())
        {
            b.Scenario="stale";
            await using (var session=await BoardSession.ConnectAsync(b.Endpoint,Index))
            {
                Check(session.Status.Report?.Attached==true,"connect, discard stale");
                await session.SendAsync(DefaultConfig);
                await Task.Delay(1210);
                Check(session.Status.Report?.Confirmed(DefaultConfig)==true,"confirmation and heartbeat");
                await session.StopAsync();
                Check(session.Status.Report?.Enabled==false,"stop");
                b.Scenario="drop-set";
                await session.SendAsync(DefaultConfig);
                Check(session.Status.Report?.Confirmed(DefaultConfig)==true,"lost SET acknowledgement readback");
                b.Scenario="reject";
                await ExpectCode(()=>session.SendAsync(DefaultConfig),"EMPTY");
                Check(session.Status is {Connected:true,Report.Enabled:false},"reject resets state");
                b.Scenario="mismatch";
                await ExpectCode(()=>session.SendAsync(DefaultConfig),"VERIFY");
                Check(session.Status.Report?.Enabled==false,"mismatch stopped");
            }
            var log=b.Log.ToArray();
            Check(log.Select(r=>r.Port).Distinct().Count()==1,"one source port");
            Check(log.Select((r,i)=>r.Text.StartsWith("F2 "+(i+1)+" ")).All(b=>b),"monotonic serial");
            Check(log.Count(r=>r.Text.Contains(" SET "))==4,"no second SET on lost acknowledgement");
            Check(log.Count(r=>r.Text.EndsWith(" TRACK GET"))>=7 && log[^1].Text.EndsWith(" STOP"),"keepalive + disconnect");
            Check(log.All(r=> r.Text.EndsWith(" TRACK GET") || r.Text.EndsWith(" CLICK GET") || r.Text.EndsWith(" STOP") ||
                 r.Text.EndsWith(" TRACK SET 810 1 800 50 50 50 0.02 84 100 100 0 16918324")), "closed protocol");
            Console.WriteLine("UDP sequence verified   "+log.Length+" packets  /  one local port");
        }
        await using(var b=new LocalBoard())
        {
            b.Reply=Idle.Replace("16918324","ABCDEF00");
            await using var session=await BoardSession.ConnectAsync(b.Endpoint,Index);
            await ExpectCode(()=>session.SendAsync(DefaultConfig),"VERSION");
            Check(b.Log.All(r=>r.Text.EndsWith(" TRACK GET") || r.Text.EndsWith(" CLICK GET")),"no write on incompatible library");
        }
        await using(var b=new LocalBoard())
        {
            b.Scenario="busy";
            await ExpectCode(async()=>{await using var s=await BoardSession.ConnectAsync(b.Endpoint,Index);},"BUSY");
            Check(b.Log.Count==1,"no stop for someone else's session");
        }
        await using(var b=new LocalBoard())
        {
            await using var session=await BoardSession.ConnectAsync(b.Endpoint,Index);
            b.Reply=Idle.Replace(Uuid,"00000002-0000-8759-8000-000200000003");
            await Task.Delay(550);
            Check(!session.Status.Connected,"device change");
        }
        await using(var b=new LocalBoard())
        {
            await using var session=await BoardSession.ConnectAsync(b.Endpoint,Index);
            await session.SendAsync(DefaultConfig);
            b.Reply=Idle;
            await Task.Delay(530);
            Check(session.Status.Report?.Profile==null && b.Log.Count(r=>r.Text.Contains(" SET "))==1,"never re-enable after reset");
            b.Scenario="drop-stop";
            await ExpectCode(()=>session.StopAsync(),"STOP");
            Check(!session.Status.Connected,"lost stop closes link");
        }
        await using(var b=new LocalBoard())
        {
            await using var session=await BoardSession.ConnectAsync(b.Endpoint,Index);
            b.Scenario="silent";
            await Task.Delay(1200);
            Check(!session.Status.Connected,"heartbeat loss");
        }
    }
}
