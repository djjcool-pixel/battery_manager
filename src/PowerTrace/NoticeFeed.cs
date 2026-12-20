using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Forms=System.Windows.Forms;

namespace PowerTrace;

internal sealed record NoticeItem(DateTimeOffset At,string Kind,string Message)
{
    internal string Key=>Kind=="异常"?Kind+" · "+Message:Kind;
    internal int Cooldown=>Kind switch{"异常"=>900,"低电量" or "充电完成"=>600,"电源切换"=>5,_=>60};
    internal string Hint=>Kind switch
    {
        "低电量"=>"建议保存工作，方便时接上电源。",
        "到量提醒"=>"提醒不会停止充电。",
        "电源切换"=>"显示最近一次切换后的供电状态。",
        "异常" when Message.Contains("切换")=>"如果没有主动拔插，可检查电源线和接口。",
        "异常" when Message.Contains("跳变")||Message.Contains("恢复后")=>"对照前后读数，睡眠间隔和电池校准也可能影响电量。",
        "异常"=>"可回看当时的负载与电量，单次读数无法判定充电器故障。",
        _=>""
    };
}

internal sealed record NoticeGroup(NoticeItem Latest,int Count);

internal sealed class NoticePolicy
{
    private readonly Dictionary<string,double> delivered=new();
    internal bool Popup(NoticeItem item,double now,bool mute,bool quiet)
    {
        int hour=item.At.LocalDateTime.Hour;
        if(mute||quiet&&(hour>=22||hour<8))return false;
        if(delivered.TryGetValue(item.Key,out var last)&&now-last<item.Cooldown)return false;
        delivered[item.Key]=now;
        return true;
    }

    // Aggregate per issue, even when unrelated notices are interleaved.
    internal static NoticeGroup[] Group(IEnumerable<NoticeItem> items)
    {
        var result=new List<NoticeGroup>();
        var last=new Dictionary<string,int>();
        foreach(var item in items.OrderBy(x=>x.At))
        {
            if(last.TryGetValue(item.Key,out var index))
            {
                var prior=result[index];
                if(item.At.LocalDateTime.Date==prior.Latest.At.LocalDateTime.Date&&
                   (item.At-prior.Latest.At).TotalSeconds<item.Cooldown)
                {
                    result[index]=new(item,prior.Count+1);
                    continue;
                }
            }
            last[item.Key]=result.Count;
            result.Add(new(item,1));
        }
        return result.OrderByDescending(x=>x.Latest.At).ToArray();
    }

    internal static bool Full(Sample? previous,Sample current,bool enabled)=>
        enabled&&previous?.Percent<100&&current.Percent==100&&current.Ac==true&&current.NetW is not < -1;

    internal static NoticeItem? Charge(Sample? previous,Sample current,bool fullEnabled,bool reached)
    {
        if(Full(previous,current,fullEnabled))return new(current.Time,"充电完成","电量到达 100%");
        return reached?new(current.Time,"到量提醒",$"电量已达 {current.Percent}%，仅提醒，不停充。"):null;
    }

    internal static IEnumerable<string> Issues(Sample? previous,Sample current,string title)
    {
        if(title is "接电时持续净放电" or "观察到反复切换电源" or "接电时电量下降")yield return title;
        if(current.Charging&&current.NetW< -1)yield return "充电标志与净放电读数冲突";
        if(previous!=null&&previous.Percent-current.Percent>=4)
            yield return current.Gap||current.Seconds-previous.Seconds>40?
                "恢复后电量下降，请查看间隔":"电量跳变，可能涉及容量校正";
    }
}

internal sealed partial class Dashboard
{
    private readonly StackPanel noticeRows=new();
    private readonly TextBlock noticeSummary=Text("",15,true);
    private readonly List<NoticeItem> sessionNotices=new();
    private NoticeItem[] savedNotices=Array.Empty<NoticeItem>();
    private readonly HashSet<string> activeIssues=new();
    private NoticePolicy noticePolicy=new();
    private int noticeRevision,noticeLimit=5;
    private bool noticeReadFailed;

    private void BuildNoticeFeed(StackPanel root)
    {
        root.Children.Add(noticeSummary);
        root.Children.Add(noticeRows);
        noticeRows.IsVisibleChanged+=(_,_)=>{
            if(noticeRows.IsVisible){noticeLimit=5;ReadNotices();}
        };
    }

