using System;

namespace PowerTrace;

// Non-overlapping forward tests. No extra sampling, timer or persistent data.
internal sealed class ForecastAudit
{
    private double expected,elapsed,energy,totalError;
    internal int Count { get; private set; }
    internal bool Pending=>expected>0;
    internal double Error=>Count==0?0:totalError/Count;

    internal void Start(double? watts)
    {
        if(!Pending && watts is >0 && double.IsFinite(watts.Value))expected=watts.Value;
    }

    internal void Advance(Sample? a,Sample b,bool consecutive)
    {
        if(!Pending)return;
        double dt=b.Seconds-(a?.Seconds??b.Seconds);
        if(!consecutive||a==null||a.Gap||b.Gap||a.Ac!=false||b.Ac!=false||a.Charging||b.Charging||
           !(dt>0&&dt<=40)||Math.Abs((b.Time-a.Time).TotalSeconds-dt)>2||b.Time<=a.Time||
           Math.Abs((b.Percent-a.Percent)??0)>=4||
           a.NetW is not double u||b.NetW is not double v||!double.IsFinite(u)||!double.IsFinite(v)||u>=0||v>=0)
        {
            expected=elapsed=energy=0;
            return;
        }
        double width=Math.Min(dt,600-elapsed);
        energy-=width*(u+(v-u)*width/(2*dt));
        elapsed+=width;
        if(elapsed<600)return;
        double error=Math.Abs(expected*600/energy-1)*100;
        if(double.IsFinite(error)){totalError+=error;Count++;}
        expected=elapsed=energy=0;
    }
}
