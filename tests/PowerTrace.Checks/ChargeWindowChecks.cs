using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PowerTrace;

internal static partial class NoticeChecks
{
    internal static bool Simulated=>Environment.GetCommandLineArgs().Contains("--charge-sim");
    internal static readonly FakeDevice Fake=new();
    internal sealed class FakeDevice():Dashboard.ChargeDevice(new("HASEE Computer","NH5x_NH7xHP","1.07.06ITHZX1"),null)
    {
        internal int Reads,Writes;
        internal volatile bool Running;
        private ChargePolicy current=new("Custom",50,60);
        internal override ChargePolicy Read(){Reads++;return current;}
        internal override ChargePolicy Apply(ChargePolicy from,ChargePolicy to,Action pending)
        {
            if(Read()!=from)throw new Exception("stale");
            pending();
            Running=true;
            try{Thread.Sleep(550);Writes++;current=to;return Read();}
            finally{Running=false;}
        }
    }
    private static void Capture(TabControl tabs,string label)
    {
        if(!Environment.GetCommandLineArgs().Contains("--capture-charge"))return;
        tabs.UpdateLayout();
        var bmp=new RenderTargetBitmap((int)tabs.ActualWidth,(int)tabs.ActualHeight,96,96,PixelFormats.Pbgra32);
        var surface=new DrawingVisual();
        using(var dc=surface.RenderOpen())
        {
            var rect=new Rect(tabs.RenderSize);
            dc.DrawRectangle(Window.GetWindow(tabs).Background,null,rect);
            dc.DrawRectangle(new VisualBrush(tabs){ViewboxUnits=BrushMappingMode.Absolute,Viewbox=rect},null,rect);
        }
        bmp.Render(surface);
        var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));
        Directory.CreateDirectory("out");
        using var file=File.Create("out/charge-"+label+".png");enc.Save(file);
    }
    private static async Task VerifySwitch(TabControl tabs,TabItem page)
    {
        Button Find(string label)=>Children<Button>(page).Single(b=>Equals(b.Content,label));
        void Click(string label)=>Find(label).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var band=Children<ChargeBand>(page).Single();
        if(!band.IsHitTestVisible)throw new Exception("Missing interactive range");
        band.Drag!(false,87);
        band.Drag!(true,68);
        Capture(tabs,"custom");
        Click("预览限充设置");
        if(!Children<TextBlock>(page).Any(x=>x.Text.Contains("70% 开始充电，90%")))throw new Exception("Drag did not update preview");
        Click("取消");
        Click("智能均衡");
        if(!Find("确认应用").IsVisible)throw new Exception("Missing consent");
        await Task.Delay(100);
        Capture(tabs,"preview");
        Click("取消");
        Click("智能均衡");Click("空闲时应用");
        if(!Find("取消等待").IsVisible)throw new Exception("Missing idle queue");
        Click("取消等待");
        if(Fake.Writes!=0||Fake.Reads!=1)throw new Exception("Preview accessed hardware");
        Click("智能均衡");Click("确认应用");
        int frames=0;
        for(int i=0;i<120&&!Find("读取充电策略").IsEnabled;i++)
        {
            await Task.Delay(25);
            if(Fake.Running)frames++;
        }
        if(frames<3||Fake.Writes!=1||Fake.Reads!=3||!Find("读取充电策略").IsEnabled)
            throw new Exception($"Unresponsive or duplicate switch {frames}/{Fake.Writes}/{Fake.Reads}");
        ((ScrollViewer)page.Content).ScrollToHome();
        await Task.Delay(100);
        Capture(tabs,"active");
        if(!Children<TextBlock>(page).Any(x=>x.Text.Contains("手动管理")&&x.Text.Contains("→ 智能均衡")))
            throw new Exception("Missing switch history");
        Click("智能均衡");
        if(Find("确认应用").IsVisible||Fake.Reads!=3)throw new Exception("Repeated mode requested work");
        Click("自定义");Click("自定义");
        Console.WriteLine($"PASS nonblocking switch: {frames} UI callbacks during 550 ms simulated driver call, cancel and duplicate do no I/O");
    }
}
