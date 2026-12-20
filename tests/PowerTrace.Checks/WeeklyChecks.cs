using System;
using System.Linq;

namespace PowerTrace;

internal static class WeeklyChecks
{
    internal static void Run(Action<bool,string> check)
    {
        var today=new DateTime(2026,1,3);
        var report=new Habits(today);
        void Add(int ago,int minutes,double? watts,bool ac=false,int cpu=10,int step=30,bool gap=false)
        {
            var t=new DateTimeOffset(today.AddDays(-ago).AddHours(10));
            for(int sec=0;sec<minutes*60;sec+=step)
            {
                Sample Point(int n)=>new(t.AddSeconds(n),n,ac,72,watts>1,watts,cpu,gap);
                report.Add(Point(sec),Point(sec+step));
            }
        }
        check(report.WeeklyReport().Contains("暂无连续记录"),"empty week");
        Add(0,20,-70);
        Add(8,20,-99);
        var week=report.Week();
        check(week.Length==7&&week.First().Date==today.AddDays(-7)&&week.Last().Date==today.AddDays(-1)&&
            week.All(d=>d.Duration==0),"complete local days across year boundary exclude today and older samples");
        Add(7,15,-10);
        Add(6,12,-12);
        Add(5,20,-18,step:2);
        check(report.WeeklyOutlier()==null,"exclude candidate from its own references");
        Add(4,20,-11,cpu:90);
        check(report.WeeklyOutlier()==null,"exclude dissimilar CPU bands");
        Add(3,25,-11);
        var unusual=report.WeeklyOutlier();
        check(unusual?.Day==today.AddDays(-5)&&unusual.Value.References==3&&
            report.WeeklyReport().Contains("高 64%"),"duration and rate are compared separately");
        check(report.Week().MaxBy(d=>d.Battery)!.Date==today.AddDays(-3)&&
            Math.Abs(report.Day(5).BatteryWh-6)<.00001,"time weighting ignores sample frequency");
        var snapshot=report.Copy();
        var weaker=report.Copy();
        for(int i=0;i<30;i++)
        {
            var t=new DateTimeOffset(today.AddDays(-5).AddHours(11).AddSeconds(i*30));
            var point=new Sample(t,i*30,false,54,false,null,10);
            weaker.Add(point,point with{Time=t.AddSeconds(30)});
        }
        check(weaker.WeeklyOutlier()==null,"incomplete power coverage suppresses weekly outlier");
        var edge=new Sample(new DateTimeOffset(today.AddSeconds(-15)),0,true,60,true,30,20);
        weaker.Add(edge,edge with {Time=edge.Time.AddSeconds(30)});
        check(weaker.Day(1).Duration==0,"midnight gap never assigned to either day");
        Add(2,16,null);
        Add(1,5,-6,true);
        check(report.Day(2).Battery==960&&report.Day(2).BatteryRate==null&&report.Day(2).Coverage==0,
            "missing power preserves known battery duration");
        check(report.Day(1).Assist==300&&report.WeeklyReport().Contains("接电时电池也在供电"),"weekly AC discharge prioritised");
        check(snapshot.Day(1).Duration==0&&snapshot.Day(2).Duration==0,"weekly snapshot isolation");
        report=new Habits(today);
        Add(1,15,15,true);
        Add(2,30,-10,gap:true);
        check(report.WeeklyReport().Contains("无法估算独立续航")&&report.Day(2).Duration==0,"AC only and interrupted week");
        check(Math.Abs(report.Day(1).Input-3.75)<.00001&&report.Day(1).Output==0,"charging energy kept separate");
    }
}
