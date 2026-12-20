using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Data.Sqlite;

namespace PowerTrace;

internal static class Residency
{
    internal static async void Cold(Application app,Dashboard window,string sessionId)
    {
        window.Title="PowerTrace · Beta 2 QA";
        await Task.Delay(18500);
        using var p=Process.GetCurrentProcess();
        Console.WriteLine($"cold tray WS {p.WorkingSet64/1048576d:0.00} MiB private {p.PrivateMemorySize64/1048576d:0.00} MiB");
        if(window.IsVisible)throw new Exception("Unexpected visible window");
        using var conn=new SqliteConnection("Data Source="+System.IO.Path.Combine(History.Folder,"history.db")+";Mode=ReadOnly");
        conn.Open();
        using var query=conn.CreateCommand();
        query.CommandText="SELECT count(*) FROM samples";
        var count=Convert.ToInt32(query.ExecuteScalar());
        Console.WriteLine($"hidden samples {count}");
        if(count<2)throw new Exception("No background samples");
        window.ShowActivated=false;
        using var second=Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
        {
            ArgumentList={"--signal-test",sessionId},UseShellExecute=false,CreateNoWindow=true
        })!;
        await Task.WhenAny(second.WaitForExitAsync(),Task.Delay(6000));
        if(!second.HasExited)
            throw new Exception("Second launch did not exit");
        for(int i=0;i<40&&!window.IsVisible;i++)await Task.Delay(100);
        if(!window.IsVisible||second.ExitCode!=0)throw new Exception("Restore failed");
        Console.WriteLine("PASS second instance exited and first window restored");
        await Task.Delay(1200);
        app.Shutdown();
    }

    internal static void Phases(Application app,Dashboard window)
    {
        window.ShowActivated=false;
        bool started=false;
        window.ContentRendered+=async (_,_)=>{
            if(started)return;
            started=true;
            using var process=Process.GetCurrentProcess();
            using var conn=new SqliteConnection("Data Source="+System.IO.Path.Combine(History.Folder,"history.db")+";Mode=ReadOnly");
            conn.Open();
            using var query=conn.CreateCommand();
            query.CommandText="SELECT count(*) FROM samples";
            int Count()=>Convert.ToInt32(query.ExecuteScalar());
            async Task Measure(string label,int seconds)
            {
                await Task.Delay(1500);
                int start=Count();
                string previous=window.DisplayedPower;
                process.Refresh();
                var timer=Stopwatch.StartNew();
                var cpu=process.TotalProcessorTime;
                var allocated=GC.GetTotalAllocatedBytes(true);
                await Task.Delay(seconds*1000);
                long bytes=GC.GetTotalAllocatedBytes(true)-allocated;
                process.Refresh();
                var used=process.TotalProcessorTime-cpu;
                var elapsed=timer.Elapsed.TotalSeconds;
                var count=Count()-start;
                Console.WriteLine($"{label} {elapsed:0.0}s cpu {used.TotalMilliseconds:0.0}ms {used.TotalSeconds/elapsed/Environment.ProcessorCount*100:0.000}% WS {process.WorkingSet64/1048576d:0.00} private {process.PrivateMemorySize64/1048576d:0.00} MiB allocated {bytes} samples {count}");
                if(count==0)throw new Exception("No samples in "+label);
                if(label!="visible"&&previous!=window.DisplayedPower)throw new Exception("Hidden readout changed");
            }
            Console.WriteLine($"logical processors {Environment.ProcessorCount}");
            await Measure("visible",11);
            window.WindowState=WindowState.Minimized;
            await Measure("minimized",17);
            string minimized=window.DisplayedPower;
            window.WindowState=WindowState.Normal;
            await Task.Delay(1000);
            if(minimized==window.DisplayedPower)throw new Exception("Minimized sample not restored");
            window.Close();
            if(window.IsVisible)throw new Exception("Not hidden");
            await Measure("tray",17);
            string hidden=window.DisplayedPower;
            window.Show();
            await Task.Delay(1200);
            if(!window.IsVisible||window.DisplayedPower==hidden)throw new Exception("Tray sample not restored");
            Console.WriteLine("PASS monitor phases");
            app.Shutdown();
        };
    }

    internal static void Check(Application app,Window window)
    {
        window.ShowActivated=false;
        bool started=false;
        window.ContentRendered+=async (_,_)=>{
            if(started)return;
            started=true;
            try
            {
                using var process=Process.GetCurrentProcess();
                void Snapshot(string stage)
                {
                    process.Refresh();
                    Console.WriteLine($"{stage}: WS {process.WorkingSet64/1048576d:0.00} MiB private {process.PrivateMemorySize64/1048576d:0.00} MiB managed {GC.GetTotalMemory(false)/1048576d:0.00} MiB handles {process.HandleCount}");
                }
                await Task.Delay(3500);
                Snapshot("visible");
                window.Close();
                await Task.Delay(2000);
                if(window.IsVisible)throw new Exception("Did not minimize to tray");
                Snapshot("tray");
                var elapsed=Stopwatch.StartNew();
                var before=process.TotalProcessorTime;
                await Task.Delay(17000);
                process.Refresh();
                var cpu=process.TotalProcessorTime-before;
                double percent=cpu.TotalSeconds/elapsed.Elapsed.TotalSeconds/Environment.ProcessorCount*100;
                Snapshot("idle");
                Console.WriteLine($"CPU {percent:0.000}% over {elapsed.Elapsed.TotalSeconds:0.0}s");
                using var conn=new SqliteConnection("Data Source="+System.IO.Path.Combine(History.Folder,"history.db")+";Mode=ReadOnly");
                conn.Open();
                using var query=conn.CreateCommand();
                query.CommandText="SELECT count(*) FROM samples";
                Console.WriteLine($"saved {query.ExecuteScalar()} samples");
                window.Show();
                await Task.Delay(1200);
                Snapshot("restored");
            }
            finally{app.Shutdown();}
        };
    }
}
