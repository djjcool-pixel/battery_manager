using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Threading.Tasks;

namespace PowerTrace;

internal sealed partial class Dashboard
{
    private Preferences prefs = new();
    private readonly StoreQueue store;
    private readonly TextBlock estimate=Text("",13),detail=Text("",14),supply=Text("",14),dayText=Text("",13);
    private readonly StackPanel healthGraph=new();
    private readonly WrapPanel captureOptions=new();
    private readonly ComboBox duration=new(){Width=125,IsEditable=true,Text="10",Margin=new Thickness(6,0,12,8)};
    private readonly TextBox profileName=new(){Width=150,MaxLength=32,Margin=new Thickness(6,0,12,8)};
    private readonly TextBox rated=new(){Width=66,Margin=new Thickness(6,0,6,8)};
    private string currentLabel="";
    private double? currentRating,typical;
    private double burstUntil=-1;
    private string previousFinding="";
    private int Retention=>prefs.Retention is 7 or 14 or 30 ? prefs.Retention:14;
    private void SetupCapture(StackPanel panel)
    {
        foreach(var m in new[]{1,5,10,30,60,120})duration.Items.Add(m.ToString());
        captureOptions.Children.Add(Text("时长（1–720 分钟）",13));
        captureOptions.Children.Add(duration);
        captureOptions.Children.Add(Text("供电组合",13));
        captureOptions.Children.Add(profileName);
        captureOptions.Children.Add(Text("额定 W",13));
        captureOptions.Children.Add(rated);
        panel.Children.Add(captureOptions);
        panel.Children.Add(Text("可选填适配器、线材或扩展坞别名。保存在本机会话中，导出不含别名。",12));
    }
    private bool CaptureOptions()
    {
        if(!int.TryParse(duration.Text,out int m)||m<1||m>720)
        {capture.Text="请输入 1 至 720 之间的整数分钟。";return false;}
        currentRating=null;
        if(!string.IsNullOrWhiteSpace(rated.Text))
        {
            if(!double.TryParse(rated.Text,out var watts)||!double.IsFinite(watts)||watts<=0||watts>2000)
            {capture.Text="额定值应为 0 到 2000 W 之间的正数，或留空。";return false;}
            currentRating=watts;
        }
        currentLabel=profileName.Text.Trim();deadline.Interval=TimeSpan.FromMinutes(m);
        captureOptions.IsEnabled=false;
        return true;
    }
    private void Adapt()
    {
        int interval=Insights.Interval(captureStart>=0,ForegroundMode,clock.Elapsed.TotalSeconds<burstUntil,lastAc,
            samples.Count>=4 && samples.TakeLast(4).All(x=>x.Ac==true&&!x.Gap&&x.NetW is >=-1));
        if(timer.Interval.TotalSeconds!=interval)timer.Interval=TimeSpan.FromSeconds(interval);
    }
    private void BuildSupply()
    {
        var root=Page("供电分析");
        root.Children.Add(Text("供电分析",26,true));
        Section(root,"最近 5 分钟 · 电池侧").Children.Add(supply);
        var panel=Section(root,"功率口径");
        panel.Children.Add(Text("适配器额定值由你填写。USB-C 协商上限、充电器实际输出均无可用测量来源。CPU 只说明负载，不能换算适配器瓦数。",14));
        panel.Children.Add(Text("在诊断中为供电组合命名，在历史中选取两轮条件相近的记录进行对照。切换、补电与设备功耗都可能影响结果。",14));
        panel.Children.Add(ButtonFor("前往诊断",()=>tabs.SelectedIndex=1));
        panel.Children.Add(ButtonFor("历史对照",()=>tabs.SelectedIndex=3));
    }
    private void UpdateInsights(Sample x,Finding finding)
    {
        static string V(double? n,string unit)=>n.HasValue?$"{n:0.##} {unit}":"未上报";
        detail.Text=string.Join("\n",batteries.Select(b=>$"电池 {b.Slot}    剩余 {Wh(b.RemainingWh)}   ·   电压 {V(b.VoltageMv/1000d,"V")}   ·   电流估算 {V(b.VoltageMv>0?1000*b.NetW/b.VoltageMv:null,"A")}\n净功率 {V(b.NetW,"W")}   ·   容量损耗 {Wh(b.DesignWh-b.FullWh)}"));
        detail.Text+=$"\n采集于 {x.Time.LocalDateTime:G} · Windows 电池接口。未采集序列号。";
        var recent=samples.Where(a=>a.Seconds>=x.Seconds-300).ToArray();
        var changes=events.Where(e=>e.Seconds>=x.Seconds-300).ToArray();
        var since=events.LastOrDefault(e=>e.Kind is "sleep" or "resume" or "source")?.Seconds??0;
        estimate.Text=Insights.Predict(samples.Where(y=>y.Seconds>=Math.Max(x.Seconds-900,since)).ToArray(),batteries,chargeThreshold,typical);
        var evidence=Insights.Evidence(recent,changes);
        supply.Text=finding.Title+"\n"+finding.Evidence+"\n"+evidence+"\n"+finding.Next;
        if(captureStart>=0)supply.Text+="\n本轮额定功率（手填） "+V(currentRating,"W");
        string? issue=finding.Title is "接电时持续净放电" or "观察到反复切换电源" or "接电时电量下降"?finding.Title:null;
        if(x.Charging && x.NetW< -1)issue="充电标志与净放电读数冲突";
        if(samples.Count>=2)
        {
            var a=samples[^2];
            if(a.Percent-x.Percent>=4)issue=x.Gap?"恢复后电量下降，请查看间隔":"电量跳变，可能涉及容量校正";
            if(a.Percent>20&&x.Percent<=20)Notify("低电量","当前电量已降至 20% 或更低",prefs.Low,600);
            if(a.Percent<100&&x.Percent==100)Notify("充电完成","电量到达 100%",prefs.Full,600);
        }
        if(issue!=null && issue!=previousFinding)
        {
            RecordEvent("异常 · "+issue,x.Ac);
            Notify("异常",issue,alerts,900);
            burstUntil=x.Seconds+30;
        }
        previousFinding=issue??"";
        if(issue!=null)advice.Text=issue+" · 请结合历史复核";
        if(x.Ac==true&&x.NetW< -1&&samples.Count>=2&&samples[^2].NetW>=-1)burstUntil=x.Seconds+30;
        if(chargeReminderEnabled && chargeReminder.Evaluate(x,chargeThreshold))
            Notify("到量提醒",$"电量已达 {x.Percent}%，仅提醒，不停充。",true,60);
        UpdateTray(x,issue!=null);
        Adapt();
    }

