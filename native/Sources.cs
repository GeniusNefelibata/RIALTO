using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Rialto
{
    internal static class SourceChoice
    {
        public static string Hash(params string[] values)
        {
            foreach(var v in values)
                if(v!=null && Regex.IsMatch(v,@"\A(?:[a-fA-F0-9]{32}|[a-fA-F0-9]{40})\z") && v.Trim('0')!="")
                    return v.ToLowerInvariant();
            return "";
        }

        public static string Slot(MediaItem item,MediaFile f)
        {
            return item.Kind!="tv" ? "film" : f.Episode.HasValue ? "S"+(f.Season??item.Season??1)+"E"+f.Episode : "file"+f.Fid;
        }

        public static string Key(MediaItem item,MediaFile f)
        {
            return "source."+item.Id+"."+Slot(item,f);
        }

        public static string Token(MediaFile f)
        {
            return AppStore.Sha1Short(f.Provider+"|"+f.Fid,32);
        }

        public static MediaFile Resolve(MediaItem item,AppStore store,MediaFile fallback)
        {
            if(fallback==null || store==null || item.Files.Count<2)return fallback;
            string key=Key(item,fallback), pin=store.GetPrefStr(key,"");
            if(pin=="")return fallback;
            return item.Files.Find(x=>Key(item,x)==key && Token(x)==pin)??fallback;
        }

        public static MediaFile Primary(MediaItem item,AppStore store)
        {
            var first=item.Files.FirstOrDefault();
            if(item.Files.Count>1 && item.Kind=="tv" && first.Episode.HasValue)
                first=item.Files.Where(f=>f.Episode==first.Episode && (f.Season??item.Season??1)==(first.Season??item.Season??1)).OrderByDescending(MediaParser.ScoreTvEditionFile).First();
            else if(item.Files.Count>1 && item.Kind!="tv")
                first=item.Files.OrderByDescending(MediaParser.ScoreTvEditionFile).First();
            return Resolve(item,store,first);
        }

        public static List<MediaFile> Episodes(MediaItem item,AppStore store,List<MediaFile> list)
        {
            if(item.Files.Count<=list.Count || store==null)return list;
            var slots=item.Files.ToLookup(f=>Slot(item,f));
            for(int i=0;i<list.Count;i++){
                var pin=store.GetPrefStr(Key(item,list[i]),"");
                if(pin!="")list[i]=slots[Slot(item,list[i])].FirstOrDefault(x=>Token(x)==pin)??list[i];
            }
            return list;
        }

        static string Normal(string name)
        {
            return Regex.Replace((name??"").Trim(),@"(?:\s*(?:\(\d{1,3}\)|（\d{1,3}）|[-_ ]副本|[-_ ]copy))+(?=\.[^.]+$)","",RegexOptions.IgnoreCase);
        }

        public static string Format(MediaFile f)
        {
            var q=f.Quality??new MediaQuality();
            var specs=new List<string>{q.Resolution,q.Source,q.Codec};
            if(Regex.IsMatch(f.Name??"", @"(?i)(?:^|[\W_])(?:dv|dovi|dolby[ ._-]?vision)(?:$|[\W_])"))specs.Add("杜比视界");
            if(q.Hdr)specs.Add("HDR");
            specs.Add((f.Ext??"").TrimStart('.').ToUpperInvariant());
            if(f.Size>0)specs.Add(JsonHelper.FormatBytes(f.Size));
            return string.Join("   ·   ",specs.Where(x=>!string.IsNullOrWhiteSpace(x)));
        }

        // 2 means same file identity or matching digest. 1 is only a candidate.
        public static int Match(MediaFile a,MediaFile b)
        {
            if(a.Provider==b.Provider && !string.IsNullOrEmpty(a.Fid) && a.Fid==b.Fid)return 2;
            if(a.Size<=0 || a.Size!=b.Size)return 0;
            string x=Hash(a.ContentHash),y=Hash(b.ContentHash);
            if(x.Length>0 && x.Length==y.Length)return x==y?2:0;
            return !string.IsNullOrWhiteSpace(a.Name) && string.Equals(Normal(a.Name),Normal(b.Name),StringComparison.OrdinalIgnoreCase)
                && Format(a)==Format(b)?1:0;
        }
    }

    public static partial class MainViews
    {
        public static ResumeSummary PrimaryResume(MediaItem item,AppStore store)
        {
            var r=GetResume(item,store);
            if(r==null || item.Files.Count<2)return r;
            var f=SourceChoice.Resolve(item,store,item.Files.Find(x=>x.Fid==r.Fid));
            if(f==null || f.Fid==r.Fid)return r;
            var p=store.GetFileProgress(item.Id,f.Fid);
            var label=item.Kind=="tv"?EpisodeLabel(item,f):"";
            if(p==null || !p.Resumable)
            {
                if (item.Kind != "tv") return null;
                // If the pinned variant itself is already finished, advance to the next episode instead of replaying it
                if (p != null && p.Done)
                {
                    var eps = MediaParser.CollapseBestEpisodeAcrossProviders(item.Files);
                    int idx = eps.FindIndex(x => (x.Season ?? 1) == (f.Season ?? 1) && x.Episode == f.Episode);
                    if (idx >= 0 && idx + 1 < eps.Count)
                    {
                        var nxt = SourceChoice.Resolve(item, store, eps[idx + 1]) ?? eps[idx + 1];
                        return new ResumeSummary { Fid = nxt.Fid, At = Math.Max(r.At, p.At), UpNext = true, EpLabel = EpisodeLabel(item, nxt) };
                    }
                    return null;
                }
                return new ResumeSummary{Fid=f.Fid,At=r.At,UpNext=true,EpLabel=label};
            }
            return new ResumeSummary{Fid=f.Fid,Time=p.Time,Duration=p.Duration,At=p.At,EpLabel=label,
                Pct=p.Duration>0?Math.Min(99,p.Time/p.Duration*100):0,Mins=Math.Max(1,(int)(p.Time/60)),
                RemainMins=Math.Max(0,(int)Math.Ceiling((p.Duration-p.Time)/60))};
        }

        static FrameworkElement BuildVariantsSection(MediaItem item,AppStore store,Action<MediaItem,string> onPlay,string focusSlot)
        {
            bool tv=item.Kind=="tv";
            var slots=item.Files.Where(f=>!tv || f.Episode.HasValue).GroupBy(f=>SourceChoice.Slot(item,f))
                .Where(g=>g.Count()>1 || store.GetPrefStr(SourceChoice.Key(item,g.First()),"")!="")
                .OrderBy(g=>SeasonOf(item,g.First())).ThenBy(g=>g.First().Episode).ToList();
            if(slots.Count==0)return new Border();
            var panel=new StackPanel();
            var shell=new Border{Child=panel,Margin=new Thickness(0,24,0,16),Padding=new Thickness(20),
                CornerRadius=new CornerRadius(16),Background=Liquid.Glass,BorderBrush=Liquid.Rim,BorderThickness=new Thickness(1)};
            int index=Math.Max(0,slots.FindIndex(g=>g.Key==focusSlot));
            bool expanded=false;
            Action render=null;
            render=delegate{
                panel.Children.Clear();
                var files=slots[index].OrderByDescending(MediaParser.ScoreTvEditionFile).ToList();
                string key=SourceChoice.Key(item,files[0]),pin=store.GetPrefStr(key,"");
                var r=PrimaryResume(item,store);
                var selected=files.Find(x=>SourceChoice.Token(x)==pin);
                var current=selected??files.Find(x=>r!=null && x.Fid==r.Fid)??files[0];
                files.Remove(current);
                files.Insert(0,current);
                var groups=new List<List<MediaFile>>();
                foreach(var f in files){
                    var match=groups.Find(g=>g.All(a=>SourceChoice.Match(a,f)>0));
                    if(match==null)groups.Add(new List<MediaFile>{f});
                    else match.Add(f);
                }
                var head=new DockPanel();
                panel.Children.Add(head);
                Action<string,string,Action> tool=(title,id,click)=>{
                    var b=CinemaTheme.CreateGlassButton(title,null,32,12);
                    b.Tag=id;b.Margin=new Thickness(10,0,0,0);
                    b.Click+=delegate{click();};
                    DockPanel.SetDock(b,Dock.Right);head.Children.Add(b);
                };
                Action<MediaFile> save=f=>{
                    var old=store.GetFileProgress(item.Id,current.Fid);
                    var next=f==null?null:store.GetFileProgress(item.Id,f.Fid);
                    if(old!=null && next!=null && old.Duration>0 && next.Duration>0 && Math.Abs(old.Duration-next.Duration)>60 &&
                        MessageBox.Show("两个版本片长相差超过一分钟。切换后将使用所选版本自己的观看进度，是否继续？","切换默认版本",MessageBoxButton.OKCancel)!=MessageBoxResult.OK)return;
                    store.SavePref(key,f==null?"":SourceChoice.Token(f));
                    var win=Window.GetWindow(shell) as MainWindow;
                    if(win==null)render();
                    else win.RefreshSources(item,slots[index].Key,f==null?"已恢复自动选择":"默认版本已更新，观看进度按文件保留");
                };
                if(pin!="")tool("恢复自动","reset",()=>save(null));
                int extra=files.Count-groups.Count;
                if(extra>0)tool(expanded?"收起重复项":"展开重复项  "+extra,"duplicates",()=>{expanded=!expanded;render();});
                if(tv && slots.Count>1)tool("选择集数  ▾","choose",()=>{
                    var menu=new ContextMenu
                    {
                        Background = new SolidColorBrush(Color.FromArgb(246, 20, 24, 34)),
                        BorderBrush = Liquid.Rim,
                        BorderThickness = new Thickness(1),
                        Foreground = CinemaTheme.TextBrush,
                        Padding = new Thickness(4)
                    };
                    for(int j=0;j<slots.Count;j++){
                        int n=j;
                        var option=new MenuItem
                        {
                            Header=EpisodeLabel(item,slots[n].First()),
                            IsChecked=n==index,
                            Foreground=n==index ? CinemaTheme.Accent2Brush : CinemaTheme.TextBrush,
                            Background=Brushes.Transparent
                        };
                        option.Click+=delegate{index=n;expanded=false;render();};
                        menu.Items.Add(option);
                    }
                    menu.PlacementTarget=head;menu.IsOpen=true;
                });
                var heading=Heading(tv?EpisodeLabel(item,files[0])+"  ·  片源版本":"片源版本");
                heading.Margin=new Thickness(0);heading.VerticalAlignment=VerticalAlignment.Center;head.Children.Add(heading);
                string note=pin!="" && selected==null?"默认片源已失效，已自动选择其他版本":
                    "共 "+files.Count+" 个文件   ·   各版本独立记录观看进度";
                var hint=Liquid.Text(note,12,CinemaTheme.MutedBrush,FontWeights.Normal);
                hint.Margin=new Thickness(0,4,0,4);panel.Children.Add(hint);
                foreach(var g in groups){
                    bool exact=g.All(x=>SourceChoice.Match(x,g[0])==2);
                    foreach(var f in g.Take(expanded?g.Count:1)){
                        var row=new DockPanel();
                        bool active=f==current;
                        panel.Children.Add(new Border{Child=row,CornerRadius=new CornerRadius(11),Padding=new Thickness(14,10,14,10),
                            Margin=new Thickness(f==g[0]?0:24,9,0,0),BorderThickness=new Thickness(1),
                            BorderBrush=active?CinemaTheme.Accent2Brush:Liquid.Rim,Background=Liquid.Glass});
                        var play=CinemaTheme.CreateGlassButton("播放","play",34,13);
                        play.Tag="play:"+f.Fid;play.Margin=new Thickness(10,0,0,0);
                        play.Click+=delegate{if(onPlay!=null)onPlay(item,f.Fid);};
                        DockPanel.SetDock(play,Dock.Right);row.Children.Add(play);
                        if(f!=selected){
                            var set=CinemaTheme.CreateGlassButton("设为默认",null,34,13);
                            set.Tag="pin:"+f.Fid;set.Click+=delegate{save(f);};
                            DockPanel.SetDock(set,Dock.Right);row.Children.Add(set);
                        }
                        var info=new StackPanel{Margin=new Thickness(0,0,12,0),ToolTip=string.IsNullOrEmpty(f.Path)?f.Name:f.Path};
                        row.Children.Add(info);
                        var line=new DockPanel();
                        info.Children.Add(line);
                        line.Children.Add(MakePill(f.Provider=="115"?"115":"夸克",Liquid.Glass,Liquid.Rim,Brushes.White));
                        if(active)line.Children.Add(MakePill(selected!=null?"默认":r!=null && r.Fid==f.Fid?"续播":"自动首选",Liquid.Glass,Liquid.Rim,CinemaTheme.Accent2Brush));
                        if(g.Count>1)line.Children.Add(MakePill((exact?"相同文件":"疑似重复")+" ×"+g.Count,Liquid.Glass,Liquid.Rim,CinemaTheme.MutedBrush));
                        var specs=Liquid.Text(SourceChoice.Format(f),14,Brushes.White,FontWeights.SemiBold);
                        specs.VerticalAlignment=VerticalAlignment.Center;specs.Margin=new Thickness(10,0,0,0);
                        specs.TextTrimming=TextTrimming.CharacterEllipsis;line.Children.Add(specs);
                        var caption=g.Count>1 && expanded ? "文件 "+(g.IndexOf(f)+1)+"   ·   "+(string.IsNullOrEmpty(f.Path)?f.Name:f.Path) : f.Name;
                        var name=Liquid.Text(caption,12,CinemaTheme.MutedBrush,FontWeights.Normal);
                        name.TextTrimming=TextTrimming.CharacterEllipsis;name.Margin=new Thickness(1,5,0,0);info.Children.Add(name);
                    }
                }
            };
            render();
            return shell;
        }
    }

    public partial class MainWindow
    {
        private string sourceFocus;
        internal void RefreshSources(MediaItem item,string slot,string message)
        {
            sourceFocus=slot;
            try { RefreshHistory(message); } finally { sourceFocus=null; }
            PrewarmStreamAsync(item);
        }
    }
}
