using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace PowerTrace;
internal sealed partial class History : IDisposable
{
    private readonly SqliteConnection db;
    internal static string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"PowerTrace");
    internal History()
    {
        Directory.CreateDirectory(Folder);
        db=new(new SqliteConnectionStringBuilder{DataSource=Path.Combine(Folder,"history.db"),DefaultTimeout=1,Pooling=false}.ToString());
        try
        {
            db.Open();
            Run("PRAGMA journal_mode=WAL");
            Atomic(()=>Run("""
          CREATE TABLE IF NOT EXISTS profiles(sid TEXT PRIMARY KEY,label TEXT,rating REAL);
          CREATE TABLE IF NOT EXISTS charge_modes(ts TEXT,sid TEXT,cap INTEGER,change TEXT);
          CREATE INDEX IF NOT EXISTS charge_ts ON charge_modes(ts);
          CREATE TABLE IF NOT EXISTS notices(ts TEXT,kind TEXT,message TEXT);
          CREATE TABLE IF NOT EXISTS daily(day TEXT PRIMARY KEY,charged REAL,spent REAL,seconds REAL,online REAL);
          CREATE TABLE IF NOT EXISTS samples(ts TEXT NOT NULL, sid TEXT NOT NULL, sec REAL NOT NULL, ac INTEGER, pct INTEGER, charging INTEGER NOT NULL, watts REAL, cpu REAL, gap INTEGER NOT NULL);
          CREATE INDEX IF NOT EXISTS samples_ts ON samples(ts);
          CREATE TABLE IF NOT EXISTS events(ts TEXT NOT NULL, sid TEXT NOT NULL, sec REAL NOT NULL, ac INTEGER, kind TEXT NOT NULL);
          CREATE INDEX IF NOT EXISTS events_ts ON events(ts);
          CREATE TABLE IF NOT EXISTS health(day TEXT NOT NULL, battery INTEGER NOT NULL, full REAL NOT NULL, design REAL NOT NULL, PRIMARY KEY(day,battery));
          CREATE TABLE IF NOT EXISTS sessions(id TEXT PRIMARY KEY, started TEXT NOT NULL, finished TEXT, summary TEXT);
          CREATE INDEX IF NOT EXISTS samples_sid ON samples(sid,ts);
          CREATE INDEX IF NOT EXISTS events_sid ON events(sid,ts);
          UPDATE sessions SET finished=COALESCE((SELECT MAX(ts) FROM samples WHERE sid=sessions.id),started),
             summary='中断 · 上次未正常结束' WHERE finished IS NULL;
          """));
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }
    private SqliteTransaction? transaction;
    private void Atomic(Action write)
    {
        using var tx=db.BeginTransaction();
        transaction=tx;
        try
        {
            write();
            tx.Commit();
        }
        finally {transaction=null;}
    }
    // Exercise the writer lock without adding records or changing the retention policy.
    internal void CheckAccess()
    {
        using var tx=db.BeginTransaction();
        using var c=db.CreateCommand();
        c.Transaction=tx;
        c.CommandText="SELECT ts FROM samples ORDER BY ts DESC LIMIT 1";
        c.ExecuteScalar();
        tx.Rollback();
    }

    internal void StartSession(string id,DateTimeOffset at,string label,double? rating)
        =>Atomic(()=>{Begin(id,at);Profile(id,label,rating);});

    private bool lostInterval;
    private (string Id,DateTime Day,int? Cap)? observed;
    internal void SaveReading(Sample current,string id,Sample? prior,int? cap=null)
    {
        // Do not interpolate across a failed commit, even on an immediate retry.
        var row=lostInterval?current with {Gap=true}:current;
        lostInterval=true;
        var key=(id,current.Time.LocalDateTime.Date,cap);
        bool mark=observed!=key&&(cap!=null||observed?.Cap!=null);
        if(!mark&&(prior==null||row.Gap))Save(row,id);
        else Atomic(()=>{
            if(mark)SaveMode(row.Time,id,cap,"");
            Save(row,id);
            if(prior!=null&&!row.Gap)Accumulate(prior,row);
        });
        observed=key;
        lostInterval=false;
    }

    internal static string ExplainFailure(Exception error)=>error switch
    {
        SqliteException {SqliteErrorCode:5 or 6}=>"数据库正忙，请稍后再试",
        SqliteException {SqliteErrorCode:11 or 26}=>"数据库格式异常，请保留原文件并检查备份",
        SqliteException {SqliteErrorCode:13}=>"磁盘空间不足，请检查可用空间",
        SqliteException {SqliteErrorCode:8 or 14} or UnauthorizedAccessException=>"无法访问本地数据目录，请检查写入权限",
        SqliteException {SqliteErrorCode:10} or IOException=>"存储设备读写失败，请检查磁盘",
        InvalidOperationException=>"本地记录队列不可用",
        _=>"本地存储异常（"+error.GetType().Name+"）"
    };
    private void Run(string sql,params object?[] values)
    {
        using var c=db.CreateCommand();c.Transaction=transaction;c.CommandText=sql;
        for(var i=0;i<values.Length;i++) c.Parameters.AddWithValue("$"+i,values[i]??DBNull.Value);
        c.ExecuteNonQuery();
    }
    internal void Save(Sample x,string sid)
    {
        InvalidateLateWrite(x.Time);
        Run("INSERT INTO samples VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8)",x.Time.ToUniversalTime().ToString("O"),sid,x.Seconds,x.Ac,x.Percent,x.Charging,x.NetW,x.Cpu,x.Gap);
    }
    internal void Save(PowerEvent x,string sid)
    {
        InvalidateLateWrite(x.Time);
        Run("INSERT INTO events VALUES($0,$1,$2,$3,$4)",x.Time.ToUniversalTime().ToString("O"),sid,x.Seconds,x.Ac,x.Kind);
    }
    internal void SaveHealth(IEnumerable<Battery> values,DateTimeOffset? sampleTime=null)
    {
        var day=(sampleTime??DateTimeOffset.UtcNow).UtcDateTime.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);
        foreach(var b in values.Where(b=>b.DesignWh is double design && b.FullWh is double full && HealthReview.Valid(full,design)))
            Run("INSERT OR IGNORE INTO health VALUES($0,$1,$2,$3)",day,b.Slot,b.FullWh,b.DesignWh);
    }
    internal List<(string Day,int Slot,double Full,double Design)> ReadHealth()
    {
        using var c=db.CreateCommand();c.CommandText="SELECT day,battery,full,design FROM health ORDER BY day DESC LIMIT 1440";
        using var r=c.ExecuteReader();var result=new List<(string,int,double,double)>();
        while(r.Read()) result.Add((r.GetString(0),r.GetInt32(1),r.GetDouble(2),r.GetDouble(3)));
        return result;
    }
    internal void Begin(string id,DateTimeOffset start)=>Run("INSERT INTO sessions(id,started) VALUES($0,$1)",id,start.ToString("O"));
    internal void End(string id,DateTimeOffset end,string summary) =>
        Run("INSERT INTO sessions(id,started,finished,summary) VALUES($0,COALESCE((SELECT MIN(ts) FROM samples WHERE sid=$0),$1),$1,$2) ON CONFLICT(id) DO UPDATE SET finished=$1,summary=$2",id,end.ToString("O"),summary);
    internal void Prune(int days=14)=>Atomic(()=>
    {
        checkpoint=null;
        var cutoff=DateTimeOffset.UtcNow.AddDays(-days).ToString("O");
        Run("DELETE FROM charge_modes WHERE ts<$0; DELETE FROM notices WHERE ts<$0; DELETE FROM profiles WHERE sid IN (SELECT id FROM sessions WHERE started<$0); DELETE FROM daily WHERE day<$1;",cutoff,DateTime.UtcNow.AddDays(-180).ToString("yyyy-MM-dd"));
        Run("DELETE FROM samples WHERE ts<$0; DELETE FROM events WHERE ts<$0; DELETE FROM sessions WHERE started<$0;",cutoff);
        Run("DELETE FROM health WHERE day<$0",DateTimeOffset.UtcNow.AddDays(-180).ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture));
    });
    internal void Clear()=>Atomic(()=>
    {
        checkpoint=null;
        observed=null;
        Run("DELETE FROM charge_modes; DELETE FROM daily; DELETE FROM profiles; DELETE FROM notices; DELETE FROM samples; DELETE FROM events; DELETE FROM health; DELETE FROM sessions;");
    });
    public void Dispose()=>db.Dispose();
}
