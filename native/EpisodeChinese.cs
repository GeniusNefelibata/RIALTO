using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Rialto
{
    internal static partial class EpisodeCatalog
    {
        static readonly SemaphoreSlim languageWorker=new SemaphoreSlim(1);
        static bool Chinese(string text){
            return !string.IsNullOrWhiteSpace(text) && Regex.IsMatch(text,@"[\u3400-\u9fff]{2}") &&
                !Regex.IsMatch(text,@"(暂无|没有|尚无|还没有|暂时没有).{0,12}(简介|概述|剧情|概要|概览|介绍|摘要)");
        }
        static void Notify(string folder){
            var changed=Changed;
            if(!Playing && changed!=null)changed(folder);
        }
        static string LocalPath(string folder){return Path.Combine(folder,"auto-zh.json");}
        static Dictionary<string,string> Local(string folder){
            try{
                return Json().Deserialize<Dictionary<string,string>>(File.ReadAllText(LocalPath(folder)))??new Dictionary<string,string>();
            }catch{return new Dictionary<string,string>();}
        }
        static void ApplyAutomatic(string folder,List<EpisodeInfo> rows){
            if(!File.Exists(LocalPath(folder)))return;
            var map=Local(folder);
            foreach(var row in rows){
                string value;
                if(row!=null && map.TryGetValue(row.Id.ToString(),out value) && Chinese(value))row.Summary=value;
            }
        }
        internal static Dictionary<int,string> SeasonText(string html,int season){
            var result=new Dictionary<int,string>();
            var limit=TimeSpan.FromSeconds(1);
            var parts=Regex.Split(html,@"<span\s+class=""episode_number"">",RegexOptions.IgnoreCase,limit);
            foreach(string part in parts.Skip(1)){
                var n=Regex.Match(part,@"^\s*(\d+)\s*</span>");
                int number;
                if(!int.TryParse(n.Groups[1].Value,out number) || number<1)continue;
                if(!Regex.IsMatch(part,"/season/"+season+"/episode/"+number+@"(?=[?""/])"))continue;
                var m=Regex.Match(part,@"<div\s+class=""overview""[^>]*>\s*<p[^>]*>(.*?)</p>",RegexOptions.Singleline,limit);
                if(!m.Success)continue;
                var text=WebUtility.HtmlDecode(Regex.Replace(m.Groups[1].Value,"<[^>]*>","",RegexOptions.None,limit)).Trim();
                if(Chinese(text))result[number]=text;
            }
            return result;
        }
        static int ParseRuntimeMinutes(string raw){
            if(string.IsNullOrWhiteSpace(raw))return 0;
            int mins=0;
            var hm=Regex.Match(raw,@"(\d+)\s*h",RegexOptions.IgnoreCase);
            if(hm.Success)mins+=int.Parse(hm.Groups[1].Value)*60;
            var mm=Regex.Match(raw,@"(\d+)\s*m",RegexOptions.IgnoreCase);
            if(mm.Success)mins+=int.Parse(mm.Groups[1].Value);
            return mins;
        }
        internal static List<EpisodeInfo> ParseTmdbSeason(string html,int season,int seriesId){
            var list=new List<EpisodeInfo>();
            if(string.IsNullOrEmpty(html))return list;
            var limit=TimeSpan.FromSeconds(2);
            var cards=Regex.Split(html,@"<div\s+class=""card""",RegexOptions.IgnoreCase,limit);
            foreach(string card in cards.Skip(1)){
                var numM=Regex.Match(card,@"<span\s+class=""episode_number"">\s*(\d+)\s*</span>",RegexOptions.IgnoreCase,limit);
                if(!numM.Success)numM=Regex.Match(card,@"data-episode-number=""(\d+)""",RegexOptions.IgnoreCase,limit);
                int number;
                if(!numM.Success || !int.TryParse(numM.Groups[1].Value,out number) || number<1)continue;
                if(!Regex.IsMatch(card,"/season/"+season+"/episode/"+number+@"(?=[?""/])"))continue;

                string title="";
                var tm=Regex.Match(card,@"<div\s+class=""episode_title""[\s\S]{0,600}?<h3[^>]*>\s*<a[^>]*>(.*?)</a>\s*</h3>",RegexOptions.IgnoreCase|RegexOptions.Singleline,limit);
                if(tm.Success)title=WebUtility.HtmlDecode(Regex.Replace(tm.Groups[1].Value,"<[^>]*>","",RegexOptions.None,limit)).Trim();

                string summary="";
                var om=Regex.Match(card,@"<div\s+class=""overview""[^>]*>\s*<p[^>]*>(.*?)</p>",RegexOptions.IgnoreCase|RegexOptions.Singleline,limit);
                if(om.Success){
                    var s=WebUtility.HtmlDecode(Regex.Replace(om.Groups[1].Value,"<[^>]*>","",RegexOptions.None,limit)).Trim();
                    if(!Regex.IsMatch(s,@"(暂无|没有|尚无|还没有|暂时没有).{0,12}(简介|概述|剧情|概要|概览|介绍|摘要)"))summary=s;
                }

                int mins=0;
                var rm=Regex.Match(card,@"<span\s+class=""runtime""[^>]*>([^<]+)</span>",RegexOptions.IgnoreCase,limit);
                if(rm.Success)mins=ParseRuntimeMinutes(rm.Groups[1].Value);

                string image="";
                var im=Regex.Match(card,@"https://(?:media|image)\.themoviedb\.org/t/p/[^""'\s]+/([A-Za-z0-9_]+\.jpg)",RegexOptions.IgnoreCase,limit);
                if(!im.Success)im=Regex.Match(card,@"https://image\.tmdb\.org/t/p/[^""'\s]+/([A-Za-z0-9_]+\.jpg)",RegexOptions.IgnoreCase,limit);
                if(im.Success)image="https://image.tmdb.org/t/p/w780/"+im.Groups[1].Value;

                int synthId=unchecked(Math.Abs(seriesId*100000+season*1000+number));
                if(synthId<=0)synthId=season*1000+number;
                list.Add(new EpisodeInfo{
                    Id=synthId,Season=season,Number=number,Minutes=mins,
                    Title=string.IsNullOrWhiteSpace(title)?("第 "+number+" 集"):title,
                    Summary=summary,Image=image
                });
            }
            return list.GroupBy(e=>e.Key).Select(g=>g.First()).ToList();
        }
        static async Task<string> SeriesId(AppStore db,MediaItem item,CancellationToken token){
            var meta=item.Meta;
            var names=Wordmarks.Titles(meta.OriginalTitle,meta.Title,"tv");
            int year=meta.Year??item.Year??0;
            int sn=MetadataService.ExtractSeasonNumberFromTitle(meta.Title);
            if(sn<=0)sn=MetadataService.ExtractSeasonNumberFromTitle(meta.OriginalTitle);
            if(sn>=2 && year>1950+sn) year=year-(sn-1);
            string key="tmdb_"+AppStore.Sha1Short("tv|"+year+"|"+string.Join("|",names),32);
            string saved=db.GetPrefStr(key,"");
            if(Regex.IsMatch(saved??"",@"^[1-9]\d{0,9}$"))return saved;
            bool preferZh=Wordmarks.IsChineseOrigin(item);
            var langs=preferZh?new[]{"&language=zh-CN",""}:new[]{"","&language=zh-CN"};
            foreach(var lang in langs){
                foreach(var name in names){
                    var html=await Text("https://www.themoviedb.org/search/tv?query="+Uri.EscapeDataString(name)+lang,token);
                    var id=ArtworkLookup.Find(html,"tv",names,year,delegate{});
                    if(id!=null){db.SavePref(key,id);return id;}
                }
            }
            return null;
        }
        static void ScheduleChinese(AppStore db,MediaItem item,string folder,HashSet<string> wanted,CancellationToken token){
            Task.Run(async delegate{
                try{
                    await languageWorker.WaitAsync(token);
                    try{
                        var need=ReadForDisplay(folder).Where(e=>e!=null && wanted.Contains(e.Key) && !Chinese(e.Summary)).ToList();
                        if(need.Count==0)return;
                        string id=null;
                        try{id=await SeriesId(db,item,token);}
                        catch(Exception ex){token.ThrowIfCancellationRequested();db.Log("Chinese series "+ex.GetType().Name);}
                        await Localize(folder,need,id,token,db.Log);
                    }finally{languageWorker.Release();}
                }catch(OperationCanceledException){}catch(Exception ex){db.Log("Chinese episodes "+ex.GetType().Name);}
            });
        }
        internal static async Task Localize(string folder,List<EpisodeInfo> need,string id,CancellationToken token,Action<string> log){
            var map=Local(folder);
            Action save=delegate{
                token.ThrowIfCancellationRequested();
                Publish(LocalPath(folder),Encoding.UTF8.GetBytes(Json().Serialize(map)));
                Notify(folder);
            };
            foreach(var season in need.GroupBy(e=>e.Season)){
                token.ThrowIfCancellationRequested();
                var cn=new Dictionary<int,string>();
                if(id!=null){
                    try{
                        await Task.Delay(400,token);
                        cn=SeasonText(await Text("https://www.themoviedb.org/tv/"+id+"/season/"+season.Key+"?language=zh-CN",token),season.Key);
                    }catch(Exception ex){token.ThrowIfCancellationRequested();log("Chinese season "+ex.GetType().Name);}
                }
                bool dirty=false;
                var missing=new List<EpisodeInfo>();
                foreach(var e in season){
                    string value;
                    if(cn.TryGetValue(e.Number,out value) && !(e.Title??"").Contains(" / ")){
                        map[e.Id.ToString()]=value;
                        dirty=true;
                    }else if(!string.IsNullOrWhiteSpace(e.Summary))missing.Add(e);
                }
                if(dirty)save();
                if(missing.Count>0)await Translate(missing,map,save,token);
            }
        }
        static async Task Translate(List<EpisodeInfo> rows,Dictionary<string,string> map,Action save,CancellationToken token){
            string home=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"engine");
            string pyExe=Path.Combine(home,"python.exe");
            string script=Path.Combine(home,"translate.py");
            if(!File.Exists(pyExe) || !File.Exists(script))return;
            var start=new ProcessStartInfo(pyExe,"-I -B translate.py"){
                WorkingDirectory=home,UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8
            };
            while(DateTime.UtcNow.Ticks<Interlocked.Read(ref warmUntil))await Task.Delay(400,token);
            token.ThrowIfCancellationRequested();
            using(var process=Process.Start(start)){
                Action stop=delegate{try{if(!process.HasExited)process.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}};
                using(token.Register(stop)){
                    try{
                        process.PriorityClass=ProcessPriorityClass.Idle;
                        var json=Json();
                        int dirty=0;
                        foreach(var e in rows){
                            token.ThrowIfCancellationRequested();
                            if(Playing)return;
                            var bytes=Encoding.UTF8.GetBytes(json.Serialize(e.Summary)+"\n");
                            await process.StandardInput.BaseStream.WriteAsync(bytes,0,bytes.Length,token);
                            await process.StandardInput.BaseStream.FlushAsync(token);
                            string line;
                            using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45)))
                            using(timeout.Token.Register(stop))line=await process.StandardOutput.ReadLineAsync();
                            token.ThrowIfCancellationRequested();
                            if(line==null)throw new IOException("Offline translator stopped");
                            string text=json.Deserialize<string>(line);
                            if(Chinese(text)){
                                map[e.Id.ToString()]=text;
                                if(++dirty==5){save();dirty=0;}
                            }
                            await Task.Delay(100,token);
                        }
                        if(dirty>0)save();
                    }finally{stop();}
                }
            }
        }
    }
}

