using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using LineShape=System.Windows.Shapes.Line;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

namespace PowerTrace;

internal sealed class Dashboard : Window
{
    private readonly Stopwatch clock=Stopwatch.StartNew();
    private readonly DispatcherTimer timer;
    private readonly History? history;
    private readonly List<Sample> samples=new();
    private readonly List<PowerEvent> events=new();
    private readonly List<IntPtr> tokens=new();
    private readonly Forms.NotifyIcon tray;
    private readonly TextBlock headline, summary, advice, power, status, quality, batteryInfo, diagnostics, eventText, healthTrend, capture, compare, preview, stats;
    private readonly Canvas chart=new(){Height=185,ClipToBounds=true};
    private readonly TabControl tabs=new();
    private readonly Button start, stop, tag;
    private HwndSource? source;
    private bool exiting,busy,didSample,gap,persist=true,alerts;
    private bool? lastAc;
    private double captureStart=-1,lastAlert=-1000;
    private DateTimeOffset lastHealthRead;
    private string sessionId=Guid.NewGuid().ToString("N");
    private Record? first,last;
    private bool chargeReminderEnabled;
    private int chargeThreshold=80;
    private readonly ChargeReminder chargeReminder=new();
    private sealed record Preferences(bool Persist=true,bool Alerts=false,bool ChargeReminderEnabled=false,int ChargeThreshold=80);
    private static string PreferencesPath=>Path.Combine(History.Folder,"preferences.json");
    private List<Battery> batteries=new();
    private sealed record Record(Sample[] Samples,PowerEvent[] Events,Finding Finding);
    private static readonly Guid sourceGuid=new("5d3e9a59-e9d5-4b00-a6bd-ff34ff516548");

