using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Threading.Tasks;

namespace PowerTrace;

internal sealed partial class Dashboard
{
    private static string PlanPath=>Path.Combine(History.Folder,"charging.json");

    private void BuildModes(StackPanel panel,TextBlock status,ChargeDevice device)
    {
        var journal=new ChargeJournal(PlanPath);
        ChargePlan? plan=null;
        string warning="";
        var hint=Text("",13);
        var compact=Text("",14,true);
        chargeHome.Children.Add(compact);
        chargeHome.Children.Add(ButtonFor("管理充电",()=>{
            tabs.SelectedIndex=3;
            panel.Dispatcher.InvokeAsync(()=>panel.BringIntoView());
        }));
        var edit=new StackPanel{Visibility=Visibility.Collapsed};
        var modes=new WrapPanel();
        var explanation=Text("电池养护 50%–60%   ·   智能均衡按习惯调整   ·   外出准备临时充满",13);
        var custom=new WrapPanel{Visibility=Visibility.Collapsed};
        ComboBox Choose(string label,int[] values)
        {
            custom.Children.Add(Text(label,14));
            var box=new ComboBox{ItemsSource=values,Width=88,Margin=new Thickness(6,0,12,6)};
            AutomationProperties.SetName(box,label);
            custom.Children.Add(box);
            return box;
        }
        var start=Choose("起充 (%)",device.Flex?new[]{40,50,60,70,80,95}:Enumerable.Range(50,46).ToArray());
        var stop=Choose("停充 (%)",device.Flex?new[]{60,70,80,90,100}:Enumerable.Range(55,46).ToArray());
        var extras=new WrapPanel();
        var cancelTrip=ButtonFor("结束外出准备",()=>{});
        var pause=ButtonFor("停止自动调整",()=>{});
        var restore=ButtonFor("恢复原策略",()=>{});
        var disable=ButtonFor("关闭限充",()=>{});
        var read=ButtonFor("读取充电策略",()=>{});
        status.Text=device.Name+" · 读取主板策略后可管理充电。";
        panel.Children.Add(hint);
        panel.Children.Add(edit);
        edit.Children.Add(explanation);
        edit.Children.Add(modes);
        edit.Children.Add(custom);
        edit.Children.Add(extras);
        panel.Children.Add(read);
        foreach(var button in new[]{cancelTrip,pause,disable,restore})extras.Children.Add(button);

        ChargeAdvice Advice()=>ChargeAdvice.From(persist&&habits?.Day(0).Date==DateTime.Today?habits:null);
        void Render()
        {
            if(plan==null)return;
            var a=Advice();
            var trip=plan.Mode==ChargeMode.Trip;
            var smart=plan.Mode==ChargeMode.Smart;
            status.Text=device.Name+" · "+plan.Title+" · "+plan.Expected.Label;
            string note=trip?"充满、拔电或满 24 小时后恢复"+plan.ReturnTo!.Title+"。请保持程序运行。":
                smart&&!persist?"历史已暂停，保留当前阈值。":!persist?"开启本地历史后可根据习惯推荐充电范围。":
                a.Reason+(a.Ready?$"建议 {a.Target.Start}%–{a.Target.Stop}%。":"");
            hint.Text=warning.Length>0?warning:note;
            compact.Text=warning.Length>0?"充电管理已暂停，请核对策略":trip?"外出准备 · 充满后自动恢复":
                plan.Mode==ChargeMode.Manual&&a.Ready&&a.Target!=plan.Expected?$"按近期习惯，建议 {a.Target.Start}%–{a.Target.Stop}% 充电":
                plan.Title+" · "+plan.Expected.Label;
            chargeHome.Visibility=edit.Visibility=Visibility.Visible;
            explanation.Visibility=modes.Visibility=trip?Visibility.Collapsed:Visibility.Visible;
            cancelTrip.Visibility=trip?Visibility.Visible:Visibility.Collapsed;
            pause.Visibility=smart?Visibility.Visible:Visibility.Collapsed;
            restore.Visibility=!trip&&plan.Expected!=plan.Original?Visibility.Visible:Visibility.Collapsed;
            disable.Visibility=!trip&&plan.Expected.Mode=="Custom"?Visibility.Visible:Visibility.Collapsed;
        }

        bool Compatible(ChargePlan p)=>p.Device==device.Id&&Enum.IsDefined(p.Mode)&&p.Expected!=null&&
            p.Original!=null&&device.Accept(p.Expected)&&device.Accept(p.Original)&&
            (p.Mode==ChargeMode.Trip?p.ReturnTo is {Mode:not ChargeMode.Trip,Pending:false} back&&Compatible(back)&&
                p.Expected==device.Full(back.Expected):p.ReturnTo==null);

        async Task Run(ChargePlan? next)
        {
            if(chargeBusy||exiting)return;
            chargeBusy=true;
            panel.IsEnabled=false;
            var previous=plan;
            try
            {
                warning="";
                if(next==null)
                {
                    var actual=await Task.Run(device.Read);
                    ChargePlan? saved;
                    try{saved=journal.Load();}
                    catch(Exception ex) when(ex is System.Text.Json.JsonException or InvalidDataException)
                    {
                        warning="本地策略文件损坏。已暂停自动调整，重新选择模式可重建。";
                        saved=null;
                    }
                    if(saved!=null&&(!Compatible(saved)||saved.Pending||saved.Expected!=actual))
                    {
                        warning="上次操作中断或硬件设置已变化。请核对后重新选择模式。";
                        plan=ChargePlan.Initial(device.Id,actual) with {Original=Compatible(saved)?saved.Original:actual};
                    }
                    else plan=saved??ChargePlan.Initial(device.Id,actual);
                }
                else
                {
                    if(previous==null||!Compatible(next))throw new InvalidDataException();
                    plan=await Task.Run(()=>journal.Change(previous,next,device.Read,device.Apply));
                }
                start.SelectedItem=plan.Expected.Mode=="Custom"?plan.Expected.Start:50;
                stop.SelectedItem=plan.Expected.Mode=="Custom"?plan.Expected.Stop:80;
                custom.Visibility=Visibility.Collapsed;
                Render();
            }
            catch(Exception e)
            {
                plan=null;
                edit.Visibility=Visibility.Collapsed;
                status.Text=device.Name+" · "+(e is InvalidOperationException?e.Message:"无法核对硬件或本地充电设置。");
                hint.Text="自动操作已暂停。请重新读取并核对当前策略。";
                compact.Text="请检查充电策略";
                chargeHome.Visibility=Visibility.Visible;
            }
            finally{chargeBusy=false;panel.IsEnabled=true;}
        }

        void Preview(ChargePlan? next,string details="")
        {
            if(plan==null||next==null||chargeBusy)return;
            if(!device.Accept(next.Expected)){MessageBox.Show(this,"请调整起止范围。起充值应比停充值至少低 5 个百分点。");return;}
            var previous=plan;
            string message=$"当前：{previous.Expected.Label}\n目标：{next.Title} · {next.Expected.Label}\n\n"+details+
                "设置会保存在主板上，退出软件后仍可能生效。是否继续？";
            chargeBusy=true;
            MessageBoxResult answer;
            try{answer=MessageBox.Show(this,message,"确认充电策略",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No);}
            finally{chargeBusy=false;}
            if(answer==MessageBoxResult.Yes&&plan==previous)_=Run(next);
        }
        void Select(ChargeMode mode,ChargePolicy target,string details="")=>
            Preview(plan?.Select(mode,target,DateTimeOffset.UtcNow),details);
        modes.Children.Add(ButtonFor("电池养护",()=>Select(ChargeMode.Care,new("Custom",50,60),"适合长期接电使用。\n")));
        modes.Children.Add(ButtonFor("智能均衡",()=>{
            var a=Advice();
            Select(ChargeMode.Smart,a.Target,a.Reason+"\n同意程序在接电时根据近 7 天记录自动切换 50–60%、50–80% 或 70–90%，两次自动调整至少相隔 24 小时。可随时停止。\n");
        }));
        modes.Children.Add(ButtonFor("外出准备",()=>{
            if(plan==null)return;
            if(stale||samples.Count==0||samples[^1].Ac!=true||samples[^1].Percent is not (<100 and >=0))
            {MessageBox.Show(this,"请在已接电且电量未满时使用外出准备。");return;}
            Select(ChargeMode.Trip,device.Full(plan.Expected),"临时允许充满。充满、拔电或满 24 小时后自动恢复原策略。完全退出期间无法恢复，下次运行时继续检查。\n");
        }));
        modes.Children.Add(ButtonFor("自定义",()=>custom.Visibility=custom.IsVisible?Visibility.Collapsed:Visibility.Visible));
        custom.Children.Add(ButtonFor("预览限充设置",()=>{
            if(start.SelectedItem is int a&&stop.SelectedItem is int b)Select(ChargeMode.Custom,new("Custom",a,b));
        }));
        read.Click+=(_,_)=>_=Run(null);
        cancelTrip.Click+=(_,_)=>Preview(plan?.ReturnTo);
        restore.Click+=(_,_)=>{if(plan!=null)Select(ChargeMode.Manual,plan.Original);};
        disable.Click+=(_,_)=>{if(plan!=null)Select(ChargeMode.Manual,device.Full(plan.Expected));};
        pause.Click+=(_,_)=>{if(plan!=null)_=Run(plan.Select(ChargeMode.Manual,plan.Expected,DateTimeOffset.UtcNow));};

        refreshCharge=Render;
        DateTime lastCheck=default,lastDecision=default;
        bool initialized=false;
        tickCharge=x=>{
            if(chargeBusy||exiting)return;
            if(!initialized&&allowChargeStartup)
            {
                initialized=true;
                if(plan==null&&(device.Flex||File.Exists(PlanPath))){_=Run(null);return;}
            }
            if(plan?.Mode==ChargeMode.Trip)
            {
                if(plan.Next(DateTimeOffset.UtcNow,x.Ac,x.Percent,Advice()) is {} back)_=Run(back);
                return;
            }
            if(plan?.Mode!=ChargeMode.Smart||!persist||history==null||x.Ac!=true)return;
            if(habits?.Day(0).Date!=DateTime.Today)
            {
                if(DateTime.Now-lastCheck>TimeSpan.FromMinutes(2)){lastCheck=DateTime.Now;RefreshReport();}
                return;
            }
            if(DateTimeOffset.UtcNow-plan.Changed<TimeSpan.FromDays(1)||lastDecision==DateTime.Today)return;
            lastDecision=DateTime.Today;
            if(plan.Next(DateTimeOffset.UtcNow,x.Ac,x.Percent,Advice()) is {} auto)_=Run(auto);
        };
    }
}
