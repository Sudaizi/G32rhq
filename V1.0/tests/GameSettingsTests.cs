using FusionDesk;
using FusionDesk.Board;
using System;
using System.IO;
using System.Linq;
using System.Text;

internal static partial class Program
{
    private static string Ini(int yaw, int pitch = 10, int zoom = 40, bool specific = true) => $"""
        [INPUT]
        MouseSensitivityMultiplierUnit=0.020000
        MouseYawSensitivity={yaw}
        MousePitchSensitivity={pitch}
        ADSMouseUseSpecific={(specific ? 1 : 0)}
        ADSMouseSensitivityGlobal=66
        ADSMouseSensitivity1x=32
        ADSMouseSensitivity2xHalf={zoom}
        ADSMouseSensitivity4x=59
        [DISPLAY_SETTINGS]
        ResolutionWidth=1440
        ResolutionHeight=1080
        AspectRatio=3
        DefaultFOV=90.000000
        """;

    private static string AccountIni(string docs, string id, string contents, int day)
    {
        string folder = Path.Combine(docs, "My Games", "Rainbow Six - Siege", id);
        string file = Path.Combine(folder, "GameSettings.ini");
        Directory.CreateDirectory(folder);
        File.WriteAllText(file, contents);
        File.SetLastWriteTime(file, new DateTime(2025,10,day,15,56,0));
        Directory.SetLastWriteTime(folder, new DateTime(2025,4,day,10,0,0));
        return file;
    }

