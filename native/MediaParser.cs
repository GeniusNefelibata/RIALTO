using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Rialto
{
    public class GroupingResult
    {
        public List<MediaItem> Items = new List<MediaItem>();
        public int FilteredNoiseCount;
    }

    public static class MediaParser
    {
        private static readonly HashSet<string> VideoExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v", ".ts", ".m2ts", ".rmvb", ".mpg", ".mpeg", ".vob"
        };

        private static readonly HashSet<string> SubExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".ass", ".ssa", ".srt", ".vtt", ".sup"
        };

        private static readonly Regex SubFolderHintRe = new Regex(
            @"(字幕|外挂|双语|简英|繁英|中英|简中|繁中|简体|繁体|中字|subs?|subtitles?|captions?|ass|srt|pgs|chs|cht|bilingual)",
            RegexOptions.IgnoreCase);

        private static readonly Regex UnambiguousNoiseRe = new Regex(
            @"(\b(sample|trailer|teaser|featurette|behind[._\-\s]*the[._\-\s]*scenes?|deleted[._\-\s]*scenes?|making[._\-\s]*of|ncop|nced|creditless)\b|预告片?|先导片?|制作特辑|宣传片|片花|试看|样片|防走失|加群|公众号|关注|扫码|免责声明)",
            RegexOptions.IgnoreCase);
        private static readonly Regex ExtraFolderOnlyRe = new Regex(
            @"^(?:[\[【\(（]?\s*(?:extras?|bonus|specials?|featurettes?|behind[._\-\s]*the[._\-\s]*scenes?|deleted[._\-\s]*scenes?|interviews?|trailers?|samples?|promo|花絮|彩蛋|幕后|特辑|制作特辑|预告片?|宣传片|访谈|片头|片尾|广告|菜单)\s*[\]】\)）]?)(?:[\s._\-]*\d{0,2})?$",
            RegexOptions.IgnoreCase);
        private static readonly Regex DelimitedExtraSuffixRe = new Regex(
            @"(?:^|[\s._\-\[\(【（])(花絮|彩蛋|幕后|特辑|片头|片尾|广告|菜单|访谈|bonus|extras?|promo|interview)(?:$|[\s._\-\]\)】）])",
            RegexOptions.IgnoreCase);
        private static readonly Regex ShortOpEdRe = new Regex(
            @"(^|[\s._\-\[\(])(pv|cm|sp|op|ed)\d{0,2}($|[\s._\-\]\)])",
            RegexOptions.IgnoreCase);
        private static readonly Regex PersonalFileRe = new Regex(
            @"^(VID|IMG|MOV|PXL|DCIM|WX|MMexport|wx_camera|ScreenRecord|Screenshot|RPReplay|Record|Camera|douyin|kuaishou|bili|lv_0)[_\-\s]?\d+",
            RegexOptions.IgnoreCase);
        private static readonly Regex PersonalPathRe = new Regex(
            @"(微信视频|手机备份|相册备份|相机胶卷|录屏|屏幕录制|行车记录|监控录像|直播回放|抖音|快手|小红书|教程|网课|培训|讲座|公开课|考研|考公|真题|课件|作业|会议录像|演示视频|素材库|剪辑素材|模板|短视频)",
            RegexOptions.IgnoreCase);
        private static readonly Regex CourseEpRe = new Regex(@"第\s*\d{1,3}\s*[讲节课章]");
        private static readonly Regex GenericDirRe = new Regex(
            @"^(来自[：:].+|离线下载|云下载|BT下载|磁力下载|BT磁力链下载|迅雷下载|网盘下载|默认下载|接收文件|我的收藏|我的下载|我的网盘|全部文件|夸克全部文件|115\s*全部文件|115\s*根目录|夸克根目录|网盘根目录|我的资源|私人影院|个人影院|影视库|影视资源|影视大全|电影合集|剧集合集|电视剧合集|动漫合集|综艺合集|纪录片合集|高清电影|4K\s*电影|精选电影|经典电影|欧美电影|外国电影|华语电影|国产电影|动作片|科幻片|悬疑片|喜剧片|恐怖片|爱情片|剧情片|动画电影|电影|电视剧|剧集|连续剧|美剧|韩剧|日剧|英剧|国剧|国产剧|港剧|台剧|动漫|动画|番剧|国漫|日漫|纪录片|综艺|合集|全集|系列|全系列|正片|视频|影视|资源|收藏|下载|未分类|新建文件夹\d*|高分电影|蓝光|原盘|国语|粤语|英语|双语|中字|外挂字幕|内嵌字幕|内封字幕|字幕|未删减|修复版|高码率|剧场版|真人版|rialto|media|movies?|tv\s*shows?|series|anime|videos?|downloads?|bdmv|stream|video_ts|extras?|bonus|specials?|sp|4k|2k|1080p|1020p|720p|hdr|sdr|uhd)$",
            RegexOptions.IgnoreCase);
        private static readonly Regex GenericFileStemRe = new Regex(
            @"^(movie|video|film|main|feature|clip|media|play|stream|full|hd|uhd|bd|raw|正片|全集|主视频|视频|电影|完整版|未删减|高码率|蓝光|原盘|国语|粤语|英语|双语|中字)$",
            RegexOptions.IgnoreCase);
        private static readonly Regex MovieCollectionDirRe = new Regex(
            @"(电影|影史|豆瓣|top\s*\d+|排行榜|佳片|经典|片单|合集|全系列|系列|导演作品)",
            RegexOptions.IgnoreCase);
        private static readonly Regex SeasonDirRe = new Regex(
            @"^(?:[Ss](?:eason)?\s*0?(\d{1,2})|第\s*(\d{1,2}|[一二三四五六七八九十]+)\s*季)$",
            RegexOptions.IgnoreCase);
        private static readonly Regex SequelPartRe = new Regex(@"第\s*(\d{1,2}|[一二三四五六七八九十]+)\s*部");
        private static readonly Regex CollectionBundleRe = new Regex(
            @"(全系列|合集|全\d+-\d+部|全\d+部|\+[^+]+\+)",
            RegexOptions.IgnoreCase);

        // Quark anti-censorship obfuscation detectors:
        // 1. Uppercase mask sandwiched between CJK chars (大BB朝1566, 奥G赛, 是II相, 是A首A, 银BB手2049, 钢JJ金术师FA, 生GG机)
        // 2. Leading letter + CJK + trailing mask letter (I 行F)
        // 3. Repeated hyphen/dash obfuscation (S 升-华-危机--爆-发-叶)
        // 4. Single-char CJK spaced obfuscation (澳 德 塞)
        private static readonly Regex SandwichedMaskRe = new Regex(
            @"[\u4e00-\u9fa5](?!(?:AI|VR|AR|DNA|UFO|NBA|BBC|NHK|HBO|VIP|CEO|APP|CPU|GPU|USB|KTV|ATM|SOS|DIY|PK)(?:$|[^\u4e00-\u9fa5A-Z]))[A-Z]{1,3}[\u4e00-\u9fa5]");
        private static readonly Regex LeadingIndexMaskRe = new Regex(
            @"^[A-Za-z]\s+[\u4e00-\u9fa5]{1,8}[A-Z](?:$|[\s(（])");
        private static readonly Regex HyphenObfuscatedRe = new Regex(
            @"[\u4e00-\u9fa5]-[\u4e00-\u9fa5]-[\u4e00-\u9fa5]|--");
        private static readonly Regex SpacedCjkRe = new Regex(
            @"(?:^|[\s/])[\u4e00-\u9fa5](?:\s+[\u4e00-\u9fa5]){2,}(?:$|[\s/])");
        private static readonly Regex TwoCharSpacedCjkRe = new Regex(
            @"^[\u4e00-\u9fa5]\s+[\u4e00-\u9fa5]$");
        // CJK single-stroke radicals (丨 U+4E28, 丶 U+4E36, 丿 U+4E3F, 亅 U+4E85...) & vertical bars/symbols
        // inserted between CJK characters to bypass cloud-drive keyword filters (e.g. 黑丨镜, 权|力|的|游|戏)
        private static readonly Regex CjkAntiCensorSepRe = new Regex(
            @"(?<=[\u4e00-\u9fa5])\s*[丨丶丿乀乁乚乛亅\|｜¦‖╱╲★☆※➕✚✖✕]\s*(?=[\u4e00-\u9fa5])");

        // Composite technical/edition/subtitle/danmaku token stripper (for detecting edition-only folders & cleaning titles)
        private static readonly Regex EditionTokenRe = new Regex(
            @"((?:全|无)?弹幕版?|(?:内嵌|内封|外挂|软|硬|特效|人工|官方|原版|双语|简英|繁英|中英|中日|简中|繁中|简体|繁体|多国|纯英|国英|国粤|国语|粤语|英语|中文){1,5}(?:字幕|中字|双字|音轨|配音|简中|繁中)?|(?:4K|2K|AI|深度|高清)?修复版?|(?:蓝光|原盘|高清|纯净|无水印|限定|加长|未删减|重制|重映|珍藏|收藏|导演剪辑|真人)版?|字幕不遮挡原视频|高码率|已更新|全\d+-\d+部(?:合集)?|全\d+集|共\d+集|\d+-\d+季|\d+\s*部|合集|全系列|剧场版|\d+(?:\.\d+)?\s*(?:GB|MB|G)\b|\b(?:3840x2160|1920x1080|1280x720|2160p|1440p|1080[pi]|1020p|720p|480p|4k|2k|uhd|hdr10?\+?|sdr|dovi|dv|blu-?ray|bdrip|bdremux|web-?dl|webrip|remux|extended|directors?\.?cut|uncut|unrated|x\.?265|x\.?264|h\.?265|h\.?264|hevc|avc|10bit|8bit|atmos|truehd|flac|aac\d*(?:\.\d+)?|dts(?:-?hd)?|ddp\d*(?:\.\d+)?|ac3|2audio|v\d+(?:\.\d+)?)\b)",
            RegexOptions.IgnoreCase);

        private static readonly Regex TvPathHintRe = new Regex(
            @"(电视剧|剧集|美剧|韩剧|日剧|英剧|国剧|国产剧|港剧|台剧|全\s*\d+\s*集|共\s*\d+\s*集|\d+-\d+季)",
            RegexOptions.IgnoreCase);
        private static readonly HashSet<int> ResolutionNums = new HashSet<int> { 480, 720, 1020, 1080, 2160 };

        /// <summary>
        /// Strip ASCII control characters (0x00-0x1F) occasionally embedded in cloud filenames
        /// (e.g. legacy Blu-ray packs) that break Path APIs or extension matching.
        /// </summary>
        public static string StripControlChars(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            bool dirty = false;
            for (int i = 0; i < name.Length; i++)
            {
                if (name[i] <= '\x1f') { dirty = true; break; }
            }
            if (!dirty) return name;
            var sb = new System.Text.StringBuilder(name.Length);
            for (int i = 0; i < name.Length; i++)
            {
                if (name[i] > '\x1f') sb.Append(name[i]);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Pure string extension extraction that never throws on cloud filenames containing NTFS-illegal
        /// or ASCII control characters (0x00-0x1F, | " &lt; &gt;).
        /// </summary>
        public static string SafeGetExtension(string name)
        {
            string clean = StripControlChars(name).TrimEnd();
            if (clean.Length == 0) return "";
            int slash = clean.LastIndexOfAny(new[] { '/', '\\' });
            int dot = clean.LastIndexOf('.');
            if (dot <= slash + 1 || dot == clean.Length - 1) return "";
            return clean.Substring(dot);
        }

        public static string SafeGetFileNameWithoutExtension(string name)
        {
            string clean = StripControlChars(name).TrimEnd();
            if (clean.Length == 0) return "";
            int slash = clean.LastIndexOfAny(new[] { '/', '\\' });
            string leaf = slash >= 0 ? clean.Substring(slash + 1) : clean;
            int dot = leaf.LastIndexOf('.');
            return dot > 0 ? leaf.Substring(0, dot) : leaf;
        }

        public static bool IsVideo(string name)
        {
            return VideoExts.Contains(SafeGetExtension(name));
        }

        public static bool IsSubtitle(string name)
        {
            return SubExts.Contains(SafeGetExtension(name));
        }

        public static bool HasCjk(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (char c in s)
            {
                if (c >= '\u4E00' && c <= '\u9FFF') return true;
            }
            return false;
        }

        public static bool IsObfuscatedText(string raw)
        {
            string s = (raw ?? "").Trim();
            if (s.Length == 0) return false;
            return SandwichedMaskRe.IsMatch(s)
                || LeadingIndexMaskRe.IsMatch(s)
                || HyphenObfuscatedRe.IsMatch(s)
                || SpacedCjkRe.IsMatch(s)
                || CjkAntiCensorSepRe.IsMatch(s)
                || TitleDeobfuscator.HasEmojiOrRadical(s)
                || Regex.IsMatch(s, @"[\u4e00-\u9fa5][a-z]{1,6}[\u4e00-\u9fa5]")
                || Regex.IsMatch(s, @"(?:^|[^\u4e00-\u9fa5])[\u4e00-\u9fa5](?:\s*\.\s*[\u4e00-\u9fa5])+(?:$|[^\u4e00-\u9fa5])");
        }

        public static string StripCjkAntiCensorSeparators(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string cur = s;
            for (int i = 0; i < 6; i++)
            {
                string next = CjkAntiCensorSepRe.Replace(cur, "");
                if (next == cur) break;
                cur = next;
            }
            return cur;
        }

        public static string CollapseSpacedCjk(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string t = StripCjkAntiCensorSeparators(s);
            if (SpacedCjkRe.IsMatch(t) || TwoCharSpacedCjkRe.IsMatch(t.Trim()))
            {
                return Regex.Replace(t, @"(?<=[\u4e00-\u9fa5])\s+(?=[\u4e00-\u9fa5])", "");
            }
            return t;
        }

        private static string ExtractTitleFromBrackets(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            var ms = Regex.Matches(raw, @"[\[【「『《]([^\]】」』》]+)[\]】」』》]");
            string fallbackEn = "";
            foreach (Match m in ms)
            {
                string v = m.Groups[1].Value.Trim();
                if (v.Length < 2) continue;
                if (Regex.IsMatch(v, @"^\d+$")) continue;
                if (SeasonDirRe.IsMatch(v) || GenericDirRe.IsMatch(v)) continue;
                string stripped = EditionTokenRe.Replace(v, " ");
                stripped = Regex.Replace(stripped, @"[\s\p{P}\p{S}\d]+", "");
                if (stripped.Length < 2 || GenericDirRe.IsMatch(stripped)) continue;
                if (Regex.IsMatch(v, @"^(?:压制|字幕组|官译|国英|国粤|中英|双语|简英|繁英|内嵌|内封|外挂|特效|弹幕|高码|修复|未删减|蓝光|原盘|杜比|无水印)", RegexOptions.IgnoreCase))
                    continue;
                if (HasCjk(v)) return v;
                if (string.IsNullOrEmpty(fallbackEn)) fallbackEn = v;
            }
            return fallbackEn;
        }

        public static bool IsTechnicalOrEditionOnly(string folderName)
        {
            string s = (folderName ?? "").Trim();
            if (s.Length == 0) return true;
            if (GenericDirRe.IsMatch(s) || SeasonDirRe.IsMatch(s)) return true;
            if (Regex.IsMatch(s, @"^(?:[Ee][Pp]?0*\d{1,4}|[Ss]0*\d{1,2}[Ee][Pp]?0*\d{1,4}|0*\d{1,3}\s*[集话話])$")) return true;

            string stripped = Regex.Replace(s, @"\[[^\]]*\]|【[^】]*】|\([^)]*\)|（[^）]*）", " ");
            stripped = EditionTokenRe.Replace(stripped, " ");
            string keepDigits = Regex.Replace(stripped, @"[\s\p{P}\p{S}]+", "");
            if (Regex.IsMatch(keepDigits, @"^(?:19|20)\d{2}$") &&
                (Regex.IsMatch(s, @"[\(（]\s*(?:19|20)\d{2}\s*[\)）]") || Regex.Matches(s, @"(?<!\d)(?:19|20)\d{2}(?!\d)").Count >= 2))
                return false;
            stripped = Regex.Replace(stripped, @"[\s\p{P}\p{S}\d]+", "");
            if (stripped.Length >= 2 && !GenericDirRe.IsMatch(stripped)) return false;

            // Check if a bracket like `【庆余年】4K高码率` or `[漫长的季节] HDR` carries the actual title!
            string bracketTitle = ExtractTitleFromBrackets(s);
            if (bracketTitle.Length >= 2) return false;

            return true;
        }

        public static MediaQuality ParseQuality(string name, string parentFolder = "")
        {
            var q = ParseQualitySingle(name ?? "");
            // Fall back to immediate parent folder if filename (e.g. `01.mp4`) carries no resolution tag,
            // while avoiding multi-resolution bundle folders like `1080P+4K`.
            if (string.IsNullOrEmpty(q.Resolution) && !string.IsNullOrEmpty(parentFolder) && !parentFolder.Contains("+"))
            {
                var pq = ParseQualitySingle(parentFolder);
                if (!string.IsNullOrEmpty(pq.Resolution)) q.Resolution = pq.Resolution;
                if (string.IsNullOrEmpty(q.Source) && !string.IsNullOrEmpty(pq.Source)) q.Source = pq.Source;
                if (!q.Hdr && pq.Hdr) q.Hdr = true;
                RebuildQualityLabel(q);
            }
            return q;
        }

        private static MediaQuality ParseQualitySingle(string s)
        {
            var q = new MediaQuality();
            if (Regex.IsMatch(s, @"(3840x2160|2160p|4k|uhd)", RegexOptions.IgnoreCase)) q.Resolution = "4K";
            else if (Regex.IsMatch(s, @"(2560x1440|1440p|2k)", RegexOptions.IgnoreCase)) q.Resolution = "2K";
            else if (Regex.IsMatch(s, @"(1920x1080|1080[pi])", RegexOptions.IgnoreCase)) q.Resolution = "1080P";
            else if (Regex.IsMatch(s, @"(1280x720|720p)", RegexOptions.IgnoreCase)) q.Resolution = "720P";

            if (Regex.IsMatch(s, @"(remux)", RegexOptions.IgnoreCase)) q.Source = "REMUX";
            else if (Regex.IsMatch(s, @"(blu-?ray|bdrip|bdremux|\bbd\b)", RegexOptions.IgnoreCase)) q.Source = "BluRay";
            else if (Regex.IsMatch(s, @"(web-?dl|webrip)", RegexOptions.IgnoreCase)) q.Source = "WEB-DL";

            q.Hdr = Regex.IsMatch(s, @"(?:\bhdr10?\+?|\bhdr\b|dovi|dolby\.?vision|\bdv\b)", RegexOptions.IgnoreCase);
            if (Regex.IsMatch(s, @"(hevc|x\.?265|h\.?265)", RegexOptions.IgnoreCase)) q.Codec = "H.265";
            else if (Regex.IsMatch(s, @"(avc|x\.?264|h\.?264)", RegexOptions.IgnoreCase)) q.Codec = "H.264";

            RebuildQualityLabel(q);
            return q;
        }

        private static void RebuildQualityLabel(MediaQuality q)
        {
            var parts = new List<string>();
            if (q.Resolution.Length > 0) parts.Add(q.Resolution);
            if (q.Source.Length > 0) parts.Add(q.Source);
            if (q.Hdr) parts.Add("HDR");
            q.Label = string.Join(" ", parts.ToArray());
        }

        public static List<MediaItem> GroupMedia(List<QuarkFileEntry> videos, List<QuarkFileEntry> subs, string rootName)
        {
            return GroupMediaWithIntent(videos, subs, rootName, true).Items;
        }

        public static GroupingResult GroupMediaWithIntent(
            List<QuarkFileEntry> videos,
            List<QuarkFileEntry> subs,
            string rootName,
            bool smartIntentFilter = true)
        {
            int filteredNoise = 0;

            // Step 1: Collapse Blu-ray BDMV / DVD VIDEO_TS fragments -> keep ONLY main feature stream per disc
            var discCollapsed = new List<QuarkFileEntry>();
            var discBuckets = new Dictionary<string, List<QuarkFileEntry>>(StringComparer.OrdinalIgnoreCase);
            foreach (var vf in videos)
            {
                string prov = string.IsNullOrEmpty(vf.Provider) ? "quark" : vf.Provider;
                string lp = (vf.Path ?? "").ToLowerInvariant();
                int bi = lp.IndexOf("/bdmv/", StringComparison.Ordinal);
                int vi = lp.IndexOf("/video_ts/", StringComparison.Ordinal);
                if (bi >= 0 || vi >= 0)
                {
                    string discRoot = prov + ":" + (bi >= 0 ? lp.Substring(0, bi) : lp.Substring(0, vi));
                    List<QuarkFileEntry> b;
                    if (!discBuckets.TryGetValue(discRoot, out b))
                    {
                        b = new List<QuarkFileEntry>();
                        discBuckets[discRoot] = b;
                    }
                    b.Add(vf);
                }
                else
                {
                    discCollapsed.Add(vf);
                }
            }
            foreach (var kv in discBuckets)
            {
                QuarkFileEntry main = null;
                foreach (var f in kv.Value)
                {
                    if (main == null || f.Size > main.Size) main = f;
                }
                if (main != null && (main.Size == 0 || main.Size >= 150L * 1024 * 1024))
                {
                    discCollapsed.Add(main);
                    filteredNoise += kv.Value.Count - 1;
                }
                else
                {
                    filteredNoise += kv.Value.Count;
                }
            }

            // Step 2: Filter non-cinema noise (extras, trailers, samples, personal/course clips)
            var cleanVideos = new List<QuarkFileEntry>();
            foreach (var vf in discCollapsed)
            {
                if (vf.Size > 0 && vf.Size < 5L * 1024 * 1024)
                {
                    filteredNoise++;
                    continue;
                }
                if (smartIntentFilter && IsNonCinemaNoise(vf))
                {
                    filteredNoise++;
                    continue;
                }
                cleanVideos.Add(vf);
            }

            // Step 3: Sibling directory cluster intent analysis (messy `01.mp4..46.mp4` TV folders!)
            var byDir = new Dictionary<string, List<QuarkFileEntry>>(StringComparer.OrdinalIgnoreCase);
            foreach (var vf in cleanVideos)
            {
                string prov = string.IsNullOrEmpty(vf.Provider) ? "quark" : vf.Provider;
                string d = prov + ":" + GetParentDir(vf.Path);
                List<QuarkFileEntry> list;
                if (!byDir.TryGetValue(d, out list))
                {
                    list = new List<QuarkFileEntry>();
                    byDir[d] = list;
                }
                list.Add(vf);
            }
            var tvClusterDirs = new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in byDir)
            {
                if (kv.Value.Count < 2) continue;
                int colonIdx = kv.Key.IndexOf(':');
                string rawDir = colonIdx >= 0 ? kv.Key.Substring(colonIdx + 1) : kv.Key;
                var inferred = InferDirectoryEpisodeCluster(kv.Value, rawDir);
                if (inferred != null) tvClusterDirs[kv.Key] = inferred;
            }

            // Step 4: Drop standalone tiny clips (<25MB) not in a TV cluster
            var eligible = new List<QuarkFileEntry>();
            foreach (var vf in cleanVideos)
            {
                string prov = string.IsNullOrEmpty(vf.Provider) ? "quark" : vf.Provider;
                string dirKey = prov + ":" + GetParentDir(vf.Path);
                int? sTmp, eTmp;
                bool hasExplicit = TryParseExplicitSeasonEpisode(SafeGetFileNameWithoutExtension(vf.Name), vf.Path, out sTmp, out eTmp);
                if (smartIntentFilter && !tvClusterDirs.ContainsKey(dirKey) && !hasExplicit && vf.Size > 0 && vf.Size < 25L * 1024 * 1024)
                {
                    filteredNoise++;
                    continue;
                }
                eligible.Add(vf);
            }

            // Step 5: Smart multi-signal title extraction + grouping
            var groups = new Dictionary<string, MediaItem>(StringComparer.OrdinalIgnoreCase);
            long now = JsonHelper.NowMs();

            foreach (var vf in eligible)
            {
                string baseName = SafeGetFileNameWithoutExtension(vf.Name);
                string ext = SafeGetExtension(vf.Name).TrimStart('.').ToLowerInvariant();
                string prov = string.IsNullOrEmpty(vf.Provider) ? "quark" : vf.Provider;
                string dir = GetParentDir(vf.Path);
                string dirKey = prov + ":" + dir;
                string parentFolderName = GetLeafName(dir);

                int? season = null;
                int? episode = null;
                bool isTv = TryParseExplicitSeasonEpisode(baseName, vf.Path, out season, out episode);
                Dictionary<string, int> cluster;
                if (!isTv && tvClusterDirs.TryGetValue(dirKey, out cluster))
                {
                    int epVal;
                    if (cluster.TryGetValue(vf.Fid, out epVal))
                    {
                        isTv = true;
                        episode = epVal;
                        season = ExtractSeasonFromPath(vf.Path) ?? 1;
                    }
                }
                // Single-episode folder fallback (e.g. `/黑镜/Season 1/01.mkv` or `/剧集/庆余年/01.mkv` with only 1 episode saved)
                if (!isTv)
                {
                    int singleEp;
                    string singlePre;
                    if (TryParseLooseEpisodeNumber(baseName, out singleEp, out singlePre) && string.IsNullOrEmpty(singlePre))
                    {
                        int? pathSeason = ExtractSeasonFromPath(vf.Path);
                        if (pathSeason.HasValue || TvPathHintRe.IsMatch(vf.Path ?? ""))
                        {
                            isTv = true;
                            episode = singleEp;
                            season = pathSeason ?? 1;
                        }
                    }
                }

                int? year = ParseBestYear(baseName, vf.Path);
                string primaryTitle, enAlias;
                ExtractBestTitleAndAlias(baseName, vf.Path, isTv, rootName, out primaryTitle, out enAlias);
                if (string.IsNullOrWhiteSpace(primaryTitle)) primaryTitle = baseName;
                if (isTv)
                {
                    string strippedPrimary = Regex.Replace(primaryTitle,
                        @"[\s·:：\-]*(?:第\s*(?:\d{1,2}|[一二三四五六七八九十]+)\s*季|Season\s*\d{1,2}|S0?\d{1,2})\s*$",
                        "", RegexOptions.IgnoreCase).Trim();
                    if (!string.IsNullOrWhiteSpace(strippedPrimary)) primaryTitle = strippedPrimary;
                    if (!string.IsNullOrEmpty(enAlias))
                    {
                        string strippedAlias = Regex.Replace(enAlias,
                            @"[\s·:：\-]*(?:Season\s*\d{1,2}|S0?\d{1,2})\s*$",
                            "", RegexOptions.IgnoreCase).Trim();
                        if (!string.IsNullOrWhiteSpace(strippedAlias)) enAlias = strippedAlias;
                    }
                }

                string kind = isTv ? "tv" : "movie";
                string category = InferCategory(vf.Path, isTv);
                string normTitle = NormalizeKey(primaryTitle);
                string key = kind + ":" + normTitle + ":" + (isTv ? "" : (year.HasValue ? year.Value.ToString() : ""));

                MediaItem item;
                if (!groups.TryGetValue(key, out item))
                {
                    item = new MediaItem
                    {
                        Id = (isTv ? "t_" : "m_") + AppStore.Sha1Short(key, 14),
                        Key = key,
                        Provider = string.IsNullOrEmpty(vf.Provider) ? "quark" : vf.Provider,
                        Kind = kind,
                        Category = category,
                        Title = primaryTitle,
                        RawTitle = primaryTitle,
                        AltTitle = enAlias ?? "",
                        Year = year,
                        Season = season,
                        AddedAt = vf.UpdatedAt > 0 ? vf.UpdatedAt : now,
                        UpdatedAt = now,
                        SourceRootName = rootName ?? "",
                        SourcePath = vf.Path ?? ""
                    };
                    groups[key] = item;
                }
                if (string.IsNullOrEmpty(item.AltTitle) && !string.IsNullOrEmpty(enAlias)) item.AltTitle = enAlias;
                if (year.HasValue && (!item.Year.HasValue || (isTv && year.Value < item.Year.Value))) item.Year = year;

                item.Files.Add(new MediaFile
                {
                    Provider = string.IsNullOrEmpty(vf.Provider) ? "quark" : vf.Provider,
                    Fid = vf.Fid,
                    PickCode = vf.PickCode ?? "",
                    ContentHash = vf.ContentHash,
                    Name = vf.Name,
                    Path = vf.Path,
                    Size = vf.Size,
                    Season = season,
                    Episode = episode,
                    Quality = ParseQuality(vf.Name, parentFolderName),
                    Ext = ext,
                    UpdatedAt = vf.UpdatedAt
                });
            }

            var result = new List<MediaItem>(groups.Values);
            foreach (var it in result)
            {
                if (it.Kind == "tv")
                {
                    it.Files = DeduplicateTvEpisodes(it.Files);
                    it.Files.Sort(delegate(MediaFile a, MediaFile b)
                    {
                        int sa = a.Season ?? 1, sb = b.Season ?? 1;
                        if (sa != sb) return sa.CompareTo(sb);
                        int ea = a.Episode ?? 0, eb = b.Episode ?? 0;
                        if (ea != eb) return ea.CompareTo(eb);
                        return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                    });
                }
                else
                {
                    it.Files.Sort(delegate(MediaFile a, MediaFile b) { return b.Size.CompareTo(a.Size); });
                }
                if (it.Files.Count > 0) it.DefaultFid = it.Files[0].Fid;
            }

            AttachSubtitlesByPath(result, subs);
            return new GroupingResult { Items = result, FilteredNoiseCount = filteredNoise };
        }

        /// <summary>
        /// When a TV season folder contains multiple editions of the exact same (Season, Episode)
        /// (e.g. `内嵌简英双语字幕 4K修复`, `全弹幕版 1080P`, `外挂简英双语字幕 1020P`),
        /// pick the single best clean edition per (Season, Episode) so episode buttons aren't
        /// tripled and auto-next doesn't replay the same episode 3 times.
        /// </summary>
        private static readonly Regex SplitPartRe = new Regex(
            @"(?:[\s._\-\[\(【（]+(?:part|pt|cd|disc|disk)\s*0?(\d+)(?:$|[\s._\-\]\)】）])|[\s._\-\[\(【（]+(上|中|下)(?:集|部|半|篇)?(?:$|[\s._\-\]\)】）]))",
            RegexOptions.IgnoreCase);

        private static string ExtractSplitPartTag(string name)
        {
            string stem = SafeGetFileNameWithoutExtension(name);
            if (string.IsNullOrEmpty(stem)) return "";
            Match m = SplitPartRe.Match(stem);
            if (!m.Success) return "";
            if (m.Groups[1].Success) return "p" + m.Groups[1].Value;
            if (m.Groups[2].Success) return "cn" + m.Groups[2].Value;
            return "";
        }

        private static bool IsValidShortTitle(string cleaned, string raw)
        {
            if (string.IsNullOrEmpty(cleaned)) return false;
            if (cleaned.Length >= 2) return true;
            char c = cleaned[0];
            if (c >= '\u4E00' && c <= '\u9FFF') return true;
            if (char.IsLetterOrDigit(c) && ParseYearFromSegment(raw ?? "").HasValue) return true;
            return false;
        }

        public static List<MediaFile> DeduplicateTvEpisodes(List<MediaFile> files)
        {
            if (files == null || files.Count <= 1) return files ?? new List<MediaFile>();
            var bestByKey = new Dictionary<string, MediaFile>(StringComparer.OrdinalIgnoreCase);
            var noSe = new List<MediaFile>();

            foreach (var f in files)
            {
                if (!f.Episode.HasValue)
                {
                    noSe.Add(f);
                    continue;
                }
                string prov = string.IsNullOrEmpty(f.Provider) ? "quark" : f.Provider.ToLowerInvariant();
                string part = ExtractSplitPartTag(f.Name);
                string k = prov + ":" + (f.Season ?? 1) + ":" + f.Episode.Value + (part.Length > 0 ? (":" + part) : "");
                MediaFile cur;
                if (!bestByKey.TryGetValue(k, out cur) || ScoreTvEditionFile(f) > ScoreTvEditionFile(cur))
                {
                    bestByKey[k] = f;
                }
            }
            var outList = new List<MediaFile>(bestByKey.Values);
            outList.AddRange(noSe);
            return outList;
        }

        public static List<MediaFile> CollapseBestEpisodeAcrossProviders(List<MediaFile> files)
        {
            if (files == null || files.Count <= 1) return files ?? new List<MediaFile>();
            var bestBySe = new Dictionary<string, MediaFile>();
            var noSe = new List<MediaFile>();
            foreach (var f in files)
            {
                if (!f.Episode.HasValue)
                {
                    noSe.Add(f);
                    continue;
                }
                string k = (f.Season ?? 1) + ":" + f.Episode.Value;
                MediaFile cur;
                if (!bestBySe.TryGetValue(k, out cur) || ScoreTvEditionFile(f) > ScoreTvEditionFile(cur))
                    bestBySe[k] = f;
            }
            var outList = new List<MediaFile>(bestBySe.Values);
            outList.AddRange(noSe);
            outList.Sort(delegate(MediaFile a, MediaFile b)
            {
                int sa = a.Season ?? 1, sb = b.Season ?? 1;
                if (sa != sb) return sa.CompareTo(sb);
                int ea = a.Episode ?? 0, eb = b.Episode ?? 0;
                if (ea != eb) return ea.CompareTo(eb);
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            return outList;
        }

        public static int ScoreTvEditionFile(MediaFile f)
        {
            int sc = 0;
            string res = f.Quality != null ? (f.Quality.Resolution ?? "") : "";
            if (res == "4K") sc += 45;
            else if (res == "2K") sc += 32;
            else if (res == "1080P") sc += 22;
            else if (res == "720P") sc += 10;

            string src = f.Quality != null ? (f.Quality.Source ?? "") : "";
            if (src == "REMUX") sc += 12;
            else if (src == "BluRay") sc += 8;
            else if (src == "WEB-DL") sc += 5;

            string path = f.Path ?? "";
            if (!path.Contains("弹幕")) sc += 18;
            if (f.Quality != null && f.Quality.Hdr) sc += 4;
            sc += (int)Math.Min(12, f.Size / (250L * 1024 * 1024));
            return sc;
        }

        private static bool IsNonCinemaNoise(QuarkFileEntry vf)
        {
            string baseName = SafeGetFileNameWithoutExtension(vf.Name);
            string fullPath = vf.Path ?? "";
            string parentName = GetLeafName(GetParentDir(fullPath));

            if (PersonalFileRe.IsMatch(baseName)) return true;
            if (PersonalPathRe.IsMatch(fullPath)) return true;
            if (CourseEpRe.IsMatch(baseName) && !TvPathHintRe.IsMatch(fullPath)) return true;
            if (UnambiguousNoiseRe.IsMatch(baseName) || UnambiguousNoiseRe.IsMatch(parentName))
            {
                if (vf.Size == 0 || vf.Size < 900L * 1024 * 1024) return true;
            }
            if (vf.Size == 0 || vf.Size < 900L * 1024 * 1024)
            {
                int? sTmp, eTmp;
                bool hasExplicitEp = TryParseExplicitSeasonEpisode(baseName, fullPath, out sTmp, out eTmp);
                // Only drop dedicated extras/bonus folders when the file is NOT an explicit numbered TV episode
                // (avoids dropping TV series titled `Extras`, `广告狂人`, `菜单`, etc.)
                if (!hasExplicitEp && ExtraFolderOnlyRe.IsMatch(parentName.Trim()))
                    return true;
                // For ambiguous single-word tags (菜单/广告/访谈/bonus/interview), only treat as noise when it appears
                // AFTER a real title prefix (e.g. `阿凡达.花絮.mkv`), never when it IS the title (`菜单 (2022).mkv`, `Interview with the Vampire.mkv`).
                if (!hasExplicitEp)
                {
                    Match dm = DelimitedExtraSuffixRe.Match(baseName);
                    if (dm.Success && dm.Index >= 2)
                    {
                        string before = baseName.Substring(0, dm.Index).Trim(' ', '.', '_', '-', '[', '(', '【', '（');
                        if (before.Length >= 2) return true;
                    }
                }
            }
            if (ShortOpEdRe.IsMatch(baseName) && (vf.Size == 0 || vf.Size < 450L * 1024 * 1024)) return true;
            return false;
        }

        private static Dictionary<string, int> InferDirectoryEpisodeCluster(List<QuarkFileEntry> dirFiles, string dirPath)
        {
            if (dirFiles.Any(delegate(QuarkFileEntry f) { return SequelPartRe.IsMatch(f.Name ?? ""); })) return null;
            var distinctYears = new HashSet<int>();
            foreach (var f in dirFiles)
            {
                int? y = ParseYearFromSingle(SafeGetFileNameWithoutExtension(f.Name));
                if (y.HasValue) distinctYears.Add(y.Value);
            }
            if (distinctYears.Count >= 2) return null;

            var extracted = new Dictionary<string, int>();
            var prefixes = new List<string>();
            int explicitCount = 0;

            foreach (var vf in dirFiles)
            {
                string baseName = SafeGetFileNameWithoutExtension(vf.Name);
                int? s, e;
                if (TryParseExplicitSeasonEpisode(baseName, vf.Path, out s, out e) && e.HasValue)
                {
                    explicitCount++;
                    extracted[vf.Fid] = e.Value;
                    continue;
                }
                int epNum;
                string prefix;
                if (TryParseLooseEpisodeNumber(baseName, out epNum, out prefix))
                {
                    extracted[vf.Fid] = epNum;
                    prefixes.Add(NormalizeKey(prefix));
                }
            }

            if (explicitCount >= 2 && extracted.Count >= dirFiles.Count * 0.6) return extracted;
            if (extracted.Count >= 2 && extracted.Count >= dirFiles.Count * 0.7)
            {
                var uniq = new HashSet<int>(extracted.Values);
                if (uniq.Count < 2) return null;
                int minEp = uniq.Min(), maxEp = uniq.Max();
                if (minEp < 0 || minEp > 500 || maxEp > 1500) return null;

                var nonEmpty = prefixes.Where(delegate(string p) { return p.Length > 0; }).ToList();
                if (nonEmpty.Count == 0) return extracted;
                int dominant = nonEmpty.GroupBy(delegate(string p) { return p; }).Max(delegate(IGrouping<string, string> g) { return g.Count(); });
                if (dominant >= nonEmpty.Count * 0.65) return extracted;

                // Support per-episode subtitle filenames (`01 漫长的秋天.mkv`, `02 响亮的名字.mkv`, ...) inside a specific show/season folder,
                // while avoiding misclassifying numbered movie collections (`/宫崎骏/01 千与千寻.mkv`, `02 龙猫.mkv`) where files are feature-film sized.
                string parentLeaf = GetLeafName(dirPath);
                bool hasSeasonOrTvHint = ExtractSeasonFromPath(dirPath) != null || TvPathHintRe.IsMatch(dirPath ?? "");
                bool isSpecificShowDir = !string.IsNullOrEmpty(parentLeaf)
                    && !IsTechnicalOrEditionOnly(parentLeaf)
                    && !CollectionBundleRe.IsMatch(parentLeaf)
                    && !MovieCollectionDirRe.IsMatch(parentLeaf);
                bool isContiguousSeq = uniq.Count >= 3 && minEp <= 2 && maxEp <= uniq.Count + 4;
                bool looksLikeFeatureMovies = !hasSeasonOrTvHint && nonEmpty.Count >= 3 && dominant <= 1
                    && dirFiles.All(delegate(QuarkFileEntry f) { return f.Size >= 1500L * 1024 * 1024; });
                if ((hasSeasonOrTvHint && minEp <= 5) || (isSpecificShowDir && isContiguousSeq && !looksLikeFeatureMovies))
                    return extracted;
            }
            return null;
        }

        private static bool TryParseLooseEpisodeNumber(string baseName, out int epNum, out string prefix)
        {
            epNum = 0;
            prefix = "";
            string s = Regex.Replace(baseName ?? "", @"[\[【\(（][^\]】\)）]*(?:4k|2k|1080[pi]|720p|hdr|sdr|hevc|x265|x264|中字|双语|国语|粤语|字幕|修复|未删减|高码|蓝光|原盘|WEB)[^\]】\)）]*[\]】\)）]", " ", RegexOptions.IgnoreCase);
            string stripped = StripTechnicalTags(s).Trim(' ', '-', '_', '.', '·');
            if (stripped.Length == 0) return false;

            Match m = Regex.Match(stripped, @"^0*(\d{1,3})$");
            if (m.Success)
            {
                int n = int.Parse(m.Groups[1].Value);
                if (n >= 1 && n <= 999 && !ResolutionNums.Contains(n)) { epNum = n; return true; }
            }
            m = Regex.Match(stripped, @"^(.*?)[\s._\-\(\[【（]+0*(\d{1,3})[\)\]】）]?$");
            if (m.Success)
            {
                string pre = m.Groups[1].Value.Trim();
                int n = int.Parse(m.Groups[2].Value);
                if (n >= 1 && n <= 999 && !ResolutionNums.Contains(n) && !pre.EndsWith("第"))
                {
                    epNum = n;
                    prefix = pre;
                    return true;
                }
            }
            m = Regex.Match(stripped, @"^0*(\d{1,3})[\s._\-]+(.+)$");
            if (m.Success)
            {
                int n = int.Parse(m.Groups[1].Value);
                if (n >= 1 && n <= 999 && !ResolutionNums.Contains(n))
                {
                    epNum = n;
                    prefix = m.Groups[2].Value.Trim();
                    return true;
                }
            }
            return false;
        }

        private static void ExtractBestTitleAndAlias(string baseName, string fullPath, bool isTv, string rootName, out string primary, out string enAlias)
        {
            string fileCand = CleanTitleCandidate(baseName);
            var segs = (fullPath ?? "").Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            string normRoot = NormalizeKey(rootName ?? "");

            string folderCand = "";
            string folderRaw = "";
            int folderScore = -999;
            string rootFallbackCand = "";
            string rootFallbackRaw = "";
            int lastDir = segs.Length - 2;
            for (int i = lastDir; i >= Math.Max(0, lastDir - 4); i--)
            {
                string seg = segs[i].Trim();
                if (IsTechnicalOrEditionOnly(seg)) continue;
                if (isTv && Regex.IsMatch(seg, @"^(?:第\s*(?:\d{1,2}|[一二两三四五六七八九十]+)\s*部|ova|oad|特别篇|番外篇?)$", RegexOptions.IgnoreCase)) continue;

                string cleaned = CleanFolderCandidate(seg, isTv);
                bool cleanedIsYearTitle = cleaned.Length == 4 && cleaned.All(char.IsDigit) && (cleaned.StartsWith("19") || cleaned.StartsWith("20"));
                if (!IsValidShortTitle(cleaned, seg) || (!cleanedIsYearTitle && cleaned.Length >= 2 && IsTechnicalOrEditionOnly(cleaned))) continue;

                // Prefer inner show/movie folder over user's scan root folder,
                // BUT remember scan root as fallback when all inner dirs were Season/4K/edition folders!
                if (i == 0 && segs.Length >= 3 && !string.IsNullOrEmpty(normRoot) && NormalizeKey(seg) == normRoot)
                {
                    rootFallbackCand = cleaned;
                    rootFallbackRaw = seg;
                    continue;
                }

                int depthFromFile = lastDir - i;
                int sc = ScoreTitleCandidate(cleaned, seg) - depthFromFile * 4;
                if (sc > folderScore)
                {
                    folderScore = sc;
                    folderCand = cleaned;
                    folderRaw = seg;
                }
            }
            if (string.IsNullOrEmpty(folderCand) && !string.IsNullOrEmpty(rootFallbackCand))
            {
                folderCand = rootFallbackCand;
                folderRaw = rootFallbackRaw;
                folderScore = ScoreTitleCandidate(folderCand, folderRaw);
            }

            int fileScore = ScoreTitleCandidate(fileCand, baseName ?? "");
            bool allDigits = fileCand.Length > 0 && fileCand.All(char.IsDigit);
            bool isYearTitle = allDigits && fileCand.Length == 4 && (fileCand.StartsWith("19") || fileCand.StartsWith("20"));
            bool validSingleChar = IsValidShortTitle(fileCand, baseName ?? "");
            bool isGenericOrEmptyFile = !validSingleChar
                || (allDigits && !isYearTitle && !validSingleChar)
                || GenericFileStemRe.IsMatch(fileCand)
                || (fileCand.Length >= 2 && IsTechnicalOrEditionOnly(fileCand));
            // In TV folders, filenames starting with a bare episode index (`01 副标题.mkv`, `01.EpisodeName.mkv`) carry an episode subtitle rather than the series name.
            bool isBareEpPrefixedTvFile = isTv && Regex.IsMatch((baseName ?? "").Trim(), @"^0*\d{1,3}(?:[\s._\-]+|$)");

            string chosenRaw;
            if (isGenericOrEmptyFile || (isBareEpPrefixedTvFile && !string.IsNullOrEmpty(folderCand)))
                chosenRaw = !string.IsNullOrEmpty(folderCand) ? folderCand : fileCand;
            else if (isTv && !string.IsNullOrEmpty(folderCand) && folderScore >= fileScore + 15) chosenRaw = folderCand;
            else if (!string.IsNullOrEmpty(folderCand) && fileScore < 10 && folderScore > fileScore) chosenRaw = folderCand;
            else chosenRaw = fileCand;

            SplitBilingualTitle(chosenRaw, out primary, out enAlias);

            // Only adopt Chinese folder title over an English filename when the folder is CLEAN (not obfuscated / not a collection or category folder)
            if (!HasCjk(primary) && HasCjk(folderCand) && !IsObfuscatedText(folderRaw) && !CollectionBundleRe.IsMatch(folderRaw) && !MovieCollectionDirRe.IsMatch(folderRaw))
            {
                string fPrim, fEn;
                SplitBilingualTitle(folderCand, out fPrim, out fEn);
                if (fPrim.Length >= 2)
                {
                    if (string.IsNullOrEmpty(enAlias) && !GenericFileStemRe.IsMatch(primary)) enAlias = primary;
                    if ((!isTv && !SequelPartRe.IsMatch(fPrim)) || isTv) primary = fPrim;
                }
            }
            if (string.IsNullOrWhiteSpace(primary)) primary = chosenRaw;
        }

        private static int ScoreTitleCandidate(string cleaned, string raw)
        {
            if (!IsValidShortTitle(cleaned, raw)) return -100;
            bool allDigits = cleaned.All(char.IsDigit);
            bool isYearTitle = allDigits && cleaned.Length == 4 && (cleaned.StartsWith("19") || cleaned.StartsWith("20"));
            if (allDigits && !isYearTitle && cleaned.Length > 1) return -90;
            if (!isYearTitle && cleaned.Length >= 2 && (GenericFileStemRe.IsMatch(cleaned) || IsTechnicalOrEditionOnly(cleaned))) return -85;
            int sc = 20;
            if (IsObfuscatedText(raw ?? "")) sc -= 60;
            if (CollectionBundleRe.IsMatch(raw ?? "")) sc -= 55;
            if (HasCjk(cleaned)) sc += 25;
            if (cleaned.Length >= 2 && cleaned.Length <= 28) sc += 10;
            if (cleaned.Length > 40) sc -= 15;
            return sc;
        }

        private static void SplitBilingualTitle(string title, out string primary, out string enAlias)
        {
            string t = (title ?? "").Trim();
            Match m = Regex.Match(t, @"^([\u4e00-\u9fa5][\u4e00-\u9fa5\d：:·\-\s]{0,30})\s+([A-Za-z][A-Za-z0-9\s:'\-]{2,})$");
            if (m.Success && m.Groups[1].Value.Trim().Length >= 2)
            {
                primary = m.Groups[1].Value.Trim();
                enAlias = m.Groups[2].Value.Trim();
                return;
            }
            m = Regex.Match(t, @"^([A-Za-z][A-Za-z0-9\s:'\-]{2,})\s+([\u4e00-\u9fa5][\u4e00-\u9fa5\d：:·\-\s]{1,30})$");
            if (m.Success && m.Groups[2].Value.Trim().Length >= 2)
            {
                primary = m.Groups[2].Value.Trim();
                enAlias = m.Groups[1].Value.Trim();
                return;
            }
            primary = t;
            enAlias = HasCjk(t) ? "" : t;
        }

        private static string InferCategory(string fullPath, bool isTv)
        {
            string p = fullPath ?? "";
            if (Regex.IsMatch(p, @"(纪录片|记录片|documentary|bbc|国家地理|探索频道|discovery|nhk)", RegexOptions.IgnoreCase)) return "documentary";
            if (Regex.IsMatch(p, @"(综艺|真人秀|脱口秀|晚会|演唱会|concert|variety)", RegexOptions.IgnoreCase)) return "variety";
            if (Regex.IsMatch(p, @"(动漫|动画|番剧|国漫|日漫|anime|ova|oad)", RegexOptions.IgnoreCase)) return "anime";
            return isTv ? "tv" : "movie";
        }

        private static bool TryParseExplicitSeasonEpisode(string name, string fullPath, out int? season, out int? episode)
        {
            season = null;
            episode = null;

            Match m = Regex.Match(name ?? "", @"[Ss](\d{1,2})\s*[Ee][Pp]?(\d{1,4})");
            if (m.Success)
            {
                season = int.Parse(m.Groups[1].Value);
                episode = int.Parse(m.Groups[2].Value);
                return true;
            }
            m = Regex.Match(name ?? "", @"第\s*(\d{1,3})\s*[集话話]");
            if (m.Success)
            {
                episode = int.Parse(m.Groups[1].Value);
                season = ExtractSeasonFromPath(fullPath ?? name) ?? 1;
                return true;
            }
            m = Regex.Match(name ?? "", @"(?:^|[\s._\-\[\(【（])0*(\d{1,3})\s*[集话話](?:$|[\s._\-\]\)】）])");
            if (m.Success)
            {
                episode = int.Parse(m.Groups[1].Value);
                season = ExtractSeasonFromPath(fullPath ?? name) ?? 1;
                return true;
            }
            m = Regex.Match(name ?? "", @"(?:^|[\s._\-\[\(【（])[Ee][Pp]?0*(\d{1,3})(?:$|[\s._\-\]\)】）\u4e00-\u9fa5])");
            if (m.Success)
            {
                season = ExtractSeasonFromPath(fullPath ?? name) ?? 1;
                episode = int.Parse(m.Groups[1].Value);
                return true;
            }
            return false;
        }

        private static int? ParseChineseSeasonNum(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            var digits = new Dictionary<char, int>
            {
                { '一', 1 }, { '二', 2 }, { '两', 2 }, { '三', 3 }, { '四', 4 },
                { '五', 5 }, { '六', 6 }, { '七', 7 }, { '八', 8 }, { '九', 9 }
            };
            if (raw == "十") return 10;
            int tenIdx = raw.IndexOf('十');
            if (tenIdx >= 0)
            {
                int tens = 1;
                if (tenIdx > 0)
                {
                    if (!digits.TryGetValue(raw[0], out tens)) return null;
                }
                int ones = 0;
                if (tenIdx + 1 < raw.Length)
                {
                    if (!digits.TryGetValue(raw[tenIdx + 1], out ones)) return null;
                }
                return tens * 10 + ones;
            }
            int single;
            if (raw.Length == 1 && digits.TryGetValue(raw[0], out single)) return single;
            return null;
        }

        private static int? ExtractSeasonFromPath(string path)
        {
            var segs = (path ?? "").Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = segs.Length - 1; i >= 0; i--)
            {
                Match m = Regex.Match(segs[i], @"第\s*(\d{1,2}|[一二两三四五六七八九十]+)\s*季|[Ss]eason\s*0?(\d{1,2})|(?:^|[\s._\-\[])[Ss]0?(\d{1,2})(?:$|[\s._\-\]])");
                if (m.Success)
                {
                    string raw = m.Groups[1].Success ? m.Groups[1].Value : (m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value);
                    int val;
                    if (int.TryParse(raw, out val)) return val;
                    int? cn = ParseChineseSeasonNum(raw);
                    if (cn.HasValue) return cn.Value;
                }
                if (Regex.IsMatch(segs[i].Trim(), @"^(?:ova|oad|specials?|sp|特别篇|番外篇?)$", RegexOptions.IgnoreCase))
                    return 0;
            }
            // Fallback for Chinese TV shows organized by `第一部` / `第二部` folders (when no `第X季` folder exists)
            for (int i = segs.Length - 2; i >= 0; i--)
            {
                Match mp = Regex.Match(segs[i].Trim(), @"^第\s*(\d{1,2}|[一二两三四五六七八九十]+)\s*部$");
                if (!mp.Success) continue;
                int pv;
                if (int.TryParse(mp.Groups[1].Value, out pv) && pv > 0) return pv;
                int? pcn = ParseChineseSeasonNum(mp.Groups[1].Value);
                if (pcn.HasValue && pcn.Value > 0) return pcn.Value;
            }
            return null;
        }

        /// <summary>
        /// Walks from filename -> closest parent -> outer ancestor so a specific movie/show year
        /// like `钢之炼金术师（2003）` or `香巴拉的征服者（2005）` is NEVER shadowed by an outer
        /// collection wrapper like `D 钢JJ金术师FA (2009)`.
        /// </summary>
        private static int? ParseBestYear(string baseName, string fullPath)
        {
            int? y = ParseYearFromSegment(baseName);
            if (y.HasValue) return y;

            var segs = (fullPath ?? "").Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            bool sawSpecificChild = false;
            for (int i = segs.Length - 2; i >= 0; i--)
            {
                string seg = segs[i].Trim();
                // Stop climbing once we hit a multi-work collection folder if we already passed a specific child folder
                if (sawSpecificChild && CollectionBundleRe.IsMatch(seg)) break;

                int? sy = ParseYearFromSegment(seg);
                if (sy.HasValue) return sy;

                if (!IsTechnicalOrEditionOnly(seg)) sawSpecificChild = true;
            }
            return null;
        }

        private static int? ParseYearFromSegment(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            Match m = Regex.Match(s, @"[\(（]\s*(19[4-9]\d|20[0-3]\d)(?:-\d{1,2})?\s*[\)）]");
            if (m.Success) return int.Parse(m.Groups[1].Value);
            return ParseYearFromSingle(s);
        }

        private static int? ParseYearFromSingle(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            string cleaned = Regex.Replace(s, @"(19|20)\d{2}年(?:重新|修复|重制|重映|4k)", "", RegexOptions.IgnoreCase);
            MatchCollection ms = Regex.Matches(cleaned, @"(?<!\d)(19[4-9]\d|20[0-3]\d)(?!\d)");
            if (ms.Count > 0)
            {
                int y;
                if (int.TryParse(ms[ms.Count - 1].Groups[1].Value, out y)) return y;
            }
            return null;
        }

        private static string StripTechnicalTags(string raw)
        {
            string s = raw ?? "";
            s = Regex.Replace(s, @"\b(3840x2160|1920x1080|1280x720|2160p|1440p|1080[pi]|1020p|720p|480p|4k|2k|uhd|hdr10?\+?|sdr|dovi|dv|blu-?ray|bdrip|bdremux|web-?dl|webrip|remux|extended|directors?\.?cut|uncut|unrated|x\.?265|x\.?264|h\.?265|h\.?264|hevc|avc|10bit|8bit|atmos|truehd|flac|aac\d*(?:\.\d+)?|dts(?:-?hd)?|ddp\d*(?:\.\d+)?|ac3|2audio|v\d+(?:\.\d+)?)\b.*$", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"((?:全|无)?弹幕版?|(?:内嵌|内封|外挂|软|硬|特效|人工|官方|原版)(?:双语|简英|繁英|中英|中日|简中|繁中|简体|繁体|多国|纯英|国英|国粤)?(?:字幕|中字|双字|简中|繁中)?|限定版|加长版|导演剪辑版|未删减版?|蓝光原盘|修复版|深度修复|4K修复|珍藏版|收藏版|高码率|国英双语|国粤双语|国英多音轨|中英双字|简英双语字幕|英语中字|已更新|全\d+集|共\d+集|全\d+季|共\d+季|全?\d+-\d+季|\d+(?:\.\d+)?G).*$", "", RegexOptions.IgnoreCase);
            return s;
        }

        private static string CleanTitleCandidate(string baseName)
        {
            string s = baseName ?? "";
            var brackets = Regex.Matches(s, @"\[([^\]]+)\]");
            if (brackets.Count > 0 && s.StartsWith("["))
            {
                foreach (Match bm in brackets)
                {
                    string v = bm.Groups[1].Value.Trim();
                    if (HasCjk(v) && !Regex.IsMatch(v, @"(合集|全系列|字幕|音轨|蓝光|原盘|杜比|压制|国英|中字|4K|HDR|修复|高码率)", RegexOptions.IgnoreCase))
                    {
                        string after = s.Substring(bm.Index + bm.Length);
                        after = Regex.Replace(after, @"\[[^\]]*\]|【[^】]*】", " ");
                        after = Regex.Replace(after, @"[Ss]\d{1,2}\s*[Ee][Pp]?\d{1,4}.*$", "");
                        after = Regex.Replace(after, @"(?<!\d)(19[4-9]\d|20[0-3]\d)(?!\d).*$", "");
                        after = StripTechnicalTags(Regex.Replace(after, @"[._]+", " ")).Trim(' ', '-', '_', '.', '：', ':');
                        return (after.Length >= 4 && !HasCjk(after)) ? (v + " " + after) : v;
                    }
                }
            }

            s = Regex.Replace(s, @"《([^》]+)》", "$1 ");
            s = Regex.Replace(s, @"\[[^\]]*\]|【[^】]*】|「[^」]*」|『[^』]*』", " ");
            s = Regex.Replace(s, @"[\(（][^\)）]*(3840|1920|2160|1080|1020|720|4k|hdr|sdr|bluray|bdrip|\bbd\b|web|x\.?265|x\.?264|hevc|flac|aac|atmos|truehd|国语|中字|字幕|限定|加长|未删减|已更新|修复|弹幕)[^\)）]*[\)）]", " ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"[\(（]\s*(19[4-9]\d|20[0-3]\d)(?:-\d{1,2})?\s*[\)）].*$", "");
            s = Regex.Replace(s, @"[Ss]\d{1,2}\s*[Ee][Pp]?\d{1,4}.*$", "");
            s = Regex.Replace(s, @"第\s*\d{1,3}\s*[集话話].*$", "");
            s = Regex.Replace(s, @"(?:^|[\s._\-])0*\d{1,3}\s*[集话話](?:$|[\s._\-].*$)", "");
            s = Regex.Replace(s, @"(?:^|[\s._\-])[Ee][Pp]?0*\d{1,4}(?:$|[\s._\-\u4e00-\u9fa5].*$)", "");
            s = Regex.Replace(s, @"(?<=\S)\s*(?<!\d)(19[4-9]\d|20[0-3]\d)(?!\d).*$", "");
            s = StripTechnicalTags(s);
            s = Regex.Replace(s, @"[._]+", " ");
            s = CollapseSpacedCjk(s);
            return Regex.Replace(s, @"\s{2,}", " ").Trim(' ', '-', '_', '.', '：', ':', '(', '（');
        }

        private static string CleanFolderCandidate(string folderName, bool isTv)
        {
            string rawTrim = (folderName ?? "").Trim();
            string s = rawTrim;
            // Strip Quark single-letter sorting index prefix (e.g. "E 是II相", "B 奥G赛", "A 大BB朝1566")
            s = Regex.Replace(s, @"^[A-Za-z]\s+(?=[\u4e00-\u9fa5《\[【])", "");
            s = Regex.Replace(s, @"《([^》]+)》", "$1 ");
            s = Regex.Replace(s, @"\[[^\]]*\]|【[^】]*】|「[^」]*」|『[^』]*』", " ");
            s = Regex.Replace(s, @"[\(（]\s*(19[4-9]\d|20[0-3]\d)(?:-\d{1,2})?\s*[\)）].*$", "");
            s = Regex.Replace(s, @"[\(（][^\)）]*(已更新|全\d+集|共\d+集|全\d+季|共\d+季|全?\d+-\d+季|4k|1080|1020|hdr|未删减|修复|字幕|弹幕)[^\)）]*[\)）]", " ", RegexOptions.IgnoreCase);
            s = StripTechnicalTags(s);
            s = Regex.Replace(s, @"(?<=\S)\s*(?<!\d)(19[4-9]\d|20[0-3]\d)(?!\d).*$", "").Trim();
            if (isTv)
            {
                s = Regex.Replace(s, @"[\s·:：\-]*(?:第\s*(?:\d{1,2}|[一二三四五六七八九十]+)\s*季|Season\s*\d{1,2}|S0?\d{1,2})\s*$", "", RegexOptions.IgnoreCase);
            }
            s = Regex.Replace(s, @"[._]+", " ");
            // Preserve 王[丨丶、] when accompanied by other obfuscation (emojis/radicals),
            // so MetadataService can evaluate both 玉 and 王 variants cleanly.
            bool keepWangStroke = TitleDeobfuscator.HasEmojiOrRadical(s) && Regex.IsMatch(s, @"王\s*[丨丶、\|｜]");
            if (keepWangStroke)
            {
                s = TitleDeobfuscator.Deobfuscate(s, true, false);
            }
            else
            {
                if (TitleDeobfuscator.HasEmojiOrRadical(s)) s = TitleDeobfuscator.Deobfuscate(s, false, false);
                s = CollapseSpacedCjk(s);
            }
            string cleaned = Regex.Replace(s, @"\s{2,}", " ").Trim(' ', '-', '_', '.', '：', ':', '(', '（');

            // If title was inside `【片名】4K` / `[片名] HDR` brackets, recover it instead of dropping the folder!
            if (cleaned.Length < 2 || IsTechnicalOrEditionOnly(cleaned))
            {
                string fromBracket = ExtractTitleFromBrackets(rawTrim);
                if (fromBracket.Length >= 2)
                {
                    string b = StripTechnicalTags(fromBracket);
                    b = Regex.Replace(b, @"(?<=\S)\s*(?<!\d)(19[4-9]\d|20[0-3]\d)(?!\d).*$", "").Trim();
                    if (isTv)
                        b = Regex.Replace(b, @"[\s·:：\-]*(?:第\s*(?:\d{1,2}|[一二三四五六七八九十]+)\s*季|Season\s*\d{1,2}|S0?\d{1,2})\s*$", "", RegexOptions.IgnoreCase);
                    b = CollapseSpacedCjk(Regex.Replace(b, @"[._]+", " "));
                    b = Regex.Replace(b, @"\s{2,}", " ").Trim(' ', '-', '_', '.', '：', ':', '(', '（');
                    if (b.Length >= 2) return b;
                }
            }
            return cleaned;
        }

        public static string NormalizeKey(string title)
        {
            string s = StripCjkAntiCensorSeparators(title ?? "");
            return Regex.Replace(s.ToLowerInvariant(), @"[\s\p{P}\p{S}丨丶丿乀乁乚乛亅]+", "");
        }

        private static string GetParentDir(string path)
        {
            if (string.IsNullOrEmpty(path)) return "/";
            int idx = path.LastIndexOf('/');
            return idx > 0 ? path.Substring(0, idx) : "/";
        }

        private static string GetLeafName(string dirPath)
        {
            if (string.IsNullOrEmpty(dirPath) || dirPath == "/") return "";
            int idx = dirPath.LastIndexOf('/');
            return idx >= 0 ? dirPath.Substring(idx + 1) : dirPath;
        }

        private static string GetLogicalMediaDir(string path, out bool isDiscLayout)
        {
            isDiscLayout = false;
            if (string.IsNullOrEmpty(path)) return "/";
            string lp = path.ToLowerInvariant();
            int bi = lp.IndexOf("/bdmv/", StringComparison.Ordinal);
            if (bi >= 0)
            {
                isDiscLayout = true;
                return bi > 0 ? path.Substring(0, bi) : "/";
            }
            int vi = lp.IndexOf("/video_ts/", StringComparison.Ordinal);
            if (vi >= 0)
            {
                isDiscLayout = true;
                return vi > 0 ? path.Substring(0, vi) : "/";
            }
            return GetParentDir(path);
        }

        private static bool IsSharedContainerFolder(string folderName)
        {
            string s = (folderName ?? "").Trim();
            if (s.Length == 0) return true;
            return GenericDirRe.IsMatch(s) || CollectionBundleRe.IsMatch(s) || MovieCollectionDirRe.IsMatch(s);
        }

        private static bool IsSeasonOrWrapperFolder(string folderName)
        {
            string s = (folderName ?? "").Trim();
            if (s.Length == 0) return false;
            if (SeasonDirRe.IsMatch(s) || IsTechnicalOrEditionOnly(s)) return true;
            return Regex.IsMatch(s, @"(?:第\s*(?:\d{1,2}|[一二两三四五六七八九十]+)\s*季|[Ss]eason\s*0?\d{1,2}|(?:^|[\s._\-\[])[Ss]0?\d{1,2}(?:$|[\s._\-\]]))");
        }

        private static readonly HashSet<string> SubNoiseTokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // Resolutions, HDR, codecs, sources
            "4k", "2k", "8k", "2160p", "1080p", "1080i", "720p", "576p", "480p",
            "uhd", "fhd", "hd", "sd", "hdr", "hdr10", "hdr10plus", "dv", "dovi", "dolby", "vision", "hlg", "sdr",
            "10bit", "8bit", "12bit", "hevc", "avc", "x265", "x264", "h265", "h264", "av1", "vp9", "xvid", "divx",
            "remux", "bluray", "blu", "ray", "bdrip", "bdremux", "brrip", "web", "webdl", "webrip", "hdtv", "dvdrip", "dvd", "bdmv", "iso",
            "60fps", "24fps", "30fps", "25fps", "hq", "hqhdr",
            // Audio & containers
            "aac", "ac3", "eac3", "ddp", "dd", "dd5", "ddp5", "dts", "dtshd", "dtsma", "ma", "truehd", "atmos", "flac", "lpcm", "pcm", "mp3", "opus",
            "mkv", "mp4", "avi", "mov", "wmv", "ts", "m2ts", "m4v", "webm", "ch", "channels",
            // Subtitle & language tags
            "chs", "cht", "chi", "zho", "zh", "cn", "sc", "tc", "gb", "big5", "hans", "hant",
            "eng", "en", "jpn", "ja", "jp", "kor", "ko", "kr", "fre", "fra", "fr", "ger", "deu", "de", "spa", "es", "rus", "ru", "ita", "it", "por", "pt", "ara", "ar", "vie", "vi", "tha", "th", "ind", "id", "msa", "ms",
            "dual", "bilingual", "sdh", "forced", "cc", "hi", "sub", "subs", "subtitle", "subtitles", "srt", "ass", "ssa", "sup", "vtt", "idx", "vobsub", "pgs",
            // Release / edition noise
            "proper", "repack", "internal", "extended", "unrated", "uncut", "directors", "director", "cut", "theatrical", "final", "edition", "special",
            "imax", "open", "matte", "criterion", "remastered", "restored", "nf", "netflix", "amzn", "amazon", "dsnp", "hmax", "max", "atvp", "hulu",
            "bili", "bilibili", "iqiyi", "youku", "tencent", "wetv", "v2", "v3", "fix", "fixed", "sync", "synced", "official", "orig", "original",
            // Chinese technical & subtitle words
            "中文", "简中", "繁中", "简体", "繁体", "双语", "雙語", "中英", "英中", "简英", "繁英", "中字", "双字", "雙字", "字幕", "特效",
            "外挂", "外掛", "内嵌", "內嵌", "内封", "內封", "原盘", "原盤", "蓝光", "藍光", "高清", "超清",
            "国语", "國語", "粤语", "粵語", "英语", "英語", "日语", "日語", "韩语", "韓語", "官方", "修正", "校对", "精校",
            "完整版", "加长版", "导演剪辑版", "未删减版", "修复版", "重制版", "电影", "影片", "剧集", "全集", "合集",
            // English stopwords (never create cross-movie matches by themselves)
            "the", "of", "and", "in", "on", "at", "to", "for", "by", "from", "with", "an", "is", "it", "as", "or", "la", "le", "el"
        };

        private static readonly Regex CjkSubSuffixRe = new Regex(
            @"(?:简英双语|繁英双语|中英双语|英中双语|简体中文|繁体中文|簡體中文|繁體中文|简中|繁中|简体|繁体|簡體|繁體|双语|雙語|中英|英中|简英|繁英|中字|双字|雙字|字幕|特效|中文|英文|日文|韩文|国语|粤语|高清|蓝光|原盘)+$",
            RegexOptions.IgnoreCase);

        private static readonly Regex AudioChannelNoiseRe = new Regex(@"(?:^|[^0-9])(?:[257]\.[01]|1\.0)(?=$|[^0-9])");

        private static bool IsPrefixSep(char ch)
        {
            return ch == '.' || ch == '_' || ch == '-' || ch == ' ' || ch == '[' || ch == '('
                || ch == '【' || ch == '（' || ch == '+' || ch == '&' || ch == '·' || ch == '~' || ch == ',';
        }

        private static int ExactStemPrefixScore(string videoName, string subName)
        {
            string vs = SafeGetFileNameWithoutExtension(videoName ?? "").Trim();
            string ss = SafeGetFileNameWithoutExtension(subName ?? "").Trim();
            if (vs.Length < 2 || ss.Length < 2) return 0;

            if (string.Equals(ss, vs, StringComparison.OrdinalIgnoreCase)) return 1200;
            if (ss.StartsWith(vs, StringComparison.OrdinalIgnoreCase) && ss.Length > vs.Length)
            {
                char next = ss[vs.Length];
                if (IsPrefixSep(next)) return 1100;
                string tail = ss.Substring(vs.Length).Trim();
                if (tail.Length > 0 && CjkSubSuffixRe.Replace(tail, "").Length == 0) return 1080;
            }

            string nvs = Regex.Replace(vs.ToLowerInvariant(), @"[\s._\-]+", " ").Trim();
            string nss = Regex.Replace(ss.ToLowerInvariant(), @"[\s._\-]+", " ").Trim();
            if (nvs.Length >= 2)
            {
                if (string.Equals(nss, nvs, StringComparison.Ordinal)) return 1050;
                if (nss.StartsWith(nvs + " ", StringComparison.Ordinal)) return 1000;
            }
            return 0;
        }

        private static List<string> CoreTitleTokens(string name, out int year)
        {
            year = 0;
            string stem = SafeGetFileNameWithoutExtension(name ?? "");
            if (string.IsNullOrWhiteSpace(stem)) return new List<string>();
            stem = AudioChannelNoiseRe.Replace(stem, " ");
            // Separate CJK runs from ASCII/digit runs so `大雄兔2008` -> `大雄兔 2008` and `死神来了1` -> `死神来了 1`
            stem = Regex.Replace(stem, @"([\u4e00-\u9fa5])([A-Za-z0-9])", "$1 $2");
            stem = Regex.Replace(stem, @"([A-Za-z0-9])([\u4e00-\u9fa5])", "$1 $2");

            var list = new List<string>();
            foreach (var raw in Regex.Split(stem.ToLowerInvariant(), @"[^a-z0-9\u4e00-\u9fa5]+"))
            {
                if (string.IsNullOrEmpty(raw)) continue;
                int y;
                if (raw.Length == 4 && int.TryParse(raw, out y) && y >= 1900 && y <= 2099)
                {
                    if (year == 0) year = y;
                    continue;
                }
                string tok = raw;
                if (HasCjk(tok))
                {
                    if (SubNoiseTokens.Contains(tok)) continue;
                    string stripped = CjkSubSuffixRe.Replace(tok, "");
                    if (stripped.Length > 0 && stripped.Length < tok.Length) tok = stripped;
                    if (tok.Length == 0 || SubNoiseTokens.Contains(tok)) continue;
                    list.Add(tok);
                    continue;
                }
                if (SubNoiseTokens.Contains(tok)) continue;
                // Keep standalone sequel/part digits (1..99), drop single stray Latin letters
                bool allDigits = true;
                for (int i = 0; i < tok.Length; i++) { if (tok[i] < '0' || tok[i] > '9') { allDigits = false; break; } }
                if (allDigits)
                {
                    int num;
                    if (int.TryParse(tok, out num) && num >= 1 && num <= 99) list.Add(num.ToString());
                    continue;
                }
                if (tok.Length >= 2) list.Add(tok);
            }
            return list;
        }

        private static bool IsSmallNumberToken(string tok)
        {
            int n;
            return !string.IsNullOrEmpty(tok) && tok.Length <= 2 && int.TryParse(tok, out n) && n >= 1 && n <= 99;
        }

        internal static int MatchScore(string videoName, string subName)
        {
            int zhBonus = Regex.IsMatch(subName ?? "", @"(chs|chi|zh|hans|hant|双语|雙語|简中|繁中|中文|字幕|中字|双字)", RegexOptions.IgnoreCase) ? 15 : 0;

            // Tier 1: Exact video stem or exact video stem + separator prefix (highest precision)
            int prefixScore = ExactStemPrefixScore(videoName, subName);
            if (prefixScore > 0) return prefixScore + zhBonus;

            // Tier 2: Core title token match after removing technical/codec/language/stopword noise
            int vYear, sYear;
            var vList = CoreTitleTokens(videoName, out vYear);
            var sList = CoreTitleTokens(subName, out sYear);
            if (vList.Count == 0 || sList.Count == 0) return 0;

            // Conflicting explicit release years (e.g. 2008 vs 2012) must not match
            if (vYear > 0 && sYear > 0 && vYear != sYear) return 0;

            var vSet = new HashSet<string>(vList, StringComparer.Ordinal);
            var sSet = new HashSet<string>(sList, StringComparer.Ordinal);

            // Conflicting sequel/part numbers (e.g. `死神来了 1` vs `死神来了 2`, `iron man 2` vs `iron man 3`)
            var vNums = new HashSet<string>(StringComparer.Ordinal);
            var sNums = new HashSet<string>(StringComparer.Ordinal);
            foreach (var t in vSet) if (IsSmallNumberToken(t)) vNums.Add(t);
            foreach (var t in sSet) if (IsSmallNumberToken(t)) sNums.Add(t);
            if (vNums.Count > 0 && sNums.Count > 0)
            {
                bool numOverlap = false;
                foreach (var n in vNums) if (sNums.Contains(n)) { numOverlap = true; break; }
                if (!numOverlap) return 0;
            }

            int hit = 0;
            foreach (var t in vSet)
            {
                if (sSet.Contains(t)) hit++;
            }
            if (hit == 0) return 0;

            double vCov = (double)hit / vSet.Count;
            double sCov = (double)hit / sSet.Count;

            bool strong = (sCov >= 0.99 && vCov >= 0.50)
                || (vCov >= 0.99 && sCov >= 0.50)
                || (hit >= 2 && vCov >= 0.60 && sCov >= 0.60);
            if (!strong) return 0;

            int score = (int)Math.Round(400.0 * vCov + 400.0 * sCov);
            if (vYear > 0 && vYear == sYear) score += 40;
            return score + zhBonus;
        }

        private sealed class SubCandidate
        {
            public QuarkFileEntry Sub;
            public string Key;
            public int Score;
            public bool Exclusive;
        }

        public static void AttachSubtitlesByPath(List<MediaItem> items, List<QuarkFileEntry> subs)
        {
            if (subs == null || subs.Count == 0) return;
            var byDir = new Dictionary<string, List<QuarkFileEntry>>(StringComparer.OrdinalIgnoreCase);
            var byChildOf = new Dictionary<string, List<QuarkFileEntry>>(StringComparer.OrdinalIgnoreCase);
            var byGrandChildOf = new Dictionary<string, List<QuarkFileEntry>>(StringComparer.OrdinalIgnoreCase);

            foreach (var s in subs)
            {
                string sProv = string.IsNullOrEmpty(s.Provider) ? "quark" : s.Provider;
                string subDir = GetParentDir(s.Path);
                string dirKey = sProv + ":" + subDir;
                List<QuarkFileEntry> list;
                if (!byDir.TryGetValue(dirKey, out list))
                {
                    list = new List<QuarkFileEntry>();
                    byDir[dirKey] = list;
                }
                list.Add(s);

                // Index 1-level subtitle subfolders (e.g. Season 6/外挂双语字幕/*.ass or MovieDir/Subs/*.srt)
                if (subDir != "/")
                {
                    string parent1 = GetParentDir(subDir);
                    string p1Key = sProv + ":" + parent1;
                    List<QuarkFileEntry> childList;
                    if (!byChildOf.TryGetValue(p1Key, out childList))
                    {
                        childList = new List<QuarkFileEntry>();
                        byChildOf[p1Key] = childList;
                    }
                    childList.Add(s);

                    // Index 2-level nested subtitle subfolders (e.g. Series/外挂字幕/S01/*.ass or Season 1/Subs/CHS/*.ass)
                    if (parent1 != "/")
                    {
                        string parent2 = GetParentDir(parent1);
                        string p2Key = sProv + ":" + parent2;
                        List<QuarkFileEntry> grandList;
                        if (!byGrandChildOf.TryGetValue(p2Key, out grandList))
                        {
                            grandList = new List<QuarkFileEntry>();
                            byGrandChildOf[p2Key] = grandList;
                        }
                        grandList.Add(s);
                    }
                }
            }

            // Count how many distinct media items live anywhere inside each directory's subtree.
            // A directory with subtreeItemCount == 1 is exclusively owned by a single movie/series.
            var subtreeItemCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                var ancDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in item.Files)
                {
                    string fProv = string.IsNullOrEmpty(f.Provider) ? "quark" : f.Provider;
                    string cur = GetParentDir(f.Path);
                    while (!string.IsNullOrEmpty(cur))
                    {
                        ancDirs.Add(fProv + ":" + cur);
                        if (cur == "/") break;
                        cur = GetParentDir(cur);
                    }
                }
                foreach (var dk in ancDirs)
                {
                    int cnt;
                    subtreeItemCount.TryGetValue(dk, out cnt);
                    subtreeItemCount[dk] = cnt + 1;
                }
            }

            // Pass 1: Collect candidate subtitles for every item and record each subtitle's highest match score
            // across all items, so shared-folder subtitles never cross-contaminate sibling movies.
            var itemCandidates = new List<List<SubCandidate>>(items.Count);
            var bestClaimScore = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in items)
            {
                // Anchor directories owned by this item (video dir, BDMV/VIDEO_TS disc root & movie wrapper, TV series root)
                var anchorDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var looseParentDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var discMatchNames = new List<string>();

                foreach (var f in item.Files)
                {
                    string fProv = string.IsNullOrEmpty(f.Provider) ? "quark" : f.Provider;
                    bool isDisc;
                    string rawDir = GetParentDir(f.Path);
                    string logicalDir = GetLogicalMediaDir(f.Path, out isDisc);

                    anchorDirs.Add(fProv + ":" + rawDir);
                    anchorDirs.Add(fProv + ":" + logicalDir);

                    if (isDisc)
                    {
                        string discLeaf = GetLeafName(logicalDir);
                        if (!string.IsNullOrEmpty(discLeaf)) discMatchNames.Add(discLeaf);
                        if (logicalDir != "/")
                        {
                            string wrapDir = GetParentDir(logicalDir);
                            string wrapKey = fProv + ":" + wrapDir;
                            int wrapSubCnt = 0;
                            subtreeItemCount.TryGetValue(wrapKey, out wrapSubCnt);
                            if (wrapDir != "/" && wrapSubCnt == 1 && !IsSharedContainerFolder(GetLeafName(wrapDir)))
                                anchorDirs.Add(wrapKey);
                            else if (wrapDir != "/")
                                looseParentDirs.Add(wrapKey);
                        }
                    }
                    else if (item.Kind == "tv")
                    {
                        string cur = logicalDir;
                        for (int depth = 0; depth < 3 && cur != "/"; depth++)
                        {
                            string curLeaf = GetLeafName(cur);
                            string parent = GetParentDir(cur);
                            if (parent == "/") break;
                            string parentLeaf = GetLeafName(parent);
                            string parentKey = fProv + ":" + parent;
                            int parentSubCnt = 0;
                            subtreeItemCount.TryGetValue(parentKey, out parentSubCnt);
                            if (parentSubCnt == 1 && !IsSharedContainerFolder(parentLeaf))
                            {
                                anchorDirs.Add(parentKey);
                                cur = parent;
                                if (!IsSeasonOrWrapperFolder(curLeaf)) break;
                            }
                            else
                            {
                                looseParentDirs.Add(parentKey);
                                break;
                            }
                        }
                    }
                    else
                    {
                        if (logicalDir != "/")
                        {
                            string parent = GetParentDir(logicalDir);
                            string parentKey = fProv + ":" + parent;
                            int parentSubCnt = 0;
                            subtreeItemCount.TryGetValue(parentKey, out parentSubCnt);
                            if (parent != "/" && parentSubCnt == 1 && IsTechnicalOrEditionOnly(GetLeafName(logicalDir)) && !IsSharedContainerFolder(GetLeafName(parent)))
                                anchorDirs.Add(parentKey);
                            else if (parent != "/")
                                looseParentDirs.Add(parentKey);
                        }
                    }
                }

                var cands = new List<SubCandidate>();
                var seenFids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                Action<QuarkFileEntry, bool> consider = delegate(QuarkFileEntry s, bool exclusiveDir)
                {
                    string sProv = string.IsNullOrEmpty(s.Provider) ? "quark" : s.Provider;
                    string sKey = sProv + ":" + s.Fid;
                    if (!seenFids.Add(sKey)) return;
                    int best = 0;
                    foreach (var f in item.Files)
                    {
                        int sc = MatchScore(f.Name, s.Name);
                        if (sc > best) best = sc;
                    }
                    if (best == 0 && discMatchNames.Count > 0)
                    {
                        foreach (var dn in discMatchNames)
                        {
                            int sc = MatchScore(dn, s.Name);
                            if (sc > best) best = sc;
                        }
                        if (best == 0 && !string.IsNullOrEmpty(item.Title))
                        {
                            string discTitle = item.Year.HasValue ? (item.Title + " " + item.Year.Value) : item.Title;
                            int sc = MatchScore(discTitle, s.Name);
                            if (sc > best) best = sc;
                        }
                    }
                    if (best == 0 && !exclusiveDir) return;

                    cands.Add(new SubCandidate { Sub = s, Key = sKey, Score = best, Exclusive = exclusiveDir });
                    if (best > 0)
                    {
                        int prev;
                        if (!bestClaimScore.TryGetValue(sKey, out prev) || best > prev)
                            bestClaimScore[sKey] = best;
                    }
                };

                foreach (var dk in anchorDirs)
                {
                    int subItems = 0;
                    subtreeItemCount.TryGetValue(dk, out subItems);
                    bool exclusiveDir = (subItems == 1);

                    // 1. Subtitles directly in this anchor directory
                    List<QuarkFileEntry> list;
                    if (byDir.TryGetValue(dk, out list))
                    {
                        foreach (var s in list) consider(s, exclusiveDir);
                    }

                    // 2. Subtitles in 1-level child subtitle subfolders (e.g. Season 6/外挂双语字幕/*.ass or MovieDir/Subs/*.srt)
                    List<QuarkFileEntry> childSubs;
                    if (byChildOf.TryGetValue(dk, out childSubs))
                    {
                        foreach (var s in childSubs)
                        {
                            string sProv = string.IsNullOrEmpty(s.Provider) ? "quark" : s.Provider;
                            string sDir = GetParentDir(s.Path);
                            string sDirKey = sProv + ":" + sDir;
                            int childSubItems = 0;
                            subtreeItemCount.TryGetValue(sDirKey, out childSubItems);
                            if (childSubItems > 0 && !anchorDirs.Contains(sDirKey)) continue;
                            if (exclusiveDir)
                            {
                                consider(s, true);
                            }
                            else if (childSubItems == 0 && SubFolderHintRe.IsMatch(GetLeafName(sDir)))
                            {
                                consider(s, false);
                            }
                        }
                    }

                    // 3. Subtitles in 2-level nested subtitle subfolders inside an exclusive anchor directory
                    List<QuarkFileEntry> grandSubs;
                    if (exclusiveDir && byGrandChildOf.TryGetValue(dk, out grandSubs))
                    {
                        foreach (var s in grandSubs)
                        {
                            string sProv = string.IsNullOrEmpty(s.Provider) ? "quark" : s.Provider;
                            string sDir = GetParentDir(s.Path);
                            string midDir = GetParentDir(sDir);
                            string midKey = sProv + ":" + midDir;
                            string sDirKey = sProv + ":" + sDir;
                            int midSubItems = 0, sSubItems = 0;
                            subtreeItemCount.TryGetValue(midKey, out midSubItems);
                            subtreeItemCount.TryGetValue(sDirKey, out sSubItems);
                            if (midSubItems > 0 || sSubItems > 0) continue;
                            if (SubFolderHintRe.IsMatch(GetLeafName(midDir)) || SubFolderHintRe.IsMatch(GetLeafName(sDir)))
                            {
                                consider(s, true);
                            }
                        }
                    }
                }

                // 4. Shared parent directory fallback: ONLY direct filename-matched subtitles
                foreach (var pk in looseParentDirs)
                {
                    if (anchorDirs.Contains(pk)) continue;
                    List<QuarkFileEntry> list;
                    if (byDir.TryGetValue(pk, out list))
                    {
                        foreach (var s in list) consider(s, false);
                    }
                }

                itemCandidates.Add(cands);
            }

            // Pass 2: Assign subtitles to each item, enforcing ownership in shared directories
            // so a subtitle claimed by one movie is never attached to a sibling movie.
            for (int idx = 0; idx < items.Count; idx++)
            {
                var item = items[idx];
                var rawCands = itemCandidates[idx];
                if (rawCands.Count == 0) continue;

                var kept = new List<SubCandidate>();
                for (int i = 0; i < rawCands.Count; i++)
                {
                    var c = rawCands[i];
                    int topScore = 0;
                    bestClaimScore.TryGetValue(c.Key, out topScore);
                    if (c.Exclusive)
                    {
                        if (c.Score > 0 || topScore == 0) kept.Add(c);
                    }
                    else
                    {
                        if (c.Score > 0 && c.Score >= topScore) kept.Add(c);
                    }
                }
                if (kept.Count == 0) continue;

                kept.Sort(delegate(SubCandidate x, SubCandidate y)
                {
                    int cmp = y.Score.CompareTo(x.Score);
                    if (cmp != 0) return cmp;
                    return string.Compare(x.Sub.Name, y.Sub.Name, StringComparison.OrdinalIgnoreCase);
                });

                item.Subtitles.Clear();
                int cap = item.Kind == "tv" ? Math.Max(400, item.Files.Count * 4) : 16;
                int take = Math.Min(cap, kept.Count);
                for (int i = 0; i < take; i++)
                {
                    var s = kept[i].Sub;
                    item.Subtitles.Add(new SubtitleTrack
                    {
                        Provider = string.IsNullOrEmpty(s.Provider) ? "quark" : s.Provider,
                        Fid = s.Fid,
                        PickCode = s.PickCode ?? "",
                        Name = s.Name,
                        Path = s.Path ?? "",
                        Ext = SafeGetExtension(s.Name).TrimStart('.').ToLowerInvariant(),
                        IsDefault = i == 0
                    });
                }
                item.DefaultSubtitle = item.Subtitles[0].Fid;
            }
        }
    }
}
