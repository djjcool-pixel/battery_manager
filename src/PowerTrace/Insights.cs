using System;
using System.Collections.Generic;
using System.Linq;

namespace PowerTrace;

internal sealed record Totals(double Seconds,double Online,double DischargeOnAc,double Input,double Output,
    double Known,double High,double Low,int Starts,int Switches,double? Minimum,double? Maximum)
{
    public double? Average => Known>0 ? (Input-Output)*3600/Known : null;
    public string Summary => $"有效区间 {Seconds/60:0.#} 分钟   ·   接电 {Online/60:0.#} 分钟   ·   接电净放电 {DischargeOnAc/60:0.#} 分钟\n"+
        (Known>0?$"电池充入约 {Input:0.00} Wh   ·   放出约 {Output:0.00} Wh   ·   均值 {Average:+0.0;-0.0;0} W   ·   范围 {Minimum:0.#} ～ {Maximum:0.#} W\n":"缺少可积分的净功率\n")+
        $"观察到充电开始 {Starts} 次   ·   来源切换 {Switches} 次   ·   ≥90% {High/60:0.#} 分钟   ·   ≤20% {Low/60:0.#} 分钟";
}

internal static class Insights
{
    internal static int Interval(bool recording,bool visible,bool burst,bool? ac,bool stable) =>
        recording||burst ? 2 : visible ? 5 : ac==true&&stable ? 30 : 15;

    // Integrate only consecutive observations. Never extrapolate across a break.
    internal static Totals Measure(IReadOnlyList<Sample> rows,IEnumerable<PowerEvent> events)
    {
        double sec=0,ac=0,negative=0,input=0,output=0,known=0,high=0,low=0;
        int starts=0,switches=0;
        bool? prior=null;
        var edge=events.Where(e=>e.Kind is "source" or "sleep" or "resume").OrderBy(e=>e.Time).ToArray();
        foreach(var e in edge.Where(e=>e.Kind=="source"))
        {
            if(prior.HasValue&&e.Ac.HasValue&&prior!=e.Ac)switches++;
            prior=e.Ac;
        }
        int j=0;
        var watts=new List<double>();
        for(int i=1;i<rows.Count;i++)
        {
            var a=rows[i-1];var b=rows[i];
            double dt=(b.Time-a.Time).TotalSeconds;
            while(j<edge.Length&&edge[j].Time<=a.Time)j++;
            if(dt<=0||dt>40||b.Gap||a.Ac==null||b.Ac==null)continue;
            // A source transition can start charging, but energy across it is unknown.
            if(a.NetW<=1&&b.NetW>1&&b.Ac==true&&
               (j>=edge.Length||edge[j].Time>b.Time||
                edge[j].Kind=="source"&&a.Ac==false&&edge[j].Ac==true&&
                (j+1==edge.Length||edge[j+1].Time>b.Time)))starts++;
            if(a.Ac!=b.Ac||j<edge.Length&&edge[j].Time<b.Time)continue;
            sec+=dt;
            if(a.Ac==true)ac+=dt;
            if(a.Percent>=90)high+=dt;
            if(a.Percent<=20)low+=dt;
            if(a.NetW is not double u||b.NetW is not double v)continue;
            known+=dt;watts.Add(u);watts.Add(v);
            if(a.Ac==true&&u< -1&&v< -1)negative+=dt;
            // Integrate positive and negative triangles separately when zero is crossed.
            double sum=(u+v)*dt/7200;
            double pos=u*v<0 ? Math.Pow(Math.Max(u,v),2)*dt/(7200*Math.Abs(v-u)) : Math.Max(0,sum);
            input+=pos;output+=pos-sum;
        }
        return new(sec,ac,negative,input,output,known,high,low,starts,switches,
            watts.Count==0?null:watts.Min(),watts.Count==0?null:watts.Max());
    }

