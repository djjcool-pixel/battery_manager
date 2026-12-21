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
    static void Week(History h,int days=3,bool gap=false,bool charging=false,int shift=-1)
    {
        for(int d=0;d<=days;d++)
        {
            var start=new DateTimeOffset(DateTime.Today.AddDays(-d+shift).AddHours(1)).ToUniversalTime();
            int interval=d==0?5:30;
            for(int sec=0;sec<=900;sec+=interval)
                h.Save(new Sample(start.AddSeconds(sec),sec,charging,d==3?72-sec/60:52,charging,
                    (charging?1:-1)*(d==0?15:d==3?30:10),18,gap),"day"+d);
        }
    }
    private static SqliteConnection HoldWriter()
    {
        using(var initialize=new History()){}
        var conn=new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource=Path.Combine(History.Folder,"history.db"),Pooling=false}.ToString());
        conn.Open();
        using var c=conn.CreateCommand();
        c.CommandText="BEGIN IMMEDIATE";
        c.ExecuteNonQuery();
        return conn;
    }
    [STAThread]
    static void Main(string[] args)
    {
        History.Folder=Path.Combine(Path.GetTempPath(),"PowerTrace-QA-"+Guid.NewGuid().ToString("N"));
        if(args.SequenceEqual(new[]{"--check-release"}))
        {
            Console.WriteLine(OfficialRelease.Current+" newer="+(OfficialRelease.Check().GetAwaiter().GetResult()?.Tag??"none"));
            return;
        }
        if(args.SequenceEqual(new[]{"--flex-read"}))
        {
            using var bridge=new FlexBridge();
            Console.WriteLine(bridge.Read().Label);
            return;
        }
        if(args.Length==2&&args[0]=="--signal-test"&&Guid.TryParseExact(args[1],"N",out var session))
        {
            Program.Run(Array.Empty<string>(),@"Local\PowerTrace.QA."+session.ToString("N"),(app,_)=>app.Shutdown(2));
            return;
        }
        if(args.Contains("--tray")&&args.Contains("--show"))
        {
            string sessionId=Guid.NewGuid().ToString("N");
            Program.Run(args,@"Local\PowerTrace.QA."+sessionId,(app,window)=>Residency.Cold(app,window,sessionId));
            return;
        }
        if(Array.IndexOf(args,"--export-benchmark")>=0)
        {
            var start=DateTimeOffset.UnixEpoch;
            var data=Enumerable.Range(0,20160).Select(i=>new Sample(start.AddSeconds(i*30),i*30,false,62,false,-14.5,18)).ToArray();
            foreach(var kind in new[]{"CSV","JSON","Markdown"})
            {
                var events=Array.Empty<PowerEvent>();
                var finding=new Finding("历史范围","样本","模拟");
                Dashboard.RenderPreview(kind,data[..20],events,finding,true,default);
                var clock=System.Diagnostics.Stopwatch.StartNew();
                long before=GC.GetAllocatedBytesForCurrentThread();
                var content=Dashboard.RenderPreview(kind,data,events,finding,true,default);
                var bytes=GC.GetAllocatedBytesForCurrentThread()-before;
                Console.WriteLine($"{kind} {clock.Elapsed.TotalMilliseconds:0.00} ms {bytes} allocated {content.Content.Length} chars");
                clock.Restart();
                before=GC.GetAllocatedBytesForCurrentThread();
                Dashboard.WriteReport(Stream.Null,kind,data,events,finding,true,default);
                bytes=GC.GetAllocatedBytesForCurrentThread()-before;
                Console.WriteLine($"{kind} full {clock.Elapsed.TotalMilliseconds:0.00} ms {bytes} allocated");
            }
            return;
        }
        if(args.Contains("--storage-model"))
        {
            using var history=new History();
            using var conn=new SqliteConnection("Data Source="+Path.Combine(History.Folder,"history.db"));
            conn.Open();
            using var c=conn.CreateCommand();
            c.CommandText="""
                WITH RECURSIVE series(i) AS (SELECT 0 UNION ALL SELECT i+1 FROM series WHERE i<172799)
                INSERT INTO samples SELECT strftime('%Y-%m-%dT%H:%M:%S.0000000+00:00',$start+i*15,'unixepoch'),
                '0123456789abcdef0123456789abcdef',i*15.0+0.123,0,70,0,-10.25,22.13,0 FROM series
                """;
            c.Parameters.AddWithValue("$start",DateTimeOffset.UtcNow.AddDays(-30).ToUnixTimeSeconds());
            c.ExecuteNonQuery();
            double size=Directory.GetFiles(History.Folder,"history.db*").Sum(path=>new FileInfo(path).Length)/1048576d;
            Console.WriteLine($"30 days at 15 s with indexes and WAL: {size:0.00} MiB");
            if(size>=100)throw new Exception("Storage model exceeds budget");
            return;
        }
        if(Array.IndexOf(args,"--benchmark")>=0)
        {
            using var h=new History();
            using var conn=new SqliteConnection("Data Source="+Path.Combine(History.Folder,"history.db"));
            conn.Open();
            using var c=conn.CreateCommand();
            c.CommandText="""
                WITH RECURSIVE series(i) AS (SELECT 0 UNION ALL SELECT i+1 FROM series WHERE i<20159)
                INSERT INTO samples SELECT strftime('%Y-%m-%dT%H:%M:%S.0000000+00:00',$start+i*30,'unixepoch'),
                'fixture',i*30,0,70,0,-10,22,0 FROM series
                """;
            var origin=DateTimeOffset.UtcNow.AddDays(-7).AddMinutes(-2);
            c.Parameters.AddWithValue("$start",origin.ToUnixTimeSeconds());
            c.ExecuteNonQuery();
            for(int pass=0;pass<5;pass++)
            {
                if(pass>0)h.Save(new Sample(origin.AddDays(7).AddSeconds((pass-1)*30),604800+(pass-1)*30,false,70,false,-10,22),"fixture");
                var before=GC.GetAllocatedBytesForCurrentThread();
                var clock=System.Diagnostics.Stopwatch.StartNew();
                var report=h.Learn(DateTime.Today).Report();
                clock.Stop();
                var bytes=GC.GetAllocatedBytesForCurrentThread()-before;
                Console.WriteLine($"pass {pass}  {clock.Elapsed.TotalMilliseconds:0.00} ms  {bytes} bytes");
                if(string.IsNullOrEmpty(report))throw new Exception("Missing report");
            }
            return;
        }
        if(Array.IndexOf(args,"--show")>=0)
        {
            if(args.Contains("--plugged-demo"))
            {
                using var demo=new History();
                var end=DateTimeOffset.UtcNow.AddMinutes(-1);
                for(int i=0;i<=470;i++)
                    demo.Save(new Sample(end.AddSeconds((i-470)*30),i*30,true,98+Math.Min(2,i/30),i<60,i<60?2.2:0,18),"plugged");
                File.WriteAllText(Path.Combine(History.Folder,"preferences.json"),System.Text.Json.JsonSerializer.Serialize(new {Theme="深色"}));
            }
            if(Array.IndexOf(args,"--demo")>=0)
            {
                using var demo=new History();
                Week(demo,shift:0);
                NoticeChecks.Seed(demo);
                if(args.Contains("--health-demo"))
                {
                    var demoBattery=WindowsPower.Read(0,false).Batteries.FirstOrDefault();
                    if(demoBattery?.DesignWh is double design && demoBattery.FullWh is double full)
                        for(int i=0;i<28;i++)
                            demo.SaveHealth(new[]{demoBattery with { FullWh=full+i*design*0.0012 }},DateTimeOffset.UtcNow.AddDays(-i));
                }
                for(int ago=4;ago<=7;ago++)
                {
                    var day=new DateTimeOffset(DateTime.Today.AddDays(-ago).AddHours(11)).ToUniversalTime();
                    for(int sec=0;sec<=ago*240;sec+=30)
                        demo.Save(new Sample(day.AddSeconds(sec),sec,false,74-sec/360,false,ago==5?-19:-10,18),"week"+ago);
                }
                File.WriteAllText(Path.Combine(History.Folder,"preferences.json"),System.Text.Json.JsonSerializer.Serialize(new {Theme="浅色"}));
                var begin=DateTimeOffset.UtcNow.AddHours(-2);
                var sid="fixture";
                demo.Begin(sid,begin);
                demo.Profile(sid,"模拟样例",65);
                for(int i=0;i<=232;i++)
                {
                    bool online=i>=90;
                    demo.Save(new Sample(begin.AddSeconds(i*30),i*30,online,i<90?80-i/3:50+(i-90)/4,online,online?15:-19,40),sid);
                }
                demo.Save(new PowerEvent(begin,0,false,"source"),sid);
                demo.Save(new PowerEvent(begin.AddMinutes(45),2700,true,"source"),sid);
                demo.Save(new PowerEvent(begin.AddMinutes(46),2760,true,"异常 · 供电切换（模拟）"),sid);
                demo.End(sid,begin.AddMinutes(116),"模拟记录");
            }
            using var blocker=Array.IndexOf(args,"--locked")>=0?HoldWriter():null;
            if(args.Contains("--hardware"))
            {
                Directory.CreateDirectory(History.Folder);
                File.WriteAllText(Path.Combine(History.Folder,"preferences.json"),"{\"HardwareRendering\":true}");
            }
            var app=new Application();
            bool simulate=args.Contains("--runtime-demo");
            (Sample,List<Battery>) PhaseSample(double seconds,bool gap)
            {
                var (sample,pack)=ForecastChecks.Simulate(seconds,gap);
                var w=-10-Math.Floor(seconds/5);
                return (sample with {NetW=w},new(){pack[0] with {NetW=w}});
            }
            var w=new Dashboard(args.Contains("--phases")?PhaseSample:simulate?ForecastChecks.Simulate:null,NoticeChecks.Simulated?NoticeChecks.Fake:null)
            {
                Title="PowerTrace · Beta 2 QA"+(args.Contains("--plugged-demo")?" · 接电示例":simulate?" · 模拟放电":args.Contains("--health-demo")?" · 模拟历史":"")
            };
            if(args.Contains("--narrow")){w.Width=w.MinWidth;w.Height=w.MinHeight;}
            blocker?.Dispose();
            var close=new DispatcherTimer{Interval=TimeSpan.FromMinutes(3)};
            close.Tick+=(_,_)=>app.Shutdown(args.Contains("--notice-test")?1:0);
            close.Start();
            if(args.Contains("--notice-test"))NoticeChecks.VerifyNavigation(app,w);
            if(args.Contains("--residency"))Residency.Check(app,w);
            if(args.Contains("--phases"))Residency.Phases(app,w);
            Environment.ExitCode=app.Run(w);
            return;
        }
        var now=DateTimeOffset.UtcNow;
        var eight=Enumerable.Range(0,8).Select(i=>now.AddTicks(i*20000003L)).ToArray();
        foreach(var width in new[]{0,300})
        {
            var (left,right)=Dashboard.PlotBounds(eight[0],eight[^1],14,width);
            Require(eight.Count(at=>at>=left&&at<=right)==8,$"all eight samples at zoom {width}");
        }
        Require(!Insights.SourceChanged(false,null,true)&&!Insights.SourceChanged(true,true,true),"registration and duplicate power events stay idle");
        Require(Insights.SourceChanged(true,true,false)&&Insights.SourceChanged(true,null,true),"actual power transitions trigger tracking");
        WeeklyChecks.Run(Require);
        HealthChecks.Run(Require);
        ForecastChecks.Run(Require);
        ChargeLimitChecks.Run(Require);
        PlanChecks.Run(Require);
        MatchChecks.Run(Require);
        LoginChecks.Run(Require);
        NoticeChecks.Run(Require);
        StorageChecks.Run(Require);
        ExportChecks.Run(Require);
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
        var clipped=Dashboard.WindowRows(rows,rows[2].Time,rows[7].Time);
        Require(clipped.Length==6&&clipped[0]==rows[2]&&clipped[^1]==rows[7],"inclusive history slice");
        Require(Dashboard.WindowRows(rows,now.AddHours(-1),now.AddMinutes(-1)).Length==0,"empty history window");
        Require(ReferenceEquals(rows,Dashboard.WindowRows(rows,now,rows[^1].Time)),"full history does not duplicate array");
        var uneven=new Habits(DateTime.Today);
        for(int d=0;d<=3;d++)
        {
            var t0=new DateTimeOffset(DateTime.Today.AddDays(-d).AddHours(9));
            for(int k=0;k<30;k++)
            {
                var point=new Sample(t0.AddSeconds(k*30),k*30,false,50,false,-new[]{18,4,10,24}[d],8);
                uneven.Add(point,point with {Time=point.Time.AddSeconds(30)});
            }
        }
        Require(uneven.RuntimeReference(8,uneven.Day(0).Date)==null&&uneven.Report().Contains("波动较大")&&!uneven.Report().Contains("偏差较大"),"variable baseline suppresses anomaly and ETA");
        var edges=new[]{new PowerEvent(now.AddSeconds(16),16,false,"source"),new PowerEvent(now.AddSeconds(17),17,true,"source")};
        var t=Insights.Measure(rows,edges);
        Require(t.Seconds==110&&t.Switches==1&&Math.Abs(t.Input-110/120d)<0.0001,"energy excludes power interruptions");
        Require(Insights.Measure(rows.Select(x=>x with{Gap=true}).ToArray(),edges).Input==0,"no fabricated energy across gaps");
        Require(Insights.Charges(rows,edges).Split('\n').Length==2,"split charging intervals");
        Require(Insights.Interval(false,false,false,true,true)==30&&Insights.Interval(false,false,true,false,false)==2,"adaptive intervals");
        var pack=new List<Battery>{new(1,30,30,60,65,null,12000)};
        Require(Insights.Predict(rows,pack,100,null).Contains("1 小时"),"charge forecast");
        var draining=rows.Select(x=>x with {Ac=false,Charging=false,NetW=-10}).ToArray();
        var change=new[]{new PowerEvent(rows[1].Time,10,true,"source")};
        var plug=Insights.Measure(new[]{draining[0],rows[1]},change);
        Require(plug.Starts==1&&plug.Seconds==0&&plug.Input==0,"plug-in starts charge without interpolating energy");
        Require(Insights.Measure(new[]{draining[0],rows[1] with {Gap=true}},change).Starts==0,"no invented start across a gap");
        Require(Insights.Predict(draining,pack,80,null).Contains("3 小时"),"runtime prediction");
        Require(Insights.Predict(rows,new(),80,null).Contains("不足"),"missing capacity");
        var recentDay=DateTime.Today.AddDays(-1);
        var supplemental=new Habits(recentDay);
        var anchor=new DateTimeOffset(recentDay.AddHours(10));
        for(int k=0;k<5;k++)
        {
            var point=new Sample(anchor.AddSeconds(30*k),30*k,true,80,false,-5,12);
            supplemental.Add(point,point with{Time=point.Time.AddSeconds(30)});
        }
        Require(supplemental.Report().Contains("接电时电池也在供电"),"surface AC discharge even without baseline");
        var moving=new Sample(anchor,0,true,60,false,-12,null);
        for(int k=0;k<=3;k++)reopened.Save(moving with{Time=anchor.AddSeconds(k*30),Seconds=k*30},"rolling");
        var partial=reopened.Learn(recentDay);
        reopened.Save(moving with{Time=anchor.AddSeconds(120),Seconds=120},"rolling");
        var advanced=reopened.Learn(recentDay);
        Require(!partial.Report().Contains("接电时电池也在供电")&&advanced.Report().Contains("接电时电池也在供电"),"incremental AC discharge without CPU and immutable earlier report");
        using(var peer=new History())
        {
            Require(peer.Learn(recentDay).Report()==advanced.Report(),"incremental matches full scan");
            peer.Save(new PowerEvent(anchor.AddSeconds(102),102,null,"sleep"),"rolling");
            Require(!reopened.Learn(recentDay).Report().Contains("接电时电池也在供电"),"external update invalidates checkpoint");
        }
        reopened.Clear();
        Require(reopened.Learn(recentDay).Report().Contains("正在记录"),"clear invalidates checkpoint");
        Week(reopened,2);
        Require(reopened.Learn(DateTime.Today.AddDays(-1)).RuntimeReference(18,DateTime.Today.AddDays(-1))==null,"two days insufficient");
        reopened.Clear();
        Week(reopened);
        var learned=reopened.Learn(DateTime.Today.AddDays(-1));
        Require(learned.RuntimeReference(18,recentDay)?.Watts==10&&learned.RuntimeReference(65,recentDay)==null,"prior daily median matched by CPU");
        Require(learned.Report().Contains("高 50%")&&learned.Report().Contains("偏差较大"),"personal change and unusual hour");
        var nextDay=reopened.Learn(recentDay.AddDays(1));
        Require(nextDay.Day(1)==learned.Day(0)&&nextDay.Day(0).Duration==0,"new local day rolls yesterday into weekly report");
        reopened.Save(new PowerEvent(new DateTimeOffset(recentDay.AddHours(1).AddMinutes(5)).ToUniversalTime(),300,null,"resume"),"day0");
        using(var peer=new History())
            Require(peer.Learn(recentDay).Report()==reopened.Learn(recentDay).Report(),"backdated local event invalidates checkpoint");
        reopened.Clear();
        Week(reopened,3,true);
        Require(reopened.Learn(DateTime.Today.AddDays(-1)).RuntimeReference(18,DateTime.Today.AddDays(-1))==null,"breaks excluded");
        reopened.Clear();
        Week(reopened,3,false,true);
        var plugged=reopened.Learn(DateTime.Today.AddDays(-1));
        Require(plugged.RuntimeReference(18,recentDay)==null&&plugged.Report().Contains("充电速度"),"separate charging history");
        reopened.Clear();
        using var queue=new StoreQueue(_=>throw new Exception("unexpected queue failure"));
        queue.Post(()=>reopened.Begin("beta",now));
        queue.Post(()=>reopened.Profile("beta","TEST_ONLY",65));
        foreach(var row in rows)queue.Post(()=>reopened.Save(row,"beta"));
        queue.Post(()=>reopened.End("beta",rows[^1].Time,"test"));
        var saved=queue.Query(()=>reopened.Read(now.AddSeconds(-1),now.AddMinutes(3),"beta")).GetAwaiter().GetResult();
        Require(saved.Samples.Length==13&&saved.Sessions.Any(s=>s.Profile=="TEST_ONLY"&&s.Rating==65),"FIFO archive and profile");
        foreach(var format in new[]{"CSV","JSON","Markdown"})
        {
            string payload=Dashboard.RenderPreview(format,saved.Samples,new[]{new PowerEvent(now,0,true,"用户标记")},new Finding("正常","观察","提示"),true,default).Content;
            Require(!payload.Contains("用户标记")&&!payload.Contains("TEST_ONLY")&&!payload.Contains(now.ToString("yyyy-MM-dd")),format+" private export");
        }
        queue.Query(()=>{reopened.Clear();return true;}).GetAwaiter().GetResult();
        Require(reopened.Read(now.AddDays(-1),now.AddDays(1)).Samples.Length==0,"clear queue barrier");
    }
}
