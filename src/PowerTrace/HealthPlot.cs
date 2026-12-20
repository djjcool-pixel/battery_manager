using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PowerTrace;

internal sealed class HealthPlot : Control
{
    private readonly HealthReview.Point[] points;

    internal HealthPlot(HealthReview.Point[] values)
    {
        points=values;
        Height=144;
        SetResourceReference(ForegroundProperty,"C51565B");
        System.Windows.Automation.AutomationProperties.SetName(this,
            $"健康度从 {points[0].Percent:0.0}% 到 {points[^1].Percent:0.0}%，详细读数见下方");
        MouseMove+=(_,e)=>
        {
            double day=points[0].Date.DayNumber+(e.GetPosition(this).X-50)/Math.Max(1,ActualWidth-118)*
                (points[^1].Date.DayNumber-points[0].Date.DayNumber);
            var p=points.MinBy(x=>Math.Abs(x.Date.DayNumber-day))!;
            ToolTip=$"{p.Date:yyyy-MM-dd}   {p.Full:0.00} Wh   {p.Percent:0.0}%";
        };
    }

    protected override void OnRender(DrawingContext dc)
    {
        if(ActualWidth<210)return;
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
        var line=new Pen(SystemParameters.HighContrast?SystemColors.WindowTextBrush:Brushes.DarkCyan,2);
        var grid=new Pen(Foreground,0.5);
        double width=ActualWidth-118;
        var start=points[0].Date.DayNumber;
        double span=points[^1].Date.DayNumber-start;
        double min=Math.Max(0,Math.Floor(points.Min(p=>p.Percent))-2);
        double max=Math.Ceiling(points.Max(p=>p.Percent))+2;
        void Label(string label,double x,double y)
        {
            var t=new FormattedText(label,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,
                new Typeface("Segoe UI"),12,Foreground,VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(t,new(x,y));
        }
        for(int i=0;i<=2;i++)
        {
            double y=16+46*i,value=max-(max-min)*i/2;
            dc.PushOpacity(.25);
            dc.DrawLine(grid,new(50,y),new(50+width,y));
            dc.Pop();
            Label($"{value:0.#}%",0,y-8);
            Label($"{value*points[^1].Design/100:0.0} Wh",58+width,y-8);
        }
        Label($"{points[0].Date:MM-dd}",34,117);
        Label($"{points[^1].Date:MM-dd}",34+width,117);
        Point previous=default;
        for(int i=0;i<points.Length;i++)
        {
            var p=points[i];
            var pos=new Point(50+width*(p.Date.DayNumber-start)/span,16+92*(max-p.Percent)/(max-min));
            if(i>0 && p.Date.DayNumber==points[i-1].Date.DayNumber+1 && Math.Abs(p.Percent-points[i-1].Percent)<5)
                dc.DrawLine(line,previous,pos);
            dc.DrawEllipse(line.Brush,null,pos,3,3);
            previous=pos;
        }
    }
}
