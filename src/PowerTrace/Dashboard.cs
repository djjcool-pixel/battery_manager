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

using System.Windows.Threading;
using Forms=System.Windows.Forms;

namespace PowerTrace;

internal sealed partial class Dashboard : Window
{
    private readonly Stopwatch clock=Stopwatch.StartNew();
    private readonly DispatcherTimer timer;
    private readonly History? history;
    private readonly List<Sample> samples=new();
    private readonly List<PowerEvent> events=new();
    private readonly List<IntPtr> tokens=new();
    private readonly Forms.NotifyIcon tray;
    private readonly TextBlock headline, summary, advice, power, status, quality, batteryInfo, diagnostics, eventText, healthTrend, capture, compare, preview, stats;
    private readonly TrendView chart=new(){Height=204,ClipToBounds=true};
    private readonly List<Button> resultActions=new();
    private readonly CheckBox logging;
    private readonly DispatcherTimer timeout=new(){Interval=TimeSpan.FromSeconds(10)};
    private readonly DispatcherTimer deadline=new(){Interval=TimeSpan.FromMinutes(10)};
    private readonly DispatcherTimer maintenance=new(){Interval=TimeSpan.FromHours(1)};
    private int generation;
    private bool stale,unsaved;
    private DateTime lastClean;
    private readonly TabControl tabs=new();
    private readonly Button start, stop, tag;
    private HwndSource? source;
    private bool exiting,busy,didSample,gap,persist=true,alerts;
    private bool? lastAc;
    private double captureStart=-1;
    private DateTimeOffset lastHealthRead;
    private string sessionId=Guid.NewGuid().ToString("N");
    private Record? first,last;
    private bool chargeReminderEnabled;
    private int chargeThreshold=80;
    private readonly ChargeReminder chargeReminder=new();
    private sealed record Preferences(bool Persist=true,bool Alerts=false,bool ChargeReminderEnabled=false,int ChargeThreshold=80,int Retention=14,string Theme="跟随系统",bool Mute=false,bool Low=false,bool Source=false,bool Full=false,bool Quiet=false);
    private static string PreferencesPath=>Path.Combine(History.Folder,"preferences.json");
    private List<Battery> batteries=new();
    private sealed record Record(Sample[] Samples,PowerEvent[] Events,Finding Finding);
    private static readonly Guid sourceGuid=new("5d3e9a59-e9d5-4b00-a6bd-ff34ff516548");

