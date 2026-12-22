using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Rialto
{
    // A preference describes content, never the track index in a particular file.
    internal static class TrackChoice
    {
        static readonly Regex EpisodeTag = new Regex(
            @"(?:s(?<s>\d{1,3})[\s._-]*ep?|第\s*(?<s>\d+)\s*季[\s._-]*第?|(?<!\d)(?<s>\d{1,2})x|(?<![a-z])e(?:pisode|p)?|第)\s*(?<e>\d{1,4})(?!\d)",RegexOptions.IgnoreCase);
        static readonly Regex BareNumber = new Regex(@"^\s*0*(?<e>\d{1,3})(?:[._ \-集话話]|$)");
        static readonly Regex FolderSeasonTag = new Regex(@"(?:Season\s*|第\s*|(?<![a-z])S0?)(?<s>\d{1,2})(?!\s*[-~～]\s*(?:S?0?\d|第))\s*(?:季|(?![a-z0-9]))", RegexOptions.IgnoreCase);
        static bool Has(string value,string pattern) { return Regex.IsMatch(value,pattern); }

        static int ParseCnNumeral(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return 0;
            const string map = "一二三四五六七八九";
            if (raw == "十") return 10;
            int tenIdx = raw.IndexOf('十');
            if (tenIdx >= 0)
            {
                int tens = 1;
                if (tenIdx > 0)
                {
                    char c = raw[0];
                    tens = c == '两' ? 2 : (map.IndexOf(c) + 1);
                    if (tens <= 0) return 0;
                }
                int ones = 0;
                if (tenIdx + 1 < raw.Length)
                {
                    char c = raw[tenIdx + 1];
                    ones = c == '两' ? 2 : (map.IndexOf(c) + 1);
                    if (ones <= 0) return 0;
                }
                return tens * 10 + ones;
            }
            if (raw.Length == 1)
            {
                if (raw[0] == '两') return 2;
                int idx = map.IndexOf(raw[0]);
                if (idx >= 0) return idx + 1;
            }
            return 0;
        }

        static int ParseCnSeason(string path)
        {
            if (string.IsNullOrEmpty(path)) return 0;
            var segs = path.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            // Walk directory segments from innermost to outermost so an outer bundle like `S01-S08` never shadows `第7季`
            for (int i = segs.Length - 2; i >= 0; i--)
            {
                string seg = segs[i];
                var m = FolderSeasonTag.Match(seg);
                int s;
                if (m.Success && int.TryParse(m.Groups["s"].Value, out s) && s > 0) return s;
                var cn = Regex.Match(seg, @"第\s*([一二两三四五六七八九十]+)\s*季");
                if (cn.Success)
                {
                    int val = ParseCnNumeral(cn.Groups[1].Value);
                    if (val > 0) return val;
                }
            }
            return 0;
        }

        internal static int EpisodeRankTrack(MediaItem item, MediaFile file, SubtitleTrack sub)
        {
            if (sub == null) return 0;
            int r = EpisodeRank(item, file, sub.Name);
            if (r > 0 || item == null || file == null || item.Kind != "tv" || !file.Episode.HasValue || string.IsNullOrEmpty(sub.Path))
                return r;
            var m = EpisodeTag.Match(sub.Name ?? "");
            if (!m.Success) m = BareNumber.Match(sub.Name ?? "");
            int ep;
            if (!m.Success || !int.TryParse(m.Groups["e"].Value, out ep) || ep != file.Episode.Value) return 0;
            int season = file.Season ?? item.Season ?? 1;
            int pathSeason = ParseCnSeason(sub.Path);
            return pathSeason == season ? 2 : 0;
        }

        internal static int EpisodeRank(MediaItem item,MediaFile file,string name)
        {
            if (file==null || item==null) return 0;
            if (item.Kind!="tv") return 1;
            if (!file.Episode.HasValue) return 0;
            var m=EpisodeTag.Match(name??"");
            if (!m.Success) m=BareNumber.Match(name??"");
            int ep,s;
            if (!m.Success || !int.TryParse(m.Groups["e"].Value,out ep) || ep!=file.Episode.Value) return 0;
            int season=file.Season??item.Season??1;
            if (int.TryParse(m.Groups["s"].Value,out s)) return s==season?2:0;
            return item.Files.Any(f=>(f.Season??item.Season??1)!=season)?0:1;
        }

        internal static string MetadataLanguage(MpvTrackInfo t)
        {
            var tag=(t.Lang??"").Trim().ToLowerInvariant().Replace('_','-');
            string name=(t.Title??"").ToLowerInvariant();
            
            string words=" "+Regex.Replace(name+" "+tag,@"[^a-z0-9]+"," ")+" ";
            bool simplified=Has(name,"简体|簡體|简中|簡中|简英|英简|简双|简繁") || Has(words," (chs|sc|hans|simplified|gb2312|zh cn) ");
            bool traditional=Has(name,"繁體|繁体|繁中|繁英|英繁|繁双") || Has(words," (cht|tc|hant|traditional|big5|zh tw|zh hk) ");
            bool chinese=simplified || traditional || Has(name,"中文|中字|汉语|漢語|国语|國語|普通话|普通話|华语") ||
                Has(words," (chi|zho|zh|cmn|chinese|mandarin) ");
            bool english=Has(name,"英语|英文|英語") || Has(words," (en|eng|english) ");
            if (t.Type=="sub" && (Has(name,"中英|英中|双语|雙語|双字|雙字|简英|英简|繁英|英繁|简双|繁双|简体双语|bilingual") || tag=="dual" || (chinese && english)))
                return traditional && !simplified?"dual-t":"dual";
            if (t.Type=="audio" && (Has(name,"粤语|粵語|粤配") || Has(words," (yue|cantonese) ")))return "yue";
            if (t.Type=="sub" && simplified)return "hans";
            if (t.Type=="sub" && traditional)return "hant";
            if (chinese)return "zh";
            if (english)return "en";
            if (Has(name,"日语|日文|日語") || Has(words," (ja|jpn|japanese) "))return "ja";
            if (Has(name,"韩语|韓語|韩文") || Has(words," (ko|kor|korean) "))return "ko";
            var code=tag.Split('-')[0];
            switch(code){
                case "fra":case "fre":return "fr";
                case "deu":case "ger":return "de";
                case "spa":return "es";
                case "ita":return "it";
                case "rus":return "ru";
                case "und":case "mul":return "";
                default:return code;
            }
        }

        internal static string Language(MpvTrackInfo t)
        {
            string meta = MetadataLanguage(t);
            if (t != null && t.Type == "sub" && !string.IsNullOrEmpty(t.DetectedLang) && (meta == "" || meta == "zh"))
                return t.DetectedLang;
            return meta;
        }

        static string Role(MpvTrackInfo t)
        {
            var n=(t.Title??"").ToLowerInvariant();
            if(t.Commentary || Has(n,"commentary|评论音轨|評論音軌|导评|導評|解说|解說|讲评"))return "comment";
            if(t.Descriptive || Has(n,@"audio description|descriptive|口述影像|视障|視障"))return "description";
            if(t.Type=="sub" && (t.Forced || Has(n,@"\bforced\b|强制|強制|仅标识")))return "forced";
            if(t.Type=="sub" && Has(n,@"\bsdh\b|听障|聽障"))return "sdh";
            return "main";
        }
        internal static bool Original(MpvTrackInfo t)
        {
            return t.Original || Has((t.Title??"").ToLowerInvariant(),@"\boriginal\b|原声|原聲|原音");
        }
        static string Signature(MpvTrackInfo t)
        {
            var n=Regex.Replace((t.Title??"").ToLowerInvariant(),@"[\s._\d-]+","").Trim();
            return n.Length==0?"":AppStore.Sha1Short(n);
        }
        internal static int TrackOrdinal(MpvTrackInfo t, IEnumerable<MpvTrackInfo> allTracks)
        {
            if (t == null || allTracks == null) return 0;
            string metaLang = MetadataLanguage(t);
            string sig = Signature(t);
            string codec = t.Codec ?? "";
            int ord = 0;
            foreach (var x in allTracks)
            {
                if (x == null || x.Type != t.Type || x.External != t.External) continue;
                if (MetadataLanguage(x) == metaLang && Signature(x) == sig && (x.Codec ?? "") == codec)
                {
                    ord++;
                    if (ReferenceEquals(x, t) || (t.Id > 0 && x.Id == t.Id)) return ord;
                }
            }
            return 0;
        }

        internal static bool IsExternalPref(string pref)
        {
            if (string.IsNullOrEmpty(pref)) return false;
            var parts = pref.Split('|');
            return parts.Length > 5 && parts[5] == "external";
        }

        internal static string Remember(MpvTrackInfo t)
        {
            return Remember(t, null);
        }

        internal static string Remember(MpvTrackInfo t, IEnumerable<MpvTrackInfo> allTracks)
        {
            string sig = Signature(t);
            string basePref = string.Join("|",Language(t),Role(t),sig,t.Codec??"",Original(t)?"orig":"",t.External?"external":"embedded");
            if (allTracks != null && !t.External && string.IsNullOrEmpty(sig))
            {
                int ord = TrackOrdinal(t, allTracks);
                if (ord > 0) return basePref + "|#" + ord;
            }
            return basePref;
        }
        internal static MpvTrackInfo Cloud(SubtitleTrack sub)
        {
            var probe = new MpvTrackInfo { Type="sub",Title=sub != null ? sub.Name : "",Lang="",External=true,Codec=sub != null ? sub.Ext : "" };
            string hint = "";
            // Only infer language hint from folder path when the subtitle filename itself carries no explicit language tag
            if (sub != null && !string.IsNullOrEmpty(sub.Path) && string.IsNullOrEmpty(Language(probe)))
            {
                string p = sub.Path.ToLowerInvariant();
                if (Has(p, "双语|雙語|中英|英中|双字|雙字|简英|英简|繁英|英繁|bilingual")) hint = "dual";
                else if (Has(p, "简中|简体|簡體")) hint = "zh-cn";
                else if (Has(p, "繁中|繁体|繁體")) hint = "zh-tw";
                else if (Has(p, "中文|中字|国语")) hint = "zh";
            }
            probe.Lang = hint;
            return probe;
        }
        static int DefaultRank(string lang)
        {
            switch(lang){
                case "hans":return 78;
                case "dual":return 74;
                case "zh":return 70;
                case "hant":return 63;
                case "dual-t":return 62;
                case "en":return 32;
                default:return 12;
            }
        }
        internal static int Rank(MpvTrackInfo t,string preference)
        {
            return Rank(t, preference, 0);
        }

        internal static int Rank(MpvTrackInfo t,string preference,int ordinal)
        {
            string lang=Language(t), role=Role(t);
            string[] parts=(preference??"").Split('|');
            string wanted=parts[0], wantedRole=parts.Length>1?parts[1]:"main";
            bool audio=t.Type=="audio";
            bool exact=parts.Length>2 && parts[2]!="" && parts[2]==Signature(t);
            if(role!=wantedRole && role!="main" && role!="sdh")return -1;
            if(audio && role!=wantedRole)return -1;
            bool match=wanted=="orig"?Original(t):wanted!=""?lang==wanted:exact;
            if (wanted=="dual" && lang=="dual-t")match=true;
            if (audio && !match)return -1;
            // When user wants Simplified Chinese ("hans") and content detection confirmed a bitmap PGS track is pure Chinese
            // (not bilingual, not traditional), treat it as a strong fallback match (190) so it beats bilingual tracks.
            bool pureZhBitmapFallback = !audio && !match && wanted == "hans" && lang == "zh" &&
                t.DetectedLang == "zh" && t.DetectedBitmap;
            int score=match?200:pureZhBitmapFallback?190:audio?0:(t.External && lang==""?65:DefaultRank(lang));
            if (match && role==wantedRole)score+=30;
            if (match && Original(t))score+=3;
            if (match && exact)score+=18;
            if (match && parts.Length>3 && parts[3]==t.Codec)score+=5;
            if (match && parts.Length>4 && parts[4]=="orig" && Original(t))score+=10;
            if (match && parts.Length>5 && parts[5]==(t.External?"external":"embedded"))score+=8;
            if (ordinal > 0 && parts.Length > 6 && parts[6].Length > 1 && parts[6][0] == '#')
            {
                int wantedOrd;
                if (int.TryParse(parts[6].Substring(1), out wantedOrd) && wantedOrd == ordinal)
                {
                    if (match || pureZhBitmapFallback) score += 15;
                    else if (!audio && lang == "zh" && (wanted == "dual" || wanted == "dual-t" || wanted == "hans" || wanted == "hant" || wanted == "zh"))
                        score += 6; // early tie-breaker before content probe completes
                }
            }
            if (lang=="dual-t")score-=3;
            if (role=="sdh" && wantedRole!="sdh")score-=6;
            if (t.Selected)score++;
            return score;
        }
        internal static SubtitleTrack PickCloud(List<SubtitleTrack> candidates, MediaItem item, MediaFile file, string pref, int best)
        {
            return candidates.Select(s=>new { Sub=s, Fit=EpisodeRankTrack(item,file,s) })
                .Where(c=>c.Fit>0).Select(c=>new { c.Sub,c.Fit,Score=Rank(Cloud(c.Sub),pref) })
                .Where(c=>c.Score>best).OrderByDescending(c=>c.Score).ThenByDescending(c=>c.Fit)
                .ThenByDescending(c=>c.Sub.Provider==file.Provider).ThenByDescending(c=>c.Sub.IsDefault)
                .Select(c=>c.Sub).FirstOrDefault();
        }

        internal static MpvTrackInfo Pick(IEnumerable<MpvTrackInfo> tracks,string type,string pref)
        {
            var list = tracks as IList<MpvTrackInfo> ?? (tracks != null ? tracks.ToList() : new List<MpvTrackInfo>());
            return list.Where(t=>t.Type==type && !t.External)
                .Select(t=>new { Track=t, Score=Rank(t,pref,TrackOrdinal(t,list)) }).Where(x=>x.Score>=0)
                .OrderByDescending(x=>x.Score).Select(x=>x.Track).FirstOrDefault();
        }
    }
}
