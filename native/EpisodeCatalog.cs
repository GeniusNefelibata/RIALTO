using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Media.Imaging;

namespace Rialto
{
    internal sealed class EpisodeInfo
    {
        public int Id, Season, Number, Minutes, Width, Height;
        public string Title, Summary, Image;
        public string Key { get { return Season+"-"+Number; } }
    }

    internal static partial class EpisodeCatalog
    {
        #pragma warning disable 0649
        public sealed class Show { public int id; public string name,premiered; }
        public sealed class Match { public Show show; }
        public sealed class Photo { public string original; }
        public sealed class Row { public int id,season; public int? number,runtime; public string name,summary; public Photo image; }
        #pragma warning restore 0649
        static readonly HttpClient http=new HttpClient(new HttpClientHandler{
            UseCookies=false, AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate
        }){ Timeout=TimeSpan.FromSeconds(18), MaxResponseContentBufferSize=12582912 };
        static readonly object gate=new object();
        static readonly SemaphoreSlim worker=new SemaphoreSlim(1);
        static CancellationTokenSource session=new CancellationTokenSource();
        static readonly Dictionary<string,DateTime> next=new Dictionary<string,DateTime>();
        internal static event Action<string> Changed;
        internal static volatile bool Playing;
        static long warmUntil;
        internal static void DeferForWarmup(){ Interlocked.Exchange(ref warmUntil,DateTime.UtcNow.AddSeconds(8).Ticks); }
        internal static void Pause(bool pause)
        {
            CancellationTokenSource old=null;
            lock(gate){
                if(Playing==pause)return;
                Playing=pause;
                if(pause){old=session;next.Clear();retryIntro.Clear();}
                else session=new CancellationTokenSource();
            }
            if(old!=null)Task.Run(()=>{ try{old.Cancel();}catch{} try{old.Dispose();}catch{} });
            if(!pause)Notify(null);
        }
        internal static string Name(MediaItem item)
        {
            var name=item.Meta==null?"":item.Meta.OriginalTitle;
            if(string.IsNullOrWhiteSpace(name))name=item.Title;
            return Regex.Replace(name??"", @"\s*(Season\s*\d+|第[一二三四五六七八九十\d]+季)$","",RegexOptions.IgnoreCase).Trim();
        }
        internal static int Year(MediaItem item){return item.Year.GetValueOrDefault()>0?item.Year.Value:(item.Meta==null?0:item.Meta.Year??0);}
        internal static string Folder(AppStore db, MediaItem item)
        {
            return Path.Combine(db.DataDir,"episodes",AppStore.Sha1Short(Name(item).ToLowerInvariant()+"|"+Year(item),24));
        }
        internal static string PhotoPath(string folder,EpisodeInfo info){return Path.Combine(folder,info.Id+".jpg");}
        static JavaScriptSerializer Json(){return new JavaScriptSerializer{MaxJsonLength=12582912};}
        internal static List<EpisodeInfo> Parse(string json,int show)
        {
            var list=new List<EpisodeInfo>();
            var raw=Json().Deserialize<Row[]>(json);
            foreach(var row in raw){
                int number=row.number??0;
                if(show==305 && row.id==501956 && row.season==2 && !raw.Any(r=>r.season==2 && r.number==4))number=4;
                if(number<1 || row.id<=0 || row.season<1)continue;
                string image=row.image==null?"":row.image.original;
                list.Add(new EpisodeInfo{Id=row.id,Season=row.season,Number=number,Minutes=row.runtime??0,
                    Title=WebUtility.HtmlDecode(row.name??""),Summary=WebUtility.HtmlDecode(Regex.Replace(row.summary??"","<[^>]*>"," ")).Trim(), Image=image});
            }
            return list.GroupBy(e=>e.Key).Where(g=>g.Count()==1).Select(g=>g.First()).ToList();
        }
        internal static List<EpisodeInfo> Read(string folder)
        {
            try{return Json().Deserialize<List<EpisodeInfo>>(File.ReadAllText(Path.Combine(folder,"index.json")))??new List<EpisodeInfo>();}
            catch{return new List<EpisodeInfo>();}
        }
        // Only decorate display copies. Sync always reads and writes the original TVmaze data.
        static readonly object languageGate=new object();
        static string languagePath;
        static DateTime languageStamp;
        static Dictionary<string,string> summaries;
        internal static List<EpisodeInfo> ReadForDisplay(string folder)
        {
            var rows=Read(folder);
            if(rows.Count==0)return rows;
            ApplyAutomatic(folder,rows);
            try{
                var path=Path.Combine(Path.GetDirectoryName(folder),"zh-CN.json");
                if(!File.Exists(path))return rows;
                lock(languageGate){
                    var stamp=File.GetLastWriteTimeUtc(path);
                    if(path!=languagePath || stamp!=languageStamp){
                        summaries=Json().Deserialize<Dictionary<string,string>>(File.ReadAllText(path));
                        languagePath=path;
                        languageStamp=stamp;
                    }
                    if(summaries!=null)foreach(var row in rows){
                        string text;
                        if(row!=null && summaries.TryGetValue(row.Id.ToString(),out text) && !string.IsNullOrWhiteSpace(text))
                            row.Summary=text;
                    }
                }
            }catch(IOException){}catch(UnauthorizedAccessException){}catch(ArgumentException){}catch(InvalidOperationException){}
            return rows;
        }
        static void Publish(string path,byte[] bytes){
            string tmp=path+"."+Guid.NewGuid().ToString("N").Substring(0,6)+".tmp"; try{
            File.WriteAllBytes(tmp,bytes);
            for(int attempt=0;attempt<4;attempt++){ try{ if(File.Exists(path))File.Replace(tmp,path,null,true);else File.Move(tmp,path); tmp=null; return; }catch(Exception ex){ if(!(ex is IOException || ex is UnauthorizedAccessException) || attempt==3)throw; Thread.Sleep(50*(attempt+1)); } } } finally{ if(!string.IsNullOrEmpty(tmp)){try{if(File.Exists(tmp))File.Delete(tmp);}catch{}} }
        }
        internal static void Save(string folder,List<EpisodeInfo> list)
        {
            Directory.CreateDirectory(folder);
            Publish(Path.Combine(folder,"index.json"),System.Text.Encoding.UTF8.GetBytes(Json().Serialize(list)));
        }
        internal static bool Inspect(EpisodeInfo info,byte[] bytes)
        {
            try {
                if(bytes.Length<1024||bytes[0]!=255||bytes[1]!=216||bytes[bytes.Length-2]!=255||bytes[bytes.Length-1]!=217)return false;
                using(var stream=new MemoryStream(bytes)){
                    var frame=BitmapFrame.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
                    int w=frame.PixelWidth,h=frame.PixelHeight;
                    if(w<240 || h<135 || w<h || w>10000 || h>6000)return false;
                    info.Width=w;info.Height=h;return true;
                }
            }catch{return false;}
        }

