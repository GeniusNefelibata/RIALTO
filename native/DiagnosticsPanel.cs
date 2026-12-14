using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Rialto
{
    public partial class PlayerOverlayWindow
    {
        private static long NowMs()
        {
            return (long)(System.Diagnostics.Stopwatch.GetTimestamp() * (1000.0/System.Diagnostics.Stopwatch.Frequency));
        }

        private PlaybackMetrics metrics = new PlaybackMetrics(NowMs());
        private TextBlock diagState, diagStartup, diagBuffers, diagTime, diagDetails;
        private string exportSnapshot="";
        private bool captureSummary, switchPending;
        private ScrollViewer diagScroll;

        private static TextBlock MetricCell(Grid row,int column,string caption)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var cell=new StackPanel { Margin=new Thickness(10,9,3,9) };
            var value=Liquid.Text("—",17,Brushes.White,FontWeights.SemiBold);
            cell.Children.Add(value);
            cell.Children.Add(Liquid.Text(caption,11.5,Brushes.LightSteelBlue,FontWeights.Normal));
            Grid.SetColumn(cell,column);
            row.Children.Add(cell);
            return value;
        }

        private void BuildDiagnostics(Border surface,StackPanel header)
        {
            var layout=new DockPanel();
            DockPanel.SetDock(header,Dock.Top);
            layout.Children.Add(header);
            var footer=new DockPanel { Margin=new Thickness(0,10,0,0) };
            var save=CinemaTheme.CreateGlassButton("导出脱敏摘要",null,32,12);
            save.ToolTip="仅保存本次汇总数据，不含片名、账号、路径或播放地址";
            save.Click+=async delegate { await ExportMetrics(); };
            DockPanel.SetDock(save,Dock.Right);
            footer.Children.Add(save);
            footer.Children.Add(Liquid.Text("本机统计  ·  每集重置",11.5,Brushes.LightSteelBlue,FontWeights.Normal));
            DockPanel.SetDock(footer,Dock.Bottom);
            layout.Children.Add(footer);

            var content=new StackPanel();
            var row=new Grid();
            diagStartup=MetricCell(row,0,"起播耗时");
            diagBuffers=MetricCell(row,1,"顺播缓冲");
            diagTime=MetricCell(row,2,"累计缓冲");
            content.Children.Add(new Border { Background=Liquid.Fade(45,"#613E546E","#31252E40"),
                CornerRadius=new CornerRadius(12), Child=row, Margin=new Thickness(0,0,5,8) });
            diagDetails=new TextBlock { FontSize=12.5,LineHeight=21,Foreground=CinemaTheme.TextBrush,
                TextWrapping=TextWrapping.Wrap,Margin=new Thickness(2,0,7,8),
                ToolTip="按约 220 毫秒采样。缓存按缓存末端与播放位置差值估算，片尾最后两秒不计入最低值。连续 600 毫秒未推进且播放器未报告缓冲时，单列为进度停滞。暂停、拖动和跳转不计入顺播缓冲。" };
            content.Children.Add(diagDetails);
            content.Children.Add(new Border { Height=1,Background=CinemaTheme.LineBrush,Margin=new Thickness(0,0,0,8) });
            content.Children.Add(_statsBodyText);
            diagScroll=new ScrollViewer { Content=content, VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled };
            Liquid.ScrollStyle(diagScroll);
            layout.Children.Add(diagScroll);
            surface.Child=layout;
        }

        private void ResetMetrics()
        {
            switchPending=false;
            metrics=new PlaybackMetrics(NowMs()-StartupMs());
            exportSnapshot="";
            if(_statsVisible)
            {
                diagScroll.ScrollToTop();
                _statsBodyText.Text="正在读取媒体流参数…";
                UpdateMetrics();
            }
        }

        private void UpdateMetrics()
        {
            diagState.Text=metrics.Status;
            diagStartup.Text=PlaybackMetrics.Seconds(metrics.Startup);
            diagBuffers.Text=metrics.Buffers+" 次";
            diagTime.Text=PlaybackMetrics.Seconds(metrics.BufferMs);
            diagDetails.Text="顺播最低缓存  "+metrics.Low+"     最长缓冲  "+PlaybackMetrics.Seconds(metrics.Longest)+
                "\n进度停滞  "+metrics.Stalls+" 次   ·   "+PlaybackMetrics.Seconds(metrics.StallMs)+
                "\n跳转等待  "+metrics.Seeks+" 次   ·   共 "+PlaybackMetrics.Seconds(metrics.SeekMs)+
                "   ·   最近 "+PlaybackMetrics.Seconds(metrics.LastSeek);
        }

        private static string DropLabel(long count) { return count<0?"—":count.ToString(); }

        // Allow-list numerical values only. Do not reuse the display text, raw logs or source metadata.
        private string DiagnosticText(long w,long h,double fps,bool hardware,long display,long decode,double cache,double bytes)
        {
            return "RIALTO    播放诊断\r\n"+metrics.Summary()+
                "\r\n当前画面  "+w+"×"+h+"    "+fps.ToString("0.##")+" fps    "+(hardware?"硬件解码":"软件解码")+
                "\r\n当前流丢帧  显示 "+DropLabel(display)+"    解码 "+DropLabel(decode)+
                "\r\n当前缓存  "+(cache<0?"—":cache.ToString("0.0")+" 秒")+"    读取速度  "+FormatBytes((long)Math.Max(0,bytes))+"/s"+
                "\r\n\r\n约 220 毫秒采样一次。起播从点击至首次检测到播放推进。顺播缓冲仅统计播放器报告的缓冲。"+
                "\r\n非缓冲时进度连续停滞至少 600 毫秒另计。暂停、拖动、切换画质与跳转等待不计入顺播缓冲。";
        }

        private string CaptureMetrics()
        {
            if (_isLoadingMedia || !_mpv.IsReady) return "";
            captureSummary=true;
            try { RefreshStatsCard(); return exportSnapshot; }
            finally { captureSummary=false; }
        }

        private async Task ExportMetrics()
        {
            string snapshot=CaptureMetrics();
            if (snapshot=="") { ShowToast("等待播放数据后再导出"); return; }
            var dialog=new SaveFileDialog { Title="保存播放诊断摘要", Filter="文本文件|*.txt",
                DefaultExt=".txt", FileName="RIALTO-Playback-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".txt" };
            try
            {
                if (dialog.ShowDialog(this)!=true) return;
                string path=dialog.FileName;
                await Task.Run(()=>File.WriteAllText(path,snapshot,System.Text.Encoding.UTF8));
                ShowToast("已保存脱敏摘要");
            }
            catch(Exception){ShowToast("未能保存摘要，请检查目录权限和可用空间");}
        }
    }
}
