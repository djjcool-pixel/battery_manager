using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PowerTrace;
internal sealed partial class Dashboard
{
    private readonly DatePicker from=new(){SelectedDate=DateTime.Today,Width=166,Height=38,FontSize=15};
    private readonly DatePicker to=new(){SelectedDate=DateTime.Today,Width=166,Height=38,FontSize=15};
    private readonly TextBlock charges=Text("",13);
    private readonly ComboBox recordings=new(){MinWidth=305,MaxWidth=510,Margin=new Thickness(0,0,8,8)};
    private readonly ComboBox markers=new(){MinWidth=260,MaxWidth=500,Margin=new Thickness(0,0,8,8)};
    private readonly TrendView past=new(){Height=210,ClipToBounds=true};
    private readonly TextBlock rollup=Text("",14),comparison=Text("",14),rangeText=Text("",13);
    private readonly Slider position=new(){Minimum=0,Maximum=1};
    private readonly CheckBox redact=new(){Content="导出时隐藏精确日期并移除手动标记",IsChecked=true};
    private readonly Expander comparePanel=new(),chargePanel=new();
    private Archive? archive;
    private Record? view,baseline;
    private bool sessionView;
    private string baselineTitle="",viewTitle="";
    private double zoom=300;
    private int revision;
    private TabItem? historyTab;
    private readonly System.Windows.Threading.DispatcherTimer dateDelay=new(){Interval=TimeSpan.FromMilliseconds(300)};
    private void BuildArchive(StackPanel advanced)
    {
        var root=Page("历史");
        System.Windows.Automation.AutomationProperties.SetName(position,"时间线位置，单位秒");
        System.Windows.Automation.AutomationProperties.SetName(markers,"供电事件");
        System.Windows.Automation.AutomationProperties.SetName(recordings,"历史记录");
        position.IsMoveToPointEnabled=true;
        position.LargeChange=60;
        position.SmallChange=5;
        historyTab=(TabItem)tabs.Items[tabs.Items.Count-1];
        root.Children.Add(Text("用电历史",25,true));
        foreach(var p in new[]{("今天",1),("过去 24 小时",1),("近 7 天",7),("近 30 天",30),("自定义",0)})
        {
            var option=ButtonFor(p.Item1,()=>SelectPeriod(p.Item1,p.Item2));
            if(p.Item1==period)option.Tag="primary";
            quick.Children.Add(option);
        }
        quick.Children.Add(ButtonFor("刷新",()=>LoadArchive()));
        root.Children.Add(quick);
        var query=new WrapPanel{Margin=new Thickness(0,2,0,8)};
        void Field(DatePicker picker,string name)
        {
            var column=new StackPanel{Margin=new Thickness(0,0,12,4)};
            var label=Text(name,13);label.Margin=new Thickness(0,0,0,4);
            column.Children.Add(label);
            column.Children.Add(picker);
            System.Windows.Automation.AutomationProperties.SetName(picker,name);
            picker.SelectedDateChanged+=(_,_)=>{
                if(period!="自定义"||tabs.SelectedItem!=historyTab)return;
                selectedReview=null;
                dateDelay.Stop();
                ReleaseRange();
                rangeText.Text="正在更新时间范围…";
                dateDelay.Start();
            };
            query.Children.Add(column);
        }
        Field(from,"开始日期");Field(to,"结束日期");
        dateDelay.Tick+=(_,_)=>{
            dateDelay.Stop();
            if(!exiting&&ForegroundMode&&tabs.SelectedItem==historyTab&&period=="自定义")LoadArchive();
        };
        customDates.Children.Add(query);customDates.Visibility=Visibility.Collapsed;
        root.Children.Add(customDates);
        root.Children.Add(rangeText);
        back.Click+=(_,_)=>{if(archive!=null)Display(archive,"日期范围");};
        root.Children.Add(back);back.Visibility=Visibility.Collapsed;
        root.Children.Add(PanelCard(story));
        root.Children.Add(extras);
        MoreInfo(root,"高级 · 单独记录与导出").Children.Add(advanced);
        Section(extras,"值得关注的时刻").Children.Add(highlights);
        MoreInfo(extras,"单独保存的记录").Children.Add(sessionsList);
        StackPanel More(string name,Expander? exp=null)
        {
            var child=new StackPanel{Margin=new Thickness(0,12,0,0)};
            var block=exp??new Expander();
            var caption=Text(name,15,true);caption.Margin=new Thickness(0);block.Header=caption;block.Content=child;block.Foreground=Foreground;
            extras.Children.Add(PanelCard(block,12));return child;
        }
        var time=More("查看供电、功率和 CPU 曲线",focus);
        time.Children.Add(attention);
        time.Children.Add(Text("拖动滑块定位，滚轮缩放。橙色标记代表事件。",12));
        var bar=new WrapPanel();
        foreach(var pair in new[]{("5 分钟",300),("30 分钟",1800),("1 小时",3600),("24 小时",86400),("全段",0)})
            bar.Children.Add(ButtonFor(pair.Item1,()=>{zoom=pair.Item2;Plot();}));
        time.Children.Add(bar);
        past.PreviewMouseWheel+=(_,e)=>{zoom=Math.Clamp((zoom==0?position.Maximum:zoom)*(e.Delta>0?.5:2),60,31*86400);Plot();e.Handled=true;};
        time.Children.Add(past);time.Children.Add(position);
        position.ValueChanged+=(_,_)=>Plot();
        time.Children.Add(rollup);
        var locate=new WrapPanel();locate.Children.Add(markers);
        locate.Children.Add(ButtonFor("定位事件",()=>{
            if(view?.Samples.Length>0&&markers.SelectedItem is EventEntry m)
            {
                zoom=300;position.Value=(m.Event.Time-view.Samples[0].Time).TotalSeconds;Plot();
            }
        }));
        time.Children.Add(locate);
        focus.Expanded+=(_,_)=>Plot();
        comparePanel.Expanded+=(_,_)=>ComparePast();
        chargePanel.Expanded+=(_,_)=>ShowCharges();
        var ab=More("比较两次诊断",comparePanel);
        ab.Children.Add(Text("选一条诊断并打开，设为 A 后再打开另一条。",13));
        var pick=new WrapPanel();pick.Children.Add(recordings);
        pick.Children.Add(ButtonFor("打开会话",OpenSession));
        pick.Children.Add(ButtonFor("返回所选日期",()=>{if(archive!=null)Display(archive,"日期范围");}));
        pick.Children.Add(ButtonFor("当前作为 A",()=>{if(view!=null&&sessionView){baseline=view;baselineTitle=viewTitle;ComparePast();}else comparison.Text="请先打开一次诊断，再保存为对照。";}));
        ab.Children.Add(pick);ab.Children.Add(comparison);
        var export=More("导出当前记录");
        export.Children.Add(redact);
        var types=new WrapPanel{Margin=new Thickness(0,10,0,0)};
        foreach(var format in new[]{"CSV","JSON","Markdown"})
            types.Children.Add(ButtonFor("预览 "+format,()=>{if(view!=null)PreviewFile(format,view);}));
        export.Children.Add(types);
        More("查看每次充电 · 最近 30 段",chargePanel).Children.Add(charges);

        tabs.SelectionChanged+=(_,e)=>{if(e.OriginalSource!=tabs)return;if(tabs.SelectedItem==historyTab)LoadArchive();else ReleaseRange();};
    }
    private sealed record EventEntry(PowerEvent Event)
    {
        public override string ToString()=>$"{Event.Time.LocalDateTime:MM-dd HH:mm:ss}  {EventName(Event)}";
    }
    private void ReleaseRange()
    {
        story.Children.Clear();sessionsList.Children.Clear();highlights.Children.Clear();
        extras.Visibility=Visibility.Collapsed;back.Visibility=Visibility.Collapsed;
        rangeText.Visibility=Visibility.Visible;
        revision++;archive=null;view=null;recordings.ItemsSource=markers.ItemsSource=null;
        charges.Text="";past.Clear();comparison.Text=rollup.Text=rangeText.Text="";
    }
    private void ResetArchive()
    {
        ReleaseRange();baseline=null;recordings.ItemsSource=markers.ItemsSource=null;
        past.Clear();comparison.Text=rollup.Text=rangeText.Text=dayText.Text="";
        healthRevision++;healthGraph.Tag=null;healthGraph.Children.Clear();healthTrend.Text="";ResetReport();
    }
    private NoticeItem? pendingNotice;
    private async void LoadArchive()
    {
        dateDelay.Stop();
        var notice=pendingNotice;
        pendingNotice=null;
        bool rolling=period=="过去 24 小时";
        if(period!="自定义")
        {
            from.SelectedDate=DateTime.Today.AddDays(1-periodDays);
            to.SelectedDate=DateTime.Today;
        }
        if(history==null){rangeText.Text="数据库不可用";return;}
        if(from.SelectedDate is not DateTime a||to.SelectedDate is not DateTime b||a>b||b==DateTime.MaxValue.Date)
        {ReleaseRange();rangeText.Text="请填写起止日期，结束日期不能早于开始日期。";return;}
        ReleaseRange();
        var ticket=++revision;
        rangeText.Text="正在查询…";
        var startAt=rolling?DateTimeOffset.Now.AddDays(-1):new DateTimeOffset(a);
        var endAt=rolling?DateTimeOffset.Now:new DateTimeOffset(b.AddDays(1));
        try
        {
            var result=await store.Query(()=>history.Read(startAt,endAt));
            if(ticket!=revision)return;
            archive=result;recordings.ItemsSource=result.Sessions;recordings.SelectedIndex=result.Sessions.Length>0?0:-1;
            rangeText.Text=$"{startAt.LocalDateTime:yyyy-MM-dd HH:mm} 至 {(endAt>DateTimeOffset.Now?DateTimeOffset.Now:endAt).LocalDateTime:MM-dd HH:mm}   ·   最多保留 {Retention} 天"+(result.Sessions.Length>0?$"   ·   {result.Sessions.Length} 次单独记录":"");
            Display(result,"日期范围");
            if(notice!=null)FocusNotice(result.Samples,notice);
        }
        catch(Exception){if(ticket==revision){ResetArchive();rangeText.Text="查询失败，请缩小范围后重试。";}}
    }
    internal static bool HasNearbySample(Sample[] data,DateTimeOffset at)=>
        WindowRows(data,at.AddSeconds(-40),at.AddSeconds(40)).Length>0;

