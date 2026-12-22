using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Automation;

namespace PowerTrace;

internal sealed partial class Dashboard
{
    private void DrawToday(Habits data,(double Today,double Typical,int Days)? comparison)
    {
        if(comparison is {} pair)
        {
            double max=Math.Max(pair.Today,pair.Typical);
            void Row(string title,double watts,bool current)
            {
                var row=new DockPanel();
                var name=Text(title,13);name.Width=84;row.Children.Add(name);
                var value=Text($"{watts:0.0} W",13,true);value.Width=76;value.TextAlignment=TextAlignment.Right;
                DockPanel.SetDock(value,Dock.Right);row.Children.Add(value);
                var grid=new Grid{Height=10,Margin=new Thickness(0,0,0,8)};
                grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(watts,GridUnitType.Star)});
                grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(max-watts,GridUnitType.Star)});
                var bar=Bar(current);
                if(!SystemParameters.HighContrast)
                {
                    bar.SetResourceReference(Border.BackgroundProperty,current?"IconInk":"C51565B");
                    if(!current)bar.Opacity=.62;
                }
                grid.Children.Add(bar);
                row.Children.Add(grid);todayGraph.Children.Add(row);
            }
            Row("今天",pair.Today,true);Row($"过去 {pair.Days} 天",pair.Typical,false);
        }
        var hours=data.Timeline;
        var from=hours.FirstOrDefault(h=>h.First.HasValue).First;
        var to=hours.LastOrDefault(h=>h.Last.HasValue).Last;
        var legend=PowerLegend();
        legend.Children.Add(Text("每小时记录时长"+(from.HasValue&&to.HasValue?$"    ·    电量 {from}% → {to}%":""),13));
        todayGraph.Children.Add(legend);
        var plot=new Grid{Margin=new Thickness(0,6,0,6)};
        foreach(var align in new[]{VerticalAlignment.Top,VerticalAlignment.Center,VerticalAlignment.Bottom})
        {
            var offset=align==VerticalAlignment.Top?-8:align==VerticalAlignment.Bottom?8:0;
            var scaleText=Text(align==VerticalAlignment.Top?"60 分":align==VerticalAlignment.Center?"30 分":"0",12);
            scaleText.Margin=new Thickness(0,0,0,0);scaleText.Opacity=.78;
            scaleText.VerticalAlignment=align;
            scaleText.RenderTransform=new TranslateTransform(0,offset);
            var axis=new Grid{Height=96,VerticalAlignment=VerticalAlignment.Top};
            axis.Children.Add(scaleText);
            axis.Children.Add(new Border{Height=1,VerticalAlignment=align,Background=Foreground,Opacity=.15,Margin=new Thickness(46,0,0,0)});
            plot.Children.Add(axis);
        }
        var chart=HourGrid(hours,DateTime.Now.Hour);
        chart.Margin=new Thickness(46,0,0,0);
        plot.Children.Add(chart);todayGraph.Children.Add(plot);
    }

    private static WrapPanel PowerLegend()
    {
        var legend=new WrapPanel();
        void Key(bool ac,string title)
        {
            var square=Bar(ac);square.Width=square.Height=10;square.Margin=new Thickness(0,0,5,8);
            legend.Children.Add(square);legend.Children.Add(Text(title+"    ",13));
        }
        Key(true,"接电");Key(false,"用电池");
        return legend;
    }

    private static Border Bar(bool ac)
    {
        var bar=new Border{CornerRadius=new CornerRadius(6)};
        if(SystemParameters.HighContrast)bar.Background=ac?SystemColors.ControlTextBrush:SystemColors.HighlightBrush;
        else bar.SetResourceReference(Border.BackgroundProperty,ac?"AcInk":"BatteryInk");
        return bar;
    }

    internal static UniformGrid HourGrid(Habits.HourUsage[] hours,int current)
    {
        var chart=new UniformGrid{Rows=1,Columns=24};
        for(int i=0;i<24;i++)
        {
            var h=hours[i];
            var cell=new StackPanel{Background=Brushes.Transparent};
            var stack=new StackPanel{VerticalAlignment=VerticalAlignment.Bottom};
            var rail=new Grid{Height=96,MaxWidth=16,Margin=new Thickness(2,0,2,0)};
            if(!SystemParameters.HighContrast)
            {
                var track=new Border{CornerRadius=new CornerRadius(8),Opacity=i>current ? .035 : .075};
                track.SetResourceReference(Border.BackgroundProperty,"C191919");
                rail.Children.Add(track);
            }
            double scale=96/Math.Max(3600,h.Plugged+h.Battery);
            void Segment(bool ac,double seconds)
            {
                if(seconds<=0)return;
                var fill=Bar(ac);fill.Height=seconds*scale;stack.Children.Add(fill);
            }
            Segment(false,h.Battery);Segment(true,h.Plugged);
            rail.Children.Add(stack);cell.Children.Add(rail);
            var label=Text($"{i:00}",11,i==current);
            label.TextWrapping=TextWrapping.NoWrap;
            label.Margin=new Thickness(0,6,0,0);
            label.HorizontalAlignment=HorizontalAlignment.Center;
            if(!SystemParameters.HighContrast)
            {
                if(i==current)label.SetResourceReference(ForegroundProperty,"IconInk");
                else if(i>current)label.Opacity=.68;
            }
            cell.Children.Add(label);
            string info=$"{i:00} 时  "+(h.Plugged+h.Battery==0?(i>current?"尚未到达":i==current?"正在记录":"没有记录"):
                $"接电 {Habits.Daily.Time(h.Plugged)}，用电池 {Habits.Daily.Time(h.Battery)}");
            cell.ToolTip=info;AutomationProperties.SetName(cell,info);chart.Children.Add(cell);
        }
        return chart;
    }
}
