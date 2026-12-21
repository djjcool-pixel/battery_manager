using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;

namespace PowerTrace;

// One streaming pass. Keep only daily totals and comparable time buckets.
internal sealed partial class Habits(DateTime today)
{
    internal sealed class Bucket
    {
        internal double Seconds,Energy;
        // Keep at most an hour of completed, equal-duration energy buckets per group.
        private double[]? minutes;
        private double partial,elapsed;
        private int next;
        internal int Count {get;private set;}
        internal Bucket Copy()
        {
            var copy=(Bucket)MemberwiseClone();
            copy.minutes=(double[]?)minutes?.Clone();
            return copy;
        }
        internal void Track(double dt,double from,double to)
        {
            Add(dt,(from+to)/2);
            double width=Math.Min(dt,60-elapsed);
            double middle=from+(to-from)*width/dt;
            partial+=width*(from+middle)/2;
            elapsed+=width;
            if(elapsed<60-1e-7)return;
            minutes??=new double[60];
            minutes[next]=partial/60;
            next=(next+1)%60;
            Count=Math.Min(Count+1,60);
            elapsed=dt-width;
            partial=elapsed*(middle+to)/2;
        }
        internal double Recent(int count)
        {
            if(count<1||count>Count)throw new ArgumentOutOfRangeException(nameof(count));
            double sum=0;
            for(int i=1;i<=count;i++)sum+=minutes![(next+60-i)%60];
            return sum/count;
        }
        internal double Rate=>Energy/Seconds;
        internal void Add(double dt,double watts){Seconds+=dt;Energy+=watts*dt;}
    }
    private readonly Dictionary<(DateTime Day,int Mode,int Load,int Level),Bucket> groups=new();
    private readonly Dictionary<(DateTime Day,bool AC),double> usage=new();
    private readonly Dictionary<(int Hour,int Mode,int Load,int Level),Bucket> hours=new();
    internal struct HourUsage
    {
        internal double Plugged,Battery;
        internal int? First,Last;
        internal void Add(bool ac,double seconds,int? start,int? end)
        {
            if(ac)Plugged+=seconds;else Battery+=seconds;
            if(start is >=0 and <=100)First??=start;
            if(end is >=0 and <=100)Last=end;
        }
    }
    internal readonly HourUsage[] Timeline=new HourUsage[24];
    private readonly DayMeter[] meters=new DayMeter[8];
    // The UI may still use the previous report when the storage worker advances it.
    internal Habits Copy()
    {
        var next=new Habits(today);
        foreach(var (key,b) in groups)next.groups[key]=b.Copy();
        foreach(var (key,b) in hours)next.hours[key]=b.Copy();
        foreach(var (key,seconds) in usage)next.usage[key]=seconds;
        Timeline.CopyTo(next.Timeline,0);
        next.Effects=Effects.Copy();
        meters.CopyTo(next.meters,0);
        return next;
    }
    internal static int Load(double cpu)=>(int)cpu/15;
    private static int Level(int pct)=>pct<80?0:pct<95?1:2;
    private static Bucket Get<T>(Dictionary<T,Bucket> map,T key) where T:notnull
    {
        if(!map.TryGetValue(key,out var b))map[key]=b=new();
        return b;
    }
    internal void Add(Sample a,Sample b)
    {
        double dt=(b.Time-a.Time).TotalSeconds;
        var local=a.Time.LocalDateTime;
        var day=local.Date;
        if(day<today.AddDays(-7)||day>today||day!=b.Time.LocalDateTime.Date||
            dt<=0||dt>40||b.Gap||a.Ac is not bool ac||b.Ac!=ac)return;
        usage[(day,ac)]=usage.GetValueOrDefault((day,ac))+dt;
        if(day==today)
        {
            int hour=local.Hour,next=b.Time.LocalDateTime.Hour;
            double head=hour==next?dt:Math.Clamp(3600-local.TimeOfDay.TotalSeconds%3600,0,dt);
            Timeline[hour].Add(ac,head,a.Percent,head==dt?b.Percent:null);
            if(head<dt)Timeline[next].Add(ac,dt-head,null,b.Percent);
        }
        ref var meter=ref meters[(today-day).Days];
        if(a.NetW is not double u||b.NetW is not double v||!double.IsFinite(u+v)||
            (!ac&&(u>1||v>1))||u*v<0||u < -1&&a.Charging||v < -1&&b.Charging)return;
        var w=(u+v)/2;
        meter.Coverage+=dt;
        meter.Input+=Math.Max(0,w)*dt/3600;
        meter.Output+=Math.Max(0,-w)*dt/3600;
        if(ac&&u < -1&&v < -1)meter.Assist+=dt;
        if(!ac)
        {
            meter.BatteryKnown+=dt;
            meter.BatteryWh+=Math.Max(0,-w)*dt/3600;
        }
        if(a.Cpu is not double cpu||b.Cpu is not double end||!(cpu>=0&&cpu<=100&&end>=0&&end<=100)||
           Load(cpu)!=Load(end)||Math.Abs(u)<=1||Math.Abs(v)<=1)return;
        int mode=!ac?0:w>0?1:2;
        if(mode==1&&(a.Percent is not >=0 or >100||b.Percent is not >=0 or >100||
           Level(a.Percent.Value)!=Level(b.Percent.Value)))return;
        int level=mode==1?Level(a.Percent!.Value):0;
        Get(groups,(day,mode,Load(cpu),level)).Track(dt,Math.Abs(u),Math.Abs(v));
        if(day==today)Get(hours,(local.Hour,mode,Load(cpu),level)).Track(dt,Math.Abs(u),Math.Abs(v));
    }
    private (double Rate,int Days,bool Stable) Reference(int mode,int load,int level,double seconds,DateTime? exclude=null)
    {
        var rates=groups.Where(x=>x.Key.Day<today&&x.Key.Day!=exclude&&
            x.Key.Mode==mode&&x.Key.Load==load&&x.Key.Level==level&&
            x.Value.Seconds>=Math.Max(600,seconds/2)&&x.Value.Seconds<=seconds*2&&
            (!exclude.HasValue||Day((today-x.Key.Day).Days).BatteryRate.HasValue))
            .Select(x=>x.Value.Rate).Order().ToArray();
        int n=rates.Length;
        if(n<3)return (0,n,false);
        double center=(rates[n/2]+rates[(n-1)/2])/2;
        var deviations=rates.Select(r=>Math.Abs(r-center)).Order().ToArray();
        double mad=(deviations[n/2]+deviations[(n-1)/2])/2;
        return (center,n,mad<=center*.20);
    }
    internal (double Watts,int Days)? RuntimeReference(double? cpu,DateTime date)
    {
        if(date.Date!=today||cpu is not (>=0 and <=100)||
            !groups.TryGetValue((today,0,Load(cpu.Value),0),out var b)||b.Seconds<600)return null;
        var r=Reference(0,Load(cpu.Value),0,b.Seconds);
        return r.Stable?(r.Rate,r.Days):null;
    }
    private (double Rate,int Days,bool Stable,int Minutes) Match(int mode,int load,int level,Bucket current)
    {
        var days=groups.Where(x=>x.Key.Day<today&&x.Key.Mode==mode&&x.Key.Load==load&&
            x.Key.Level==level&&x.Value.Count>=5).Select(x=>x.Value).ToArray();
        if(days.Length<2||current.Count<5)return (0,days.Length,false,0);
        int minutes=Math.Min(current.Count,days.Min(b=>b.Count));
        var rates=days.Select(b=>b.Recent(minutes)).Order().ToArray();
        int n=rates.Length;
        double center=(rates[(n-1)/2]+rates[n/2])/2;
        var dev=rates.Select(r=>Math.Abs(r-center)).Order().ToArray();
        return (center,n,(dev[(n-1)/2]+dev[n/2])/2<=center*.20,minutes);
    }

