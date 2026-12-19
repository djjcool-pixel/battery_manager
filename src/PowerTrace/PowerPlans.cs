using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace PowerTrace;
internal static class PowerPlans
{
    private static readonly Guid DisplayGroup=new("7516b95f-f776-4464-8c53-06167f40cc99");
    private static readonly Guid DisplayTime=new("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e");
    private static readonly Guid SleepGroup=new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    private static readonly Guid SleepTime=new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");

    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr key,out IntPtr scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerSetActiveScheme(IntPtr key,ref Guid scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr key,ref Guid scheme,ref Guid group,ref Guid setting,out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(IntPtr key,ref Guid scheme,ref Guid group,ref Guid setting,out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteACValueIndex(IntPtr key,ref Guid scheme,ref Guid group,ref Guid setting,uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerWriteDCValueIndex(IntPtr key,ref Guid scheme,ref Guid group,ref Guid setting,uint value);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr data);

    internal sealed record Value(Guid Scheme,int Index,uint Seconds)
    {
        public string Label=>Index switch{0=>"插电熄屏",1=>"电池熄屏",2=>"插电睡眠",_=>"电池睡眠"};
        public string Display=>Seconds==0?"从不":Seconds%60==0?$"{Seconds/60} 分钟":$"{Seconds} 秒";
    }
    private static void Check(uint result){if(result!=0)throw new Win32Exception(unchecked((int)result));}
    private static Guid Active()
    {
        Check(PowerGetActiveScheme(IntPtr.Zero,out var ptr));
        try { return Marshal.PtrToStructure<Guid>(ptr); } finally { if(ptr!=IntPtr.Zero)LocalFree(ptr); }
    }
    internal static Value Read(int index)
    {
        if(index is <0 or >3)throw new ArgumentOutOfRangeException(nameof(index));
        var scheme=Active();var group=index<2?DisplayGroup:SleepGroup;var setting=index<2?DisplayTime:SleepTime;
        uint seconds;
        Check(index%2==0 ? PowerReadACValueIndex(IntPtr.Zero,ref scheme,ref group,ref setting,out seconds):
            PowerReadDCValueIndex(IntPtr.Zero,ref scheme,ref group,ref setting,out seconds));
        return new(scheme,index,seconds);
    }
    private static void Store(Value current,uint value)
    {
        var scheme=current.Scheme;var group=current.Index<2?DisplayGroup:SleepGroup;var setting=current.Index<2?DisplayTime:SleepTime;
        Check(current.Index%2==0 ? PowerWriteACValueIndex(IntPtr.Zero,ref scheme,ref group,ref setting,value):
            PowerWriteDCValueIndex(IntPtr.Zero,ref scheme,ref group,ref setting,value));
    }
    internal static Value Apply(Value expected,uint value) =>
        ApplyChecked(expected,value,Read,Store,Active,scheme=>Check(PowerSetActiveScheme(IntPtr.Zero,ref scheme)));

    internal static Value ApplyChecked(Value expected,uint value,Func<int,Value> read,
        Action<Value,uint> store,Func<Guid> active,Action<Guid> activate)
    {
        if(read(expected.Index)!=expected)throw new InvalidOperationException("当前电源计划或值已改变，未写入。请重新读取。");
        store(expected,value);
        var scheme=expected.Scheme;
        try
        {
            if(active()!=scheme)throw new InvalidOperationException("电源计划已切换。");
            activate(scheme);
            var actual=read(expected.Index);
            if(actual.Scheme!=expected.Scheme || actual.Seconds!=value)throw new InvalidOperationException("无法验证新值。");
            return actual;
        }
        catch(Exception)
        {
            try
            {
                // Never restore a stale value over an intervening user/OEM change.
                var current = read(expected.Index);
                if (current.Scheme != scheme || current.Seconds != value)
                    throw new InvalidOperationException("计划或当前值已变更，停止回滚。");
                store(expected,expected.Seconds);
                if(active()==scheme)activate(scheme);
                if(read(expected.Index)!=expected)throw new InvalidOperationException("恢复读回失败。");
            }
            catch(Exception reason){throw new InvalidOperationException("未能确认自动撤销，请核对 Windows 设置。"+reason.Message);}
            throw new InvalidOperationException("应用未通过验证，已尝试恢复原值。请重新读取。");
        }
    }
}
