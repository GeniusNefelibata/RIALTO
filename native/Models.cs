using System;
using System.Collections.Generic;

namespace Rialto
{
    public class AppConfig
    {
        public string Cookies = "";
        public QuarkUser User;
        public QuarkMember Member;
        public string Cookies115 = "";
        public QuarkUser User115;
        public QuarkMember Member115;
        public List<ScanRoot> ScanRoots = new List<ScanRoot>();
        public bool AutoMatch = true;
        public bool PreferOriginalStream = false;
        public long LastScanAt;
    }

    public class QuarkUser
    {
        public string Nickname = "";
        public string Avatar = "";
        public string Mobile = "";
        public string MemberType = "";
    }

    public class QuarkMember
    {
        public string MemberType = "";
        public long TotalCapacity;
        public long UseCapacity;
    }

    public class ScanRoot
    {
        public string Provider = "quark"; // "quark" | "115"
        public string Fid = "0";
        public string Name = "全部文件";
        public string Path = "/";
    }

    public class QuarkFileEntry
    {
        public string Provider = "quark"; // "quark" | "115"
        public string Fid = "";
        public string PickCode = "";
        public string ContentHash = "";
        public string Name = "";
        public long Size;
        public bool IsDir;
        public int Category;
        public long UpdatedAt;
        public int IncludeItems = -1; // -1 = unknown
        public bool? HasSubDirs;      // null = unknown; false = guaranteed leaf directory
        public string Path = "";
    }

    public class CachedDirEntry
    {
        public string Provider = "quark";
        public string Fid = "";
        public long UpdatedAt;
        public int IncludeItems = -1;
        public bool HasSubDirs;
        public long CachedAt;
        public List<QuarkFileEntry> Entries = new List<QuarkFileEntry>();
    }

    public class MediaQuality
    {
        public string Resolution = "";
        public string Source = "";
        public bool Hdr;
        public string Codec = "";
        public string Label = "";
    }

    public class MediaFile
    {
        public string Provider = "quark"; // "quark" | "115"
        public string Fid = "";
        public string PickCode = "";
        public string ContentHash = "";
        public string Name = "";
        public string Path = "";
        public long Size;
        public int? Season;
        public int? Episode;
        public MediaQuality Quality = new MediaQuality();
        public string Ext = "";
        public long UpdatedAt;
    }

    public class SubtitleTrack
    {
        public string Provider = "quark"; // "quark" | "115"
        public string Fid = "";
        public string PickCode = "";
        public string Name = "";
        public string Path = "";
        public string Ext = "";
        public bool IsDefault;
        public string LocalPath = ""; // populated when downloaded or local file
    }

    public class MediaMeta
    {
        public string DoubanId = "";
        public bool IsTv;
        public string Title = "";
        public string OriginalTitle = "";
        public int? Year;
        public double Rating;
        public int RatingCount;
        public List<string> Genres = new List<string>();
        public List<string> Countries = new List<string>();
        public string Intro = "";
        public string CoverUrl = "";
        public string Cover = "";
        public string CoverRemote = "";
        public string Backdrop = "";
        public string BackdropRemote = "";
        public List<string> Directors = new List<string>();
        public List<string> Actors = new List<string>();
        public List<string> Durations = new List<string>();
        public int EpisodesCount;
        public bool DetailLoaded;
        public string Source = "";
    }

    public class MediaItem
    {
        public string Id = "";
        public string Key = "";
        public string Provider = "quark"; // "quark" | "115"
        public bool ManualLocked = false; // prevents auto-scan from overwriting user's local title/match
        public string Kind = "movie"; // "movie" | "tv"
        public string Category = "";  // "movie" | "tv" | "anime" | "documentary" | "variety"
        public string Title = "";
        public string RawTitle = "";
        public string AltTitle = "";
        public int? Year;
        public int? Season;
        public List<MediaFile> Files = new List<MediaFile>();
        public string DefaultFid = "";
        public string Cover = "";
        public string CoverRemote = "";
        public MediaMeta Meta;
        public long AddedAt;
        public long UpdatedAt;
        public string SourceRootName = "";
        public string SourcePath = "";
        public List<SubtitleTrack> Subtitles = new List<SubtitleTrack>();
        public string DefaultSubtitle = "";