    private void ClearNotices()
    {
        noticeRevision++;noticePolicy=new();activeIssues.Clear();
        savedNotices=Array.Empty<NoticeItem>();sessionNotices.Clear();
        noticeRows.Children.Clear();noticeSummary.Text="";noticeReadFailed=false;
    }

    private async void ReadNotices()
    {
        int ticket=++noticeRevision;
        var db=history;
        if(db!=null)
        {
            try
            {
                var rows=await store.Query(db.RecentNotices);
                if(ticket!=noticeRevision||exiting)return;
                savedNotices=rows;noticeReadFailed=false;
            }
            catch(Exception){if(ticket!=noticeRevision||exiting)return;noticeReadFailed=true;}
        }
        RenderNotices();
    }

    private void RenderNotices()
    {
        if(!ForegroundMode||!noticeRows.IsVisible)return;
        var items=sessionNotices.Where(x=>x.At>=DateTimeOffset.UtcNow.AddDays(-Retention)).Concat(savedNotices).Distinct().OrderByDescending(x=>x.At).Take(100).ToArray();
        var rows=NoticePolicy.Group(items);
        noticeRows.Children.Clear();
        noticeSummary.Text=items.Length==0?"暂无提醒":$"最近 {items.Length} 条提醒  ·  合并为 {rows.Length} 组";
        if(noticeReadFailed||history==null)noticeRows.Children.Add(Text("本地通知记录暂不可用，以下仅供参考。",14));
        else if(!persist)noticeRows.Children.Add(Text("历史保存已暂停，新提醒仅在本次运行中可见。",14));
        if(items.Length==0)noticeRows.Children.Add(Text("供电分析会自动运行。可在上方选择需要弹窗提醒的情况。",14));
        foreach(var group in rows.Take(noticeLimit))
        {
            var item=group.Latest;
            var at=item.At.LocalDateTime;
            string when=at.Date==DateTime.Today?$"今天 {at:HH:mm}":$"{at:MM-dd HH:mm}";
            var body=new StackPanel();
            var header=new DockPanel();
            var stamp=Text(when,13);DockPanel.SetDock(stamp,Dock.Right);header.Children.Add(stamp);
            string title=item.Kind=="异常"?item.Message switch
            {
                "接电时持续净放电"=>"接电后电池仍持续放电",
                "观察到反复切换电源"=>"电源连接反复中断",
                _=>item.Message
            }:item.Kind;
            header.Children.Add(Text(title+(group.Count>1?$"  ·  {group.Count} 次":""),15,true));
            body.Children.Add(header);
            if(item.Kind!="异常")body.Children.Add(Text(item.Message,15));
            if(item.Hint.Length>0)body.Children.Add(Text(item.Hint,13));
            if(history!=null&&savedNotices.Contains(item)&&item.Kind is "异常" or "电源切换")
                body.Children.Add(ButtonFor("查看当时曲线",()=>{
                    pendingNotice=item;
                    OpenReportDay(at.Date);
                }));
            noticeRows.Children.Add(PanelCard(body,12));
        }
        if(rows.Length>noticeLimit)noticeRows.Children.Add(ButtonFor("显示更多",()=>{noticeLimit+=10;RenderNotices();}));
    }

    private void Notify(string kind,string message,bool enabled)
    {
        if(!enabled||clearing)return;
        Deliver(new NoticeItem(DateTimeOffset.UtcNow,kind,message));
    }
    private void Deliver(NoticeItem item)
    {
        if(clearing)return;
        sessionNotices.Insert(0,item);
        if(sessionNotices.Count>100)sessionNotices.RemoveAt(100);
        Write(()=>history!.Notice(item));
        if(ForegroundMode&&noticeRows.IsVisible)
        {
            RenderNotices();
            if(persist&&history!=null)ReadNotices();
        }
        if(noticePolicy.Popup(item,clock.Elapsed.TotalSeconds,prefs.Mute,prefs.Quiet))
            tray.ShowBalloonTip(4000,"PowerTrace · "+item.Kind,item.Message,Forms.ToolTipIcon.Info);
    }
}
