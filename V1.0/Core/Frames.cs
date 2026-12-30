using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;

namespace FusionDesk;

public static class Frames
{
    public static Bitmap FromImage(string path)
    {
        using var input = File.OpenRead(path);
        return FromStream(input);
    }

    internal static Bitmap FromStream(Stream input)
    {
        if (input.Length > 80_000_000) throw new InvalidDataException("图片超过 80 MB。");
        var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.None);
        return FromSource(decoder.Frames[0]);
    }

    public static Bitmap FromSource(BitmapSource source)
    {
        int w = source.PixelWidth, h = source.PixelHeight;
        if (w < 80 || h < 40 || w > 16384 || h > 8640 || (long)w * h > 40_000_000)
            throw new InvalidDataException("请使用原始截图，尺寸范围为 80 × 40 至 4000 万像素。");
        var bgra = new FormatConvertedBitmap(source, System.Windows.Media.PixelFormats.Pbgra32, null, 0);
        var image = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        var b = image.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, image.PixelFormat);
        try { bgra.CopyPixels(System.Windows.Int32Rect.Empty, b.Scan0, h * b.Stride, b.Stride); }
        catch { image.UnlockBits(b); image.Dispose(); throw; }
        image.UnlockBits(b);
        return image;
    }

    public static BitmapSource Source(Bitmap image, int limit = 1600)
    {
        double scale = Math.Min(1, (double)limit / image.Width);
        int w = Math.Max(1, (int)(image.Width * scale)), h = Math.Max(1, (int)(image.Height * scale));
        using var resized = new Bitmap(image, w, h);
        var b = resized.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            var result = BitmapSource.Create(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32,
                null, b.Scan0, h * b.Stride, b.Stride);
            result.Freeze();
            return result;
        }
        finally { resized.UnlockBits(b); }
    }

    public static Bitmap[] Crop(Bitmap source, ScreenLayout layout)
    {
        var boxes = layout.Scale(source.Width, source.Height);
        var fields = new Bitmap[boxes.Length];
        try
        {
            for (int i = 0; i < boxes.Length; ++i)
                fields[i] = source.Clone(boxes[i], PixelFormat.Format32bppArgb);
            return fields;
        }
        catch
        {
            foreach (var b in fields) b?.Dispose();
            throw;
        }
    }

    // 用真实字体在原模板位置绘制离线测试图，后续识别与导入图片走同一条路径。
    public static Bitmap Sample(ScreenLayout layout, string op = "ASH", string primary = "R4-C",
        string secondary = "5.7 USG", bool light = false, bool both = true)
    {
        int w = layout.Width, h = layout.Height;
        var image = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(image);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var bg = new LinearGradientBrush(new Rectangle(0, 0, w, h),
            Color.FromArgb(20, 37, 51), Color.FromArgb(32, 67, 76), 25f);
        g.FillRectangle(bg, 0, 0, w, h);
        using var grid = new Pen(Color.FromArgb(18, 180, 232, 240), Math.Max(1, w / 1600));
        int step = Math.Max(20, h / 15);
        for (int x = 0; x < w; x += step) g.DrawLine(grid, x, 0, x, h);
        for (int y = 0; y < h; y += step) g.DrawLine(grid, 0, y, w, y);
        using var hint = new Font("Consolas", h / 37f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var hintBrush = new SolidBrush(Color.FromArgb(135, 190, 204));
        g.DrawString("FUSION    /    OCR TEST FRAME", hint, hintBrush, w * .045f, h * .077f);
        g.DrawString($"{w} x {h}     {layout.Aspect}", hint, hintBrush, w * .045f, h * .896f);
        string[] values = [op, primary, secondary, primary, secondary];
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap };
        for (int i = 0; i < (both ? 5 : 3); i++)
        {
            var box = layout.Scale(w, h)[i];
            g.FillRectangle(light ? Brushes.WhiteSmoke : Brushes.Black, box);
            using var type = new Font("Arial", box.Height * .76f, FontStyle.Bold, GraphicsUnit.Pixel);
            float ratio = Math.Min(1, box.Width / Math.Max(1f, g.MeasureString(values[i], type).Width));
            using var fit = new Font("Arial", type.Size * ratio, FontStyle.Bold, GraphicsUnit.Pixel);
            g.DrawString(values[i], fit, light ? Brushes.Black : Brushes.White, box, format);
        }
        return image;
    }
}
