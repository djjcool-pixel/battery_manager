using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace PowerTrace;

internal sealed partial class Dashboard
{
    internal const int PreviewLimit=32*1024;
    internal sealed record Excerpt(string Content,bool Partial);
    private static readonly JsonWriterOptions JsonStyle=new()
    {
        Indented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    // The preview and final file use the same immutable sample arrays and formatter.
    internal static Excerpt RenderPreview(string kind,Sample[] data,PowerEvent[] events,Finding finding,bool hide,CancellationToken token)
    {
        using var buffer=new MemoryStream();
        WriteReport(buffer,kind,data,events,finding,hide,token,true);
        int length=(int)Math.Min(buffer.Length,PreviewLimit);
        byte[] bytes=buffer.GetBuffer();
        if(length<buffer.Length)while(length>0&&(bytes[length]&0xc0)==0x80)length--;
        return new(Encoding.UTF8.GetString(bytes,0,length),buffer.Length>length);
    }

    internal static void WriteReport(Stream output,string kind,Sample[] data,PowerEvent[] events,Finding finding,
        bool hide,CancellationToken token,bool excerpt=false)
    {
        token.ThrowIfCancellationRequested();
        bool Visible(PowerEvent e)=>!hide||!e.Kind.StartsWith("用户",StringComparison.Ordinal);
        var origin=DateTimeOffset.MaxValue;
        foreach(var s in data)if(s.Time<origin)origin=s.Time;
        foreach(var e in events)if(Visible(e)&&e.Time<origin)origin=e.Time;
        DateTimeOffset Stamp(DateTimeOffset time)=>hide?DateTimeOffset.UnixEpoch+(time-origin):time;
        double Seconds(DateTimeOffset time)=>(time-origin).TotalSeconds;
        var summary=hide&&finding.Title=="历史范围"?finding with {Evidence="所选时段"}:finding;
        bool Enough()
        {
            token.ThrowIfCancellationRequested();
            return excerpt&&output.Length>PreviewLimit;
        }
        if(kind=="JSON")
        {
            using var j=new Utf8JsonWriter(output,JsonStyle);
            j.WriteStartObject();
            j.WriteBoolean("RelativeToUnixEpoch",hide);
            j.WriteStartArray("Samples");
            void NullableNumber(string name,double? n)
            {
                if(n.HasValue)j.WriteNumber(name,n.Value);else j.WriteNull(name);
            }
            void Common(DateTimeOffset t,bool? ac)
            {
                j.WriteStartObject();
                j.WriteString("Time",Stamp(t));j.WriteNumber("Seconds",Seconds(t));
                if(ac.HasValue)j.WriteBoolean("Ac",ac.Value);else j.WriteNull("Ac");
            }
            for(int i=0;i<data.Length;i++)
            {
                var s=data[i];
                Common(s.Time,s.Ac);NullableNumber("Percent",s.Percent);
                j.WriteBoolean("Charging",s.Charging);NullableNumber("NetW",s.NetW);
                NullableNumber("Cpu",s.Cpu);j.WriteBoolean("Gap",s.Gap);j.WriteEndObject();
                if((i&127)==127){j.Flush();if(Enough())return;}
            }
            j.WriteEndArray();j.WriteStartArray("Events");
            foreach(var e in events)
            {
                if(!Visible(e))continue;
                Common(e.Time,e.Ac);j.WriteString("Kind",e.Kind);j.WriteEndObject();
                if(j.BytesPending>=16384){j.Flush();if(Enough())return;}
            }
            j.WriteEndArray();j.WritePropertyName("Finding");JsonSerializer.Serialize(j,summary);
            j.WriteEndObject();
            return;
        }
        using var writer=new StreamWriter(output,new UTF8Encoding(false),8192,true);
        if(kind=="CSV")
        {
            writer.Write(hide?"relative_epoch_utc":"utc");
            writer.Write(",seconds,ac,percent,charging,battery_net_w,cpu_percent,gap\r\n");
            Span<char> line=stackalloc char[1024];
            static int Number(Span<char> target,double? value)
            {
                if(value is not double number)return 0;
                if(!number.TryFormat(target,out int n,"0.###",CultureInfo.InvariantCulture))
                    throw new InvalidDataException("数值超出格式范围");
                return n;
            }
            for(int i=0;i<data.Length;i++)
            {
                var s=data[i];
                if(!Stamp(s.Time).ToUniversalTime().TryFormat(line,out int n,"O",CultureInfo.InvariantCulture))
                    throw new InvalidDataException("无法写入采样时间");
                line[n++]=',';
                n+=Number(line[n..],Seconds(s.Time));
                line[n++]=',';
                if(s.Ac.HasValue)line[n++]=s.Ac.Value?'1':'0';
                line[n++]=',';
                n+=Number(line[n..],s.Percent);
                line[n++]=',';
                line[n++]=s.Charging?'1':'0';
                line[n++]=',';
                n+=Number(line[n..],s.NetW);
                line[n++]=',';
                n+=Number(line[n..],s.Cpu);
                line[n++]=',';
                line[n++]=s.Gap?'1':'0';
                if(i>0)writer.Write("\r\n");
                writer.Write(line[..n]);
                if((i&255)==255){writer.Flush();if(Enough())return;}
            }
            return;
        }
        if(kind!="Markdown")throw new ArgumentException("未知导出格式",nameof(kind));
        writer.Write(Markdown(new(data,events,summary)));
        writer.Write("\n\n");writer.Write(Insights.Evidence(data,events));writer.Write("\n\n");
        int count=0;
        foreach(var e in events)
        {
            if(!Visible(e))continue;
            if(count++>0)writer.Write('\n');
            string when=hide?Seconds(e.Time).ToString("0.0",CultureInfo.InvariantCulture)+"s":e.Time.ToString("O");
            writer.Write($"- {when}  {EventName(e)}");
            if((count&127)==0){writer.Flush();if(Enough())return;}
        }
    }

    internal static void SaveReport(string path,bool replace,Action<Stream> write,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string temp=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!,".PowerTrace-"+Guid.NewGuid().ToString("N")+".tmp");
        bool owned=false;
        try
        {
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536))
            {
                owned=true;
                file.Write(Encoding.UTF8.Preamble);
                write(file);
                token.ThrowIfCancellationRequested();
                file.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp,path,replace);
            owned=false;
        }
        finally
        {
            if(owned)File.Delete(temp);
        }
    }

    private void PreviewFile(string kind,Record record)
    {
        if(record.Samples.Length==0){MessageBox.Show(this,"无可导出样本");return;}
        var modal=new Window{Owner=this,Title="导出到本机 · "+kind,Width=760,Height=560,
            MinWidth=460,MinHeight=320,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var panel=new DockPanel{Margin=new Thickness(16)};
        var hide=new CheckBox{Content="隐藏日期和手动标记（从 1970 年起显示相对时间）",IsChecked=redact.IsChecked,Margin=new Thickness(0,0,0,8)};
        var state=Text("",14);
        var box=new TextBox{IsReadOnly=true,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,FontFamily=new System.Windows.Media.FontFamily("Consolas, Microsoft YaHei UI")};
        var bar=new WrapPanel{Margin=new Thickness(0,10,0,0)};
        var save=new Button{Content="保存完整文件",IsEnabled=false,IsDefault=true,Padding=new Thickness(14,6,14,6)};
        var cancel=new Button{Content="关闭",Margin=new Thickness(10,0,0,0),Padding=new Thickness(14,6,14,6)};
        bar.Children.Add(save);bar.Children.Add(cancel);
        DockPanel.SetDock(hide,Dock.Top);panel.Children.Add(hide);
        DockPanel.SetDock(state,Dock.Top);panel.Children.Add(state);
        DockPanel.SetDock(bar,Dock.Bottom);panel.Children.Add(bar);
        panel.Children.Add(box);modal.Content=panel;
        CancellationTokenSource? operation=null;
        bool saving=false,closed=false;
        async void Render()
        {
            operation?.Cancel();
            using var request=new CancellationTokenSource();
            operation=request;
            bool redactDates=hide.IsChecked==true;
            save.IsEnabled=false;box.Clear();state.Text="正在准备预览…";
            try
            {
                var result=await Task.Run(()=>RenderPreview(kind,record.Samples,record.Events,record.Finding,redactDates,request.Token));
                if(request.IsCancellationRequested||closed)return;
                box.Text=result.Content;
                string scope=kind=="Markdown"?"摘要和事件":kind=="CSV"?"采样明细":"采样、事件和结论";
                state.Text=$"{record.Samples.Length:N0} 个样本  ·  {scope}  ·  "+
                    (result.Partial?"仅预览开头，保存时包含完整内容。":"已显示完整内容。")+
                    (redactDates?"仍含用电特征。":"包含实际时间，分享前请核对。");
                save.IsEnabled=true;
            }
            catch(OperationCanceledException){}
            catch(Exception){if(!closed&&!request.IsCancellationRequested)state.Text="预览失败，请检查记录后重试。";}
            finally{if(operation==request)operation=null;}
        }
        hide.Click+=(_,_)=>Render();
        modal.Loaded+=(_,_)=>Render();
        modal.Closing+=(_,e)=>{
            operation?.Cancel();
            if(saving){e.Cancel=true;state.Text="正在取消并清理临时文件…";}
            else closed=true;
        };
        cancel.Click+=(_,_)=>modal.Close();
        save.Click+=async (_,_)=>{
            string ext=kind=="Markdown"?"md":kind.ToLowerInvariant();
            var picker=new Microsoft.Win32.SaveFileDialog{FileName="PowerTrace",DefaultExt="."+ext,
                Filter=$"{kind} (*.{ext})|*.{ext}",OverwritePrompt=false};
            if(picker.ShowDialog(modal)!=true)return;
            string path=picker.FileName;
            if(string.Equals(Path.GetFullPath(path),Path.GetFullPath(PreferencesPath),StringComparison.OrdinalIgnoreCase)||
               string.Equals(Path.GetFullPath(path),Path.GetFullPath(PlanPath),StringComparison.OrdinalIgnoreCase))
            {state.Text="这是应用偏好文件，请选择其他位置。";return;}
            if(!string.Equals(Path.GetExtension(path),"."+ext,StringComparison.OrdinalIgnoreCase))
            {state.Text=$"请使用 .{ext} 扩展名。";return;}
            bool replace=File.Exists(path);
            if(replace&&MessageBox.Show(modal,$"确认替换已有文件？\n{path}","保存报告",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            bool redactDates=hide.IsChecked==true,success=false;
            using var request=new CancellationTokenSource();
            operation=request;saving=true;
            save.IsEnabled=hide.IsEnabled=false;cancel.Content="取消保存";state.Text="正在保存完整文件…";
            try
            {
                await Task.Run(()=>SaveReport(path,replace,stream=>WriteReport(stream,kind,record.Samples,
                    record.Events,record.Finding,redactDates,request.Token),request.Token));
                success=true;
            }
            catch(OperationCanceledException){state.Text="已取消，目标文件未更改。";}
            catch(Exception ex){state.Text="保存失败，请检查空间和写入权限。"+ex.GetType().Name;}
            finally
            {
                saving=false;operation=null;cancel.Content="关闭";
                save.IsEnabled=hide.IsEnabled=true;
            }
            if(success)modal.Close();
        };
        modal.ShowDialog();
    }
}
