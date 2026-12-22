using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace PowerTrace;

internal sealed class ChargeEffects
{
    internal double High,Known,Limited,Verified,Above;
    internal int Episodes;
    private double streak;
    private DateTimeOffset until;
    internal ChargeEffects Copy()=>(ChargeEffects)MemberwiseClone();

    internal void Observe(Sample a,Sample b,int? cap)
    {
        double dt=(b.Time-a.Time).TotalSeconds;
        if(a.Time!=until)streak=0;
        until=b.Time;
        if(dt<=0||dt>40||b.Gap||a.Ac!=true||b.Ac!=true||
           a.Percent is not (>=0 and <=100)||b.Percent is not (>=0 and <=100))
        {streak=0;return;}
        Known+=dt;
        if(a.Percent>=90&&b.Percent>=90)High+=dt;
        if(cap is not (>0 and <100)){streak=0;return;}
        Limited+=dt;
        if(!a.NetW.HasValue||!b.NetW.HasValue){streak=0;return;}
        Verified+=dt;
        if(a.Percent<=cap||b.Percent<=cap||!a.Charging||!b.Charging||!(a.NetW>1&&b.NetW>1))
        {streak=0;return;}
        streak+=dt;
        if(streak>=120)
        {
            if(streak-dt<120){Episodes++;Above+=streak;}
            else Above+=dt;
        }
    }
    internal string Summary()
    {
        string Time(double t)=>Habits.Daily.Time(t);
        if(Known==0)return "暂无连续的接电和电量记录。接电使用时会自动统计。";
        string high=$"接电 {Time(Known)}，其中电量在 90% 及以上 {Time(High)}。";
        if(Limited==0)return high+" 暂无限充区间记录。";
        double ratio=Limited/Known;
        string share=ratio<.01?"不足 1%":ratio>.99&&ratio<1?"超过 99%":$"{ratio*100:0}%";
        string coverage=$"限充记录覆盖 {Time(Limited)}（{share}）。";
        return high+" "+coverage+" "+(Verified<120?"功率记录还不足以判断持续超限充电。":
            $"可核对的 {Time(Verified)}内，"+(Episodes==0?"未观察到持续超限充电。":$"有 {Episodes} 次持续超限充电，共 {Time(Above)}，建议重新读取策略。"));
    }
}

internal sealed partial class Habits
{
    internal ChargeEffects Effects=new();
    internal string Changes="";
}

internal sealed partial class History
{
    internal void SaveMode(DateTimeOffset at,string id,int? cap,string change)
    {
        InvalidateLateWrite(at);
        Run("INSERT INTO charge_modes VALUES($0,$1,$2,$3)",at.ToUniversalTime().ToString("O"),id,cap,change);
    }
    private sealed record LimitMark(DateTimeOffset Time,string Id,int? Cap);
    private Queue<LimitMark> Limits(DateTimeOffset start,DateTimeOffset now,Habits report)
    {
        using var c=db.CreateCommand();
        c.CommandText="SELECT ts,sid,cap,change FROM charge_modes WHERE ts >= $start AND ts <= $now ORDER BY ts,rowid";
        c.Parameters.AddWithValue("$start",start.ToString("O"));
        c.Parameters.AddWithValue("$now",now.ToString("O"));
        using var r=c.ExecuteReader();
        var marks=new Queue<LimitMark>();
        var changes=new List<string>();
        while(r.Read())
        {
            var at=DateTimeOffset.Parse(r.GetString(0),CultureInfo.InvariantCulture);
            marks.Enqueue(new(at,r.GetString(1),r.IsDBNull(2)?null:r.GetInt32(2)));
            if(r.GetString(3).Length>0)changes.Add($"{at.LocalDateTime:MM-dd HH:mm}    {r.GetString(3)}");
        }
        report.Changes=string.Join(Environment.NewLine,changes.AsEnumerable().Reverse().Take(10));
        return marks;
    }
}
