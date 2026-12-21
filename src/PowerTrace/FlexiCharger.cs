using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace PowerTrace;

internal sealed record FlexPolicy(bool Enabled,int Start,int Stop)
{
    internal bool Valid=>Start is 40 or 50 or 60 or 70 or 80 or 95 &&
        Stop is 60 or 70 or 80 or 90 or 100 && Start<Stop;
    internal string Label=>Enabled?$"{Start}% 起充，{Stop}% 停充":$"限充已关闭（保存值 {Start}% / {Stop}%）";

    internal static FlexPolicy Decode(int result,uint raw)
    {
        var value=new FlexPolicy((raw&1)!=0,(int)(raw>>8&255),(int)(raw>>16&255));
        if(result!=raw||(raw&0xff0000fe)!=0||!value.Valid)
            throw new InvalidOperationException($"无法确认 FlexiCharger 状态（0x{raw:X8}）。");
        return value;
    }
}

// Legacy CLV0001 only. No arbitrary ACPI, EC or user-supplied command path.
internal sealed class FlexController(Func<FlexPolicy> read,Action<byte[]> send)
{
    internal FlexPolicy ApplyConfirmed(FlexPolicy previous,FlexPolicy target,Action? beforeWrite=null)
    {
        if(!previous.Valid||!target.Valid)throw new ArgumentException("不支持的充电范围。");
        if(read()!=previous)throw new InvalidOperationException("设置已变化，本次没有写入，请重新读取。");
        if(previous==target)return previous;
        beforeWrite?.Invoke();
        if(previous.Start!=target.Start||previous.Stop!=target.Stop)
        {
            send(new byte[]{(byte)target.Start,(byte)target.Stop,0,6});
            if(read()!=(target with {Enabled=previous.Enabled}))
                throw new InvalidOperationException("起止值核对失败，未提交开关。请重新读取。");
        }
        // Firmware persists the pair when the status is committed, even if unchanged.
        send(new byte[]{(byte)(target.Enabled?1:0),0,0,5});
        var actual=read();
        if(actual!=target)throw new InvalidOperationException("策略未完全生效，请重新读取。");
        return actual;
    }
}

internal sealed class FlexBridge:IDisposable
{
    private const string LibraryHash="38AEA56871649D1AEC8D732EFCFADB52142EAE337F360E010D516B8457B763A6";
    private const string DriverHash="C559010BEC1CD903DC26FE92BF3BE364FF91C633B6A919F6CF779E804BC0EC36";
    private readonly IntPtr module;
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ReadValue(int command,ref uint value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int SetValue(int command,[In] byte[] data,int length);

    internal FlexBridge()
    {
        if(!ChargePlatform.Detect().HaseeFlex||RuntimeInformation.ProcessArchitecture!=Architecture.X64)
            throw new InvalidOperationException("此机型或固件尚未验证。");
        using var service=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\CCDCHUService");
        var exe=service?.GetValue("ImagePath") as string;
        var root=Path.Combine(Environment.SystemDirectory,@"DriverStore\FileRepository");
        if(exe==null||!Path.IsPathFullyQualified(exe)||Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(exe))) is not string parent||
            !parent.Equals(root,StringComparison.OrdinalIgnoreCase)||!exe.EndsWith(@"\DCHUService.exe",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("未找到系统驱动库中的蓝天服务。");
        string path=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(exe))!,"InsydeDCHU.dll");
        using var dll=File.OpenRead(path);
        using var driver=File.OpenRead(Path.Combine(Environment.SystemDirectory,@"drivers\AcpiBridge.sys"));
        if(Convert.ToHexString(SHA256.HashData(dll))!=LibraryHash||Convert.ToHexString(SHA256.HashData(driver))!=DriverHash)
            throw new InvalidOperationException("蓝天驱动版本尚未适配。");
        module=NativeLibrary.Load(path,typeof(FlexBridge).Assembly,
            DllImportSearchPath.UseDllDirectoryForDependencies|DllImportSearchPath.System32);
    }

    internal FlexPolicy Read()
    {
        var getter=Marshal.GetDelegateForFunctionPointer<ReadValue>(NativeLibrary.GetExport(module,"GetDCHU_Data_Integer"));
        uint value=uint.MaxValue;
        int result=getter(0x77,ref value);
        return FlexPolicy.Decode(result,value);
    }

    internal FlexPolicy ApplyConfirmed(FlexPolicy previous,FlexPolicy target,Action? beforeWrite=null)
    {
        var setter=Marshal.GetDelegateForFunctionPointer<SetValue>(NativeLibrary.GetExport(module,"SetDCHU_Data"));
        return new FlexController(Read,bytes=>setter(0x76,bytes,bytes.Length)).ApplyConfirmed(previous,target,beforeWrite);
    }

    public void Dispose()=>NativeLibrary.Free(module);
}