        public string DisplayTitle
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Title)) return Title;
                if (Meta != null && !string.IsNullOrWhiteSpace(Meta.Title)) return Meta.Title;
                return Title;
            }
        }

        public double RatingValue
        {
            get { return Meta != null ? Meta.Rating : 0; }
        }

        public string ResolutionBadge
        {
            get
            {
                if (Files != null && Files.Count > 0 && Files[0].Quality != null)
                {
                    if (!string.IsNullOrEmpty(Files[0].Quality.Resolution))
                        return Files[0].Quality.Resolution;
                }
                return "";
            }
        }

        public bool HasQuark
        {
            get
            {
                if (Files != null && Files.Count > 0)
                    return Files.Exists(delegate(MediaFile f) { return !string.Equals(f.Provider, "115", StringComparison.OrdinalIgnoreCase); });
                return !string.Equals(Provider, "115", StringComparison.OrdinalIgnoreCase);
            }
        }

        public bool Has115
        {
            get
            {
                if (Files != null && Files.Count > 0)
                    return Files.Exists(delegate(MediaFile f) { return string.Equals(f.Provider, "115", StringComparison.OrdinalIgnoreCase); });
                return string.Equals(Provider, "115", StringComparison.OrdinalIgnoreCase);
            }
        }

        public bool HasMultipleProviders
        {
            get { return HasQuark && Has115; }
        }

        public string ProviderBadgeLabel
        {
            get
            {
                if (HasQuark && Has115) return "夸克 · 115";
                if (Has115) return "115";
                return "";
            }
        }

        public int EpisodeTotal
        {
            get
            {
                if (Kind == "tv" && Files != null && Files.Count > 0)
                {
                    var distinct = new HashSet<string>();
                    int unnumbered = 0;
                    foreach (var f in Files)
                    {
                        if (f.Episode.HasValue) distinct.Add((f.Season ?? 1) + ":" + f.Episode.Value);
                        else unnumbered++;
                    }
                    return distinct.Count + unnumbered;
                }
                if (Meta != null && Meta.EpisodesCount > 0) return Meta.EpisodesCount;
                return 0;
            }
        }

        public List<MediaFile> GetDisplayFiles(string providerFilter = "all")
        {
            if (Files == null || Files.Count == 0) return new List<MediaFile>();
            List<MediaFile> pool;
            if (string.Equals(providerFilter, "115", StringComparison.OrdinalIgnoreCase))
                pool = Files.FindAll(delegate(MediaFile f) { return string.Equals(f.Provider, "115", StringComparison.OrdinalIgnoreCase); });
            else if (string.Equals(providerFilter, "quark", StringComparison.OrdinalIgnoreCase))
                pool = Files.FindAll(delegate(MediaFile f) { return !string.Equals(f.Provider, "115", StringComparison.OrdinalIgnoreCase); });
            else
                pool = new List<MediaFile>(Files);

            if (Kind != "tv") return pool;
            if (!string.Equals(providerFilter, "all", StringComparison.OrdinalIgnoreCase)) return pool;
            return MediaParser.CollapseBestEpisodeAcrossProviders(pool);
        }
    }

    public class FileProgress
    {
        public bool Marked;
        public bool Done { get { return Marked || (Time>20 && Duration>0 && Time>=Duration-20); } }
        public bool Resumable { get { return !Done && Time>20; } }
        public double Time;
        public double Duration;
        public long At;
    }

    public class ItemProgress
    {
        public bool Hidden;
        public string LastFid = "";
        public long LastAt;
        public Dictionary<string, FileProgress> Files = new Dictionary<string, FileProgress>();
    }

    public class VideoVariant
    {
        public string Resolution = ""; // raw, 4k, 2k, super, high, normal, low
        public string Url = "";
        public int Width;
        public int Height;
        public double Duration;
        public long Size;
        public string Format = "";
        public string Codec = "";
        public string AudioCodec = "";
        public long Bitrate;
        public string UserAgent = "";
        public string Cookie = "";
        public string Referer = "";

        public string DisplayLabel
        {
            get
            {
                switch ((Resolution ?? "").ToLowerInvariant())
                {
                    case "raw":
                    case "original": return "原画直链";
                    case "4k": return "4K 超高清";
                    case "2k": return "2K 臻彩";
                    case "super": return "超清";
                    case "high": return "高清";
                    case "normal": return "标清";
                    case "low": return "流畅";
                    default: return string.IsNullOrEmpty(Resolution) ? "默认" : Resolution.ToUpperInvariant();
                }
            }
        }

        public string ShortLabel
        {
            get
            {
                switch ((Resolution ?? "").ToLowerInvariant())
                {
                    case "raw":
                    case "original": return "原画";
                    case "4k": return "4K";
                    case "2k": return "2K";
                    case "super": return "超清";
                    case "high": return "高清";
                    case "normal": return "标清";
                    case "low": return "流畅";
                    default: return Resolution ?? "";
                }
            }
        }
    }

    public class ManualEditResult
    {
        public string Action = ""; // "save_title" | "apply_meta" | "set_cover" | "unlock"
        public string Title = "";
        public int? Year;
        public string Kind = "movie";
        public MetaSearchResult PickedMeta;
        public string CustomCoverPath = "";
    }

    public class PlayStreamInfo
    {
        public string Fid = "";
        public VideoVariant Selected;
        public System.Threading.Tasks.Task PendingVariants;
        public volatile List<VideoVariant> All = new List<VideoVariant>();
        public string DefaultResolution = "";
        public long ExpiresAt;
    }

    public class MetaSearchResult
    {
        public string Id = "";
        public string Title = "";
        public string OriginalTitle = "";
        public int? Year;
        public string Img = "";
        public bool IsTv;
        public double Rating;
        public int RatingCount;
        public int EpisodesCount;
        public List<string> Genres = new List<string>();
        public List<string> Countries = new List<string>();
        public List<string> Directors = new List<string>();
        public List<string> Actors = new List<string>();
        public List<string> Durations = new List<string>();
        public string Intro = "";
        public string Source = "";
    }

    public class ScanProgressState
    {
        public bool Running;
        public string Phase = "idle"; // scanning | parsing | metadata | done | error | cancelled
        public string Message = "";
        public int FilesFound;
        public int ItemsTotal;
        public int MetadataDone;
        public int MetadataTotal;
        public string Error = "";
    }

    public class MpvTrackInfo
    {
        public int Id;
        public int DemuxId;
        public string Type = ""; // sub | audio | video
        public string Title = "";
        public string Lang = "";
        public string Codec = "";
        public bool Selected;
        public bool Original, Forced, Commentary, Descriptive, IsDefault;
        public bool External;
        public string ExternalFilename = "";
        public string DetectedLang = "";
        public string DetectedLabel = "";
        public bool DetectedBitmap;

        public string CodecBadge
        {
            get { return SubtitleContentProbe.FormatCodecBadge(Codec); }
        }

        public string DisplayName
        {
            get
            {
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(Title)) parts.Add(Title.Trim());
                else if (External && !string.IsNullOrEmpty(ExternalFilename))
                    parts.Add(System.IO.Path.GetFileNameWithoutExtension(ExternalFilename));
                if (!string.IsNullOrWhiteSpace(Lang)) parts.Add(Lang.ToUpperInvariant());
                if (parts.Count == 0) parts.Add((Type == "audio" ? "音轨 " : "字幕轨 ") + Id);
                return string.Join(" · ", parts.ToArray());
            }
        }
    }

    public static class JsonHelper
    {
        public static string Str(Dictionary<string, object> d, string key, string fallback = "")
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return fallback;
            return Convert.ToString(d[key], System.Globalization.CultureInfo.InvariantCulture);
        }

        public static int Int(Dictionary<string, object> d, string key, int fallback = 0)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return fallback;
            object raw = d[key];
            if (raw is int) return (int)raw;
            if (raw is long) return (int)(long)raw;
            if (raw is double) return (int)(double)raw;
            if (raw is decimal) return (int)(decimal)raw;
            string s = Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture);
            int v;
            if (int.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out v)) return v;
            double dv;
            if (double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out dv)) return (int)dv;
            return fallback;
        }

        public static int? NullableInt(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return null;
            object raw = d[key];
            if (raw is int) return ((int)raw >= 0) ? (int?)(int)raw : null;
            if (raw is long) return ((long)raw >= 0 && (long)raw <= int.MaxValue) ? (int?)(int)(long)raw : null;
            int v;
            string s = Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture);
            if (int.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out v) && v >= 0) return v;
            return null;
        }

        public static long Long(Dictionary<string, object> d, string key, long fallback = 0)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return fallback;
            object raw = d[key];
            if (raw is long) return (long)raw;
            if (raw is int) return (long)(int)raw;
            if (raw is double) return (long)(double)raw;
            if (raw is decimal) return (long)(decimal)raw;
            string s = Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture);
            long v;
            if (long.TryParse(s, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out v)) return v;
            double dv;
            if (double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out dv)) return (long)dv;
            return fallback;
        }

        public static double Double(Dictionary<string, object> d, string key, double fallback = 0)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return fallback;
            object raw = d[key];
            if (raw is double) return (double)raw;
            if (raw is decimal) return (double)(decimal)raw;
            if (raw is float) return (double)(float)raw;
            if (raw is int) return (double)(int)raw;
            if (raw is long) return (double)(long)raw;
            string s = Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture);
            double v;
            if (double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)) return v;
            return fallback;
        }

        public static bool Bool(Dictionary<string, object> d, string key, bool fallback = false)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return fallback;
            object raw = d[key];
            if (raw is bool) return (bool)raw;
            bool b;
            if (bool.TryParse(Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture), out b)) return b;
            return Int(d, key, fallback ? 1 : 0) != 0;
        }

        public static Dictionary<string, object> Dict(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key)) return null;
            return d[key] as Dictionary<string, object>;
        }

        public static List<object> List(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return new List<object>();
            var arr = d[key] as object[];
            if (arr != null) return new List<object>(arr);
            var list = d[key] as System.Collections.ArrayList;
            if (list != null)
            {
                var r = new List<object>();
                foreach (var x in list) r.Add(x);
                return r;
            }
            var gen = d[key] as List<object>;
            if (gen != null) return gen;
            return new List<object>();
        }

        public static List<string> StrList(Dictionary<string, object> d, string key)
        {
            var r = new List<string>();
            foreach (var o in List(d, key))
            {
                var s = o == null ? "" : Convert.ToString(o).Trim();
                if (s.Length > 0) r.Add(s);
            }
            return r;
        }

        public static long NowMs()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes <= 0) return "";
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double v = bytes;
            int i = 0;
            while (v >= 1024 && i < units.Length - 1)
            {
                v /= 1024.0;
                i++;
            }
            return (v >= 10 || i == 0 ? Math.Round(v).ToString("0") : v.ToString("0.0")) + " " + units[i];
        }
    }
}