    internal Dashboard()
    {
        Title="PowerTrace · 电源哨兵";Width=1080;Height=770;MinWidth=760;MinHeight=550;
        MaxHeight=SystemParameters.WorkArea.Height;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        FontFamily=new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI");FontSize=14;
        TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
        if(!SystemParameters.HighContrast)Resources=new ResourceDictionary{Source=new Uri("/PowerTrace;component/Theme.xaml",UriKind.Relative)};
        try { history=new History(); }
        catch (Exception) { history?.Dispose(); history=null; }
        try
        {
            var p=JsonSerializer.Deserialize<Preferences>(File.ReadAllText(PreferencesPath))
                ?? throw new InvalidDataException();
            prefs=p;
            persist=p.Persist; alerts=p.Alerts; chargeReminderEnabled=p.ChargeReminderEnabled;
            if(ChargeReminder.ValidThreshold(p.ChargeThreshold))chargeThreshold=p.ChargeThreshold;
        }
        catch(FileNotFoundException) { }
        catch(DirectoryNotFoundException) { }
        catch(Exception) { persist=false; unsaved=true; }
        store=new StoreQueue(reason=>Dispatcher.BeginInvoke(new Action(()=>quality!.Text="本地记录失败 · "+reason)));
        if(history!=null)store.Post(()=>history.Prune(Retention));
        var accent=SystemParameters.WindowGlassColor;
        // Darken light accents to keep the primary action readable on white.
        double factor=Math.Min(1,105/Math.Max(1,accent.R*.2126+accent.G*.7152+accent.B*.0722));
        Resources["Accent"]=new SolidColorBrush(Color.FromRgb((byte)(accent.R*factor),(byte)(accent.G*factor),(byte)(accent.B*factor)));
        Background=Surface("F2F5F8",SystemColors.WindowBrush);Foreground=Surface("1A1A1A",SystemColors.WindowTextBrush);
        var shell=new DockPanel{Margin=new Thickness(12,14,14,12)};
        tabs.TabStripPlacement=Dock.Left;
        quality=Text("",12);quality.Margin=new Thickness(4,10,0,0);
        ShowStorage();
        DockPanel.SetDock(quality,Dock.Bottom);shell.Children.Add(quality);
        shell.Children.Add(tabs);Content=shell;

        var overview=Page("概览");
        overview.Children.Add(Text("电源概览",15,true));
        headline=Text("正在读取供电状态…",25,true);overview.Children.Add(headline);
        summary=Text("",14);overview.Children.Add(summary);
        advice=Text("",14);overview.Children.Add(advice);
        var cards=new UniformCards(this){Columns=3,Margin=new Thickness(0,10,0,10)};
        status=Text("等待数据",20,true);power=Text("等待数据",20,true);
        var health=Text("等待读取",20,true);
        cards.Add("供电与电量",status);cards.Add("电池净功率   ·   非适配器输出",power);cards.Add("电池健康",health);
        summary.Tag=health;overview.Children.Add(cards);
        var row=new WrapPanel();row.Children.Add(ButtonFor("查看诊断",()=>tabs.SelectedIndex=1));
        row.Children.Add(ButtonFor("查看电池健康",()=>tabs.SelectedIndex=2));overview.Children.Add(row);
        overview.Children.Add(Text("近 5 分钟    /    供电趋势",17,true));
        overview.Children.Add(Text("悬停或使用左右方向键查看读数。净功率中线为 0 W，空白表示暂无连续数据。",12));
        chart.Background=Surface("FFFFFF",SystemColors.ControlBrush);
        chart.Foreground=Foreground;
        chart.IsVisibleChanged+=(_,_)=>Draw();
        overview.Children.Add(PanelCard(chart,6));
        stats=Text("",12);stats.Margin=new Thickness(2,8,0,0);overview.Children.Add(stats);

        overview.Children.Add(estimate);
        var diagnosis=Page("诊断");
        diagnosis.Children.Add(Text("供电诊断",26,true));
        var diagnosisRoot=diagnosis;
        diagnosis=Section(diagnosisRoot,"记录会话");
        SetupCapture(diagnosis);
        capture=Text("就绪 · 被动记录，前 3 分钟作为轻负载基线",16,true);diagnosis.Children.Add(capture);
        diagnosis.Children.Add(Text("不会自动加压或要求重新插拔。若有焦味、冒烟或外壳变形，停止使用适配器。",13));
        var actions=new WrapPanel();
        start=ButtonFor("开始记录",Begin);stop=ButtonFor("结束记录",()=>Finish());tag=ButtonFor("标记负载变化",()=>RecordEvent("用户标记",lastAc));
        stop.IsEnabled=tag.IsEnabled=false;
        actions.Children.Add(start);actions.Children.Add(stop);actions.Children.Add(tag);
        Button Result(string title,Action action)
        {
            var b=ButtonFor(title,action);
            b.IsEnabled=false;
            resultActions.Add(b);
            return b;
        }
        diagnosis.Children.Add(actions);
        diagnostics=Text("",14);diagnosis.Children.Add(diagnostics);
        diagnosis=Section(diagnosisRoot,"对照与报告");
        diagnosis.Children.Add(Text("完成记录后可保存对照 A。对照仅在本次运行中有效。",13));
        var reports=new WrapPanel();
        reports.Children.Add(Result("保存为对照 A",()=>{if(last is not null){first=last;UpdateCompare();}}));
        reports.Children.Add(Result("预览 Markdown 摘要",Preview));diagnosis.Children.Add(reports);
        compare=Text("",13);diagnosis.Children.Add(compare);
        preview=Text("",12);diagnosis.Children.Add(preview);
        var exports=new WrapPanel();
        foreach(var kind in new[]{"CSV","JSON","Markdown"}) exports.Children.Add(Result("导出 "+kind,()=>Export(kind)));
        diagnosis.Children.Add(exports);
        diagnosis=Section(diagnosisRoot,"最近事件");
        eventText=Text("暂无事件",13);diagnosis.Children.Add(eventText);

        var healthPage=Page("健康");
        healthPage.Children.Add(Text("电池健康",26,true));
        batteryInfo=Text("等待电池信息",20,true);
        healthPage.Children.Add(new Border{Child=batteryInfo,CornerRadius=new CornerRadius(12),Background=Surface("E7F2FC",SystemColors.ControlBrush),Padding=new Thickness(20),Margin=new Thickness(0,8,0,18)});
        healthPage.Children.Add(Text("健康度是满充容量 ÷ 设计容量，不是当前剩余电量。Windows 未上报的数值不会填 0。",13));
        var details=Section(healthPage,"电池详情");
        details.Children.Add(detail);
        var daily=Section(healthPage,"充放电统计 · 最近 30 个有记录的 UTC 日");
        daily.Children.Add(dayText);
        healthPage=Section(healthPage,"容量趋势 · UTC");
        healthPage.Children.Add(healthGraph);
        healthPage.Children.Add(Text("每日首次有效读数 · 按电池位置分组，换电池后请分开解读。",13));
        healthTrend=Text("正在读取本地记录…",15);healthPage.Children.Add(healthTrend);

        BuildArchive();
        BuildSupply();
        var settings=Page("设置");
        settings.Children.Add(Text("设置",26,true));
        var settingsRoot=settings;
        settings=Section(settingsRoot,"Windows 电源管理");
        settings.Children.Add(Text("可预览当前计划的熄屏和睡眠超时。只有确认后才写入；充电上限不通过此处设置。",13));
        settings.Children.Add(ButtonFor("打开 Windows 电源和电池设置",()=>Open("ms-settings:powersleep")));
        settings.Children.Add(ButtonFor("打开传统电源选项",()=>Open("control.exe","/name Microsoft.PowerOptions")));
        AddPowerTimeouts(settings);
        settings=Section(settingsRoot,"历史记录与通知");
        logging=new CheckBox{Content="保存本地历史（期限可选，健康与日汇总 180 天；诊断期间锁定）",IsChecked=persist,IsEnabled=history!=null,Margin=new Thickness(0,16,0,8)};
        logging.Checked+=(_,_)=>{persist=true;SavePreferences();};logging.Unchecked+=(_,_)=>{persist=false;SavePreferences();};settings.Children.Add(logging);
        var notify=new CheckBox{Content="异常提醒（默认关闭）",IsChecked=alerts,Margin=new Thickness(0,0,0,8)};
        notify.Checked+=(_,_)=>{alerts=true;SavePreferences();};notify.Unchecked+=(_,_)=>{alerts=false;SavePreferences();};settings.Children.Add(notify);
        var clearHistory=ButtonFor("清除本地历史",()=>{
            if(captureStart>=0){MessageBox.Show("请先结束诊断。");return;}
            if(MessageBox.Show("清除保存的历史和诊断数据？此操作不能撤销。","清除记录",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
            try
            {
                if(history!=null)store.Post(history.Clear); ResetArchive();generation++; samples.Clear(); events.Clear(); first=last=null;
                didSample=false; preview.Text=diagnostics.Text=compare.Text="";
                eventText.Text="暂无事件"; capture.Text="就绪 · 可开始新记录";
                foreach(var b in resultActions)b.IsEnabled=false;
                chart.Clear(); ShowHealthHistory();
            }
            catch(Exception){quality.Text="清除本地历史失败。";}
        });
        settings=Section(settingsRoot,"充电提醒");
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
            chargeThreshold=v;chargeReminder.Reset();SavePreferences();thresholdState.Text="当前提醒阈值 "+v+"% · "+(unsaved?"仅本次有效":"仅提醒，不停充");
        }));
        settings.Children.Add(thresholdRow);settings.Children.Add(thresholdState);
        settings.Children.Add(Text("适配器额定值、USB-C 协商上限和实测输出不等于电池净功率。此版本不会猜测这些数据。",13));
        settings.Children.Add(Text("关闭窗口会留在托盘；使用托盘的「退出」停止记录。",13));

