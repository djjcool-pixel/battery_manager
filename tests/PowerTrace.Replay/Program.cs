using PowerTrace;
var epoch=DateTimeOffset.UnixEpoch;
Sample Read(int t, bool? ac, int? p, double? w, bool gap=false, bool charging=false)
    =>new(epoch.AddSeconds(t),t,ac,p,charging,w,null,gap);
PowerEvent Event(int t,bool? ac,string kind="source")=>new(epoch.AddSeconds(t),t,ac,kind);
var pass=0;
void Assert(string name,bool yes)
{
    if(!yes)throw new Exception("FAIL: "+name);
    pass++;Console.WriteLine("PASS: "+name);
}
Finding D(IEnumerable<Sample> s,params PowerEvent[] e)=>Diagnosis.Evaluate(s,e);
Assert("no telemetry",D(Array.Empty<Sample>()).Title=="供电状态未知");
Assert("steady charging",D(new[]{Read(0,true,40,12,charging:true)}).Title=="已接电，正在充电");
Assert("missing watts",D(new[]{Read(0,true,80,null)}).Title=="已接电，未确认正在充电");
Assert("low battery advice",D(new[]{Read(0,false,20,-15)}).Next.Contains("保存工作"));
Assert("ordinary battery use requires no diagnosis",D(new[]{Read(0,false,50,-15)}).Next.Contains("无需手动"));
Assert("battery only",D(new[]{Read(0,false,80,-15)}).Title=="正在使用电池");
Assert("sustained load",D(Enumerable.Range(0,31).Select(i=>Read(i*5,true,70,-6))).Title=="接电时持续净放电");
Assert("brief dip",D(Enumerable.Range(0,15).Select(i=>Read(i*5,true,70,-6))).Title=="已接电，电池此刻在放电");
Assert("sparse coverage",D(Enumerable.Range(0,9).Select(i=>Read(i*25,true,70,-6))).Title=="已接电，电池此刻在放电");
Assert("missing watt coverage",D(Enumerable.Range(0,31).Select(i=>Read(i*5,true,70,i>28?-6:null))).Title=="已接电，电池此刻在放电");
Assert("capacity-only decline",D(Enumerable.Range(0,31).Select(i=>Read(i*5,true,73-i/10,null))).Title=="接电时电量下降");
Assert("estimate recalibration is not monotonic decline",D(Enumerable.Range(0,31).Select(i=>Read(i*5,true,i==15?81:73-i/10,null))).Title=="已接电，未确认正在充电");
Assert("sleep gap",D(Enumerable.Range(0,31).Select(i=>Read(i*5,true,70,-6,gap:i==20))).Title=="已接电，电池此刻在放电");
Assert("double disconnect",D(new[]{Read(30,true,80,null)},Event(0,true),Event(10,false),Event(11,true),Event(20,false),Event(21,true)).Title=="观察到反复切换电源");
Assert("sleep clears continuity",D(new[]{Read(30,true,80,null)},Event(0,true),Event(10,false),Event(11,null,"sleep"),Event(20,true),Event(21,false),Event(22,true)).Title!="观察到反复切换电源");
Assert("unknown source clears continuity",D(new[]{Read(30,true,80,null)},Event(0,true),Event(10,false),Event(11,null),Event(20,true),Event(21,false),Event(22,true)).Title!="观察到反复切换电源");
Assert("health has no false zero",new Battery(1,null,null,45,60,null,null).Health==75 && new Battery(1,null,null,45,0,null,null).Health is null);
var reminder=new ChargeReminder();
Assert("invalid threshold rejected",!ChargeReminder.ValidThreshold(49) && !ChargeReminder.ValidThreshold(101));
Assert("charge reminder only when charging",!reminder.Evaluate(Read(0,true,81,-1),80));
Assert("charge reminder first crossing",reminder.Evaluate(Read(10,true,80,10),80));
Assert("charge reminder does not repeat",!reminder.Evaluate(Read(20,true,82,10),80));
reminder.Evaluate(Read(30,false,82,-10),80);
Assert("charge reminder rearms after unplug",reminder.Evaluate(Read(40,true,82,10),80));
Assert("missing capacity does not notify",!reminder.Evaluate(Read(50,true,null,10),80));
// Extra synthetic cases. Evaluates domain logic only. No hardware or persistence.
void Check(string label, string expected, string actual)
{
    Assert(label+" expected="+expected+" actual="+actual, expected==actual);
}
var samples=Enumerable.Range(0,25).Select(i=>Read(i*5,true,70,-6)).ToArray();
var normal=new[]{Read(590,true,80,6)};
var switching="观察到反复切换电源";
var online="已接电，正在充电";
var shortDip="已接电，电池此刻在放电";
Check("S1 switching events 550 s apart",online,D(normal,Event(0,true,"begin"),Event(10,false),Event(12,true),Event(560,false),Event(561,true)).Title);
Check("S2 two drops inside window, prior AC sample but no AC event in window",switching,
    D(new[]{Read(0,true,70,6),Read(15,true,70,6)},Event(5,false),Event(6,true),Event(10,false),Event(11,true)).Title);
Check("S3 AC interrupted between samples",shortDip,D(samples,Event(0,true),Event(96,false),Event(99,true)).Title);
Check("S4 timestamp gap >20 s",shortDip,D(samples.Where(x=>x.Seconds<50||x.Seconds>=75)).Title);
Check("S5 two complete drops within 60 s",switching,D(new[]{Read(50,true,80,6)},Event(0,true),Event(5,false),Event(6,true),Event(10,false),Event(11,true)).Title);
Check("S6 one drop before sleep and one after, continuity reset by policy",online,D(normal,Event(400,true),Event(410,false),Event(411,true),Event(430,null,"sleep"),Event(450,null,"resume"),Event(460,true),Event(470,false),Event(471,true)).Title);
var rr=new ChargeReminder();
rr.Evaluate(Read(0,true,80,10),80);
rr.Evaluate(Read(10,false,null,-5),80);
Check("S7 rearm after unplug with missing percent","True",rr.Evaluate(Read(15,true,82,10),80).ToString());
Check("S8 conflicting evidence -6 W, charging flag true, reminder suppressed","False",new ChargeReminder().Evaluate(Read(0,true,80,-6,charging:true),80).ToString());
Check("S9 flags true, -6 W, diagnostic title",shortDip,D(new[]{Read(0,true,80,-6,charging:true)}).Title);
Check("S10 valid 100 percent plugged, no charge flag","True",new ChargeReminder().Evaluate(Read(0,true,100,0),100).ToString());
Check("S11 unobserved AC at final sample","供电状态未知",D(new[]{Read(0,null,80,0)}).Title);
Check("S12 two switches, latest AC unknown, preserve unknown as primary status","供电状态未知",D(new[]{Read(30,null,80,0)},Event(0,true),Event(5,false),Event(6,true),Event(10,false),Event(11,true),Event(30,null)).Title);

Console.WriteLine($"Replay cases: {pass} passed.");
