using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Rialto {
 internal static partial class Wordmarks {
    static readonly HttpClient http=new HttpClient(new HttpClientHandler{
        AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate,UseCookies=false
    }){Timeout=TimeSpan.FromSeconds(18),MaxResponseContentBufferSize=25165824};
    static readonly SemaphoreSlim gate=new SemaphoreSlim(1);
    static volatile bool _paused;
    internal static void Pause(bool active){_paused=active;}
    static async Task WaitWhilePausedAsync(){while(_paused)await Task.Delay(350);}
    static readonly Dictionary<string,DateTime> pending=new Dictionary<string,DateTime>();
    static event Action<string> Changed;
    static string PathFor(AppStore store,string id){return Path.Combine(store.DataDir,"wordmarks-en",id+".png");}
    static string PathFor(AppStore store,string id,bool preferZh){return Path.Combine(store.DataDir,preferZh?"wordmarks-zh":"wordmarks-en",id+".png");}
    internal static bool IsChineseOrigin(MediaItem item){
        var m=item==null?null:item.Meta;
        if(m==null)return false;
        if(m.Countries!=null && m.Countries.Count>0){
            string primary=(m.Countries[0]??"").Trim();
            if(Regex.IsMatch(primary,@"^(中国大陆|中国香港|中国台湾|中国澳门|中国|香港|台湾|澳门|新加坡|华语|China|Hong Kong|Taiwan|Macau|Singapore)$",RegexOptions.IgnoreCase))
                return true;
            return false;
        }
        string orig=(m.OriginalTitle??"").Trim();
        if(orig.Length>0)return Regex.IsMatch(orig,@"[\u4e00-\u9fff]") && !Regex.IsMatch(orig,@"[A-Za-z]{3}");
        return Regex.IsMatch(m.Title??"",@"[\u4e00-\u9fff]");
    }
    static string Pref(string id){return "wordmark_en_"+id;}
    static bool Enabled(AppStore db){return db.Config.AutoMatch && db.GetPrefStr("autoWordmarks","yes")!="no";}
    static void Notify(string id){var action=Changed;if(action!=null)action(id);}
    internal static void Select(AppStore db,MediaItem item,string mode){
        string id=MainViews.ArtKey(item);
        bool zh=IsChineseOrigin(item);
        db.SavePref(Pref(id),mode==""?"auto":mode);
        Notify(id);
        if(mode==""){ResetWait(PathFor(db,id,zh));Scan(db,new[]{item});}
    }
    internal static void Import(AppStore db,MediaItem item,Window owner){
        var dlg=new Microsoft.Win32.OpenFileDialog{Filter="透明片名图|*.png"};
        if(dlg.ShowDialog(owner)!=true)return;
        try{
            if(new FileInfo(dlg.FileName).Length>12582912 || !Valid(File.ReadAllBytes(dlg.FileName),300,false))
                throw new IOException("请选择宽度至少 300 像素、有透明背景且不超过 12 MB 的 PNG。");
            var file=Path.GetFileName(db.SaveCustomCover("title_"+MainViews.ArtKey(item),dlg.FileName));
            Select(db,item,file);
        }catch(Exception e){MessageBox.Show("无法导入片名图。"+e.Message);}
    }
    // Keep the original text subtree as the instant fallback, including during downloads.
    internal static void Attach(StackPanel parent,FrameworkElement text,AppStore db,MediaItem item,bool home,FrameworkElement hero){
        string id=MainViews.ArtKey(item);
        var img=new Image{Stretch=Stretch.Uniform,HorizontalAlignment=HorizontalAlignment.Left,
            Margin=new Thickness(0,0,0,home?0:24),ToolTip=item.DisplayTitle,Visibility=Visibility.Collapsed};
        System.Windows.Automation.AutomationProperties.SetName(img,item.DisplayTitle??"");
        RenderOptions.SetBitmapScalingMode(img,BitmapScalingMode.HighQuality);
        parent.Children.Add(img);
        Action size=delegate{
            if(img.Source==null)return;
            double h=Math.Max(432,hero.ActualHeight);
            double cap=Math.Min(206,Math.Max(106,h-350));
            double ratio=img.Source.Width/img.Source.Height;
            if(home){
                // Keep the mark above the controls, including on short laptop screens.
                double available=Math.Max(320,Math.Min(1480,hero.ActualWidth-116)*.46);
                double height=Math.Min(220,Math.Min(h*.33,h-281));
                double target=ratio>=6?Math.Min(630,available):Math.Min(530,Math.Sqrt(66000*ratio));
                img.Width=Math.Min(Math.Min(target,available),height*ratio);
            }else{
                double w=ratio>=6?566:Math.Min(520,Math.Sqrt(62500*ratio));
                img.Width=Math.Min(Math.Min(w,Math.Max(300,hero.ActualWidth*.42)),cap*ratio);
            }
        };
        Action<string> update=delegate(string key){
            if(key!=id)return;
            string mode=db.GetPrefStr(Pref(id),"");
            bool zh=IsChineseOrigin(item);
            string path=PathFor(db,id,zh);
            if(zh && !File.Exists(path) && File.Exists(PathFor(db,id,false)))path=PathFor(db,id,false);
            if(mode.StartsWith("custom_")){
                var custom=Path.Combine(db.CoverDir,Path.GetFileName(mode));
                if(File.Exists(custom))path=custom;
            }
            img.Source=mode=="text"?null:ImageCache.LoadLocal(path,-1536);
            bool ok=img.Source!=null;
            size();img.Visibility=ok?Visibility.Visible:Visibility.Collapsed;
            text.Visibility=ok?Visibility.Collapsed:Visibility.Visible;
            if(!home && ok && Liquid.Motion)img.BeginAnimation(UIElement.OpacityProperty,Liquid.Between(0,1,260));
        };
        SizeChangedEventHandler resize=delegate{size();};
        parent.Loaded+=delegate{Changed+=update;hero.SizeChanged+=resize;update(id);};
        parent.Unloaded+=delegate{Changed-=update;hero.SizeChanged-=resize;};
    }
    internal static string Find(string html,string kind,string title,int year){
        return ArtworkLookup.Find(html,kind,new[]{title},year,null);
    }
    internal static IEnumerable<string> Candidates(string html){return Candidates(html,false);}
    internal static IEnumerable<string> Candidates(string html,bool chinese){
        if(chinese){
            var matches=Regex.Matches(html,@"data-image-url=""(https://image\.tmdb\.org/t/p/original/\w+\.png)"" data-image-width=""(\d{1,5})"" data-image-height=""(\d{1,5})"" data-language=""(zh(?:-[a-zA-Z]+)?|cn)""",RegexOptions.IgnoreCase,TimeSpan.FromSeconds(2));
            return matches.Cast<Match>().Select(m=>new{Url=m.Groups[1].Value,W=int.Parse(m.Groups[2].Value),H=int.Parse(m.Groups[3].Value),Lang=m.Groups[4].Value})
              .Where(x=>x.W>=300 && x.W<=8500 && x.H>=60 && x.H<=4500 && (long)x.W*x.H<18000000)
              .OrderByDescending(x=>string.Equals(x.Lang,"zh-CN",StringComparison.OrdinalIgnoreCase))
              .ThenByDescending(x=>string.Equals(x.Lang,"zh",StringComparison.OrdinalIgnoreCase)||string.Equals(x.Lang,"cn",StringComparison.OrdinalIgnoreCase))
              .ThenByDescending(x=>x.W>=420)
              .ThenByDescending(x=>x.W>x.H*1.25)
              .ThenByDescending(x=>x.W).Select(x=>x.Url).Take(6);
        }
        var enMatches=Regex.Matches(html,@"data-image-url=""(https://image\.tmdb\.org/t/p/original/\w+\.png)"" data-image-width=""(\d{1,5})"" data-image-height=""(\d{1,5})"" data-language=""(en(?:-[a-zA-Z]+)?)""",RegexOptions.None,TimeSpan.FromSeconds(2));
        return enMatches.Cast<Match>().Select(m=>new{Url=m.Groups[1].Value,W=int.Parse(m.Groups[2].Value),H=int.Parse(m.Groups[3].Value),Lang=m.Groups[4].Value})
          .Where(x=>x.W>=720 && x.W<=8500 && x.H>=90 && x.H<=4500 && (long)x.W*x.H<18000000)
          .OrderByDescending(x=>x.Lang=="en-US").ThenByDescending(x=>x.W>=900)
          .ThenByDescending(x=>x.W>x.H*1.6).ThenByDescending(x=>x.W).Select(x=>x.Url).Take(5);
    }
    internal static bool Valid(byte[] bytes,int minWidth){return Valid(bytes,minWidth,minWidth>=500);}
    internal static bool Valid(byte[] bytes,int minWidth,bool checkLight){
        using(var stream=new MemoryStream(bytes)){
            var f=new PngBitmapDecoder(stream,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnDemand).Frames[0];
            if(f.PixelWidth<minWidth || f.PixelHeight<60 || (long)f.PixelWidth*f.PixelHeight>18000000)return false;
            var mini=new TransformedBitmap(f,new ScaleTransform(96.0/f.PixelWidth,64.0/f.PixelHeight));
            var pixels=new FormatConvertedBitmap(mini,PixelFormats.Bgra32,null,0);
            int stride=pixels.PixelWidth*4;
            byte[] p=new byte[stride*pixels.PixelHeight];pixels.CopyPixels(p,stride,0);
            int clear=0,ink=0,light=0;
            for(int k=0;k<p.Length;k+=4){
                if(p[k+3]<40)clear++;
                if(p[k+3]>110){ink++;if(Math.Max(p[k],Math.Max(p[k+1],p[k+2]))>95)light++;}
            }
            return clear>60 && ink>45 && (!checkLight || light>ink/2);
        }
    }
    // The UI dispatcher owns the queue. Only public metadata reaches the search endpoint.
    static readonly Dictionary<string,string> resolved=new Dictionary<string,string>();
    static bool Due(string path){
        DateTime next;
        return !File.Exists(path) && (!pending.TryGetValue(path,out next) || next<=DateTime.UtcNow);
    }
    internal static bool Publish(string path,byte[] bytes){
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            File.WriteAllBytes(tmp,bytes);
            if(File.Exists(path))return false;
            File.Move(tmp,path);
            return true;
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    static async Task<bool> DownloadLogo(AppStore db,string path,string resource,bool preferZh){
        if(preferZh){
            try{
                var zhHtml=await http.GetStringAsync(resource+"/images/logos?image_language=zh");
                foreach(var url in Candidates(zhHtml,true)){
                    if(!Enabled(db))return false;
                    byte[] bytes;
                    try{bytes=await http.GetByteArrayAsync(url);if(!Valid(bytes,300,true))continue;}catch{continue;}
                    return Enabled(db) && Publish(path,bytes);
                }
            }catch{}
        }
        var html=await http.GetStringAsync(resource+"/images/logos?image_language=en");
        foreach(var url in Candidates(html,false)){
            if(!Enabled(db))return false;
            byte[] bytes;
            try{bytes=await http.GetByteArrayAsync(url);if(!Valid(bytes,720,true))continue;}catch{continue;}
            return Enabled(db) && Publish(path,bytes);
        }
        return false;
    }
    internal static void RetryStill(AppStore db,MediaItem item){
        var path=UhdArt.PathFor(db,MainViews.ArtKey(item));
        ResetWait(path);
        Scan(db,new[]{item});
    }
    internal static string[] Titles(string original,string title,string kind){return new[]{original,title}.Where(x=>!string.IsNullOrWhiteSpace(x)&&x.Length<160)
                .Select(x=>kind=="tv"?Regex.Replace(x,@"\s*(Season\s*\d+|第[一二三四五六七八九十\d]+季)$","",RegexOptions.IgnoreCase).Trim():x.Trim())
                .Where(x=>x.Length>0).Distinct().ToArray();}
    internal static void Scan(AppStore db,IEnumerable<MediaItem> items){
        bool logos=Enabled(db), backgrounds=UhdArt.Enabled(db);
        if(!logos && !backgrounds)return;
        foreach(var item in items){
            var m=item.Meta;if(m==null || !Regex.IsMatch(m.DoubanId??"",@"^(my_|tt)?\d+$"))continue;
            bool preferZh=IsChineseOrigin(item);
            string id=MainViews.ArtKey(item),path=PathFor(db,id,preferZh),jpg=UhdArt.PathFor(db,id);
            string identity=Identity(item),previous;
            if(identities.TryGetValue(path,out previous)&&previous!=identity){ResetWait(path);ResetWait(jpg);}
            identities[path]=identity;
            string mode=db.GetPrefStr(Pref(id),"default");
            bool logo=logos && (mode=="auto" || (mode=="default" && !File.Exists(path+".text"))) && Due(path);
            bool still=backgrounds && Due(jpg);
            if(!logo && !still)continue;
            int year=m.Year??item.Year??0;if(year<1880)continue;
            string kind=item.Kind=="tv"?"tv":"movie";
            if(kind=="tv"){
                int sn=MetadataService.ExtractSeasonNumberFromTitle(m.Title);
                if(sn<=0)sn=MetadataService.ExtractSeasonNumberFromTitle(m.OriginalTitle);
                if(sn>=2 && year>1950+sn) year=year-(sn-1);
            }
            var titles=Titles(m.OriginalTitle,m.Title,kind);
            if(titles.Length==0)continue;
            if(logo)pending[path]=DateTime.MaxValue;
            if(still)pending[jpg]=DateTime.MaxValue;
            Fetch(db,item,identity,id,kind,titles,year,logo?path:null,still?jpg:null,preferZh);
        }
    }
    static async Task<string> Resolve(AppStore db,string keyId,string kind,string[] titles,int year,bool preferZh=false){
        string key=kind+"|"+year+"|"+string.Join("|",titles);
        string resource;
        if(resolved.TryGetValue(key,out resource))return resource;
        string cache="tmdb_"+AppStore.Sha1Short(key,32);
        string saved=db.GetPrefStr(cache,"");
        if(Regex.IsMatch(saved,@"^\d+$"))return resolved[key]="https://www.themoviedb.org/"+kind+"/"+saved;
        Action<string> log=s=>db.Log("Artwork "+keyId+" "+s);
        var langs=preferZh?new[]{"&language=zh-CN",""}:new[]{"","&language=zh-CN"};
        foreach(var lang in langs){
            bool netFailed=false;
            foreach(var t in titles){
                try{
                    var html=await http.GetStringAsync("https://www.themoviedb.org/search/"+kind+"?query="+Uri.EscapeDataString(t)+lang);
                    string id=ArtworkLookup.Find(html,kind,titles,year,log);
                    if(id!=null){db.SavePref(cache,id);return resolved[key]="https://www.themoviedb.org/"+kind+"/"+id;}
                }catch(Exception ex){log("TMDB search "+ex.GetType().Name);netFailed=true;break;}
            }
            if(netFailed)break;
        }
        string alternate=await ArtworkLookup.CrossReference(http,kind,titles,year,log);
        if(alternate!=null){db.SavePref(cache,alternate);return resolved[key]="https://www.themoviedb.org/"+kind+"/"+alternate;}
        return null;
    }
    static readonly Dictionary<string,string> identities=new Dictionary<string,string>();
    static readonly Dictionary<string,int> failures=new Dictionary<string,int>();
    static readonly Dictionary<string,string> status=new Dictionary<string,string>();
    internal static event Action<string,string> StatusChanged;
    internal static string Status(string id){
        string value;
        return status.TryGetValue(id,out value)?value:"";
    }
    static void Report(string id,string value){
        status[id]=value;
        var callback=StatusChanged;
        if(callback!=null)callback(id,value);
    }
    static void ResetWait(string path){
        DateTime next;
        if(pending.TryGetValue(path,out next)&&next==DateTime.MaxValue)return;
        pending.Remove(path);
        failures.Remove(path);
    }
    internal static void Retry(AppStore db,MediaItem item){
        string id=MainViews.ArtKey(item);
        string logo=PathFor(db,id,IsChineseOrigin(item)),jpg=UhdArt.PathFor(db,id);
        if(File.Exists(logo)&&File.Exists(jpg)){
            Notify(id);UhdArt.Notify(id);Report(id,"");return;
        }
        ResetWait(logo);ResetWait(jpg);
        Report(id,!db.Config.AutoMatch?"请先在设置中开启自动匹配":"请检查素材开关、片名和年份");
        Scan(db,new[]{item});
        if(InProgress(logo)||InProgress(jpg))Report(id,"正在匹配影片素材…");
    }
    static bool InProgress(string path){
        DateTime due;
        return pending.TryGetValue(path,out due)&&due==DateTime.MaxValue;
    }
    static string Identity(MediaItem item){
        var m=item.Meta;
        return m==null?"":item.Kind+"|"+(m.Year??item.Year)+"|"+m.OriginalTitle+"|"+m.Title;
    }
    // Re-evaluate metadata after enrichment, including if it arrived during a request.
    static async void Schedule(AppStore db,MediaItem item,string path,int delay){
        var due=DateTime.UtcNow.AddSeconds(delay);
        pending[path]=due;
        await Task.Delay(delay*1000+50);
        DateTime active;
        if(!pending.TryGetValue(path,out active)||active!=due||File.Exists(path))return;
        var latest=db.GetLibrarySnapshot().FirstOrDefault(x=>x.Id==item.Id);
        if(latest!=null)Scan(db,new[]{latest});
    }
    static int Finish(AppStore db,MediaItem item,string path,bool enabled,string identity){
        if(path==null)return 0;
        if(!enabled||File.Exists(path)){pending.Remove(path);failures.Remove(path);return 0;}
        if(Identity(item)!=identity){
            failures.Remove(path);Schedule(db,item,path,0);return 1;
        }
        int n;failures.TryGetValue(path,out n);
        failures[path]=++n;
        if(n<=2){Schedule(db,item,path,n==1?6:20);return 1;}
        pending[path]=DateTime.UtcNow.AddMinutes(30);
        failures.Remove(path);
        return 2;
    }
    static async void Fetch(AppStore db,MediaItem item,string identity,string id,string kind,string[] titles,int year,string logo,string still,bool preferZh){
        Report(id,"正在匹配影片素材…");
        await gate.WaitAsync();
        string stage="search";bool unresolved=false;
        try{
            await WaitWhilePausedAsync();
            await Task.Delay(450);
            await WaitWhilePausedAsync();
            if(!(logo!=null && Enabled(db)) && !(still!=null && UhdArt.Enabled(db)))return;
            var resource=await Task.Run(()=>Resolve(db,id,kind,titles,year,preferZh));
            if(resource==null){unresolved=true;db.Log("Artwork "+id+" search: unresolved after fallback");return;}
            await WaitWhilePausedAsync();
            WarmPeople(db,item,null,resource);
            if(logo!=null && Enabled(db)){
                try{
                    if(await Task.Run(()=>DownloadLogo(db,logo,resource,preferZh)))Notify(id);
                    else db.Log("Artwork "+id+" logo: no usable PNG");
                }catch(Exception ex){db.Log("Artwork "+id+" logo "+ex.GetType().Name);}
            }
            stage="backdrop";
            await WaitWhilePausedAsync();
            if(still!=null && UhdArt.Enabled(db)){
                if(await Task.Run(()=>UhdArt.Download(http,db,still,resource)))UhdArt.Notify(id);
                else db.Log("Artwork "+id+" backdrop: no usable HD/UHD JPEG");
            }
        }catch(Exception ex){db.Log("Artwork "+id+" "+stage+" "+ex.GetType().Name);}
        finally{
            gate.Release();
            int a=Finish(db,item,logo,Enabled(db),identity);
            int b=Finish(db,item,still,UhdArt.Enabled(db),identity);
            string label=unresolved?"影片匹配":a>0&&b>0?"影片素材":a>0?(preferZh?"中文 Logo":"英文 Logo"):"横版背景";
            Report(id,unresolved && a!=1 && b!=1?"未能确认影片，请核对片名和年份后重试":a==1||b==1?label+" 暂未获取，将自动重试":a+b>0?label+" 未获取，可在 ••• 中重试":"");
        }
    }
 }
}
