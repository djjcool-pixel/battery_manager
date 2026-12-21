using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace PowerTrace;

internal static partial class NoticeChecks
{
    internal static void Seed(History db)
    {
        var now=DateTimeOffset.UtcNow;
        db.Notice(new(now.AddMinutes(-74),"电源切换","外接电源"));
        db.Notice(new(now.AddMinutes(-70),"异常","接电时持续净放电"));
        db.Notice(new(now.AddMinutes(-65),"异常","接电时持续净放电"));
        db.Notice(new(now.AddMinutes(-55),"异常","观察到反复切换电源"));
    }
    private static IEnumerable<T> Children<T>(DependencyObject root) where T:DependencyObject
    {
        foreach(var item in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if(item is T match)yield return match;
            foreach(var child in Children<T>(item))yield return child;
        }
    }

    internal static void VerifyNavigation(Application app,Dashboard window)
    {
        using(var db=new History())
        {
            for(int i=1;i<=20;i++)
                db.SaveHealth(new[]{new Battery(1,-12,30,60+i*.08,65,null,null)},DateTimeOffset.UtcNow.AddDays(-i));
            var start=new DateTimeOffset(DateTime.Today.AddDays(-1).AddHours(10));
            for(int i=0;i<=120;i++)
                db.Save(new Sample(start.AddSeconds(i*5),i*5,true,80,false,-7,34),"notice-test");
            db.Notice(new(start.AddMinutes(4),"异常","接电时持续净放电"));
            db.Notice(new(start.AddMinutes(5),"异常","接电时持续净放电"));
        }
        window.ShowActivated=false;
        window.Loaded+=async (_,_)=>{
            var tabs=Children<TabControl>(window).Single();
            var notices=tabs.Items.OfType<TabItem>().Single(t=>Equals(t.Header,"通知"));
            tabs.SelectedItem=notices;
            for(int i=0;i<100&&!Children<Button>(notices).Any(b=>Equals(b.Content,"查看当时曲线"));i++)await Task.Delay(50);
            var open=Children<Button>(notices).Single(b=>Equals(b.Content,"查看当时曲线"));
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var history=(TabItem)tabs.SelectedItem;
            if(!Equals(history.Header,"历史"))throw new Exception("Wrong destination");
            for(int i=0;i<100&&!Children<Expander>(history).Any(e=>e.IsExpanded);i++)await Task.Delay(50);
            var plot=Children<Expander>(history).Single(e=>e.IsExpanded);
            var labels=Children<TextBlock>(plot).Select(t=>t.Text).ToArray();
            if(!labels.Any(s=>s.Contains("10:05:00"))||
               !labels.Any(s=>s.Contains("有效区间 5 分钟"))||
               Children<Slider>(plot).Single().Value!=300)throw new Exception(string.Join(" | ",labels));
            Console.WriteLine("PASS grouped notification opens exact 5-minute history window");
            await VerifyControls(tabs,history,plot);
            app.Shutdown();
        };
    }

