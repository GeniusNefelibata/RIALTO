using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Rialto
{
    // One record per history entry. Never retain controls, images or callbacks here.
    public sealed class BrowseMemory
    {
        internal string Kind, Genre, Decade, Country, Quality, Status, Sort;
        internal string Provider="all";
        internal int? Season;
        internal string PlayedFid;
        internal bool Story, Cast;
    }

    internal sealed class EpisodeSection : StackPanel
    {
        internal bool Waiting=true;
        internal Action Ready;
        internal void FinishLayout(){
            Waiting=false;
            var ready=Ready;
            Ready=null;
            if(ready!=null)ready();
        }
    }

    public partial class MainWindow
    {
        BrowseMemory _browse=new BrowseMemory();
        BrowseMemory _shelfMemory;
        int _restoreId;

        // Traverse content containers only. Skip card internals and control templates.
        static IEnumerable<FrameworkElement> Landmarks(FrameworkElement node)
        {
            if(node==null || node.Visibility==Visibility.Collapsed)yield break;
            if(node is EpisodeSection)yield return node;
            if(!string.IsNullOrEmpty(node.Uid)){
                yield return node;
                yield break;
            }
            var panel=node as Panel;
            if(panel!=null){
                foreach(UIElement child in panel.Children)
                    foreach(var mark in Landmarks(child as FrameworkElement))yield return mark;
            }else if(node is ContentControl && !(node is Button)){
                foreach(var mark in Landmarks(((ContentControl)node).Content as FrameworkElement))yield return mark;
            }
        }

        void CapturePosition(Visit visit)
        {
            var page=_pageHost.Content as FrameworkElement;
            if(page==null || !page.IsLoaded)return;
            visit.Width=_pageScroll.ViewportWidth;
            visit.Height=_pageScroll.ViewportHeight;
            foreach(var mark in Landmarks(page)){
                if(mark is EpisodeSection)continue;
                var row=mark as ScrollViewer;
                bool chosen=mark.IsKeyboardFocusWithin || (_card!=null && mark.IsAncestorOf(_card));
                if(row!=null){
                    visit.Rows[row.Uid]=row.HorizontalOffset;
                    foreach(FrameworkElement card in ((Panel)row.Content).Children){
                        if(card.IsKeyboardFocusWithin || card==_card || (_card!=null && card.IsAncestorOf(_card))){
                            visit.Focus=row.Uid+"/"+card.Uid;
                            break;
                        }
                    }
                }else if(chosen)visit.Focus=mark.Uid;
                if(visit.Anchor!=null && !chosen)continue;
                double y=mark.TranslatePoint(new Point(),_pageScroll).Y;
                if(y+mark.ActualHeight<120 || y>=visit.Height)continue;
                visit.Anchor=mark.Uid;
                visit.Inset=y;
            }
        }

        void ReturnFromPlayback(string itemId, string fid)
        {
            var item = _route=="detail" && _detailItemId==itemId && !string.IsNullOrEmpty(fid)
                ? _store.GetLibrarySnapshot().Find(x=>x.Id==itemId && x.Kind=="tv") : null;
            var file = item==null ? null : item.Files.Find(f=>f.Fid==fid && f.Episode.HasValue);
            Visit visit = null;
            if(file!=null){
                _browse.PlayedFid=file.Fid;
                _browse.Season=MainViews.SeasonOf(item,file);
                if(_browse.Provider!="all" && !item.GetDisplayFiles(_browse.Provider).Contains(file))
                    _browse.Provider="all";
                visit=new Visit { Anchor=MainViews.EpisodeKey(item,file), Inset=174 };
            }
            ForgetShelf();
            RenderCurrentView(false);
            if(visit!=null)RestorePosition(visit,true);
        }

        void RestorePosition(Visit visit, bool locateEpisode=false)
        {
            ResetPageScroll();
            _pageScroll.ScrollToVerticalOffset(visit.Y);
            int ticket=++_restoreId;
            var page=_pageHost.Content as FrameworkElement;
            if(page==null)return;
            Action apply=null;
            apply=delegate{
                if(ticket!=_restoreId || page!=_pageHost.Content || _playerOpen || !page.IsLoaded)return;
                double y=visit.Y;
                bool resized=Math.Abs(visit.Width-_pageScroll.ViewportWidth)>1 ||
                             Math.Abs(visit.Height-_pageScroll.ViewportHeight)>1;
                FrameworkElement focus=null;
                foreach(var mark in Landmarks(page)){
                    var episodes=mark as EpisodeSection;
                    if(episodes!=null){
                        if(episodes.Waiting && visit.Anchor!=null && visit.Anchor.StartsWith("episode:"))
                            episodes.Ready=()=>Dispatcher.BeginInvoke(DispatcherPriority.Loaded,apply);
                        continue;
                    }
                    var row=mark as ScrollViewer;
                    if(row!=null){
                        double x;
                        if(!visit.Rows.TryGetValue(row.Uid,out x))continue;
                        foreach(FrameworkElement card in ((Panel)row.Content).Children){
                            if(visit.Focus!=row.Uid+"/"+card.Uid)continue;
                            focus=card;
                            if(resized){
                                double left=card.TranslatePoint(new Point(),row).X+row.HorizontalOffset;
                                x=Math.Min(left,Math.Max(x,left+card.ActualWidth-row.ViewportWidth));
                            }
                            break;
                        }
                        row.ScrollToHorizontalOffset(x);
                    }
                    if(mark.Uid==visit.Focus)focus=mark;
                    if(mark.Uid==visit.Anchor && (locateEpisode || visit.Y>0) && (resized || mark.Uid.StartsWith("episode:"))){
                        var inset=Math.Min(visit.Inset,Math.Max(100,_pageScroll.ViewportHeight-100));
                        y=mark.TranslatePoint(new Point(),_pageScroll).Y+_pageScroll.VerticalOffset-inset;
                    }
                }
                if(focus!=null && focus.Focusable && focus.IsVisible && IsActive &&
                   !_searchBox.IsKeyboardFocusWithin && _films==null)focus.Focus();
                _pageScroll.ScrollToVerticalOffset(Math.Max(0,y));
            };
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,apply);
        }
    }
}
