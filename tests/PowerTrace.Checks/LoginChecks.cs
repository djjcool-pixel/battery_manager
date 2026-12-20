using System;
namespace PowerTrace;
internal static class LoginChecks
{
    internal static void Run(Action<bool,string> check)
    {
        const string path=@"D:\测试 工具\PowerTrace.exe";
        string? entry=null;
        int writes=0;
        var setting=new LoginStartup(path,()=>entry,value=>{entry=value;writes++;});
        check(setting.Inspect()==LoginState.Off&&writes==0,"login inspection never opts in");
        check(setting.Change(LoginState.Off,true)&&entry=='"'+path+"\" --tray","explicit login opt-in quotes Unicode path and starts hidden");
        check(setting.Change(LoginState.Registered,false)&&entry==null,"login opt-out removes owned entry");
        entry="other.exe";
        check(!setting.Change(LoginState.Off,true)&&!setting.Change(LoginState.Conflict,false)&&writes==2,"foreign or changed entry preserved");
        entry="\"D:\\old\\PowerTrace.exe\" --tray";
        check(setting.Inspect()==LoginState.OtherCopy&&!setting.Change(LoginState.Registered,false)&&
            setting.Change(LoginState.OtherCopy,true)&&writes==3,"portable relocation requires explicit migration");
        var denied=new LoginStartup(path,()=>throw new UnauthorizedAccessException(),_=>writes++);
        check(denied.Inspect()==LoginState.Unavailable&&!denied.Change(LoginState.Unavailable,true)&&writes==3,"login permissions fail closed");
        check(!new LoginStartup(path,()=>null,_=>{}).Change(LoginState.Off,true),"login change verified by readback");
    }
}
