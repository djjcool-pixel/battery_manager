using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace PowerTrace;

internal sealed partial class Dashboard
{
    internal class ChargeDevice(ChargePlatform platform,string? dell)
    {
        internal bool Flex=>platform.HaseeFlex;
        internal string Id=>platform.Maker+"|"+platform.Model+"|"+platform.Bios;
        internal string Name=>Flex?"FlexiCharger":"Dell";
        internal bool Accept(ChargePolicy value)=>Flex?
            (value.Mode is "Custom" or "FlexOff")&&AsFlex(value).Valid:value.Valid;
        private static FlexPolicy AsFlex(ChargePolicy p)=>new(p.Mode=="Custom",p.Start,p.Stop);
        private ChargeController Dell=>new(value=>DellChargeTool.Execute(dell!,value));
        internal virtual ChargePolicy Read()
        {
            if(!Flex)return Dell.Read();
            using var bridge=new FlexBridge();
            var policy=bridge.Read();
            return new(policy.Enabled?"Custom":"FlexOff",policy.Start,policy.Stop);
        }
        internal virtual ChargePolicy Apply(ChargePolicy from,ChargePolicy to,Action beforeWrite)
        {
            if(!Accept(from)||!Accept(to))throw new InvalidOperationException("此硬件不支持所选范围。");
            if(!Flex)return Dell.ApplyConfirmed(from,to,beforeWrite);
            using var bridge=new FlexBridge();
            var confirmed=bridge.ApplyConfirmed(AsFlex(from),AsFlex(to),beforeWrite);
            return new(confirmed.Enabled?"Custom":"FlexOff",confirmed.Start,confirmed.Stop);
        }
        internal ChargePolicy Full(ChargePolicy current)=>Flex?current with {Mode="FlexOff"}:new("Standard");
    }

    private readonly WrapPanel chargeHome=new(){Visibility=Visibility.Collapsed};
    private Action<Sample>? tickCharge;
    private Action? refreshCharge;
    private bool chargeBusy;
    private bool allowChargeStartup;
    private void AddChargeLimit(StackPanel panel,ChargeDevice? testCharge)
    {
        var device=ChargePlatform.Detect();
        var status=Text("",14);
        AutomationProperties.SetName(status,"硬件充电上限状态");

        if(testCharge!=null){BuildModes(panel,status,testCharge);return;}
        var path=DellChargeTool.Find(device);
        if(!device.HaseeFlex&&path==null)
        {
            panel.Children.Add(PanelCard(status));
            status.Text=device.Dell?"未找到 Dell Command | Configure 的 64 位工具。":
                (device.Model.Length>0?device.Model+" · ":"")+device.Guide;
            panel.Children.Add(Text("电量提醒只发送通知，不会停止充电。",13));
            return;
        }
        BuildModes(panel,status,new ChargeDevice(device,path));
    }
}
