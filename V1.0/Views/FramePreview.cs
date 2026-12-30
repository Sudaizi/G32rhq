using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FusionDesk.Views;

public sealed class FramePreview : FrameworkElement
{
    private ScreenLayout? layout;
    private BitmapSource? image;
    private int selected = -1;
    private Point? origin;
    public event Action<Area>? Calibrated;

    public void Present(BitmapSource? source, ScreenLayout template)
    {
        image = source;
        layout = template;
        origin = null;
        InvalidateVisual();
    }
    public void Select(int index)
    {
        selected = index;
        Cursor = index >= 0 ? Cursors.Cross : Cursors.Arrow;
        origin = null;
        InvalidateVisual();
    }

    private Rect Display
    {
        get
        {
            double ratio = image != null ? (double)image.PixelWidth / image.PixelHeight :
                layout != null ? (double)layout.Width / layout.Height : 16.0 / 9;
            double width = Math.Min(ActualWidth,ActualHeight * ratio), height = width / ratio;
            return new((ActualWidth-width)/2,(ActualHeight-height)/2,width,height);
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        var frame = Display;
        if (layout == null || frame.Width < 1 || frame.Height < 1) return;
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(12,18,25)),null,new Rect(RenderSize));
        dc.PushClip(new RectangleGeometry(frame));
        if (image != null) dc.DrawImage(image,frame);
        else
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(17,29,38)),null,frame);
            var grid = new Pen(new SolidColorBrush(Color.FromArgb(28,133,160,184)),.7);
            for (int x = 0; x < 24; x++)
            {
                double px = frame.X + x * frame.Width/24;
                dc.DrawLine(grid,new Point(px,frame.Y),new Point(px,frame.Bottom));
            }
            for (int y = 0; y < 14; y++)
            {
                double py = frame.Y + y * frame.Height/14;
                dc.DrawLine(grid,new Point(frame.X,py),new Point(frame.Right,py));
            }
        }
        for (int i = 0; i < layout.Regions.Length; i++)
        {
            Area a = layout.Regions[i];
            var box = new Rect(frame.X + a.X * frame.Width/layout.Width,frame.Y+a.Y*frame.Height/layout.Height,
                a.Width*frame.Width/layout.Width,a.Height*frame.Height/layout.Height);
            var color = i == selected ? Color.FromRgb(255,192,108) :
                i==0 ? Color.FromRgb(90,236,193) : Color.FromRgb(128,195,255);
            var stroke = new SolidColorBrush(color);
            dc.DrawRectangle(null,new Pen(stroke,i == selected ? 2 : 1.2),box);
            if (selected>=0 && i!=selected) continue;
            string label = (i+1).ToString();
            var text = new FormattedText(label,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
                new Typeface("Segoe UI Semibold"),10,Brushes.Black,VisualTreeHelper.GetDpi(this).PixelsPerDip);
            double left = box.Left>=frame.Left+17 ? box.Left-16 : box.Right+2;
            double offset = i==1 ? -3 : i==2 ? 3 : 0;
            double top = Math.Clamp(box.Top+(box.Height-13)/2+offset,frame.Top,Math.Max(frame.Top,frame.Bottom-13));
            dc.DrawRoundedRectangle(stroke,null,new Rect(left,top,13,13),2,2);
            dc.DrawText(text,new Point(left+(13-text.Width)/2,top+(13-text.Height)/2));
        }
        if (origin is Point corner)
        {
            var pen=new Pen(Brushes.Orange,1.5);
            dc.DrawLine(pen,new(corner.X-6,corner.Y),new(corner.X+6,corner.Y));
            dc.DrawLine(pen,new(corner.X,corner.Y-6),new(corner.X,corner.Y+6));
        }
        dc.Pop();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (selected < 0 || image == null) return;
        PickCorner(e.GetPosition(this));
        e.Handled = true;
    }

    // 标定只需要图片上的两个角，不采集指针移动过程。
    internal void PickCorner(Point point)
    {
        if (layout==null || selected<0 || image==null) return;
        var rect = Display;
        if (!rect.Contains(point)) return;
        if (origin == null) { origin=point; InvalidateVisual(); return; }
        var drawn=new Rect(origin.Value,point);
        origin = null;
        InvalidateVisual();
        if (drawn.IsEmpty || drawn.Width<4 || drawn.Height<3) return;
        int X(double p) => (int)Math.Round((p-rect.X)/rect.Width*layout.Width);
        int Y(double p) => (int)Math.Round((p-rect.Y)/rect.Height*layout.Height);
        var area = new Area(X(drawn.Left),Y(drawn.Top),X(drawn.Right)-X(drawn.Left),Y(drawn.Bottom)-Y(drawn.Top));
        if (area.Fits(layout.Width,layout.Height)) Calibrated?.Invoke(area);
    }
    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        origin=null;
        base.OnRenderSizeChanged(sizeInfo);
    }
}