    private void FocusNotice(Sample[] data,NoticeItem notice)
    {
        string label=$"{notice.At.LocalDateTime:MM-dd HH:mm:ss}  ·  {notice.Message}";
        if(!HasNearbySample(data,notice.At))
        {
            story.Children.Insert(0,Text(label+"。提醒前后 40 秒没有采样，无法还原当时的功率。",15,true));
            return;
        }
        zoom=300;
        position.Value=Math.Clamp((notice.At-data[0].Time).TotalSeconds,0,position.Maximum);
        focus.IsExpanded=true;
        Plot();
        attention.Text=label;
        focus.UpdateLayout();
        focus.BringIntoView();
    }
    private async void OpenSession()
    {
        if(history==null||recordings.SelectedItem is not Session s){comparison.Text="请选择已结束的诊断";return;}
        int ticket=++revision;
        try
        {
            var rows=await store.Query(()=>history.Read(s.Time,s.Time.AddDays(1),s.Id));
            if(ticket==revision)Display(rows,s.ToString(),s.Title);
        }
        catch(Exception){comparison.Text="会话读取失败";}
    }
    private void Display(Archive a,string title,string? saved=null)
    {
        var data=a.Samples;viewTitle=title;sessionView=saved!=null;
        var finding=saved==null?new Finding("历史范围",title,"请结合事件查看。"):
            new Finding(saved,"历史会话已保存的结论","请结合当时的采样覆盖率复核。");
        view=new(data,a.Events,finding);
        ShowStory(a,saved!=null);
        if(historyTab?.Content is ScrollViewer scroller)scroller.ScrollToTop();
        ShowCharges();
        markers.ItemsSource=a.Events.Reverse().Select(e=>new EventEntry(e)).ToArray();
        markers.SelectedIndex=a.Events.Length>0?0:-1;
        position.Maximum=data.Length<2?1:Math.Max(1,(data[^1].Time-data[0].Time).TotalSeconds);
        zoom=saved==null?3600:0;
        position.Value=position.Maximum;
        Plot();ComparePast();
    }
    internal static (DateTimeOffset Start, DateTimeOffset End) PlotBounds(
        DateTimeOffset first,DateTimeOffset last,double center,double width)
    {
        var span=(last-first).TotalSeconds;
        if(width<=0||width>=span)return (first,last);
        var right=Math.Clamp(center+width/2,width,span);
        var end=right>=span?last:first.AddSeconds(right);
        return (right<=width?first:end.AddSeconds(-width),end);
    }
    private void ShowCharges()
    {
        if(chargePanel.IsExpanded&&view!=null)charges.Text=Insights.Charges(view.Samples,view.Events);
    }
    internal static Sample[] WindowRows(Sample[] data,DateTimeOffset start,DateTimeOffset end)
    {
        if(data.Length==0||start<=data[0].Time&&end>=data[^1].Time)return data;
        int Bound(DateTimeOffset target,bool includeEqual)
        {
            int lo=0,hi=data.Length;
            while(lo<hi)
            {
                int mid=lo+(hi-lo)/2;
                var t=data[mid].Time;
                if(t<target||includeEqual&&t==target)lo=mid+1;
                else hi=mid;
            }
            return lo;
        }
        return data[Bound(start,false)..Bound(end,true)];
    }
    private void Plot()
    {
        if(view==null||!focus.IsExpanded)return;
        var data=view.Samples;
        if(data.Length==0){past.Clear();rollup.Text="没有记录。请选择其他日期或开启历史保存。";return;}
        double width=zoom==0?position.Maximum:zoom;
        var (start,end)=PlotBounds(data[0].Time,data[^1].Time,position.Value,zoom);
        if(zoom==0||width>=position.Maximum)width=Math.Max(1,position.Maximum);
        var part=WindowRows(data,start,end);
        var edges=zoom==0?view.Events:view.Events.Where(e=>e.Time>=start&&e.Time<=end).ToArray();
        rollup.Text=$"{start.LocalDateTime:g} — {end.LocalDateTime:g}　·　"+Insights.Evidence(part,edges);
        // Bound drawing cost without bridging missing time or discarding extrema.
        var plot=new List<Sample>();
        int stride=Math.Max(1,(int)Math.Ceiling(part.Length/800d));
        foreach(var block in part.Chunk(stride))
        {
            foreach(var p in new[]{block[0],block.MinBy(v=>v.NetW)!,block.MaxBy(v=>v.NetW)!,block[^1]}.Where(p=>p!=null).Distinct().OrderBy(t=>t.Time))
                plot.Add(p with {Seconds=(p.Time-start).TotalSeconds,Gap=p.Gap||block.Any(v=>v.Gap)});
        }
        past.Update(plot,edges,width,end,Math.Max(40,40*stride));
    }
    private void ComparePast()
    {
        if(view==null||!comparePanel.IsExpanded)return;
        string Describe(string title,Record r)=>title+"\n"+Insights.Evidence(r.Samples,r.Events);
        comparison.Text=(baseline==null?"":("A   "+Describe(baselineTitle,baseline)+"\n\n"))+
            (baseline==null?"当前   ":"B   ")+Describe(viewTitle,view)+
            "\n仅比较相近电量、时长、负载和设置下的读数。额定瓦数为手填，无法证明适配器实际输出。";
    }
}
