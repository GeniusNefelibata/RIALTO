using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace Rialto {
 internal static partial class Wordmarks {
    static void Silhouette(Border face){
        face.Background=Liquid.Fade(90,"#FF627286","#FF344154","#FF232D3C");
        var shape=new System.Windows.Shapes.Path{
            Data=Geometry.Parse("M 30,12 A 10,10 0 1 1 29.99,12 Z M 10,51 C 11,31 49,31 50,51 A 29,29 0 0 1 10,51 Z"),
            Fill=Liquid.Fade(90,"#FFF4F7FB","#FFC4CEDB"),Stretch=Stretch.None};
        var canvas=new Canvas{Width=60,Height=60};canvas.Children.Add(shape);
        face.Child=new Viewbox{Child=canvas};
    }
    internal static void ShowFilms(Button source,AppStore db,MediaItem item,string name,Action<MediaItem> open){
        var window=Window.GetWindow(source) as MainWindow ?? open.Target as MainWindow;
        if(window==null)return;
        string key=NameKey(name);
        var films=db.GetLibrarySnapshot().Where(i=>i.Meta!=null&&i.Meta.Actors.Concat(i.Meta.Directors)
            .Any(n=>!string.IsNullOrWhiteSpace(n)&&NameKey(n)==key))
            .OrderByDescending(i=>i.Year).ThenBy(i=>i.DisplayTitle).ToArray();
        if(films.Length==0)films=new[]{item};
        var portrait=new Border{Width=60,Height=60,CornerRadius=new CornerRadius(30),BorderBrush=Liquid.Rim,BorderThickness=new Thickness(1)};
        var photo=ImageCache.LoadLocal(PortraitPath(db,item,name),132);
        if(photo!=null)portrait.Background=new ImageBrush(photo){Stretch=Stretch.UniformToFill};
        else Silhouette(portrait);
        window.Filmography(source,name,portrait,item,films,open);
    }
 }
 public partial class MainWindow {
    Grid _films;
    Grid _closingPanel;

    void ClearClosingPanel(){
        var old=_closingPanel;
        if(old==null)return;
        _closingPanel=null;
        old.BeginAnimation(OpacityProperty,null);
        _root.Children.Remove(old);
    }

    void ClosePanel(Grid layer,bool dismiss){
        if(layer!=_films)return;
        _films=null;_dismissFilms=null;
        layer.IsHitTestVisible=false;
        layer.IsEnabled=false;
        _appLayer.IsEnabled=true;
        if(!dismiss || !Liquid.Motion || !layer.IsLoaded){
            _root.Children.Remove(layer);
            return;
        }
        _closingPanel=layer;
        var fade=Liquid.To(0,120);
        fade.Completed+=delegate{if(_closingPanel==layer)ClearClosingPanel();};
        layer.BeginAnimation(OpacityProperty,fade);
    }
    Action _dismissFilms;
    internal void Filmography(Button source,string name,Border portrait,MediaItem current,MediaItem[] films,Action<MediaItem> open){
        if(_films!=null)return;
        var layer=new Grid{Background=new SolidColorBrush(Color.FromArgb(119,2,5,11)),Name="FilmographyLayer"};
        _films=layer;
        KeyboardNavigation.SetTabNavigation(layer,KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(layer,KeyboardNavigationMode.Cycle);
        var panel=new Grid{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        layer.Children.Add(panel);
        FrostPanel(layer,panel);
        var content=new Grid{Margin=new Thickness(20,23,20,14)};
        content.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        content.RowDefinitions.Add(new RowDefinition());
        panel.Children.Add(new Border{CornerRadius=new CornerRadius(28),BorderBrush=Liquid.Rim,BorderThickness=new Thickness(1),
            Background=Liquid.Fade(90,"#81374454","#AF14202D","#D50C111B"),Child=content});
        var header=new DockPanel{Margin=new Thickness(10,0,10,10)};
        header.LastChildFill=true;
        content.Children.Add(new Border{Child=header,BorderThickness=new Thickness(0,0,0,1),BorderBrush=CinemaTheme.LineBrush,
            Padding=new Thickness(0,0,0,6),Margin=new Thickness(0,0,0,8)});
        var close=CinemaTheme.CreateGlassButton("","close",36,17);
        close.Width=36;close.Padding=new Thickness(0);close.ToolTip="关闭 (Esc)";
        System.Windows.Automation.AutomationProperties.SetName(close,"关闭作品列表");
        DockPanel.SetDock(close,Dock.Right);header.Children.Add(close);
        header.Children.Add(portrait);
        var text=new StackPanel{Margin=new Thickness(16,0,8,0),VerticalAlignment=VerticalAlignment.Center};
        var title=Liquid.Text(name,22,Brushes.White,FontWeights.SemiBold);
        title.TextTrimming=TextTrimming.CharacterEllipsis;title.ToolTip=name;text.Children.Add(title);
        var summary=Liquid.Text("片库作品   ·   "+films.Length+" 部",13,CinemaTheme.Accent2Brush,FontWeights.Medium);
        summary.Margin=new Thickness(0,5,0,0);text.Children.Add(summary);header.Children.Add(text);
        var wall=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Center};
        var sc=new ScrollViewer{Content=wall,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        Liquid.ScrollStyle(sc);Grid.SetRow(sc,1);content.Children.Add(sc);
        Action resize=delegate{
            int cols=Math.Min(films.Length,Math.Max(1,Math.Min(5,(int)((_root.ActualWidth-116)/192))));
            panel.Width=Math.Max(356,cols*192+62);
            panel.MaxHeight=Math.Max(260,_root.ActualHeight-88);
        };
        resize();layer.SizeChanged+=delegate{resize();};
        Action<MediaItem> finish=delegate(MediaItem pick){
            if(_films!=layer)return;
            ClosePanel(layer,pick==null || pick.Id==current.Id);
            if(source.IsLoaded)source.Focus();
            if(pick!=null&&pick.Id!=current.Id)open(pick);
        };
        _dismissFilms=delegate{finish(null);};
        close.Click+=delegate{finish(null);};
        layer.MouseLeftButtonDown+=delegate(object s,MouseButtonEventArgs e){
            if(e.OriginalSource==layer){e.Handled=true;finish(null);}
        };
        foreach(var film in films){
            var pick=film;
            var card=MainViews.CreatePosterCard(pick,_store,_meta,finish,null,172);
            card.Margin=new Thickness(10,10,10,14);
            card.Focusable=true;
            var ring=new Border{CornerRadius=new CornerRadius(17),BorderBrush=CinemaTheme.AccentBrush,BorderThickness=new Thickness(1),
                Margin=new Thickness(7),IsHitTestVisible=false,Visibility=Visibility.Collapsed};
            card.IsKeyboardFocusWithinChanged+=delegate{ring.Visibility=card.IsKeyboardFocusWithin?Visibility.Visible:Visibility.Collapsed;};
            KeyboardNavigation.SetIsTabStop(card,true);
            System.Windows.Automation.AutomationProperties.SetName(card,pick.DisplayTitle);
            card.KeyDown+=delegate(object s,KeyEventArgs e){
                if(e.Key==Key.Enter||e.Key==Key.Space){e.Handled=true;finish(pick);}
            };
            var tile=new Grid{Width=192,Tag=pick.Id};tile.Children.Add(card);
            if(pick.Id==current.Id){
                var tag=Liquid.Text(current.Kind=="tv"?"当前剧集":"当前影片",11,CinemaTheme.DarkTextBrush,FontWeights.SemiBold);
                tile.Children.Add(new Border{Background=Liquid.Gold,BorderThickness=new Thickness(1),
                    BorderBrush=CinemaTheme.AccentBorderBrush,CornerRadius=new CornerRadius(12),Child=tag,Padding=new Thickness(9,3,9,3),
                    Margin=new Thickness(20,20,0,0),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,IsHitTestVisible=false});
            }
            tile.Children.Add(ring);wall.Children.Add(tile);
        }
        _root.Children.Add(layer);_appLayer.IsEnabled=false;
        close.Focus();Liquid.Arrive(panel,0,9);
    }
    void FrostPanel(Grid layer,Grid panel){
        ClearClosingPanel();
        StopScroll();
        if(Liquid.Motion)layer.Background.BeginAnimation(Brush.OpacityProperty,Liquid.Between(0,1,150));
        var glass=new Border{CornerRadius=new CornerRadius(28),Background=Liquid.Base,
            Effect=new DropShadowEffect{BlurRadius=44,ShadowDepth=10,Opacity=.42}};
        panel.Children.Add(glass);
        // Sample only the detail view underneath the panel. The dimmer and the
        // foreground stay out of the blur pass.
        var frost=new Border{IsHitTestVisible=false};
        if(Liquid.Effects){
            var sample=new VisualBrush(_appLayer){ViewboxUnits=BrushMappingMode.Absolute,Stretch=Stretch.Fill,AutoLayoutContent=false};
            layer.Unloaded+=delegate{sample.Visual=null;frost.Background=null;};
            frost.Background=sample;frost.Effect=new BlurEffect{Radius=27,RenderingBias=RenderingBias.Performance};
            var clip=new Grid{IsHitTestVisible=false};clip.Children.Add(frost);panel.Children.Add(clip);
            Action align=delegate{
                double w=panel.ActualWidth,h=panel.ActualHeight;
                if(w<1||h<1)return;
                sample.Viewbox=new Rect((layer.ActualWidth-w)/2,(layer.ActualHeight-h)/2,w,h);
                clip.Clip=new RectangleGeometry(new Rect(0,0,w,h),28,28);
            };
            panel.SizeChanged+=delegate{align();};layer.SizeChanged+=delegate{align();};
        }
    }
 }
}
