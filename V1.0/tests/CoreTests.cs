using System;
using System.Drawing;
using System.IO;
using System.Linq;
using FusionDesk;

internal static partial class Program
{
    static void MustFail(Action action, string text)
    {
        try { action(); } catch (InvalidDataException) { Check(true, text); return; }
        throw new Exception(text);
    }
    static void TestSettings()
    {
        var manager = new ConfigManager(Lib, Scratch);
        var data = manager.Data;
        foreach (var op in Lib.Operators)
        {
            Check(op.Primary.Length > 0 && op.Secondary.Length > 0, op.Id);
            var pair = data.For(op);
            foreach (var id in op.Primary.Concat(op.Secondary))
                Check(Lib.Weapons[id].Supports(Lib.Weapons[id].Defaults), id);
            Check(pair.Primary.Weapon == op.Primary[0] && pair.Secondary.Weapon == op.Secondary[0], op.Id);
        }
        foreach (var layout in Lib.Layouts)
        {
            Check(layout.Regions.Length == 5 && layout.Regions.All(r => r.Fits(layout.Width, layout.Height)), layout.Id);
            Check(layout.Scale(1366, 768).All(r => new Rectangle(0,0,1366,768).Contains(r)), "scaled " + layout.Id);
        }
        Check(Lib.Resolve("", 1920, 1080, new()).Aspect == "16:9", "native layout");
        Check(Lib.Resolve("1920*1080 4:3", 2560, 1440, new()).Aspect == "4:3", "manual layout");
        var ash = Lib.Get("ASH");
        data.Apply(ash, "R4-C", "5.7 USG");
        var setup = new Attachments("2.5x","补偿","垂直");
        data.For(ash).Primary.Set(Lib, setup);
        data.Apply(ash,"G36C",null);
        Check(data.For(ash).Primary.Read(Lib) != setup, "weapon isolation");
        data.Apply(Lib.Get("ACE"),null,null);
        data.Apply(ash,"R4-C",null);
        Check(data.For(ash).Primary.Read(Lib) == setup && data.For(ash).Secondary.Weapon == "5.7 USG", "per weapon storage");
        MustFail(() => data.Apply(ash,"AK-12",null), "invalid slot");
        data.Favorites.Add("ASH");
        data.LayoutId = Lib.Layouts[2].Id;
        data.Regions[data.LayoutId] = Lib.Layouts[2].Regions.ToArray();
        manager.Save();
        var second = new ConfigManager(Lib, Scratch);
        Check(second.Data.For(ash).Primary.Read(Lib) == setup, "reload");
        Check(second.Data.Regions.Count == 1 && second.Data.Favorites.Contains("ASH"), "manual regions and favorites");
        string file = Path.Combine(Scratch, "copy.json");
        manager.Export(file);
        Check(manager.Read(file).Current == "ASH", "import");
        File.WriteAllText(file, "{}");
        MustFail(() => manager.Read(file), "wrong schema");
        manager.Save();
        File.WriteAllText(manager.FilePath, "{");
        var third = new ConfigManager(Lib, Scratch);
        Check(third.StartupWarning != null && third.Data.For(ash).Primary.Read(Lib) == setup, "backup");
        var settings = new Sensitivity();
        bool Near(double a, double b) => Math.Abs(a - b) < 1e-8;
        Check(Near(settings.Convert("1.0x").X, .2) && Near(settings.FovScale,.984890049), "nominal");
        Check(Near((settings with { Fov=60 }).FovScale,.9) && Near((settings with { Fov=90 }).FovScale,1), "FOV");
        Check((settings with { Dpi=3200 }).Convert("2.5x") == settings.Convert("2.5x"), "DPI");
        Check((settings with { Enabled=false }).Convert("3.5x") == new ScalePair(1,1), "disabled");
        settings = settings with { Multiplier=.04, Ads25=100, Ads35=200 };
        Check(Near(settings.Convert("1.0x").X,.1) && Near(settings.Convert("2.5x").X,.05) &&
            Near(settings.Convert("3.5x").Y,.025), "per zoom");
        settings = settings with { Yaw=25, Pitch=50, Multiplier=.02, Specific=false, GlobalAds=100 };
        Check(Near(settings.Convert("2.5x").X,.2) && Near(settings.Convert("3.5x").Y,.1), "unified");
        MustFail(() => (settings with { Multiplier=0 }).Validate(), "division by zero");
        MustFail(() => (settings with { Yaw=double.NaN }).Validate(), "invalid value");
        File.WriteAllText(file,"[INPUT]\nMouseYawSensitivity=32\nMouseSensitivityMultiplierUnit=0.01\nADSMouseUseSpecific=1\nADSMouseSensitivity4x=71\n[DISPLAY_SETTINGS]\nDefaultFOV=90");
        var parsed = GameSettingsValues.ReadSnapshot(file).ApplyTo(settings);
        Check(parsed.Yaw==32 && parsed.Pitch==50 && parsed.Fov==90 && parsed.Ads35==71 && parsed.Specific && parsed.Multiplier==.01,"INI");
        File.WriteAllText(file,"[INPUT]\nMouseYawSensitivity=NaN");
        MustFail(() => GameSettingsValues.ReadSnapshot(file),"bad INI");
        Check(NameMatcher.Key("JÄGER")=="JAGER" && NameMatcher.Key("NØKK")=="NOKK","diacritics");
        OcrText[] T(string s) => [new OcrText(s, .98)];
        var conflict = NameMatcher.Resolve(Lib, [T("ASH"),T("R4-C"),T(""),T("G36C"),T("5.7 USG")],0);
        Check(conflict.Conflict && conflict.Primary==null && conflict.Secondary=="5.7 USG","conflicting slots");
        Check(NameMatcher.Resolve(Lib, [T("医生"),T(""),T(""),T(""),T("")],0).Operator?.Id=="DOC","alias");
        Check(NameMatcher.Resolve(Lib, [T("XXX"),T(""),T(""),T(""),T("")],0).Operator==null,"unknown");
        Check(NameMatcher.Match(new OcrText("ACE",.45),[("ACE","ACE")])==null,"low confidence");
    }
    static void TestMatrix()
    {
        using var vision = new VisionCore(Lib);
        var layout = Lib.Resolve("",1920,1080,new());
        int ok=0, wrong=0, primary=0, secondary=0;
        foreach (var op in Lib.Operators)
        {
            using var image = Frames.Sample(layout,op.Id,op.Primary[0],op.Secondary[0]);
            var fields=Frames.Crop(image,layout);
            try
            {
                var r=vision.Read(fields).Reading;
                if (r.Operator?.Id==op.Id) ok++;
                else if (r.Operator!=null) wrong++;
                if (r.Primary==op.Primary[0]) primary++;
                if (r.Secondary==op.Secondary[0]) secondary++;
                if (r.Operator?.Id!=op.Id || r.Primary!=op.Primary[0] || r.Secondary!=op.Secondary[0])
                    Console.WriteLine($"MISSING {op.Id} {op.Primary[0]} {op.Secondary[0]} => " +
                        string.Join(" | ", r.Fields.Select(x=>$"{x.Raw.Text} ({x.Raw.Confidence:P0}) [{x.Match?.Value}]")));
            }
            finally { foreach (var f in fields) f.Dispose(); }
        }
        Console.WriteLine($"Synthetic 1920x1080   operators {ok}/78   wrong {wrong}   primary {primary}/78   secondary {secondary}/78");
        Check(wrong==0 && ok>=72, "operator matrix");
    }
}