    private static async Task VerifyControls(TabControl tabs,TabItem history,Expander plot)
    {
        var slider=Children<Slider>(plot).Single();
        slider.ApplyTemplate();
        if(slider.Template.FindName("PART_Track",slider) is not System.Windows.Controls.Primitives.Track track||
            track.Thumb==null||track.Value!=slider.Value)throw new Exception("Missing timeline track");
        Console.WriteLine("PASS timeline track and thumb reflect review position");
        var advanced=Children<Expander>(history).Single(e=>e.Header is TextBlock h&&h.Text.StartsWith("高级"));
        advanced.IsExpanded=true;
        history.UpdateLayout();
        var duration=Children<ComboBox>(advanced).Single(c=>c.IsEditable);
        duration.ApplyTemplate();
        if(duration.Template.FindName("PART_EditableTextBox",duration) is not TextBox editor||!editor.IsVisible)
            throw new Exception("Duration editor hidden");
        editor.Text="17";
        if(duration.Text!="17")throw new Exception("Custom duration did not reach combo box");
        Console.WriteLine("PASS custom duration entry in advanced history");
        var charging=tabs.Items.OfType<TabItem>().Single(t=>Equals(t.Header,"充电"));
        tabs.SelectedItem=charging;
        await Task.Delay(150);
        charging.UpdateLayout();
        var chargeStatus=Children<TextBlock>(charging).Single(x=>System.Windows.Automation.AutomationProperties.GetName(x)=="硬件充电上限状态");
        if(!chargeStatus.IsVisible||chargeStatus.Text.Length==0||Children<Button>(charging).Any(x=>Equals(x.Content,"预览限充设置")&&x.IsVisible))
            throw new Exception("Charge policy controls visible without hardware read");
        if(!Simulated&&ChargePlatform.Detect().Maker.Contains("HASEE",StringComparison.OrdinalIgnoreCase)&&
           (!chargeStatus.Text.Contains("FlexiCharger")||Children<Button>(charging).Any(x=>Equals(x.Content,"读取充电策略"))!=ChargePlatform.Detect().HaseeFlex))
            throw new Exception("Unexpected vendor capability");
        Console.WriteLine("PASS hardware status visible and charging edits gated");
        if(Simulated||Environment.GetCommandLineArgs().Contains("--verify-flex-read"))
        {
            var read=Children<Button>(charging).Single(x=>Equals(x.Content,"读取充电策略"));
            if((!Simulated&&!ChargePlatform.Detect().HaseeFlex)||!read.IsVisible)throw new Exception("No Hasee reader");
            read.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;i<100&&!read.IsEnabled;i++)await Task.Delay(50);
            charging.UpdateLayout();
            if(!read.IsEnabled||!Children<Button>(charging).Any(x=>Equals(x.Content,"自定义")&&x.IsVisible))
                throw new Exception("No hardware response: "+chargeStatus.Text);
            Console.WriteLine("PASS hardware read in charging: "+chargeStatus.Text);
            foreach(var name in new[]{"电池养护","智能均衡","外出准备","自定义"})
                if(!Children<Button>(charging).Single(b=>Equals(b.Content,name)).IsVisible)throw new Exception("Missing "+name);
            Children<Button>(charging).Single(b=>Equals(b.Content,"自定义")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            charging.UpdateLayout();
            if(!Children<Button>(charging).Single(b=>Equals(b.Content,"预览限充设置")).IsVisible)throw new Exception("Missing custom editor");
            Console.WriteLine("PASS four modes and custom charge editor");
        }
        if(Simulated){await VerifySwitch(tabs,charging);tabs.SelectedIndex=0;await Task.Delay(150);Capture(tabs,"overview");}
        var settings=tabs.Items.OfType<TabItem>().Single(t=>Equals(t.Header,"设置"));
        tabs.SelectedItem=settings;
        await Task.Delay(100);
        settings.UpdateLayout();
        var picker=Children<ComboBox>(settings).Single(c=>System.Windows.Automation.AutomationProperties.GetName(c)=="应用主题");
        if(!picker.IsVisible||picker.SelectedItem==null)throw new Exception("Missing theme");
        foreach(var name in new[]{"深色","浅色"})
        {
            picker.SelectedItem=name;
            settings.UpdateLayout();
            if(!Equals(picker.SelectedItem,name))throw new Exception("Failed to select "+name);
            foreach(var box in Children<CheckBox>(settings).Where(b=>b.IsVisible))
            {
                if(box.ActualWidth<=0||box.ActualWidth>tabs.ActualWidth)throw new Exception("Invalid toggle width");
                if(!SystemParameters.HighContrast&&
                   (box.Template.FindName("State",box) as TextBlock)?.Text!=(box.IsChecked==true?"开":"关"))
                    throw new Exception("Incorrect toggle state");
            }
        }
        if(Simulated)
        {
            tabs.SelectedItem=charging;
            await Task.Delay(100);
            Capture(tabs,"light");
        }
        Console.WriteLine("PASS isolated theme switching and toggle state");
        var health=tabs.Items.OfType<TabItem>().Single(t=>Equals(t.Header,"健康"));
        tabs.SelectedItem=health;
        for(int i=0;i<100&&!Children<HealthPlot>(health).Any(p=>p.ActualWidth>=210);i++)await Task.Delay(50);
        var graph=Children<HealthPlot>(health).Single();
        if(!graph.IsVisible||graph.ActualWidth<210||graph.ActualHeight<120)throw new Exception("Health graph not laid out");
        Console.WriteLine("PASS health plot visible in narrow window");
        var overview=(TabItem)tabs.Items[0];
        tabs.SelectedItem=overview;
        var evidence=Children<Expander>(overview).Single(e=>e.Header is TextBlock h&&h.Text=="查看自动分析依据");
        evidence.IsExpanded=true;
        for(int i=0;i<60&&!Children<TextBlock>(evidence).Any(t=>t.Text.Contains("有效区间"));i++)await Task.Delay(50);
        if(!Children<TextBlock>(evidence).Any(t=>t.Text.Contains("有效区间")))throw new Exception("No analysis after expand");
        Console.WriteLine("PASS evidence available when expanded");
    }

