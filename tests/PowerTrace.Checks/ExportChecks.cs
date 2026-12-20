using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace PowerTrace;

internal static class ExportChecks
{
    internal static void Run(Action<bool,string> require)
    {
        var folder=Directory.CreateDirectory(Path.Combine(History.Folder,"exports")).FullName;
        var origin=new DateTimeOffset(2026,8,15,22,26,1,TimeSpan.FromHours(8));
        var rows=Enumerable.Range(0,2048).Select(i=>new Sample(origin.AddSeconds(i),i,
            i==0?null:false,i==0?null:66,false,i==0?null:-13.25,null,i==2047)).ToArray();
        var events=new[]{new PowerEvent(origin.AddHours(-1),0,null,"用户标记 PRIVATE")}
            .Concat(Enumerable.Range(1,1800).Select(i=>new PowerEvent(origin.AddSeconds(i),i,true,"模拟事件"))).ToArray();
        var finding=new Finding("历史范围","PRIVATE","请核对");
        var culture=CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
            foreach(string kind in new[]{"CSV","JSON","Markdown"})
            {
                var preview=Dashboard.RenderPreview(kind,rows,events,finding,true,default);
                string path=Path.Combine(folder,kind+".txt");
                Dashboard.SaveReport(path,false,s=>Dashboard.WriteReport(s,kind,rows,events,finding,true,default),default);
                string text=File.ReadAllText(path,new UTF8Encoding(false,true));
                require(preview.Partial&&Encoding.UTF8.GetByteCount(preview.Content)<=Dashboard.PreviewLimit&&
                        text.StartsWith(preview.Content,StringComparison.Ordinal)&&text.Length>preview.Content.Length,kind+" bounded UTF8 preview matches file");
                require(!text.Contains("PRIVATE")&&!text.Contains("2026-08-15"),kind+" full export redaction");
                if(kind=="CSV")
                {
                    var lines=text.Split("\r\n");
                    require(lines.Length==2049&&lines[1].EndsWith(",0,,,0,,,0")&&
                        lines[^1].EndsWith(",2047,0,66,0,-13.25,,1"),"CSV null fields and invariant decimals");
                }
                if(kind=="JSON")
                {
                    using var doc=JsonDocument.Parse(text);
                    var root=doc.RootElement;
                    var samples=root.GetProperty("Samples");
                    require(samples.GetArrayLength()==2048&&samples[0].GetProperty("Time").GetDateTimeOffset()==DateTimeOffset.UnixEpoch&&
                        samples[0].GetProperty("Ac").ValueKind==JsonValueKind.Null&&samples[2047].GetProperty("Gap").GetBoolean()&&
                        root.GetProperty("Events").GetArrayLength()==1800,"JSON full length and redacted origin");
                }
                if(kind=="Markdown")require(text.EndsWith("1800.0s  模拟事件"),"Markdown final event");
            }
        }
        finally{CultureInfo.CurrentCulture=culture;}
        string dest=Path.Combine(folder,"existing.csv");
        File.WriteAllText(dest,"original");
        bool Intact()=>File.ReadAllText(dest)=="original"&&!Directory.EnumerateFiles(folder,"*.tmp").Any();
        using var cancel=new CancellationTokenSource();
        try
        {
            Dashboard.SaveReport(dest,true,s=>{s.WriteByte(42);cancel.Cancel();},cancel.Token);
            throw new Exception("unexpected commit");
        }
        catch(OperationCanceledException){require(Intact(),"cancel preserves existing file");}
        try
        {
            Dashboard.SaveReport(dest,true,s=>{s.WriteByte(42);throw new IOException("synthetic");},default);
            throw new Exception("unexpected commit");
        }
        catch(IOException){require(Intact(),"write failure cleans staging file");}
        try
        {
            Dashboard.SaveReport(dest,false,s=>s.WriteByte(42),default);
            throw new Exception("unconfirmed overwrite");
        }
        catch(IOException){require(Intact(),"unconfirmed replacement refused");}
        Dashboard.SaveReport(dest,true,s=>s.WriteByte(42),default);
        require(File.ReadAllText(dest)=="*","confirmed replacement");
    }
}
