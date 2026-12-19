using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PowerTrace;
internal sealed partial class Dashboard
{
    private readonly DatePicker from=new(){SelectedDate=DateTime.Today,Width=145};
    private readonly DatePicker to=new(){SelectedDate=DateTime.Today,Width=145};
    private readonly TextBlock charges=Text("",13);
    private readonly ComboBox recordings=new(){MinWidth=305,MaxWidth=510,Margin=new Thickness(0,0,8,8)};
    private readonly ComboBox markers=new(){MinWidth=260,MaxWidth=500,Margin=new Thickness(0,0,8,8)};
    private readonly TrendView past=new(){Height=210,ClipToBounds=true};
    private readonly TextBlock rollup=Text("",14),comparison=Text("",14),noticeLog=Text("",14),rangeText=Text("",13);
    private readonly Slider position=new(){Minimum=0,Maximum=1};
    private readonly CheckBox redact=new(){Content="导出时隐藏精确日期并移除手动标记",IsChecked=true};
    private Archive? archive;
    private Record? view,baseline;
    private string baselineTitle="",viewTitle="";
    private double zoom=300;
    private int revision;
    private TabItem? historyTab;
    private void BuildArchive()
    {
        var root=Page("历史");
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
        var query=new WrapPanel();
        query.Children.Add(from);query.Children.Add(Text("  至  ",14));query.Children.Add(to);
        query.Children.Add(ButtonFor("查询",()=>LoadArchive()));
        customDates.Children.Add(query);customDates.Visibility=Visibility.Collapsed;
        root.Children.Add(customDates);
        root.Children.Add(rangeText);
        back.Click+=(_,_)=>{if(archive!=null)Display(archive,"日期范围");};
        root.Children.Add(back);back.Visibility=Visibility.Collapsed;
        root.Children.Add(PanelCard(story));
        root.Children.Add(extras);
        Section(extras,"值得关注的时刻").Children.Add(highlights);
        Section(extras,"最近的诊断").Children.Add(sessionsList);
        StackPanel More(string name,Expander? exp=null)
        {
            var child=new StackPanel{Margin=new Thickness(0,12,0,0)};
            var block=exp??new Expander();
            block.Header=Text(name,15,true);block.Content=child;block.Foreground=Foreground;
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
        var ab=More("比较两次诊断");
        ab.Children.Add(Text("选一条诊断并打开，设为 A 后再打开另一条。",13));
        var pick=new WrapPanel();pick.Children.Add(recordings);
        pick.Children.Add(ButtonFor("打开会话",OpenSession));
        pick.Children.Add(ButtonFor("返回所选日期",()=>{if(archive!=null)Display(archive,"日期范围");}));
        pick.Children.Add(ButtonFor("当前作为 A",()=>{if(view!=null){baseline=view;baselineTitle=viewTitle;ComparePast();}}));
        ab.Children.Add(pick);ab.Children.Add(comparison);
        var export=More("导出当前记录");
        export.Children.Add(redact);
        var types=new WrapPanel{Margin=new Thickness(0,10,0,0)};
        foreach(var format in new[]{"CSV","JSON","Markdown"})
            types.Children.Add(ButtonFor("预览 "+format,()=>{if(view!=null)PreviewFile(format,view);}));
        export.Children.Add(types);
        More("查看每次充电 · 最近 30 段").Children.Add(charges);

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
        past.Clear();comparison.Text=rollup.Text=rangeText.Text=noticeLog.Text=dayText.Text="";
        healthGraph.Children.Clear();typical=null;
    }
    private async void LoadArchive()
    {
        bool rolling=period=="过去 24 小时";
        if(period!="自定义")
        {
            from.SelectedDate=DateTime.Today.AddDays(1-periodDays);
            to.SelectedDate=DateTime.Today;
        }
        if(history==null){rangeText.Text="数据库不可用";return;}
        if(from.SelectedDate is not DateTime a||to.SelectedDate is not DateTime b||a>b||b==DateTime.MaxValue.Date)
        {rangeText.Text="请选择有效日期范围";return;}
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
            rangeText.Text=$"{startAt.LocalDateTime:yyyy-MM-dd HH:mm} 至 {(endAt>DateTimeOffset.Now?DateTimeOffset.Now:endAt).LocalDateTime:MM-dd HH:mm}   ·   最多保留 {Retention} 天   ·   {result.Sessions.Length} 次诊断";
            Display(result,"日期范围");
        }
        catch(Exception){if(ticket==revision){ResetArchive();rangeText.Text="查询失败，请缩小范围后重试。";}}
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
        var data=a.Samples;viewTitle=title;
        var finding=saved==null?new Finding("历史范围",title,"请结合事件查看。"):
            new Finding(saved,"历史会话已保存的结论","请结合当时的采样覆盖率复核。");
        view=new(data,a.Events,finding);
        ShowStory(a,saved!=null);
        if(historyTab?.Content is ScrollViewer scroller)scroller.ScrollToTop();
        charges.Text=Insights.Charges(data,a.Events);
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
    private void Plot()
    {
        if(view==null)return;
        var data=view.Samples;
        if(data.Length==0){past.Clear();rollup.Text="没有记录。请选择其他日期或开启历史保存。";return;}
        double width=zoom==0?position.Maximum:zoom;
        var (start,end)=PlotBounds(data[0].Time,data[^1].Time,position.Value,zoom);
        if(zoom==0||width>=position.Maximum)width=Math.Max(1,position.Maximum);
        var part=data.Where(y=>y.Time>=start&&y.Time<=end).ToArray();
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
        if(view==null)return;
        string Describe(string title,Record r)=>title+"\n"+Insights.Evidence(r.Samples,r.Events);
        comparison.Text=(baseline==null?"":("A   "+Describe(baselineTitle,baseline)+"\n\n"))+
            (baseline==null?"当前   ":"B   ")+Describe(viewTitle,view)+
            "\n仅比较相近电量、时长、负载和设置下的读数。额定瓦数为手填，无法证明适配器实际输出。";
    }
    internal static string Serialize(string kind,Sample[] samples,PowerEvent[] events,Finding finding,bool hide)
    {
        var origin=samples.Select(p=>p.Time).Concat(events.Select(e=>e.Time)).DefaultIfEmpty(DateTimeOffset.UnixEpoch).Min();
        DateTimeOffset Stamp(DateTimeOffset t)=>hide?DateTimeOffset.UnixEpoch+(t-origin):t;
        var rows=samples.Select(x=>x with {Time=Stamp(x.Time),Seconds=(x.Time-origin).TotalSeconds}).ToArray();
        var marks=events.Where(e=>!hide||!e.Kind.StartsWith("用户")).Select(e=>e with {Time=Stamp(e.Time),Seconds=(e.Time-origin).TotalSeconds}).ToArray();
        var outputFinding=hide&&finding.Title=="历史范围"?finding with {Evidence="所选时段"}:finding;
        if(kind=="CSV")return History.Csv(rows).Replace("utc,",hide?"relative_epoch_utc,":"utc,");
        if(kind=="JSON")return JsonSerializer.Serialize(new {RelativeToUnixEpoch=hide,Samples=rows,Events=marks,Finding=outputFinding},
            new JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
        return Markdown(new(rows,marks,outputFinding))+"\n\n"+Insights.Evidence(rows,marks)+"\n\n"+
            string.Join("\n",marks.Select(e=>$"- {(hide?e.Seconds.ToString("0.0")+"s":e.Time.ToString("O"))}  {EventName(e)}"));
    }
    private void PreviewFile(string kind,Record record)
    {
        if(record.Samples.Length==0){MessageBox.Show(this,"无可导出样本");return;}
        var modal=new Window{Owner=this,Title="本机预览 · "+kind,Width=760,Height=560,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var panel=new DockPanel{Margin=new Thickness(16)};
        var hide=new CheckBox{Content="隐藏日期并去掉手动标记（时间以 1970-01-01 为相对零点）",IsChecked=redact.IsChecked,Margin=new Thickness(0,0,0,10)};
        DockPanel.SetDock(hide,Dock.Top);panel.Children.Add(hide);
        var box=new TextBox{IsReadOnly=true,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto};
        string output="";
        void Render(){output=Serialize(kind,record.Samples,record.Events,record.Finding,hide.IsChecked==true);box.Text=output;}
        hide.Click+=(_,_)=>Render();
        var save=ButtonFor("保存预览内容",()=>{
            var ext=kind=="Markdown"?"md":kind.ToLowerInvariant();
            var picker=new Microsoft.Win32.SaveFileDialog{FileName="PowerTrace",DefaultExt="."+ext,Filter=$"{kind} (*.{ext})|*.{ext}"};
            if(picker.ShowDialog(modal)!=true)return;
            try{File.WriteAllText(picker.FileName,output,new System.Text.UTF8Encoding(true));modal.Close();}
            catch(Exception){MessageBox.Show(modal,"保存失败，请检查路径和权限。");}
        });
        DockPanel.SetDock(save,Dock.Bottom);panel.Children.Add(save);panel.Children.Add(box);modal.Content=panel;Render();modal.ShowDialog();
    }
}