    internal static void Run(Action<bool,string> check)
    {
        var at=new DateTimeOffset(new DateTime(2026,3,15,12,0,0));
        var n=new NoticeItem(at,"异常","接电时持续净放电");
        var other=n with {Message="观察到反复切换电源"};
        var policy=new NoticePolicy();
        check(policy.Popup(n,0,false,false)&&!policy.Popup(n,899,false,false)&&policy.Popup(n,900,false,false),"popup cooldown boundary");
        check(policy.Popup(other,901,false,false),"unrelated warnings never suppress each other");
        policy=new NoticePolicy();
        check(!policy.Popup(n,0,true,false)&&!policy.Popup(n with {At=at.AddHours(10)},1,false,true)&&
            policy.Popup(n with {At=at.AddHours(-4)},2,false,true),"quiet hours and mute never consume popup allowance");
        var groups=NoticePolicy.Group(new[]{n,other,n with {At=at.AddSeconds(1)},n with {At=at.AddSeconds(901)}});
        check(groups.Length==3&&groups[1].Count==2&&groups[0].Count==1,"interleaved warning counts retain separate incidents");
        var late=n with {At=at.AddHours(12).AddSeconds(-1)};
        check(NoticePolicy.Group(new[]{late,late with {At=late.At.AddSeconds(2)}}).Length==2,"daily review never combines different dates");
        var item=new NoticeItem(at,"电源切换","电池供电");
        var latest=item with {At=at.AddSeconds(3),Message="外接电源"};
        var pair=NoticePolicy.Group(new[]{latest,item}).Single();
        check(pair.Count==2&&pair.Latest==latest,"rapid switching shows final source");
        var a=new Sample(at,0,true,99,true,3,20);
        var b=a with {Seconds=5,Percent=100,NetW=0};
        check(NoticePolicy.Full(a,b,true)&&!NoticePolicy.Full(a,b with {Ac=false},true)&&
            !NoticePolicy.Full(a,b with {NetW=-3},true)&&!NoticePolicy.Full(a,b,false),"full alert requires compatible AC reading and opt-in");
        check(NoticePolicy.Charge(a,b,true,true)?.Kind=="充电完成"&&
            NoticePolicy.Charge(a,b,false,true)?.Kind=="到量提醒"&&NoticePolicy.Charge(a,b,false,false)==null,
            "one reminder when completion coincides with target");
        check(Dashboard.HasNearbySample(new[]{a},at.AddSeconds(40))&&
            !Dashboard.HasNearbySample(new[]{a},at.AddSeconds(41))&&
            !Dashboard.HasNearbySample(Array.Empty<Sample>(),at),"notification review marks missing readings");
        var conflict=b with {Percent=91,NetW=-6};
        check(NoticePolicy.Issues(a,conflict,n.Message).Count()==3,"persistent issue, contradictory telemetry and jump coexist");
        using var db=new History();
        db.Notice(n);db.Notice(other);
        check(db.RecentNotices().SequenceEqual(new[]{other,n}),"notice typed timestamp and deterministic ordering");
        db.Clear();
        check(db.RecentNotices().Length==0,"clearing removes notices");
    }
}
