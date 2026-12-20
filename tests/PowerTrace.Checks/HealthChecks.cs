using System;
using System.Linq;
using System.Globalization;

namespace PowerTrace;

internal static class HealthChecks
{
    internal static void Run(Action<bool,string> check)
    {
        var today=new DateOnly(2026,1,10);
        string Day(int ago)=>today.AddDays(-ago).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        CapacityTrend RunCase(Func<int,double> pct,int days=28) =>
            HealthReview.Analyze(Enumerable.Range(0,days).Select(i=>(Day(i),1,pct(i),100d)),today).Single().Trend;
        check(RunCase(i=>85,1)==CapacityTrend.Learning && RunCase(i=>85,13)==CapacityTrend.Learning,"health waits for two weeks");
        check(RunCase(i=>85+i%2,14)==CapacityTrend.Stable,"health tolerates small fluctuations across year boundary");
        check(RunCase(i=>85+i*0.15)==CapacityTrend.Lower && RunCase(i=>85-i*0.15)==CapacityTrend.Higher,"health compares separated weekly medians");
        check(RunCase(i=>i==0?68:85)==CapacityTrend.Jump,"last-day jump is not wear");
        check(RunCase(i=>i==12?68:85)==CapacityTrend.Jump,"midperiod jump survives matching medians");
        check(RunCase(i=>i==3?82:85)==CapacityTrend.Variable,"noisy week defers conclusion");
        check(RunCase(i=>i<3?85:88,14)==CapacityTrend.Variable,"brief drop cannot establish decline");
        check(RunCase(i=>i<14?80:90)==CapacityTrend.Jump,"step change is not gradual wear");
        var plot=HealthReview.Analyze(Enumerable.Range(0,40).Select(i=>(Day(i),1,45d,50d)),today).Single().Plot;
        check(plot.Length==28&&plot[0].Date==today.AddDays(-27)&&plot[^1].Percent==90,"health plot aligned to comparable days");
        var live=new Battery(1,null,null,49d,51d,null,null);
        var old=Enumerable.Range(0,20).Select(i=>(Day(i),1,46d,50d));
        check(HealthReview.Analyze(old,today,new[]{live}).Single().Trend==CapacityTrend.Interrupted,"current design overrides same-day history");
        var rows=Enumerable.Range(0,28).Select(i=>(Day(i),2,50d,i<3?49d:50d)).ToArray();
        var report=HealthReview.Analyze(rows.Concat(rows).Append((Day(7),1,55d,50d)),today);
        check(report.Length==2 && report[0].Trend==CapacityTrend.Stale && report[1].Trend==CapacityTrend.Interrupted &&
            report[1].Details.Contains("102") && report[1].Details.Split('\n').Length==14,"separate slots, stale readings, design changes and unclamped values");
        check(HealthReview.Analyze(new[]{(Day(-1),1,1d,2d),("bad",1,1d,2d),(Day(1),1,double.NaN,2d),
            (Day(0),1,1d,0d),(Day(2),1,1d,double.PositiveInfinity)},today).Length==0,"invalid health records ignored");
        check(HealthReview.Analyze(new[]{(Day(0),1,50d,50d),(Day(8),1,50d,50d)},today).Single().Trend==CapacityTrend.Interrupted,"health restarts after gap");
        check(HealthReview.Analyze(new[]{0,1,7,8,14,15}.Select(i=>(Day(i),1,50d,50d)),today).Single().Trend==CapacityTrend.Learning,"sparse weeks do not establish a trend");
    }
}
