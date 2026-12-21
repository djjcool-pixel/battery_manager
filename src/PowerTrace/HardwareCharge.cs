using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PowerTrace;

internal record ChargePlatform(string Maker,string Model,string Bios="")
{
    internal static ChargePlatform Detect()
    {
        try
        {
            using var bios=Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            string Read(string key)=>(bios?.GetValue(key) as string)?.Trim()??"";
            return new(Read("SystemManufacturer"),Read("SystemProductName"),Read("BIOSVersion"));
        }
        catch(Exception){return new("","");}
    }
    internal bool HaseeFlex=>Maker=="HASEE Computer"&&Model=="NH5x_NH7xHP"&&Bios=="1.07.06ITHZX1";
    internal bool Dell=>Maker.Equals("Dell Inc.",StringComparison.OrdinalIgnoreCase)||
        Maker.Equals("Dell Computer Corporation",StringComparison.OrdinalIgnoreCase);
    internal string Guide=>Maker.Contains("HASEE",StringComparison.OrdinalIgnoreCase)||
        Maker.Contains("CLEVO",StringComparison.OrdinalIgnoreCase)
        ? "当前无法从 Windows 读取或设置这台电脑的充电上限。部分蓝天平台可在 BIOS 的 Advanced → Advanced Chipset Control 中查看 FlexiCharger，具体以本机菜单为准。"
        : "当前没有适配这台电脑的限充接口。请查看厂商电池管理工具或 BIOS 中的充电保护设置。";
}

internal sealed record ChargePolicy(string Mode,int Start=0,int Stop=0)
{
    internal bool Valid=>Mode=="Custom" ? Start is >=50 and <=95 && Stop is >=55 and <=100 && Stop-Start>=5 :
        Start==0&&Stop==0&&Mode is "Adaptive" or "Express" or "PrimAcUse" or "Standard";
    internal string Label=>Mode switch {
        "FlexOff"=>$"限充已关闭（保存值 {Start}% / {Stop}%）",
        "Custom"=>$"{Start}% 开始充电，{Stop}% 停止充电",
        "Adaptive"=>"自适应","Express"=>"快速充电","PrimAcUse"=>"主要使用外接电源","Standard"=>"标准充电",_=>"未知"};
    internal string Argument=>!Valid?throw new ArgumentException("Invalid policy"):
        Mode=="Custom"?FormattableString.Invariant($"Custom:{Start}-{Stop}"):Mode;

    internal static ChargePolicy? Parse(string output)
    {
        var m=Regex.Match(output.Trim(),@"\APrimaryBattChargeCfg\s*=\s*(Adaptive|Express|PrimAcUse|Standard|Custom:([0-9]{2})-([0-9]{2,3}))\z",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        if(!m.Success)return null;
        var policy=m.Groups[2].Success?new ChargePolicy("Custom",int.Parse(m.Groups[2].Value),int.Parse(m.Groups[3].Value)):
            new ChargePolicy(new[]{"Adaptive","Express","PrimAcUse","Standard"}.Single(x=>x.Equals(m.Groups[1].Value,StringComparison.OrdinalIgnoreCase)));
        return policy.Valid?policy:null;
    }
}

internal sealed class ChargeController(Func<ChargePolicy?,string> run)
{
    internal ChargePolicy Read()=>ChargePolicy.Parse(run(null))??throw new InvalidOperationException("厂商工具未返回可识别的充电策略。");
    // The UI must preview the exact pair and obtain consent before calling this.
    internal ChargePolicy ApplyConfirmed(ChargePolicy previous,ChargePolicy target,Action? beforeWrite=null)
    {
        if(!previous.Valid||!target.Valid)throw new ArgumentException("无效的充电策略。");
        if(Read()!=previous)throw new InvalidOperationException("设置已在别处更改，本次没有写入。");
        if(target==previous)return previous;
        beforeWrite?.Invoke();
        run(target);
        var actual=Read();
        if(actual!=target)throw new InvalidOperationException("读回结果与目标不一致。");
        return actual;
    }
}

internal static class DellChargeTool
{
    private const string Key="--PrimaryBattChargeCfg";
    internal static string? Find(ChargePlatform platform)
    {
        if(!platform.Dell)return null;
        return new[]{Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.ProgramFiles}
            .Select(Environment.GetFolderPath).Where(Path.IsPathFullyQualified)
            .Select(dir=>Path.Combine(dir,@"Dell\Command Configure\X86_64\cctk.exe")).FirstOrDefault(File.Exists);
    }

    internal static string Execute(string path,ChargePolicy? target)
    {
        using var locked=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(!SignedByDell(path))throw new InvalidOperationException("无法验证 Dell 工具签名。");
        var info=new ProcessStartInfo(path){WorkingDirectory=Path.GetDirectoryName(path)!,UseShellExecute=false,
            CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        info.ArgumentList.Add(target==null?Key:Key+"="+target.Argument);
        using var proc=Process.Start(info)??throw new InvalidOperationException("无法启动 Dell 工具。");
        var output=proc.StandardOutput.ReadToEndAsync();
        var errors=proc.StandardError.ReadToEndAsync();
        // Do not kill or retry a firmware operation on timeout.
        if(!proc.WaitForExit(15000)||!System.Threading.Tasks.Task.WaitAll(new System.Threading.Tasks.Task[]{output,errors},2000))
            throw new TimeoutException();
        if(proc.ExitCode!=0)throw new InvalidOperationException($"Dell 工具返回错误码 {proc.ExitCode}。");
        return output.Result;
    }

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct FileInfoNative
    {
        internal uint Size;
        [MarshalAs(UnmanagedType.LPWStr)] internal string Path;
        internal IntPtr Handle,Subject;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        internal uint Size;
        internal IntPtr Callback,Client;
        internal uint UI,Revocation,Choice;
        internal IntPtr File;
        internal uint Action;
        internal IntPtr State,Url;
        internal uint Flags,Context;
        internal IntPtr Settings;
    }
    [DllImport("wintrust.dll",ExactSpelling=true)]
    private static extern int WinVerifyTrust(IntPtr hwnd,ref Guid action,ref TrustData data);
    internal static bool SignedByDell(string path)
    {
        var id=new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
        var file=new FileInfoNative{Size=(uint)Marshal.SizeOf<FileInfoNative>(),Path=path};
        var data=new TrustData{Size=(uint)Marshal.SizeOf<TrustData>(),UI=2,Choice=1,Flags=0x1000,
            File=Marshal.AllocHGlobal((int)file.Size)};
        Marshal.StructureToPtr(file,data.File,false);
        try
        {
            if(WinVerifyTrust(new IntPtr(-1),ref id,ref data)!=0)return false;
            using var cert=X509Certificate.CreateFromSignedFile(path);
            using var signer=new X509Certificate2(cert);
            return signer.GetNameInfo(X509NameType.SimpleName,false) is "Dell Inc." or "Dell Technologies Inc." or "Dell Technologies";
        }
        finally
        {
            Marshal.DestroyStructure<FileInfoNative>(data.File);
            Marshal.FreeHGlobal(data.File);
        }
    }
}
