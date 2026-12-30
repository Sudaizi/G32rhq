using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using FusionDesk;
using FusionDesk.Board;

internal static partial class Program
{
    private static ClickProfile Click600 => new(1,600,20,0);
    private static void TestClick()
    {
        var root=Path.Combine(Scratch,"per-gun");
        var store=new ConfigManager(Lib,root);
        var data=store.Data;
        var names=Lib.Operators.SelectMany(o=>o.Secondary).Distinct().ToArray();
        Check(names.Count(name=>data.ClickFor(Lib,name,true).Enabled)==25,"V8 secondary defaults");
        Check(Lib.Operators.SelectMany(o=>o.Primary).All(name=>!data.ClickFor(Lib,name,false).Enabled),"all primary defaults off");
        Check(data.ClickFor(Lib,"M45 MEUSOC",true)==new ClickSettings(true) &&
            !data.ClickFor(Lib,"SMG-11",true).Enabled && !data.ClickFor(Lib,"GONNE-6",true).Enabled,"pistol / automatic / gadget defaults");
        data.SetClick("P9",true,new(false,480,41,800));
        data.SetClick("R4-C",false,new(true,600,20,0));
        data.SetClick("P9",false,new(true,725,15,2200,true));
        store.Save();
        string export=Path.Combine(root,"export.json");
        store.Export(export);
        foreach (var loaded in new[]{new ConfigManager(Lib,root).Data,store.Read(export)})
            Check(loaded.ClickFor(Lib,"P9",true)==new ClickSettings(false,480,41,800) &&
                loaded.ClickFor(Lib,"P9",false)==new ClickSettings(true,725,15,2200,true) &&
                loaded.ClickFor(Lib,"R4-C",false).Enabled && loaded.ClickFor(Lib,"M45 MEUSOC",true).Enabled,
                "preserve per-weapon and per-slot click options");
        var legacy=JsonNode.Parse(File.ReadAllText(export))!.AsObject();
        legacy.Remove("PrimaryClicks"); legacy.Remove("SecondaryClicks");
        File.WriteAllText(export,legacy.ToJsonString());
        Check(store.Read(export).ClickFor(Lib,"P9",true).Enabled,"old configuration gains defaults");
        foreach (var settings in new[] { new ClickSettings(true,0), new(true,3001), new(true,600,0),
            new(true,600,93), new(true,3000,13), new(true,1,59993), new(true,600,10,-1), new(true,600,10,65536),
            new(false,600,20,0,true) })
            MustFail(settings.Validate,"invalid click settings");
        new ClickSettings(true,3000,12,65535).Validate();
        new ClickSettings(true,1,59992).Validate();
        new ClickSettings(true,600,92).Validate();
        string Text(byte[] data)=>Encoding.ASCII.GetString(data);
        Check(Text(BoardProtocol.QueryClick(2))=="F2 2 CLICK GET","CLICK GET");
        Check(Text(BoardProtocol.SetClick(3,Click600))=="F2 3 CLICK SET 1 600 20 0","CLICK SET");
        Check(Text(BoardProtocol.ClickOff(8))=="F2 8 CLICK OFF","CLICK OFF");
        Check(Text(BoardProtocol.QueryTiming(23))=="F2 23 CLICK TIMING","CLICK TIMING");
        Check(Text(BoardProtocol.Set(11,DefaultConfig,new(1,750,18,1500)))==
            "F2 11 TRACK SET 810 1 800 50 50 50 0.02 84 100 100 0 16918324 CLICK 750 18 1500","combined full packet");
        MustFail(()=>BoardProtocol.Set(3,OtherConfig,Click600),"different modes");
        MustFail(()=>BoardProtocol.SetClick(1,new(1,600,93,0)),"invalid click packet");
        MustFail(()=>new BoardSelection(null,null).Validate(),"empty selection");

        using var examples=JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"udp-click-examples.json")));
        var items=examples.RootElement.GetProperty("examples");
        foreach (var item in items.EnumerateArray())
        {
            string request=item.GetProperty("request").GetString()!;
            string response=item.GetProperty("response").GetString()!;
            var bytes=Encoding.ASCII.GetBytes(response);
            uint seq=uint.Parse(request.Split(' ')[1]);
            var fields=response.Split(' ');
            try
            {
                bool valid=fields[2] switch
                {
                    "CLICK" or "ERR"=>BoardProtocol.ParseClick(bytes,seq)!=null,
                    "TIMING"=>BoardProtocol.ParseTiming(bytes,seq)!=null,
                    _=>BoardProtocol.Parse(bytes,seq,request.EndsWith(" STOP"))!=null
                };
                Check(valid,"example "+request);
            }
            catch (BoardException ex) { Check(fields[2]=="ERR" && ex.Code==fields[3],"error "+request); }
        }
        foreach (var payload in new[]{"CLICK 0 0 1 0 0 0 0 0","CLICK 1 1 600 93 0 0 0 0",
            "CLICK 1 1 600 10 0 0 1 2","CLICK 1 1 600 20 0 1 0","CLICK 1 1 600 20 0 1 1 2 ",
            "CLICK 1 -1 600 20 0 0 0 0","CLICK 1 1 600 20 0 2 1 0"})
            Check(BoardProtocol.ParseClick(Encoding.ASCII.GetBytes("F2 9 "+payload),9)==null,"reject "+payload);
        Check(BoardProtocol.ParseTiming("F2 8 TIMING 100 105 165"u8.ToArray(),8)?.LastMs==165,"delayed USB readback");
        Check(BoardProtocol.ParseTiming("F2 8 TIMING 105 100 0"u8.ToArray(),8)==null,"impossible range");
        Check(BoardProtocol.ParseClick("F2 8 CLICK 0 0 0 0 0 0 0 0"u8.ToArray(),7)==null,"ignore old click reply");
        Console.WriteLine($"Click settings, limits and {items.GetArrayLength()} firmware response examples OK");
    }

    private static async Task ExerciseClick(BoardSession session)
    {
        var both=new BoardSelection(DefaultConfig,Click600);
        await session.SendAsync(both);
        Check(session.Status.Matches(both) && session.Status.Timing is {MinimumMs:100,MaximumMs:105},"combined + timing");
        await session.SendAsync(DefaultConfig);
        Check(session.Status.Report?.Enabled==true && session.Status.Click==ClickReport.Off,"CLICK OFF keeps track");
        await session.SendAsync(both);
        var clickOnly=new BoardSelection(null,Click600);
        await session.SendAsync(clickOnly);
        Check(session.Status.Matches(clickOnly) && session.Status.Enabled && session.Status.Report?.Enabled==false,"click only");
        await Task.Delay(1150);
        Check(session.Status.Matches(clickOnly),"heartbeat during click-only operation");
        await session.SendAsync(OtherConfig);
        Check(session.Status.Report?.Confirmed(OtherConfig)==true && session.Status.Click==ClickReport.Off,"track change clears click");
        await session.SendAsync(both);
        await session.StopAsync();
        Check(!session.Status.Enabled && session.Status.Click==ClickReport.Off && session.Status.Timing==null,"STOP clears both");
    }

    private static async Task TestClickSession()
    {
        var both=new BoardSelection(DefaultConfig,Click600);
        await using (var b=new LocalBoard())
        {
            await using var session=await BoardSession.ConnectAsync(b.Endpoint,Index);
            Check(b.Log.First().Text=="F2 1 TRACK GET" && b.Log.Skip(1).First().Text=="F2 2 CLICK GET","support probe");
            await ExerciseClick(session);
            var log=b.Log.Select(p=>p.Text).ToArray();
            int only=Array.FindIndex(log,p=>p.Contains(" CLICK SET "));
            Check(only>2 && log[only-1].EndsWith(" TRACK GET") && log[only-2].EndsWith(" STOP"),"confirm stop before click only");
            Check(b.Log.Select(p=>p.Port).Distinct().Count()==1 && log.Select((r,i)=>r.StartsWith("F2 "+(i+1)+" ")).All(x=>x),"shared sequence and source");
            b.Scenario="drop-set";
            await session.SendAsync(both);
            Check(session.Status.Matches(both) && b.Log.Count(p=>p.Text.Contains(" TRACK SET "))==5,"read both after lost SET");
            b.Scenario="drop-click-off";
            await session.SendAsync(DefaultConfig);
            Check(!session.Status.Click!.Enabled && b.Log.Count(p=>p.Text.EndsWith(" CLICK OFF"))==2,"no retry on lost CLICK OFF");
            b.Scenario="wrong-click";
            await ExpectCode(()=>session.SendAsync(both),"VERIFY");
            Check(!session.Status.Enabled && b.Log.Last().Text.EndsWith(" STOP"),"mismatched click prevents partial activation");
            b.Scenario="drop-click-get";
            int before=b.Log.Count(r=>r.Text.Contains(" TRACK SET "));
            await session.SendAsync(both);
            Check(session.Status.Matches(both) && b.Log.Count(r=>r.Text.Contains(" TRACK SET "))==before+1,
                "lost CLICK GET rechecks both profiles without repeating the write");
        }
        await using (var b=new LocalBoard {Scenario="no-click"})
        {
            await using var session=await BoardSession.ConnectAsync(b.Endpoint,Index);
            await ExpectCode(()=>session.SendAsync(both),"CLICK");
            await session.SendAsync(DefaultConfig);
            Check(session.Status.Click==null && session.Status.Enabled && b.Log.Count(p=>p.Text.Contains(" SET "))==1,"old firmware, no click writes");
        }
        await using (var b=new LocalBoard {Scenario="no-timing"})
        {
            await using var session=await BoardSession.ConnectAsync(b.Endpoint,Index);
            await session.SendAsync(both);
            await Task.Delay(565);
            Check(session.Status.Matches(both) && session.Status.Timing==null && b.Log.Count(p=>p.Text.EndsWith(" CLICK TIMING"))==1,"old timing fallback");
            b.ClickReply=LocalBoard.ClickIdle; b.Reply=Idle;
            await Task.Delay(470);
            Check(!session.Status.Enabled && b.Log.Count(p=>p.Text.Contains(" TRACK SET "))==1,"no reactivation after reset");
        }
        Console.WriteLine("CLICK combined, only, OFF, missed confirmation, STOP, firmware compatibility OK");
    }
}
