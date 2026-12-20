using System;
using System.IO;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;

namespace PowerTrace;

internal enum LoginState { Off, Registered, OtherCopy, Conflict, Unavailable }

internal sealed class LoginStartup(string executable,Func<string?> read,Action<string?> write)
{
    private const string Key=@"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name="PowerTrace";
    private const string Suffix="\" --tray";
    private string Command=>"\""+executable+Suffix;

    internal static LoginStartup Current()=>new(Environment.ProcessPath??"",()=>
    {
        using var run=Registry.CurrentUser.OpenSubKey(Key);
        var value=run?.GetValue(Name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
        if(value==null)return null;
        return run!.GetValueKind(Name)==RegistryValueKind.String?value as string??"": "";
    },value=>
    {
        using var run=Registry.CurrentUser.CreateSubKey(Key,true);
        if(value==null)run.DeleteValue(Name,false);
        else run.SetValue(Name,value,RegistryValueKind.String);
    });

    internal LoginState Inspect()
    {
        try
        {
            if(!Path.IsPathFullyQualified(executable)||Command.Length>260||
                !Path.GetFileName(executable).Equals("PowerTrace.exe",StringComparison.OrdinalIgnoreCase))
                return LoginState.Unavailable;
            string? existing=read();
            if(existing==null)return LoginState.Off;
            if(Command.Equals(existing,StringComparison.OrdinalIgnoreCase))return LoginState.Registered;
            if(existing.Length>Suffix.Length+1&&existing.StartsWith('"')&&existing.EndsWith(Suffix,StringComparison.Ordinal))
            {
                string other=existing[1..^Suffix.Length];
                if(Path.IsPathFullyQualified(other)&&!other.Contains('"')&&
                    Path.GetFileName(other).Equals("PowerTrace.exe",StringComparison.OrdinalIgnoreCase))
                    return LoginState.OtherCopy;
            }
            return LoginState.Conflict;
        }
        catch(Exception){return LoginState.Unavailable;}
    }

    internal bool Change(LoginState expected,bool enable)
    {
        if(Inspect()!=expected||expected is LoginState.Conflict or LoginState.Unavailable||
            !enable&&expected!=LoginState.Registered)return false;
        try
        {
            write(enable?Command:null);
            return Inspect()==(enable?LoginState.Registered:LoginState.Off);
        }
        catch(Exception){return false;}
    }
}

internal sealed partial class Dashboard
{
    private void BuildLoginSetting(StackPanel root)
    {
        var startup=LoginStartup.Current();
        var panel=Section(root,"启动与后台运行");
        var toggle=new CheckBox{Content="登录 Windows 后自动启动",Margin=new Thickness(0,4,0,8)};
        var note=Text("",13);
        LoginState state=LoginState.Unavailable;
        void RefreshState()
        {
            state=startup.Inspect();
            toggle.IsEnabled=state is LoginState.Off or LoginState.Registered or LoginState.OtherCopy;
            toggle.IsChecked=state==LoginState.Registered;
            note.Text=state switch
            {
                LoginState.Off=>"仅对当前用户生效。开启后会自动监测，不弹出主窗口。",
                LoginState.Registered=>"已登记当前程序路径。移动文件夹后请重新登记。若未启动，请检查 Windows 启动应用设置。",
                LoginState.OtherCopy=>"已登记另一份 PowerTrace。勾选可将启动位置改为当前版本。",
                LoginState.Conflict=>"同名启动项由其他命令占用，已保留原设置。",
                _=>"无法读取启动设置或程序路径不受支持。请使用解压后的 PowerTrace.exe。"
            };
        }
        toggle.Click+=(_,_)=>{
            bool enable=toggle.IsChecked==true;
            if(state==LoginState.OtherCopy&&MessageBox.Show("将登录启动位置改为当前版本？\n"+Environment.ProcessPath,
                "PowerTrace",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)
            {RefreshState();return;}
            bool saved=startup.Change(state,enable);
            RefreshState();
            if(!saved)note.Text="未能确认更改，已重新读取。请检查 Windows 启动应用设置。";
        };
        panel.Children.Add(toggle);
        panel.Children.Add(note);
        panel.Children.Add(Text("关闭窗口后继续在托盘监测。要停止运行，请从托盘菜单退出。",13));
        panel.Children.Add(ButtonFor("查看 Windows 启动应用",()=>Open("ms-settings:startupapps")));
        panel.IsVisibleChanged+=(_,_)=>{if(panel.IsVisible)RefreshState();};
    }
}
