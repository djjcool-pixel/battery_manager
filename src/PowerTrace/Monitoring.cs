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
    private readonly TextBlock estimate=Text("",15,true),detail=Text("",14),supply=Text("",14),dayText=Text("",13);
    private readonly StackPanel healthGraph=new();
    private readonly WrapPanel captureOptions=new();
    private readonly ComboBox duration=new(){Width=125,IsEditable=true,Text="10",Margin=new Thickness(6,0,12,8)};
    private readonly TextBox profileName=new(){Width=150,MaxLength=32,Margin=new Thickness(6,0,12,8)};
    private readonly TextBox rated=new(){Width=66,Margin=new Thickness(6,0,6,8)};
    private string currentLabel="";
    private double? currentRating;
    private Habits? habits;
    private int reportVersion;
    private DateTime updated;
    private readonly TextBlock report=Text("",15);
    private void ResetReport()
    {
        reportVersion++;habits=null;updated=default;selectedReview=null;
        refreshCharge?.Invoke();
        ClearReportDays();
        report.Text=history==null?"本地数据库不可用。":persist?"正在整理本地记录…":"已暂停保存。恢复后将继续分析本地记录。";
    }
    private async void RefreshReport()
    {
        if(!persist||history==null){ResetReport();return;}
        var now=DateTime.Now;
        if(updated.Date==now.Date&&now>=updated&&now-updated<TimeSpan.FromMinutes(1))return;
        if(updated.Date!=now.Date)ResetReport();
        updated=now;
        int ticket=++reportVersion;
        refreshButton.IsEnabled=false;
        try
        {
            var result=await store.Query(()=>history.Learn(now.Date));
            if(ticket!=reportVersion||exiting)return;
            habits=result;
            refreshCharge?.Invoke();
            DisplayReport();
        }
        catch(Exception)
        {
            if(ticket==reportVersion)
            {
                habits=null;refreshCharge?.Invoke();ClearReportDays();
                refreshButton.Visibility=Visibility.Visible;
                report.Text="本次未能整理用电记录，请点击刷新重试。";
            }
        }
        finally{if(ticket==reportVersion)refreshButton.IsEnabled=persist&&history!=null;}
    }
    private StackPanel MoreInfo(StackPanel parent,string title)
    {
        var body=new StackPanel{Margin=new Thickness(0,10,0,0)};
        var caption=Text(title,15,true);caption.Margin=new Thickness(0);
        parent.Children.Add(PanelCard(new Expander{Header=caption,Content=body,Foreground=Foreground},12));
        return body;
    }
    private double burstUntil=-1,observeUntil=-1;
    private string previousFinding="";
    private int Retention=>prefs.Retention is 7 or 14 or 30 ? prefs.Retention:14;
    private void SetupCapture(StackPanel panel)
    {
        System.Windows.Automation.AutomationProperties.SetName(duration,"单独记录时长，单位分钟");
        System.Windows.Automation.AutomationProperties.SetName(profileName,"供电组合名称");
        System.Windows.Automation.AutomationProperties.SetName(rated,"额定功率，单位瓦");
        foreach(var m in new[]{1,5,10,30,60,120})duration.Items.Add(m.ToString());
        captureOptions.Children.Add(Text("时长（1–720 分钟）",13));
        captureOptions.Children.Add(duration);
        captureOptions.Children.Add(Text("组合名称（选填）",13));
        captureOptions.Children.Add(profileName);
        captureOptions.Children.Add(Text("额定 W（选填）",13));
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
            clock.Elapsed.TotalSeconds>=observeUntil && samples.Count>=4 && samples.TakeLast(4).All(x=>x.Ac==true&&!x.Gap&&x.NetW is >=-1));
        if(timer.Interval.TotalSeconds!=interval)timer.Interval=TimeSpan.FromSeconds(interval);
    }
    private readonly StackPanel analysisEvidence=new();
    private void BuildSupply(StackPanel overview)
    {
        var panel=MoreInfo(overview,"查看自动分析依据");
        analysisEvidence.Children.Add(supply);
        panel.Children.Add(analysisEvidence);
        analysisEvidence.IsVisibleChanged+=(_,_)=>{
            if(analysisEvidence.IsVisible&&ForegroundMode&&!stale&&samples.Count>0)
            {
                var x=samples[^1];
                var recent=Tail(x.Seconds-300);
                var changes=events.Where(e=>e.Seconds>=x.Seconds-300).ToArray();
                RenderEvidence(Explain(recent,changes),recent,changes);
            }
        };
    }
    private ForecastAudit forecastAudit=new();
    private void RenderInsights(Sample x,Finding finding)
    {
        static string V(double? n,string unit)=>n.HasValue?$"{n:0.##} {unit}":"未上报";
        detail.Text=string.Join("\n",batteries.Select(b=>$"电池 {b.Slot}    剩余 {Wh(b.RemainingWh)}   ·   电压 {V(b.VoltageMv/1000d,"V")}   ·   电流估算 {V(b.VoltageMv>0?1000*b.NetW/b.VoltageMv:null,"A")}\n净功率 {V(b.NetW,"W")}   ·   与设计容量之差 {Wh(b.FullWh-b.DesignWh)}"));
        detail.Text+=$"\n采集于 {x.Time.LocalDateTime:G} · Windows 电池接口。未采集序列号。";
        var since=events.LastOrDefault(e=>e.Kind is "sleep" or "resume" or "source")?.Seconds??0;
        estimate.Text=finding.Title=="已接电，电量已满"?"":Insights.Predict(
            samples,batteries,chargeReminderEnabled?chargeThreshold:100,habits,since);
        if(x.Ac==false&&forecastAudit.Count>0)
            estimate.Text+=$"\n本次运行已核对 {forecastAudit.Count} 次，未来 10 分钟耗电预测平均绝对误差 {forecastAudit.Error:0}%";
        estimate.Visibility=estimate.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
        if(analysisEvidence.IsVisible)RenderEvidence(finding,Tail(x.Seconds-300),events.Where(e=>e.Seconds>=x.Seconds-300).ToArray());
    }

    private void RenderEvidence(Finding finding,Sample[] recent,PowerEvent[] changes)
    {
        var evidence=Insights.Evidence(recent,changes);
        supply.Text=finding.Title+"\n"+finding.Evidence+"\n"+evidence+"\n"+finding.Next;
        if(captureStart>=0)supply.Text+="\n本轮额定功率（手填） "+(currentRating is double rating?$"{rating:0.##} W":"未填写");
    }
    private void UpdateInsights(Sample x,Finding finding)
    {
        var previous=samples.Count>=2?samples[^2]:null;
        if(previous!=null)
        {
            if(Insights.ObserveDrop(previous,x))observeUntil=x.Seconds+180;
            if(previous.Percent>20&&x.Percent<=20)Notify("低电量","当前电量已降至 20% 或更低",prefs.Low);
            if(x.Ac==true&&x.NetW< -1&&previous.NetW>=-1)burstUntil=x.Seconds+30;
        }
        var issues=NoticePolicy.Issues(previous,x,finding.Title).ToArray();
        foreach(var issue in issues)
        {
            if(activeIssues.Contains(issue))continue;
            RecordEvent("异常 · "+issue,x.Ac);
            Notify("异常",issue,alerts);
            burstUntil=x.Seconds+30;
        }
        activeIssues.Clear();
        foreach(var issue in issues)activeIssues.Add(issue);
        previousFinding=issues.FirstOrDefault()??"";
        bool reached=chargeReminderEnabled&&chargeReminder.Evaluate(x,chargeThreshold);
        if(NoticePolicy.Charge(previous,x,prefs.Full,reached) is {} reminder)Deliver(reminder);
        UpdateTray(x,issues.Length>0);
        Adapt();
    }

    private int healthRevision;
    private async void ShowHealthHistory()
    {
        int ticket=++healthRevision;
        var db=history;
        if(db==null){healthTrend.Visibility=Visibility.Visible;healthTrend.Text="本地数据库不可用";return;}
        try
        {
            var current=batteries;
            var capacity=current.Count==1?current[0].FullWh:null;
            var result=await store.Query(()=>(health:HealthReview.Analyze(db.ReadHealth(),DateOnly.FromDateTime(DateTime.UtcNow),current),
                days:db.Days(capacity),bytes:db.Bytes()));
            if(exiting||ticket!=healthRevision)return;
            dayText.Text=result.days;
            storageSize.Text=$"数据库及日志约 {result.bytes/1048576d:0.00} MiB · 仅存本机";
            healthTrend.Text=!persist?"已暂停保存，恢复后才会更新容量记录。":
                result.health.Length==0?"等待 Windows 提供满充容量和设计容量。":"";
            healthTrend.Visibility=healthTrend.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
            if(healthGraph.Tag is HealthReview[] previous && healthGraph.Children.Count>0 &&
                previous.Length==result.health.Length && previous.Zip(result.health).All(pair=>
                    pair.First.Plot.SequenceEqual(pair.Second.Plot) && (pair.First with {Plot=pair.Second.Plot})==pair.Second))return;
            healthGraph.Children.Clear();
            healthGraph.Tag=result.health;
            foreach(var item in result.health)
            {
                healthGraph.Children.Add(Text($"电池 {item.Slot}  ·  {item.Title}",17,true));
                healthGraph.Children.Add(Text(item.Advice,14));
                healthGraph.Children.Add(Text(item.Evidence,13));
                if(item.Plot.Length>=2)
                {
                    var last=item.Plot[^1];
                    healthGraph.Children.Add(Text($"满充容量与健康度   ·   最近 {last.Full:0.0} Wh / {last.Percent:0.0}%",14,true));
                    healthGraph.Children.Add(new HealthPlot(item.Plot));
                }
                var body=MoreInfo(healthGraph,"查看每日容量与计算方式");
                body.Children.Add(Text("按电池位置比较截至最后一次读数的 28 天内的记录。每天取首个有效值（UTC）。同规格电池更换后可能无法区分。",13));
                body.Children.Add(Text("典型健康度取每周读数的中位数，减少极端值的影响。2 个百分点是变化提示线，不是故障标准。",13));
                body.Children.Add(Text("最近 14 个记录日    满充 / 设计容量    健康度",13,true));
                body.Children.Add(Text(item.Details,13));
            }
        }
        catch(Exception)
        {
            if(exiting||ticket!=healthRevision)return;
            healthGraph.Children.Clear();healthGraph.Tag=null;dayText.Text="";
            healthTrend.Visibility=Visibility.Visible;healthTrend.Text="无法读取本地容量记录。";
        }
    }
}
