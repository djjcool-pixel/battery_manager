using System;
using System.IO;
using System.Linq;
namespace PowerTrace;

internal static class PlanChecks
{
    internal static void Run(Action<bool,string> check)
    {
        ChargeAdvice Usage(int days,double hours,double onBattery)=>ChargeAdvice.Analyze(
            Enumerable.Range(1,days).Select(i=>new Habits.Daily(DateTime.Today.AddDays(-i),
                (hours-onBattery)*3600,onBattery*3600,0,0,0,0,0,0)).ToArray());
        var care=Usage(7,8,.1);
        var mobile=Usage(4,3,2);
        var mixed=Usage(3,3,.7);
        var sparse=Usage(2,12,1);
        check(!sparse.Ready&&!Usage(5,.5,.1).Ready&&mixed.Ready,"sparse days or hours never trigger automatic changes");
        check(care.Target.Stop==60&&mixed.Target.Stop==80&&mobile.Target.Stop==90,"personal charging depends on plugged share and mobile days");
        check(!ChargingIdle.Quiet(60000,1)&&ChargingIdle.Quiet(60001,1)&&
            ChargingIdle.Quiet(59999,uint.MaxValue)&&!ChargingIdle.Quiet(20,21),"idle threshold and tick wrap");
        var at=DateTimeOffset.UtcNow;
        check(mobile.Details.Contains("90%")&&sparse.Details.Contains("6 小时"),"recommendation evidence and fallback");
        check(Dashboard.SnapCharge(new[]{40,50,60,70},69,70,true)==60&&
            Dashboard.SnapCharge(new[]{60,70,80,90},72,70,false)==80,"drag snaps to legal hardware values");
        string Coverage(double n)=>new ChargeEffects{Limited=n,Known=10000}.Summary();
        check(Coverage(0).Contains("暂无限充")&&Coverage(1).Contains("不足 1%")&&Coverage(99).Contains("不足 1%")&&
            Coverage(100).Contains("（1%）")&&Coverage(9999).Contains("超过 99%")&&Coverage(10000).Contains("（100%）"),
            "charge coverage preserves nonzero and incomplete readings");
        double[] Bars(int ac,int dc)=>Dashboard.WeekBar(ac,dc,100).Children.OfType<System.Windows.Controls.StackPanel>()
            .SelectMany(x=>x.Children.OfType<System.Windows.Controls.Border>()).Select(x=>x.Height).ToArray();
        check(Bars(100,0).Single()==88&&Bars(0,50).Single()==44&&Bars(0,0).Length==0&&Bars(1,0).Single()>0,
            "weekly chart scales plugged-only and battery-only days and leaves missing days empty");
        check(Bars(75,25).SequenceEqual(new double[]{22,66}),"weekly mixed stack preserves total and split");
        var effect=new ChargeEffects();
        Sample Point(int t)=>new(at.AddSeconds(t),t,true,95,true,4,5,false);
        for(int i=0;i<120;i+=30)effect.Observe(Point(i),Point(i+30),80);
        effect.Observe(Point(120),Point(150) with {Gap=true},80);
        effect.Observe(Point(150),Point(180) with {Charging=false,NetW=0},80);
        effect.Observe(Point(180),Point(210),null);
        check(effect.High==180&&effect.Limited==150&&effect.Above==120&&effect.Episodes==1,"high charge, gaps and sustained charging above limit");
        using(var db=new History())
        {
            var origin=new DateTimeOffset(DateTime.Today.AddDays(-1).AddHours(10));
            Sample Row(int t)=>Point(t) with {Time=origin.AddSeconds(t)};
            db.SaveMode(origin,"qa",80,"模拟切换");
            for(int i=0;i<=60;i+=30)db.SaveReading(Row(i),"qa",null,80);
            var first=db.Learn(DateTime.Today);
            for(int i=90;i<=120;i+=30)db.SaveReading(Row(i),"qa",null,80);
            var last=db.Learn(DateTime.Today);
            check(first.Effects.Limited==60&&last.Effects.Above==120&&last.Changes.Contains("模拟切换"),"incremental policy history");
            db.Clear();
            check(db.Learn(DateTime.Today).Changes=="","clear also removes switch history");
        }
        var initial=ChargePlan.Initial("device",new("FlexOff",95,100));
        var smart=initial.Select(ChargeMode.Smart,mixed.Target,at);
        var later=at.AddDays(2);
        check(smart.Next(at.AddHours(23),true,50,care)==null&&smart.Next(later,false,50,care)==null&&
            smart.Next(later,true,50,sparse)==null,"smart respects cooldown, power source and evidence");
        check(smart.Next(later,true,50,care)?.Expected==care.Target&&smart.Next(later,true,50,mixed)==null,"smart changes only to a new target");
        var trip=smart.Select(ChargeMode.Trip,new("FlexOff",50,80),at);
        check(trip.Next(at,true,99,mixed)==null&&trip.Next(at,true,100,mixed)==smart&&trip.Next(at,false,54,mixed)==smart,"trip restores prior smart plan on full or unplug");
        check(trip.Next(at,null,null,mixed)==null&&trip.Next(later,null,null,mixed)==smart,"trip expires even when source unavailable");
        check((trip with{Pending=true}).Next(later,false,99,mixed)==null,"incomplete action never repeated");
        var file=Path.Combine(History.Folder,"plan-test.json");
        var log=new ChargeJournal(file);
        var hardware=initial.Expected;
        int writes=0;
        ChargePolicy Apply(ChargePolicy from,ChargePolicy to,Action pending)
        {
            if(hardware!=from)throw new InvalidOperationException();
            pending();hardware=to;writes++;
            return hardware;
        }
        log.Change(initial,smart,Apply);
        log.Change(smart,trip,Apply);
        check(new ChargeJournal(file).Load()==trip&&writes==2,"trip and previous mode survive restart");
        hardware=initial.Expected;
        try{log.Change(trip,smart,Apply);}catch(InvalidOperationException){}
        check(log.Load()==trip&&writes==2,"external overrides block automatic firmware write");
        try{log.Change(trip,smart,(from,_,pending)=>{pending();return from;});}catch(InvalidOperationException){}
        check(log.Load()?.Pending==true,"failed verification persists interrupted marker");
        check(OfficialRelease.Order("v1.0.0-rc.10")>OfficialRelease.Order("v1.0.0-rc.2")&&
            OfficialRelease.Order("v1.0.0")>OfficialRelease.Order("v1.0.0-rc.10"),"RC ordering and promotion to stable");
        var json="""[{"tag_name":"v1.0.0-rc.3","draft":false,"assets":[{"name":"PowerTrace-RC3-win-x64.zip","digest":"sha256:HASH"}]}]""".Replace("HASH",new string('1',64));
        check(OfficialRelease.Latest(json,"v1.0.0-rc.2")?.Digest.Length==64&&OfficialRelease.Latest(json,"v1.0.0")==null,"updater selects verified newer release only");
        check(OfficialRelease.Latest(json.Replace("sha256:","invalid:"),"v1.0.0-rc.2")?.Digest==""&&
            OfficialRelease.Latest(json.Replace("false","true"),"v1.0.0-rc.2")==null,"no download from draft or missing digest");
    }
}
