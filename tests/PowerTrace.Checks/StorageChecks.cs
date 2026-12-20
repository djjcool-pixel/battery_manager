using System;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace PowerTrace;

internal static class StorageChecks
{
    internal static void Run(Action<bool,string> require)
    {
        var root=History.Folder;
        try
        {
            History.Folder=Path.Combine(root,"invalid");
            Directory.CreateDirectory(History.Folder);
            var bad=Path.Combine(History.Folder,"history.db");
            var original=System.Text.Encoding.UTF8.GetBytes("invalid synthetic file "+new string('Z',8192));
            File.WriteAllBytes(bad,original);
            try {using var invalid=new History();throw new Exception("invalid db accepted");}
            catch(SqliteException ex)
            {
                require(History.ExplainFailure(ex).Contains("格式异常"),"corruption has actionable error");
            }
            using(var exclusive=File.Open(bad,FileMode.Open,FileAccess.Read,FileShare.None))
                require(exclusive.Length==original.Length,"failed open closes connection");
            require(File.ReadAllBytes(bad).SequenceEqual(original),"invalid database unchanged");

            History.Folder=Path.Combine(root,"atomic");
            using var h=new History();
            using var other=new SqliteConnection(new SqliteConnectionStringBuilder {
                DataSource=Path.Combine(History.Folder,"history.db"),Pooling=false}.ToString());
            other.Open();
            using var command=other.CreateCommand();
            void Exec(string sql){command.CommandText=sql;command.ExecuteNonQuery();}
            long Count(string table){command.CommandText="SELECT count(*) FROM "+table;return (long)command.ExecuteScalar()!;}
            void Reject(string operation,Action action)
            {
                Exec($"CREATE TRIGGER fail BEFORE {operation} BEGIN SELECT RAISE(ABORT,'synthetic'); END;");
                try{action();throw new Exception("failure did not fire");}
                catch(SqliteException ex) when(ex.SqliteErrorCode==19){}
                finally{Exec("DROP TRIGGER fail");}
            }
            var t=DateTimeOffset.UtcNow.AddDays(-20).Date.AddHours(10);
            var start=new DateTimeOffset(t,TimeSpan.Zero);
            Sample At(int seconds)=>new(start.AddSeconds(seconds),seconds,true,60,true,20,10);
            Reject("INSERT ON profiles",()=>h.StartSession("x",start,"demo",60));
            require(Count("sessions")==0,"profile failure rolls back session");
            h.StartSession("x",start,"demo",60);
            h.SaveReading(At(0),"x",null);
            Reject("INSERT ON daily",()=>h.SaveReading(At(5),"x",At(0)));
            require(Count("samples")==1&&Count("daily")==0,"failed aggregate rolls back sample");
            h.SaveReading(At(10),"x",At(5));
            require(h.Read(start,start.AddMinutes(1)).Samples.Last().Gap&&Count("daily")==0,"recovery preserves missing interval");
            h.SaveReading(At(15),"x",At(10));
            require(Count("samples")==3&&Count("daily")==1,"next interval commits normally");
            Reject("DELETE ON samples",()=>h.Prune());
            require(Count("profiles")==1&&Count("samples")==3,"pruning rollback");
            Reject("DELETE ON sessions",h.Clear);
            require(Count("samples")==3&&Count("profiles")==1&&Count("daily")==1,"all tables survive aborted clear");
            using(var tx=other.BeginTransaction())
            {
                try{h.SaveReading(At(20),"x",At(15));throw new Exception("expected writer lock");}
                catch(SqliteException ex){require(History.ExplainFailure(ex).Contains("正忙"),"busy database reported");}
                tx.Rollback();
            }
            h.CheckAccess();
            require(Count("samples")==3&&Count("sessions")==1,"retry probe leaves history untouched");
            h.SaveReading(At(25),"x",At(20));
            require(Count("samples")==4&&h.Read(start,start.AddMinutes(1)).Samples.Last().Gap,"write recovers after lock");
            require(History.ExplainFailure(new SqliteException("synthetic",13)).Contains("空间不足"),"disk full classification");
            using var entered=new ManualResetEventSlim();
            using var resume=new ManualResetEventSlim();
            int finished=0;
            using(var queue=new StoreQueue(_=>throw new Exception("worker failed")))
            {
                queue.Post(()=>{entered.Set();resume.Wait(TimeSpan.FromSeconds(5));});
                try
                {
                    if(!entered.Wait(TimeSpan.FromSeconds(3)))throw new Exception("worker not scheduled");
                    for(int i=0;i<512;i++)queue.Post(()=>finished++);
                    try{queue.Post(()=>{});throw new Exception("unbounded queue");}
                    catch(InvalidOperationException ex){require(ex.Message.Contains("已满"),"queue saturation signalled");}
                }
                finally{resume.Set();}
            }
            require(finished==512,"shutdown drains accepted writes");
        }
        finally{History.Folder=root;}
    }
}