        settings=Section(settingsRoot,"数据管理");
        SetupPrivacy(settingsRoot,settings);
        settings.Children.Add(clearHistory);
        past.Background=Surface("FFFFFF",SystemColors.ControlBrush);
        past.Foreground=Foreground;
        tray=new Forms.NotifyIcon{Icon=System.Drawing.SystemIcons.Information,Visible=true,Text="PowerTrace · 电源哨兵"};
        var menu=new Forms.ContextMenuStrip();
        menu.Items.Add("打开 PowerTrace",null,(_,_)=>Dispatcher.Invoke(Restore));
        SetupTray(menu);
        menu.Items.Add("退出",null,(_,_)=>Dispatcher.Invoke(()=>{exiting=true;Close();}));
        tray.ContextMenuStrip=menu;tray.DoubleClick+=(_,_)=>Dispatcher.Invoke(Restore);
        timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(5)};
        timer.Tick+=async (_,_)=>await SampleNow();
        IsVisibleChanged+=(_,_)=>ChangeInterval();
        StateChanged+=(_,_)=>ChangeInterval();
        timeout.Tick+=(_,_)=>{timeout.Stop();MarkStale();};
        deadline.Tick+=(_,_)=>Finish();
        lastClean=DateTime.UtcNow.Date;
        maintenance.Tick+=(_,_)=>PruneDue();
        maintenance.Start();
        SourceInitialized+=(_,_)=>Listen();
        Closing+=OnClose;
        Closed+=(_,_)=>{timer.Stop();deadline.Stop();maintenance.Stop();timeout.Stop();tray.Dispose();trayImage?.Dispose();store.Dispose();history?.Dispose();foreach(var t in tokens)WindowsPower.UnregisterPowerSettingNotification(t);source?.RemoveHook(Messages);};
        Loaded+=async (_,_)=>{ApplyAppearance();ShowHealthHistory();await SampleNow();timer.Start();};
    }

    private Border PanelCard(UIElement child,int pad=16)=>new()
    {
        Child=child,CornerRadius=new CornerRadius(8),Padding=new Thickness(pad),
        Background=Surface("FFFFFF",SystemColors.WindowBrush),
        BorderBrush=Surface("E5E5E5",SystemColors.WindowFrameBrush),BorderThickness=new Thickness(1),
        Margin=new Thickness(0,0,0,8)
    };
    private StackPanel Section(StackPanel root,string title)
    {
        var panel=new StackPanel();
        panel.Children.Add(Text(title,16,true));root.Children.Add(PanelCard(panel));
        return panel;
    }


    private sealed class UniformCards(Dashboard owner) : System.Windows.Controls.Primitives.UniformGrid
    {

        internal void Add(string label,TextBlock value)
        {
            var panel=new StackPanel{Margin=new Thickness(14,14,12,10)};
            var icon=Text(Children.Count switch{0=>"\uEBA4",1=>"\uE945",_=>"\uEB51"},18);
            icon.FontFamily=new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            if(!SystemParameters.HighContrast)icon.SetResourceReference(ForegroundProperty,"Accent");
            panel.Children.Add(icon);
            panel.Children.Add(Text(label,12));panel.Children.Add(value);
            Children.Add(new Border{Background=owner.Surface("FFFFFF",SystemColors.ControlBrush),BorderBrush=owner.Surface("E4E4E4",SystemColors.WindowFrameBrush),BorderThickness=new Thickness(1),Margin=new Thickness(0,0,6,0),CornerRadius=new CornerRadius(8),Child=panel});
        }
    }
    private StackPanel Page(string name)
    {
        var p=new StackPanel{Margin=new Thickness(22)};
        System.Windows.Documents.TextElement.SetForeground(p,Foreground);
        tabs.Items.Add(new TabItem{Header=name,Tag=name switch{"概览"=>"\uE80F","诊断"=>"\uE9D9","健康"=>"\uEB51","历史"=>"\uE81C","供电分析"=>"\uE945","通知"=>"\uEA8F",_=>"\uE713"},Content=new ScrollViewer{Content=p,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}});
        return p;
    }
    private static TextBlock Text(string value,double size,bool strong=false)=>new(){Text=value,FontSize=size,
        FontWeight=strong ? FontWeights.SemiBold : FontWeights.Normal,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)};
    private static Button ButtonFor(string name,Action click)
    {
        var b=new Button{Content=name,Padding=new Thickness(10,5,10,5),Margin=new Thickness(0,0,8,8),HorizontalAlignment=HorizontalAlignment.Left};
        b.Tag=name switch{"查看诊断" or "开始记录"=>"primary","清除本地历史" or "结束记录"=>"danger",_=>""};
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
        mode.SelectionChanged+=(_,_)=>{read=null;input.Clear();note.Text="请读取所选项的当前值。";};
        panel.Children.Add(row);panel.Children.Add(note);
    }
    private void ShowStorage()
    {
        quality.Text=(unsaved?"偏好读取或保存失败 · 当前偏好仅本次有效   |   ":"")+
            (history is null?"本地数据库不可用 · 仅本次记录":persist?"本地历史已启用":"已暂停写入本地历史");
    }
    private void SavePreferences()
    {
        try
        {
            Directory.CreateDirectory(History.Folder);
            var tmp=PreferencesPath+".tmp";
            File.WriteAllText(tmp,JsonSerializer.Serialize(prefs with {Persist=persist,Alerts=alerts,ChargeReminderEnabled=chargeReminderEnabled,ChargeThreshold=chargeThreshold}));
            File.Move(tmp,PreferencesPath,true);
            unsaved=false;
        }
        catch(Exception){unsaved=true;}
        ShowStorage();
    }
    private void PruneDue()
    {
        if(lastClean==DateTime.UtcNow.Date)return;
        try { if(history!=null){var days=Retention;store.Post(()=>history.Prune(days));} lastClean=DateTime.UtcNow.Date; ShowHealthHistory(); }
        catch(Exception){ quality.Text="历史清理失败，下次将重试。"; }
    }
    private void MarkStale()
    {
        stale=true; generation++; gap=true;
        headline.Text="数据已过期"; summary.Text="未能及时取得 Windows 数据";
        advice.Text="正在等待设备响应，暂不判断供电方向。";
        status.Text=power.Text=batteryInfo.Text=((TextBlock)summary.Tag).Text="等待读取";
        stats.Text="采集超时或失败"; tray.Text="PowerTrace · 数据已过期";
        if(captureStart>=0)diagnostics.Text=summary.Text;
        detail.Text=estimate.Text=supply.Text="等待读取";
        chart.Clear();
    }
    private void Open(string target,string? args=null)
    {
        try{Process.Start(new ProcessStartInfo(target,args??""){UseShellExecute=true});}
        catch(Exception){quality.Text="无法打开 Windows 设置。";}
    }
    private void Restore(){Show();if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;Activate();if(tabs.SelectedItem==historyTab)LoadArchive();}
    private void OnClose(object? sender,CancelEventArgs e)
    {
        if(exiting){if(captureStart>=0)Finish(true);return;}
        e.Cancel=true;Hide();
    }
    private bool ForegroundMode=>IsVisible && WindowState!=WindowState.Minimized;
    private void ChangeInterval()
    {
        Adapt();
        if(!ForegroundMode)ReleaseRange();
        Draw();
    }

    private void Listen()
    {
        var h=new WindowInteropHelper(this).Handle;source=HwndSource.FromHwnd(h);source?.AddHook(Messages);
        var g=sourceGuid;
        var handle=WindowsPower.RegisterPowerSettingNotification(h,ref g,0);
        if(handle!=IntPtr.Zero)tokens.Add(handle);
    }
    private IntPtr Messages(IntPtr h,int msg,IntPtr w,IntPtr l,ref bool handled)
    {
        if(msg==0x219)gap=true;
        if(msg==0x1a&&prefs.Theme=="跟随系统")Dispatcher.InvokeAsync(ApplyAppearance);
        if(msg!=0x218)return IntPtr.Zero;
        if(w.ToInt64()==0x8013 && l!=IntPtr.Zero && Marshal.PtrToStructure<Guid>(l)==sourceGuid && Marshal.ReadInt32(l,16)>=4)
        {
            var v=Marshal.ReadInt32(l,20);bool? ac=v switch{0=>true,1=>false,_=>null};
            generation++;
            burstUntil=clock.Elapsed.TotalSeconds+30;TrackSource(ac);
            status.Text=Source(ac)+" · 正在更新";
            power.Text="等待采样";headline.Text="正在核对供电状态";summary.Text=advice.Text="";
            tray.Text="PowerTrace · "+Source(ac);
            Dispatcher.InvokeAsync(async ()=>await SampleNow());
        }
        else if(w.ToInt64() is 4 or 7 or 18)
        {
            generation++; gap=true;RecordEvent(w.ToInt64()==4?"sleep":"resume",null);
            if(w.ToInt64()!=4){PruneDue();_=SampleNow();}
        }
        return IntPtr.Zero;
    }
    private void TrackSource(bool? ac)
    {
        if(!didSample || ac!=lastAc)
        {
            if(didSample){burstUntil=clock.Elapsed.TotalSeconds+30;Notify("电源切换",Source(ac),prefs.Source,5);}
            RecordEvent("source",ac);lastAc=ac;
        }
        didSample=true;
    }
    private void RecordEvent(string kind,bool? ac)
    {
        if(events.Count>0 && events[^1].Kind==kind && events[^1].Ac==ac && clock.Elapsed.TotalSeconds-events[^1].Seconds<.15)return;
        var x=new PowerEvent(DateTimeOffset.UtcNow,clock.Elapsed.TotalSeconds,ac,kind);
        events.Add(x);events.RemoveAll(e=>e.Seconds<x.Seconds-7200 && (captureStart<0||e.Seconds<captureStart));var id=sessionId;Write(()=>history?.Save(x,id));
        eventText.Text=string.Join("\n",events.TakeLast(14).Reverse().Select(e=>$"{e.Time.LocalDateTime:HH:mm:ss}  {EventName(e)}"));
    }
    private void Write(Action save)
    {
        if(!persist||history==null)return;
        try{store.Post(save);}
        catch(Exception){quality.Text="保存本地记录失败；实时监测仍可继续。";}
    }
    private async Task SampleNow()
    {
        if(busy || exiting)return;busy=true;
        var t=clock.Elapsed.TotalSeconds;var g=gap;gap=false;
        var epoch=generation;
        timeout.Start();
        try
        {
            var r=await Task.Run(()=>WindowsPower.Read(t,g));if(exiting)return;
            if(epoch!=generation){gap=true;return;}
            stale=false;
            var x=r.Sample;batteries=r.Batteries;TrackSource(x.Ac);
            samples.Add(x);samples.RemoveAll(a=>a.Seconds<t-7200 && (captureStart<0||a.Seconds<captureStart));
            var id=sessionId;
            var previous=samples.Count>1?samples[^2]:null;
            var consecutive=previous!=null&&!events.Any(e=>e.Seconds>=previous.Seconds && e.Kind is "source" or "resume" or "sleep");
            Write(()=>{history!.Save(x,id);if(consecutive)history.Accumulate(previous!,x);});
            if(x.Time-lastHealthRead>TimeSpan.FromMinutes(ForegroundMode?2:15))
            {
                var snapshot=batteries;lastHealthRead=x.Time;Write(()=>history?.SaveHealth(snapshot));if(ForegroundMode)ShowHealthHistory();
            }
            Refresh();
        }
        catch(Exception){if(!exiting)MarkStale();}
        finally
        {
            timeout.Stop(); busy=false;
            if(!exiting && epoch!=generation && !stale)_=Dispatcher.InvokeAsync(async ()=>await SampleNow());
        }
    }

    private void Refresh()
    {
        var x=samples[^1];var recent=samples.Where(a=>a.Seconds>=x.Seconds-300);
        var finding=Diagnosis.Evaluate(recent,events.Where(a=>a.Seconds>=x.Seconds-300));
        headline.Text=finding.Title;summary.Text=finding.Evidence;advice.Text=finding.Next;
        status.Text=Source(x.Ac)+" · "+(x.Percent is int p?p+"%":"电量未上报");
        power.Text=x.NetW is double w?$"{w:+0.0;-0.0;0.0} W · {(w>1?"充电":w<-1?"放电":"近零")}":"设备未提供瓦数";
        ((TextBlock)summary.Tag).Text=batteries.Count==1 && batteries[0].Health is double hh?$"{hh:0.0}% · 电池估计":
            batteries.Count>1 ? $"{batteries.Count} 块 · 分别查看" : "容量信息未上报";
        tray.Text="PowerTrace · "+status.Text+" · "+power.Text;
        batteryInfo.Text=batteries.Count==0?"Windows 未提供详细电池数据。":
            string.Join("\n\n",batteries.Select(b=>$"电池 {b.Slot}    健康估计 {(b.Health is double h?$"{h:0.0}%":"未上报")}\n"+
                $"满充 {Wh(b.FullWh)} / 设计 {Wh(b.DesignWh)}  ·  循环 {(b.Cycles?.ToString()??"未上报")}"));
        stats.Text=$"最近采样 {x.Time.LocalDateTime:HH:mm:ss}  ·  "+(x.Cpu is double c?$"CPU {c:0}%":"CPU 未上报");
        AutomationProperties.SetName(chart,$"供电趋势。{status.Text}，{power.Text}。{stats.Text}");
        if(captureStart>=0)
        {
            var elapsed=TimeSpan.FromSeconds(Math.Max(0,clock.Elapsed.TotalSeconds-captureStart));
            capture.Text=$"已记录 {elapsed:mm\\:ss} / {deadline.Interval.TotalMinutes:0} 分钟 · {(elapsed.TotalMinutes<3?"轻负载基线":"正常使用或复现")}";
            diagnostics.Text=Diagnosis.Evaluate(samples.Where(a=>a.Seconds>=captureStart),events.Where(a=>a.Seconds>=captureStart)).Evidence;
            if(elapsed>=deadline.Interval)Finish();
        }
        UpdateInsights(x,finding);
        Draw();
    }
    private static string Wh(double? n)=>n is double v?$"{v:0.0} Wh":"未上报";
    private static string Source(bool? ac)=>ac switch {true=>"外接电源",false=>"电池供电",_=>"供电未知"};
    private static string EventName(PowerEvent e)=>e.Kind switch{"source"=>Source(e.Ac),"sleep"=>"进入睡眠","resume"=>"唤醒","begin"=>"开始诊断","end"=>"结束诊断",_=>e.Kind};
    private void Begin()
    {
        if(captureStart>=0 || !CaptureOptions())return;
        generation++;deadline.Start();logging.IsEnabled=false;
        foreach(var b in resultActions)b.IsEnabled=false;
        preview.Text=compare.Text="";last=null;
        sessionId=Guid.NewGuid().ToString("N");captureStart=clock.Elapsed.TotalSeconds;
        var t=DateTimeOffset.UtcNow;var id=sessionId;var label=currentLabel;var rating=currentRating;
        Write(()=>{history!.Begin(id,t);history.Profile(id,label,rating);});RecordEvent("begin",lastAc);
        capture.Text="记录已开始 · 前 3 分钟保持正常轻负载";diagnostics.Text="";
        start.IsEnabled=false;stop.IsEnabled=tag.IsEnabled=true;ChangeInterval();_=SampleNow();
    }
    private void Finish(bool interrupted=false)
    {
        if(captureStart<0)return;
        generation++;deadline.Stop();logging.IsEnabled=history!=null;
        RecordEvent("end",lastAc);
        var s=samples.Where(x=>x.Seconds>=captureStart).ToArray();
        var e=events.Where(x=>x.Seconds>=captureStart).ToArray();
        var f=Diagnosis.Evaluate(s,e);
        if(stale||interrupted)f=new Finding(interrupted?"诊断中断":"数据已过期","本次记录不完整。","请重新采样。");
        last=new(s,e,f);var t=DateTimeOffset.UtcNow;var id=sessionId;Write(()=>history?.End(id,t,f.Title));captureOptions.IsEnabled=true;
        preview.Text="";
        foreach(var b in resultActions)b.IsEnabled=true;
        sessionId=Guid.NewGuid().ToString("N");captureStart=-1;
        capture.Text="记录已结束 · 可保存为对照或导出";
        diagnostics.Text=$"{f.Title}　·　{Recap(last)}\n{f.Evidence}\n{f.Next}"+
            (s.Length<2||s[^1].Seconds-s[0].Seconds<120?"\n不足 120 秒，无法判定持续净放电。":"");
        diagnostics.Text+="\n"+Insights.Evidence(s,e);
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
        if(last!=null && captureStart<0)PreviewFile(kind,last);
    }
    private void Draw()
    {
        if(!ForegroundMode || !chart.IsVisible || stale || samples.Count<2)
        {
            chart.Clear();
            return;
        }
        chart.Update(samples,events);
    }
}
