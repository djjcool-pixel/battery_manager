using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace PowerTrace;

internal sealed partial class Dashboard
{
    private readonly StackPanel todayGraph=new();
    private readonly UniformGrid dayLinks=new(){Columns=7,Rows=1};
    private readonly TextBlock reportNote=Text("",12);
    private readonly TextBlock reportStamp=Text("",12);
    private Button todayButton=null!,weekButton=null!,refreshButton=null!;
    private bool weekly;
    private readonly TextBlock reportLead=Text("",17,true);
    private (DateTime Date,string Message)? selectedReview;

    private void BuildReports(StackPanel overview)
    {
        var panel=new StackPanel();
        var bar=new DockPanel{Margin=new Thickness(0,0,0,5)};
        todayButton=ButtonFor("今日报告",()=>SelectReport(false));
        weekButton=ButtonFor("过去 7 天",()=>SelectReport(true));
        refreshButton=ButtonFor("刷新报告",()=>{
            if(!persist||history==null){ResetReport();return;}
            updated=default;
            RefreshReport();
        });
        refreshButton.Margin=new Thickness(8,0,0,8);
        DockPanel.SetDock(refreshButton,Dock.Right);
        bar.Children.Add(refreshButton);
        bar.Children.Add(todayButton);
        bar.Children.Add(weekButton);
        reportStamp.HorizontalAlignment=HorizontalAlignment.Right;
        reportStamp.Margin=new Thickness(0,8,0,6);
        bar.Children.Add(reportStamp);
        panel.Children.Add(bar);
        panel.Children.Add(reportLead);
        panel.Children.Add(todayGraph);
        report.LineHeight=23;
        panel.Children.Add(report);
        panel.Children.Add(dayLinks);
        panel.Children.Add(reportNote);
        overview.Children.Add(PanelCard(panel));
        SelectReport(false);
    }

    private void ClearReportDays()
    {
        todayGraph.Children.Clear();
        dayLinks.Children.Clear();
        dayLinks.Visibility=reportNote.Visibility=Visibility.Collapsed;
        reportStamp.Text="";
        refreshButton.IsEnabled=history!=null&&persist;
        refreshButton.Visibility=Visibility.Collapsed;
        reportLead.Visibility=Visibility.Collapsed;
        reportLead.Text="";
        report.Visibility=Visibility.Visible;
    }

    private void SelectReport(bool showWeek)
    {
        weekly=showWeek;
        todayButton.Tag=weekly?"":"primary";
        weekButton.Tag=weekly?"primary":"";
        DisplayReport();
    }

    private void DisplayReport()
    {
        ClearReportDays();
        if(habits==null)return;
        reportStamp.Text=$"{updated:HH:mm} 自动更新";
        (double Today,double Typical,int Days)? comparison=null;
        var message=weekly?habits.WeeklyReport():habits.Report(out comparison);
        if(!weekly)DrawToday(habits,comparison);
        var split=message.Split(Environment.NewLine,2,StringSplitOptions.None);
        reportLead.Text=split[0];
        reportLead.Visibility=Visibility.Visible;
        report.Text=split.Length==2?split[1]:"";
        report.Visibility=split.Length==2?Visibility.Visible:Visibility.Collapsed;
        if(!weekly)return;
        var review=habits.Review();
        var days=habits.Week();
        double longest=days.Max(d=>d.Battery);
        if(days.All(d=>d.Duration==0))return;
        dayLinks.Visibility=reportNote.Visibility=Visibility.Visible;
        reportNote.Text="柱高代表电池供电时长。"+(review!=null?"★ 标出建议回看的日期。":"")+"点击日期查看记录。"+(days.Any(d=>d.Duration==0)?"横线表示缺少连续记录。":"");
        reportNote.Margin=new Thickness(0,8,0,0);
        foreach(var day in days)
        {
            bool valid=day.Duration>0;
            bool highlight=review?.Date==day.Date;
            var item=ButtonFor("",()=>OpenReportDay(day.Date));
            item.HorizontalAlignment=HorizontalAlignment.Stretch;
            item.Padding=new Thickness(1,5,1,5);
            item.Margin=new Thickness(2,0,2,0);
            item.IsEnabled=valid;
            string label=!valid?"—":day.Battery==0?"接电":day.Battery<60?"<1 分":$"{day.Battery/60:0} 分";
            string details=valid?day.Description:"缺少连续记录";
            if(highlight)details="建议回看。"+review?.Message+details;
            item.ToolTip=details;
            AutomationProperties.SetName(item,$"{day.Date:MM月dd日} {details}");
            var content=new StackPanel();
            var top=Text(label,12,true);
            top.HorizontalAlignment=HorizontalAlignment.Center;
            var rail=new Grid{Height=70,Width=14};
            var fill=new Border{VerticalAlignment=VerticalAlignment.Bottom,CornerRadius=new CornerRadius(7),
                Height=day.Battery<=0?0:Math.Max(2,day.Battery/longest*70)};
            if(SystemParameters.HighContrast)fill.Background=SystemColors.ControlTextBrush;
            else if(highlight)fill.Background=new SolidColorBrush(Color.FromRgb(205,120,20));
            else fill.SetResourceReference(Border.BackgroundProperty,"BatteryInk");
            rail.Children.Add(fill);
            var date=Text((highlight?"★ ":"")+day.Date.ToString("MM/dd",System.Globalization.CultureInfo.InvariantCulture),12);
            date.Margin=new Thickness(0,4,0,0);
            date.HorizontalAlignment=HorizontalAlignment.Center;
            content.Children.Add(top);
            content.Children.Add(rail);
            content.Children.Add(date);
            item.Content=content;
            dayLinks.Children.Add(item);
        }
    }

    private void OpenReportDay(DateTime date)
    {
        selectedReview=habits?.Review() is {} hint&&hint.Date==date?hint:null;
        SelectPeriod("自定义");
        from.SelectedDate=to.SelectedDate=date;
        tabs.SelectedItem=historyTab;
    }
}
