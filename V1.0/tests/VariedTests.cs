using System;
using System.Drawing;
using System.Drawing.Text;
using System.Linq;
using FusionDesk;

internal static partial class Program
{
    static void TestStability()
    {
        OcrText[] Guess(string value,double score=1) => [new OcrText(value,score)];
        Reading Fake(string op, string weapon="R4-C", double score=1) =>
            NameMatcher.Resolve(Lib,[Guess(op,score),Guess(weapon),Guess(""),Guess(""),Guess("")],0);
        var good=Fake("ASH");
        Check(StableReading.Reliable(good) && !StableReading.Reliable(null),"single user screenshot must be clear");
        var invalid=Fake("ASH",score:.72);
        Check(!StableReading.Reliable(invalid),"low confidence rejects");
        var bad=NameMatcher.Resolve(Lib,[Guess("ASH"),Guess("R4-C",.62),Guess(""),Guess(""),Guess("")],0);
        Check(!StableReading.Reliable(bad),"low confidence weapon");
        var conflict=NameMatcher.Resolve(Lib,[Guess("ASH"),Guess("R4-C"),Guess(""),Guess("G36C"),Guess("")],0);
        Check(!StableReading.Reliable(conflict),"conflict blocks automatic");
        var ace=Fake("ACE","AK-12");
        Check(StableReading.Reliable(ace),"second valid screenshot");
    }

    static void TestVaried()
    {
        var layout = Lib.Resolve("",1920,1080,new());
        using var vision = new VisionCore(Lib);
        int ok=0, wrong=0, weapons=0, sub=0, n=0;
        foreach (var op in Lib.Operators)
        {
            string main=op.Primary[^1], secondary=op.Secondary[^1];
            var fields = layout.Regions.Select(a=>new Bitmap(a.Width,a.Height)).ToArray();
            string[] values = [op.Id,main.ToUpperInvariant(),secondary.ToUpperInvariant(),main.ToUpperInvariant(),secondary.ToUpperInvariant()];
            try
            {
                for (int i=0;i<fields.Length;i++)
                {
                    if ((i>0 && i<=2 && n%2==0) || (i>=3 && n%2==1)) continue;
                    var image=fields[i];
                    using var g=Graphics.FromImage(image);
                    g.Clear(Color.FromArgb(45,66,88));
                    g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                    using var font=new Font(n%2==0?"Segoe UI":"Arial", image.Height*.54f, FontStyle.Bold, GraphicsUnit.Pixel);
                    var max=g.MeasureString(values[i],font).Width;
                    using var fit=new Font(font.FontFamily,font.Size*Math.Min(1,(image.Width-7)/max),FontStyle.Bold,GraphicsUnit.Pixel);
                    g.DrawString(values[i],fit,Brushes.WhiteSmoke,4,image.Height*.13f);
                }
                var r=vision.Read(fields).Reading;
                if (r.Operator?.Id==op.Id) ok++;
                else if (r.Operator!=null) wrong++;
                if (r.Primary==main) weapons++;
                if (r.Secondary==secondary) sub++;
                if (r.Operator?.Id!=op.Id || r.Primary!=main || r.Secondary!=secondary)
                    Console.WriteLine($"{op.Id} {main} {secondary} => " +
                        string.Join(" | ",r.Fields.Where((_,i)=>i==0 || (n%2==0?i>=3:i<=2)).Select(x=>$"{x.Raw.Text} ({x.Raw.Confidence:P0}) [{x.Match?.Value}]")));
                n++;
            }
            finally { foreach (var f in fields) f.Dispose(); }
        }
        Console.WriteLine($"Varied test    operators {ok}/78   wrong {wrong}   primary {weapons}/78   secondary {sub}/78");
        Check(wrong==0 && ok>=70,"varied text");
    }
}
