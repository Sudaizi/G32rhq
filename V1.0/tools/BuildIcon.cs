// 用 Windows 自带 GDI+ 生成原生图标。此工具只在改动图标时使用。
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Collections.Generic;

class BuildIcon
{
    public static void Main()
    {
        var images = new List<byte[]>();
        int[] sizes = {16, 24, 32, 48, 64, 128, 256};
        foreach (var size in sizes)
        {
            using (var bmp = new Bitmap(size, size))
            using (var g = Graphics.FromImage(bmp))
            using (var path = new GraphicsPath())
            using (var b = new SolidBrush(Color.FromArgb(86, 231, 193)))
            using (var bg = new SolidBrush(Color.FromArgb(17, 34, 42)))
            using (var stream = new MemoryStream())
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.ScaleTransform(size / 64f, size / 64f);
                path.AddArc(0, 0, 26, 26, 180, 90);
                path.AddArc(38, 0, 26, 26, 270, 90);
                path.AddArc(38, 38, 26, 26, 0, 90);
                path.AddArc(0, 38, 26, 26, 90, 90);
                path.CloseFigure();
                g.FillPath(bg, path);
                g.FillPolygon(b, new[] {new Point(12, 24), new Point(20, 13), new Point(55, 13), new Point(47, 24)});
                g.FillPolygon(b, new[] {new Point(12, 31), new Point(42, 31), new Point(34, 42), new Point(24, 42), new Point(16, 53), new Point(12, 53)});
                bmp.Save(stream, ImageFormat.Png);
                images.Add(stream.ToArray());
            }
        }
        Directory.CreateDirectory("Assets");
        using (var w = new BinaryWriter(File.Create("Assets/Fusion.ico")))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int pos = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)sizes[i]); w.Write((byte)sizes[i]); w.Write((short)0);
                w.Write((short)1); w.Write((short)32); w.Write(images[i].Length); w.Write(pos);
                pos += images[i].Length;
            }
            foreach (var image in images) w.Write(image);
        }
    }
}
