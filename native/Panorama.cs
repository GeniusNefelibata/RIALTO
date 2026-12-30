using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Rialto
{
    internal sealed class Panorama : Grid
    {
        // Header-only inspection, bounded by the candidate list. Prefer images
        // that can fill a widescreen window without conspicuous upscaling.
        internal static int Clarity(string path)
        {
            if(string.IsNullOrEmpty(path))return 0;
            try{
                using(var file=System.IO.File.OpenRead(path)){
                    var frame=BitmapFrame.Create(file,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
                    double ratio=frame.PixelWidth/(double)Math.Max(1,frame.PixelHeight);
                    if(ratio<1.28 || ratio>2.65)return 1;
                    if(frame.PixelWidth<1000 || frame.PixelHeight<540)return 2;
                    if(frame.PixelWidth>=3840&&frame.PixelHeight>=2160)return 5;
                    return frame.PixelWidth>=1500 && ratio>1.45?4:3;
                }
            }catch{return 0;}
        }
        public static List<MediaItem> SelectSlides(List<MediaItem> all,AppStore db)
        {
            var pool4k=all.Where(i=>!StudioArt.Hidden(db,i)&&Clarity(StudioArt.Still(db,i,null))==5).OrderByDescending(i=>i.RatingValue).ToList();
            var poolHd=all.Where(i=>!StudioArt.Hidden(db,i)&&Clarity(StudioArt.Still(db,i,null))==4).OrderByDescending(i=>i.RatingValue).ToList();
            var picks=new List<MediaItem>();
            Action<IEnumerable<MediaItem>,int> take=(source,n)=>{if(n>0)picks.AddRange(source.Where(i=>!picks.Contains(i)).Take(n).ToList());};
            var day=DateTime.Today.ToString("yyyyMMdd");
            var shuffle4k=pool4k.OrderBy(i=>AppStore.Sha1Short(day+"|"+i.Id,16)).ToList();
            take(pool4k.OrderByDescending(i=>i.AddedAt),2);take(pool4k.Where(i=>i.Kind=="movie"),2);
            take(shuffle4k.Where(i=>i.Kind=="tv"),1);take(shuffle4k,6-picks.Count);
            if(picks.Count<6 && poolHd.Count>0){
                var shuffleHd=poolHd.OrderBy(i=>AppStore.Sha1Short(day+"|"+i.Id,16)).ToList();
                take(poolHd.OrderByDescending(i=>i.AddedAt),Math.Min(2,6-picks.Count));
                take(shuffleHd,6-picks.Count);
            }
            return picks;
        }
        readonly List<MediaItem> items;
        readonly AppStore store;
        readonly MetadataService meta;
        readonly Action<MediaItem> open;
        readonly Action<MediaItem,string> play;
        readonly Grid artwork=new Grid{ClipToBounds=true};
        readonly Grid info=new Grid{MaxWidth=1480,Margin=new Thickness(58,0,58,0)};
        readonly StackPanel rail=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        readonly Grid lower=new Grid{MaxWidth=1480,Margin=new Thickness(58,0,58,64),VerticalAlignment=VerticalAlignment.Bottom};
        readonly DispatcherTimer clock=new DispatcherTimer{Interval=TimeSpan.FromSeconds(12)};
        readonly TextBlock number=Liquid.Text("",15,CinemaTheme.TextBrush,FontWeights.SemiBold);
        readonly TextBlock total=Liquid.Text("",13,CinemaTheme.MutedBrush,FontWeights.Normal);
        readonly ScaleTransform progress=new ScaleTransform(1,1);
        readonly Button back=CinemaTheme.CreateIconButton("back",34,16);
        readonly Button next=CinemaTheme.CreateIconButton("chevronRight",34,16);
        ScrollViewer scroll;
        BitmapSource frost;
        System.Windows.Controls.Primitives.Popup menu;
        StackPanel copy;
        internal FrameworkElement Caption { get {return copy;} }
        internal FrameworkElement Artwork { get {return artwork;} }
        TextBlock name,english;
        double maxTitle;
        int index;
        public Panorama(List<MediaItem> list,AppStore db,MetadataService service,Action<MediaItem> show,Action<MediaItem,string> start)
        {
            Height=535;ClipToBounds=true;Background=CinemaTheme.BgBrush;
            items=list;store=db;meta=service;open=show;play=start;
            Children.Add(artwork);Children.Add(info);Children.Add(lower);
            back.ToolTip="上一部";next.ToolTip="下一部";
            back.Click+=delegate{Move(-1);};next.Click+=delegate{Move(1);};
            var line=new Grid{Width=104,Height=3,Background=new SolidColorBrush(Color.FromArgb(52,255,255,255)),Margin=new Thickness(12,0,12,0)};
            line.Children.Add(new Border{Background=Liquid.Gold,RenderTransform=progress,CornerRadius=new CornerRadius(1)});
            rail.Children.Add(number);rail.Children.Add(line);rail.Children.Add(total);
            var prevGlass=Liquid.Capsule(back);prevGlass.Margin=new Thickness(20,0,9,0);
            var nextGlass=Liquid.Capsule(next);
            prevGlass.Background=nextGlass.Background=Liquid.Veil;
            Liquid.Shine(prevGlass);Liquid.Shine(nextGlass);
            rail.Children.Add(prevGlass);rail.Children.Add(nextGlass);
            lower.Children.Add(rail);
            clock.Tick+=delegate{
                if(IsVisible && !IsMouseOver && !IsKeyboardFocusWithin && (menu==null || !menu.IsOpen) &&
                    (scroll==null || scroll.VerticalOffset<60))Move(1);
            };
            Loaded+=delegate{
                UhdArt.Ready+=OnUhdReady;
                for(DependencyObject p=this;p!=null;p=VisualTreeHelper.GetParent(p)){
                    scroll=p as ScrollViewer;if(scroll!=null)break;
                }
                if(scroll!=null){scroll.SizeChanged+=Resize;Resize(null,null);}
                // A retained shelf may have missed a download while the detail page was open.
                if(items.Count>0){
                    var active=items[index];
                    if(displayedPath!=StudioArt.Still(store,active,store.ResolveBackdropLocalPath(active)))ShowSlide(false);
                }
                if(previouslyLoaded)OnUhdReady("");
                previouslyLoaded=true;
                
                SendFrost();if(items.Count>1 && Liquid.Motion)clock.Start();
            };
            Unloaded+=delegate{UhdArt.Ready-=OnUhdReady;clock.Stop();if(scroll!=null)scroll.SizeChanged-=Resize;scroll=null;};
            SizeChanged+=delegate{ArrangeType();};
            if(items.Count>0)ShowSlide(false);else Height=132;
        }
        void OnUhdReady(string key){
            if(!IsLoaded || (menu!=null && menu.IsOpen))return;
            var current=items.Count==0?null:items[index];
            if(current!=null && MainViews.ArtKey(current)==key){
                if(!StudioArt.Choice(store,current).StartsWith("custom_"))ShowSlide(true);
                return;
            }
            if(items.Any(x=>MainViews.ArtKey(x)==key))return;
            var candidates=SelectSlides(store.GetLibrarySnapshot(),store);
            if(current!=null && candidates.All(i=>i.Id!=current.Id))current=null;
            if(candidates.Count==0)return;
            items.Clear();items.AddRange(candidates);
            index=current==null?0:items.FindIndex(i=>i.Id==current.Id);
            Resize(null,null);
            if(current==null)ShowSlide(true);
            else {
                number.Text=(index+1).ToString("00");total.Text=items.Count.ToString("00");
                progress.BeginAnimation(ScaleTransform.ScaleXProperty,Liquid.To((index+1)/(double)items.Count,220));
                lower.Visibility=items.Count>1?Visibility.Visible:Visibility.Collapsed;
            }
            if(items.Count>1 && Liquid.Motion && !clock.IsEnabled)clock.Start();
        }
        bool previouslyLoaded;
        string displayedPath;

        void Resize(object sender,SizeChangedEventArgs args)
        {
            if(items.Count==0){Height=132;lower.Visibility=Visibility.Collapsed;return;}
            if(scroll!=null && scroll.ActualHeight>0 && scroll.ActualWidth>0)
                Height=Math.Min(755,Math.Max(432,Math.Min(scroll.ActualWidth*.445,scroll.ActualHeight*.632)));
        }
        internal void SendFrost()
        {
            var w=Window.GetWindow(this) as MainWindow;
            if(w!=null && IsLoaded)w.SetNavImage(frost);
        }
        void Move(int delta)
        {
            if(items.Count==0)return;
            index=(index+items.Count+delta)%items.Count;
            ShowSlide(true);
            clock.Stop();if(IsLoaded && Liquid.Motion && items.Count>1)clock.Start();
        }
        void ArrangeType()
        {
            if(copy==null || ActualWidth<10 || ActualHeight<10)return;
            double width=Math.Min(1480,Math.Max(780,ActualWidth-116));
            double h=ActualHeight;
            lower.MaxWidth=Math.Min(625,width*.54);
            lower.HorizontalAlignment=HorizontalAlignment.Right;
            double edge=Math.Max(58,(ActualWidth-1480)/2);
            double baseline=Math.Max(54,h*.119);
            lower.Margin=new Thickness(0,0,edge,baseline+5);
            copy.Width=Math.Max(407,width*.48);
            copy.Margin=new Thickness(0,0,0,baseline);
            double space=Math.Min(width*.455,635);
            name.FontSize=Math.Min(Math.Min(maxTitle,h*.127),Math.Max(27,(space-8)/Math.Max(1,name.Text.Length)));
            name.MaxWidth=space;
            english.MaxWidth=space;
            english.FontSize=h<490?13:16;
        }
        void ShowSlide(bool animate)
        {
            if(menu!=null)menu.IsOpen=false;
            var item=items[index];
            var resume=MainViews.PrimaryResume(item,store);
            var sourceFile=resume==null?SourceChoice.Primary(item,store):item.Files.Find(x=>x.Fid==resume.Fid);
            string resolution=sourceFile!=null && sourceFile.Quality!=null?sourceFile.Quality.Resolution:"";
            number.Text=(index+1).ToString("00");total.Text=items.Count.ToString("00");
            progress.BeginAnimation(ScaleTransform.ScaleXProperty,Liquid.To((index+1)/(double)items.Count,animate?340:0));
            lower.Visibility=items.Count>1?Visibility.Visible:Visibility.Collapsed;
            copy=new StackPanel{Width=505,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Bottom};
            info.Children.Clear();info.Children.Add(copy);
            var words=new StackPanel();copy.Children.Add(words);
            string title=item.DisplayTitle??"";
            string original=item.Meta==null?"":item.Meta.OriginalTitle;
            english=Liquid.Text("",16,CinemaTheme.Accent2Brush,FontWeights.Normal);
            if(!string.IsNullOrWhiteSpace(original) && original!=title){
                english.Text=original.ToUpperInvariant();
                english.FontFamily=new FontFamily("Georgia, Noto Sans SC, Microsoft YaHei UI");
                english.Margin=new Thickness(0,0,0,10);words.Children.Add(english);
            }
            maxTitle=title.Length<=9?55:42;
            name=Liquid.Text(title,55,Brushes.White,FontWeights.SemiBold);
            name.FontFamily=new FontFamily("Noto Serif SC, STSong, Noto Sans SC, Microsoft YaHei UI");
            name.ToolTip=title;words.Children.Add(name);
            Wordmarks.Attach(copy,words,store,item,true,this);
            var facts=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(2,24,0,23)};
            if(item.RatingValue>0){
                facts.Children.Add(CinemaTheme.MakeIcon("star",15,CinemaTheme.AccentBrush));
                var rate=Liquid.Text(item.RatingValue.ToString("0.0"),15,CinemaTheme.AccentBrush,FontWeights.Bold);
                rate.Margin=new Thickness(5,0,17,0);facts.Children.Add(rate);
            }
            var tags=new List<string>();
            if(item.Year.HasValue)tags.Add(item.Year.Value.ToString());
            if(item.Meta!=null)tags.AddRange(item.Meta.Genres.Take(2));
            if(item.Kind=="tv" && item.EpisodeTotal>0)tags.Add("共 "+item.EpisodeTotal+" 集");
            else if(item.Meta!=null && item.Meta.Durations.Count>0)tags.Add(item.Meta.Durations[0]);
            var text=Liquid.Text(string.Join("   ·   ",tags.ToArray()),14,CinemaTheme.TextBrush,FontWeights.Normal);
            text.MaxWidth=264;facts.Children.Add(text);
            if(!string.IsNullOrEmpty(resolution)) facts.Children.Add(new Border{
                BorderBrush=Liquid.Rim,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(6),Background=Liquid.Veil,Padding=new Thickness(7,2,7,2),
                Margin=new Thickness(14,0,0,0),Child=Liquid.Text(resolution,11.5,CinemaTheme.TextBrush,FontWeights.SemiBold)});
            copy.Children.Add(facts);
            var row=new StackPanel{Orientation=Orientation.Horizontal};
            var start=CinemaTheme.CreateIvoryButton(resume==null?"立即播放":"继续观看","play",46,15);
            start.Click+=delegate{play(item,resume==null?null:resume.Fid);};
            var details=CinemaTheme.CreateGlassButton("详情","info",46,14);
            details.Margin=new Thickness(14,0,0,0);details.Click+=delegate{open(item);};
            row.Children.Add(start);row.Children.Add(details);copy.Children.Add(row);
            var change=CinemaTheme.CreateGlassButton("","picture",46,17);
            change.ToolTip="更换主图或调整取景";
            change.Width=46;change.Margin=new Thickness(12,0,0,0);
            row.Children.Add(change);
            menu=ArtworkMenu.Build(change,store,item,items.Count>1,delegate{
                ShowSlide(true);
            },delegate{
                var selected=SelectSlides(store.GetLibrarySnapshot(),store);
                if(selected.Count==0)return;
                items.Clear();items.AddRange(selected);
                index=Math.Min(index,items.Count-1);
                Move(0);
            });
            change.Click+=delegate{menu.IsOpen=true;};
            ArrangeType();
            var path=StudioArt.Still(store,item,store.ResolveBackdropLocalPath(item));
            displayedPath=path;
            var src=Clarity(path)>=4?ImageCache.LoadLocal(path,3840):null;
            if(src==null){
                items.RemoveAt(index);
                if(items.Count>0){index%=items.Count;ShowSlide(animate);}
                else{clock.Stop();info.Children.Clear();artwork.Children.Clear();Height=132;lower.Visibility=Visibility.Collapsed;}
                return;
            }
            var stage=new FeatureArt(src,StudioArt.Choice(store,item));
            frost=stage.Frost;SendFrost();
            var previous=artwork.Children.Count>0?artwork.Children[artwork.Children.Count-1]:null;
            artwork.Children.Clear();
            if(animate && Liquid.Motion && previous!=null){
                artwork.Children.Add(previous);
                var fade=Liquid.Between(0,1,410);
                fade.Completed+=delegate{if(artwork.Children.Contains(previous))artwork.Children.Remove(previous);};
                stage.BeginAnimation(OpacityProperty,fade);
                Liquid.Arrive(copy,0,5);
            }
            artwork.Children.Add(stage);
        }
    }
}

