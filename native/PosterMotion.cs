using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Input;
using System.Windows.Media.Effects;

namespace Rialto {
 public static partial class MainViews {
    static Grid PosterTools(MediaItem item,AppStore store,ResumeSummary resume,Action<MediaItem,string> play,double width){
        var veil=new Grid{Opacity=0,Background=Liquid.Fade(90,"#0003060B","#0503060B","#2403060B","#BC060911","#FC080C13")};
        var dock=new StackPanel{VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(6,0,6,11)};
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center};
        double size=width<146?28:34;
        var start=CinemaTheme.CreateIvoryButton("","play",size+4,14);
        start.Content=CinemaTheme.MakeIcon("play",16,CinemaTheme.DarkTextBrush);start.Width=start.Height;start.Padding=new Thickness(2,0,0,0);start.ToolTip=resume==null?"立即播放":"继续观看";
        System.Windows.Automation.AutomationProperties.SetName(start,(string)start.ToolTip);
        start.Click+=delegate(object s,RoutedEventArgs e){e.Handled=true;play(item,resume==null?null:resume.Fid);};
        buttons.Children.Add(start);
        dock.Children.Add(buttons);
        var facts=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,9,0,0)};
        if(item.RatingValue>0)facts.Children.Add(Liquid.Text("★ "+item.RatingValue.ToString("0.0")+"  ",12,CinemaTheme.Accent2Brush,FontWeights.SemiBold));
        string length=item.Kind=="tv"?(item.EpisodeTotal>0?item.EpisodeTotal+" 集":"剧集"):item.Meta==null?"":item.Meta.Durations.FirstOrDefault();
        var file=resume==null?SourceChoice.Primary(item,store):item.Files.Find(f=>f.Fid==resume.Fid);
        string resolution=file!=null && file.Quality!=null?file.Quality.Resolution:"";
        string detail=string.Join("  ·  ",new[]{length,resolution}.Where(x=>!string.IsNullOrWhiteSpace(x)));
        var label=Liquid.Text(detail,11.5,Brushes.White,FontWeights.Medium);label.MaxWidth=Math.Max(50,width-55);label.TextTrimming=TextTrimming.CharacterEllipsis;
        facts.Children.Add(label);dock.Children.Add(facts);
        if(resume!=null){
            var progress=Liquid.Text(resume.UpNext?"接着看 "+resume.EpLabel:(string.IsNullOrEmpty(resume.EpLabel)?"":resume.EpLabel+"  ·  ")+(resume.RemainMins>0?"剩余 "+resume.RemainMins+" 分钟":"已看 "+resume.Mins+" 分钟"),11,CinemaTheme.MutedBrush,FontWeights.Normal);
            progress.TextAlignment=TextAlignment.Center;progress.Margin=new Thickness(0,3,0,0);
            dock.Children.Add(progress);
        }
        veil.Children.Add(dock);
        return veil;
    }
    static void WirePoster(StackPanel root,Grid card,Border rim,Grid art,ScaleTransform imageZoom,TextBlock title,
        MediaItem item,AppStore db,ResumeSummary resume,Action<MediaItem,string> play){
        var original=rim.BorderBrush;var ink=title.Foreground;
        var zoom=new ScaleTransform();var lift=new TranslateTransform();
        var transforms=new TransformGroup();transforms.Children.Add(zoom);transforms.Children.Add(lift);
        card.RenderTransform=transforms;card.RenderTransformOrigin=new Point(.5,.5);
        var shadow=(DropShadowEffect)((Border)card.Children[0]).Effect;
        Grid tools=null;
        DispatcherTimer delay=null;
        bool active=false;
        Action reveal=delegate{
            delay.Stop();
            if(!active||!root.IsLoaded)return;
            var mw=Window.GetWindow(root) as MainWindow;
            if(mw!=null)mw.TriggerUrlPrewarmAsync(item,resume==null?null:resume.Fid);
            if(tools==null){
                tools=PosterTools(item,db,resume,play,root.Width);
                art.Children.Add(tools);
            }
            tools.Visibility=Visibility.Visible;
            tools.IsHitTestVisible=true;
            tools.BeginAnimation(UIElement.OpacityProperty,Liquid.To(1,155));
            Liquid.Arrive((FrameworkElement)tools.Children[0],0,4);
        };
        Action<bool> move=enter=>{
            double scale=enter&&Liquid.Motion?1.016:1;
            zoom.BeginAnimation(ScaleTransform.ScaleXProperty,Liquid.To(scale,180));
            zoom.BeginAnimation(ScaleTransform.ScaleYProperty,Liquid.To(scale,180));
            lift.BeginAnimation(TranslateTransform.YProperty,Liquid.To(enter&&Liquid.Motion?-3:0,180));
            imageZoom.BeginAnimation(ScaleTransform.ScaleXProperty,Liquid.To(scale,245));
            imageZoom.BeginAnimation(ScaleTransform.ScaleYProperty,Liquid.To(scale,245));
        };
        Action clear=delegate{
            active=false;if(delay!=null)delay.Stop();
            rim.BorderBrush=original;title.Foreground=ink;
            shadow.Color=Colors.Black;shadow.Opacity=.45;shadow.BlurRadius=10;
            if(tools!=null && tools.IsHitTestVisible){
                tools.IsHitTestVisible=false;
                var fade=Liquid.To(0,105);
                fade.Completed+=delegate{if(!tools.IsHitTestVisible)tools.Visibility=Visibility.Collapsed;};
                tools.BeginAnimation(UIElement.OpacityProperty,fade);
            }
            move(false);
        };
        root.MouseEnter+=delegate{
            active=true;
            move(true);
            title.Foreground=CinemaTheme.Accent2Brush;
            rim.BorderBrush=CinemaTheme.AccentBorderBrush;
            if(Liquid.Effects){
                shadow.Color=CinemaTheme.AccentColor;
                shadow.Opacity=.30;
                shadow.BlurRadius=15;
            }
            if(play==null)return;
            Wordmarks.WarmPeople(db,item,root);
            if(delay==null){
                delay=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(265)};
                delay.Tick+=delegate{reveal();};
            }
            delay.Start();
        };
        root.MouseLeave+=delegate{if(active)clear();};
        root.Unloaded+=delegate{if(active)clear();};
    }
 }
}
