using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace PowerTrace;
internal sealed partial class Dashboard
{
    private readonly StackPanel story=new(), highlights=new(),sessionsList=new(),extras=new();
    private readonly TextBlock attention=Text("",13);
    private readonly Expander focus=new();
    private readonly WrapPanel quick=new();
    private readonly StackPanel customDates=new();
    private readonly Button back=new(){Content="返回全部记录",Margin=new Thickness(0,0,8,6),Padding=new Thickness(12,4,12,4)};
    private int periodDays=1;
    private string period="今天";
    private void SelectPeriod(string title,int days=1)
    {
        if(title!="自定义")selectedReview=null;
        period=title;
        foreach(var b in quick.Children.OfType<Button>())b.Tag=Equals(b.Content,title)?"primary":"";
        customDates.Visibility=title=="自定义"?Visibility.Visible:Visibility.Collapsed;
        if(title=="自定义")return;
        periodDays=days;
        LoadArchive();
    }
    private static string LengthText(double seconds)
    {
        var n=(int)Math.Round(seconds);
        if(n<60)return $"{n} 秒";
        return (n>=3600?$"{n/3600} 小时 ":"")+$"{n/60%60} 分 {n%60} 秒";
    }
    private void ShowStory(Archive result,bool session)
    {
        var data=result.Samples;
        story.Children.Clear();highlights.Children.Clear();sessionsList.Children.Clear();
        rangeText.Visibility=session?Visibility.Collapsed:Visibility.Visible;
        if(session)story.Children.Add(Text("单次诊断   ·   "+viewTitle,14,true));
        back.Visibility=session?Visibility.Visible:Visibility.Collapsed;
        focus.IsExpanded=false;
        attention.Text="";
        extras.Visibility=data.Length>0?Visibility.Visible:Visibility.Collapsed;
        if(data.Length==0)
        {
            story.Children.Add(Text("这段时间没有电池记录",21,true));
            story.Children.Add(Text(persist?"运行期间会自动记录用电情况，可以换个日期看看。":"历史保存已暂停，可在设置中恢复。",14));
            if(!persist)story.Children.Add(ButtonFor("打开设置",()=>tabs.SelectedIndex=4));
            return;
        }
        var t=Insights.Measure(data,result.Events);
        var battery=data.Where(s=>s.Percent.HasValue).ToArray();
        string level=battery.Length>=2?$"{battery[0].Percent}% → {battery[^1].Percent}%":"读数不足";
        var alerts=result.Events.Where(e=>e.Kind.StartsWith("异常")).ToList();
        var changes=result.Events.Where(e=>e.Kind=="source").ToList();
        int? delta=battery.Length>=2?battery[^1].Percent-battery[0].Percent:null;
        var latest=alerts.LastOrDefault();
        string title=latest!=null?$"{latest.Time.LocalDateTime:HH:mm}  {EventName(latest).Replace("异常 · ","")}":
            t.DischargeOnAc>=120?"接电时也用到了电池":
            t.Switches>=2?"记录到多次供电切换":
            delta switch {>0=>$"电量增加了 {delta} 个百分点",<0=>$"电量下降了 {-delta} 个百分点",0=>"起止电量相同",_=>"还在收集电量数据"};
        string advice=latest!=null?latest.Kind switch
        {
            var k when k.Contains("切换")=>"如果当时没有主动拔插，点开下方事件，查看供电是否很快切回。",
            var k when k.Contains("冲突")=>"系统充电标志与功率方向不一致，先观察后续读数，暂不判断充电状态。",
            var k when k.Contains("恢复")||k.Contains("跳变")=>"请对照睡眠或唤醒记录。采样间隔内的变化无法定位到某一分钟。",
            _=>"点开下方事件，查看当时的负载与电量。仅凭电池净功率无法判断充电器故障。"
        }:
            t.DischargeOnAc>=120?$"插电期间累计净放电 {LengthText(t.DischargeOnAc)}。高负载下也可能发生，建议查看对应时段。":
            t.Seconds<120?"记录还很短，暂时无法判断是否持续掉电。":
            t.Switches>=2?"如果没有主动切换电源，可点开下方事件查看前后变化。":
            t.Known<t.Seconds*.8?"部分时段没有功率读数，下面只统计有数据的区间。":
            t.Online==0?$"记录期间使用电池供电，平均净功率 {t.Average:0.0} W。负值代表放电。":
            "已记录的区间内没有发现持续接电掉电的提示。空白时段未参与判断。";
        if(!session&&selectedReview is {} hint&&from.SelectedDate==hint.Date&&to.SelectedDate==hint.Date)
        {
            story.Children.Add(Text($"周报回看  ·  {hint.Date:MM-dd}",16,true));
            story.Children.Add(Text(hint.Message,15));
        }
        story.Children.Add(Text(title,22,true));
        story.Children.Add(Text(advice,14));
        if(battery.Length>2)
        {
            var low=battery.MinBy(b=>b.Percent)!;
            if(low.Percent<battery[0].Percent && low.Percent<battery[^1].Percent)
                story.Children.Add(Text($"{low.Time.LocalDateTime:MM-dd HH:mm} 电量最低为 {low.Percent}%，末次记录为 {battery[^1].Percent}%。",14));
        }
        var cards=new System.Windows.Controls.Primitives.UniformGrid{Columns=3,Margin=new Thickness(0,10,0,4)};
        void Stat(string key,string value)
        {
            var p=new StackPanel();p.Children.Add(Text(key,13));p.Children.Add(Text(value,19,true));cards.Children.Add(p);
        }
        Stat("起止电量",level);Stat("累计接电",LengthText(t.Online));Stat("电池供电",LengthText(Math.Max(0,t.Seconds-t.Online)));
        story.Children.Add(cards);
        story.Children.Add(Text($"{data[0].Time.LocalDateTime:MM-dd HH:mm:ss} 至 {data[^1].Time.LocalDateTime:MM-dd HH:mm:ss}    ·    有效记录 {LengthText(t.Seconds)}    ·    切换 {t.Switches} 次",12));
        if((data[^1].Time-data[0].Time).TotalSeconds-t.Seconds>60)story.Children.Add(Text("记录有中断，空白处的用电情况未知。",13));
        if(t.Known>0)story.Children.Add(Text($"电池约充入 {t.Input:0.00} Wh，放出 {t.Output:0.00} Wh。仅统计有功率读数的区间。",13));
        if(battery.Length>1)
        {
            var graph=new BatteryPlot(data){Height=130,Foreground=Foreground};
            story.Children.Add(graph);
        }
        var items=result.Events.Where(e=>e.Kind is "source" or "sleep" or "resume"||e.Kind.StartsWith("异常")||e.Kind.StartsWith("用户")).ToList();
        if(items.Count==0)highlights.Children.Add(Text("没有记录到电源切换或异常事件。",14));
        foreach(var e in alerts.TakeLast(3).Concat(items.TakeLast(4).Reverse()).Distinct().Take(4).OrderByDescending(e=>e.Time))
        {
            var row=new DockPanel();
            var action=ButtonFor("查看前后变化",()=>{
                zoom=300;position.Value=(e.Time-data[0].Time).TotalSeconds;Plot();
                attention.Text=$"{e.Time.LocalDateTime:MM-dd HH:mm:ss}　{EventName(e)}";
                focus.IsExpanded=true;focus.UpdateLayout();past.BringIntoView();
            });
            DockPanel.SetDock(action,Dock.Right);row.Children.Add(action);
            string what=e.Kind=="source"&&e==changes.FirstOrDefault()?"首次观察到 "+EventName(e):EventName(e);
            row.Children.Add(Text($"{e.Time.LocalDateTime:MM-dd HH:mm:ss}      {what}",14));highlights.Children.Add(row);
        }
        if(!session&&result.Sessions.Length>0)
        {
            foreach(var item in result.Sessions.Take(3))
                sessionsList.Children.Add(ButtonFor("打开  "+item,()=>{recordings.SelectedItem=item;OpenSession();}));
        }
        else sessionsList.Children.Add(Text(session?"已打开单次诊断。返回全部记录可以选择另一轮。":"此时段没有已结束的诊断。",13));
    }

