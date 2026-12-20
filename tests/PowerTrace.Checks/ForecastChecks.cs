using System;
using System.Collections.Generic;
using System.Linq;

namespace PowerTrace;

internal static class ForecastChecks
{
    internal static (Sample,List<Battery>) Simulate(double seconds,bool gap)
    {
        double left=30-seconds*12/3600;
        var current=new Sample(DateTimeOffset.UtcNow,seconds,false,(int)Math.Round(left/60*100),false,-12,18,gap);
        return (current,new(){new(1,-12,left,60,65,null,null)});
    }

    internal static void Run(Action<bool,string> check)
    {
        var start=new DateTimeOffset(new DateTime(2026,2,8,12,0,0));
        var audit=new ForecastAudit();
        audit.Start(12);
        var observed=Series(15,600);
        for(int i=1;i<observed.Length;i++)audit.Advance(observed[i-1],observed[i],true);
        check(audit.Count==1&&Math.Abs(audit.Error-20)<.001&&!audit.Pending,"forecast compared with subsequent ten minutes");
        audit.Start(10);
        audit.Advance(observed[0],observed[1] with {Gap=true},true);
        check(!audit.Pending&&audit.Count==1,"forecast rejects missing intervals");
        audit.Start(10);
        audit.Advance(observed[0],observed[1] with {Ac=true},true);
        check(!audit.Pending,"forecast rejects power changes");
        var pack=new List<Battery>{new(1,-10,30,60,65,null,null)};
        Sample[] Series(int step=5,int seconds=300)=>Enumerable.Range(0,seconds/step+1)
            .Select(i=>new Sample(start.AddSeconds(step*i),step*i,false,50,false,-10,18)).ToArray();
        string View(Sample[] rows,Habits? h=null)=>Insights.Predict(rows,pack,100,h);
        var steady=Series();
        check(View(steady).Contains("约 3 小时")&&View(steady)==View(Series(2))&&View(steady)==View(Series(15)),
            "equal runtime at foreground, burst and tray cadences");
        check(!Insights.Predict(steady,pack,100,null,241).Contains("预计")&&
            Insights.Predict(steady,pack,100,null,240).Contains("近 1 分钟"),"source and resume events trim the forecast window");
        var ramp=steady.Select(s=>s with {NetW=-10-s.Seconds/60}).ToArray();
        check(View(ramp).Contains("2 小时 至 2 小时 55 分钟")&&
            View(ramp)==View(ramp.Where(s=>s.Seconds%15==0||s.Seconds>190).ToArray()),"linear ramp integrated across partial minutes");
        check(!View(Series(5,55)).Contains("预计"),"insufficient observed time");
        Sample[] Change(Sample s)=>steady[..^1].Append(s).ToArray();
        var last=steady[^1];
        check(!View(Change(last with {Gap=true})).Contains("预计")&&
            !View(Change(last with {Time=last.Time.AddMinutes(2)})).Contains("预计")&&
            !View(Change(last with {Seconds=last.Seconds-5})).Contains("预计"),"gaps, wall clock jumps and repeated timestamps reset forecast");
        check(!View(Change(last with {Percent=44})).Contains("预计")&&
            !View(Change(last with {Percent=5})).Contains("预计"),"recalibration and inconsistent charge suppress ETA");
        check(!View(Change(last with {NetW=double.NaN})).Contains("预计")&&
            !View(Change(last with {NetW=double.NegativeInfinity})).Contains("预计"),"nonfinite watts rejected");
        check(!View(Change(last with {Ac=true})).Contains("预计")&&!View(Change(last with {Charging=true})).Contains("预计"),
            "AC assist and conflicting directions never show battery runtime");
        check(View(Change(last with {NetW=-40})).Contains("变化")&&
            View(steady.Select(s=>s.Seconds<200?s:s with {NetW=-40}).ToArray()).Contains("波动"),"spikes and sustained load shifts defer forecast");
        var charging=steady.Select(s=>s with {Ac=true,Charging=true,NetW=30}).ToArray();
        check(Insights.Predict(charging,pack,80,null).Contains("80% 还需 约 35 分钟")&&
            !View(charging).Contains("80%")&&Insights.Predict(charging,pack,50,null)==View(charging),"only pending enabled reminder gets target ETA");
        var bad=new List<Battery>{pack[0] with {RemainingWh=65},pack[0] with {RemainingWh=0}};
        check(Insights.Predict(steady,bad,100,null).Contains("冲突"),"one invalid battery cannot hide behind combined totals");
        var h=new Habits(start.LocalDateTime.Date);
        for(int d=0;d<=3;d++)
        for(int i=0;i<20;i++)
        {
            var a=last with {Time=start.AddDays(-d).AddSeconds(i*30),NetW=-12};
            h.Add(a,a with {Time=a.Time.AddSeconds(30)});
        }
        check(View(steady,h).Contains("2 小时 30 分钟 至 3 小时")&&View(steady,h).Contains("过去 3 天"),"stable historical load contributes to runtime range");
        check(View(Change(last with {Cpu=55}),h)==View(steady)&&
            View(steady.Select(s=>s with {Cpu=s.Seconds<290?55:18}).ToArray(),h)==View(steady),"one matching CPU reading cannot enable history");
        check(View(steady.Select(s=>s with {Time=s.Time.AddDays(1)}).ToArray(),h)==View(steady),"yesterday's baseline expires at midnight");
        var extended=Series(2,7200);
        check(View(extended)==View(steady),"two hours of samples do not change the last five minutes");
        var watch=new System.Diagnostics.Stopwatch();
        long before=GC.GetAllocatedBytesForCurrentThread();
        watch.Start();
        for(int i=0;i<100;i++)View(extended,h);
        watch.Stop();
        long bytes=GC.GetAllocatedBytesForCurrentThread()-before;
        Console.WriteLine($"Forecast: {watch.Elapsed.TotalMilliseconds/100:0.000} ms, {bytes/100} managed bytes per estimate");
        check(bytes<100*8192,"bounded allocation with personal history and two hours of samples");
        check(!View(steady.Select(s=>s with {NetW=-35}).ToArray(),h).Contains("过去"),"dissimilar historical power excluded");
    }
}
