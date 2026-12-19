using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PowerTrace;

// One retained visual, independent of the number of samples.
internal sealed class TrendView : Control
{
    private List<Sample>? data;
    private int selected=-1;
    private double width=300,right,maxGap=40;
    private DateTimeOffset finish;
    private IReadOnlyList<PowerEvent> markers=Array.Empty<PowerEvent>();
    private static readonly Typeface Face=new("Microsoft YaHei UI");
    private static Pen Stroke(byte r,byte g,byte b,double width)
    {
        var p=new Pen(SystemParameters.HighContrast?SystemColors.WindowTextBrush:
            new SolidColorBrush(Color.FromRgb(r,g,b)),width);
        p.Freeze();
        return p;
    }
    private static readonly Pen NightGrid=Stroke(80,86,96,1),NightAc=Stroke(87,222,198,2),NightLevel=Stroke(130,189,255,2),NightWatts=Stroke(255,182,96,2),NightCpu=Stroke(208,171,255,2);
    private static readonly Pen Grid=Stroke(221,230,233,1),Ac=Stroke(0,121,111,2),
        Level=Stroke(44,97,187,2),Watts=Stroke(201,99,29,2),Cpu=Stroke(115,81,163,2);
    private const double Left=98;
    private double Span=>ActualWidth-Left-32;
    public TrendView()
    {
        Focusable=true;
        MouseMove+=(_,e)=>{
            if(data==null || data.Count==0 || Span<=0)return;
            var when=right-width+width*(e.GetPosition(this).X-Left)/Span;
            int i=data.Count-1;
            while(i>0 && data[i-1].Seconds>when)i--;
            if(i>0 && when-data[i-1].Seconds<data[i].Seconds-when)i--;
            Select(Math.Abs(data[i].Seconds-when)<=10?i:-1);
        };
        MouseLeave+=(_,_)=>Select(-1);
        LostKeyboardFocus+=(_,_)=>Select(-1);
        MouseDown+=(_,_)=>Focus();
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if(data!=null && data.Count>0 && e.Key is Key.Left or Key.Right)
        {
            var i=selected<0?data.Count-1:Math.Clamp(selected+(e.Key==Key.Left?-1:1),0,data.Count-1);
            if(data[i].Seconds>=right-width)Select(i);
            e.Handled=true;
        }
        else base.OnKeyDown(e);
    }
    private void Select(int i){if(selected!=i){selected=i;InvalidateVisual();}}
    internal void Update(List<Sample> samples,IReadOnlyList<PowerEvent> events,double window=300,DateTimeOffset? end=null,double gapLimit=40)
    {
        data=samples;markers=events;width=window;maxGap=gapLimit;
        if(samples.Count>0){right=end.HasValue?window:samples[^1].Seconds;finish=end??samples[^1].Time;}
        selected=-1;
        InvalidateVisual();
    }
    internal void Clear(){if(data==null)return;data=null;selected=-1;InvalidateVisual();}
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        bool night=Background is SolidColorBrush brush&&brush.Color.R<120;
        var (grid,acPen,level,watts,cpu)=night?(NightGrid,NightAc,NightLevel,NightWatts,NightCpu):(Grid,Ac,Level,Watts,Cpu);
        dc.DrawRectangle(Background,null,new Rect(RenderSize));
        if(Span<120)return;
        void Label(string label,double x,double y,Brush? brush=null)
        {
            var t=new FormattedText(label,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,Face,12,
                brush??Foreground,VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(t,new Point(x,y));
        }
        if(data==null||data.Count<2){Label("等待连续采样…",18,20);return;}
        var end=data[^1];
        int first=data.Count-1;
        double scale=5;
        while(first>0 && right-data[first-1].Seconds<=width)first--;
        for(int i=first;i<data.Count;i++)scale=Math.Max(scale,Math.Ceiling(Math.Abs(data[i].NetW??0)));
        double X(Sample a)=>Left+Span*(1-(right-a.Seconds)/width);
        for(int i=0;i<=5;i++)
        {
            var x=Left+i*Span/5;
            dc.DrawLine(grid,new(x,10),new(x,150));
            Label(finish.LocalDateTime.AddSeconds(width*(i-5)/5).ToString(width>86400?"MM-dd":width<300?"HH:mm:ss":"HH:mm"),x-16,152);
        }
        Label("供电  AC/DC",10,13,acPen.Brush);
        Label("电量  %",10,49,level.Brush);
        Label($"净功率 ±{scale:0} W",10,85,watts.Brush);
        Label("CPU  %",10,121,cpu.Brush);
        foreach(var y in new[]{38,74,92,110,146})dc.DrawLine(grid,new(Left,y),new(Left+Span,y));
        for(int i=first+1;i<data.Count;i++)
        {
            var a=data[i-1];var b=data[i];
            if(b.Gap||b.Seconds-a.Seconds>maxGap)continue;
            void Line(Pen pen,double y,double z)=>dc.DrawLine(pen,new(X(a),y),new(X(b),z));
            if(a.Ac is bool ac && b.Ac!=null)Line(acPen,ac?15:30,ac?15:30);
            if(a.Percent is int p&&b.Percent is int q)Line(level,71-p*.28,71-q*.28);
            if(a.NetW is double w&&b.NetW is double v)Line(watts,92-w*14/scale,92-v*14/scale);
            if(a.Cpu is double c&&b.Cpu is double d)Line(cpu,143-c*.28,143-d*.28);
        }
        foreach(var mark in markers)
        {
            var offset=(finish-mark.Time).TotalSeconds;
            if(offset<0||offset>width)continue;
            double xpos=Left+Span*(1-offset/width);
            dc.DrawLine(watts,new(xpos,2),new(xpos,10));
        }
        var point=selected>=first&&selected<data.Count?data[selected]:end;
        if(point!=end)dc.DrawLine(acPen,new(X(point),8),new(X(point),150));
        Label($"{point.Time.LocalDateTime:HH:mm:ss}     {(point.Ac switch{true=>"外接电源",false=>"电池供电",_=>"来源未知"})}     {point.Percent?.ToString()??"—"}%     {point.NetW?.ToString("+0.0;-0.0;0.0")??"—"} W     CPU  {point.Cpu?.ToString("0")??"—"}%",12,178);
    }
}
