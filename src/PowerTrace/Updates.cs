using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace PowerTrace;

internal sealed record OfficialRelease(string Tag,string FileName,string Digest)
{
    internal const string Site="https://github.com/djjcool-pixel/battery_manager/releases";
    internal static string Current=>"v"+typeof(OfficialRelease).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
    internal static Version? Order(string tag)
    {
        var m=Regex.Match(tag,@"\Av([0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5})(?:-rc\.([1-9][0-9]{0,4}))?\z");
        return m.Success?Version.Parse(m.Groups[1].Value+"."+(m.Groups[2].Success?m.Groups[2].Value:"100000")):null;
    }
    internal static OfficialRelease? Latest(string json,string current)
    {
        using var doc=JsonDocument.Parse(json);
        if(doc.RootElement.GetArrayLength()==0)throw new InvalidDataException();
        var highest=Order(current)??throw new InvalidDataException();
        OfficialRelease? result=null;
        foreach(var release in doc.RootElement.EnumerateArray())
        {
            if(release.GetProperty("draft").GetBoolean())continue;
            string tag=release.GetProperty("tag_name").GetString()??"";
            var version=Order(tag);
            if(version==null||version<=highest)continue;
            highest=version;
            result=new(tag,"","");
            foreach(var item in release.GetProperty("assets").EnumerateArray())
            {
                string file=item.GetProperty("name").GetString()??"";
                if(!Regex.IsMatch(file,@"\APowerTrace-[A-Za-z0-9.-]+-win-x64\.zip\z"))continue;
                if(!item.TryGetProperty("digest",out var digest))continue;
                var hash=digest.GetString()??"";
                if(!Regex.IsMatch(hash,@"\Asha256:[a-fA-F0-9]{64}\z"))continue;
                result=new(tag,file,hash[7..]);
                break;
            }
        }
        return result;
    }
    private static HttpClient Client(int seconds)
    {
        var client=new HttpClient{Timeout=TimeSpan.FromSeconds(seconds)};
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PowerTrace-Updater/1.0");
        return client;
    }
    internal static async Task<OfficialRelease?> Check()
    {
        using var client=Client(15);
        client.MaxResponseContentBufferSize=4*1024*1024;
        return Latest(await client.GetStringAsync("https://api.github.com/repos/djjcool-pixel/battery_manager/releases?per_page=30"),Current);
    }
    internal async Task Download(string destination)
    {
        if(Digest.Length!=64)throw new InvalidDataException();
        string tmp=destination+"."+Guid.NewGuid().ToString("N")+".part";
        try
        {
            using var client=Client(120);
            using var timeout=new System.Threading.CancellationTokenSource(TimeSpan.FromMinutes(2));
            using var input=await client.GetStreamAsync($"{Site}/download/{Tag}/{FileName}",timeout.Token);
            await using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,81920,true))
            {
                byte[] buffer=new byte[81920];
                int n;
                while((n=await input.ReadAsync(buffer,timeout.Token))>0)
                {
                    if(output.Length+n>256L*1024*1024)throw new InvalidDataException();
                    await output.WriteAsync(buffer.AsMemory(0,n),timeout.Token);
                }
                output.Position=0;
                if(!Convert.ToHexString(await SHA256.HashDataAsync(output,timeout.Token)).Equals(Digest,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException();
            }
            File.Move(tmp,destination,false);
        }
        finally{try{File.Delete(tmp);}catch(IOException){}}
    }
}

internal sealed partial class Dashboard
{
    private void BuildUpdates(StackPanel root)
    {
        var panel=Section(root,"软件更新");
        var state=Text($"当前 {OfficialRelease.Current} · 手动检查 GitHub 正式版和候选版，不上传用电记录。",13);
        panel.Children.Add(state);
        var row=new WrapPanel();
        panel.Children.Add(row);
        OfficialRelease? next=null;
        var check=ButtonFor("检查更新",()=>{});
        var save=ButtonFor("下载并校验",()=>{});
        save.Visibility=Visibility.Collapsed;
        row.Children.Add(check);row.Children.Add(save);
        row.Children.Add(ButtonFor("发布说明",()=>Open(OfficialRelease.Site+(next==null?"":"/tag/"+next.Tag))));
        check.Click+=async (_,_)=>{
            row.IsEnabled=false;save.Visibility=Visibility.Collapsed;state.Text="正在检查更新…";next=null;
            try
            {
                next=await OfficialRelease.Check();
                state.Text=next==null?$"{OfficialRelease.Current} · 暂无更新":$"发现 {next.Tag}，当前 {OfficialRelease.Current}";
                if(next?.Digest.Length==64)save.Visibility=Visibility.Visible;
            }
            catch(Exception){state.Text="暂时无法检查更新，可稍后重试或打开发布说明。";}
            finally{row.IsEnabled=true;}
        };
        save.Click+=async (_,_)=>{
            if(next==null)return;
            var picker=new Microsoft.Win32.SaveFileDialog{FileName=next.FileName,Filter="ZIP 文件|*.zip",DefaultExt=".zip",OverwritePrompt=false};
            if(picker.ShowDialog(this)!=true)return;
            if(File.Exists(picker.FileName)||!picker.FileName.EndsWith(".zip",StringComparison.OrdinalIgnoreCase))
            {state.Text="请选择新的 ZIP 文件名。";return;}
            row.IsEnabled=false;state.Text="正在下载并校验 SHA-256…";
            try
            {
                await next.Download(picker.FileName);
                state.Text="校验通过。解压至新目录，退出当前版本再启动新版。历史会自动沿用，登录启动位置可在设置中切换。";
            }
            catch(Exception){state.Text="下载或校验失败，未替换当前版本。";}
            finally{row.IsEnabled=true;}
        };
    }
}
