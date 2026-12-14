using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Rialto {
 public partial class AppStore {
    internal bool IsHidden(string id){
        lock(_lock){ItemProgress ip;return Progress.TryGetValue(id,out ip)&&ip.Hidden;}
    }

    // Stage edits separately so a failed disk write doesn't lose the in-memory history.
    void EditHistory(string id,Func<ItemProgress,ItemProgress> edit){
        lock(_lock){
            ItemProgress old;
            Progress.TryGetValue(id,out old);
            var copy=old==null?new ItemProgress():new ItemProgress{LastAt=old.LastAt,LastFid=old.LastFid,
                Hidden=old.Hidden,Files=new Dictionary<string,FileProgress>(old.Files)};
            var updated=edit(copy);
            if(updated==null)Progress.Remove(id);else Progress[id]=updated;
            try{PersistProgress();}
            catch{if(old==null)Progress.Remove(id);else Progress[id]=old;throw;}
        }
    }
    internal void SetHidden(string id,bool hidden){
        EditHistory(id,ip=>{ip.Hidden=hidden;return ip;});
    }
    internal void ClearHistory(string id){EditHistory(id,ip=>null);}
    internal void MarkWatched(MediaItem item,MediaFile episode,bool mark){
        EditHistory(item.Id,ip=>{
            long now=JsonHelper.NowMs();
            foreach(var file in item.Files.Where(f=>episode==null||MainViews.SameEpisode(item,f,episode))){
                FileProgress prior;
                if(!ip.Files.TryGetValue(file.Fid,out prior))prior=new FileProgress();
                if(mark)ip.Files[file.Fid]=new FileProgress{Time=prior.Time,Duration=prior.Duration,At=prior.At,Marked=true};
                else if(prior.Marked){
                    if(prior.At==0)ip.Files.Remove(file.Fid);
                    else ip.Files[file.Fid]=new FileProgress{Time=prior.Time,Duration=prior.Duration,At=prior.At};
                }
            }
            if(mark && episode!=null){ip.LastFid=episode.Fid;ip.LastAt=now;}
            if(!mark || string.IsNullOrEmpty(ip.LastFid)){
                var last=ip.Files.OrderByDescending(kv=>kv.Value.At).FirstOrDefault();
                ip.LastFid=last.Key??"";ip.LastAt=last.Value==null?0:last.Value.At;
            }
            return ip.Files.Count==0?null:ip;
        });
    }
 }

 public partial class MainWindow {
    bool historyRefresh;
    internal void RefreshHistory(string message){
        ForgetShelf();
        CancelDetailWarmup();
        if(_mpvHost!=null)_mpvHost.CancelPreparation();
        double offset=_pageScroll.VerticalOffset;
        historyRefresh=true;
        try{RenderCurrentView(false);}finally{historyRefresh=false;}
        _pageScroll.UpdateLayout();
        _pageScroll.ScrollToVerticalOffset(offset);
        ShowToast(message);
    }
 }

 public static partial class MainViews {
    static string EpisodeLabel(MediaItem item,MediaFile file){
        return "第 "+SeasonOf(item,file)+" 季 · 第 "+file.Episode+" 集";
    }
    internal static bool SameEpisode(MediaItem item,MediaFile a,MediaFile b){
        return a.Fid==b.Fid || (a.Episode.HasValue && a.Episode==b.Episode && SeasonOf(item,a)==SeasonOf(item,b));
    }
    static IEnumerable<MediaFile> Sequence(MediaItem item,MediaFile current){
        var preferred=item.Files.Where(x=>x.Episode.HasValue && string.Equals(x.Provider??"quark",current.Provider??"quark",StringComparison.OrdinalIgnoreCase))
            .ToLookup(x=>Tuple.Create(SeasonOf(item,x),x.Episode.Value));
        var order=item.GetDisplayFiles("all").Where(x=>x.Episode.HasValue).OrderBy(x=>SeasonOf(item,x)).ThenBy(x=>x.Episode);
        foreach(var row in order){
            var source=preferred[Tuple.Create(SeasonOf(item,row),row.Episode.Value)].FirstOrDefault();
            yield return source??row;
        }
    }
    internal static MediaFile Adjacent(MediaItem item,MediaFile current,int direction){
        if(item==null||current==null||item.Kind!="tv"||!current.Episode.HasValue)return null;
        var list=Sequence(item,current).ToList();
        int index=list.FindIndex(x=>SameEpisode(item,x,current));
        int target=index+direction;
        return index<0||target<0||target>=list.Count?null:list[target];
    }
    static MediaFile NextUnfinished(MediaItem item,ItemProgress ip,string currentId){
        var current=item.Files.Find(f=>f.Fid==currentId);
        if(current==null||!current.Episode.HasValue)return null;
        var played=item.Files.Where(x=>x.Episode.HasValue && ip.Files.ContainsKey(x.Fid)).ToLookup(x=>Tuple.Create(SeasonOf(item,x),x.Episode.Value));
        foreach(var next in Sequence(item,current).SkipWhile(x=>!SameEpisode(item,x,current)).Skip(1)){
            var copies=played[Tuple.Create(SeasonOf(item,next),next.Episode.Value)];
            if(copies.Any(x=>ip.Files[x.Fid].Done))continue;
            return copies.OrderByDescending(x=>ip.Files[x.Fid].At).FirstOrDefault(x=>ip.Files[x.Fid].Resumable)??next;
        }
        return null;
    }
    static void ChangeHistory(FrameworkElement owner,Action apply,string message){
        var win=Window.GetWindow(owner) as MainWindow;
        try{apply();}
        catch(Exception){MessageBox.Show("无法保存观看记录，请检查可用空间和目录权限。","RIALTO");return;}
        if(win!=null)win.RefreshHistory(message);
    }
    static void EpisodeOptions(FrameworkElement owner,AppStore store,MediaItem item,MediaFile file,Action<string,Action> add){
        var p=store.GetFileProgress(item.Id,file.Fid);
        if(p!=null && p.Done && !p.Marked)return;
        bool mark=p==null||!p.Marked;
        add(mark?"标记本集已看完":"撤销本集看完标记",()=>ChangeHistory(owner,
            ()=>store.MarkWatched(item,file,mark),mark?"本集已看完":"已撤销本集标记"));
    }
    static void HistoryOptions(FrameworkElement owner,AppStore store,MediaItem item,ResumeSummary resume,Action<string,Action> add){
        if(resume!=null){
            bool hidden=store.IsHidden(item.Id);
            add(hidden?"恢复到继续观看":"移出继续观看",()=>ChangeHistory(owner,()=>store.SetHidden(item.Id,!hidden),
                hidden?"已恢复到继续观看":"已移出，保留观看进度"));
            if(item.Kind=="tv"){
                var episode=item.Files.Find(x=>x.Fid==resume.Fid);
                if(episode!=null && episode.Episode.HasValue)EpisodeOptions(owner,store,item,episode,add);
            }
        }
        if(item.Files.Count==0)return;
        bool tv=item.Kind=="tv";
        bool done=WatchState(item,store)=="已看完";
        bool manual=item.Files.Any(x=>{var p=store.GetFileProgress(item.Id,x.Fid);return p!=null && p.Marked;});
        if(!done || manual){
            string title=done?"撤销看完标记":tv?"标记全剧已看完":"标记已看完";
            add(title,()=>ChangeHistory(owner,()=>store.MarkWatched(item,null,!done),done?"已撤销看完标记":"已标记看完"));
        }
        lock(store.SyncLock)if(!store.Progress.ContainsKey(item.Id))return;
        add(tv?"清除本剧观看记录":"清除本片观看记录",delegate{
            string question="清除《"+item.DisplayTitle+"》"+(tv?"所有季集":"所有片源")+"的观看进度和看完标记？\n\n保留片库文件。此操作无法撤销。";
            if(MessageBox.Show(Window.GetWindow(owner),question,"清除观看记录",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes)
                ChangeHistory(owner,()=>store.ClearHistory(item.Id),"已清除本作品的观看记录");
        });
    }
    static Popup ActionPopup(FrameworkElement owner,Action<Action<string,Action>> fill){
        var menu=new StackPanel{Margin=new Thickness(8)};
        var pop=new Popup{PlacementTarget=owner,Placement=PlacementMode.MousePoint,StaysOpen=false,AllowsTransparency=true,
            Child=new Border{Child=menu,CornerRadius=new CornerRadius(17),Background=Liquid.Panel,BorderBrush=Liquid.Rim,BorderThickness=new Thickness(1)}};
        fill((text,action)=>{
            var b=CinemaTheme.CreateGlassButton(text,null,35,13);
            b.Margin=new Thickness(2);
            b.Click+=delegate{pop.IsOpen=false;action();};menu.Children.Add(b);
        });
        if(menu.Children.Count==0)return null;
        owner.Unloaded+=delegate{pop.IsOpen=false;};
        menu.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape){pop.IsOpen=false;e.Handled=true;}};
        pop.Opened+=delegate{((Button)menu.Children[0]).Focus();};
        return pop;
    }
    static void AttachEpisodeMenu(Button tile,AppStore store,MediaItem item,MediaFile file){
        if(!file.Episode.HasValue)return;
        Popup popup=null;
        tile.MouseRightButtonUp+=(s,e)=>{
            if(popup==null)popup=ActionPopup(tile,add=>EpisodeOptions(tile,store,item,file,add));
            if(popup!=null){e.Handled=true;popup.IsOpen=true;}
        };
    }
    static void AddHistoryMenu(Grid host,AppStore store,MediaItem item,ResumeSummary resume,Button info){
        var more=CinemaTheme.CreateGlassButton("•••",null,30,12);
        more.Width=36;more.Padding=new Thickness(0);more.ToolTip="管理观看记录";
        more.HorizontalAlignment=HorizontalAlignment.Right;more.VerticalAlignment=VerticalAlignment.Top;
        more.Margin=new Thickness(0,8,46,0);
        more.Background=new SolidColorBrush(Color.FromArgb(190,16,16,16));
        more.SetBinding(UIElement.OpacityProperty,new System.Windows.Data.Binding("Opacity"){Source=info});
        host.Children.Add(more);
        var popup=ActionPopup(host,add=>HistoryOptions(host,store,item,resume,add));
        host.MouseRightButtonUp+=(s,e)=>{e.Handled=true;popup.PlacementTarget=host;popup.Placement=PlacementMode.MousePoint;popup.IsOpen=true;};
        more.Click+=(s,e)=>{e.Handled=true;popup.PlacementTarget=more;popup.Placement=PlacementMode.Bottom;popup.IsOpen=true;};
    }
 }
}
