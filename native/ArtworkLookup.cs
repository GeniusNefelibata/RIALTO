using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Dict=System.Collections.Generic.Dictionary<string,object>;

namespace Rialto {
    internal static class ArtworkLookup {
        static readonly TimeSpan limit=TimeSpan.FromSeconds(2);
        static string Norm(string s){
            return Regex.Replace(Wordmarks.ToSimp(WebUtility.HtmlDecode(s??"")).ToLowerInvariant(),@"[^\p{L}\p{N}]","");
        }
        static readonly Regex links=new Regex(@"<a\b[^>]*?\bhref\s*=\s*[""'](?:https://www\.themoviedb\.org)?/(?<kind>movie|tv)/(?<id>\d+)(?:[-/?#][^""']*)?[""'][^>]*>(?<body>[\s\S]{0,1400}?)</a\s*>",RegexOptions.IgnoreCase,limit);
        static readonly Regex date=new Regex(@"<span\b[^>]*\bclass\s*=\s*[""'][^""']*\brelease_date\b[^""']*[""'][^>]*>[^<]{0,60}?(?<!\d)((?:18|19|20)\d\d)(?!\d)",RegexOptions.IgnoreCase,limit);
        static readonly Regex heading=new Regex(@"<h[23]\b[^>]*>(.*?)</h[23]>",RegexOptions.IgnoreCase|RegexOptions.Singleline,limit);
        static readonly Regex tags=new Regex("<[^>]*>",RegexOptions.None,limit);

        static bool TitleMatches(string rawHeading,HashSet<string> names){
            string full=Norm(rawHeading);
            if(full.Length>0 && names.Contains(full))return true;
            // TMDB zh-CN search headings often include an original-title parenthetical, e.g. "疯狂动物城 (Zootopia)"
            int lp=rawHeading.IndexOf('(');
            if(lp>0){
                string primary=Norm(rawHeading.Substring(0,lp));
                if(primary.Length>0 && names.Contains(primary))return true;
                int rp=rawHeading.LastIndexOf(')');
                if(rp>lp+1){
                    string inner=Norm(rawHeading.Substring(lp+1,rp-lp-1));
                    if(inner.Length>0 && names.Contains(inner))return true;
                }
            }
            return false;
        }

