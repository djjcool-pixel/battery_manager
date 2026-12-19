using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;

namespace PowerTrace;

internal static class Checks
{
    [STAThread]
    static void Main(string[] args)
    {
        History.Folder=Path.Combine(Path.GetTempPath(),"PowerTrace-QA-"+Guid.NewGuid().ToString("N"));
        if(Array.IndexOf(args,"--show")>=0)
        {
            if(Array.IndexOf(args,"--demo")>=0)
            {
                using var demo=new History();
                var begin=DateTimeOffset.UtcNow.AddHours(-2);
                var sid="fixture";
                demo.Begin(sid,begin);
                demo.Profile(sid,"模拟样例",65);
                for(int i=0;i<=232;i++)
                {
                    bool online=i>=90;
                    demo.Save(new Sample(begin.AddSeconds(i*30),i*30,online,i<90?80-i/3:50+(i-90)/4,online,online?15:-19,15),sid);
                }
                demo.Save(new PowerEvent(begin,0,false,"source"),sid);
                demo.Save(new PowerEvent(begin.AddMinutes(45),2700,true,"source"),sid);
                demo.Save(new PowerEvent(begin.AddMinutes(46),2760,true,"异常 · 供电切换（模拟）"),sid);
                demo.End(sid,begin.AddMinutes(116),"模拟记录");
            }
            var app=new Application();
            var w=new Dashboard {Title="PowerTrace · Beta 1 QA"};
            var close=new DispatcherTimer{Interval=TimeSpan.FromMinutes(3)};
            close.Tick+=(_,_)=>app.Shutdown();
            close.Start();
            app.Run(w);
            return;
        }
        var now=DateTimeOffset.UtcNow;
        var eight=Enumerable.Range(0,8).Select(i=>now.AddTicks(i*20000003L)).ToArray();
        foreach(var width in new[]{0,300})
        {
            var (left,right)=Dashboard.PlotBounds(eight[0],eight[^1],14,width);
            Require(eight.Count(at=>at>=left&&at<=right)==8,$"all eight samples at zoom {width}");
        }
        using(var h=new History())
        {
            h.Begin("lost",now);
            h.Begin("expired",now.AddDays(-16));
            h.End("recovered",now,"complete");
            h.Prune();
        }
        using var reopened=new History();
        using var db=new SqliteConnection("Data Source="+Path.Combine(History.Folder,"history.db"));
        db.Open();
        using var sql=db.CreateCommand();
        sql.CommandText="SELECT count(*) FROM sessions WHERE finished IS NOT NULL AND id IN ('lost','recovered')";
        if((long)sql.ExecuteScalar()! != 2)throw new Exception("incomplete sessions");
        sql.CommandText="SELECT count(*) FROM sessions";
        if((long)sql.ExecuteScalar()! != 2)throw new Exception("retention");
        Console.WriteLine("PASS SQLite recovery and retention");
        foreach(var conflict in new[]{false,true})
        {
            var original=new PowerPlans.Value(Guid.NewGuid(),0,3600);
            var current=original;
            int writes=0;
            try
            {
                PowerPlans.ApplyChecked(original,600,_=>current,(_,seconds)=>{
                    writes++;current=current with { Seconds=seconds };
                },()=>original.Scheme,_=>{
                    if(writes==1)
                    {
                        if(conflict)current=current with {Seconds=1200};
                        throw new InvalidOperationException("simulated failure");
                    }
                });
                throw new Exception("verification failure ignored");
            }
            catch(InvalidOperationException)
            {
                if(writes!=(conflict?1:2)||current.Seconds!=(conflict?1200:3600))
                    throw new Exception("unsafe rollback");
            }
        }
        Console.WriteLine("PASS simulated rollback and conflict");
        static void Require(bool condition,string name)
        {
            if(!condition)throw new Exception(name);
            Console.WriteLine("PASS "+name);
        }
        var rows=Enumerable.Range(0,13).Select(i=>new Sample(now.AddSeconds(i*10),i*10,true,50,true,30,8)).ToArray();
        var edges=new[]{new PowerEvent(now.AddSeconds(16),16,false,"source"),new PowerEvent(now.AddSeconds(17),17,true,"source")};
        var t=Insights.Measure(rows,edges);
        Require(t.Seconds==110&&t.Switches==1&&Math.Abs(t.Input-110/120d)<0.0001,"energy excludes power interruptions");
        Require(Insights.Measure(rows.Select(x=>x with{Gap=true}).ToArray(),edges).Input==0,"no fabricated energy across gaps");
        Require(Insights.Charges(rows,edges).Split('\n').Length==2,"split charging intervals");
        Require(Insights.Interval(false,false,false,true,true)==30&&Insights.Interval(false,false,true,false,false)==2,"adaptive intervals");
        var pack=new List<Battery>{new(1,30,30,60,65,null,12000)};
        Require(Insights.Predict(rows,pack,80,null).Contains("1 小时"),"charge forecast");
        var draining=rows.Select(x=>x with {Ac=false,Charging=false,NetW=-10}).ToArray();
        var change=new[]{new PowerEvent(rows[1].Time,10,true,"source")};
        var plug=Insights.Measure(new[]{draining[0],rows[1]},change);
        Require(plug.Starts==1&&plug.Seconds==0&&plug.Input==0,"plug-in starts charge without interpolating energy");
        Require(Insights.Measure(new[]{draining[0],rows[1] with {Gap=true}},change).Starts==0,"no invented start across a gap");
        Require(Insights.Predict(draining,pack,80,10).Contains("3 小时"),"runtime prediction");
        Require(Insights.Predict(rows,new(),80,null).Contains("不足"),"missing capacity");
        using var queue=new StoreQueue(_=>throw new Exception("unexpected queue failure"));
        queue.Post(()=>reopened.Begin("beta",now));
        queue.Post(()=>reopened.Profile("beta","TEST_ONLY",65));
        foreach(var row in rows)queue.Post(()=>reopened.Save(row,"beta"));
        queue.Post(()=>reopened.End("beta",rows[^1].Time,"test"));
        var saved=queue.Query(()=>reopened.Read(now.AddSeconds(-1),now.AddMinutes(3),"beta")).GetAwaiter().GetResult();
        Require(saved.Samples.Length==13&&saved.Sessions.Any(s=>s.Profile=="TEST_ONLY"&&s.Rating==65),"FIFO archive and profile");
        foreach(var format in new[]{"CSV","JSON","Markdown"})
        {
            string payload=Dashboard.Serialize(format,saved.Samples,new[]{new PowerEvent(now,0,true,"用户标记")},new Finding("正常","观察","提示"),true);
            Require(!payload.Contains("用户标记")&&!payload.Contains("TEST_ONLY")&&!payload.Contains(now.ToString("yyyy-MM-dd")),format+" private export");
        }
        queue.Query(()=>{reopened.Clear();return true;}).GetAwaiter().GetResult();
        Require(reopened.Read(now.AddDays(-1),now.AddDays(1)).Samples.Length==0,"clear queue barrier");
    }
}
