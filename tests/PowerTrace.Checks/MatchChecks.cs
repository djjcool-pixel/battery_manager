using System;
using System.Windows;
using System.Windows.Controls;
namespace PowerTrace;
internal static class MatchChecks
{
    internal static void Run(Action<bool,string> check)
    {
        foreach(int now in new[]{0,9,23})
        {
            var grid=Dashboard.HourGrid(new Habits.HourUsage[24],now);
            grid.Measure(new Size(400,150));
            grid.Arrange(new Rect(0,0,400,150));
            bool valid=grid.Columns==24&&grid.Children.Count==24;
            for(int i=0;i<24;i++)
            {
                var cell=(StackPanel)grid.Children[i];
                var tick=(TextBlock)cell.Children[1];
                valid&=tick.Text==$"{i:00}"&&tick.Visibility==Visibility.Visible&&tick.ActualWidth<=cell.ActualWidth;
            }
            check(valid,$"all 24 ticks fit narrow empty chart at hour {now}");
        }
        var today=new DateTime(2026,3,15);
        var h=new Habits(today);
        void Add(int ago,int offset,int minutes,double watts,bool ac=false,int cpu=18)
        {
            var start=new DateTimeOffset(today.AddDays(-ago).AddHours(8).AddMinutes(offset));
            for(int i=0;i<minutes*2;i++)
            {
                var a=new Sample(start.AddSeconds(i*30),i*30,ac,50,watts>0,watts,cpu);
                h.Add(a,a with {Time=a.Time.AddSeconds(30)});
            }
        }
        Add(0,0,235,0,true);
        check(h.Report().Contains("3 小时 55 分")&&h.Report().Contains("全程接电")&&!h.Report().Contains("0 分钟"),"AC only day explains actual time");
        check(h.Timeline[8].Plugged==3600&&h.Timeline[11].Plugged==3300,"hourly timeline covers 235 minutes");
        var at=new DateTimeOffset(today.AddHours(12).AddSeconds(-10));
        var step=new Sample(at,0,true,65,false,0,18);
        h.Add(step,step with {Time=at.AddSeconds(30)});
        check(h.Timeline[11].Plugged==3310&&h.Timeline[12].Plugged==20,"hour split assigns seconds once");
        h=new Habits(today);
        Add(2,0,54,-30);Add(2,54,6,-10);
        Add(1,0,4,-20);Add(1,4,6,-10);
        Add(0,0,6,-15);
        var report=h.Report();
        check(report.Contains("初步对比")&&report.Contains("各取最近 6 分钟")&&report.Contains("10.0 W")&&!report.Contains("偏差较大"),"60/10/6 minutes use actual matching tails");
        var snapshot=h.Copy();
        Add(3,0,1,-80);
        Add(4,0,20,-50,false,70);
        Add(5,0,10,20,true);
        check(h.Report()==report,"short fragments, charging and different loads excluded");
        Add(0,6,61,-22);
        check(snapshot.Report()==report&&h.Report().Contains("最近 10 分钟")&&h.Report().Contains("22.0 W"),"minute ring rolls over without mutating cached snapshot");
        var drop=step with {Seconds=30,Percent=64};
        check(Insights.ObserveDrop(step,drop)&&!Insights.ObserveDrop(step,drop with {Gap=true})&&
            !Insights.ObserveDrop(step,drop with {Ac=false})&&!Insights.ObserveDrop(step,drop with {Seconds=41}),
            "automatic AC discharge observation excludes gaps and source changes");
        var bucket=new Habits.Bucket();
        bucket.Track(40,10,18);bucket.Track(40,18,26);
        check(Math.Abs(bucket.Recent(1)-16)<.001,"linear power split exactly at minute boundary");
    }
}