    internal string Report()=>Report(out _);
    internal string Report(out (double Today,double Typical,int Days)? comparison)
    {
        comparison=null;
        double ac=usage.GetValueOrDefault((today,true)),dc=usage.GetValueOrDefault((today,false));
        if(ac+dc<60)return "正在记录今天的用电情况。保持正常使用即可，无需手动诊断。";
        var lines=new List<string>();
        var assist=meters[0].Assist;
        if(assist>=120)lines.Add($"接电时电池也在供电，累计约 {assist/60:0} 分钟。请在历史中查看当时的负载。");
        bool compared=false,variable=false;
        var comparisons=groups.Where(x=>x.Key.Day==today&&x.Value.Count>=5).OrderByDescending(x=>x.Value.Seconds);
        foreach(var x in comparisons)
        {
            var (_,mode,load,level)=x.Key;
            var b=x.Value;
            var (rate,days,stable,minutes)=Match(mode,load,level,b);
            if(minutes==0)continue;
            if(!stable){variable=true;continue;}
            compared=true;
            double actual=b.Recent(minutes);
            var diff=(actual/rate-1)*100;
            var label=mode==0?"电池耗电":mode==1?"充电速度":"插电时电池放电";
            var change=Math.Abs(diff)<10?"与平时接近":$"比平时{(diff>0?"高":"低")} {Math.Abs(diff):0}%";
            comparison=(actual,rate,days);
            bool preliminary=days<3||minutes<10;
            if(preliminary)
                lines.Add($"{label}初步对比  ·  今天 {actual:0.0} W，过去 {days} 天的参考值 {rate:0.0} W");
            else
                lines.Add($"{label}{change}  ·  今天 {actual:0.0} W，平时 {rate:0.0} W");
            lines.Add($"已从今天和此前 {days} 天各取最近 {minutes} 分钟相似用法的记录。"+
                (preliminary?"样本较少，仅供参考。":""));
            if(preliminary)break;

            break;
        }
        // Inspect every load band, even when the dominant usage was normal.
        (int Hour,int Mode,double Actual,double Typical,int Minutes,double Impact)? peak=null;
        foreach(var (key,hour) in hours)
        {
            if(hour.Count<10)continue;
            var (normal,n,reliable,length)=Match(key.Mode,key.Load,key.Level,hour);
            if(n<3||!reliable||length<10)continue;
            var observed=hour.Recent(length);
            double excess=key.Mode==1?normal-observed:observed-normal;
            if(excess<=normal*.25||excess<1)continue;
            double impact=excess*length/60;
            if(peak==null||impact>peak.Value.Impact)peak=(key.Hour,key.Mode,observed,normal,length,impact);
        }
        if(peak is {} hit)
        {
            string kind=hit.Mode==0?"电池耗电偏高":hit.Mode==1?"充电偏慢":"接电时电池放电偏多";
            lines.Add($"{hit.Hour:00} 点{kind}，与平时偏差较大。相似负载下对比 {hit.Minutes} 分钟，平均 {hit.Actual:0.0} W，平时 {hit.Typical:0.0} W。"+
                (hit.Mode==0?"可回看当时的任务和屏幕亮度。":"可检查当时的任务和供电连接，无法据此判定充电器故障。"));
        }
        var day=Day(0);
        if(!compared)
        {
            if(assist<120)
            {
                if(dc==0)lines.Add($"今天记录了 {Daily.Time(ac)}，全程接电");
                else if(ac==0)lines.Add($"今天已用电池 {Daily.Time(dc)}");
                else lines.Add($"今天用电池 {Daily.Time(dc)}，接电 {Daily.Time(ac)}");
            }
            if(variable)lines.Add("相似用法下的功率波动较大，暂不判断是否比平时费电。");
            else if(dc==0&&assist<120)
                lines.Add("记录期间没有单独用电池。下次用电池时会自动记录。");
            else if(assist<120)lines.Add("正在自动记录，积累更多相似用法后会自动对比。");
            if(day.Coverage<60)lines.Add("有效功率读数不足，暂不估算电量变化。");
            else if(day.Input>=.05||day.Output>=.05)
            {
                var amounts=new List<string>();
                if(day.Input>=.05)amounts.Add($"充入约 {day.Input:0.0} Wh");
                if(day.Output>=.05)amounts.Add($"放出约 {day.Output:0.0} Wh");
                lines.Add("有功率读数时，电池"+string.Join("，",amounts)+"。");
            }
        }
        else lines.Add(day.Description);
        return string.Join(Environment.NewLine,lines);
    }
}

