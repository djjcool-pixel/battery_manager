using System;
using System.Threading;
using System.Windows;

namespace PowerTrace;

internal static class Program
{
    private const string Key=@"Local\PowerTrace.Desktop.UserSession";
    [STAThread]
    public static void Main(string[] args)
    {
        if (Array.Exists(args,x=>x=="--smoke"))
        {
            var state=WindowsPower.Read(0,false);
            if (state.Sample.Percent is <0 or >100) Environment.ExitCode=1;
            return;
        }
        Run(args,Key);
    }

    internal static void Run(string[] args,string key,Action<Application,Dashboard>? onReady=null)
    {
        bool hidden=Array.Exists(args,x=>x=="--tray");
        using var activate=new EventWaitHandle(false,EventResetMode.AutoReset,key+".Show",out bool ownsSignal);
        using var mutex=new Mutex(true,key,out var first);
        if(!first)
        {
            if(!hidden)
            {
                if(ownsSignal)MessageBox.Show("旧版本已在运行，请从托盘打开。","PowerTrace");
                else activate.Set();
            }
            return;
        }
        var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
        var dashboard=new Dashboard();
        app.MainWindow=dashboard;
        var listener=ThreadPool.RegisterWaitForSingleObject(activate,(_,_)=>{
            if(!app.Dispatcher.HasShutdownStarted)app.Dispatcher.BeginInvoke(new Action(dashboard.Restore));
        },null,Timeout.Infinite,false);
        try
        {
            app.Startup+=(_,_)=>{
                if(hidden)dashboard.StartInTray();
                onReady?.Invoke(app,dashboard);
            };
            if(hidden)app.Run();
            else app.Run(dashboard);
        }
        finally{listener.Unregister(null);}
    }
}