        // Bound dates to their own result. Never borrow a year from an adjacent film.
        internal static string Find(string html,string kind,string[] titles,int year,Action<string> log){
            var names=new HashSet<string>(titles.Select(Norm).Where(x=>x.Length>0));
            var exactIds=new HashSet<string>();
            var nearIds=new HashSet<string>();
            int cards=0,dated=0;
            foreach(Match a in links.Matches(html)){
                if(a.Groups["kind"].Value!=kind)continue;
                string body=a.Groups["body"].Value;
                var h=heading.Match(body);
                if(!h.Success && body.IndexOf("<img",StringComparison.OrdinalIgnoreCase)>=0)continue;
                string plain=WebUtility.HtmlDecode(tags.Replace(h.Success?h.Groups[1].Value:body,"")).Trim();
                if(Norm(plain).Length==0)continue;
                cards++;
                int start=a.Index+a.Length;
                string tail=html.Substring(start,Math.Min(650,html.Length-start));
                int end=tail.IndexOf("<a ",StringComparison.OrdinalIgnoreCase);
                if(end>=0)tail=tail.Substring(0,end);
                var d=date.Match(tail);
                if(!d.Success)continue;
                dated++;
                int cardYear;
                if(!int.TryParse(d.Groups[1].Value,out cardYear))continue;
                if(!TitleMatches(plain,names))continue;
                if(cardYear==year)exactIds.Add(a.Groups["id"].Value);
                else if(Math.Abs(cardYear-year)==1)nearIds.Add(a.Groups["id"].Value);
            }
            if(log!=null)log("search bytes="+html.Length+" titles="+cards+" dates="+dated+" matches="+exactIds.Count+(nearIds.Count>0?" near="+nearIds.Count:""));
            if(exactIds.Count==1)return exactIds.First();
            if(exactIds.Count==0 && nearIds.Count==1)return nearIds.First();
            return null;
        }
        static async Task<Dict> Json(HttpClient client,string url,CancellationToken token){
            using(var req=new HttpRequestMessage(HttpMethod.Get,url)){
                req.Headers.TryAddWithoutValidation("User-Agent","RIALTO/1.0 (Windows desktop cinema)");
                req.Headers.TryAddWithoutValidation("Accept","application/json");
                using(var res=await client.SendAsync(req,token).ConfigureAwait(false)){
                    res.EnsureSuccessStatusCode();
                    var body=await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                    return new JavaScriptSerializer{MaxJsonLength=4194304}.DeserializeObject(body) as Dict;
                }
            }
        }
        static IEnumerable<string> Values(Dict claims,string property){
            foreach(var entry in JsonHelper.List(claims,property)){
                var claim=entry as Dict;
                if(claim==null||JsonHelper.Str(claim,"rank")=="deprecated")continue;
                var value=JsonHelper.Dict(JsonHelper.Dict(claim,"mainsnak"),"datavalue");
                yield return JsonHelper.Str(value,"value");
            }
        }
        // Require one exact title, release year and media type. Verify the reverse
        // IMDb claim before accepting the type-specific TMDB identifier.
        internal static async Task<string> Imdb(HttpClient http,string kind,string[] titles,int year,CancellationToken token){
            var names=new HashSet<string>(titles.Select(Norm));
            var ids=new HashSet<string>();

            var data=await Json(http,"https://v3.sg.media-imdb.com/suggestion/x/"+Uri.EscapeDataString(titles[0])+".json",token);
            foreach(var obj in JsonHelper.List(data,"d")){
                var r=obj as Dict;
                if(r==null || JsonHelper.Int(r,"y")!=year)continue;
                string type=JsonHelper.Str(r,"qid"),id=JsonHelper.Str(r,"id");
                if(kind=="tv"?type!="tvSeries"&&type!="tvMiniSeries":type!="movie"&&type!="tvMovie"&&type!="tvSpecial"&&type!="short")continue;
                if(Regex.IsMatch(id,@"^tt\d+$") && names.Contains(Norm(JsonHelper.Str(r,"l"))))ids.Add(id);
            }
            return ids.Count==1?ids.Single():null;
        }
        internal static async Task<string> CrossReference(HttpClient http,string kind,string[] titles,int year,Action<string> log){
            using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25))){
                var token=timeout.Token;
                string stage="IMDb";
                try{
                    string imdb=await Imdb(http,kind,titles,year,token);
                    if(imdb==null)return null;
                    stage="Wikidata search";
                    const string api="https://www.wikidata.org/w/api.php?action=";
                    var data=await Json(http,api+"query&list=search&srsearch=haswbstatement%3AP345%3D"+imdb+"&srlimit=2&format=json",token);
                    var rows=JsonHelper.List(JsonHelper.Dict(data,"query"),"search");
                    if(rows.Count!=1){log("Wikidata matches="+rows.Count);return null;}
                    var q=JsonHelper.Str(rows[0] as Dict,"title");
                    if(!Regex.IsMatch(q,@"^Q\d+$"))return null;
                    stage="Wikidata claims";
                    data=await Json(http,api+"wbgetentities&ids="+q+"&props=claims&format=json",token);
                    var claims=JsonHelper.Dict(JsonHelper.Dict(JsonHelper.Dict(data,"entities"),q),"claims");
                    if(!Values(claims,"P345").Contains(imdb))return null;
                    var tmdb=Values(claims,kind=="tv"?"P4983":"P4947").Where(x=>Regex.IsMatch(x,@"^\d+$")).Distinct().ToArray();
                    log("cross-reference matches="+tmdb.Length);
                    return tmdb.Length==1?tmdb[0]:null;
                }catch(Exception ex){log(stage+" "+ex.GetType().Name);return null;}
            }
        }
    }
}
