using System;
using System.IO;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Threading.Tasks;

namespace PowerTrace;

internal sealed partial class Dashboard
{
    internal static int SnapCharge(System.Collections.Generic.IEnumerable<int> values,double value,int other,bool low)
        =>values.Where(i=>low?other-i>=5:i-other>=5).MinBy(i=>Math.Abs(value-i));
    private static string PlanPath=>Path.Combine(History.Folder,"charging.json");

    private void BuildModes(StackPanel panel,TextBlock status,ChargeDevice device)
    {
        var journal=new ChargeJournal(PlanPath);
        ChargePlan? plan=null;
        string warning="";
        var hint=Text("",13);
        var compact=Text("",14,true);
        chargeHome.Children.Add(compact);
        if(!SystemParameters.HighContrast)compact.SetResourceReference(ForegroundProperty,"AcInk");
        var edit=new StackPanel{Visibility=Visibility.Collapsed};
        var modes=new UniformGrid{Columns=2,Margin=new Thickness(-4,0,-4,4)};
        modes.SizeChanged+=(_,e)=>{int columns=e.NewSize.Width<475?1:2;if(modes.Columns!=columns)modes.Columns=columns;};
        var explanation=Text("选择充电模式",17,true);
        var band=new ChargeBand();
        var hero=new StackPanel();
        var header=new DockPanel();
        var level=Text("—",25,true);
        DockPanel.SetDock(level,Dock.Right);
        header.Children.Add(level);
        var battery=Text("\uEBA4",23);
        battery.FontFamily=new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        battery.Margin=new Thickness(0,3,8,0);
        if(!SystemParameters.HighContrast)battery.SetResourceReference(ForegroundProperty,"AcInk");
        DockPanel.SetDock(battery,Dock.Right);
        header.Children.Add(battery);
        var title=Text("主板充电策略",20,true);
        header.Children.Add(title);
        hero.Children.Add(header);
        hero.Children.Add(status);
        hero.Children.Add(band);
        hero.Children.Add(hint);
        panel.Children.Add(PanelCard(hero,18));
        int? percent=null;
        ChargePlan? draft=null,queued=null;
        long queuedAt=0;
        var confirmBox=new StackPanel();
        var confirmNote=Text("",14);
        var buttons=new WrapPanel();
        var apply=ButtonFor("确认应用",()=>{});
        apply.Tag="primary";
        var cancel=ButtonFor("取消",()=>{});
        var later=ButtonFor("空闲时应用",()=>{});
        buttons.Children.Add(apply);buttons.Children.Add(later);buttons.Children.Add(cancel);
        confirmBox.Children.Add(confirmNote);confirmBox.Children.Add(buttons);
        var confirmation=PanelCard(confirmBox);
        confirmation.Visibility=Visibility.Collapsed;
        panel.Children.Add(confirmation);
        var progress=new ProgressBar{Height=3,IsIndeterminate=false,Visibility=Visibility.Collapsed,Margin=new Thickness(0,2,0,10)};
        panel.Children.Add(progress);
        var feedback=Text("",13);
        panel.Children.Add(feedback);
        var revoke=ButtonFor("取消等待",()=>{});
        revoke.Visibility=Visibility.Collapsed;
        panel.Children.Add(revoke);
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
        bool charging=false;
        void Motion()=>band.Animate(charging&&!stale&&ForegroundMode&&draft==null&&custom.Visibility!=Visibility.Visible);
        stopFlow=()=>band.Animate(false);
        band.IsVisibleChanged+=(_,_)=>Motion();
        StateChanged+=(_,_)=>Motion();
        void ShowRange()
        {
            var policy=draft?.Expected??plan?.Expected;
            bool editing=custom.Visibility==Visibility.Visible&&draft==null&&plan!=null;
            if(editing&&start.SelectedItem is int lo&&stop.SelectedItem is int hi)
                policy=new ChargePolicy("Custom",lo,hi);
            band.Editable(editing&&!chargeBusy&&queued==null);
            band.Show(policy,percent,draft!=null||editing);
            Motion();
            title.Text=editing?"自定义预览 · 拖动圆点调整":draft!=null?"预览 · "+draft.Title:plan?.Title??"主板充电策略";
            if(plan!=null)status.Text=editing?"当前生效 · "+plan.Expected.Label:draft!=null?"预览范围 · "+draft.Expected.Label:device.Name+" · "+plan.Expected.Label;
            battery.Text=char.ConvertFromUtf32(0xE850+Math.Clamp((percent??0)/10,0,10));
            level.Text=percent.HasValue?$"电量 {percent}%":"电量未知";
        }
        band.Drag=(low,value)=>{
            var box=low?start:stop;
            int other=(int)(low?stop:start).SelectedItem;
            box.SelectedItem=SnapCharge(box.Items.Cast<int>(),value,other,low);
        };
        void SyncRange(bool low)
        {
            if(custom.Visibility!=Visibility.Visible||chargeBusy||start.SelectedItem is not int a||stop.SelectedItem is not int b)return;
            if(b-a<5)
            {
                var other=low?stop:start;
                other.SelectedItem=SnapCharge(other.Items.Cast<int>(),low?b:a,low?a:b,!low);
            }
            ShowRange();
        }
        start.SelectionChanged+=(_,_)=>SyncRange(true);
        stop.SelectionChanged+=(_,_)=>SyncRange(false);
        Button Choice(string name,string icon,string description,Action action)
        {
            var button=ButtonFor(name,action);
            button.Tag=icon;
            button.Margin=new Thickness(4);
            button.HorizontalAlignment=HorizontalAlignment.Stretch;
            button.MinHeight=86;
            if(!SystemParameters.HighContrast)button.SetResourceReference(StyleProperty,"ChargeChoice");
            AutomationProperties.SetHelpText(button,description);
            return button;
        }
        var extras=new WrapPanel();
        var cancelTrip=ButtonFor("结束外出准备",()=>{});
        var pause=ButtonFor("停止自动调整",()=>{});
        var restore=ButtonFor("恢复原策略",()=>{});
        var disable=ButtonFor("关闭限充",()=>{});
        var read=ButtonFor("读取充电策略",()=>{});
        status.Text=device.Name+" · 读取主板策略后可管理充电。";

        panel.Children.Add(edit);
        edit.Children.Add(explanation);
        edit.Children.Add(modes);
        edit.Children.Add(custom);

        foreach(var button in new[]{cancelTrip,pause,disable,restore})extras.Children.Add(button);
        var tools=new WrapPanel();panel.Children.Add(tools);

        tools.Children.Add(extras);tools.Children.Add(read);
        extras.Visibility=Visibility.Collapsed;

        var effectsPanel=new StackPanel();
        effectsPanel.Children.Add(Text("近 7 天 · 充电表现",16,true));
        var effects=Text("",14);
        effectsPanel.Children.Add(effects);
        panel.Children.Add(PanelCard(effectsPanel));
        var why=Text("",14);
        var basis=MoreInfo(panel,"为什么推荐这个范围？");
        basis.Children.Add(why);
        basis.Children.Add(Text("表现统计包含今天，以最近一次核对的上限为准。连续 2 分钟高于上限、显示充电且电池净功率大于 1 W 才计为持续超限。电量已高于上限但没有充电，不计入。",13));
        var changes=Text("",14);
        MoreInfo(panel,"近 7 天的模式切换 · 最近 10 次").Children.Add(changes);
        ChargeAdvice Advice()=>ChargeAdvice.From(persist&&habits?.Day(0).Date==DateTime.Today?habits:null);
        void Render()
        {
            var a=Advice();
            string empty=!persist?"本地历史已暂停。":history==null?"本地历史不可用。":"正在整理记录…";
            effects.Text=habits?.Effects.Summary()??empty;
            why.Text=habits!=null?a.Details:empty;
            changes.Text=habits==null?empty:habits.Changes.Length>0?habits.Changes:"这段时间没有记录到模式切换。";
            if(plan==null)return;
            var trip=plan.Mode==ChargeMode.Trip;
            var smart=plan.Mode==ChargeMode.Smart;
            ShowRange();
            foreach(Button button in modes.Children)
                AutomationProperties.SetItemStatus(button,Equals(button.Content,plan.Title)?"使用中":"");
            string note=trip?"充满、拔电或满 24 小时后恢复"+plan.ReturnTo!.Title+"。请保持程序运行。":
                smart&&!persist?"历史已暂停，保留当前阈值。":!persist?"开启本地历史后可根据习惯推荐充电范围。":
                a.Reason+(a.Ready?$"建议 {a.Target.Start}%–{a.Target.Stop}%。":"");
            hint.Text=warning.Length>0?warning:note;
            compact.Text=warning.Length>0?"充电管理已暂停，请核对策略":trip?"外出准备 · 充满后自动恢复":
                plan.Mode==ChargeMode.Manual&&a.Ready&&a.Target!=plan.Expected?$"按近期习惯，建议 {a.Target.Start}%–{a.Target.Stop}% 充电":
                plan.Title+" · "+plan.Expected.Label;
            if(queued!=null)compact.Text=queued.Title+" · 等待空闲时应用";
            chargeHome.Visibility=edit.Visibility=extras.Visibility=Visibility.Visible;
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

        async Task Run(ChargePlan? next,string reason="手动")
        {
            if(chargeBusy||exiting)return;
            chargeBusy=true;band.Editable(false);band.Animate(false);
            extras.IsEnabled=edit.IsEnabled=read.IsEnabled=false;
            bool changing=next!=null&&plan?.Expected!=next.Expected;
            feedback.Text=changing?"正在应用并核对主板设置，请稍候…":"正在核对充电策略…";
            progress.Visibility=Visibility.Visible;
            progress.IsIndeterminate=true;
            var elapsed=Stopwatch.StartNew();
            var previous=plan;
            try
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
                warning="";
                if(next==null)
                {
                    var actual=await Task.Run(device.Read);
                    ChargePlan? saved;
                    try{saved=await Task.Run(journal.Load);}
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
                    plan=await Task.Run(()=>journal.Change(previous,next,device.Apply));
                }
                observedLimit=plan.Expected.Mode=="Custom"?plan.Expected.Stop:null;
                if(previous!=null&&next!=null&&(previous.Mode!=plan.Mode||previous.Expected!=plan.Expected))
                {
                    string Describe(ChargePlan item)=>item.Title+(item.Expected.Mode=="Custom"?$" {item.Expected.Start}–{item.Expected.Stop}%":"");
                    var message=$"{reason} · {Describe(previous)} → {Describe(plan)}";
                    var at=DateTimeOffset.UtcNow;
                    var id=sessionId;
                    var cap=observedLimit;
                    Write(()=>history!.SaveMode(at,id,cap,message));
                    updated=default;
                    if(ForegroundMode)RefreshReport();
                }
                start.SelectedItem=plan.Expected.Mode=="Custom"?plan.Expected.Start:50;
                stop.SelectedItem=plan.Expected.Mode=="Custom"?plan.Expected.Stop:80;
                custom.Visibility=Visibility.Collapsed;
                Render();
                feedback.Text=next==null?"":changing?$"已核对主板设置 · 用时 {elapsed.Elapsed.TotalSeconds:0.00} 秒":"已更新管理模式，充电阈值保持不变。";
            }
            catch(Exception e)
            {
                observedLimit=null;plan=null;ShowRange();feedback.Text="";
                extras.Visibility=edit.Visibility=Visibility.Collapsed;
                status.Text=device.Name+" · "+(e is InvalidOperationException?e.Message:"无法核对硬件或本地充电设置。");
                hint.Text="自动操作已暂停。请重新读取并核对当前策略。";
                compact.Text="请检查充电策略";
                chargeHome.Visibility=Visibility.Visible;
            }
            finally
            {
                progress.IsIndeterminate=false;progress.Visibility=Visibility.Collapsed;
                chargeBusy=false;extras.IsEnabled=edit.IsEnabled=read.IsEnabled=true;
            }
        }

        void Dismiss()
        {
            draft=null;confirmation.Visibility=Visibility.Collapsed;
            extras.IsEnabled=read.IsEnabled=edit.IsEnabled=true;ShowRange();
        }
        bool CanTravel()=>!stale&&samples.Count>0&&samples[^1].Ac==true&&samples[^1].Percent is >=0 and <100;
        void Preview(ChargePlan? next,string details="")
        {
            if(plan==null||next==null||chargeBusy||draft!=null)return;
            if(!device.Accept(next.Expected)){feedback.Text="停充值应比起充值至少高 5 个百分点。";return;}
            if(next.Mode==plan.Mode&&next.Expected==plan.Expected&&warning.Length==0)
            {feedback.Text="已在使用这个模式和充电区间，无需重复设置。";return;}
            custom.Visibility=Visibility.Collapsed;
            draft=next;
            later.Visibility=plan.Mode!=ChargeMode.Trip&&next.Mode!=ChargeMode.Trip&&next.Expected!=plan.Expected
                ?Visibility.Visible:Visibility.Collapsed;
            feedback.Text="";
            ShowRange();
            confirmNote.Text=$"当前：{plan.Expected.Label}    →    {next.Title}\n"+details+
                (plan.Expected==next.Expected?"仅更改管理模式，主板阈值不变。":"设置将写入主板，退出软件后仍可能生效。部分电脑保存时会短暂停顿。");
            extras.IsEnabled=read.IsEnabled=edit.IsEnabled=false;
            if(later.Visibility==Visibility.Visible)
                confirmNote.Text+="\n空闲时应用：接电且 60 秒无键鼠操作时执行，30 分钟内有效。";
            confirmation.Visibility=Visibility.Visible;
            confirmation.BringIntoView();
            cancel.Focus();
        }
        void ClearQueue(string message)
        {
            queued=null;revoke.Visibility=Visibility.Collapsed;
            extras.IsEnabled=edit.IsEnabled=read.IsEnabled=true;
            feedback.Text=message;Render();
        }
        revoke.Click+=(_,_)=>ClearQueue("已取消，充电策略未变。");
        later.Click+=(_,_)=>{
            if(draft==null||chargeBusy||later.Visibility!=Visibility.Visible)return;
            queued=draft;queuedAt=Environment.TickCount64;
            Dismiss();
            extras.IsEnabled=edit.IsEnabled=read.IsEnabled=false;
            feedback.Text=$"等待应用{queued.Title} · 接电且空闲 60 秒后执行，30 分钟后或退出程序时取消。";
            revoke.Visibility=Visibility.Visible;
            Render();
        };
        cancel.Click+=(_,_)=>Dismiss();
        apply.Click+=(_,_)=>{
            if(draft is not {} next||chargeBusy)return;
            Dismiss();
            if(next.Mode==ChargeMode.Trip&&!CanTravel()){feedback.Text="供电状态已变化，请在接电且未满时再试。";return;}
            if(plan?.Mode!=ChargeMode.Trip)next=next with {Changed=DateTimeOffset.UtcNow};
            _=Run(next);
        };
        panel.IsVisibleChanged+=(_,_)=>{
            if(panel.IsVisible)return;
            if(draft!=null)Dismiss();
            custom.Visibility=Visibility.Collapsed;
            ShowRange();
        };
        void Select(ChargeMode mode,ChargePolicy target,string details="")=>
            Preview(plan?.Select(mode,target,DateTimeOffset.UtcNow),details);
        modes.Children.Add(Choice("电池养护","\uEB51","50% – 60%  ·  长期接电",()=>Select(ChargeMode.Care,new("Custom",50,60),"适合长期接电使用。\n")));
        modes.Children.Add(Choice("智能均衡","\uE945","按近 7 天的用电习惯调整",()=>{
            var a=Advice();
            Select(ChargeMode.Smart,a.Target,"接电且空闲时按近期习惯自动选择 50–60%、50–80% 或 70–90%，至少间隔 24 小时。可随时停止。\n");
        }));
        modes.Children.Add(Choice("外出准备","\uE709","临时充满，随后恢复原策略",()=>{
            if(plan==null)return;
            if(!CanTravel()){feedback.Text="请在已接电且电量未满时使用外出准备。";return;}
            Select(ChargeMode.Trip,device.Full(plan.Expected),"临时允许充满。充满、拔电或满 24 小时后自动恢复原策略。完全退出期间无法恢复，下次运行时继续检查。\n");
        }));
        modes.Children.Add(Choice("自定义","\uE9E9","自己选择起充和停充电量",()=>{custom.Visibility=custom.IsVisible?Visibility.Collapsed:Visibility.Visible;ShowRange();if(custom.IsVisible)band.BringIntoView();}));
        custom.Children.Add(ButtonFor("预览限充设置",()=>{
            if(start.SelectedItem is int a&&stop.SelectedItem is int b)Select(ChargeMode.Custom,new("Custom",a,b));
        }));
        read.Click+=(_,_)=>_=Run(null);
        cancelTrip.Click+=(_,_)=>Preview(plan?.ReturnTo);
        restore.Click+=(_,_)=>{if(plan!=null)Select(ChargeMode.Manual,plan.Original);};
        disable.Click+=(_,_)=>{if(plan!=null)Select(ChargeMode.Manual,device.Full(plan.Expected));};
        pause.Click+=(_,_)=>{if(plan!=null)_=Run(plan.Select(ChargeMode.Manual,plan.Expected,DateTimeOffset.UtcNow));};

        refreshCharge=Render;
        Render();
        DateTime lastCheck=default,lastDecision=default;
        bool initialized=false;
        tickCharge=x=>{
            if(chargeBusy||exiting)return;
            charging=x.Ac==true&&x.Charging&&x.NetW>1;Motion();
            if(percent!=x.Percent){percent=x.Percent;ShowRange();}
            if(plan?.Mode==ChargeMode.Trip)
            {
                if(plan.Next(DateTimeOffset.UtcNow,x.Ac,x.Percent,Advice()) is {} back)
                {
                    if(draft!=null)Dismiss();
                    _=Run(back,"外出结束");
                }
                return;
            }
            if(draft!=null||custom.IsVisible)return;
            if(queued!=null)
            {
                if(Environment.TickCount64-queuedAt>=1800000){ClearQueue("等待已超时，充电策略未变。");return;}
                if(x.Ac==true&&!stale&&ChargingIdle.Ready())
                {
                    var target=queued with {Changed=DateTimeOffset.UtcNow};
                    ClearQueue("");
                    _=Run(target,"空闲应用");
                }
                return;
            }
            if(!initialized&&allowChargeStartup)
            {
                initialized=true;
                if(plan==null&&(device.Flex||File.Exists(PlanPath))){_=Run(null);return;}
            }
            if(plan?.Mode!=ChargeMode.Smart||!persist||history==null||x.Ac!=true)return;
            if(habits?.Day(0).Date!=DateTime.Today)
            {
                if(DateTime.Now-lastCheck>TimeSpan.FromMinutes(2)){lastCheck=DateTime.Now;RefreshReport();}
                return;
            }
            if(DateTimeOffset.UtcNow-plan.Changed<TimeSpan.FromDays(1)||lastDecision==DateTime.Today)return;
            if(!ChargingIdle.Ready())return;
            lastDecision=DateTime.Today;
            if(plan.Next(DateTimeOffset.UtcNow,x.Ac,x.Percent,Advice()) is {} auto)_=Run(auto,"智能调整");
        };
    }
}
