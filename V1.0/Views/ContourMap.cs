using System;
using System.Windows;
using System.Windows.Media;

namespace FusionDesk.Views;

// 标题区域的等高线使用矢量绘制，适应窗口和 DPI 变化。
public sealed class ContourMap : FrameworkElement
{
    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 1 || h < 1) return;
        var wash = new LinearGradientBrush(Color.FromRgb(22,42,47), Color.FromRgb(22,55,60), 0);
        wash.GradientStops.Insert(1, new GradientStop(Color.FromRgb(19,44,50), .42));
        var clip = new RectangleGeometry(new Rect(0,0,w,h),12,12);
        dc.PushClip(clip);
        dc.DrawRectangle(wash, null, new Rect(0,0,w,h));
        var lines = new LinearGradientBrush();
        lines.StartPoint = new Point(0,.5);
        lines.EndPoint = new Point(1,.5);
        lines.GradientStops.Add(new GradientStop(Color.FromArgb(0,77,174,158),0));
        lines.GradientStops.Add(new GradientStop(Color.FromArgb(100,81,188,169),.48));
        lines.GradientStops.Add(new GradientStop(Color.FromArgb(12,77,174,158),1));
        var map = new StreamGeometry();
        using (var g = map.Open())
        {
            double center = w * .64;
            for (int i = 0; i < 47; i++)
            {
                double radius = 14 + 6.6 * i;
                for (int j = 0; j <= 180; j++)
                {
                    double t = 2 * Math.PI * j / 180;
                    double r = radius * (1 + .155 * Math.Sin(3*t+.7) + .085 * Math.Cos(5*t-i*.038)
                        + .043 * Math.Sin(8*t+i*.054));
                    double y = r * Math.Sin(t);
                    var p = new Point(center + 1.28*r*Math.Cos(t) - y*.6, h*.66 + y*.76);
                    if (j == 0) g.BeginFigure(p, false, true);
                    else g.LineTo(p, true, true);
                }
            }
        }
        map.Freeze();
        dc.DrawGeometry(null, new Pen(lines,.85), map);
        var fade = new LinearGradientBrush();
        fade.GradientStops.Add(new GradientStop(Color.FromArgb(255,22,42,47),.12));
        fade.GradientStops.Add(new GradientStop(Color.FromArgb(0,22,42,47),.53));
        fade.GradientStops.Add(new GradientStop(Color.FromArgb(211,21,46,51),1));
        dc.DrawRectangle(fade,null,new Rect(0,0,w,h));
        var mark = new Pen(new SolidColorBrush(Color.FromArgb(115,99,232,198)),1);
        for (double x=w*.40; x<w*.76; x+=62)
        {
            foreach (double y in new[]{22,h-22})
            {
                dc.DrawLine(mark,new Point(x-3,y),new Point(x+3,y));
                dc.DrawLine(mark,new Point(x,y-3),new Point(x,y+3));
            }
        }
        dc.Pop();
    }
}
