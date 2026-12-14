using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Text;

namespace Rialto {
 internal sealed class Discovery {
    static readonly Encoding gb=Encoding.GetEncoding(936);
    static readonly int[] limits={45217,45253,45761,46318,46826,47010,47297,47614,48119,49062,49324,49896,50371,50614,50622,50906,51387,51446,52218,52698,52980,53689,54481,55290};
    static string Initials(string value){
        var s=new StringBuilder();
        foreach(char c in value.Replace("重庆","cq").Replace("音乐","yy").Replace("长安","ca").Replace("长城","cc")){
            if(c<128){s.Append(c);continue;}
            var b=gb.GetBytes(c.ToString());
            if(b.Length!=2)continue;
            int k=b[0]*256+b[1];
            int i=Array.FindLastIndex(limits,v=>v<=k);
            if(i>=0 && i<23)s.Append("abcdefghjklmnopqrstwxyz"[i]);
        }
        return s.ToString();
    }
    static string Clean(string text){
        return new string((text??"").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
    }
    public readonly MediaItem Item;
    readonly string title,people,initials,cast,extra;
    public Discovery(MediaItem item){
        Item=item;
        var m=item.Meta;
        var names=new[]{item.Title,item.AltTitle,m==null?"":m.Title,m==null?"":m.OriginalTitle}.Select(Clean).Where(v=>v!="").Distinct().ToArray();
        title=string.Join("|",names);
        people=m==null?"":string.Join("|",m.Directors.Concat(m.Actors).Select(Clean));
        initials=Initials(title);cast=Initials(people);
        extra=item.Year+"|"+(m==null?"":string.Join("|",m.Genres.Concat(m.Countries).Select(Clean)));
    }
    public static Func<Discovery,bool> Query(string q){
        var words=q.Split((char[])null,StringSplitOptions.RemoveEmptyEntries).Select(Clean).Where(x=>x!="").ToArray();
        return x=>words.Length>0 && words.All(w=>x.title.Contains(w)||x.people.Contains(w)||x.extra.Contains(w)||
            (w.All(c=>c<128)&&(x.initials.Contains(w)||x.cast.Contains(w))));
    }
    public int Rank(string q){
        string w=Clean(q);
        if(title.Split('|').Contains(w))return 0;
        if(title.Contains(w))return 1;
        if(initials.Contains(w))return 2;
        return 3;
    }
 }
 public static partial class MainViews {
    internal static string WatchState(MediaItem item,AppStore store){
        var files=item.Files;
        if(files.Count==0)return "未观看";
        bool started=false,finished=true;
        foreach(var g in files.GroupBy(f=>item.Kind=="tv"?(f.Episode.HasValue?SeasonOf(item,f)+"-"+f.Episode:f.Fid):"movie")){
            bool done=false;
            foreach(var f in g){
                var p=store.GetFileProgress(item.Id,f.Fid);
                if(p!=null && (p.Done || p.Time>20))started=true;
                if(EpisodeDone(p))done=true;
            }
            if(!done)finished=false;
        }
        return finished?"已看完":started?"观看中":"未观看";
    }
    static string Decade(MediaItem item){
        int year=item.Year??(item.Meta==null?0:item.Meta.Year??0);
        return year>0?(year/10*10)+" 年代":"未知年代";
    }
    static IEnumerable<string> Qualities(MediaItem item){
        return item.Files.Select(f=>f.Quality==null?"":f.Quality.Resolution).Where(q=>!string.IsNullOrWhiteSpace(q)).Select(q=>q.ToUpperInvariant()).DefaultIfEmpty("未知画质");
    }
    static void Facet(Panel row,string label,IEnumerable<string> options,string selected,Action<string> choose){
        var button=CinemaTheme.CreateGlassButton((selected??label)+"  ⌄",null,34,13);
        button.Margin=new Thickness(0,2,8,8);
        if(selected!=null){button.Background=CinemaTheme.AccentSoftBrush;button.BorderBrush=CinemaTheme.AccentBorderBrush;}
        row.Children.Add(button);
        var list=new StackPanel();
        var view=new ScrollViewer{Content=list,MaxHeight=310,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        Liquid.ScrollStyle(view);
        var popup=new Popup{PlacementTarget=button,Placement=PlacementMode.Bottom,AllowsTransparency=true,StaysOpen=false,
            Child=new Border{CornerRadius=new CornerRadius(16),Background=Liquid.Base,BorderThickness=new Thickness(1),
                BorderBrush=Liquid.Rim,Padding=new Thickness(7),MinWidth=144,Child=view}};
        button.Tag=popup;
        foreach(var option in new string[]{null}.Concat(options.Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct())){
            var pick=option;
            var b=CinemaTheme.CreateGlassButton(pick??("全部"+label),null,32,13);
            b.Tag=pick;
            b.MouseEnter+=delegate{b.Background=CinemaTheme.AccentSoftBrush;};
            b.MouseLeave+=delegate{b.Background=pick==selected?CinemaTheme.AccentSoftBrush:Brushes.Transparent;};
            b.Margin=new Thickness(1,2,1,2);
            if(pick!=selected){b.Background=Brushes.Transparent;b.BorderThickness=new Thickness(0);}
            b.Click+=delegate{popup.IsOpen=false;choose(pick);};
            list.Children.Add(b);
        }
        list.PreviewKeyDown+=(s,e)=>{if(e.Key==System.Windows.Input.Key.Escape){popup.IsOpen=false;button.Focus();e.Handled=true;}};
        button.Click+=delegate{popup.IsOpen=true;((Button)list.Children[0]).Focus();};
        button.Unloaded+=delegate{popup.IsOpen=false;};
    }
 }
}
