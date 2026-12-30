using System;
using System.IO;
using System.Linq;
using FusionDesk;

internal static partial class Program
{
    static readonly Catalog Lib = Catalog.Load();
    static readonly string Scratch = Path.Combine(Path.GetTempPath(), "FusionDesk.Tests." + Guid.NewGuid().ToString("N"));
    static int checks;
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("未通过 " + label);
        checks++;
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--stealth-target")) return RunStealthTarget();
        if (args.Contains("--disguise-probe")) return RunDisguiseProbe(args);
        Directory.CreateDirectory(Scratch);
        try
        {
            Check(Lib.Operators.Length == 78, "operator count");
            Check(Lib.Weapons.Count == 118, "weapons");
            Check(Lib.Layouts.Length == 35, "layouts");
            TestSettings();
            TestGameSettings();
            TestSettingsCache();
            TestDesktopOptions();
            TestStealth();
            if (args.Contains("--voice")) TestLocalVoice();
            if (args.Contains("--detect")) DetectLocalSettings();
            TestStability();
            TestProtocol();
            TestClick();
            if (args.Contains("--udp")) TestClickSession().GetAwaiter().GetResult();
            if (args.Contains("--udp")) TestSession().GetAwaiter().GetResult();
            if (args.Contains("--firmware")) TestFirmware(int.Parse(args[Array.IndexOf(args,"--firmware")+1])).GetAwaiter().GetResult();
            if (args.Contains("--firmware-ui")) TestFirmwareUi(int.Parse(args[Array.IndexOf(args,"--firmware-ui")+1]));
            if (!args.Contains("--no-ocr")) TestOcr();
            if (args.Contains("--matrix")) TestMatrix();
            if (args.Contains("--layouts")) TestLayouts();
            if (args.Contains("--varied")) TestVaried();
            if (args.Contains("--ui")) TestUi(args.Contains("--detect"));
            Console.WriteLine($"PASS  {checks} checks");
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        finally { Directory.Delete(Scratch, true); }
    }

    static void TestOcr()
    {
        var layout = Lib.Resolve("", 1920, 1080, new());
        using var vision = new VisionCore(Lib);
        foreach (var (name, weapon, sub, light) in new[] {
            ("ASH", "R4-C", "5.7 USG", false), ("ACE", "AK-12", "P9", true),
            ("JAGER","416-C CARBINE","P12",false), ("SLEDGE","L85A2","SMG-11",true),
            ("SOLID SNAKE","F2","TACIT.45",false)
        })
        {
            using var image = Frames.Sample(layout, name, weapon, sub, light);
            var fields = Frames.Crop(image, layout);
            try
            {
                var result = vision.Read(fields);
                var r = result.Reading;
                Check(r.Operator?.Id == name && r.Primary == weapon, name + " OCR");
                Check(name == "SLEDGE" ? r.Secondary == null : r.Secondary == sub, name + " slot filter");
                Console.WriteLine($"{name} -> {r.Operator?.Id} / {r.Primary} / {r.Secondary}  ({r.ElapsedMs} ms)  " +
                    string.Join(" | ", result.Candidates.Select(c => string.Join("/", c.Select(t => $"{t.Text}:{t.Confidence:P0}")))));
            }
            finally { foreach (var field in fields) field.Dispose(); }
        }
    }
}
