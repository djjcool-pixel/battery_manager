using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace PowerTrace;

// A single consumer owns the connection after startup. A clear or query is a FIFO barrier.
internal sealed class StoreQueue : IDisposable
{
    readonly Channel<Action> work=Channel.CreateBounded<Action>(new BoundedChannelOptions(512){SingleReader=true});
    readonly Task worker;
    internal StoreQueue(Action<string> error)
    {
        worker=Task.Run(async ()=>{
            await foreach(var action in work.Reader.ReadAllAsync())
            {
                try {action();}
                catch(Exception ex){error(ex.GetType().Name);}
            }
        });
    }
    internal void Post(Action action)
    {
        if(!work.Writer.TryWrite(action))throw new InvalidOperationException("数据库队列已满");
    }
    internal Task<T> Query<T>(Func<T> f)
    {
        var result=new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(()=>{try{result.SetResult(f());}catch(Exception e){result.SetException(e);}});
        return result.Task;
    }
    public void Dispose(){work.Writer.TryComplete();worker.GetAwaiter().GetResult();}
}

internal sealed record Session(string Id,DateTimeOffset Time,string Title,string Profile,double? Rating)
{
    public override string ToString()=>$"{Time.LocalDateTime:MM-dd HH:mm:ss}   {Title}   {Profile} "+(Rating is double r?$"{r} W 额定":"");
}
internal sealed record Archive(Sample[] Samples,PowerEvent[] Events,Session[] Sessions,string[] Notices);
internal sealed partial class History
{
    internal void Profile(string id,string label,double? rated)=>Run("INSERT OR REPLACE INTO profiles VALUES($0,$1,$2)",id,label,rated);
    internal void Notice(string kind,string message)=>Run("INSERT INTO notices VALUES($0,$1,$2)",DateTimeOffset.UtcNow.ToString("O"),kind,message);
    internal double? TypicalDischarge(double? cpu)
    {
        using var c=db.CreateCommand();
        c.CommandText="SELECT CASE WHEN count(*)>=12 THEN avg(-watts) END FROM samples WHERE ts>= $from AND gap=0 AND ac=0 AND watts < -1 AND abs(cpu-$cpu)<15";
        c.Parameters.AddWithValue("$from",DateTimeOffset.UtcNow.AddDays(-7).ToString("O"));
        c.Parameters.AddWithValue("$cpu",(object?)cpu??DBNull.Value);
        return c.ExecuteScalar() as double?;
    }
    internal Archive Read(DateTimeOffset from,DateTimeOffset until,string? id=null)
    {
        using var c=db.CreateCommand();
        c.Parameters.AddWithValue("$from",from.ToUniversalTime().ToString("O"));
        c.Parameters.AddWithValue("$until",until.ToUniversalTime().ToString("O"));
        if(id!=null)c.Parameters.AddWithValue("$sid",id);
        string where=id==null?" WHERE ts >= $from AND ts < $until":" WHERE sid=$sid";
        var rows=new List<Sample>();
        var events=new List<PowerEvent>();
        var sessions=new List<Session>();
        var notices=new List<string>();
        c.CommandText="SELECT ts,sec,ac,pct,charging,watts,cpu,gap,sid FROM samples"+where+" ORDER BY ts,rowid";
        string? prev=null;
        using(var r=c.ExecuteReader())
        while(r.Read())
        {
            string key=r.GetString(8);
            rows.Add(new(DateTimeOffset.Parse(r.GetString(0)),r.GetDouble(1),r.IsDBNull(2)?null:r.GetBoolean(2),
                r.IsDBNull(3)?null:r.GetInt32(3),r.GetBoolean(4),r.IsDBNull(5)?null:r.GetDouble(5),
                r.IsDBNull(6)?null:r.GetDouble(6),r.GetBoolean(7)||prev!=null&&prev!=key));
            prev=key;
        }
        c.CommandText="SELECT ts,sec,ac,kind FROM events"+where+" ORDER BY ts,rowid";
        using(var r=c.ExecuteReader())
        while(r.Read())events.Add(new(DateTimeOffset.Parse(r.GetString(0)),r.GetDouble(1),r.IsDBNull(2)?null:r.GetBoolean(2),r.GetString(3)));
        c.CommandText="SELECT id,started,summary,label,rating FROM sessions LEFT JOIN profiles ON id=sid WHERE finished IS NOT NULL AND started >= $from AND started < $until ORDER BY started DESC";
        using(var r=c.ExecuteReader())
        while(r.Read())sessions.Add(new(r.GetString(0),DateTimeOffset.Parse(r.GetString(1)),r.IsDBNull(2)?"未完成":r.GetString(2),r.IsDBNull(3)?"":r.GetString(3),r.IsDBNull(4)?null:r.GetDouble(4)));
        c.CommandText="SELECT ts,kind,message FROM notices WHERE ts >= $from AND ts < $until ORDER BY ts DESC LIMIT 100";
        using(var r=c.ExecuteReader())
        while(r.Read())notices.Add($"{DateTimeOffset.Parse(r.GetString(0)).LocalDateTime:MM-dd HH:mm}   {r.GetString(1)}   {r.GetString(2)}");
        return new(rows.ToArray(),events.ToArray(),sessions.ToArray(),notices.ToArray());
    }
    internal string[] RecentNotices()
    {
        using var c=db.CreateCommand();c.CommandText="SELECT ts,kind,message FROM notices ORDER BY ts DESC LIMIT 100";
        var rows=new List<string>();
        using var r=c.ExecuteReader();
        while(r.Read())rows.Add($"{DateTimeOffset.Parse(r.GetString(0)).LocalDateTime:MM-dd HH:mm}   {r.GetString(1)}   {r.GetString(2)}");
        return rows.ToArray();
    }
    internal long Bytes()=>Directory.GetFiles(Folder,"history.db*").Sum(f=>new FileInfo(f).Length);
    internal void Accumulate(Sample a,Sample b)
    {
        if(a.Time.UtcDateTime.Date!=b.Time.UtcDateTime.Date)return;
        var t=Insights.Measure(new[]{a,b},Array.Empty<PowerEvent>());
        if(t.Known<=0)return;
        Run("INSERT INTO daily VALUES($0,$1,$2,$3,$4) ON CONFLICT(day) DO UPDATE SET charged=charged+$1,spent=spent+$2,seconds=seconds+$3,online=online+$4",
            b.Time.UtcDateTime.ToString("yyyy-MM-dd"),t.Input,t.Output,t.Known,t.Online);
    }
    internal string Days(double? capacity)
    {
        using var c=db.CreateCommand();
        c.CommandText="SELECT day,charged,spent,seconds,online FROM daily ORDER BY day DESC LIMIT 30";
        using var r=c.ExecuteReader();
        double spent=0;
        var lines=new List<string>();
        while(r.Read())
        {
            spent+=r.GetDouble(2);
            lines.Add($"{r.GetString(0)}    +{r.GetDouble(1):0.00} / −{r.GetDouble(2):0.00} Wh    有效 {r.GetDouble(3)/3600:0.00} h    接电 {r.GetDouble(4)/3600:0.00} h");
        }
        if(lines.Count==0)return "等待连续功率样本";
        return (capacity>0?$"按当前满充容量折算约 {spent/capacity:0.00} 次等效循环（仅以下记录，非硬件计数）\n":"")+string.Join("\n",lines);
    }
}
