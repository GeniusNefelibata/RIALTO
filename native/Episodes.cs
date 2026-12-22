using System;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Rialto
{
    public static partial class MainViews
    {
        internal static string EpisodeKey(MediaItem item, MediaFile file)
        {
            return "episode:"+SeasonOf(item,file)+":"+file.Episode;
        }

        internal static int SeasonOf(MediaItem item, MediaFile file)
        {
            return file.Season ?? item.Season ?? 1;
        }

        static bool EpisodeDone(FileProgress p)
        {
            return p != null && p.Done;
        }

        static FrameworkElement BuildEpisodeSection(MediaItem item, AppStore store, Action<MediaItem,string> onPlay, BrowseMemory memory)
        {
            string folder=EpisodeCatalog.Folder(store,item);
            var entries=new Dictionary<string,EpisodeInfo>();
            bool prefer=store.GetPrefStr("episodeLayout","still")=="still", cards=false;
            var panel = new EpisodeSection { Margin = new Thickness(0,4,0,24) };
            ItemProgress history;
            lock (store.SyncLock) store.Progress.TryGetValue(item.Id, out history);
            var last = history == null ? null : item.Files.FirstOrDefault(f => f.Fid == history.LastFid);
            var nextResume=PrimaryResume(item,store);
            if(nextResume!=null)last=item.Files.FirstOrDefault(f=>f.Fid==nextResume.Fid);
            bool upcoming=nextResume!=null && nextResume.UpNext;
            // The play button follows resume history. The return marker follows the last displayed episode.
            var played=string.IsNullOrEmpty(memory.PlayedFid)?null:item.Files.Find(f=>f.Fid==memory.PlayedFid);
            var selected=played??last;
            int season = last == null ? item.Files.Select(f => SeasonOf(item,f)).DefaultIfEmpty(1).Min() : SeasonOf(item,last);
            season=memory.Season??season;
            string provider=item.HasMultipleProviders?memory.Provider:"all";
            if(provider!="all" && item.GetDisplayFiles(provider).Count==0)provider="all";
            var header = new DockPanel { LastChildFill = false };
            var title = Heading("选集播放");
            title.VerticalAlignment = VerticalAlignment.Center;
            title.Margin = new Thickness(0,0,16,0);
            header.Children.Add(title);
            var count = new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Foreground = CinemaTheme.MutedBrush };
            header.Children.Add(count);
            panel.Children.Add(header);
            var providers = new WrapPanel { Margin = new Thickness(0,10,0,0) };
            if (item.HasMultipleProviders) panel.Children.Add(providers);
            var seasons = new WrapPanel { Margin = new Thickness(0,15,0,8) };
            panel.Children.Add(seasons);
            var tiles = new UniformGrid { Columns = 6, Margin = new Thickness(-8,0,-8,0) };
            Action resize = delegate {
                int cols = Math.Max(1,Math.Min(cards?5:10,(int)(tiles.ActualWidth / (cards?264:132))));
                if (tiles.Columns != cols) tiles.Columns = cols;
            };
            tiles.SizeChanged+=delegate{resize();};
            panel.Children.Add(tiles);
            var credit=Liquid.Text("单集资料与剧照  ·  TVmaze     中文简介  ·  TMDB / 本地",11,CinemaTheme.MutedBrush,FontWeights.Normal);
            credit.Margin=new Thickness(0,0,0,10);
            credit.ToolTip="TVmaze  ·  CC BY-SA\n时长优先采用播放器实测值，其余为资料源参考时长";
            credit.Cursor=Cursors.Hand;
            credit.MouseLeftButtonUp+=delegate{try{System.Diagnostics.Process.Start("https://www.tvmaze.com/");}catch{}};
            panel.Children.Add(credit);

            Action render = null;
            render = delegate {
                var files = item.GetDisplayFiles(provider);
                // Keep the actual resumed copy in automatic mode when another provider wins the quality ranking.
                if (last != null && provider == "all" && last.Episode.HasValue && !files.Contains(last)) {
                    int match = files.FindIndex(f => f.Episode == last.Episode && SeasonOf(item,f) == SeasonOf(item,last));
                    var p = store.GetFileProgress(item.Id,last.Fid);
                    if (match >= 0 && (upcoming || (p != null && p.Resumable))) files[match] = last;
                }

                if(played!=null && provider=="all" && !files.Contains(played)){
                    int match=files.FindIndex(f=>f.Episode==played.Episode && SeasonOf(item,f)==SeasonOf(item,played));
                    if(match>=0)files[match]=played;
                }
                if(provider=="all")SourceChoice.Episodes(item,store,files);
                var available = files.Select(f => SeasonOf(item,f)).Distinct().OrderBy(n => n).ToList();
                if (available.Count > 0 && !available.Contains(season)) season = available[0];
                memory.Season=season;memory.Provider=provider;
                var episodes = files.Where(f => SeasonOf(item,f)==season).OrderBy(f => f.Episode ?? 0).ToList();
                int done = episodes.Count(f => EpisodeDone(store.GetFileProgress(item.Id,f.Fid)));
                count.Text = "第 " + season + " 季   ·   共 " + episodes.Count + " 集" + (done > 0 ? "   ·   已看完 " + done + " 集" : "");
                while (header.Children.Count > 2) header.Children.RemoveAt(2);
                if (last != null && last.Episode.HasValue && (provider == "all" || files.Contains(last))) {
                    var p = store.GetFileProgress(item.Id,last.Fid);
                    if (upcoming || (p != null && p.Resumable)) {
                        var resume = CinemaTheme.CreateGlassButton((upcoming?"接着看   ":"续播   ")+EpisodeLabel(item,last),"play",32,13);
                        DockPanel.SetDock(resume,Dock.Right);
                        resume.Click += delegate { if (onPlay != null) onPlay(item,last.Fid); };
                        header.Children.Add(resume);
                    }
                }
                providers.Children.Clear();
                if (item.HasMultipleProviders) {
                    foreach (string key in new[]{"all","quark","115"}) {
                        string choice = key;
                        string label = key=="all" ? "自动选择" : key=="115" ? "115 网盘" : "夸克网盘";
                        var button = provider==choice ? CinemaTheme.CreateIvoryButton(label,null,28,12) : CinemaTheme.CreateGlassButton(label,null,28,12);
                        button.Margin = new Thickness(0,0,8,0);
                        button.Uid="provider:"+choice;
                        button.Click += delegate { provider=choice; render(); };
                        providers.Children.Add(button);
                    }
                }
                seasons.Children.Clear();
                foreach (int n in available) {
                    if (available.Count == 1) break;
                    int choice=n;
                    string label = "第 " + n + " 季";
                    var tab = season==n ? CinemaTheme.CreateIvoryButton(label,null,32,13) : CinemaTheme.CreateGlassButton(label,null,32,13);
                    tab.Tag = n;tab.Uid="season:"+n;
                    tab.Margin = new Thickness(0,0,9,6);
                    tab.Click += delegate { season=choice; render(); };
                    seasons.Children.Add(tab);
                }
                bool availableArt=episodes.Any(f=>entries.ContainsKey(season+"-"+f.Episode));
                cards=availableArt && prefer;
                credit.Visibility=cards?Visibility.Visible:Visibility.Collapsed;
                if(availableArt){
                    var toggle=CinemaTheme.CreateGlassButton(cards?"精简选集":"剧照选集",null,32,13);
                    toggle.Tag="layout";toggle.Margin=new Thickness(0,0,10,0);
                    DockPanel.SetDock(toggle,Dock.Right);
                    toggle.Click+=delegate{prefer=!prefer;store.SavePref("episodeLayout",prefer?"still":"compact");render();};
                    header.Children.Add(toggle);
                }
                tiles.Children.Clear();
                resize();
                foreach(var f in episodes){
                    EpisodeInfo info;
                    entries.TryGetValue(season+"-"+f.Episode,out info);
                    var p=store.GetFileProgress(item.Id,f.Fid);
                    bool current=selected!=null && (f==selected || (f.Episode.HasValue &&
                        f.Episode==selected.Episode && season==SeasonOf(item,selected)));
                    bool next=upcoming && f==last && played!=f;
                    var tile=cards?StillTile(item,f,p,current,onPlay,info,folder,next):EpisodeTile(item,f,p,current,onPlay,next);
                    tile.Uid=EpisodeKey(item,f);
                    var hoveredFile = f;
                    tile.MouseEnter += delegate { var mw = Window.GetWindow(tile) as MainWindow; if (mw != null) mw.ScheduleHoverPrewarm(item, hoveredFile.Fid); };
                    tile.MouseLeave += delegate { var mw = Window.GetWindow(tile) as MainWindow; if (mw != null) mw.CancelHoverPrewarm(); };
                    AttachEpisodeMenu(tile,store,item,f);
                    tiles.Children.Add(tile);
                }
            };
            int generation=0;
            Action refresh=async delegate {
                int id=++generation;
                var data=await Task.Run(()=>EpisodeCatalog.ReadForDisplay(folder)
                    .Where(e=>e!=null)
                    .GroupBy(e=>e.Key).ToDictionary(g=>g.Key,g=>g.First()));
                if(id!=generation || !panel.IsLoaded || EpisodeCatalog.Playing)return;
                bool update=data.Any(kv=>kv.Value.Season==season && (!entries.ContainsKey(kv.Key) || entries[kv.Key].Summary!=kv.Value.Summary || entries[kv.Key].Width!=kv.Value.Width));
                entries=data;
                if(update)render();
                panel.FinishLayout();
            };
            Action<string> changed=path=>{if(path==null || folder==path)panel.Dispatcher.BeginInvoke(refresh);};
            panel.Loaded+=delegate{EpisodeCatalog.Changed+=changed;refresh();};
            panel.Unloaded+=delegate{panel.Ready=null;++generation;EpisodeCatalog.Changed-=changed;};
            render();
            return panel;
        }

        static Button EpisodeTile(MediaItem item, MediaFile f, FileProgress p, bool last, Action<MediaItem,string> play, bool next)
        {
            bool done=EpisodeDone(p), active=!done && p!=null && p.Time>20;
            double fraction = active && p.Duration>0 ? Math.Min(1,p.Time/p.Duration) : 0;
            var label = f.Episode.HasValue ? f.Episode.Value.ToString("00") : "—";
            var quality = f.Quality == null ? "" : f.Quality.Resolution;
            if (string.IsNullOrEmpty(quality)) quality=(f.Ext??"").ToUpperInvariant();
            var state = done ? "已看完" : active ? (fraction>0 ? Math.Min(99,(int)(100*fraction))+"%" : "观看中") : next ? "接着看" : last ? "上次观看" : "";
            var content = new Grid { Margin=new Thickness(12,8,12,8) };
            content.Children.Add(new TextBlock { Text=label,FontSize=19,FontWeight=FontWeights.SemiBold,
                Foreground=last ? CinemaTheme.AccentBrush : CinemaTheme.TextBrush });
            if (last || done) {
                var mark=CinemaTheme.MakeIcon(done?"check":"play",13,done?CinemaTheme.GreenBrush:CinemaTheme.AccentBrush);
                mark.HorizontalAlignment=HorizontalAlignment.Right;
                mark.VerticalAlignment=VerticalAlignment.Top;
                mark.Margin=new Thickness(0,6,0,0);
                content.Children.Add(mark);
            }
            var info = new DockPanel { VerticalAlignment=VerticalAlignment.Bottom, Margin=new Thickness(0,0,0,4) };
            var right = new TextBlock { Text=state.Length>0?state:JsonHelper.FormatBytes(f.Size),FontSize=11,
                Foreground=active?CinemaTheme.AccentBrush:CinemaTheme.MutedBrush };
            DockPanel.SetDock(right,Dock.Right);
            info.Children.Add(right);
            info.Children.Add(new TextBlock { Text=quality,FontSize=11,Foreground=CinemaTheme.MutedBrush,TextTrimming=TextTrimming.CharacterEllipsis });
            content.Children.Add(info);
            if (active && fraction>0) {
                var bar = new Grid { Height=3,VerticalAlignment=VerticalAlignment.Bottom,Background=CinemaTheme.LineStrongBrush };
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(fraction,GridUnitType.Star) });
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(1-fraction,GridUnitType.Star) });
                bar.Children.Add(new Border { Background=CinemaTheme.AccentBrush,CornerRadius=new CornerRadius(2) });
                content.Children.Add(bar);
            }
            var shift=new TranslateTransform();
            var button=new Button { Content=content,Tag=f.Fid,Height=74,Margin=new Thickness(5),Padding=new Thickness(0),
                HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Stretch,
                Template=CinemaTheme.RoundedButtonTemplate(13),Cursor=Cursors.Hand,RenderTransform=shift,BorderThickness=new Thickness(1) };
            System.Windows.Automation.AutomationProperties.SetName(button,"第 "+label+" 集 "+state);
            Action paint=delegate {
                bool hot=button.IsMouseOver || button.IsKeyboardFocusWithin;
                button.Background=hot ? CinemaTheme.Surface2Brush : last ? CinemaTheme.AccentSoftBrush : CinemaTheme.BgElevBrush;
                button.BorderBrush=hot || last ? CinemaTheme.AccentBorderBrush : CinemaTheme.LineBrush;
                if (SystemParameters.ClientAreaAnimation && shift.Y!=(hot?-2:0))
                    shift.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(hot?-2:0,TimeSpan.FromMilliseconds(135)));
            };
            paint();
            button.MouseEnter+=delegate{paint();};
            button.MouseLeave+=delegate{paint();};
            button.IsKeyboardFocusWithinChanged+=delegate{paint();};
            button.Click+=delegate { if (play!=null) play(item,f.Fid); };
            return button;
        }
    }
}
