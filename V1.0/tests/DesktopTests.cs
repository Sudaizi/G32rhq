using System;
using System.IO;
using System.Linq;
using System.Text;
using FusionDesk;

internal static partial class Program
{
    private static void TestSettingsCache()
    {
        string folder=Path.Combine(Scratch,"cache-tests");
        string docs=Path.Combine(folder,"Documents");
        string target=Path.Combine(folder,"自选副本");
        var ini=AccountIni(docs,"Account",Ini(10),10);
        var other=AccountIni(docs,"Older",Ini(20),8);
        var locator=new GameSettingsLocator(folder,[docs],target);
        var first=locator.Find().Preferred!;
        var cache=locator.Cache.FilePath;
        Check(first.At(ini) && File.ReadAllText(cache)==Ini(10),"only selected account is retained");
        Check(Directory.GetFiles(target).Length==1 && Path.GetFileName(cache)==GameSettingsCache.CacheName,"named single copy");
        Check(first.Sha256.Length==64 && first.Sha256==GameSettingsCache.Digest(cache),"snapshot SHA-256");
        var stamp=File.GetLastWriteTimeUtc(ini);
        File.SetLastWriteTimeUtc(cache,stamp.AddDays(-2));
        var marker=File.GetLastWriteTimeUtc(cache);
        Check(ReferenceEquals(first,locator.Read(ini,first)) && File.GetLastWriteTimeUtc(cache)==marker,"unchanged digest skips replacement");
        File.WriteAllText(ini,Ini(33));
        File.SetLastWriteTimeUtc(ini,stamp);
        var changed=locator.Read(ini,first);
        Check(changed.Size==first.Size && changed.ModifiedUtc==first.ModifiedUtc && changed.Values.Yaw==33 &&
            changed.Sha256!=first.Sha256 && File.ReadAllText(cache)==Ini(33),"equal timestamps and sizes, different SHA");
        File.WriteAllText(ini,"[DISPLAY_SETTINGS]\nDefaultFOV=90");
        MustFail(()=>locator.Read(ini,changed),"partial snapshot");
        Check(File.ReadAllText(cache)==Ini(33) && Directory.GetFiles(target).Length==1,"bad input preserves last copy");
        using (File.Open(other,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
        {
            try { locator.Read(other); throw new Exception("locked source accepted"); }
            catch (IOException) { Check(File.ReadAllText(cache)==Ini(33),"source lock keeps old file"); }
        }
        File.WriteAllText(cache,"bad");
        var second=locator.Read(other);
        Check(second.Values.Yaw==20 && File.ReadAllText(cache)==Ini(20),"damaged local copy restored");
        File.SetAttributes(other,FileAttributes.ReadOnly);
        try
        {
            locator.Read(other);
            Check((File.GetAttributes(other)&FileAttributes.ReadOnly)!=0 && File.ReadAllText(other)==Ini(20),"read-only game INI is never changed");
        }
        finally { File.SetAttributes(other,FileAttributes.Normal); }
        Console.WriteLine("INI copies: SHA-256, atomic replacement, locked/partial/read-only source OK");
    }

    private static void TestDesktopOptions()
    {
        var folder=Path.Combine(Scratch,"options");
        var value=new DesktopOptions
        {
            CacheDirectory=folder,CopyInterval=0,GlobalKeys=false,Volume=26,UseAlias=true,
            WatchImages=false,ImageDirectory=folder,ShowOverlay=false,OverlayX=31,OverlayY=47,
            CloseBehavior=CloseBehavior.Minimize
        };
        value.Save(folder);
        Check(DesktopOptions.Load(folder,out var warning)==value && warning==null,"desktop options round trip");
        Check(DesktopOptions.Load(folder,out _ ) is {OverlayX:31,OverlayY:47},"overlay position settings round trip");
        Check(DesktopOptions.Load(folder,out _ ) is {CloseBehavior:CloseBehavior.Minimize},"close behavior settings round trip");
        (value with { Volume=999, CopyInterval=-5 }).Save(folder);
        Check(DesktopOptions.Load(folder,out _) is { Volume:100,CopyInterval:0 },"limit settings");
        File.WriteAllText(Path.Combine(folder,"desktop.json"),"{");
        Check(DesktopOptions.Load(folder,out warning) is { WatchImages:false,RemoveImages:false } && warning!=null,"disable cleanup on invalid preferences");
        var a=AudioCue.From(Lib.Get("ASH"),value);
        Check(a.Text==Lib.Get("ASH").Alias && a.Chinese && !a.Tone,"Chinese speech skips the leading beep");
        var b=AudioCue.From(Lib.Get("ACE"),value with {UseAlias=false,Volume=83});
        Check(b.Text=="ace" && !b.Chinese && b.Volume==83 && !b.Tone,"English speech skips the leading beep");
        Check(AudioCue.From(Lib.Get("ACE"),value with {Announce=false,Beep=true}).Tone,"standalone prompt beep remains available");
        Check(AudioCue.From(Lib.Get("ASH"),value with {Announce=false,Beep=false}) is {Text:"",Tone:false},"mute controls");
        byte[] loud=b.ToneWave();
        byte[] quiet=(b with {Volume=20}).ToneWave();
        int Peak(byte[] bytes) => Enumerable.Range(0,(bytes.Length-44)/2).Max(i=>Math.Abs((int)BitConverter.ToInt16(bytes,44+2*i)));
        Check(Encoding.ASCII.GetString(loud,0,4)=="RIFF" && loud.Length==5084 && Peak(loud)>Peak(quiet)*4 &&
            Peak((b with { Volume=0 }).ToneWave())==0,"PCM tone volume and silence");
    }

    // 输出到临时 WAV，不使用扬声器。检查两种本地 SAPI 语音是否真正生成了采样。
    private static void TestLocalVoice()
    {
        foreach (bool chinese in new[]{false,true})
        {
            object speaker=RecognitionAudio.CreateSpeaker(chinese);
            object sink=Activator.CreateInstance(Type.GetTypeFromProgID("SAPI.SpFileStream",true)!)!;
            string path=Path.Combine(Scratch,chinese?"zh.wav":"en.wav");
            try
            {
                ((dynamic)sink).Open(path,3,false);
                ((dynamic)speaker).AudioOutputStream=sink;
                var cue=AudioCue.From(Lib.Get("ASH"),new DesktopOptions { UseAlias=chinese,Volume=36 });
                RecognitionAudio.Speak(speaker,cue);
                Check((int)((dynamic)speaker).Volume==36,"SAPI volume");
                ((dynamic)sink).Close();
                var wave=File.ReadAllBytes(path);
                Check(wave.Length>1024 && wave.AsSpan(0,4).SequenceEqual("RIFF"u8) && wave.Skip(100).Any(b=>b!=0),"voice samples");
                Console.WriteLine($"SAPI {(chinese?"Chinese":"English")} {wave.Length} bytes OK");
            }
            finally { RecognitionAudio.Release(speaker); RecognitionAudio.Release(sink); }
        }
    }
}
