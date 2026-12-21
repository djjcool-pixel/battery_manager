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
            "F2F5F8"=>"1C2021","FAFAFA"=>"222627","FFFFFF"=>"292D2E","F4F4F4"=>"343839",
            "E7F2FC"=>"17364C","E4E4E4" or "E5E5E5" or "16000000"=>"222627","22000000"=>"424748",
            "09000000"=>"343A3B","10000000"=>"303839","B42318"=>"FFB2A5","757575"=>"B9BDC2",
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
        Resources["ActionInk"]=dark?Brushes.Black:Brushes.White;
        Resources["IconInk"]=new SolidColorBrush(dark?Color.FromRgb(142,211,230):Color.FromRgb(0,98,142));
        Resources["AcInk"]=new SolidColorBrush(dark?Color.FromRgb(36,174,182):Color.FromRgb(3,123,138));
        Resources["BatteryInk"]=new SolidColorBrush(dark?Color.FromRgb(169,158,249):Color.FromRgb(104,83,186));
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
            // Some composition hosts return black despite accepting the backdrop.
            var tint=Palette("F2F5F8",dark);
            tint.A=235;
            Background=new SolidColorBrush(tint);
        }
        chart.InvalidateVisual();past.InvalidateVisual();
    }

    private void ApplyRenderingMode()
    {
        RenderOptions.ProcessRenderMode=prefs.HardwareRendering?RenderMode.Default:RenderMode.SoftwareOnly;
    }
    private void SetupPrivacy(StackPanel root,StackPanel data)
    {
        void Choice(StackPanel parent,string label,ComboBox box)
        {
            System.Windows.Automation.AutomationProperties.SetName(box,label);
            var row=new DockPanel{Margin=new Thickness(4,3,4,6)};
            DockPanel.SetDock(box,Dock.Right);
            row.Children.Add(box);
            var title=Text(label,15);title.VerticalAlignment=VerticalAlignment.Center;title.Margin=new Thickness(0,0,6,0);
            row.Children.Add(title);parent.Children.Add(row);
        }
        var appearance=new StackPanel();
        appearance.Children.Add(Text("外观",16,true));
        root.Children.Insert(1,PanelCard(appearance));
        var picker=new ComboBox{ItemsSource=new[]{"跟随系统","浅色","深色"},SelectedItem=prefs.Theme,Width=180,HorizontalAlignment=HorizontalAlignment.Left};
        picker.SelectionChanged+=(_,_)=>{prefs=prefs with {Theme=(string)picker.SelectedItem};ApplyAppearance();SavePreferences();};
        Choice(appearance,"应用主题",picker);
        var hardware=new CheckBox{Content="允许图形硬件加速",IsChecked=prefs.HardwareRendering,Margin=new Thickness(0,0,0,4)};
        hardware.Click+=(_,_)=>{
            prefs=prefs with{HardwareRendering=hardware.IsChecked==true};
            ApplyRenderingMode();SavePreferences();
        };
        appearance.Children.Add(hardware);
        appearance.Children.Add(Text("如果滚动或查看曲线时卡顿，可尝试开启硬件加速。仅影响本应用。",13));
        var days=new ComboBox{ItemsSource=new[]{7,14,30},SelectedItem=Retention,Width=90,HorizontalAlignment=HorizontalAlignment.Left};
        days.SelectionChanged+=(_,_)=>{prefs=prefs with{Retention=(int)days.SelectedItem};SavePreferences();};
        Choice(data,"保留天数",days);
        data.Children.Add(Text("缩短期限后，较早的记录将在下次清理时删除。健康与每日汇总保留 180 天。",13));
        var notifications=Page("通知");
        notifications.Children.Add(Text("通知中心",25,true));
        var options=MoreInfo(notifications,"提醒类型与免打扰");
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
        options.Children.Add(ButtonFor("设置到量和异常提醒",()=>tabs.SelectedIndex=4));
        options.Children.Add(Text("静音和夜间免打扰只关闭弹窗。已启用的提醒仍在这里显示。",13));
        BuildNoticeFeed(notifications);
    }
    private void SetupTray(Forms.ContextMenuStrip menu)
    {
        menu.Items.Insert(0,trayState);
        menu.Items.Add("历史与异常",null,(_,_)=>{Restore();tabs.SelectedItem=historyTab;});
        menu.Items.Add("充电管理",null,(_,_)=>{Restore();tabs.SelectedIndex=3;});
        menu.Items.Add("设置",null,(_,_)=>{Restore();tabs.SelectedIndex=4;});
        var toggle=menu.Items.Add("暂停保存历史",null,(_,_)=>{if(logging.IsEnabled)logging.IsChecked=!logging.IsChecked;});
        menu.Opening+=(_,_)=>{toggle.Enabled=logging.IsEnabled;toggle.Text=persist?"暂停保存历史":"恢复保存历史";};
        menu.Items.Add("今日用电报告",null,(_,_)=>{Restore();tabs.SelectedIndex=0;SelectReport(false);RefreshReport();});
        tray.BalloonTipClicked+=(_,_)=>{Restore();tabs.SelectedIndex=5;};
    }
    private void UpdateTray(Sample x,bool warning)
    {
        if(trayState.Text!=tray.Text)trayState.Text=tray.Text;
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
