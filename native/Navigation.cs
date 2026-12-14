using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;

namespace Rialto {
 public partial class MainWindow {
    // Keep identity and scroll offsets, never a stack of WPF trees or 4K images.
    bool _replaying;
    sealed class Visit {
        public string Route, Parent, Item, Query, File;
        public double Y,Width,Height,Inset;
        public string Anchor,Focus;
        public BrowseMemory Memory;
        public readonly Dictionary<string,double> Rows=new Dictionary<string,double>();
    }
    readonly List<Visit> _past=new List<Visit>(), _future=new List<Visit>();
    Visit CurrentVisit(){
        var visit=new Visit{Memory=_browse,Route=_route,Parent=_prevRoute,Item=_detailItemId,Query=_searchQuery,Y=_pageScroll.VerticalOffset};
        CapturePosition(visit);
        return visit;
    }
    static void PushVisit(List<Visit> stack,Visit v){
        if(stack.Count>=80)stack.RemoveAt(0);
        stack.Add(v);
    }
    void ResetVisits(){
        _browse=new BrowseMemory();_past.Clear();_future.Clear();ForgetShelf();
        _route="home";_prevRoute="home";_detailItemId="";_searchQuery="";_searchBox.Text="";
        ResetPageScroll();
    }
    void RecordVisit(string route,string item,string query){
        if(_route==route && (route!="detail"||item==_detailItemId) && (route!="search"||query==_searchQuery))return;
        PushVisit(_past,CurrentVisit());_future.Clear();
    }
    internal void RememberPlayback(MediaItem item,MediaFile file){
        if(item!=null&&file!=null)PushVisit(_future,new Visit{Route="player",Item=item.Id,File=file.Fid});
    }
    void BackToShelf(){if(_route=="detail")Travel(false);}
    void Travel(bool forward){
        if(!_authed)return;
        if(_playerOpen){
            if(!forward && _playerOverlay!=null && _playerOverlay.IsVisible)_playerOverlay.SideBack();
            return;
        }
        if(_films!=null){if(!forward)_dismissFilms();return;}
        if(_avatarMenu.Visibility==Visibility.Visible){_avatarMenu.Visibility=Visibility.Collapsed;return;}
        var from=forward?_future:_past;
        var to=forward?_past:_future;
        while(from.Count>0){
            var dest=from[from.Count-1];from.RemoveAt(from.Count-1);
            if(dest.Route=="detail"||dest.Route=="player"){
                var media=_store.GetLibrarySnapshot().FirstOrDefault(i=>i.Id==dest.Item);
                if(media==null)continue;
                if(dest.Route=="player"){
                    if(!media.Files.Any(f=>f.Fid==dest.File))continue;
                    _replaying=true;try{OpenPlayer(media,dest.File);}finally{_replaying=false;}return;
                }
            }
            PushVisit(to,CurrentVisit());
            bool retained=_route=="detail"&&dest.Route==_prevRoute&&_shelf!=null&&dest.Memory==_shelfMemory&&_searchQuery==dest.Query
                && Math.Abs(dest.Width-_pageScroll.ViewportWidth)<1;
            CancelDetailWarmup();
            if(dest.Route=="detail"&&_route!="detail"&&dest.Parent==_route&&_searchQuery==dest.Query){
                _shelfMemory=_browse;_shelf=_pageHost.Content;
            }else if(!retained&&!(dest.Route=="detail"&&_route=="detail"&&dest.Parent==_prevRoute&&dest.Query==_searchQuery))ForgetShelf();
            _browse=dest.Memory;
            _route=dest.Route;_prevRoute=dest.Parent;_detailItemId=dest.Item;
            _searchQuery=dest.Query;_searchBox.Text=_searchQuery;
            BuildNavBar();
            if(retained){
                EndDissolve();_shownRoute=_route;
                StopFly();_pageHost.Content=_shelf;_shelf=null;_shelfMemory=null;AnimatePageEntrance(true);
            }else RenderCurrentView(true);
            _card=null;
            RestorePosition(dest);
            return;
        }
    }
    void SideMouse(object sender,MouseButtonEventArgs e){
        if(e.ChangedButton!=MouseButton.XButton1&&e.ChangedButton!=MouseButton.XButton2)return;
        e.Handled=true;Travel(e.ChangedButton==MouseButton.XButton2);
    }
 }
}
