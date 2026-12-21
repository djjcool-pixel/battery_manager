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
        var at=DateTimeOffset.UtcNow;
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
        void Apply(ChargePolicy from,ChargePolicy to){hardware=to;writes++;}
        log.Change(initial,smart,()=>hardware,Apply);
        log.Change(smart,trip,()=>hardware,Apply);
        check(new ChargeJournal(file).Load()==trip&&writes==2,"trip and previous mode survive restart");
        try{log.Change(trip,smart,()=>initial.Expected,Apply);}catch(InvalidOperationException){}
        check(log.Load()==trip&&writes==2,"external overrides block automatic firmware write");
        try{log.Change(trip,smart,()=>hardware,(_,_)=>{});}catch(InvalidOperationException){}
        check(log.Load()?.Pending==true,"failed verification persists interrupted marker");
        check(OfficialRelease.Order("v1.0.0-rc.10")>OfficialRelease.Order("v1.0.0-rc.2")&&
            OfficialRelease.Order("v1.0.0")>OfficialRelease.Order("v1.0.0-rc.10"),"RC ordering and promotion to stable");
        var json="""[{"tag_name":"v1.0.0-rc.3","draft":false,"assets":[{"name":"PowerTrace-RC3-win-x64.zip","digest":"sha256:HASH"}]}]""".Replace("HASH",new string('1',64));
        check(OfficialRelease.Latest(json,"v1.0.0-rc.2")?.Digest.Length==64&&OfficialRelease.Latest(json,"v1.0.0")==null,"updater selects verified newer release only");
        check(OfficialRelease.Latest(json.Replace("sha256:","invalid:"),"v1.0.0-rc.2")?.Digest==""&&
            OfficialRelease.Latest(json.Replace("false","true"),"v1.0.0-rc.2")==null,"no download from draft or missing digest");
    }
}