    internal static string Predict(IReadOnlyList<Sample> rows,List<Battery> packs,int target,double? historic)
    {
        if(rows.Count==0||packs.Count==0||packs.Any(p=>p.FullWh is not >0||p.RemainingWh is null or <0))return "容量数据不足，暂不预测";
        var x=rows[^1];
        if(x.Ac==null||x.NetW==null||Math.Abs(x.NetW.Value)<1||x.Ac==false&&x.NetW>0||x.NetW<0&&x.Charging)
            return "方向不稳定或功率不足，暂不预测";
        double remaining=packs.Sum(p=>p.RemainingWh!.Value),full=packs.Sum(p=>p.FullWh!.Value);
        if(remaining>full*1.05)return "容量读数冲突，暂不预测";
        var tail=new List<Sample>();
        for(int i=rows.Count-1;i>=0;i--)
        {
            var a=rows[i];
            if(x.Seconds-a.Seconds>900||a.Ac!=x.Ac||a.NetW is not double w||Math.Sign(w)!=Math.Sign(x.NetW.Value)||
                Math.Abs(w)<1||i<rows.Count-1&&rows[i+1].Seconds-a.Seconds>40)break;
            tail.Add(a);
            if(a.Gap)break;
        }
        if(tail.Count<3||x.Seconds-tail[^1].Seconds<20)return "等待至少 20 秒连续同向读数";
        string Eta(double energy,double? rate)
        {
            if(energy<=0)return "已达到";
            if(rate is null or <1||energy/rate>72)return "样本不足";
            var t=TimeSpan.FromMinutes(Math.Ceiling(energy/rate.Value*60));
            return $"{(int)t.TotalHours} 小时 {t.Minutes} 分";
        }
        tail.Reverse();
        var recent=tail.Where(s=>s.Seconds>=x.Seconds-65).ToList();
        double? Rate(List<Sample> s)=>Math.Abs(Measure(s,Array.Empty<PowerEvent>()).Average??0);
        var avg=Rate(tail);
        if(x.Ac==true&&x.NetW>0)
            return $"预计到 {target}%　{Eta(full*target/100-remaining,avg)}　 ·　充满 {Eta(full-remaining,avg)}（末段可能减速）";
        if(x.Ac==true)return "外接供电下净放电，暂不推算独立续航";
        return $"预计续航　近期 {Eta(remaining,Rate(recent))}　 ·　平滑 {Eta(remaining,x.Seconds-tail[0].Seconds>=300?avg:null)}　 ·　历史 {Eta(remaining,historic)}";
    }

    internal static string Charges(Sample[] samples,PowerEvent[] events)
    {
        int first=-1;
        var segments=new Queue<string>();
        var edges=events.Where(e=>e.Kind is "source" or "sleep" or "resume").OrderBy(e=>e.Time).ToArray();
        int j=0;
        for(int i=0;i<=samples.Length;i++)
        {
            bool active=i<samples.Length&&samples[i].Ac==true&&samples[i].NetW>1;
            if(i>0)while(j<edges.Length&&edges[j].Time<=samples[i-1].Time)j++;
            if(first>=0&&(!active||samples[i].Gap||(samples[i].Time-samples[i-1].Time).TotalSeconds>40||
                j<edges.Length&&edges[j].Time<samples[i].Time))
            {
                var a=samples[first];var b=samples[i-1];
                if(i-first>1)
                {
                    var m=Measure(samples[first..i],Array.Empty<PowerEvent>());
                    segments.Enqueue($"{a.Time.LocalDateTime:MM-dd HH:mm:ss} – {b.Time.LocalDateTime:HH:mm:ss}   {a.Percent?.ToString()??"—"}% → {b.Percent?.ToString()??"—"}%   约 {m.Input:0.00} Wh");
                    if(segments.Count>30)segments.Dequeue();
                }
                first=-1;
            }
            if(active&&first<0)first=i;
        }
        return segments.Count==0?"暂无连续充电读数":string.Join("\n",segments.Reverse());
    }

    internal static string Evidence(Sample[] rows,PowerEvent[] events)
    {
        if(rows.Length==0)return "无有效样本";
        var total=Measure(rows,events);
        double d=(rows[^1].Time-rows[0].Time).TotalSeconds;
        var coverage=d>0?Math.Min(100,100*total.Known/d):0;
        var dips=rows.Where(x=>x.Ac==true&&x.NetW< -1&&x.Cpu.HasValue).ToList();
        return $"{rows.Length} 个样本　·　跨度 {d/60:0.0} 分钟　·　功率覆盖 {coverage:0}%\n"+total.Summary+
            (d<120||coverage<80?"\n证据有限，持续时长或有效覆盖不足。":"")+
            (dips.Count>0?$"\n接电净放电时平均 CPU {dips.Average(x=>x.Cpu):0}%（仅时间关联）":"");
    }
}
