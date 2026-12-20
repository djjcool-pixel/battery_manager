using System;
using System.Collections.Generic;

namespace PowerTrace;

internal static partial class Insights
{
    // Keep the measured rate and the range of comparable scenarios separate.
    // The endpoints are not a calibrated statistical confidence interval.
    internal static string Predict(IReadOnlyList<Sample> rows,List<Battery> packs,int target,Habits? history,double since=0)
        =>Predict(rows,packs,target,history,since,out _);

    internal static string Predict(IReadOnlyList<Sample> rows,List<Battery> packs,int target,Habits? history,double since,out double? expectedW)
    {
        expectedW=null;
        if(rows.Count==0||packs.Count==0)return "容量数据不足，暂不预测";
        var x=rows[^1];
        if(x.Ac==null||x.NetW is not double watts||!double.IsFinite(watts)||Math.Abs(watts)<=1||
           x.Ac==false&&watts>0||watts<0&&x.Charging)return "充放电方向或功率不明确，暂不预测";
        if(x.Ac==true&&watts<0)return "接电时电池也在供电，暂不估算独立续航";
        double remaining=0,full=0;
        foreach(var pack in packs)
        {
            if(pack.FullWh is not double capacity||pack.RemainingWh is not double left||
                !double.IsFinite(capacity+left)||capacity<=0||left<0)return "容量数据不足，暂不预测";
            if(left>capacity*1.05)return "容量读数冲突，暂不预测";
            remaining+=left;full+=capacity;
        }
        if(!double.IsFinite(remaining+full)||x.Percent is int pct&&Math.Abs(remaining/full*100-pct)>10)
            return "剩余容量与电量百分比不一致，暂不预测";
        if(watts<0&&(remaining==0||x.Percent<=1))return "电量即将耗尽，请及时接电";

        // Clip trapezoids at exact minute boundaries, independent of foreground/tray cadence.
        Span<double> energy=stackalloc double[5];
        energy.Clear();
        double span=0,latest=0,sameLoad=0;
        int intervals=0;
        for(int i=rows.Count-1;i>0&&span<300;i--)
        {
            var a=rows[i-1];var b=rows[i];
            double dt=b.Seconds-a.Seconds,wall=(b.Time-a.Time).TotalSeconds;
            if(a.Seconds<since||b.Gap||a.Ac!=x.Ac||!(dt>0&&dt<=40)||wall<=0||wall>40||Math.Abs(dt-wall)>2||
                a.NetW is not double u||!double.IsFinite(u)||Math.Abs(u)<=1||
                (u>0)!=(watts>0)||u<0&&a.Charging||Math.Abs((b.Percent-a.Percent)??0)>=4)break;
            double end=Math.Min(300,span+dt);
            double startW=Math.Abs(b.NetW!.Value),slope=(Math.Abs(u)-startW)/dt;
            if(span<20)
            {
                double width=Math.Min(20,end)-span;
                latest+=width*(startW+slope*width/2);
            }
            if(span<60&&x.Cpu is >=0 and <=100&&a.Cpu is >=0 and <=100&&b.Cpu is >=0 and <=100&&
                Habits.Load(a.Cpu.Value)==Habits.Load(x.Cpu.Value)&&Habits.Load(b.Cpu.Value)==Habits.Load(x.Cpu.Value))
                sameLoad+=Math.Min(end,60)-span;
            for(double at=span;at<end;)
            {
                int k=(int)(at/60);
                double next=Math.Min(end,(k+1)*60);
                energy[k]+=(next-at)*(startW+slope*((at-span)+(next-at))/2);
                at=next;
            }
            intervals++;span=end;
        }
        if(span<60||intervals<3)return "正在估算，请保持正常使用，需至少 1 分钟连续读数";
        double recent=energy[0]/60;
        if(!double.IsFinite(recent)||latest/20>recent*1.5||latest/20<recent*.6||
            Math.Abs(watts)>recent*2||Math.Abs(watts)<recent*.4)
            return "功率刚有较大变化，稳定后会重新估算";
        double low=recent,high=recent;
        int minutes=(int)(span/60);
        for(int k=1;k<minutes;k++)
        {
            low=Math.Min(low,energy[k]/60);high=Math.Max(high,energy[k]/60);
        }
        if(high>low*2.5)return "近几分钟功率波动较大，稳定后会重新估算";
        int days=0;
        if(watts<0&&sameLoad>=48&&history?.RuntimeReference(x.Cpu,x.Time.LocalDateTime) is { } basis&&
            basis.Watts>=recent*.67&&basis.Watts<=recent*1.5)
        {
            low=Math.Min(low,basis.Watts);high=Math.Max(high,basis.Watts);days=basis.Days;
        }
        double needed=remaining;
        string label="预计还能使用";
        if(watts>0)
        {
            if(target<50||target>=100||x.Percent>=target||remaining>=full*target/100)target=100;
            needed=full*target/100-remaining;
            if(needed<=0)return "已达到估算的满充容量";
            label=target==100?"预计充满还需":$"预计充至提醒电量 {target}% 还需";
        }
        double lower=needed/high*60,upper=needed/low*60;
        if(!double.IsFinite(upper)||upper>72*60||lower<=0)return "估算时间超出可靠范围";
        // Power equivalent of the midpoint of the unrounded runtime range.
        if(watts<0 && minutes>=5)expectedW=needed*120/(lower+upper);
        string duration=upper<5?"不足 5 分钟":lower<5?$"不到 {Math.Ceiling(upper/5)*5:0} 分钟":
            upper-lower<5?"约 "+Duration((int)Math.Round((lower+upper)/10)*5):
            $"{Duration((int)Math.Floor(lower/5)*5)} 至 {Duration((int)Math.Ceiling(upper/5)*5)}";
        string source=days>0?$"近 {minutes} 分钟及过去 {days} 天相似负载":$"近 {minutes} 分钟的功率";
        return $"{label} {duration}  ·  参考{source}"+(watts>0?"，末段充电可能变慢":"，用法改变时会更新");
    }

    private static string Duration(int minutes)=>minutes<5?"不足 5 分钟":
        minutes<60?$"{minutes} 分钟":minutes%60==0?$"{minutes/60} 小时":$"{minutes/60} 小时 {minutes%60} 分钟";
}
