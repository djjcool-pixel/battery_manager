using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using D=System.Drawing;
using Forms=System.Windows.Forms;

namespace PowerTrace;
internal sealed partial class Dashboard
{
    private readonly TextBlock storageSize=Text("",12);
    private readonly Dictionary<string,double> delivered=new();
    private readonly Forms.ToolStripMenuItem trayState=new(){Enabled=false};
    private D.Icon? trayImage;
    private string iconKey="";
    private bool dark;
    private readonly List<(SolidColorBrush Brush,string Color)> paints=new();
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr h,int key,ref int value,int size);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);

    private static Color Palette(string color,bool night)
    {
        string hex=night?color switch {
            "F2F5F8"=>"202124","FAFAFA"=>"252629","FFFFFF"=>"303134","F4F4F4"=>"353639",
            "E7F2FC"=>"17364C","E4E4E4" or "E5E5E5" or "22000000" or "16000000"=>"4D5056",
            "09000000"=>"393A40","10000000"=>"424650","B42318"=>"FFB2A5","757575"=>"B9BDC2",
            _=>"F3F5F8"}:color;
        return (Color)ColorConverter.ConvertFromString("#"+hex);
    }
    private Brush Surface(string color,Brush fallback)
    {
        if(SystemParameters.HighContrast)return fallback;
        var brush=new SolidColorBrush(Palette(color,dark));
        paints.Add((brush,color));
        return brush;
    }
    private void ApplyAppearance()
    {
        if(SystemParameters.HighContrast)return;
        dark=prefs.Theme=="深色";
        if(prefs.Theme=="跟随系统")
        {
            try{dark=Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is 0;}
            catch(Exception){dark=false;}
        }
        foreach(var key in "51565B FAFAFA 16000000 1A1A1A 09000000 10000000 555555 191919 22000000 B42318 F4F4F4 757575 8A8A8A FFFFFF".Split(' '))
            Resources["C"+key]=new SolidColorBrush(Palette(key,dark));
        foreach(var p in paints)if(!p.Brush.IsFrozen)p.Brush.Color=Palette(p.Color,dark);
        foreach(var key in new[]{SystemColors.WindowBrushKey,SystemColors.ControlBrushKey})
            Resources[key]=new SolidColorBrush(Palette("FFFFFF",dark));
        foreach(var key in new[]{SystemColors.WindowTextBrushKey,SystemColors.ControlTextBrushKey})
            Resources[key]=new SolidColorBrush(Palette("191919",dark));
        if(!IsLoaded)return;
        var handle=new WindowInteropHelper(this).Handle;
        int night=dark?1:0;
        DwmSetWindowAttribute(handle,20,ref night,4);
        int backdrop=2;
        if(Environment.OSVersion.Version.Build>=22621&&DwmSetWindowAttribute(handle,38,ref backdrop,4)==0)
        {
            var hwnd=HwndSource.FromHwnd(handle);
            if(hwnd?.CompositionTarget!=null)hwnd.CompositionTarget.BackgroundColor=Colors.Transparent;
            Background=Brushes.Transparent;
        }
        chart.InvalidateVisual();past.InvalidateVisual();
    }

    private void SetupPrivacy(StackPanel root,StackPanel data)
    {
        var appearance=new StackPanel();
        appearance.Children.Add(Text("外观",16,true));
        root.Children.Insert(1,PanelCard(appearance));
        var picker=new ComboBox{ItemsSource=new[]{"跟随系统","浅色","深色"},SelectedItem=prefs.Theme,Width=180,HorizontalAlignment=HorizontalAlignment.Left};
        picker.SelectionChanged+=(_,_)=>{prefs=prefs with {Theme=(string)picker.SelectedItem};ApplyAppearance();SavePreferences();};
        appearance.Children.Add(picker);
        data.Children.Insert(0,storageSize);
        data.Children.Add(Text("原始记录保留天数（缩短将在下次清理时生效）",13));
        var days=new ComboBox{ItemsSource=new[]{7,14,30},SelectedItem=Retention,Width=90,HorizontalAlignment=HorizontalAlignment.Left};
        days.SelectionChanged+=(_,_)=>{prefs=prefs with{Retention=(int)days.SelectedItem};SavePreferences();};
        data.Children.Add(days);
        data.Children.Add(Text("暂停只影响后续写入。历史、组合别名和通知留在本机。清除会移除全部历史及日汇总。",13));
        var notifications=Page("通知");
        notifications.Children.Add(Text("通知中心",25,true));
        var options=Section(notifications,"本机提醒");
        void Toggle(string label,bool initial,Action<bool> set)
        {
            var box=new CheckBox{Content=label,IsChecked=initial,Margin=new Thickness(0,4,0,6)};
            box.Click+=(_,_)=>{set(box.IsChecked==true);SavePreferences();};
            options.Children.Add(box);
        }
        Toggle("全部静音",prefs.Mute,x=>prefs=prefs with{Mute=x});
        Toggle("夜间免打扰（22:00–08:00）",prefs.Quiet,x=>prefs=prefs with{Quiet=x});
        Toggle("低电量（20%）",prefs.Low,x=>prefs=prefs with{Low=x});
        Toggle("外接电源切换",prefs.Source,x=>prefs=prefs with{Source=x});
        Toggle("充电完成",prefs.Full,x=>prefs=prefs with{Full=x});
        options.Children.Add(Text("到量与异常提醒在设置中管理。相同异常 15 分钟内合并，静音期间仍可查看已启用的通知。",13));
        var log=Section(notifications,"最近通知");
        log.Children.Add(ButtonFor("查看历史事件",()=>tabs.SelectedItem=historyTab));log.Children.Add(noticeLog);
        var tab=(TabItem)tabs.Items[tabs.Items.Count-1];
        tab.IsSelected=false;
        tabs.SelectionChanged+=async (_,e)=>{
            if(e.OriginalSource!=tabs||tabs.SelectedItem!=tab||history==null)return;
            try{var rows=await store.Query(()=>history.RecentNotices());noticeLog.Text=rows.Length==0?"暂无通知":string.Join("\n",rows);}
            catch(Exception){noticeLog.Text="通知记录暂不可用";}
        };
    }
    private void Notify(string kind,string message,bool enabled,int cooldown)
    {
        if(!enabled)return;
        string key=kind=="异常"?kind+message:kind;
        var now=clock.Elapsed.TotalSeconds;
        if(delivered.TryGetValue(key,out var t)&&now-t<cooldown)return;
        delivered[key]=now;
        Write(()=>history!.Notice(kind,message));
        noticeLog.Text=string.Join("\n",($"{DateTime.Now:MM-dd HH:mm}   {kind}   {message}\n"+noticeLog.Text).Split('\n').Take(100));
        if(prefs.Mute||prefs.Quiet&&(DateTime.Now.Hour>=22||DateTime.Now.Hour<8))return;
        tray.ShowBalloonTip(4000,"PowerTrace · "+kind,message,Forms.ToolTipIcon.Info);
    }
    private void SetupTray(Forms.ContextMenuStrip menu)
    {
        menu.Items.Insert(0,trayState);
        menu.Items.Add("诊断记录",null,(_,_)=>{Restore();tabs.SelectedIndex=1;});
        menu.Items.Add("历史与异常",null,(_,_)=>{Restore();tabs.SelectedItem=historyTab;});
        menu.Items.Add("设置",null,(_,_)=>{Restore();tabs.SelectedIndex=5;});
        menu.Items.Add("暂停 / 恢复历史",null,(_,_)=>{if(logging.IsEnabled)logging.IsChecked=!logging.IsChecked;});
        menu.Opening+=(_,_)=>menu.Items[5].Enabled=logging.IsEnabled;
        tray.BalloonTipClicked+=(_,_)=>{Restore();tabs.SelectedIndex=6;};
    }
    private void UpdateTray(Sample x,bool warning)
    {
        trayState.Text=tray.Text;
        string key=$"{x.Percent}/{x.Ac}/{warning}/{x.NetW>1}/{x.NetW< -1}";
        if(key==iconKey)return;
        using var bitmap=new D.Bitmap(32,32);
        using var canvas=D.Graphics.FromImage(bitmap);
        using var pen=new D.Pen(D.Color.White,2);
        canvas.DrawRectangle(pen,2,8,25,16);
        canvas.FillRectangle(D.Brushes.White,29,12,3,8);
        var brush=warning?D.Brushes.OrangeRed:x.NetW>1?D.Brushes.MediumSpringGreen:x.NetW< -1?D.Brushes.Orange:D.Brushes.DeepSkyBlue;
        if(x.Percent is int p)canvas.FillRectangle(brush,4,10,22*p/100,13);
        if(warning||x.Percent==null)canvas.DrawString(warning?"!":"?",D.SystemFonts.DefaultFont,D.Brushes.White,10,6);
        var h=bitmap.GetHicon();
        try
        {
            var next=(D.Icon)D.Icon.FromHandle(h).Clone();
            tray.Icon=next;trayImage?.Dispose();trayImage=next;iconKey=key;
        }
        finally {DestroyIcon(h);}
    }
}
