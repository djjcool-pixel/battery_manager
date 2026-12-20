using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;

namespace PowerTrace;

internal enum CapacityTrend { Learning, Interrupted, Jump, Variable, Stable, Lower, Higher, Stale }

internal sealed record HealthReview(int Slot, CapacityTrend Trend, string Title, string Advice,
    string Evidence, string Details, HealthReview.Point[] Plot)
{
    internal sealed record Point(DateOnly Date,double Full,double Design)
    {
        internal double Percent => 100*Full/Design;
    }

    internal static bool Valid(double full,double design) =>
        full>0 && design>0 && double.IsFinite(design) && double.IsFinite(100*full/design);

    internal static HealthReview[] Analyze(IEnumerable<(string Day,int Slot,double Full,double Design)> rows,DateOnly today,IReadOnlyList<Battery>? current=null)
    {
        var groups=new SortedDictionary<int,SortedDictionary<DateOnly,Point>>();
        foreach(var r in rows)
        {
            if(!Valid(r.Full,r.Design) ||
               !DateOnly.TryParseExact(r.Day,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date) ||
               date>today) continue;
            if(!groups.TryGetValue(r.Slot,out var points)) groups[r.Slot]=points=new();
            points.TryAdd(date,new(date,r.Full,r.Design));
        }
        return groups.Select(g=>Review(g.Key,g.Value.Values.ToArray(),today,current?.FirstOrDefault(b=>b.Slot==g.Key)?.DesignWh)).ToArray();
    }

    private static HealthReview Review(int slot,Point[] data,DateOnly today,double? currentDesign)
    {
        var last=data[^1];
        var details=string.Join("\n",data.TakeLast(14).Reverse().Select(p=>
            $"{p.Date:yyyy-MM-dd}     {p.Full:0.00} Wh / {p.Design:0.00} Wh     {p.Percent:0.0}%"));
        int start=data.Length-1;
        string reset="";
        while(start>0)
        {
            var prev=data[start-1];
            if(last.Date.DayNumber-prev.Date.DayNumber>=28) break;
            if(prev.Design!=last.Design){reset="设计容量变了";break;}
            if(data[start].Date.DayNumber-prev.Date.DayNumber>7){reset="记录间隔超过一周";break;}
            start--;
        }
        var series=data[start..];
        var first=series[0];
        var evidence=$"{first.Date:yyyy-MM-dd} 至 {last.Date:MM-dd} · 有记录 {series.Length} 天";
        HealthReview Result(CapacityTrend trend,string title,string advice) =>
            new(slot,trend,title,advice,evidence,details,trend==CapacityTrend.Interrupted?Array.Empty<Point>():series);
        if(currentDesign is >0 && currentDesign!=last.Design)
            return Result(CapacityTrend.Interrupted,"当前电池与历史记录的设计容量不同","已暂停比较。下一次记录新容量后会重新观察。");
        if(today.DayNumber-last.Date.DayNumber>=7)
            return Result(CapacityTrend.Stale,"最近一周没有新读数","以下是以前的记录，无法说明现在的容量。");
        if(series.Length>=2 && Math.Abs(last.Percent-series[^2].Percent)>=5)
            return Result(CapacityTrend.Jump,"最近两次读数相差较大","电池校准也会影响读数。请正常使用几天，再看变化是否持续。");
        const string learn="正常使用即可。至少观察 14 天，开头和末尾一周各需 3 天读数。";
        if(last.Date.DayNumber-first.Date.DayNumber<13)
            return reset.Length>0 ? Result(CapacityTrend.Interrupted,reset+"，已重新观察",learn)
                : Result(CapacityTrend.Learning,"正在了解这块电池",learn);

        var early=series.Where(p=>p.Date.DayNumber-first.Date.DayNumber<7).ToArray();
        var recent=series.Where(p=>last.Date.DayNumber-p.Date.DayNumber<7).ToArray();
        if(early.Length<3 || recent.Length<3)
            return Result(CapacityTrend.Learning,"可比较的记录还不够",learn);
        static double Median(Point[] window)
        {
            var a=window.Select(p=>p.Percent).Order().ToArray();
            return (a[(a.Length-1)/2]+a[a.Length/2])/2;
        }
        double before=Median(early),after=Median(recent),delta=after-before;
        evidence+=$"\n典型健康度    最初一周 {before:0.0}%（{early.Length} 天）    →    最后一周 {after:0.0}%（{recent.Length} 天）";
        if(new[]{early,recent}.Any(w=>w.Max(p=>p.Percent)-w.Min(p=>p.Percent)>=3) ||
           Math.Abs(delta)>=2 && recent.TakeLast(3).Any(p=>(p.Percent-before)*Math.Sign(delta)<1))
            return Result(CapacityTrend.Variable,"读数有波动，趋势还不明确","继续正常使用，等读数稳定后再比较。");
        if(series.Zip(series.Skip(1),(a,b)=>Math.Abs(a.Percent-b.Percent)).Any(d=>d>=5))
            return Result(CapacityTrend.Jump,"期间出现过容量突变","可能与校准或更换电池有关，暂不判断损耗。");
        if(Math.Abs(delta)<2)
            return Result(CapacityTrend.Stable,"充满后能存下的电量变化不大","健康度相差不到 2 个百分点，无需为这次变化做调整。");
        return delta<0
            ? Result(CapacityTrend.Lower,$"最后一周比最初一周低 {-delta:0.0} 个百分点","留意相似用法下的续航。如果也明显缩短，可用厂商工具检查电池。")
            : Result(CapacityTrend.Higher,$"最后一周比最初一周高 {delta:0.0} 个百分点","校准可能改变估算值，不能据此认定电池恢复了容量。");
    }
}
