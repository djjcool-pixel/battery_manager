using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace PowerTrace;
internal sealed class History : IDisposable
{
    private readonly SqliteConnection db;
    internal static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"PowerTrace");
    internal History()
    {
        Directory.CreateDirectory(Folder);
        db=new(new SqliteConnectionStringBuilder{DataSource=Path.Combine(Folder,"history.db")}.ToString());
        db.Open();
        Run("""
          PRAGMA journal_mode=WAL;
          CREATE TABLE IF NOT EXISTS samples(ts TEXT NOT NULL, sid TEXT NOT NULL, sec REAL NOT NULL, ac INTEGER, pct INTEGER, charging INTEGER NOT NULL, watts REAL, cpu REAL, gap INTEGER NOT NULL);
          CREATE INDEX IF NOT EXISTS samples_ts ON samples(ts);
          CREATE TABLE IF NOT EXISTS events(ts TEXT NOT NULL, sid TEXT NOT NULL, sec REAL NOT NULL, ac INTEGER, kind TEXT NOT NULL);
          CREATE INDEX IF NOT EXISTS events_ts ON events(ts);
          CREATE TABLE IF NOT EXISTS health(day TEXT NOT NULL, battery INTEGER NOT NULL, full REAL NOT NULL, design REAL NOT NULL, PRIMARY KEY(day,battery));
          CREATE TABLE IF NOT EXISTS sessions(id TEXT PRIMARY KEY, started TEXT NOT NULL, finished TEXT, summary TEXT);
          """);
    }
    private void Run(string sql,params object?[] values)
    {
        using var c=db.CreateCommand();c.CommandText=sql;
        for(var i=0;i<values.Length;i++) c.Parameters.AddWithValue("$"+i,values[i]??DBNull.Value);
        c.ExecuteNonQuery();
    }
    internal void Save(Sample x,string sid)=>Run("INSERT INTO samples VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8)",x.Time.ToString("O"),sid,x.Seconds,x.Ac,x.Percent,x.Charging,x.NetW,x.Cpu,x.Gap);
    internal void Save(PowerEvent x,string sid)=>Run("INSERT INTO events VALUES($0,$1,$2,$3,$4)",x.Time.ToString("O"),sid,x.Seconds,x.Ac,x.Kind);
    internal void SaveHealth(IEnumerable<Battery> values)
    {
        foreach(var b in values.Where(b=>b.DesignWh is >0 && b.FullWh is >0))
            Run("INSERT OR IGNORE INTO health VALUES($0,$1,$2,$3)",DateTimeOffset.UtcNow.ToString("yyyy-MM-dd"),b.Slot,b.FullWh,b.DesignWh);
    }
    internal List<(string Day,int Slot,double Full,double Design)> ReadHealth()
    {
        using var c=db.CreateCommand();c.CommandText="SELECT day,battery,full,design FROM health ORDER BY day DESC LIMIT 90";
        using var r=c.ExecuteReader();var result=new List<(string,int,double,double)>();
        while(r.Read()) result.Add((r.GetString(0),r.GetInt32(1),r.GetDouble(2),r.GetDouble(3)));
        return result;
    }
    internal void Begin(string id,DateTimeOffset start)=>Run("INSERT INTO sessions(id,started) VALUES($0,$1)",id,start.ToString("O"));
    internal void End(string id,DateTimeOffset end,string summary)=>Run("UPDATE sessions SET finished=$0, summary=$1 WHERE id=$2",end.ToString("O"),summary,id);
    internal void Prune()
    {
        var cutoff=DateTimeOffset.UtcNow.AddDays(-14).ToString("O");
        Run("DELETE FROM samples WHERE ts<$0; DELETE FROM events WHERE ts<$0; DELETE FROM sessions WHERE started<$0;",cutoff);
        Run("DELETE FROM health WHERE day<$0",DateTimeOffset.UtcNow.AddDays(-180).ToString("yyyy-MM-dd"));
    }
    internal void Clear()=>Run("DELETE FROM samples; DELETE FROM events; DELETE FROM health; DELETE FROM sessions;");
    internal static string Csv(IEnumerable<Sample> samples)
    {
        string F(double? v)=>v?.ToString("0.###",CultureInfo.InvariantCulture)??"";
        return "utc,seconds,ac,percent,charging,battery_net_w,cpu_percent,gap\r\n" +
            string.Join("\r\n",samples.Select(x=>string.Join(",",x.Time.ToUniversalTime().ToString("O"),F(x.Seconds),
                x.Ac is null ? "" : x.Ac.Value ? "1" : "0",F(x.Percent),x.Charging?"1":"0",F(x.NetW),F(x.Cpu),x.Gap?"1":"0")));
    }
    public void Dispose()=>db.Dispose();
}