    private async void ShowHealthHistory()
    {
        if(history==null){healthTrend.Text="本地数据库不可用";return;}
        try
        {
            var capacity=batteries.Count==1?batteries[0].FullWh:null;
            var cpu=samples.LastOrDefault()?.Cpu;
            var result=await store.Query(()=>(health:history.ReadHealth(),days:history.Days(capacity),
                rate:history.TypicalDischarge(cpu),bytes:history.Bytes()));
            if(exiting)return;
            typical=result.rate;
            dayText.Text=result.days;
            storageSize.Text=$"数据库及日志约 {result.bytes/1048576d:0.00} MiB · 仅存本机";
            healthGraph.Children.Clear();
            foreach(var pack in result.health.GroupBy(y=>y.Slot))
            {
                var points=pack.OrderBy(y=>y.Day).ToArray();
                var now=points[^1];
                var earliest=points[0];
                healthGraph.Children.Add(Text($"位置 {pack.Key} · {points.Length} 个记录日 · 满充变化 {now.Full-earliest.Full:+0.00;-0.00;0} Wh · 最高 {points.Max(y=>y.Full):0.00} / 最低 {points.Min(y=>y.Full):0.00} Wh",14,true));
                foreach(var month in points.GroupBy(y=>y.Day[..7]))
                    healthGraph.Children.Add(Text($"{month.Key}    月内变化 {month.Last().Full-month.First().Full:+0.00;-0.00;0} Wh",12));
                foreach(var item in points.TakeLast(14).Reverse())
                {
                    var line=new DockPanel();
                    line.Children.Add(Text($"{item.Day}    {item.Full:0.00} Wh    {100*item.Full/item.Design:0.0}%    ",13));
                    line.Children.Add(new ProgressBar{Height=7,Maximum=Math.Max(100,100*item.Full/item.Design),Value=100*item.Full/item.Design,Margin=new Thickness(10,0,6,8)});
                    healthGraph.Children.Add(line);
                }
            }
            healthTrend.Text=result.health.Count==0?"暂无快照":"按电池位置展示，换电池或容量重新校准可能产生跳变。";
        }
        catch(Exception){healthTrend.Text="无法读取本地容量记录。";}
    }
}