        static async Task<byte[]> Get(string url,CancellationToken token)
        {
            while(DateTime.UtcNow.Ticks<Interlocked.Read(ref warmUntil))await Task.Delay(400,token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            using(var response=await http.GetAsync(url,token).ConfigureAwait(false)){
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            }
        }
        static async Task<string> Text(string url,CancellationToken token)
        {
            return System.Text.Encoding.UTF8.GetString(await Get(url,token).ConfigureAwait(false));
        }
        internal static void Scan(AppStore db,IEnumerable<MediaItem> items)
        {
            if(!db.Config.AutoMatch || Playing)return;
            foreach(var item in items.Where(i=>i.Kind=="tv" && i.Meta!=null && i.Files.Count>0)){
                string name=Name(item), folder=Folder(db,item);
                int year=Year(item);
                if(name.Length==0||name.Length>140||year<1900)continue;
                var wanted=new HashSet<string>(item.Files.Where(f=>f.Episode.HasValue).Select(f=>(f.Season??item.Season??1)+"-"+f.Episode.Value));
                if(wanted.Count==0)continue;
                string key=folder+"|"+string.Join(",",wanted.OrderBy(k=>k));
                CancellationToken token;
                lock(gate){
                    DateTime until;
                    if(Playing || (next.TryGetValue(key,out until)&&until>DateTime.UtcNow))continue;
                    next[key]=DateTime.UtcNow.AddMinutes(20);
                    token=session.Token;
                }
                Task.Run(async delegate {
                    try{
                        await Task.Delay(3000,token);
                        await worker.WaitAsync(token);
                        try{
                            bool complete=await Fetch(db,item,folder,name,year,wanted,token);
                            lock(gate)if(!token.IsCancellationRequested)next[key]=DateTime.UtcNow.AddMinutes(complete?720:15);
                        }finally{worker.Release();}
                    }catch(OperationCanceledException){}catch(Exception e){db.Log("Episode metadata "+e.GetType().Name);}
                });
            }
        }
        static async Task<bool> Fetch(AppStore db,MediaItem item,string folder,string name,int year,HashSet<string> wanted,CancellationToken token)
        {
            var rows=Read(folder);
            var missing=new HashSet<string>(wanted);
            missing.ExceptWith(rows.Select(e=>e.Key));
            if(missing.Count>0){
                bool gotFresh=false;
                if(!Wordmarks.IsChineseOrigin(item)){
                    try{
                        var hits=Json().Deserialize<Match[]>(await Text("https://api.tvmaze.com/search/shows?q="+Uri.EscapeDataString(name),token));
                        var shows=hits.Select(m=>m.show).Where(s=>s!=null&&string.Equals(s.name,name,StringComparison.OrdinalIgnoreCase)&&
                            (s.premiered??"").StartsWith(year+"-")).ToArray();
                        if(shows.Length==1){
                            int id=shows[0].id;
                            var fresh=Parse(await Text("https://api.tvmaze.com/shows/"+id+"/episodes?specials=1",token),id);
                            foreach(var e in fresh.Where(x=>missing.Contains(x.Key)))rows.Add(e);
                            gotFresh=fresh.Count>0;
                        }
                    }catch(Exception ex){token.ThrowIfCancellationRequested();db.Log("TVmaze "+ex.GetType().Name);}
                }
                if(!gotFresh){
                    string tmdbId=null;
                    try{tmdbId=await SeriesId(db,item,token);}
                    catch(Exception ex){token.ThrowIfCancellationRequested();db.Log("TMDB series "+ex.GetType().Name);}
                    int sid;
                    if(!string.IsNullOrEmpty(tmdbId) && int.TryParse(tmdbId,out sid) && sid>0){
                        var seasons=missing.Select(k=>{int s;return int.TryParse(k.Split('-')[0],out s)?s:1;}).Distinct().OrderBy(s=>s).ToList();
                        foreach(int s in seasons){
                            token.ThrowIfCancellationRequested();
                            try{
                                await Task.Delay(350,token);
                                string html=await Text("https://www.themoviedb.org/tv/"+tmdbId+"/season/"+s+"?language=zh-CN",token);
                                var fresh=ParseTmdbSeason(html,s,sid);
                                foreach(var e in fresh.Where(x=>missing.Contains(x.Key))){rows.Add(e);gotFresh=true;}
                            }catch(Exception ex){token.ThrowIfCancellationRequested();db.Log("TMDB season "+s+" "+ex.GetType().Name);}
                        }
                    }
                }
                if(!gotFresh)return false;
                Save(folder,rows);
                Notify(folder);
            }
            ScheduleChinese(db,item,folder,wanted,token);
            bool complete=wanted.All(key=>rows.Any(e=>e.Key==key));
            foreach(var season in rows.Where(e=>wanted.Contains(e.Key)).GroupBy(e=>e.Season)){
                bool dirty=false;
                int batchCount=0;
                foreach(var e in season){
                    token.ThrowIfCancellationRequested();
                    if(e.Width>0&&File.Exists(PhotoPath(folder,e)))continue;
                    bool isTmdb=Regex.IsMatch(e.Image??"", @"^https://image\.tmdb\.org/t/p/(?:w780|original)/[A-Za-z0-9_]+\.jpg$");
                    bool okUrl=isTmdb || Regex.IsMatch(e.Image??"", @"^https://static\.tvmaze\.com/uploads/images/original_untouched/\d+/\d+\.jpg$");
                    if(!okUrl)continue;
                    await Task.Delay(isTmdb?140:260,token);
                    try{
                        var bytes=await Get(e.Image,token);
                        token.ThrowIfCancellationRequested();
                        if(!Inspect(e,bytes)){complete=false;continue;}
                        Publish(PhotoPath(folder,e),bytes);
                        dirty=true;
                        batchCount++;
                        if(batchCount>=5){
                            Save(folder,rows);
                            Notify(folder);
                            dirty=false;
                            batchCount=0;
                        }
                    }catch(HttpRequestException){complete=false;}
                }
                if(dirty){
                    Save(folder,rows);
                    Notify(folder);
                }
            }
            return complete;
        }
    }
}


