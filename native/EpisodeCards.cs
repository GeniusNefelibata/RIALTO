using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace Rialto
{
    public static partial class MainViews
    {
        // A single background decoder keeps a full season from flooding the WPF thread.
        static readonly System.Threading.SemaphoreSlim episodeDecoder=new System.Threading.SemaphoreSlim(1);
        static async void LoadEpisodePhoto(Border frame,string path,int width)
        {
            await episodeDecoder.WaitAsync();
            try {
                if(!frame.IsLoaded || EpisodeCatalog.Playing)return;
                var bmp=await Task.Run(delegate {
                    using(var stream=File.OpenRead(path)){
                        var b=new BitmapImage();
                        b.BeginInit(); b.CacheOption=BitmapCacheOption.OnLoad;
                        b.CreateOptions=BitmapCreateOptions.IgnoreColorProfile;
                        b.DecodePixelWidth=Math.Min(640,width);
                        b.StreamSource=stream; b.EndInit(); b.Freeze();return b;
                    }
                });
                if(frame.IsLoaded && !EpisodeCatalog.Playing)
                    frame.Background=new ImageBrush(bmp){ Stretch=Stretch.UniformToFill };
            }catch(IOException){}catch(NotSupportedException){}catch(ArgumentException){}catch(InvalidOperationException){}
            finally {episodeDecoder.Release();}
        }

        static Button StillTile(MediaItem item,MediaFile f,FileProgress p,bool last,Action<MediaItem,string> play,
                                EpisodeInfo info,string folder,bool upcoming)
        {
            bool done=EpisodeDone(p), active=!done && p!=null && p.Time>20;
            double fraction=active && p.Duration>0?Math.Min(1,p.Time/p.Duration):0;
            string number=f.Episode.HasValue?f.Episode.Value.ToString("00"):"—";
            string name=info==null?"":info.Title;
            string desc=info==null?"":info.Summary;
            int minutes=p!=null&&p.Duration>0?(int)Math.Round(p.Duration/60):info==null?0:info.Minutes;
            string runtime=minutes>0?minutes+" 分钟":"";
            var content=new StackPanel();
            var picture=new Grid{Height=150};
            var frame=new Border{Background=CinemaTheme.SurfaceBrush,CornerRadius=new CornerRadius(12)};
            picture.Children.Add(frame);
            picture.SizeChanged+=delegate{
                if(picture.ActualWidth>0)picture.Height=picture.ActualWidth*9/16;
            };
            if(info!=null && info.Width>0){
                string path=EpisodeCatalog.PhotoPath(folder,info);
                frame.Loaded+=delegate{if(!(frame.Background is ImageBrush))LoadEpisodePhoto(frame,path,info.Width);};
            }
            var shade=new Border{CornerRadius=new CornerRadius(12),Background=new LinearGradientBrush(
                Color.FromArgb(0,0,0,0),Color.FromArgb(222,4,8,13),90){StartPoint=new Point(.5,.58),EndPoint=new Point(.5,1)}};
            picture.Children.Add(shade);
            var caption=new Grid{VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(12,0,12,11)};
            caption.Children.Add(Liquid.Text("第 "+number+" 集",14,Brushes.White,FontWeights.SemiBold));
            picture.Children.Add(caption);
            if(runtime!=""){
                var time=Liquid.Text(runtime,11.5,Brushes.White,FontWeights.Medium);
                picture.Children.Add(new Border{Child=time,HorizontalAlignment=HorizontalAlignment.Right,
                    VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(10,0,10,10),
                    Padding=new Thickness(8,3,8,3),CornerRadius=new CornerRadius(8),
                    Background=new SolidColorBrush(Color.FromArgb(164,7,12,19))});
            }
            if(done||active||last){
                var tag=Liquid.Text(done?"✓  已看完":active&&fraction>0?"已看 "+Math.Min(99,(int)(fraction*100))+"%":upcoming?"接着看":"上次观看",11,
                    done?CinemaTheme.GreenBrush:CinemaTheme.AccentBrush,FontWeights.SemiBold);
                picture.Children.Add(new Border{Child=tag,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,
                    Background=new SolidColorBrush(Color.FromArgb(215,10,14,21)),Margin=new Thickness(10),Padding=new Thickness(9,4,9,4),CornerRadius=new CornerRadius(12)});
            }
            if(fraction>0){
                var bar=new Grid{Height=3,Margin=new Thickness(9,0,9,2),VerticalAlignment=VerticalAlignment.Bottom,Background=CinemaTheme.LineStrongBrush};
                bar.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(fraction,GridUnitType.Star)});
                bar.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1-fraction,GridUnitType.Star)});
                bar.Children.Add(new Border{Background=CinemaTheme.AccentBrush});
                picture.Children.Add(bar);
            }
            content.Children.Add(picture);
            var title=Liquid.Text(string.IsNullOrEmpty(name)?"第 "+number+" 集":name,14,last?CinemaTheme.AccentBrush:CinemaTheme.TextBrush,FontWeights.SemiBold);
            title.Margin=new Thickness(3,11,3,5);title.TextTrimming=TextTrimming.CharacterEllipsis;content.Children.Add(title);
            string source=(f.Provider=="115"?"115 网盘":"夸克网盘")+" · "+(f.Quality==null?"":f.Quality.Resolution)+" · "+JsonHelper.FormatBytes(f.Size);
            var summary=Liquid.Text(string.IsNullOrWhiteSpace(desc)?source:desc,12.5,CinemaTheme.MutedBrush,FontWeights.Normal);
            summary.TextWrapping=TextWrapping.Wrap;summary.TextTrimming=TextTrimming.CharacterEllipsis;
            summary.Height=40;summary.LineHeight=20;summary.Margin=new Thickness(3,0,3,6);
            content.Children.Add(summary);
            var btn=new Button{Tag=f.Fid,Content=content,HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Top,
                Background=Brushes.Transparent,Padding=new Thickness(4),Margin=new Thickness(3,2,3,7),Cursor=Cursors.Hand,
                BorderThickness=new Thickness(1),Template=CinemaTheme.RoundedButtonTemplate(16)};
            Action paint=delegate{
                bool hot=btn.IsMouseOver||btn.IsKeyboardFocusWithin;
                btn.Background=hot?CinemaTheme.SurfaceBrush:last?Liquid.Glass:Brushes.Transparent;
                title.Foreground=hot||last?CinemaTheme.Accent2Brush:CinemaTheme.TextBrush;
                btn.BorderBrush=hot?CinemaTheme.AccentBrush:last?CinemaTheme.AccentBorderBrush:Brushes.Transparent;
            };
            paint();btn.MouseEnter+=delegate{paint();};btn.MouseLeave+=delegate{paint();};btn.IsKeyboardFocusWithinChanged+=delegate{paint();};
            System.Windows.Automation.AutomationProperties.SetName(btn,"第 "+number+" 集 "+name+" "+runtime);
            System.Windows.Automation.AutomationProperties.SetHelpText(btn,summary.Text);
            btn.Click+=delegate{if(play!=null)play(item,f.Fid);};
            return btn;
        }
    }
}

