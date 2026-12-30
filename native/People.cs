using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Rialto {
 internal static partial class Wordmarks {
    // Alternate full names verified against the same title's cast. No partial matches.
    static readonly Dictionary<string,string> aliases=new Dictionary<string,string>{
        {"基里安墨菲","基利安墨菲"},
        {"爱德华哈里森诺顿","爱德华诺顿"},
        {"乔什奥康纳","乔希奥康纳"},
        {"詹姆斯伯罗斯","jamesburrows"},
        {"欧文哈里斯","owenharris"},
        {"菲尔罗德","菲尔洛德"},
        {"tedwass","泰德沃斯"},
        {"詹姆斯瓦特金斯","詹姆斯沃特金斯"},
        {"戴姆森伊德瑞斯","达姆森伊卓瑞斯"},
        {"蒂莫西范帕腾","蒂莫西范帕顿"},
        {"布莱恩柯克","布莱恩寇克"},
        {"阿兰泰勒","艾伦泰勒"},
        {"艾米丽芭尔多尼","艾米丽巴尔多尼"},
        {"莫瑞史特林","莫利斯特林"},
        {"尼古拉斯达格斯","尼古拉斯达戈斯托"},
        {"本温斯顿","benwinston"},
        {"麦尔斯费舍","迈尔斯费舍尔"},
        {"大卫努特尔","davidnutter"},
        {"盖伊诺曼比","guynormanbee"},
        {"约翰贝林","johnbehring"},
        {"亚当b斯坦","亚当b斯坦因"},
        {"鲁伯特山德斯","鲁伯特桑德斯"},
        {"乔汉菲利普阿斯巴克","皮鲁埃斯贝克"},
        {"鲍比坎波","罗伯特坎波塞科"},
        {"尼克扎诺","尼克赞诺"},
        {"赞达亚","赞达亚科尔曼"}
    };

    // High-frequency Traditional -> Simplified mappings seen in TMDB zh-CN/zh-TW/zh-HK cast pages
    private const string TRAD_NAME_CHARS = "絲珮頓湯納潔迺馬傑麥亞凱喬羅爾維麗瑪蘇華漢約奧愛倫溫貝萊蘭歐薩達諾費韋邁連謝韓陳張黃趙劉楊吳孫鄭鄧許葉鍾盧蔣賈陸蕭鄒顧嚴賴錢龍澤國東偉強輝鋒雲飛銘軒樂陽榮誠賢韻靜穎瑩瑤寧蓮紅鳳寶萬雙廣慶義禮興發進遠開關長門風電車島鳥魚齊黨點邊優勝勳藝學書畫詩語詞談說讓誰調課變買賣賓賽贈贊贏躍軍輪輕載輩轉鐵銀鋼錄錦鎮鏡鐘鍵靈響順頌頭頻題顏願類顯飯飲飾養餘館馳駿騎騙驚驟體鬱鮮魯鳴鴻鵬鶴鷹麵齡龜";
    private const string SIMP_NAME_CHARS = "丝佩顿汤纳洁乃马杰麦亚凯乔罗尔维丽玛苏华汉约奥爱伦温贝莱兰欧萨达诺费韦迈连谢韩陈张黄赵刘杨吴孙郑邓许叶钟卢蒋贾陆肖邹顾严赖钱龙泽国东伟强辉锋云飞铭轩乐阳荣诚贤韵静颖莹瑶宁莲红凤宝万双广庆义礼兴发进远开关长门风电车岛鸟鱼齐党点边优胜勋艺学书画诗语词谈说让谁调课变买卖宾赛赠赞赢跃军轮轻载辈转铁银钢录锦镇镜钟键灵响顺颂头频题颜愿类显饭饮饰养余馆驰骏骑骗惊骤体郁鲜鲁鸣鸿鹏鹤鹰面龄龟";
    static readonly Dictionary<char,char> tradToSimp = BuildTradMap();

    static Dictionary<char,char> BuildTradMap(){
        var d=new Dictionary<char,char>();
        int n=Math.Min(TRAD_NAME_CHARS.Length,SIMP_NAME_CHARS.Length);
        for(int i=0;i<n;i++) d[TRAD_NAME_CHARS[i]]=SIMP_NAME_CHARS[i];
        return d;
    }

    internal static string ToSimp(string s){
        if(string.IsNullOrEmpty(s))return "";
        char[] arr=null;
        for(int i=0;i<s.Length;i++){
            char rep;
            if(tradToSimp.TryGetValue(s[i],out rep)){
                if(arr==null)arr=s.ToCharArray();
                arr[i]=rep;
            }
        }
        return arr==null?s:new string(arr);
    }

    // Compact phonetic skeleton map for standard Chinese foreign-name transliteration chars
    // Maps to a unified consonant skeleton shared with normalized English names:
    // p/b->p, t/d/th->t, k/g/q/c->k, f/v/w->f, s/z/sh/ch/x/j->s, m->m, n->n, l/r->l, h->h, vowel-only->""
    static readonly Dictionary<char,string> zhPhonetic = BuildZhPhonetic();
    static Dictionary<char,string> BuildZhPhonetic(){
        var d=new Dictionary<char,string>();
        Action<string,string> add=(chars,code)=>{ for(int i=0;i<chars.Length;i++) d[chars[i]]=code; };
        // Pure vowel / silent-initial characters
        add("阿艾埃奥欧伊依亚娅雅乌吴伍","" );
        // Single-consonant initials (standard Xinhua foreign-name transliteration table, zero overlaps)
        add("巴芭拔白百柏拜包保鲍贝倍比毕彼波伯博布步帕拍佩培皮匹普蒲","p");
        add("达大戴德得迪蒂多朵杜度塔泰特提梯托妥图突","t");
        add("卡凯科克考库奎酷盖格古谷郭高戈哥加贾盖","k");
        add("法发菲费弗福佛夫芙瓦娃威维伟韦卫沃","f");
        add("萨赛沙莎什史斯丝苏素索塞西希夏肖谢休修雪查察柴泽扎札芝兹祖佐乔切吉杰基朱诸裘","s");
        add("马玛麦梅米莫姆穆慕","m");
        add("纳娜奈内尼妮诺努纽牛","n");
        add("拉莱劳勒雷里利理卢鲁罗洛丽莉瑞热日尔","l");
        add("哈海赫霍胡华怀惠","h");
        // Nasal-ending syllables (common foreign transliteration finals)
        add("安恩昂","n");
        add("班本宾彬邦冰潘庞彭平","pn");
        add("丹旦顿登丁东董坦腾汀","tn");
        add("坎康肯根金","kn");
        add("万文温芬","fn");
        add("森桑辛孙詹琼","sn");
        add("曼蒙明敏","mn");
        add("兰林伦朗蓝龙","ln");
        add("南宁","n");
        add("汉亨","hn");
        return d;
    }

    static string SkeletonZh(string seg){
        if(string.IsNullOrEmpty(seg))return "";
        string s=ToSimp(seg);
        var sb=new StringBuilder(s.Length*2);
        for(int i=0;i<s.Length;i++){
            char c=s[i];
            if((c>='a'&&c<='z')||(c>='A'&&c<='Z')){
                sb.Append(NormalizeLatinChar(char.ToLowerInvariant(c)));
                continue;
            }
            string code;
            if(zhPhonetic.TryGetValue(c,out code)) sb.Append(code);
        }
        return CollapseRepeats(sb.ToString());
    }

    static string NormalizeLatinChar(char c){
        switch(c){
            case 'b':case 'p':return "p";
            case 'd':case 't':return "t";
            case 'c':case 'k':case 'q':case 'g':return "k";
            case 'f':case 'v':case 'w':return "f";
            case 's':case 'z':case 'x':case 'j':return "s";
            case 'm':return "m";
            case 'n':return "n";
            case 'l':case 'r':return "l";
            case 'h':return "h";
            default:return "";
        }
    }

    static string SkeletonLatin(string seg){
        if(string.IsNullOrEmpty(seg))return "";
        string s=seg.ToLowerInvariant();
        // Normalize common English digraphs before consonant folding
        s=s.Replace("ph","f").Replace("th","t").Replace("sh","s").Replace("ch","s")
           .Replace("ck","k").Replace("qu","kf").Replace("wh","f").Replace("wr","l")
           .Replace("kn","n").Replace("gh","");
        var sb=new StringBuilder(s.Length);
        for(int i=0;i<s.Length;i++){
            char c=s[i];
            if(c>='a'&&c<='z'){
                // Silent 'h' after consonant (e.g. Thor, Rh, Dh) already mostly handled; drop non-initial h
                if(c=='h' && i>0)continue;
                // Keep soft 'g' before e/i/y closer to s/k? Keep k to match 格/杰 consistently; keep 'j'->s
                sb.Append(NormalizeLatinChar(c));
            }
        }
        return CollapseRepeats(sb.ToString());
    }

    static string CollapseRepeats(string s){
        if(s.Length<=1)return s;
        var sb=new StringBuilder(s.Length);
        char prev='\0';
        for(int i=0;i<s.Length;i++){
            if(s[i]!=prev){sb.Append(s[i]);prev=s[i];}
        }
        return sb.ToString();
    }

    static double EditSim(string a,string b){
        if(string.IsNullOrEmpty(a)||string.IsNullOrEmpty(b))return 0;
        if(a==b)return 1.0;
        int n=a.Length,m=b.Length;
        var dp=new int[m+1];
        for(int j=0;j<=m;j++)dp[j]=j;
        for(int i=1;i<=n;i++){
            int prev=dp[0];
            dp[0]=i;
            for(int j=1;j<=m;j++){
                int cur=dp[j];
                int cost=a[i-1]==b[j-1]?0:1;
                int v=Math.Min(Math.Min(dp[j]+1,dp[j-1]+1),prev+cost);
                dp[j]=v;
                prev=cur;
            }
        }
        return 1.0-(double)dp[m]/Math.Max(n,m);
    }

    static bool HasCjk(string s){
        if(string.IsNullOrEmpty(s))return false;
        for(int i=0;i<s.Length;i++) if(s[i]>='\u4E00'&&s[i]<='\u9FFF')return true;
        return false;
    }

    static string[] SplitNameSegments(string raw){
        if(string.IsNullOrWhiteSpace(raw))return new string[0];
        string decoded=ToSimp(WebUtility.HtmlDecode(raw)).Trim();
        return Regex.Split(decoded,@"[\s·•‧.・\-]+").Where(x=>x.Length>0).ToArray();
    }

    static string NameKey(string s){
        var key=Regex.Replace(ToSimp(WebUtility.HtmlDecode(s??"")),@"[\s·•‧.・\-]","").ToLowerInvariant();
        string alias;
        return aliases.TryGetValue(key,out alias)?alias:key;
    }

    internal sealed class CastEntry {
        public string RawName="";
        public string NormKey="";
        public string Url="";
        public string[] Segments=new string[0];
        public bool IsCjk;
        public bool IsCrew;
        public string FirstSkel="";
        public string LastSkel="";
    }

    internal sealed class CastCatalog {
        public readonly Dictionary<string,string> TmdbByKey=new Dictionary<string,string>();
        public readonly List<CastEntry> TmdbEntries=new List<CastEntry>();
        public readonly Dictionary<string,string> DoubanLatin=new Dictionary<string,string>();
        public readonly Dictionary<string,string> DoubanAvatar=new Dictionary<string,string>();
        public bool DoubanLoaded;
    }

    internal static CastCatalog ParseTmdbCast(string html){
        var cat=new CastCatalog();
        if(string.IsNullOrEmpty(html))return cat;
        int crewPos=html.IndexOf("people credits crew",StringComparison.OrdinalIgnoreCase);
        var seen=new HashSet<string>(StringComparer.Ordinal);
        foreach(Match match in Regex.Matches(html,@"<img [^>]{0,2000}?(https://media\.themoviedb\.org/t/p/w132_and_h132_face/[A-Za-z0-9_-]+\.(?:jpg|jpeg|png))[^>]{0,300}?alt=""([^""]+)""",RegexOptions.None,TimeSpan.FromSeconds(2))){
            string raw=WebUtility.HtmlDecode(match.Groups[2].Value).Trim();
            string url=match.Groups[1].Value;
            string key=NameKey(raw);
            if(string.IsNullOrEmpty(key))continue;
            if(cat.TmdbByKey.ContainsKey(key)&&cat.TmdbByKey[key]!=url) cat.TmdbByKey[key]="";
            else cat.TmdbByKey[key]=url;

            bool isCrew=crewPos>=0 && match.Index>crewPos;
            string entryId=key+"|"+url+"|"+(isCrew?"1":"0");
            if(!seen.Add(entryId))continue;
            var segs=SplitNameSegments(raw);
            bool cjk=HasCjk(raw);
            string first=segs.Length>=1?segs[0]:"";
            string last=segs.Length>=2?segs[segs.Length-1]:"";
            cat.TmdbEntries.Add(new CastEntry{
                RawName=raw,
                NormKey=key,
                Url=url,
                Segments=segs,
                IsCjk=cjk,
                IsCrew=isCrew,
                FirstSkel=cjk?SkeletonZh(first):SkeletonLatin(first),
                LastSkel=cjk?SkeletonZh(last):SkeletonLatin(last)
            });
        }
        return cat;
    }

    // Legacy test-compatible helper
    internal static Dictionary<string,string> Photos(string html){
        return ParseTmdbCast(html).TmdbByKey;
    }

    internal static string ResolvePhotoUrl(CastCatalog cat,string name,bool preferCrew=false){
        if(cat==null||string.IsNullOrWhiteSpace(name))return null;
        string key=NameKey(name);
        string url;

        // 1. Exact normalized match (includes Trad->Simp & verified aliases)
        if(cat.TmdbByKey.TryGetValue(key,out url)&&!string.IsNullOrEmpty(url))return url;

        // 2. Douban latin_name -> TMDB bridge (exact & middle-name stripped)
        string latin;
        if(cat.DoubanLatin.TryGetValue(key,out latin)&&!string.IsNullOrEmpty(latin)){
            string lk=NameKey(latin);
            if(cat.TmdbByKey.TryGetValue(lk,out url)&&!string.IsNullOrEmpty(url))return url;
            var lSegs=SplitNameSegments(latin);
            if(lSegs.Length>=3){
                string shortLk=NameKey(lSegs[0]+" "+lSegs[lSegs.Length-1]);
                if(cat.TmdbByKey.TryGetValue(shortLk,out url)&&!string.IsNullOrEmpty(url))return url;
            }
        }

        // 3. Multi-segment middle-name match within the same title's TMDB cast (e.g. 杰西·马丁 <-> 杰西·拉蒙特·马丁)
        var segs=SplitNameSegments(name);
        bool isCjk=HasCjk(name);
        if(segs.Length>=2 && cat.TmdbEntries.Count>0){
            string tFirst=segs[0].ToLowerInvariant(), tLast=segs[segs.Length-1].ToLowerInvariant();
            string midMatch=null;
            int midHits=0;
            for(int i=0;i<cat.TmdbEntries.Count;i++){
                var e=cat.TmdbEntries[i];
                if(e.Segments.Length<2)continue;
                string eFirst=e.Segments[0].ToLowerInvariant(), eLast=e.Segments[e.Segments.Length-1].ToLowerInvariant();
                if(eFirst==tFirst && eLast==tLast){
                    if(midMatch==null){midMatch=e.Url;midHits=1;}
                    else if(midMatch!=e.Url){midHits++;break;}
                }
            }
            if(midHits==1 && !string.IsNullOrEmpty(midMatch))return midMatch;
        }

        // 4. Phonetic transliteration skeleton match within the same title's TMDB cast
        // Handles BOTH Chinese<->English (托尔·弗罗伊登塔尔 <-> Thor Freudenthal, 史蒂夫·希尔 <-> Steve Shill)
        // AND Chinese<->Chinese transliteration variants (丹妮尔·帕纳贝克 <-> 丹妮尔·帕娜贝克).
        if(isCjk && segs.Length>=2 && cat.TmdbEntries.Count>0){
            string fSkel=SkeletonZh(segs[0]);
            string lSkel=SkeletonZh(segs[segs.Length-1]);
            if(fSkel.Length>=1 && lSkel.Length>=2){
                double bestScore=0, secondScore=0;
                string bestUrl=null;
                for(int i=0;i<cat.TmdbEntries.Count;i++){
                    var e=cat.TmdbEntries[i];
                    if(e.Segments.Length<2 || string.IsNullOrEmpty(e.FirstSkel) || string.IsNullOrEmpty(e.LastSkel))continue;
                    double sFirst=EditSim(fSkel,e.FirstSkel);
                    double sLast=EditSim(lSkel,e.LastSkel);
                    if(sFirst<0.55 || sLast<0.62)continue;
                    double combined=sFirst*0.42+sLast*0.58;
                    if(e.IsCrew==preferCrew) combined+=0.05;
                    if(combined>bestScore){
                        if(bestUrl!=e.Url) secondScore=bestScore;
                        bestScore=combined;
                        bestUrl=e.Url;
                    }else if(e.Url!=bestUrl && combined>secondScore){
                        secondScore=combined;
                    }
                }
                if(!string.IsNullOrEmpty(bestUrl) && bestScore>=0.72 && (bestScore-secondScore)>=0.06)
                    return bestUrl;
            }
        }

        // 5. Douban real portrait fallback (works even in Mainland China without proxy or when TMDB lacks a photo)
        if(cat.DoubanAvatar.TryGetValue(key,out url)&&!string.IsNullOrEmpty(url))return url;

        return null;
    }

    // All dictionaries are owned by the WPF dispatcher. Cache lookups do not wait
    // for another title's HTTP request. Sharing tasks also covers hover -> open.
    static readonly SemaphoreSlim pageSlots=new SemaphoreSlim(2);
    static readonly SemaphoreSlim imageSlots=new SemaphoreSlim(5);
    static readonly Dictionary<string,Task<CastCatalog>> pages=new Dictionary<string,Task<CastCatalog>>();
    static readonly Dictionary<string,Task<ImageSource>> images=new Dictionary<string,Task<ImageSource>>();
    static readonly Dictionary<string,DateTime> retryAfter=new Dictionary<string,DateTime>();
    static readonly ThreadLocal<JavaScriptSerializer> peopleJson=new ThreadLocal<JavaScriptSerializer>(()=>new JavaScriptSerializer());

    static string PortraitPath(AppStore db,MediaItem item,string name){
        return Path.Combine(db.DataDir,"portraits",AppStore.Sha1Short(MainViews.ArtKey(item)+"|"+name,32)+".jpg");
    }
    static List<string> Names(MediaItem item){
        return item.Meta.Directors.Concat(item.Meta.Actors).Where(n=>!string.IsNullOrWhiteSpace(n)).Distinct().ToList();
    }

    static bool IsDoubanNumericId(MediaItem item){
        return item!=null && item.Meta!=null && !string.IsNullOrEmpty(item.Meta.DoubanId) && Regex.IsMatch(item.Meta.DoubanId,@"^\d+$");
    }

    static async Task PopulateDoubanCreditsAsync(CastCatalog cat,MediaItem item){
        if(cat==null || cat.DoubanLoaded || !IsDoubanNumericId(item))return;
        cat.DoubanLoaded=true;
        string did=item.Meta.DoubanId;
        string[] endpoints=item.Kind=="tv"?new[]{"tv","movie"}:new[]{"movie","tv"};
        foreach(string ep in endpoints){
            try{
                string url="https://m.douban.com/rexxar/api/v2/"+ep+"/"+Uri.EscapeDataString(did)+"/credits";
                using(var req=new HttpRequestMessage(HttpMethod.Get,url)){
                    req.Headers.TryAddWithoutValidation("User-Agent",QuarkClient.WEB_UA);
                    req.Headers.TryAddWithoutValidation("Referer","https://m.douban.com/movie/subject/"+did+"/");
                    req.Headers.TryAddWithoutValidation("Accept","application/json");
                    using(var res=await http.SendAsync(req).ConfigureAwait(false)){
                        if((int)res.StatusCode==404)continue;
                        if(!res.IsSuccessStatusCode)return;
                        string body=await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                        var root=peopleJson.Value.DeserializeObject(body) as Dictionary<string,object>;
                        var items=JsonHelper.List(root,"items");
                        if(items==null||items.Count==0)return;
                        foreach(var obj in items){
                            var d=obj as Dictionary<string,object>;
                            if(d==null)continue;
                            string zh=JsonHelper.Str(d,"name").Trim();
                            string lat=JsonHelper.Str(d,"latin_name").Trim();
                            var av=JsonHelper.Dict(d,"avatar");
                            string imgUrl=JsonHelper.Str(av,"normal");
                            if(string.IsNullOrEmpty(imgUrl))imgUrl=JsonHelper.Str(av,"large");
                            string k=NameKey(zh);
                            if(string.IsNullOrEmpty(k))continue;
                            if(!string.IsNullOrEmpty(lat) && !cat.DoubanLatin.ContainsKey(k))
                                cat.DoubanLatin[k]=lat;
                            if(!string.IsNullOrEmpty(imgUrl) &&
                               imgUrl.IndexOf("celebrity-default",StringComparison.OrdinalIgnoreCase)<0 &&
                               imgUrl.IndexOf("personage-default",StringComparison.OrdinalIgnoreCase)<0 &&
                               !cat.DoubanAvatar.ContainsKey(k)){
                                cat.DoubanAvatar[k]=imgUrl;
                            }
                        }
                        return;
                    }
                }
            }catch{ }
        }
    }

    static async Task<CastCatalog> GetPage(AppStore db,MediaItem item,string resource){
        if(!db.Config.AutoMatch)return null;
        if(resource==null)resource=await Resource(db,item);
        CastCatalog cat=null;
        if(resource!=null){
            await pageSlots.WaitAsync();
            try{
                var html=await http.GetStringAsync(resource+"/cast?language=zh-CN");
                cat=await Task.Run(()=>ParseTmdbCast(html));
            }catch(Exception ex){
                db.Log("Cast lookup "+ex.GetType().Name);
            }finally{pageSlots.Release();}
        }
        if(cat==null) cat=new CastCatalog();
        // If TMDB had no entries at all (e.g. Mainland China without proxy), load Douban credits right away
        if(cat.TmdbEntries.Count==0 && IsDoubanNumericId(item)){
            await PopulateDoubanCreditsAsync(cat,item);
        }
        return (cat.TmdbEntries.Count>0 || cat.DoubanAvatar.Count>0)?cat:null;
    }

    static async Task<CastCatalog> Page(AppStore db,MediaItem item,string resource){
        string key=MainViews.ArtKey(item)+"|"+Identity(item);
        Task<CastCatalog> task;
        if(pages.TryGetValue(key,out task))return await task;
        DateTime until;if(retryAfter.TryGetValue(key,out until)&&until>DateTime.UtcNow)return null;
        pages[key]=task=GetPage(db,item,resource);
        try{
            var result=await task;
            if(result!=null&&(result.TmdbEntries.Count>0||result.DoubanAvatar.Count>0)){
                if(pages.Count>32)pages.Remove(pages.First(p=>p.Value.IsCompleted).Key);
                return result;
            }
        }catch(Exception e){db.Log("Cast lookup "+e.GetType().Name);}
        pages.Remove(key);retryAfter[key]=DateTime.UtcNow.AddMinutes(2);return null;
    }

    static async Task<ImageSource> FetchPhoto(AppStore db,string path,string url){
        await imageSlots.WaitAsync();
        try{
            if(!db.Config.AutoMatch)return null;
            byte[] data;
            if(url.IndexOf("doubanio.com",StringComparison.OrdinalIgnoreCase)>=0){
                using(var req=new HttpRequestMessage(HttpMethod.Get,url)){
                    req.Headers.TryAddWithoutValidation("User-Agent",QuarkClient.WEB_UA);
                    req.Headers.TryAddWithoutValidation("Referer","https://movie.douban.com/");
                    using(var res=await http.SendAsync(req).ConfigureAwait(false)){
                        if(!res.IsSuccessStatusCode)return null;
                        data=await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    }
                }
            }else{
                data=await http.GetByteArrayAsync(url);
            }
            return await Task.Run(()=>{
                var bitmap=Decode(data,132);
                Publish(path,data);
                return (ImageSource)bitmap;
            });
        }finally{imageSlots.Release();}
    }

    static async Task ShowPhoto(AppStore db,string path,string url,Border face,FrameworkElement host){
        Task<ImageSource> task;
        ImageSource image=ImageCache.LoadLocal(path,132);
        if(image==null){
            DateTime until;if(retryAfter.TryGetValue(path,out until)&&until>DateTime.UtcNow)return;
            if(!images.TryGetValue(path,out task))images[path]=task=FetchPhoto(db,path,url);
            try{image=await task;}
            catch{retryAfter[path]=DateTime.UtcNow.AddSeconds(30);db.Log("Portrait unavailable");}
            finally{images.Remove(path);}
        }
        if(image!=null&&face!=null&&(face.IsLoaded||(host!=null&&host.IsLoaded))){
            face.Child=null;face.Background=new ImageBrush(image){Stretch=Stretch.UniformToFill};
        }
    }

    static async Task Portraits(AppStore db,MediaItem item,Dictionary<string,Border> targets,string resource=null,FrameworkElement host=null){
        if(!db.Config.AutoMatch||targets.Count==0)return;
        try{
            var cat=await Page(db,item,resource);
            if(cat==null)return;
            var dirs=item!=null && item.Meta!=null && item.Meta.Directors!=null
                ? new HashSet<string>(item.Meta.Directors,StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);
            var unresolved=new List<KeyValuePair<string,Border>>();
            var work=new List<Task>();
            foreach(var pair in targets){
                string url=ResolvePhotoUrl(cat,pair.Key,dirs.Contains(pair.Key));
                if(string.IsNullOrEmpty(url)) unresolved.Add(pair);
                else work.Add(ShowPhoto(db,PortraitPath(db,item,pair.Key),url,pair.Value,host));
            }
            // Only call Douban /credits if at least one person didn't match TMDB yet
            if(unresolved.Count>0 && !cat.DoubanLoaded && IsDoubanNumericId(item)){
                await PopulateDoubanCreditsAsync(cat,item);
                var stillMissing=new List<KeyValuePair<string,Border>>();
                foreach(var pair in unresolved){
                    string url=ResolvePhotoUrl(cat,pair.Key,dirs.Contains(pair.Key));
                    if(string.IsNullOrEmpty(url)) stillMissing.Add(pair);
                    else work.Add(ShowPhoto(db,PortraitPath(db,item,pair.Key),url,pair.Value,host));
                }
                unresolved=stillMissing;
            }
            await Task.WhenAll(work);
        }catch(Exception e){db.Log("Portrait lookup "+e.GetType().Name);}
    }

    internal static async void WarmPeople(AppStore db,MediaItem item,FrameworkElement hover=null,string resource=null){
        if(item.Meta==null||!db.Config.AutoMatch)return;
        if(hover!=null){
            await Task.Delay(300);
            if(!hover.IsLoaded||!hover.IsMouseOver)return;
        }
        var missing=Names(item).Take(8).Where(n=>!File.Exists(PortraitPath(db,item,n))).ToDictionary(n=>n,n=>(Border)null);
        await Portraits(db,item,missing,resource,null);
    }

    internal static void People(StackPanel panel,AppStore db,MediaItem item,Action<MediaItem> open,DockPanel header,BrowseMemory memory){
        var m=item.Meta;var names=m.Directors.Concat(m.Actors).Where(n=>!string.IsNullOrWhiteSpace(n)).Distinct().ToList();
        if(names.Count==0)return;
        var grid=new System.Windows.Controls.Primitives.UniformGrid{Columns=4};
        var orderedTargets=new List<KeyValuePair<string,Border>>();
        foreach(var person in names){
            var name=person;
            var cell=new StackPanel{Margin=new Thickness(2,1,2,12)};
            var file=PortraitPath(db,item,name);
            var face=new Border{Width=62,Height=62,CornerRadius=new CornerRadius(31),Background=Liquid.Glass,Tag=file,
                BorderThickness=new Thickness(1),BorderBrush=Liquid.Rim,RenderTransformOrigin=new Point(.5,.5)};
            var image=ImageCache.LoadLocal(file,132);
            if(image==null){
                Silhouette(face);orderedTargets.Add(new KeyValuePair<string,Border>(name,face));
            }else face.Background=new ImageBrush(image){Stretch=Stretch.UniformToFill};
            cell.Children.Add(face);
            var label=Liquid.Text(name,12,Brushes.White,FontWeights.Medium);
            label.TextAlignment=TextAlignment.Center;label.TextTrimming=TextTrimming.CharacterEllipsis;label.Margin=new Thickness(0,7,0,4);
            cell.Children.Add(label);
            var role=Liquid.Text(m.Directors.Contains(name)?"导演":"主演",11,CinemaTheme.MutedBrush,FontWeights.Normal);
            role.HorizontalAlignment=HorizontalAlignment.Center;cell.Children.Add(role);
            var b=new Button{Content=cell,ToolTip=name+" · 查看片库作品",HorizontalContentAlignment=HorizontalAlignment.Stretch,
                Background=Brushes.Transparent,BorderThickness=new Thickness(0),Cursor=System.Windows.Input.Cursors.Hand,Template=CinemaTheme.RoundedButtonTemplate(12)};
            var zoom=new ScaleTransform();face.RenderTransform=zoom;
            Action<double> scale=x=>{zoom.BeginAnimation(ScaleTransform.ScaleXProperty,Liquid.To(x,190));zoom.BeginAnimation(ScaleTransform.ScaleYProperty,Liquid.To(x,190));};
            Action paint=delegate{
                bool hot=b.IsMouseOver || b.IsKeyboardFocusWithin;
                face.BorderBrush=hot?CinemaTheme.AccentBrush:Liquid.Rim;
                label.Foreground=hot?CinemaTheme.Accent2Brush:Brushes.White;
                if(Liquid.Motion)scale(hot?1.045:1);
            };
            b.MouseEnter+=delegate{paint();};b.MouseLeave+=delegate{paint();};b.IsKeyboardFocusWithinChanged+=delegate{paint();};
            b.Uid="actor:"+name;
            b.Click+=delegate{ShowFilms(b,db,item,name,open);};
            if(!memory.Cast && grid.Children.Count>=4)b.Visibility=Visibility.Collapsed;
            grid.Children.Add(b);
        }
        panel.Children.Add(grid);
        Action<bool> load=async delegate(bool all){
            var batch=new Dictionary<string,Border>();
            int limit=all?names.Count:4;
            for(int i=0;i<orderedTargets.Count;i++){
                var pair=orderedTargets[i];
                if(pair.Value.Child==null)continue;
                int idx=names.IndexOf(pair.Key);
                if(idx>=0 && idx<limit) batch[pair.Key]=pair.Value;
            }
            if(batch.Count>0) await Portraits(db,item,batch,null,grid);
        };
        if(names.Count>4){
            var toggle=CinemaTheme.CreateGlassButton("全部 "+names.Count+" 位",null,30,12);toggle.HorizontalAlignment=HorizontalAlignment.Left;
            bool expanded=memory.Cast;if(expanded)CinemaTheme.SetButtonText(toggle,"收起");
            toggle.Click+=delegate{
                expanded=memory.Cast=!expanded;
                CinemaTheme.SetButtonText(toggle,expanded?"收起":"全部 "+names.Count+" 位");
                foreach(UIElement child in grid.Children.Cast<UIElement>().Skip(4))
                    child.Visibility=expanded?Visibility.Visible:Visibility.Collapsed;
                if(expanded) load(true);
            };
            DockPanel.SetDock(toggle,Dock.Right);header.Children.Insert(0,toggle);
        }
        grid.Loaded+=delegate{load(memory.Cast);};
    }
 }
}
