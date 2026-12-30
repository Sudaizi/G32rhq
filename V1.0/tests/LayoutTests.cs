using System;
using System.Drawing;
using System.Linq;
using FusionDesk;
internal static partial class Program
{
    static void TestLayouts()
    {
        using var vision = new VisionCore(Lib);
        int success=0;
        foreach (var layout in Lib.Layouts)
        {
            using var image = Frames.Sample(layout,"ASH","G36C","5.7 USG",light:success%2==0);
            var fields = Frames.Crop(image, layout);
            try
            {
                var actual = vision.Read(fields).Reading;
                if (actual.Operator?.Id == "ASH" && actual.Primary=="G36C" && actual.Secondary=="5.7 USG") success++;
                else Console.WriteLine(layout.Id+" "+string.Join(" | ",actual.Fields.Select(f=>$"{f.Raw.Text} ({f.Raw.Confidence:P0})")));
            }
            finally { foreach (var field in fields) field.Dispose(); }
        }
        Console.WriteLine($"Layout smoke  {success}/{Lib.Layouts.Length}");
        Check(success>=32,"layout OCR");
        using var empty = new Bitmap(1920,1080);
        var crops = Frames.Crop(empty,Lib.Layouts[2]);
        try { Check(!vision.Read(crops).Reading.HasAny,"blank field"); }
        finally { foreach (var crop in crops) crop.Dispose(); }
    }
}
