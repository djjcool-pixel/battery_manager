using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace PowerTrace;

internal sealed record ChargeAdvice(ChargePolicy Target,string Reason,bool Ready)
{
    internal static ChargeAdvice From(Habits? habits)=>Analyze(habits?.Week()??Array.Empty<Habits.Daily>());
    internal static ChargeAdvice Analyze(Habits.Daily[] week)
    {
        var days=week.Where(d=>d.Duration>=1800).ToArray();
        double total=days.Sum(d=>d.Duration);
        if(days.Length<3||total<6*3600)
            return new(new("Custom",50,80),"还在了解你的用电习惯，暂用 50%–80% 作为均衡建议。",false);
        double share=days.Sum(d=>d.Plugged)/total;
        int longDays=days.Count(d=>d.Battery>=5400);
        var target=share>=.95&&longDays==0?new ChargePolicy("Custom",50,60):
            share<.60||longDays>=2?new("Custom",70,90):new("Custom",50,80);
        string reason=$"过去一周有 {days.Length} 天可参考，接电占 {share:P0}。"+
            (longDays>=2?$"其中 {longDays} 天使用电池至少 90 分钟。":"");
        return new(target,reason,true);
    }
}

internal enum ChargeMode { Manual, Care, Smart, Trip, Custom }
internal sealed record ChargePlan(string Device,ChargeMode Mode,ChargePolicy Expected,ChargePolicy Original,
    DateTimeOffset Changed,ChargePlan? ReturnTo=null,bool Pending=false)
{
    internal string Title=>Mode switch {
        ChargeMode.Care=>"电池养护",ChargeMode.Smart=>"智能均衡",ChargeMode.Trip=>"外出准备",
        ChargeMode.Custom=>"自定义",_=>"手动管理"};
    internal static ChargePlan Initial(string device,ChargePolicy value)=>new(device,ChargeMode.Manual,value,value,default);
    internal ChargePlan Select(ChargeMode mode,ChargePolicy value,DateTimeOffset now)
        =>new(Device,mode,value,Original,now,mode==ChargeMode.Trip?this:null);
    internal ChargePlan? Next(DateTimeOffset now,bool? ac,int? percent,ChargeAdvice advice)
    {
        if(Pending)return null;
        if(Mode==ChargeMode.Trip)
            return ac==false||ac==true&&percent==100||now-Changed>=TimeSpan.FromHours(24)?ReturnTo:null;
        if(Mode!=ChargeMode.Smart||!advice.Ready||ac!=true||now-Changed<TimeSpan.FromDays(1)||Expected==advice.Target)
            return null;
        return Select(Mode,advice.Target,now);
    }
}

// Write intent first. An interruption never silently authorizes a retry.
internal sealed class ChargeJournal(string file)
{
    internal ChargePlan? Load()
    {
        try{return JsonSerializer.Deserialize<ChargePlan>(File.ReadAllText(file))??throw new InvalidDataException();}
        catch(FileNotFoundException){return null;}
        catch(DirectoryNotFoundException){return null;}
    }
    private void Save(ChargePlan value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using(var stream=new FileStream(file+".tmp",FileMode.Create,FileAccess.Write,FileShare.None))
        {
            JsonSerializer.Serialize(stream,value);
            stream.Flush(true);
        }
        File.Move(file+".tmp",file,true);
    }
    internal ChargePlan Change(ChargePlan from,ChargePlan to,Func<ChargePolicy> read,Action<ChargePolicy,ChargePolicy> apply)
    {
        if(read()!=from.Expected)throw new InvalidOperationException("其他工具已更改充电策略，自动管理已暂停。");
        if(from.Expected!=to.Expected)
        {
            Save(to with {Pending=true});
            apply(from.Expected,to.Expected);
            if(read()!=to.Expected)throw new InvalidOperationException("写入后的充电策略与目标不符。");
        }
        Save(to);
        return to;
    }
}
