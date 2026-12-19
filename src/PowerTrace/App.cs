using System;
using System.Threading;
using System.Windows;

namespace PowerTrace;
internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (Array.Exists(args,x=>x=="--smoke"))
        {
            var state=WindowsPower.Read(0,false);
            if (state.Sample.Percent is <0 or >100) Environment.ExitCode=1;
            return;
        }
        using var mutex=new Mutex(true,@"Local\PowerTrace.Desktop.UserSession",out var first);
        if (!first) { MessageBox.Show("PowerTrace 已在运行。请从系统托盘打开。","PowerTrace");return; }
        var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};
        app.Run(new Dashboard());
    }
}
