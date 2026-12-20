using System;
using System.Collections.Generic;
using System.Linq;

namespace PowerTrace;

internal sealed partial class Habits
{
    private struct DayMeter
    {
        internal double Coverage,Input,Output,Assist,BatteryKnown,BatteryWh;
    }

    internal sealed record Daily(DateTime Date,double Plugged,double Battery,double Coverage,
        double Input,double Output,double Assist,double BatteryKnown,double BatteryWh)
    {
        internal double Duration=>Plugged+Battery;
        internal double? BatteryRate=>BatteryKnown>=600&&BatteryKnown>=Battery*.8?BatteryWh*3600/BatteryKnown:null;
        internal static string Time(double seconds)
        {
            int minutes=(int)(seconds/60);
            if(seconds<60)return seconds>0?"不足 1 分钟":"0 分钟";
            return minutes<60?$"{minutes} 分钟":minutes%60==0?$"{minutes/60} 小时":$"{minutes/60} 小时 {minutes%60} 分";
        }
        internal string Description=>$"接电 {Time(Plugged)}，用电池 {Time(Battery)}。"+
            (Coverage<60?"功率读数不足。":$"有功率读数的 {Time(Coverage)}内，充入 {Input:0.0} Wh，放出 {Output:0.0} Wh。");
    }

    internal Daily Day(int ago)
    {
        if(ago is <0 or >7)throw new ArgumentOutOfRangeException(nameof(ago));
        var day=today.AddDays(-ago);
        var m=meters[ago];
        return new(day,usage.GetValueOrDefault((day,true)),usage.GetValueOrDefault((day,false)),
            m.Coverage,m.Input,m.Output,m.Assist,m.BatteryKnown,m.BatteryWh);
    }

    internal Daily[] Week()=>Enumerable.Range(1,7).Reverse().Select(Day).ToArray();

    // Leave the candidate out of its own baseline. Only compare battery-powered
    // discharge in the same CPU band and within the daily duration limits.
    internal (DateTime Day,double Delta,double Minutes,int References)? WeeklyOutlier()
    {
        (DateTime Day,double Delta,double Minutes,int References)? result=null;
        foreach(var (key,b) in groups)
        {
            if(key.Day>=today||key.Mode!=0||b.Seconds<600||Day((today-key.Day).Days).BatteryRate==null)continue;
            var r=Reference(0,key.Load,0,b.Seconds,key.Day);
            if(!r.Stable||r.Rate<=0)continue;
            double delta=b.Rate/r.Rate-1;
            if(delta<.25||result.HasValue&&delta<=result.Value.Delta)continue;
            result=(key.Day,delta,b.Seconds/60,r.Days);
        }
        return result;
    }

    internal (DateTime Date,string Message)? Review()
    {
        var assist=Week().MaxBy(d=>d.Assist)!;
        if(assist.Assist>=120)
            return (assist.Date,$"接电时电池也在供电，累计 {Daily.Time(assist.Assist)}。请结合当时的负载查看。");
        if(WeeklyOutlier() is not {} peak)return null;
        return (peak.Day,$"相似负载下，{peak.Minutes:0} 分钟的平均放电功率比另外 {peak.References} 天的中位数高 {peak.Delta*100:0}%。");
    }

    internal string WeeklyReport()
    {
        var week=Week();
        var valid=week.Where(d=>d.Duration>0).ToArray();
        var period=$"{week[0].Date:MM-dd} 至 {week[^1].Date:MM-dd}";
        if(valid.Length==0)return period+" 暂无连续记录。正常使用电脑即可，明天可查看今天的记录。";
        double battery=valid.Sum(d=>d.Battery);
        var lines=new List<string>{
            $"{period} 有 {valid.Length} 天记录，接电 {Daily.Time(valid.Sum(d=>d.Plugged))}，用电池 {Daily.Time(battery)}。"
        };
        var supported=valid.Where(d=>d.Battery>=600).ToArray();
        if(supported.Length>=3)
        {
            var longest=supported.MaxBy(d=>d.Battery)!;
            lines.Add($"其中 {supported.Length} 天使用电池至少 10 分钟，平均每天 {Daily.Time(supported.Average(d=>d.Battery))}。"+
                (supported.Count(d=>Math.Abs(d.Battery-longest.Battery)<60)==1?
                $"{longest.Date:MM-dd} 记录到的电池供电时间最长。":""));
        }
        var reliable=valid.Where(d=>d.BatteryRate.HasValue).ToArray();
        if(Review() is {} review)
            lines.Insert(0,$"{review.Date:MM-dd}  ·  {review.Message}");
        else if(reliable.Length>=3)
        {
            var mean=reliable.Sum(d=>d.BatteryWh)*3600/reliable.Sum(d=>d.BatteryKnown);
            lines.Add($"有 {reliable.Length} 天的电池功率读数较完整，电池供电期间平均放电 {mean:0.0} W。用得久不代表耗电快。");
        }
        else if(battery>=600)lines.Add("可比较的功率记录少于 3 天，暂不判断耗电趋势。");
        else if(battery==0)lines.Add("已记录的时间内都在接电，无法估算独立续航。");
        var known=valid.Sum(d=>d.Coverage);
        if(known>=60)lines.Add($"有功率读数的 {Daily.Time(known)}内，电池充入约 {valid.Sum(d=>d.Input):0.0} Wh，放出约 {valid.Sum(d=>d.Output):0.0} Wh。");
        return string.Join(Environment.NewLine,lines);
    }
}
