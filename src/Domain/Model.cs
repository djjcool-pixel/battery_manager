using System;
using System.Collections.Generic;
using System.Linq;

namespace PowerTrace;

public sealed record Battery(int Slot, double? NetW, double? RemainingWh, double? FullWh,
    double? DesignWh, uint? Cycles, int? VoltageMv)
{
    public double? Health => DesignWh is > 0 && FullWh is > 0 ? 100 * FullWh / DesignWh : null;
}
public sealed record Sample(DateTimeOffset Time, double Seconds, bool? Ac, int? Percent, bool Charging,
    double? NetW, double? Cpu, bool Gap = false);
public sealed record PowerEvent(DateTimeOffset Time, double Seconds, bool? Ac, string Kind);
public sealed record Finding(string Title, string Evidence, string Next);

public static class Diagnosis
{
    public static Finding Evaluate(IEnumerable<Sample> input, IEnumerable<PowerEvent> events)
    {
        var s = input.OrderBy(x => x.Seconds).ToArray();
        var e = events.OrderBy(x => x.Seconds).ToArray();
        // Keep the strongest rolling five-minute interval within a continuous segment.
        var drops = new Queue<double>();
        int recoveredDrops = 0;
        var e0 = e.FirstOrDefault();
        bool? last = e0 is null ? null : s.LastOrDefault(x => x.Seconds < e0.Seconds)?.Ac;
        double? away = null;
        foreach (var x in e)
        {
            if (x.Kind is "resume" or "sleep" || x.Ac is null)
            {
                last = null;
                away = null;
                drops.Clear();
                continue;
            }
            if (x.Kind is not ("source" or "begin")) continue;
            if (x.Ac == false && last == true) away = x.Seconds;
            if (x.Ac == true && away is double start)
            {
                drops.Enqueue(start);
                away = null;
                while (drops.Count > 0 && drops.Peek() < x.Seconds - 300) drops.Dequeue();
                recoveredDrops = Math.Max(recoveredDrops, drops.Count);
            }
            last = x.Ac;
        }
        if (s.Length == 0 || s[^1].Ac is null)
            return new("供电状态未知", "Windows 尚未提供有效状态。", "暂无足够证据诊断。");
        if (recoveredDrops >= 2) return new("观察到反复切换电源", $"同一连续 5 分钟窗口内记录到 {recoveredDrops} 次供电切走后恢复。",
            "如非主动拔插，先核对插座、线材和接口；单凭记录不能定位适配器故障。");
        // A sub-sample outage breaks both watt and percentage evidence.
        double boundary = double.NegativeInfinity;
        bool? source = null;
        foreach (var x in e)
        {
            if (x.Kind is "sleep" or "resume" || x.Ac != true)
            {
                boundary = x.Seconds;
                source = false;
            }
            else if (x.Kind == "source")
            {
                if (source == false) boundary = x.Seconds;
                source = true;
            }
        }
        var tail = s.Reverse().TakeWhile((x, i) => x.Seconds >= boundary && x.Ac == true && !x.Gap &&
            (i == 0 || s[s.Length-i].Seconds-x.Seconds <= 20)).Reverse().ToArray();
        if (tail.Length >= 2)
        {
            var duration = tail[^1].Seconds - tail[0].Seconds;
            var valid = tail.Where(x => x.NetW.HasValue).ToArray();
            var negative = valid.Count(x => x.NetW <= -3);
            var p = tail.Where(x => x.Percent.HasValue).ToArray();
            if (duration >= 120 && valid.Length >= tail.Length * .8 &&
                negative >= valid.Length * .7 && tail[^1].NetW <= -3)
                return new("接电时持续净放电", $"{duration:0} 秒外接电源在线，{negative}/{valid.Length} 个有效读数 ≤ −3 W。",
                    "在轻负载下对照；也可能是机型的高负载补电策略。");
            if (duration >= 120 && p.Length >= tail.Length * .8 &&
                p[0].Percent - p[^1].Percent >= 2 && p.Zip(p.Skip(1)).All(x => x.First.Percent >= x.Second.Percent))
                return new("接电时电量下降", "电量持续下降；这不等于适配器实测瓦数。",
                    "先在轻负载下重复观察，再对照规格匹配的适配器。");
        }
        var n = s[^1];
        if (n.Ac == false) return n.Percent<=20
            ? new("正在使用电池", $"电量还剩 {n.Percent}%。", "建议保存工作，方便时接上电源。")
            : new("正在使用电池", "未检测到外接电源。", "用电情况会自动更新，无需手动开始诊断。");
        if (n.NetW < -1) return new("已接电，电池此刻在放电", "仅为当前读数，未达到持续放电条件。", "建议连续观察。");
        return n.Charging || n.NetW > 1
            ? new("已接电，正在充电", "电量接近充满时，充电可能变慢。", "充电进度会自动更新。")
            : new("已接电，未确认正在充电", "可能是已充满、限充、暂缓充电或设备缺少数据。", "未观察到足以判定硬件故障的证据。");
    }
}

public sealed class ChargeReminder
{
    private bool delivered;
    public static bool ValidThreshold(int n)=>n is >=50 and <=100;
    public void Reset()=>delivered=false;
    public bool Evaluate(Sample sample,int threshold)
    {
        if(sample.Ac==false) delivered=false;
        if(!ValidThreshold(threshold) || sample.Percent is not int percent || sample.NetW < -1) return false;
        if(percent<=threshold-3) delivered=false;
        if(delivered || sample.Ac!=true || percent<threshold) return false;
        if(!sample.Charging && sample.NetW is not >1 && threshold!=100) return false;
        delivered=true;return true;
    }
}
