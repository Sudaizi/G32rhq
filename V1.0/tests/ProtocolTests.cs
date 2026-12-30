using FusionDesk;
using FusionDesk.Board;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal static partial class Program
{
    private static readonly BoardIndex Index = BoardIndex.Load();
    private const string Uuid = "00000001-0000-8759-8000-000200000003";
    private const string Idle = "F2 1 OK 00000001-0000-8759-8000-000200000003 0 1 0 0 0 0 0 0 TRACK 811 16918324 65535 0 0 0 0 0 0 0 0 0 0 0 0 0 1 0";
    private const string Active = "F2 3 OK 00000001-0000-8759-8000-000200000003 1 1 0 0 0 0 0 0 TRACK 811 16918324 810 1 800 50000 50000 50000 2000000 84000 100 100 0 10 0 0 1 0";
    private const string Stopped = "F2 5 OK 00000001-0000-8759-8000-000200000003 0 1 0 0 0 0 0 0";
    private static BoardProfile DefaultConfig => BoardProfile.Create(810,Index.Version,"1.0x",new(),new(Mode:1));
    private static BoardProfile OtherConfig => BoardProfile.Create(97,Index.Version,"1.0x",
        new Sensitivity { Dpi=1600,Yaw=25,Ads1=100,Fov=90 },new());
    private static void TestProtocol()
    {
        Check(Index.Count==811 && Index.Version=="16918324","firmware index");
        Check(Index.Match(BoardIndex.Key("AK-12",new("1.0x","补偿","垂直")))?.Id==97,"AK id");
        Check(Index.Match(BoardIndex.Key("R4-C",new("2.5x","制退","拐角")))?.Id==632,"2.5x id");
        Check(Index.Match(BoardIndex.Key("COMMANDO 9",new("1.0x","补偿","垂直")))?.Id==249,"Commando exact");
        Check(Index.Match(BoardIndex.Key("COMMANDO 9",new("1.0x","制退","无")))?.Id==258,"Commando alternate");
        Check(Index.Match(BoardIndex.Key("SIX12",new("无","无","无")))==null,"no implicit default");
        Check(Index.Match(BoardIndex.Key("MK17 CQB",new("1.0x","消音","水平")))?.Id==492,"base mapping");
        Check(Index.Entries.All(e=>Index.Match(e.Name)==e),"all IDs");
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            string Text(byte[] data) => Encoding.ASCII.GetString(data);
            Check(Text(BoardProtocol.Query(1))=="F2 1 TRACK GET","query");
            Check(Text(BoardProtocol.Stop(6))=="F2 6 STOP","stop");
            Check(Text(BoardProtocol.Query(uint.MaxValue))=="F2 4294967295 TRACK GET","maximum sequence");
            Check(Text(BoardProtocol.Set(3,DefaultConfig))=="F2 3 TRACK SET 810 1 800 50 50 50 0.02 84 100 100 0 16918324","document example 1");
            Check(Text(BoardProtocol.Set(5,OtherConfig))=="F2 5 TRACK SET 97 0 1600 25 50 100 0.02 90 100 100 0 16918324","document example 2");
            var user = new Sensitivity {Multiplier=.00234567, Dpi=1200,Yaw=12.345,Pitch=33,Ads1=72,Ads25=90,Ads35=112.345,Fov=70.025};
            var value=BoardProfile.Create(628,Index.Version,"2.5x",user,new(0,98,113,800));
            Check(Text(BoardProtocol.Set(9,value))=="F2 9 TRACK SET 628 0 1200 12.345 33 90 0.00234567 70.025 98 113 800 16918324","invariant precision");
            Check(BoardProfile.Create(1,Index.Version,"3.5x",user,new(1)).Ads==112345,"mode 1 sends original ADS");
            Check(BoardProfile.Create(1,Index.Version,"1.0x",user with {Specific=false, GlobalAds=40},new()).Ads==40000,"global");
            Check(BoardProfile.Create(1,Index.Version,"无",user,new()).Ads==72000,"no optic uses 1x");
            Check(BoardProfile.Create(1,Index.Version,"1.0x",user with {Enabled=false},new()).Yaw==12345,"raw input");
            MustFail(()=>BoardProtocol.Set(3,value with {Version="AA BB CC"}),"bad version");
            MustFail(()=>BoardProtocol.Set(3,value with {TrimY=9}),"invalid trim");
            MustFail(()=>new BoardEndpoint("192.168.77.1",0).Validate(),"invalid port");
            BoardReport? Parse(string text,uint seq,bool stop=false) => BoardProtocol.Parse(Encoding.ASCII.GetBytes(text),seq,stop);
            Check(Parse(Idle,1) is {Enabled:false, Attached:true,Profile:null}, "idle acknowledgement");
            Check(Parse(Active,3)?.Confirmed(DefaultConfig)==true,"fixed acknowledgement");
            Check(Parse(Active,3) is {Enabled:true,Firing:false},"enabled but idle");
            Check(Parse(Active.Replace(" 10 0 0 1 0"," 10 1 0 1 0"),3) is {Firing:true},"TRACK firing flag");
            Check(Parse(Active.Replace(" 10 0 0 1 0"," 10 2 0 1 0"),3)==null,"reject invalid firing flag");
            Check(Parse(Stopped,5,true) is {Enabled:false,Profile:null},"stop acknowledgement");
            Check(Parse(Stopped,5)==null && Parse(Active,3,true)==null,"reply shape");
            Check(Parse(Active,4)==null && Parse(Active+" ",3)==null && Parse(Idle+"\0",1)==null,"stale or malformed");
            Check(Parse(Idle.Replace(Uuid,"x"),1)==null && Parse(Idle.Replace("811","-1"),1)==null,"bad uuid or number");
        }
        finally { CultureInfo.CurrentCulture=culture; }
    }

    static async Task TestFirmware(int port)
    {
        var ep = new BoardEndpoint("127.0.0.1",port,"127.0.0.1");
        await using var link=await BoardSession.ConnectAsync(ep,Index);
        Check(link.Status.Report?.Compatible(Index)==true && link.Status.Report.Attached,"C firmware ready");
        await link.SendAsync(DefaultConfig);
        Check(link.Status.Report?.Confirmed(DefaultConfig)==true,"C config 810");
        await Task.Delay(1300);
        Check(link.Status.Report?.Confirmed(DefaultConfig)==true,"C heartbeat");
        await link.SendAsync(OtherConfig);
        Check(link.Status.Report?.Confirmed(OtherConfig)==true,"C config 97");
        var third=BoardProfile.Create(628,Index.Version,"2.5x",
            new Sensitivity {Multiplier=.00234567, Dpi=1200,Yaw=12.345,Pitch=33,Ads25=90,Fov=70.025},new(0,98,113,800));
        await link.SendAsync(third);
        Check(link.Status.Report?.Confirmed(third)==true,"C precision");
        await ExerciseClick(link);
        await link.StopAsync();
        Check(link.Status.Report?.Enabled==false,"C stop");
        Console.WriteLine("Firmware loopback passed.");
    }
}