    private static void TestGameSettings()
    {
        string store = Path.Combine(Scratch, "game-profiles");
        string docs = Path.Combine(Scratch, "OneDrive", "文档");
        var locator = new GameSettingsLocator(store, [Path.Combine(Scratch,"missing"), docs, docs.ToUpperInvariant()]);
        Check(locator.Find().Preferred == null, "no game installed");
        var old = AccountIni(docs, "old", Ini(9,11), 8);
        var newest = AccountIni(docs, "new", Ini(10), 9);
        var invalid = AccountIni(docs, "damaged", "[INPUT]\nMouseYawSensitivity=NaN", 11);
        AccountIni(docs,"empty","[GENERAL]\nReadOnly=1",12);
        File.WriteAllText(Path.Combine(docs, "GameSettings.ini"), Ini(77));
        var nested = Path.Combine(Path.GetDirectoryName(newest)!, "backup");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(nested, "GameSettings.ini"), Ini(81));
        var first = locator.Find();
        Check(first.Files.Length == 2 && first.Unreadable == 2 && first.Preferred!.At(newest),"account scan, sort and skip bad files");
        var real = first.Preferred!;
        Check(real.Values is { Yaw:10, Pitch:10, Ads1:32, Ads25:40, Ads35:59, Fov:90, Specific:true, Dpi:null }, "file settings");
        var display = real.Values.Display;
        Check(display is { Width:1440, Height:1080, AspectRatio:"3" }
            && display.Match(Lib.Layouts,1920,1080)=="1920*1080 4:3", "local game aspect on physical screen");
        Check(new GameDisplay(1920,1080,"7").Match(Lib.Layouts,1472,960)=="1920*1080 16:9", "game resolution fallback");
        Check(new GameDisplay(1440,1080,"1").Match(Lib.Layouts,2560,1440)=="2560*1440 4:3"
            && new GameDisplay(1920,1080,"0").Match(Lib.Layouts,1920,1080)==null, "game automatic aspect modes");
        Check(real.Values.ApplyTo(new Sensitivity { Dpi=1600, Enabled=false }) is { Dpi:1600, Enabled:false }, "missing DPI stays local");
        Check(ReferenceEquals(real, locator.Read(newest, real)), "unchanged file");
        using (File.Open(newest,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            Check(locator.Find().Preferred!.At(old), "locked file does not block other accounts");
        Check(locator.Remember(new(LastAccountFolder:"old")) && locator.Find().Preferred!.At(old), "previous account has priority");
        var picked = AccountIni(Path.Combine(Scratch,"external"),"custom",Ini(25,20,30,false),15);
        Check(locator.Remember(new(picked,"old")) && locator.Find().Preferred!.At(picked),"manually selected file has priority");
        Check(locator.Find().Preferred!.Values is { Specific:false, GlobalAds:66 },"global ADS");
        Check(locator.Remember(new(invalid,"old")) && locator.Find().Preferred!.At(old), "invalid manual file falls back to old account");
        locator.Remember(new(picked,"old"));
        File.Delete(picked);
        Check(locator.Find().Preferred!.At(old),"missing manual file falls back to old account");
        locator.Remember(new(LastAccountFolder:"unknown",ManualSensitivityMode:true));
        Check(locator.Find() is { Choice.ManualSensitivityMode:true, Preferred.Account:"new" },"missing account falls back to first");
        File.WriteAllText(Path.Combine(store,"game-settings-source.json"),"{");
        Check(locator.Find().Preferred!.At(newest),"damaged selection file falls back to scan");
        MustFail(() => locator.Read(Path.Combine(store,"random.ini")), "reject unrelated ini name");
        File.WriteAllText(newest,"[input]\nmouseyawsensitivity=20\nADSMouseSensitivity3xHalf=68\nADSMouseSensitivity4x=61",Encoding.Unicode);
        var patch = locator.Read(newest,real);
        Check(patch.Values.ApplyTo(new Sensitivity {Pitch=12}) is {Yaw:20,Pitch:12,Ads35:68}, "partial UTF16, explicit zoom takes priority");
        Check(!File.ReadAllText(newest).Contains("Pitch"),"game file not changed");
        File.WriteAllText(newest,"[DISPLAY_SETTINGS]\nDefaultFOV=90");
        MustFail(()=>locator.Read(newest),"reject a file truncated before INPUT");
        Console.WriteLine("GameSettings paths and input parsing OK");
    }

    // 手动启用的本机只读验收。不打印用户路径或账号 ID，不写入真实偏好。
    private static void DetectLocalSettings()
    {
        string live=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FusionDesk","V1","config.json");
        if (File.Exists(live))
        {
            string temporary=Path.Combine(Scratch,"upgrade");
            Directory.CreateDirectory(temporary);
            string copy=Path.Combine(temporary,"config.json");
            File.Copy(live,copy);
            File.SetAttributes(copy,FileAttributes.Normal);
            var test=new ConfigManager(Lib,temporary);
            Check(test.StartupWarning==null,"existing user profile can be loaded without repair");
            var old=test.Data;
            old.SetClick("5.7 USG",true,new(false,500,28,1400));
            test.Save();
            var reloaded=new ConfigManager(Lib,temporary);
            Check(reloaded.StartupWarning==null && reloaded.Data.Current==old.Current &&
                reloaded.Data.Device==old.Device && reloaded.Data.Sensitivity==old.Sensitivity &&
                reloaded.Data.Loadouts.Count==old.Loadouts.Count && reloaded.Data.ClickFor(Lib,"5.7 USG",true)==new ClickSettings(false,500,28,1400),
                "isolated upgrade retains local settings and new weapon settings");
            Console.WriteLine("Local configuration upgrade on an isolated copy OK");
        }
        var locator = new GameSettingsLocator(Path.Combine(Scratch,"live"),GameSettingsLocator.DocumentFolders());
        var result = locator.Find();
        Console.WriteLine($"Local game settings: usable={result.Files.Length} offline={result.Offline} invalid={result.Unreadable}");
        foreach (var file in result.Files)
        {
            var s = file.Values;
            Console.WriteLine($"  {file.ModifiedUtc.ToLocalTime():yyyy-MM-dd HH:mm} yaw={s.Yaw} pitch={s.Pitch} FOV={s.Fov} ADS={s.Ads1}/{s.Ads25}/{s.Ads35}");
            Check(s == locator.Read(file.FullPath).Values && GameSettingsValues.ReadSnapshot(locator.Cache.FilePath)==s,
                "read-only game file verification via snapshot");
        }
    }
}
