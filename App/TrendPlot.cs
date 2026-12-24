using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Fleet;

namespace App;

public sealed class TrendPlot : FrameworkElement
{
    static SolidColorBrush Ink(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }
    static readonly Brush Surface = Ink("#141F30"), GridLine = Ink("#293B53"), Soft = Ink("#A8BDD5"),
        Blue = Ink("#86BDFF"), Green = Ink("#70E4BE"), Gold = Ink("#FFD28B");
    static readonly Typeface Face = new("Microsoft YaHei UI");
    IReadOnlyList<TrendPoint> points = Array.Empty<TrendPoint>();
    double? hover;
    bool heal, recent;

    public TrendPlot()
    {
        ClipToBounds = true;
        Cursor = Cursors.Cross;
        ToolTip = "移动鼠标查看采样值，单击切换全场 / 最近 5 分钟。横轴为有效战斗时间。";
        MouseMove += (_, e) => { hover = e.GetPosition(this).X; InvalidateVisual(); };
        MouseLeave += (_, _) => { hover = null; InvalidateVisual(); };
        MouseLeftButtonDown += (_, e) => { recent = !recent; hover = null; InvalidateVisual(); e.Handled = true; };
    }

    public void Set(IReadOnlyList<TrendPoint> source, bool repair)
    {
        points = source;
        heal = repair;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 220 || h < 85) return;
        dc.DrawRoundedRectangle(Surface, null, new Rect(0, 0, w, h), 8, 8);
        var color = heal ? Green : Blue;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Text(string value, double x, double y, Brush ink, double alignment = 0)
        {
            var text = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 11.5, ink, dpi);
            dc.DrawText(text, new Point(x - text.Width * alignment, y));
        }
        static string Label(long time) => time >= 3600 ? $"{time/3600}:{time/60%60:D2}:{time%60:D2}" : $"{time/60:D2}:{time%60:D2}";
        static string Units(double n) => n >= 1e9 ? $"{n/1e9:0.#}B" : n >= 1e6 ? $"{n/1e6:0.#}M" : n >= 1000 ? $"{n/1000:0.#}k" : $"{n:0.#}";
        if (points.Count == 0)
        {
            Text("战斗开始后显示趋势", w/2, h/2-8, Soft, .5);
            return;
        }
        double Value(int i, bool local) => (heal ? local ? points[i].MyRepairs : points[i].Repairs :
            local ? points[i].Mine : points[i].Fleet) / 30d;
        int first = 0, last = points.Count-1;
        long end = points[last].Second;
        if (recent) while (first < last && points[first].Second < end-300) first++;
        long start = points[first].Second, span = Math.Max(end-start, 1);
        double left = 54, right = w-22, top = 39, bottom = h-26;
        double X(int i) => left + (right-left)*(points[i].Second-start)/span;
        double max = 1;
        int selected = last;
        for (int i=first; i<=last; i++)
        {
            max = Math.Max(max, Value(i,false));
            if (hover is double pos && Math.Abs(X(i)-pos) < Math.Abs(X(selected)-pos)) selected=i;
        }
        double step = Math.Pow(10, Math.Floor(Math.Log10(max)));
        max = Math.Ceiling(max / step) * step;
        double Y(int i, bool local) => bottom - (bottom-top)*Value(i,local)/max;
        Text(heal ? "RPS" : "DPS", 13, 10, color);
        Text($"●  舰队  {Units(Value(selected,false))}", 55, 10, color);
        Text($"●  本机  {Units(Value(selected,true))}", 169, 10, Gold);
        Text(hover.HasValue ? Label(points[selected].Second) : recent ? "近 5 分钟  ⇄" : "全场  ⇄", w-14, 10, Soft, 1);
        var grid = new Pen(GridLine,1);
        for (int k=0;k<=2;k++)
        {
            double y = bottom - (bottom-top)*k/2;
            dc.DrawLine(grid, new Point(left,y), new Point(right,y));
            Text(Units(max*k/2), left-8,y-8,Soft,1);
        }
        Text(Label(start), left,bottom+5,Soft);
        if (last>first) Text(Label(end),right,bottom+5,Soft,1);
        if (span>=10) Text(Label(start+span/2), (left+right)/2,bottom+5,Soft,.5);
        void Plot(bool local, Brush ink)
        {
            var pen = new Pen(ink,local ? 1.6 : 2) { LineJoin = PenLineJoin.Round };
            var path = new StreamGeometry();
            long gap = Math.Max(4, span * 5 / Math.Max(1,last-first));
            using (var ctx=path.Open())
            {
                for (int i=first; i<=last; i++)
                {
                    var pt=new Point(X(i),Y(i,local));
                    if (i==first || points[i].Second-points[i-1].Second>gap)
                        ctx.BeginFigure(pt,false,false);
                    else ctx.LineTo(pt,true,false);
                }
            }
            dc.DrawGeometry(null,pen,path);
            dc.DrawEllipse(ink,new Pen(Surface,1),new Point(X(selected),Y(selected,local)),3.4,3.4);
        }
        if (hover.HasValue) dc.DrawLine(new Pen(Soft,1), new Point(X(selected),top), new Point(X(selected),bottom));
        Plot(false,color);
        Plot(true,Gold);
    }
}