    internal Dashboard()
    {
        Title="PowerTrace · 电源哨兵";Width=900;Height=720;MinWidth=600;MinHeight=540;
        try { history=new History();history.Prune(); }
        catch (Exception) { history?.Dispose(); history=null; }
        try { if(File.Exists(PreferencesPath) && JsonSerializer.Deserialize<Preferences>(File.ReadAllText(PreferencesPath)) is { } p){persist=p.Persist;alerts=p.Alerts;chargeReminderEnabled=p.ChargeReminderEnabled;if(ChargeReminder.ValidThreshold(p.ChargeThreshold))chargeThreshold=p.ChargeThreshold;} } catch(Exception) { }
        Background=SystemColors.WindowBrush;Foreground=SystemColors.WindowTextBrush;
        var shell=new DockPanel{Margin=new Thickness(22)};
        var header=new StackPanel{Margin=new Thickness(0,0,0,16)};
        header.Children.Add(Text("PowerTrace · 电源哨兵",27,true));
        header.Children.Add(Text("Windows 电源与电池监测  /  本地记录 · 只读采集",13));
        DockPanel.SetDock(header,Dock.Top);shell.Children.Add(header);
        quality=Text(history is null ? "本地数据库不可用；仅本次运行记录。" : "本地历史已启用",12);
        DockPanel.SetDock(quality,Dock.Bottom);shell.Children.Add(quality);
        shell.Children.Add(tabs);Content=shell;

        var overview=Page("概览");
        headline=Text("正在读取供电状态…",25,true);overview.Children.Add(headline);
        summary=Text("",14);overview.Children.Add(summary);
        advice=Text("",14);overview.Children.Add(advice);
        var cards=new UniformCards();
        status=Text("等待数据",16,true);power=Text("等待数据",16,true);
        var health=Text("在「健康」查看各电池与容量",16,true);
        cards.Add("供电与电量",status);cards.Add("电池净功率",power);cards.Add("电池健康",health);
        summary.Tag=health;overview.Children.Add(cards);
        var row=new WrapPanel();row.Children.Add(ButtonFor("查看诊断",()=>tabs.SelectedIndex=1));
        row.Children.Add(ButtonFor("查看电池健康",()=>tabs.SelectedIndex=2));overview.Children.Add(row);
        overview.Children.Add(Text("近 5 分钟 · 同一时间轴",17,true));
        overview.Children.Add(Text("从上到下：供电状态、剩余电量、净功率（虚线为 0 W）、CPU 负载。空白表示数据缺失或休眠。",12));
        chart.Background=SystemColors.ControlBrush;chart.SizeChanged+=(_,_)=>Draw();
        overview.Children.Add(chart);
        stats=Text("",12);overview.Children.Add(stats);

        var diagnosis=Page("诊断");
        capture=Text("就绪：约 3 分钟轻负载，随后约 7 分钟正常使用。",16,true);diagnosis.Children.Add(capture);
        diagnosis.Children.Add(Text("不会自动加压或要求重新插拔。若有焦味、冒烟或外壳变形，停止使用适配器。",13));
        var actions=new WrapPanel();
        start=ButtonFor("开始 10 分钟记录",Begin);stop=ButtonFor("结束记录",()=>Finish());tag=ButtonFor("标记负载变化",()=>RecordEvent("用户标记",lastAc));
        stop.IsEnabled=tag.IsEnabled=false;
        actions.Children.Add(start);actions.Children.Add(stop);actions.Children.Add(tag);
        actions.Children.Add(ButtonFor("保存为对照 A",()=>{if(last is not null){first=last;UpdateCompare();}}));
        actions.Children.Add(ButtonFor("预览导出内容",Preview));diagnosis.Children.Add(actions);
        diagnostics=Text("",14);diagnosis.Children.Add(diagnostics);
        compare=Text("",13);diagnosis.Children.Add(compare);
        preview=Text("",12);diagnosis.Children.Add(preview);
        var exports=new WrapPanel();
        foreach(var kind in new[]{"CSV","JSON","Markdown"}) exports.Children.Add(ButtonFor("导出 "+kind,()=>Export(kind)));
        diagnosis.Children.Add(exports);
        diagnosis.Children.Add(Text("最近事件",17,true));
        eventText=Text("暂无事件",13);diagnosis.Children.Add(eventText);

        var healthPage=Page("健康");
        batteryInfo=Text("等待电池信息",16);healthPage.Children.Add(batteryInfo);
        healthPage.Children.Add(Text("健康度是满充容量 ÷ 设计容量，不是当前剩余电量。Windows 未上报的数值不会填 0。",13));
        healthPage.Children.Add(Text("近期容量快照",17,true));
        healthTrend=Text("正在读取本地记录…",13);healthPage.Children.Add(healthTrend);

        var settings=Page("设置");
        settings.Children.Add(Text("Windows 电源管理",19,true));
        settings.Children.Add(Text("可预览当前计划的熄屏和睡眠超时。只有确认后才写入；充电上限不通过此处设置。",13));
        settings.Children.Add(ButtonFor("打开 Windows 电源和电池设置",()=>Open("ms-settings:powersleep")));
        settings.Children.Add(ButtonFor("打开传统电源选项",()=>Open("control.exe","/name Microsoft.PowerOptions")));
        AddPowerTimeouts(settings);
        var logging=new CheckBox{Content="保存本地历史（原始数据保留 14 天）",IsChecked=persist,Margin=new Thickness(0,16,0,8)};
        logging.Checked+=(_,_)=>{persist=true;SavePreferences();};logging.Unchecked+=(_,_)=>{persist=false;SavePreferences();};settings.Children.Add(logging);
        var notify=new CheckBox{Content="异常提醒（默认关闭）",IsChecked=alerts,Margin=new Thickness(0,0,0,8)};
        notify.Checked+=(_,_)=>{alerts=true;SavePreferences();};notify.Unchecked+=(_,_)=>{alerts=false;SavePreferences();};settings.Children.Add(notify);
        settings.Children.Add(ButtonFor("清除本地历史",()=>{
            if(captureStart>=0){MessageBox.Show("请先结束诊断。");return;}
            if(MessageBox.Show("清除保存的历史和诊断数据？此操作不能撤销。","清除记录",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
            try{history?.Clear();samples.Clear();events.Clear();first=last=null;preview.Text="";UpdateCompare();Draw();ShowHealthHistory();}
            catch(Exception){quality.Text="清除本地历史失败。";}
        }));
        settings.Children.Add(Text("电池充电阈值",19,true));
        settings.Children.Add(Text("硬件限充：仅厂商应用、BIOS 或 Windows 智能充电能让设备实际停充。PowerTrace 不会在未验证的机型上写入硬件设置。",13));
        settings.Children.Add(ButtonFor("查看 Windows 智能充电与厂商入口说明",()=>Open("https://support.microsoft.com/en-us/windows/experience/power-battery/use-smart-charging-in-windows")));
        var reminder=new CheckBox{Content="到达设定电量时提醒（不会停止充电）",IsChecked=chargeReminderEnabled,Margin=new Thickness(0,8,0,8)};
        reminder.Checked+=(_,_)=>{chargeReminderEnabled=true;chargeReminder.Reset();SavePreferences();};
        reminder.Unchecked+=(_,_)=>{chargeReminderEnabled=false;chargeReminder.Reset();SavePreferences();};
        settings.Children.Add(reminder);
        var thresholdBox=new TextBox{Text=chargeThreshold.ToString(),Width=75,Margin=new Thickness(0,0,8,8),
            VerticalContentAlignment=VerticalAlignment.Center};
        AutomationProperties.SetName(thresholdBox,"充电提醒电量百分比，50 至 100");
        var thresholdRow=new WrapPanel();thresholdRow.Children.Add(thresholdBox);
        var thresholdState=Text("当前提醒阈值 "+chargeThreshold+"%",13);
        thresholdRow.Children.Add(ButtonFor("保存提醒阈值",()=>{
            if(!int.TryParse(thresholdBox.Text,out var v) || !ChargeReminder.ValidThreshold(v))
            {thresholdState.Text="请输入 50 到 100 之间的整数。";return;}
            chargeThreshold=v;chargeReminder.Reset();SavePreferences();thresholdState.Text="当前提醒阈值 "+v+"%；仅提醒，不停充。";
        }));
        settings.Children.Add(thresholdRow);settings.Children.Add(thresholdState);
        settings.Children.Add(Text("适配器额定值、USB-C 协商上限和实测输出不等于电池净功率。此版本不会猜测这些数据。",13));
        settings.Children.Add(Text("关闭窗口会留在托盘；使用托盘的「退出」停止记录。",13));

        tray=new Forms.NotifyIcon{Icon=System.Drawing.SystemIcons.Information,Visible=true,Text="PowerTrace · 电源哨兵"};
        var menu=new Forms.ContextMenuStrip();
        menu.Items.Add("打开 PowerTrace",null,(_,_)=>Dispatcher.Invoke(Restore));
        menu.Items.Add("退出",null,(_,_)=>Dispatcher.Invoke(()=>{exiting=true;Close();}));
        tray.ContextMenuStrip=menu;tray.DoubleClick+=(_,_)=>Dispatcher.Invoke(Restore);
        timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(5)};
        timer.Tick+=async (_,_)=>await SampleNow();
        IsVisibleChanged+=(_,_)=>ChangeInterval();
        SourceInitialized+=(_,_)=>Listen();
        Closing+=OnClose;
        Closed+=(_,_)=>{timer.Stop();tray.Dispose();history?.Dispose();foreach(var t in tokens)WindowsPower.UnregisterPowerSettingNotification(t);source?.RemoveHook(Messages);};
        Loaded+=async (_,_)=>{ShowHealthHistory();await SampleNow();timer.Start();};
    }

    private sealed class UniformCards : System.Windows.Controls.Primitives.UniformGrid
    {
        internal UniformCards(){Columns=3;Margin=new Thickness(0,10,0,10);}
        internal void Add(string label,TextBlock value)
        {
            var panel=new StackPanel{Margin=new Thickness(12,8,12,8)};
            panel.Children.Add(Text(label,12));panel.Children.Add(value);
            Children.Add(new Border{Background=SystemColors.ControlBrush,Margin=new Thickness(0,0,6,0),CornerRadius=new CornerRadius(8),Child=panel});
        }
    }
    private StackPanel Page(string name)
    {
        var p=new StackPanel{Margin=new Thickness(18)};
        tabs.Items.Add(new TabItem{Header=name,Content=new ScrollViewer{Content=p,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}});
        return p;
    }
    private static TextBlock Text(string value,double size,bool strong=false)=>new(){Text=value,FontSize=size,
        FontWeight=strong ? FontWeights.SemiBold : FontWeights.Normal,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)};
    private static Button ButtonFor(string name,Action click)
    {
        var b=new Button{Content=name,Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,8,8),HorizontalAlignment=HorizontalAlignment.Left};
        b.Click+=(_,_)=>click();return b;
    }
    private void AddPowerTimeouts(StackPanel panel)
    {
        var row=new WrapPanel();var mode=new ComboBox{Width=135,Margin=new Thickness(0,0,8,8)};
        foreach(var name in new[]{"插电熄屏","电池熄屏","插电睡眠","电池睡眠"})mode.Items.Add(name);
        mode.SelectedIndex=0;AutomationProperties.SetName(mode,"要查看的电源设置");
        var input=new TextBox{Width=65,Margin=new Thickness(0,0,8,8),VerticalContentAlignment=VerticalAlignment.Center};
        AutomationProperties.SetName(input,"新超时分钟数，0 表示从不");
        var note=Text("选择一项，读取当前值；分钟数 0 表示从不。",13);
        PowerPlans.Value? read=null,applied=null,previous=null;
        void RefreshTimeout()
        {
            try
            {
                read=PowerPlans.Read(mode.SelectedIndex);
                input.Text=read.Seconds%60==0?(read.Seconds/60).ToString():"";
                note.Text=read.Label+"当前为 "+read.Display+"。新值填 0–240 分钟。";
            }
            catch(Exception){read=null;note.Text="此系统未提供可用的设置值，请使用 Windows 设置。";}
        }
        row.Children.Add(mode);row.Children.Add(ButtonFor("读取当前值",RefreshTimeout));row.Children.Add(input);
        row.Children.Add(ButtonFor("预览并应用",()=>{
            if(read is null || read.Index!=mode.SelectedIndex || !uint.TryParse(input.Text,out var minutes) || minutes>240)
            {note.Text="先读取当前值，并填写 0–240 的整数分钟。";return;}
            uint seconds=minutes*60;
            if(read.Seconds==seconds){note.Text="新值与当前值相同。";return;}
            var label=minutes==0?"从不":minutes+" 分钟";
            if(MessageBox.Show(this,$"{read.Label}：{read.Display} → {label}\n只更改这一项。确认应用？","电源设置预览",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
            try{var before=read;var next=PowerPlans.Apply(before,seconds);previous=before;applied=next;read=next;note.Text="已写入并读回："+next.Label+" "+next.Display+"。可撤销本次更改。";}
            catch(Exception ex){note.Text="未确认应用成功："+ex.Message;}
        }));
        row.Children.Add(ButtonFor("撤销上次更改",()=>{
            if(applied is null || previous is null){note.Text="本次运行没有可撤销的更改。";return;}
            try{var restored=PowerPlans.Apply(applied,previous.Seconds);note.Text="已撤销："+restored.Label+" "+restored.Display;applied=previous=null;read=null;}
            catch(Exception ex){note.Text="未确认撤销成功："+ex.Message;}
        }));
        mode.SelectionChanged+=(_,_)=>{read=null;note.Text="请读取所选项的当前值。";};
        panel.Children.Add(row);panel.Children.Add(note);
    }
    private void SavePreferences()
    {
        try{Directory.CreateDirectory(History.Folder);File.WriteAllText(PreferencesPath,JsonSerializer.Serialize(new Preferences(persist,alerts,chargeReminderEnabled,chargeThreshold)));}
        catch(Exception){quality.Text="无法保存偏好；设置仅在本次运行有效。";}
        if(history is not null)quality.Text=persist?"本地历史已启用":"已暂停写入本地历史";
    }
    private void Open(string target,string? args=null)
    {
        try{Process.Start(new ProcessStartInfo(target,args??""){UseShellExecute=true});}
        catch(Exception){quality.Text="无法打开 Windows 设置。";}
    }
    private void Restore(){Show();if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;Activate();}
    private void OnClose(object? sender,CancelEventArgs e){if(exiting)return;e.Cancel=true;Hide();}
    private void ChangeInterval()=>timer.Interval=TimeSpan.FromSeconds(captureStart>=0?2:IsVisible?5:15);

    private void Listen()
    {
        var h=new WindowInteropHelper(this).Handle;source=HwndSource.FromHwnd(h);source?.AddHook(Messages);
        var g=sourceGuid;
        var handle=WindowsPower.RegisterPowerSettingNotification(h,ref g,0);
        if(handle!=IntPtr.Zero)tokens.Add(handle);
    }
    private IntPtr Messages(IntPtr h,int msg,IntPtr w,IntPtr l,ref bool handled)
    {
        if(msg!=0x218)return IntPtr.Zero;
        if(w.ToInt64()==0x8013 && l!=IntPtr.Zero && Marshal.PtrToStructure<Guid>(l)==sourceGuid && Marshal.ReadInt32(l,16)>=4)
        {
            var v=Marshal.ReadInt32(l,20);bool? ac=v switch{0=>true,1=>false,_=>null};
            TrackSource(ac);
        }
        else if(w.ToInt64() is 4 or 7 or 18)
        {
            gap=true;RecordEvent(w.ToInt64()==4?"sleep":"resume",null);
            if(w.ToInt64()!=4) _=SampleNow();
        }
        return IntPtr.Zero;
    }
    private void TrackSource(bool? ac)
    {
        if(!didSample || ac!=lastAc){RecordEvent("source",ac);lastAc=ac;}
        didSample=true;
    }
    private void RecordEvent(string kind,bool? ac)
    {
        if(events.Count>0 && events[^1].Kind==kind && events[^1].Ac==ac && clock.Elapsed.TotalSeconds-events[^1].Seconds<.15)return;
        var x=new PowerEvent(DateTimeOffset.UtcNow,clock.Elapsed.TotalSeconds,ac,kind);
        events.Add(x);events.RemoveAll(e=>e.Seconds<x.Seconds-7200);Write(()=>history?.Save(x,sessionId));
    }
    private void Write(Action save)
    {
        if(!persist)return;
        try{save();}
        catch(Exception){quality.Text="保存本地记录失败；实时监测仍可继续。";}
    }
    private async Task SampleNow()
    {
        if(busy || exiting)return;busy=true;
        var t=clock.Elapsed.TotalSeconds;var g=gap;gap=false;
        try
        {
            var r=await Task.Run(()=>WindowsPower.Read(t,g));if(exiting)return;
            var x=r.Sample;batteries=r.Batteries;TrackSource(x.Ac);
            samples.Add(x);samples.RemoveAll(a=>a.Seconds<t-7200);
            Write(()=>history?.Save(x,sessionId));
            if(x.Time-lastHealthRead>TimeSpan.FromMinutes(2))
            {
                lastHealthRead=x.Time;Write(()=>history?.SaveHealth(batteries));ShowHealthHistory();
            }
            Refresh();
        }
        catch(Exception){quality.Text="读取 Windows 数据失败，等待下次采样。";}
        finally{busy=false;}
    }

    private void Refresh()
    {
        var x=samples[^1];var recent=samples.Where(a=>a.Seconds>=x.Seconds-300);
        var finding=Diagnosis.Evaluate(recent,events.Where(a=>a.Seconds>=x.Seconds-300));
        headline.Text=finding.Title;summary.Text=finding.Evidence;advice.Text=finding.Next;
        status.Text=Source(x.Ac)+" · "+(x.Percent is int p?p+"%":"电量未上报");
        power.Text=x.NetW is double w?$"{w:+0.0;-0.0;0.0} W · {(w>1?"充电":w<-1?"放电":"近零")}":"设备未提供瓦数";
        ((TextBlock)summary.Tag).Text=batteries.Count==1 && batteries[0].Health is double hh?$"{hh:0}% · 电池估计":
            batteries.Count>1 ? $"{batteries.Count} 块 · 分别查看" : "容量信息未上报";
        tray.Text="PowerTrace · "+Source(x.Ac)+" · "+(x.Percent is int pct?pct+"%":"电量未知");
        batteryInfo.Text=batteries.Count==0?"Windows 未提供详细电池数据。":
            string.Join("\n\n",batteries.Select(b=>$"电池 {b.Slot}    健康估计 {(b.Health is double h?$"{h:0.0}%":"未上报")}\n"+
                $"满充 {Wh(b.FullWh)} / 设计 {Wh(b.DesignWh)}  ·  循环 {(b.Cycles?.ToString()??"未上报")}"));
        eventText.Text=string.Join("\n",events.TakeLast(14).Reverse().Select(e=>$"{e.Time.LocalDateTime:HH:mm:ss}  {EventName(e)}"));
        stats.Text=$"最近采样 {x.Time.LocalDateTime:HH:mm:ss}  ·  "+(x.Cpu is double c?$"CPU {c:0}%":"CPU 未上报");
        AutomationProperties.SetName(chart,$"供电趋势。{status.Text}，{power.Text}。{stats.Text}");
        if(captureStart>=0)
        {
            var elapsed=TimeSpan.FromSeconds(Math.Max(0,clock.Elapsed.TotalSeconds-captureStart));
            capture.Text=$"已记录 {elapsed:mm\\:ss} / 10:00 · {(elapsed.TotalMinutes<3?"轻负载基线":"正常使用或复现")}";
            diagnostics.Text=finding.Evidence;if(elapsed.TotalMinutes>=10)Finish();
        }
        if(chargeReminderEnabled && chargeReminder.Evaluate(x,chargeThreshold))
            tray.ShowBalloonTip(4000,"PowerTrace",$"电量已达 {x.Percent}%（提醒阈值 {chargeThreshold}%）。这不是硬件限充。",Forms.ToolTipIcon.Info);
        if(alerts && (finding.Title=="接电时持续净放电" || finding.Title=="观察到反复切换电源") && x.Seconds-lastAlert>=900)
        { lastAlert=x.Seconds;tray.ShowBalloonTip(4000,"PowerTrace",finding.Title,Forms.ToolTipIcon.Warning); }
        Draw();
    }
    private static string Wh(double? n)=>n is double v?$"{v:0.0} Wh":"未上报";
    private static string Source(bool? ac)=>ac switch {true=>"外接电源",false=>"电池供电",_=>"供电未知"};
    private static string EventName(PowerEvent e)=>e.Kind switch{"source"=>Source(e.Ac),"sleep"=>"进入睡眠","resume"=>"唤醒","begin"=>"开始诊断","end"=>"结束诊断",_=>e.Kind};
    private void ShowHealthHistory()
    {
        try
        {
            var h=history?.ReadHealth();
            healthTrend.Text=h is {Count:>0}?string.Join("\n",h.Take(20).Select(y=>$"{y.Day} UTC  ·  电池位置 {y.Slot}  ·  {y.Full:0.0} / {y.Design:0.0} Wh")):
                "暂无本地容量快照。按设备位置展示；更换电池后不要把两块电池当同一条衰减记录。";
        }catch(Exception){healthTrend.Text="无法读取本地容量记录。";}
    }

    private void Begin()
    {
        sessionId=Guid.NewGuid().ToString("N");captureStart=clock.Elapsed.TotalSeconds;
        var t=DateTimeOffset.UtcNow;Write(()=>history?.Begin(sessionId,t));RecordEvent("begin",lastAc);
        capture.Text="记录已开始 · 前 3 分钟保持正常轻负载";diagnostics.Text="";
        start.IsEnabled=false;stop.IsEnabled=tag.IsEnabled=true;ChangeInterval();_=SampleNow();
    }
    private void Finish()
    {
        if(captureStart<0)return;
        RecordEvent("end",lastAc);
        var s=samples.Where(x=>x.Seconds>=captureStart).ToArray();
        var e=events.Where(x=>x.Seconds>=captureStart).ToArray();
        var f=Diagnosis.Evaluate(s,e);
        last=new(s,e,f);var t=DateTimeOffset.UtcNow;Write(()=>history?.End(sessionId,t,f.Title));
        sessionId=Guid.NewGuid().ToString("N");captureStart=-1;
        capture.Text="记录已结束 · 可保存为对照或导出";
        diagnostics.Text=$"{f.Title}\n{f.Evidence}\n{f.Next}";
        start.IsEnabled=true;stop.IsEnabled=tag.IsEnabled=false;ChangeInterval();UpdateCompare();
    }
    private static string Recap(Record r)
    {
        var p=r.Samples.Where(x=>x.Percent.HasValue).ToArray();
        return p.Length>=2?$"{p[0].Percent}% → {p[^1].Percent}% · {r.Samples.Length} 个样本":$"电量数据不足 · {r.Samples.Length} 个样本";
    }
    private void UpdateCompare()
    {
        compare.Text=first is null?"对照 A 未保存。":ReferenceEquals(first,last)?$"已保存对照 A：{Recap(first)}。请录制 B。":
            last is null?"":$"A：{Recap(first)}\nB：{Recap(last)}\n仅并列事实。需手动确认起始电量、电源设置、负载和持续时间接近，不能据此自动判哪只适配器更好。";
    }
    private void Preview(){preview.Text=last is null?"请先完成一次诊断。":Markdown(last);}
    private static string Markdown(Record r)=>$"# PowerTrace 诊断摘要\n\n{r.Finding.Title}\n\n{r.Finding.Evidence}\n\n{r.Finding.Next}\n\n{Recap(r)}";
    private void Export(string kind)
    {
        if(last is null){Preview();return;}
        var ext=kind switch{"JSON"=>"json","CSV"=>"csv",_=>"md"};
        var picker=new Microsoft.Win32.SaveFileDialog{FileName="powertrace-diagnostic",DefaultExt="."+ext,Filter=$"{kind} (*.{ext})|*.{ext}"};
        if(picker.ShowDialog(this)!=true)return;
        try
        {
            var output=kind switch{"CSV"=>History.Csv(last.Samples),"JSON"=>JsonSerializer.Serialize(last,new JsonSerializerOptions{WriteIndented=true}),_=>Markdown(last)};
            File.WriteAllText(picker.FileName,output,new System.Text.UTF8Encoding(true));preview.Text="已导出 "+kind+"。";
        }catch(Exception){preview.Text="导出失败：请检查目标位置和权限。";}
    }
    private void Draw()
    {
        chart.Children.Clear();var width=chart.ActualWidth;if(width<10 || samples.Count<2)return;
        var end=samples[^1].Seconds;var startSec=end-300;
        var list=samples.Where(x=>x.Seconds>=startSec).ToArray();
        var scale=Math.Max(5,list.Max(x=>Math.Abs(x.NetW??0)));
        void Line(double x1,double x2,double y1,double y2,Brush color,double thick=1,bool dashed=false)
        {
            var line=new LineShape{X1=x1,X2=x2,Y1=y1,Y2=y2,Stroke=color,StrokeThickness=thick};
            if(dashed)line.StrokeDashArray=new DoubleCollection{3,3};chart.Children.Add(line);
        }
        foreach(var y in new[]{25d,79d,126d,180d})Line(0,width,y,y,SystemColors.ControlDarkBrush);
        Line(0,width,102,102,SystemColors.ControlDarkBrush,1,true);
        for(var i=1;i<list.Length;i++)
        {
            var a=list[i-1];var b=list[i];if(b.Gap || b.Seconds-a.Seconds>20)continue;
            var x1=(a.Seconds-startSec)/300*width;var x2=(b.Seconds-startSec)/300*width;
            if(a.Ac is bool ac)Line(x1,x2,ac?9:18,ac?9:18,SystemColors.WindowTextBrush,2);
            if(a.Percent is int ap && b.Percent is int bp)Line(x1,x2,76-ap*.46,76-bp*.46,SystemColors.HotTrackBrush,2);
            if(a.NetW is double aw && b.NetW is double bw)Line(x1,x2,102-aw/scale*19,102-bw/scale*19,SystemColors.WindowTextBrush,2);
            if(a.Cpu is double al && b.Cpu is double bl)Line(x1,x2,176-al*.45,176-bl*.45,SystemColors.HotTrackBrush,2);
        }
    }
}
