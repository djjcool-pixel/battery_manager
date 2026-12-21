using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace PowerTrace;

internal sealed record ChargeAdvice(ChargePolicy Target,string Reason,bool Ready)
{
    internal string Details {get;init;}="";
    internal static ChargeAdvice From(Habits? habits)=>Analyze(habits?.Week()??Array.Empty<Habits.Daily>());
    internal static ChargeAdvice Analyze(Habits.Daily[] week)
    {
        var days=week.Where(d=>d.Duration>=1800).ToArray();
        double total=days.Sum(d=>d.Duration);
        string evidence=$"此前 7 天中，记录满 30 分钟的有 {days.Length} 天，共 {Habits.Daily.Time(total)}。";
        if(days.Length<3||total<6*3600)
            return new(new("Custom",50,80),"还在了解你的用电习惯，暂用 50%–80% 作为均衡建议。",false){Details=evidence+"至少需要 3 天且累计 6 小时。记录不足时不会自动调节。"};
        double share=days.Sum(d=>d.Plugged)/total;
        int longDays=days.Count(d=>d.Battery>=5400);
        var target=share>=.95&&longDays==0?new ChargePolicy("Custom",50,60):
            share<.60||longDays>=2?new("Custom",70,90):new("Custom",50,80);
        string reason=$"过去一周有 {days.Length} 天可参考，接电占 {share:P0}。"+
            (longDays>=2?$"其中 {longDays} 天使用电池至少 90 分钟。":"");
        string rule=target.Stop switch{
            60=>"接电占比至少 95%，没有长时间使用电池的日子，适合长期接电。",
            90=>share<.60?"接电占比低于 60%，预留更多外出电量。":"至少两天长时间使用电池，预留更多外出电量。",
            _=>"接电和移动使用交替，兼顾续航与养护。"};
        return new(target,reason,true){Details=evidence+$"接电占 {share:P1}，有 {longDays} 天用电池满 90 分钟。"+
            rule+$"建议 {target.Start}%–{target.Stop}%。智能均衡仅在接电且空闲时调整，两次至少间隔 24 小时。"};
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
    // Each adapter owns preflight and readback in one hardware session.
    internal ChargePlan Change(ChargePlan from,ChargePlan to,Func<ChargePolicy,ChargePolicy,Action,ChargePolicy> apply)
    {
        var actual=apply(from.Expected,to.Expected,()=>Save(to with {Pending=true}));
        if(actual!=to.Expected)throw new InvalidOperationException("写入后的充电策略与目标不符。");
        Save(to);
        return to;
    }
}

// Use the existing power sample cadence. No input hooks or extra timers.
internal static class ChargingIdle
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct LastInput { public uint Size,Time; }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInput info);
    internal static bool Quiet(uint now,uint last)=>unchecked(now-last) is >=60000 and <0x80000000;
    internal static bool Ready()
    {
        var info=new LastInput{Size=(uint)System.Runtime.InteropServices.Marshal.SizeOf<LastInput>()};
        return GetLastInputInfo(ref info)&&Quiet(unchecked((uint)Environment.TickCount),info.Time);
    }
}
