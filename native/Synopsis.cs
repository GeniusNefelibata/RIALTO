using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Rialto
{
    internal static partial class EpisodeCatalog
    {
        static readonly SemaphoreSlim synopsisWorker=new SemaphoreSlim(1);
        static readonly Dictionary<string,DateTime> retryIntro=new Dictionary<string,DateTime>();
        internal static event Action<MediaItem> IntroChanged;

        internal static string Overview(string html)
        {
            var match=Regex.Match(html??"",@"<div\b[^>]*\bclass\s*=\s*['""]overview['""][^>]*>\s*<p\b[^>]*>(.*?)</p>",
                RegexOptions.Singleline|RegexOptions.IgnoreCase,TimeSpan.FromSeconds(1));
            var text=WebUtility.HtmlDecode(Regex.Replace(match.Groups[1].Value,"<[^>]*>","")).Trim();
            return ValidPlot(text)?text:"";
        }

        static bool ValidPlot(string s)
        {
            return !string.IsNullOrWhiteSpace(s) && s.Length>=10 && s.Length<=6000 &&
                !Regex.IsMatch(s,@"(?i)^(we don['’]t have an overview|no (plot|overview|description)|暂无|尚无|本片暂无|我们没有|我們沒有)");
        }

        internal static bool LoadingIntro(MediaItem item)
        {
            DateTime until;
            lock(gate)return item.Meta!=null && retryIntro.TryGetValue(item.Id+"|"+item.Meta.DoubanId,out until) && until==DateTime.MaxValue;
        }

        static bool EnglishPlot(string s)
        {
            return ValidPlot(s) && Regex.IsMatch(s,@"(?i)\b(a|the|and|with|his|her|when|in|is|of|to|for|on|their|who)\b") &&
                !Regex.IsMatch(s,@"[\u3040-\u30ff\u3400-\u9fff]");
        }

        internal static async Task<string> TranslatePlot(string text,CancellationToken token)
        {
            if(!EnglishPlot(text))return "";
            await languageWorker.WaitAsync(token);
            try{
                var result=new Dictionary<string,string>();
                await Translate(new List<EpisodeInfo>{new EpisodeInfo{Id=1,Summary=text}},result,delegate{},token);
                string zh;
                return result.TryGetValue("1",out zh) && ValidPlot(zh) && Chinese(zh)?zh:"";
            }finally{languageWorker.Release();}
        }

        static async Task<string> Page(string url,CancellationToken token)
        {
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(token)){
                timeout.CancelAfter(8500);
                try{return await Text(url,timeout.Token);}
                catch(Exception){token.ThrowIfCancellationRequested();return "";}
            }
        }

        static async Task<string> FindPlot(AppStore db,MetadataService service,MediaItem item,MediaMeta m,CancellationToken token)
        {
            string kind=item.Kind=="tv"?"tv":"movie", english="";
            int year=m.Year??item.Year??0;
            string id=m.DoubanId??"";
            if(Regex.IsMatch(id,@"^\d+$")){
                var result=new MetaSearchResult{Id=id,Source="douban",IsTv=kind=="tv"};
                try{await service.EnrichDetailAsync(result,token);}
                catch(Exception){token.ThrowIfCancellationRequested();}
                if(ValidPlot(result.Intro) && Chinese(result.Intro)){db.Log("Synopsis: Douban");return result.Intro;}
                if(EnglishPlot(result.Intro))english=result.Intro;
            }
            var titles=Wordmarks.Titles(m.OriginalTitle,m.Title,kind);
            if(titles.Length==0 || year<1880)return await TranslatePlot(english,token);
            string key="tmdb_"+AppStore.Sha1Short(kind+"|"+year+"|"+string.Join("|",titles),32);
            string tmdb=db.GetPrefStr(key,"");
            const string site="https://www.themoviedb.org/";
            if(!Regex.IsMatch(tmdb,@"^[1-9]\d{0,9}$")){
                tmdb=null;
                foreach(var name in titles){
                    var html=await Page(site+"search/"+kind+"?query="+Uri.EscapeDataString(name),token);
                    if(html=="" || html.Contains("Checking your browser"))break;
                    tmdb=ArtworkLookup.Find(html,kind,titles,year,delegate{});
                    if(tmdb!=null)break;
                }
            }
            if(tmdb!=null){
                string link=site+kind+"/"+tmdb+"?language=";
                string zh=Overview(await Page(link+"zh-CN",token));
                if(Chinese(zh) && !Regex.IsMatch(zh,@"[\u3040-\u30ff]")){db.Log("Synopsis: TMDB zh");return zh;}
                if(EnglishPlot(zh))english=zh;
                if(english=="")english=Overview(await Page(link+"en-US",token));
            }
            if(!EnglishPlot(english)){
                // Only the verified public IMDb ID goes to Cinemeta.
                string imdb=Regex.IsMatch(id,@"^tt\d+$")?id:await ArtworkLookup.Imdb(http,kind,titles,year,token);
                if(imdb==null)return "";
                string type=kind=="tv"?"series":"movie";
                var raw=await Page("https://v3-cinemeta.strem.io/meta/"+type+"/"+imdb+".json",token);
                if(raw=="")return "";
                var data=JsonHelper.Dict(Json().DeserializeObject(raw) as Dictionary<string,object>,"meta");
                if(data==null || JsonHelper.Str(data,"id")!=imdb || JsonHelper.Str(data,"type")!=type ||
                    !Regex.IsMatch(JsonHelper.Str(data,"year"),"^"+year+@"(?!\d)"))return "";
                english=JsonHelper.Str(data,"description");
                if(EnglishPlot(english))db.Log("Synopsis: Cinemeta en");
            }
            var translated=await TranslatePlot(english,token);
            if(translated!="")db.Log("Synopsis: local translation");
            return translated;
        }

        internal static bool CommitIntro(AppStore db,MediaItem item,MediaMeta original,string text,CancellationToken token)
        {
            if(!ValidPlot(text) || !Chinese(text))return false;
            lock(db.SyncLock){
                if(Playing || token.IsCancellationRequested || !db.Library.Contains(item) ||
                   item.Meta!=original || !string.IsNullOrWhiteSpace(original.Intro))return false;
                bool loaded=original.DetailLoaded;
                string old=original.Intro;
                original.Intro=text;
                original.DetailLoaded=true;
                try{db.SaveLibrary();}
                catch{original.Intro=old;original.DetailLoaded=loaded;throw;}
            }
            return true;
        }

        internal static void QueueIntro(AppStore db,MetadataService service,MediaItem item,bool manual=false)
        {
            var m=item.Meta;
            if(Playing || (!manual && !db.Config.AutoMatch) || m==null || !string.IsNullOrWhiteSpace(m.Intro)
                || !Regex.IsMatch(m.DoubanId??"", @"^(?:my_|tt)?\d+$"))return;
            string key=item.Id+"|"+m.DoubanId;
            CancellationToken token;
            lock(gate){
                DateTime until;
                if(Playing || (retryIntro.TryGetValue(key,out until) && (until==DateTime.MaxValue || (!manual && until>DateTime.UtcNow))))return;
                token=session.Token;
                retryIntro[key]=DateTime.MaxValue;
            }
            var started=IntroChanged;
            if(started!=null)started(item);
            Task.Run(async delegate{
                try{
                    await Task.Delay(manual?100:2400,token);
                    await synopsisWorker.WaitAsync(token);
                    try{
                        while(DateTime.UtcNow.Ticks<Interlocked.Read(ref warmUntil))await Task.Delay(400,token);
                        token.ThrowIfCancellationRequested();
                        if(Playing || (!manual&&!db.Config.AutoMatch) || item.Meta!=m || !string.IsNullOrWhiteSpace(m.Intro))return;
                        var text=await FindPlot(db,service,item,m,token);
                        if(manual || db.Config.AutoMatch)CommitIntro(db,item,m,text,token);
                    }finally{synopsisWorker.Release();}
                }catch(OperationCanceledException){}catch(Exception e){db.Log("Synopsis "+e.GetType().Name);}
                finally{
                    lock(gate)if(session.Token==token)retryIntro[key]=DateTime.UtcNow.AddMinutes(15);
                    var notify=IntroChanged;
                    if(!Playing && notify!=null)notify(item);
                }
            });
        }
    }
}
