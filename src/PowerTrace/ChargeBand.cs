using System;
using System.Globalization;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace PowerTrace;

// No timer or animation clock while hidden or idle.
internal sealed class ChargeBand : Control
{
    private ChargePolicy? range;
    private int? level;
    private bool preview;
    internal Action<bool,double>? Drag;
    private bool leftHandle,flow;
    private static readonly DependencyProperty Phase=DependencyProperty.Register("Phase",typeof(double),typeof(ChargeBand),
        new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender));
    internal void Animate(bool charging)
    {
        bool active=charging&&IsVisible&&SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast;
        if(flow==active)return;
        flow=active;
        if(!flow){BeginAnimation(Phase,null);return;}
        var pulse=new DoubleAnimation(0,1,TimeSpan.FromSeconds(2.4)){RepeatBehavior=RepeatBehavior.Forever};
        Timeline.SetDesiredFrameRate(pulse,15);
        BeginAnimation(Phase,pulse);
    }
    internal void Editable(bool enabled)
    {
        if(IsHitTestVisible==enabled)return;
        IsHitTestVisible=enabled;
        if(!enabled&&IsMouseCaptured)ReleaseMouseCapture();
        Cursor=enabled?Cursors.SizeWE:null;
        InvalidateVisual();
    }
    private double Position(MouseEventArgs e)=>Math.Clamp((e.GetPosition(this).X-19)*100/Math.Max(1,ActualWidth-38),0,100);
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if(range==null||!IsHitTestVisible)return;
        leftHandle=Position(e)<(range.Start+range.Stop)/2d;
        if(CaptureMouse())Drag?.Invoke(leftHandle,Position(e));
        e.Handled=true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if(IsMouseCaptured&&e.LeftButton==MouseButtonState.Pressed)Drag?.Invoke(leftHandle,Position(e));
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if(IsMouseCaptured)ReleaseMouseCapture();
    }
    internal ChargeBand()
    {
        Height=102;IsHitTestVisible=false;
        if(!SystemParameters.HighContrast)SetResourceReference(ForegroundProperty,"C191919");
    }
    internal void Show(ChargePolicy? policy,int? percent,bool pending)
    {
        if(range==policy&&level==percent&&preview==pending)return;
        range=policy;level=percent;preview=pending;
        AutomationProperties.SetName(this,(pending?"预览":"当前策略")+" · "+(policy?.Label??"等待数据")+
            (percent.HasValue?$" · 电量 {percent}%":""));
        InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        if(ActualWidth<180)return;
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
        bool hc=SystemParameters.HighContrast;
        Brush ink=hc?SystemColors.WindowTextBrush:Foreground;
        Brush accent=hc?ink:TryFindResource("IconInk") as Brush??ink;
        Brush teal=hc?ink:TryFindResource("AcInk") as Brush??ink;
        Brush purple=hc?ink:TryFindResource("BatteryInk") as Brush??ink;
        var face=new Typeface("Segoe UI Variable Text, Microsoft YaHei UI");
        double span=ActualWidth-38;
        double X(int value)=>19+span*value/100;
        void Caption(string label,double x,double y,Brush color)
        {
            var text=new FormattedText(label,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,face,12,color,VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(text,new(Math.Clamp(x-text.Width/2,0,Math.Max(0,ActualWidth-text.Width)),y));
        }
        bool limited=range?.Mode=="Custom";
        int low=limited?range!.Start:0,high=limited?range!.Stop:100;
        var fill=hc?ink:new LinearGradientBrush(((SolidColorBrush)teal).Color,((SolidColorBrush)purple).Color,0);
        dc.PushOpacity(.11);
        dc.DrawRoundedRectangle(ink,null,new(X(0),38,span,18),8,8);
        dc.Pop();
        if(range!=null)
        {
            dc.PushOpacity(limited?1:.4);
            dc.DrawRoundedRectangle(fill,null,new(X(low),38,X(high)-X(low),18),7,7);
            dc.Pop();
        }
        // Subtle cell dividers keep the scale readable even for a narrow 10% band.
        if(!hc)
        {
            dc.PushOpacity(.48);
            var divider=new Pen(TryFindResource("CFFFFFF") as Brush??Brushes.White,1.5);
            for(int i=5;i<100;i+=5)dc.DrawLine(divider,new(X(i),38),new(X(i),56));
            dc.Pop();
        }
        for(int i=0;i<=100;i+=5)
        {
            double x=X(i);
            dc.PushOpacity(i%25==0?.62:.24);
            dc.DrawLine(new Pen(ink,1),new(x,63),new(x,i%25==0?71:67));
            dc.Pop();
            if(i%25==0)Caption($"{i}%",x,76,ink);
        }
        if(limited)
        {
            double a=X(low),b=X(high);
            dc.DrawLine(new Pen(teal,2),new(a,26),new(a,48));
            dc.DrawLine(new Pen(purple,2),new(b,26),new(b,48));
            if(b-a<92||high>94&&b-a<125)
                Caption($"起充 {low}%    →    停充 {high}%",(a+b)/2,1,accent);
            else
            {
                Caption($"起充 {low}%",a,1,teal);
                Caption($"停充 {high}%",b,1,purple);
            }
        }
        else Caption(range==null?"尚未读取充电策略":"未设置自定义区间",X(50),1,ink);
        if(flow&&range!=null&&!preview)
        {
            double phase=(double)GetValue(Phase);
            dc.PushOpacity(.8*Math.Sin(phase*Math.PI));
            dc.DrawEllipse(Brushes.White,null,new(X(low)+phase*(X(high)-X(low)),47),5,3);
            dc.Pop();
        }
        if(IsHitTestVisible&&limited)
        {
            Brush rim=hc?SystemColors.WindowBrush:Brushes.White;
            dc.DrawEllipse(teal,new Pen(rim,2),new(X(low),47),9,9);
            dc.DrawEllipse(purple,new Pen(rim,2),new(X(high),47),9,9);
        }
        if(level is >=0 and <=100)
        {
            double x=X(level.Value);
            dc.DrawLine(new Pen(ink,2),new(x,29),new(x,59));
            dc.DrawEllipse(ink,new Pen(hc?SystemColors.WindowBrush:Brushes.White,1.5),new(x,47),5,5);
        }
    }
}
