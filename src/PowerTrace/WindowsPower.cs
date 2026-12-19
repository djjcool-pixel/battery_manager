using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PowerTrace;
internal static class WindowsPower
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SystemStatus { public byte Ac, Flags, Percentage, Saver; public uint Life, FullLife; }
    [DllImport("kernel32.dll", SetLastError=true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemStatus status);
    [StructLayout(LayoutKind.Sequential)]
    private struct Interface { public int Size; public Guid Class; public uint Flags; public UIntPtr Reserved; }
    [DllImport("setupapi.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid type, string? enumerator, IntPtr parent, int flags);
    [DllImport("setupapi.dll", SetLastError=true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr list, IntPtr data, ref Guid type, uint i, ref Interface info);
    [DllImport("setupapi.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr list, ref Interface info, IntPtr detail, int size, out int required, IntPtr data);
    [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr list);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError=true)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, int inputSize, byte[] output, int outputSize, out int size, IntPtr overlapped);
    [DllImport("user32.dll", SetLastError=true)]
    internal static extern IntPtr RegisterPowerSettingNotification(IntPtr hwnd, ref Guid setting, uint flags);
    [DllImport("user32.dll")] internal static extern bool UnregisterPowerSettingNotification(IntPtr handle);

    private static readonly Dictionary<string,(uint Tag,long When,byte[] Info)> metadata=new();
    private static byte[]? StaticInfo(SafeFileHandle handle,string path,byte[] tag)
    {
        uint id=BitConverter.ToUInt32(tag);
        long now=Environment.TickCount64;
        if(metadata.TryGetValue(path,out var cached)&&cached.Tag==id&&now-cached.When<120000)
            return cached.Info;
        var info=Query(handle,0x294044,Input(tag,12),36);
        if(metadata.Count>=16)metadata.Clear();
        if(info!=null)metadata[path]=(id,now,info);
        return info;
    }
    private static List<Battery> ReadBatteries()
    {
        var items = new List<Battery>();
        var guid = new Guid("72631e54-78a4-11d0-bcf7-00aa00b7b32a");
        var list = SetupDiGetClassDevs(ref guid, null, IntPtr.Zero, 0x12);
        if (list == new IntPtr(-1)) return items;
        try
        {
            for (uint i=0; i<16; i++)
            {
                var inf = new Interface { Size=Marshal.SizeOf<Interface>() };
                if (!SetupDiEnumDeviceInterfaces(list, IntPtr.Zero, ref guid, i, ref inf)) break;
                SetupDiGetDeviceInterfaceDetail(list, ref inf, IntPtr.Zero, 0, out var length, IntPtr.Zero);
                if (length is < 8 or > 65536) continue;
                var ptr=Marshal.AllocHGlobal(length);
                try
                {
                    Marshal.WriteInt32(ptr, IntPtr.Size==8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(list, ref inf, ptr, length, out _, IntPtr.Zero)) continue;
                    var path=Marshal.PtrToStringUni(IntPtr.Add(ptr,4));
                    if (string.IsNullOrEmpty(path)) continue;
                    using var h=CreateFile(path, 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                    if (h.IsInvalid) continue;
                    var tag=Query(h,0x294040,new byte[4],4);
                    if (tag is null || BitConverter.ToUInt32(tag)==0) continue;
                    var info=StaticInfo(h,path,tag);
                    var status=Query(h,0x29404c,Input(tag,20),16);
                    if (info is null) { items.Add(new((int)i+1,null,null,null,null,null,null)); continue; }
                    var capabilities=BitConverter.ToUInt32(info,0);
                    // Ignore short-term batteries/UPS. Relative-unit and unknown values are not watt or Wh.
                    if ((capabilities & 0x80000000)==0 || (capabilities & 0x20000000)!=0) continue;
                    var relative=(capabilities & 0x40000000)!=0;
                    var rate=status is null ? int.MinValue : BitConverter.ToInt32(status,12);
                    var voltage=status is null ? uint.MaxValue : BitConverter.ToUInt32(status,8);
                    var cycles=BitConverter.ToUInt32(info,32);
                    items.Add(new((int)i+1,relative || rate==int.MinValue ? null : rate/1000d,
                        relative || status is null ? null : Wh(status,4), relative ? null : Wh(info,16),
                        relative ? null : Wh(info,12),cycles is 0 or uint.MaxValue ? null : cycles,
                        voltage==uint.MaxValue || voltage>int.MaxValue ? null : (int)voltage));
                }
                finally { Marshal.FreeHGlobal(ptr); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(list); }
        return items;
    }

    private static double? Wh(byte[] data, int offset)
    {
        var n=BitConverter.ToUInt32(data,offset);
        return n is uint.MaxValue ? null : n/1000d;
    }
    private static byte[] Input(byte[] tag,int length)
    {
        var result=new byte[length]; Array.Copy(tag,result,4);return result;
    }
    private static byte[]? Query(SafeFileHandle handle,uint code,byte[] input,int count)
    {
        var b=new byte[count];
        return DeviceIoControl(handle,code,input,input.Length,b,b.Length,out var returned,IntPtr.Zero) && returned>=count ? b : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime { public uint Low, High; public readonly long Value => ((long)High << 32) | Low; }
    [DllImport("kernel32.dll")] private static extern bool GetSystemTimes(out FileTime idle,out FileTime kernel,out FileTime user);
    private static (long Idle,long Work)? prior;
    private static double? Cpu()
    {
        if (!GetSystemTimes(out var i,out var k,out var u)) return null;
        var total=k.Value+u.Value;var p=prior;prior=(i.Value,total);
        if (p is null || total<=p.Value.Work) return null;
        return Math.Clamp(100*(1-(double)(i.Value-p.Value.Idle)/(total-p.Value.Work)),0,100);
    }
    internal static (Sample Sample,List<Battery> Batteries) Read(double seconds,bool gap)
    {
        if(gap)metadata.Clear();
        var items=ReadBatteries();
        bool? ac=null;int? percent=null;bool charging=false;
        if(GetSystemPowerStatus(out var n))
        {
            ac=n.Ac switch {0=>false,1=>true,_=>null};
            percent=n.Percentage<=100 ? n.Percentage : null;
            charging=n.Flags!=255 && (n.Flags&8)!=0;
        }
        double? w=items.Count>0 && items.All(b=>b.NetW.HasValue) ? items.Sum(b=>b.NetW) : null;
        return(new(DateTimeOffset.UtcNow,seconds,ac,percent,charging,w,Cpu(),gap),items);
    }
}