    private sealed class BatteryPlot(Sample[] samples):Control
    {
        protected override void OnRender(DrawingContext dc)
        {
            double w=ActualWidth-62;
            if(w<=0)return;
            var duration=Math.Max(1,(samples[^1].Time-samples[0].Time).TotalSeconds);
            var line=new Pen(new SolidColorBrush(Color.FromRgb(17,169,145)),2.5);
            var grid=new Pen(new SolidColorBrush(Color.FromArgb(48,135,147,160)),1);
            void Label(string t,double x,double y)=>dc.DrawText(new FormattedText(t,System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,new Typeface("Segoe UI"),12,Foreground,VisualTreeHelper.GetDpi(this).PixelsPerDip),new(x,y));
            foreach(var pct in new[]{100,50,0})
            {
                var y=100-pct*.9;
                dc.DrawLine(grid,new(40,y),new(40+w,y));Label(pct+"%",0,y-8);
            }
            for(int i=0;i<=4;i++)Label(samples[0].Time.LocalDateTime.AddSeconds(duration*i/4).ToString(duration<180?"HH:mm:ss":duration>86400?"MM-dd":"HH:mm"),16+w*i/4,108);
            double X(Sample s)=>40+(s.Time-samples[0].Time).TotalSeconds*w/duration;
            var geometry=new StreamGeometry();
            using(var g=geometry.Open())
            {
                bool begin=true;double last=-1;int lastY=-1;
                for(int i=0;i<samples.Length;i++)
                {
                    var b=samples[i];
                    if(b.Percent is not int n){begin=true;continue;}
                    double x=X(b);
                    if(b.Gap||i>0&&(b.Time-samples[i-1].Time).TotalSeconds>40)begin=true;
                    if(!begin&&x-last<1&&lastY==n&&i<samples.Length-1)continue;
                    var pt=new Point(x,100-n*.9);
                    if(begin)g.BeginFigure(pt,false,false);else g.LineTo(pt,true,false);
                    begin=false;last=x;lastY=n;
                }
            }
            geometry.Freeze();dc.DrawGeometry(null,line,geometry);
        }
    }
}