internal sealed partial class History
{
    private sealed record Checkpoint(DateTime Today,DateTimeOffset Start,DateTimeOffset AsOf,long Version,
        Sample Sample,string Id,Habits Report);
    private Checkpoint? checkpoint;
    private void InvalidateLateWrite(DateTimeOffset at)
    {
        if(checkpoint!=null&&at<=checkpoint.Sample.Time)checkpoint=null;
    }

    internal Habits Learn(DateTime today)
    {
        using var c=db.CreateCommand();
        c.CommandText="PRAGMA data_version";
        long version=Convert.ToInt64(c.ExecuteScalar());
        var now=DateTimeOffset.UtcNow;
        var start=new DateTimeOffset(today.AddDays(-7)).ToUniversalTime();
        var last=checkpoint;
        if(last==null||last.Today!=today||last.Start!=start||last.Version!=version||last.AsOf>now)last=null;
        var result=last?.Report.Copy()??new Habits(today);
        var limits=Limits(new DateTimeOffset(today.AddDays(-6)).ToUniversalTime(),now,result);
        LimitMark? limit=null;
        Sample? prev=last?.Sample;
        string? id=last?.Id;
        c.Parameters.AddWithValue("$from",(prev?.Time??start).ToUniversalTime().ToString("O"));
        c.CommandText="SELECT ts FROM events WHERE ts >= $from AND kind IN ('source','sleep','resume') ORDER BY ts";
        var edges=new Queue<DateTimeOffset>();
        using(var e=c.ExecuteReader())while(e.Read())edges.Enqueue(DateTimeOffset.Parse(e.GetString(0),CultureInfo.InvariantCulture));
        var op=prev==null?">=":">";
        c.CommandText=$"SELECT ts,sid,sec,ac,pct,charging,watts,cpu,gap FROM samples WHERE ts {op} $from AND ts <= $now ORDER BY ts,rowid";
        c.Parameters.AddWithValue("$now",now.ToString("O"));
        using var r=c.ExecuteReader();

        while(r.Read())
        {
            var key=r.GetString(1);
            var s=new Sample(DateTimeOffset.Parse(r.GetString(0),CultureInfo.InvariantCulture),r.GetDouble(2),
                r.IsDBNull(3)?null:r.GetBoolean(3),r.IsDBNull(4)?null:r.GetInt32(4),r.GetBoolean(5),
                r.IsDBNull(6)?null:r.GetDouble(6),r.IsDBNull(7)?null:r.GetDouble(7),r.GetBoolean(8));
            if(prev!=null&&key==id&&s.Seconds>prev.Seconds&&Math.Abs((s.Time-prev.Time).TotalSeconds-(s.Seconds-prev.Seconds))<3)
            {
                while(edges.TryPeek(out var at)&&at<=prev.Time)edges.Dequeue();
                if(edges.Count==0||edges.Peek()>s.Time)
                {
                    result.Add(prev,s);
                    if(prev.Time.LocalDateTime.Date>=today.AddDays(-6))
                    {
                        while(limits.TryPeek(out var mark)&&mark.Time<=prev.Time)limit=limits.Dequeue();
                        bool stable=limit?.Id==key&&(!limits.TryPeek(out var next)||next.Time>s.Time);
                        result.Effects.Observe(prev,s,stable?limit?.Cap:null);
                    }
                }
            }
            prev=s;id=key;
        }
        if(prev!=null&&id!=null)checkpoint=new(today,start,now,version,prev,id,result);
        return result;
    }
}
