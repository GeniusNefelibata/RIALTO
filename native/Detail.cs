using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Threading.Tasks;

namespace Rialto{
 public static partial class MainViews{
  internal static string ArtKey(MediaItem m){
    string id=m.Meta==null?"":m.Meta.DoubanId;
    return System.Text.RegularExpressions.Regex.IsMatch(id??"",@"^(my_)?\d+$")?id:"manual_"+AppStore.Sha1Short(m.Id);
  }
  static BitmapImage ReadUhd(string file){
    if(!File.Exists(file))return null;
    using(var stream=File.OpenRead(file)){
      var b=new BitmapImage();b.BeginInit();b.CacheOption=BitmapCacheOption.OnLoad;b.StreamSource=stream;
      b.CreateOptions=BitmapCreateOptions.IgnoreColorProfile;b.EndInit();
      if(b.PixelWidth<3840 || b.PixelHeight<2160 || b.PixelWidth<b.PixelHeight*1.28)return null;
      b.Freeze();return b;
    }
  }
  static TextBlock Heading(string title){
    var t=Liquid.Text(title,20,CinemaTheme.TextBrush,FontWeights.SemiBold);t.Margin=new Thickness(0,0,0,12);return t;
  }
  static TextBlock BodyText(string value){
    var t=Liquid.Text(value,14.5,CinemaTheme.MutedBrush,FontWeights.Normal);t.TextWrapping=TextWrapping.Wrap;t.LineHeight=27.5;return t;
  }
  static int Fit(MediaItem a,MediaItem b){
    var x=a.Meta;var y=b.Meta;if(x==null||y==null)return 0;
    return x.Genres.Intersect(y.Genres).Count()*3+x.Directors.Intersect(y.Directors).Count()*8+
      x.Actors.Take(6).Intersect(y.Actors.Take(6)).Count()*4;
  }
  public static FrameworkElement BuildDetailView(MediaItem item,AppStore store,MetadataService meta,Action onBack,
    Action<MediaItem,string> onPlay,Action<MediaItem> onRematch,Action<MediaItem> onRefreshMeta,Action<MediaItem> open,string focusSlot=null,BrowseMemory memory=null){
    memory=memory??new BrowseMemory();
    if(item==null)return new Grid();
    var m=item.Meta;var resume=PrimaryResume(item,store);
    var file=resume==null?SourceChoice.Primary(item,store):item.Files.FirstOrDefault(f=>f.Fid==resume.Fid);
    string resolution=file!=null && file.Quality!=null?file.Quality.Resolution:"";
    var root=new StackPanel();
    var hero=new Grid{Height=514,ClipToBounds=true,Background=Liquid.Base};
    root.Children.Add(hero);
    var view=new TranslateTransform();var zoom=new ScaleTransform();
    var movement=new TransformGroup();movement.Children.Add(zoom);movement.Children.Add(view);
    ScrollViewer sc=null;
    Action layout=delegate{double h=sc==null||sc.ViewportHeight<1?960:sc.ViewportHeight;hero.Height=Math.Max(472,Math.Min(620,Math.Min(hero.ActualWidth*.36,h*.59)));};
    hero.SizeChanged+=delegate{layout();};
    ScrollChangedEventHandler follow=delegate{layout();if(Liquid.Motion)view.Y=Math.Min(hero.Height,sc.VerticalOffset)*.09;};
    root.Loaded+=delegate{for(DependencyObject p=root;p!=null;p=VisualTreeHelper.GetParent(p)){sc=p as ScrollViewer;if(sc!=null)break;}if(sc!=null)sc.ScrollChanged+=follow;layout();};
    root.Unloaded+=delegate{if(sc!=null)sc.ScrollChanged-=follow;};
    var picture=new Border{HorizontalAlignment=HorizontalAlignment.Right,Opacity=0};
    RenderOptions.SetBitmapScalingMode(picture,BitmapScalingMode.HighQuality);
    var frame=new Grid{OpacityMask=new LinearGradientBrush(new GradientStopCollection{new GradientStop(Colors.Transparent,0),new GradientStop(Colors.White,.11)},90)};
    picture.RenderTransform=movement;picture.RenderTransformOrigin=new Point(.5,.5);frame.Children.Add(picture);hero.Children.Add(frame);
    hero.SizeChanged+=delegate{
      
      double inset=Math.Max(0,Math.Min(73,(1440-hero.ActualWidth)*.27));
      frame.Margin=new Thickness(0,inset,0,0);
      picture.Width=(hero.Height-inset)*16/9;
    };
    picture.OpacityMask=Liquid.Fade(0,"#00FFFFFF","#ABFFFFFF","#FFFFFFFF","#FFFFFFFF","#FFFFFFFF");
    hero.Children.Add(new Border{Background=Liquid.Fade(0,"#B5090D14","#9D090D14","#26090D14","#00090D14","#00090D14")});
    hero.Children.Add(new Border{Background=new LinearGradientBrush(new GradientStopCollection{
      new GradientStop(Color.FromArgb(170,9,13,20),0),new GradientStop(Color.FromArgb(0,9,13,20),.28),
      new GradientStop(Color.FromArgb(0,9,13,20),.58),new GradientStop(CinemaTheme.BgColor,1)},90)});
    var light=new Border{IsHitTestVisible=false};hero.Children.Add(light);
    var inner=new Grid{Margin=new Thickness(58,96,58,48),MaxWidth=1480};
    hero.Children.Add(inner);
    var back=CinemaTheme.CreateGlassButton("返回","back",35,13);
    back.HorizontalAlignment=HorizontalAlignment.Left;back.VerticalAlignment=VerticalAlignment.Top;
    back.Click+=delegate{onBack();};inner.Children.Add(back);
    string key=ArtKey(item),pref="detail4k_"+key;
    string original=UhdArt.PathFor(store,key);
    int ticket=0;
    BitmapSource frost=null;
    Action<string> showArt=async delegate(string custom){
      int request=++ticket;
      string path=custom==""?original:custom;
      try{
        var still=await Task.Run(()=>ReadUhd(path));
        if(request!=ticket)return;
        if(still==null){
          if(custom!="")MessageBox.Show("请选择至少 3840 × 2160 的横向图片。");
          return;
        }
        frost=Liquid.Frost(still);
        light.Background=Ambience.Wash(frost);light.BeginAnimation(UIElement.OpacityProperty,Liquid.Between(0,1,470));
        if(frost!=null)hero.Background=new ImageBrush(frost){Stretch=Stretch.UniformToFill,Opacity=.54};
        picture.Background=new ImageBrush(still){Stretch=Stretch.UniformToFill};
        if(Liquid.Motion){zoom.BeginAnimation(ScaleTransform.ScaleXProperty,Liquid.Between(1.036,1,920));zoom.BeginAnimation(ScaleTransform.ScaleYProperty,Liquid.Between(1.036,1,920));}
        picture.BeginAnimation(UIElement.OpacityProperty,Liquid.Between(0,1,380));
        var owner=Window.GetWindow(root) as MainWindow;if(owner!=null && root.IsLoaded)owner.SetNavImage(frost);
      }catch{if(custom!="")MessageBox.Show("无法打开图片，请检查文件。");}
    };
    Action<string> arrived=delegate(string id){
      if(id!=key)return;
      string pick=store.GetPrefStr(pref,"");
      if(!pick.StartsWith("custom_") || !File.Exists(Path.Combine(store.CoverDir,Path.GetFileName(pick))))showArt("");
    };
    root.Unloaded+=delegate{UhdArt.Ready-=arrived;++ticket;};
    root.Loaded+=delegate{
      UhdArt.Ready+=arrived;
      Wordmarks.Scan(store,new[]{item});
      string custom=store.GetPrefStr(pref,"");
      if(!custom.StartsWith("custom_") || !File.Exists(Path.Combine(store.CoverDir,Path.GetFileName(custom))))showArt("");
      else showArt(Path.Combine(store.CoverDir,Path.GetFileName(custom)));
    };
    var info=new StackPanel{HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Bottom,MaxWidth=580};
    inner.Children.Add(info);
    var words=new StackPanel();info.Children.Add(words);
    var originalTitle=m==null?"":m.OriginalTitle;
    if(!string.IsNullOrEmpty(originalTitle)&&originalTitle!=item.DisplayTitle){
      var en=Liquid.Text(originalTitle.ToUpperInvariant(),16,CinemaTheme.Accent2Brush,FontWeights.Normal);
      en.FontFamily=new FontFamily("Georgia, Noto Sans SC, Microsoft YaHei UI");words.Children.Add(en);
    }
    var title=Liquid.Text(item.DisplayTitle,item.DisplayTitle.Length<=9?55:37,Brushes.White,FontWeights.SemiBold);
    title.FontFamily=new FontFamily("Noto Serif SC, STSong, Noto Sans SC, Microsoft YaHei UI");title.ToolTip=item.DisplayTitle;
    title.Margin=new Thickness(0,10,0,14);words.Children.Add(title);
    Wordmarks.Attach(info,words,store,item,false,hero);
    var facts=new WrapPanel();
    if(item.RatingValue>0){
      var score=Liquid.Text("★ "+item.RatingValue.ToString("0.0")+"    ",16,CinemaTheme.AccentBrush,FontWeights.Bold);
      if(m!=null && m.RatingCount>0)score.ToolTip=m.RatingCount+" 人评价"; facts.Children.Add(score);
    }
    var tags=new List<string>();if(item.Year.HasValue)tags.Add(item.Year.ToString());
    if(item.Kind=="tv")tags.Add("共 "+item.EpisodeTotal+" 集");
    else if(m!=null&&m.Durations.Count>0)tags.Add(m.Durations[0]);
    if(m!=null)tags.AddRange(m.Countries.Take(2));
    facts.Children.Add(Liquid.Text(string.Join("    ·    ",tags)+"   ",15,Brushes.White,FontWeights.Normal));
    if(resolution!="")facts.Children.Add(MakePill(resolution,Liquid.Glass,Liquid.Rim,Brushes.White));
    info.Children.Add(facts);
    if(m!=null){
      var genre=BodyText(string.Join("   ·   ",m.Genres.Where(g=>!string.IsNullOrWhiteSpace(g))));genre.Margin=new Thickness(0,9,0,0);info.Children.Add(genre);
    }
    var actions=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,20,0,0)};
    string label=resume==null?"立即播放":resume.UpNext?"接着看  "+resume.EpLabel:"继续观看  "+resume.EpLabel+" "+resume.Mins+" 分钟";
    var play=CinemaTheme.CreateIvoryButton(label,"play",48,16);
    play.Click+=delegate{onPlay(item,resume==null?null:resume.Fid);};
    actions.Children.Add(play);
    var more=CinemaTheme.CreateGlassButton("•••",null,46,14);more.ToolTip="背景与影片管理";
    more.Width=46;more.Padding=new Thickness(0);more.Margin=new Thickness(12,0,0,0);actions.Children.Add(more);info.Children.Add(actions);
    var status=Liquid.Text("",12,CinemaTheme.MutedBrush,FontWeights.Normal);
    status.VerticalAlignment=VerticalAlignment.Center;status.Margin=new Thickness(12,0,0,0);
    status.TextWrapping=TextWrapping.Wrap;status.MaxWidth=184;actions.Children.Add(status);
    Action<string,string> updateStatus=delegate(string id,string text){if(id==key)status.Text=text;};
    root.Loaded+=delegate{Wordmarks.StatusChanged+=updateStatus;status.Text=Wordmarks.Status(key);};
    root.Unloaded+=delegate{Wordmarks.StatusChanged-=updateStatus;};
    var menu=new StackPanel{Margin=new Thickness(8)};
    var menuView=new ScrollViewer{Content=menu,MaxHeight=390,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};Liquid.ScrollStyle(menuView);
    var pop=new Popup{PlacementTarget=more,Placement=PlacementMode.Top,StaysOpen=false,AllowsTransparency=true,
      Child=new Border{Child=menuView,CornerRadius=new CornerRadius(18),Background=Liquid.Panel,BorderBrush=Liquid.Rim,BorderThickness=new Thickness(1)}};
    Action<string,Action> option=delegate(string text,Action handler){
       var btn=CinemaTheme.CreateGlassButton(text,null,36,13);btn.Margin=new Thickness(2);
       btn.Click+=delegate{pop.IsOpen=false;handler();};menu.Children.Add(btn);
    };
    Action<string> choose=delegate(string choice){StudioArt.Select(store,item,choice);showArt(Path.Combine(store.CoverDir,choice));};
    HistoryOptions(root,store,item,resume,option);
    option("在线选择 4K 剧照",delegate{Wordmarks.Gallery(Window.GetWindow(root),store,item,false,choose);});
    option("在线选择英文 Logo",delegate{Wordmarks.Gallery(Window.GetWindow(root),store,item,true,f=>Wordmarks.Select(store,item,f));});
    option("重试缺失的背景和 Logo",delegate{Wordmarks.Retry(store,item);});
    option("导入透明 Logo",delegate{Wordmarks.Import(store,item,Window.GetWindow(root));});
    option("使用文字片名",delegate{Wordmarks.Select(store,item,"text");});
    option("恢复自动 Logo",delegate{Wordmarks.Select(store,item,"");});
    option("导入本地 4K 背景",delegate{
       var dlg=new Microsoft.Win32.OpenFileDialog{Filter="横屏背景|*.jpg;*.jpeg;*.png"};
       if(dlg.ShowDialog(Window.GetWindow(root))!=true)return;
       try{
         if(ReadUhd(dlg.FileName)==null){MessageBox.Show("需要至少 3840 × 2160 的横图。");return;}
         var saved=Path.GetFileName(store.SaveCustomCover("cinema_"+key,dlg.FileName));
         choose(saved);
       }catch{MessageBox.Show("无法导入图片。");}
    });
    option("恢复自动背景",delegate{StudioArt.Select(store,item,"auto");light.Background=null;picture.Background=null;hero.Background=Liquid.Base;var owner=Window.GetWindow(root) as MainWindow;if(owner!=null)owner.SetNavImage(null);showArt("");Wordmarks.RetryStill(store,item);});
    option(item.ManualLocked?"编辑匹配 · 已锁定":"编辑匹配",delegate{onRematch(item);});
    option("刷新信息",delegate{onRefreshMeta(item);});
    more.Click+=delegate{pop.IsOpen=true;};root.Unloaded+=delegate{pop.IsOpen=false;};
    var body=new StackPanel{MaxWidth=1480,Margin=new Thickness(58,0,58,60)};
    root.Children.Add(body);

    
    var cols=new Grid{Margin=new Thickness(0,10,0,26)};
    cols.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.52,GridUnitType.Star)});
    cols.ColumnDefinitions.Add(new ColumnDefinition());
    var story=new StackPanel{Margin=new Thickness(0,0,52,0)};cols.Children.Add(story);
    var introHeading=Heading("剧情简介");introHeading.Height=30;introHeading.Margin=new Thickness(0,0,0,14);
    story.Children.Add(introHeading);
    var desc=BodyText(m==null||string.IsNullOrWhiteSpace(m.Intro)?"暂无简介":CleanIntro(m.Intro));
    desc.MaxHeight=110;story.Children.Add(desc);
    var toggle=CinemaTheme.CreateGlassButton("展开全文",null,30,12);
    toggle.HorizontalAlignment=HorizontalAlignment.Left;toggle.Margin=new Thickness(0,9,0,0);
    bool expanded=memory.Story;
    if(expanded){desc.MaxHeight=double.PositiveInfinity;CinemaTheme.SetButtonText(toggle,"收起");}
    var measure=BodyText(desc.Text);
    Action resizeIntro=delegate{if(story.ActualWidth>0){measure.Measure(new Size(story.ActualWidth,double.PositiveInfinity));toggle.Visibility=measure.DesiredSize.Height>111?Visibility.Visible:Visibility.Collapsed;}};
    story.SizeChanged+=delegate{resizeIntro();};
    if(m!=null && string.IsNullOrWhiteSpace(m.Intro)){
        Action<MediaItem> changed=target=>{
            if(target!=item)return;
            desc.Dispatcher.BeginInvoke(new Action(delegate{
                if(item.Meta==m){
                    measure.Text=desc.Text=!string.IsNullOrWhiteSpace(m.Intro)?CleanIntro(m.Intro):
                        EpisodeCatalog.LoadingIntro(item)?"正在查找中文简介…":"暂无简介";
                    resizeIntro();
                }
            }));
        };
        desc.Loaded+=delegate{EpisodeCatalog.IntroChanged+=changed;changed(item);};
        desc.Unloaded+=delegate{EpisodeCatalog.IntroChanged-=changed;};
    }
    toggle.Click+=delegate{expanded=memory.Story=!expanded;desc.MaxHeight=expanded?double.PositiveInfinity:110;CinemaTheme.SetButtonText(toggle,expanded?"收起":"展开全文");};
    story.Children.Add(toggle);
    var cast=new StackPanel();Grid.SetColumn(cast,1);cols.Children.Add(cast);var castHead=new DockPanel{Height=30,Margin=new Thickness(0,0,0,14)};
    var castTitle=Heading("演职人员");castTitle.Margin=new Thickness(0);
    castHead.Children.Add(castTitle);cast.Children.Add(castHead);
    if(m!=null){
       Wordmarks.People(cast,store,item,open,castHead,memory);
    }
    if(cast.Children.Count==1)cast.Children.Add(BodyText("暂无演职信息"));
    body.Children.Add(cols);
    if(item.Kind=="tv")body.Children.Add(BuildEpisodeSection(item,store,onPlay,memory));
    body.Children.Add(BuildVariantsSection(item,store,onPlay,focusSlot));
    if(file!=null){
      var src=new WrapPanel{ToolTip=file.Name};
      var labelSource=Liquid.Text("片源",13,CinemaTheme.MutedBrush,FontWeights.Medium);
      labelSource.Margin=new Thickness(0,0,16,0);src.Children.Add(labelSource);
      src.Children.Add(MakePill(file.Provider=="115"?"115 网盘":"夸克网盘",Liquid.Glass,Liquid.Rim,CinemaTheme.Accent2Brush));
      var format=Liquid.Text(SourceChoice.Format(file),13,CinemaTheme.MutedBrush,FontWeights.Medium);
      format.Margin=new Thickness(14,0,0,0);src.Children.Add(format);
      body.Children.Add(new Border{Child=src,Padding=new Thickness(0,17,0,17),BorderThickness=new Thickness(0,1,0,0),BorderBrush=CinemaTheme.LineBrush,Margin=new Thickness(0,0,0,22)});
    }
    var related=store.GetLibrarySnapshot().Where(i=>i.Id!=item.Id).Select(i=>new{Item=i,Rank=Fit(item,i)})
       .Where(x=>x.Rank>0).OrderByDescending(x=>x.Rank).ThenByDescending(x=>x.Item.RatingValue).Take(10)
       .Select(x=>CreatePosterCard(x.Item,store,meta,open,onPlay)).ToList();
    if(related.Count>0)body.Children.Add(CreateHorizontalShelf("片库相关推荐","",related));
    return root;
  }
 }
}



