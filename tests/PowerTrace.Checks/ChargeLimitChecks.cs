using System;

namespace PowerTrace;

internal static class ChargeLimitChecks
{
    internal static void Run(Action<bool,string> check)
    {
        var platform=new ChargePlatform("HASEE Computer","NH5x_NH7xHP");
        check(DellChargeTool.Find(platform)==null&&platform.Guide.Contains("FlexiCharger"),"Clevo guidance without cross-vendor writes");
        check(!DellChargeTool.SignedByDell(System.IO.Path.Combine(Environment.SystemDirectory,"kernel32.dll")),
            "reject non-Dell Windows binary before any execution");
        check(!platform.HaseeFlex&&(platform with {Bios="1.07.06ITHZX1"}).HaseeFlex,"only validated Hasee firmware selected");
        var off=FlexPolicy.Decode(0x00645f00,0x00645f00);
        check(off==new FlexPolicy(false,95,100),"legacy BIOS disabled with retained thresholds");
        var on=FlexPolicy.Decode(0x00503201,0x00503201);
        check(on==new FlexPolicy(true,50,80),"legacy BIOS enabled 50-80");
        bool Reject(int result,uint value)
        {
            try{FlexPolicy.Decode(result,value);return false;}
            catch(InvalidOperationException){return true;}
        }
        check(Reject(0,0)&&Reject(-1,uint.MaxValue)&&Reject(0,0x00645f00)&&Reject(0x645f02,0x645f02)&&
            Reject(0x505001,0x505001),"unsupported, mismatched and invalid firmware data blocked");
        var model=off;
        var packets=new System.Collections.Generic.List<string>();
        int queries=0;
        var flex=new FlexController(()=>{queries++;return model;},data=>{
            packets.Add(Convert.ToHexString(data));
            model=data[3]==6?model with {Start=data[0],Stop=data[1]}:model with {Enabled=data[0]==1};
        });
        check(flex.ApplyConfirmed(off,on)==on&&string.Join(",",packets)=="32500006,01000005","simulated thresholds before status");
        check(queries==3,"one preflight, one interval check and one final readback");
        check(flex.ApplyConfirmed(on,off)==off&&packets[2]=="5F640006"&&packets[3]=="00000005","simulated exact restore");
        bool Refused(FlexController api,FlexPolicy expected,FlexPolicy desired)
        {
            try{api.ApplyConfirmed(expected,desired);return false;}
            catch(InvalidOperationException){return true;}
        }
        check(Refused(flex,on,off)&&packets.Count==4,"stale Clevo preview blocks write");
        int count=0;
        check(Refused(new FlexController(()=>off,_=>count++),off,on)&&count==1,"no enable after failed threshold stage");
        check(flex.ApplyConfirmed(off,off)==off&&packets.Count==4,"no redundant firmware commands");
        var before=new ChargePolicy("Adaptive");
        var after=new ChargePolicy("Custom",50,80);
        check(ChargePolicy.Parse("PrimaryBattChargeCfg=Custom:50-80\r\n")==after&&
            after.Argument=="Custom:50-80","Dell documented charge format");
        check(ChargePolicy.Parse("PrimaryBattChargeCfg=Custom:95-100")?.Valid==true&&
            ChargePolicy.Parse("PrimaryBattChargeCfg=Custom:50-55")?.Valid==true,"charge limits boundary pairs");
        check(ChargePolicy.Parse("PrimaryBattChargeCfg=Custom:50-54")==null&&
            ChargePolicy.Parse("PrimaryBattChargeCfg=Custom:49-90")==null&&
            ChargePolicy.Parse("PrimaryBattChargeCfg=Custom:95-101")==null&&
            ChargePolicy.Parse("PrimaryBattChargeCfg=Custom")==null&&
            ChargePolicy.Parse("PrimaryBattChargeCfg=Adaptive\nPrimaryBattChargeCfg=Express")==null,"reject ambiguous or invalid policies");
        var device=before;
        int writes=0,reads=0;
        bool ignore=false;
        var controller=new ChargeController(request=>{
            if(request==null)reads++;
            else{writes++;if(!ignore)device=request;}
            return "PrimaryBattChargeCfg="+device.Argument;
        });
        controller.ApplyConfirmed(before,after);
        check(writes==1&&reads==2&&device==after,"preflight and readback around one authorized write");
        controller.ApplyConfirmed(after,after);
        check(writes==1,"no-op does not write firmware");
        bool Fails(ChargePolicy from,ChargePolicy to)
        {
            try{controller.ApplyConfirmed(from,to);return false;}
            catch(InvalidOperationException){return true;}
        }
        check(Fails(before,after)&&writes==1,"stale preview refused");
        ignore=true;
        check(Fails(after,before)&&writes==2,"silent firmware refusal detected");
        ignore=false;
        controller.ApplyConfirmed(after,before);
        check(device==before&&writes==3,"restore original adaptive mode");
    }
}
