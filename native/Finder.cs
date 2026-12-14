using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;
using System.Threading.Tasks;

namespace Rialto {
 public partial class MainWindow {
    void OpenFinder(){
        if(!_authed || _playerOpen || _films!=null)return;
        var layer=new Grid{Name="SearchLayer",Background=new SolidColorBrush(Color.FromArgb(128,2,5,11))};
        _films=layer;
        KeyboardNavigation.SetTabNavigation(layer,KeyboardNavigationMode.Cycle);
        var panel=new Grid{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        layer.Children.Add(panel);
        FrostPanel(layer,panel);
        var body=new DockPanel{Margin=new Thickness(26,21,26,20)};
        panel.Children.Add(new Border{Child=body,CornerRadius=new CornerRadius(28),BorderBrush=Liquid.Rim,BorderThickness=new Thickness(1),
            Background=Liquid.Fade(95,"#BE303D50","#C117202C","#DA0C111B")});
        var bar=new DockPanel{Height=40};
        DockPanel.SetDock(bar,Dock.Top);body.Children.Add(bar);
        var close=CinemaTheme.CreateGlassButton("Esc",null,30,12);
        DockPanel.SetDock(close,Dock.Right);bar.Children.Add(close);
        var icon=CinemaTheme.MakeIcon("search",21,CinemaTheme.MutedBrush);
        icon.Margin=new Thickness(4,0,14,0);bar.Children.Add(icon);
        var field=new Grid{Margin=new Thickness(0,0,12,0)};
        bar.Children.Add(field);
        var hint=Liquid.Text("输入片名、拼音首字母或演职员",17,CinemaTheme.MutedBrush,FontWeights.Normal);
        hint.VerticalAlignment=VerticalAlignment.Center;field.Children.Add(hint);
        var input=new TextBox{Name="FinderInput",FontSize=19,Foreground=Brushes.White,CaretBrush=CinemaTheme.AccentBrush,
            Background=Brushes.Transparent,BorderThickness=new Thickness(0),VerticalContentAlignment=VerticalAlignment.Center,MaxLength=96};
        field.Children.Add(input);
        var mid=new DockPanel{Margin=new Thickness(0,14,0,0)};
        body.Children.Add(new Border{BorderThickness=new Thickness(0,1,0,0),BorderBrush=CinemaTheme.LineBrush,Margin=new Thickness(0,13,0,0),Child=mid});
        var preview=new StackPanel{Margin=new Thickness(22,0,0,0),VerticalAlignment=VerticalAlignment.Center};
        DockPanel.SetDock(preview,Dock.Right);mid.Children.Add(preview);
        var poster=new Border{CornerRadius=new CornerRadius(14),BorderBrush=Liquid.Rim,BorderThickness=new Thickness(1),Cursor=Cursors.Hand};
        preview.Children.Add(poster);
        var caption=Liquid.Text("",14,Brushes.White,FontWeights.SemiBold);
        caption.Margin=new Thickness(0,9,0,0);caption.TextTrimming=TextTrimming.CharacterEllipsis;preview.Children.Add(caption);
        var sub=Liquid.Text("",12,CinemaTheme.Accent2Brush,FontWeights.Normal);
        sub.Margin=new Thickness(0,4,0,0);sub.TextTrimming=TextTrimming.CharacterEllipsis;preview.Children.Add(sub);
        var heading=new DockPanel{Height=30,Margin=new Thickness(6,0,0,8)};
        DockPanel.SetDock(heading,Dock.Top);mid.Children.Add(heading);
        var all=CinemaTheme.CreateGlassButton("查看全部",null,28,12);
        DockPanel.SetDock(all,Dock.Right);heading.Children.Add(all);
        var count=Liquid.Text("",13,CinemaTheme.Accent2Brush,FontWeights.Medium);
        count.VerticalAlignment=VerticalAlignment.Center;heading.Children.Add(count);
        var rows=new StackPanel();
        var sc=new ScrollViewer{Content=rows,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        Liquid.ScrollStyle(sc);mid.Children.Add(sc);
        Action size=delegate{
            panel.Width=Math.Min(820,Math.Max(320,_root.ActualWidth-72));
            panel.Height=Math.Min(548,Math.Max(298,_root.ActualHeight-66));
            preview.Width=poster.Width=Math.Max(100,Math.Min(212,(panel.Height-224)/1.5));
            poster.Height=poster.Width*1.5;
            preview.Visibility=panel.Width<610||panel.Height<380?Visibility.Collapsed:Visibility.Visible;
        };
        size();layer.SizeChanged+=delegate{size();};
        var entries=_store.GetLibrarySnapshot().OrderByDescending(x=>x.AddedAt).Select(x=>new Discovery(x)).ToList();
        MediaItem selected=null;
        string query="";
        int active=-1,revision=0;
        var buttons=new System.Collections.Generic.List<Button>();
        var hits=new System.Collections.Generic.List<MediaItem>();
        Action<bool> finish=dismiss=>{
            if(_films!=layer)return;
            ++revision;ClosePanel(layer,dismiss);
            Keyboard.ClearFocus();
        };
        _dismissFilms=()=>finish(true);
        Action showAll=delegate{
            if(query=="")return;
            finish(false);NavigateQuery("search",query);
        };
        Action<int> choose=null;
        choose=async index=>{
            if(_films!=layer || index<0 || index>=buttons.Count || index==active)return;
            if(active>=0)buttons[active].Background=Brushes.Transparent;
            active=index;buttons[index].Background=CinemaTheme.AccentSoftBrush;
            buttons[index].BringIntoView();
            selected=hits[index];
            var item=selected;
            int ticket=++revision;
            if(item==null)return;
            caption.Text=item.DisplayTitle;
            sub.Text=string.Join("   ·   ",new[]{item.Year.ToString(),item.ResolutionBadge,item.RatingValue>0?"★ "+item.RatingValue.ToString("0.0"):""}.Where(t=>t!=""));
            var path=_store.ResolveCoverLocalPath(item);
            var bmp=ImageCache.Peek(path,440)??ImageCache.Peek(path,340);
            poster.Child=null;
            if(bmp==null){
                poster.Background=CinemaTheme.SurfaceBrush;
                await Task.Delay(55);
                if(ticket!=revision || _playerOpen || layer!=_films)return;
                bmp=await Task.Run(()=>ImageCache.LoadLocal(path,440));
                if(ticket!=revision || _playerOpen || layer!=_films)return;
            }
            if(bmp==null){
                var missing=Liquid.Text("暂无海报",13,CinemaTheme.MutedBrush,FontWeights.Normal);
                missing.HorizontalAlignment=HorizontalAlignment.Center;
                poster.Child=missing;
                return;
            }
            var cover=new ImageBrush(bmp){Stretch=Stretch.UniformToFill};
            poster.Background=cover;
            if(Liquid.Motion)cover.BeginAnimation(Brush.OpacityProperty,Liquid.Between(.72,1,110));
        };
        Action accept=delegate{
            if(selected==null)return;
            finish(false);OpenDetail(selected);
        };
        Action refresh=delegate{
            ++revision;active=-1;selected=null;rows.Children.Clear();buttons.Clear();hits.Clear();sc.ScrollToTop();
            query=input.Text.Trim();hint.Visibility=input.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
            size();
            all.Visibility=query==""?Visibility.Collapsed:Visibility.Visible;
            var matches=query==""?entries:entries.Where(Discovery.Query(query)).OrderBy(x=>x.Rank(query)).ToList();
            count.Text=query==""?"最近入库":"找到 "+matches.Count+" 部作品"+(matches.Count>30?"   ·   预览前 30 部":"");
            int length=Math.Min(matches.Count,query==""?8:30);
            for(int i=0;i<length;i++){
                int idx=i;
                var item=matches[i].Item;
                hits.Add(item);
                var line=new DockPanel{Margin=new Thickness(14,0,14,0)};
                var note=Liquid.Text((item.Kind=="tv"?"剧集":"电影")+"   "+item.Year,12,CinemaTheme.MutedBrush,FontWeights.Normal);
                note.VerticalAlignment=VerticalAlignment.Center;DockPanel.SetDock(note,Dock.Right);line.Children.Add(note);
                var title=Liquid.Text(item.DisplayTitle,15,Brushes.White,FontWeights.Medium);
                title.TextTrimming=TextTrimming.CharacterEllipsis;title.VerticalAlignment=VerticalAlignment.Center;line.Children.Add(title);
                var b=new Button{Content=line,Height=46,HorizontalContentAlignment=HorizontalAlignment.Stretch,Cursor=Cursors.Hand,
                    Margin=new Thickness(0,0,6,3),Background=Brushes.Transparent,BorderThickness=new Thickness(0),Template=CinemaTheme.RoundedButtonTemplate(12)};
                b.MouseMove+=delegate{if(active!=idx)choose(idx);};
                b.Click+=delegate{choose(idx);accept();};
                buttons.Add(b);rows.Children.Add(b);
            }
            if(length==0)preview.Visibility=Visibility.Collapsed;
            if(length==0)rows.Children.Add(Liquid.Text("没有匹配的作品，试试片名或演员名字",14,CinemaTheme.MutedBrush,FontWeights.Normal));
            else choose(0);
        };
        input.TextChanged+=delegate{refresh();};
        close.Click+=delegate{finish(true);};
        all.Click+=delegate{showAll();};
        poster.MouseLeftButtonUp+=delegate{if(selected!=null)accept();};
        layer.MouseLeftButtonDown+=(s,e)=>{if(e.OriginalSource==layer){e.Handled=true;finish(true);}};
        input.PreviewKeyDown+=(s,e)=>{
            if(e.Key==Key.Up||e.Key==Key.Down){
                e.Handled=true;if(buttons.Count>0)choose((active+(e.Key==Key.Up?-1:1)+buttons.Count)%buttons.Count);
            }else if(e.Key==Key.Enter){e.Handled=true;if(Keyboard.Modifiers==ModifierKeys.Control)showAll();else accept();}
        };
        _root.Children.Add(layer);_appLayer.IsEnabled=false;
        if(_route=="search" && !string.IsNullOrEmpty(_searchQuery))input.Text=_searchQuery;
        else refresh();
        input.Focus();input.SelectAll();Liquid.Arrive(panel,0,8);
    }
 }
}
