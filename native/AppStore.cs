using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace Rialto
{
    public partial class AppStore
    {
        private readonly object _lock = new object();
        private static readonly System.Threading.ThreadLocal<JavaScriptSerializer> _json =
            new System.Threading.ThreadLocal<JavaScriptSerializer>(() => new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 });
        private readonly object _loadLock = new object();
        private System.Threading.Tasks.Task _libraryLoadTask;
        private volatile bool _libraryLoaded;

        public string BaseDir { get; private set; }
        public string DataDir { get; private set; }
        public string CoverDir { get; private set; }
        public string SubDir { get; private set; }
        public string LogDir { get; private set; }

        public AppConfig Config { get; private set; }
        public List<MediaItem> Library { get; private set; }
        public Dictionary<string, ItemProgress> Progress { get; private set; }
        public Dictionary<string, object> PlayerPrefs { get; private set; }

        public AppStore() : this(false) { }

        public AppStore(bool deferLibrary)
        {
            BaseDir = AppDomain.CurrentDomain.BaseDirectory;
            DataDir = ResolveWritableDir("data");
            CoverDir = Path.Combine(DataDir, "covers");
            SubDir = Path.Combine(DataDir, "subs");
            LogDir = ResolveWritableDir("logs");

            TryMkdir(CoverDir);
            TryMkdir(SubDir);
            TryMkdir(LogDir);

            Config = new AppConfig();
            Library = new List<MediaItem>();
            Progress = new Dictionary<string, ItemProgress>();
            PlayerPrefs = new Dictionary<string, object>();

            if (deferLibrary)
            {
                LoadConfig();
                LoadPrefs();
            }
            else
            {
                LoadAll();
                _libraryLoaded = true;
            }
        }

        public void StartBackgroundLibraryLoad()
        {
            if (_libraryLoaded) return;
            lock (_loadLock)
            {
                if (_libraryLoaded || _libraryLoadTask != null) return;
                _libraryLoadTask = System.Threading.Tasks.Task.Run(delegate
                {
                    LoadLibrary();
                    LoadProgress();
                    _libraryLoaded = true;
                });
            }
        }

        public System.Threading.Tasks.Task EnsureLibraryLoadedAsync()
        {
            if (_libraryLoaded) return System.Threading.Tasks.Task.FromResult(true);
            StartBackgroundLibraryLoad();
            System.Threading.Tasks.Task t;
            lock (_loadLock) { t = _libraryLoadTask; }
            return t ?? System.Threading.Tasks.Task.FromResult(true);
        }

        private string ResolveWritableDir(string sub)
        {
            string local = Path.Combine(BaseDir, "userdata", sub);
            if (CanWrite(local)) return local;
            string lad = Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Path.GetTempPath();
            string fallback = Path.Combine(lad, "RIALTO", sub);
            TryMkdir(fallback);
            return fallback;
        }

        private static bool CanWrite(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, ".rialto_probe");
                File.WriteAllText(probe, "1");
                File.Delete(probe);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void TryMkdir(string dir)
        {
            try { Directory.CreateDirectory(dir); } catch { }
        }

        public void Log(string msg)
        {
            try
            {
                string path = Path.Combine(LogDir, "native.log");
                lock (_lock)
                {
                    var fi = new FileInfo(path);
                    if (fi.Exists && fi.Length > 3 * 1024 * 1024) File.WriteAllText(path, "");
                    File.AppendAllText(path, "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + msg + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }
        }

        public static string Sha1Short(string input, int len = 16)
        {
            using (var sha1 = SHA1.Create())
            {
                byte[] bytes = sha1.ComputeHash(Encoding.UTF8.GetBytes(input ?? ""));
                var sb = new StringBuilder(bytes.Length * 2);
                for (int i = 0; i < bytes.Length; i++) sb.Append(bytes[i].ToString("x2"));
                string hex = sb.ToString();
                return hex.Length > len ? hex.Substring(0, len) : hex;
            }
        }

        public string SaveCustomCover(string itemId, string sourceFilePath)
        {
            if (string.IsNullOrEmpty(sourceFilePath) || !File.Exists(sourceFilePath))
                throw new Exception("找不到所选海报图片文件");
            byte[] bytes = File.ReadAllBytes(sourceFilePath);
            if (bytes.Length < 512)
                throw new Exception("图片文件无效或过小");
            string ext = Path.GetExtension(sourceFilePath).ToLowerInvariant();
            if (ext != ".jpg" && ext != ".jpeg" && ext != ".png" && ext != ".webp" && ext != ".bmp")
                ext = ".jpg";
            string safeId = SafeLeafName(string.IsNullOrEmpty(itemId) ? "item" : itemId);
            if (string.IsNullOrEmpty(safeId)) safeId = "item";
            string hash = Sha1Short(sourceFilePath + ":" + bytes.Length + ":" + JsonHelper.NowMs(), 8);
            string fileName = "custom_" + safeId + "_" + hash + ext;
            TryMkdir(CoverDir);
            string dest = Path.Combine(CoverDir, fileName);
            string tmp = dest + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            try
            {
                if (File.Exists(dest)) File.Replace(tmp, dest, null, true);
                else File.Move(tmp, dest);
            }
            catch
            {
                File.Copy(tmp, dest, true);
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
            ImageCache.Invalidate(dest);
            return "/covers/" + fileName;
        }

        public string ResolveBackdropLocalPath(MediaItem item)
        {
            if (item == null || item.Meta == null) return null;
            string bd = item.Meta.Backdrop;
            if (!string.IsNullOrEmpty(bd))
            {
                if (bd.StartsWith("/covers/", StringComparison.OrdinalIgnoreCase))
                {
                    string f = Path.Combine(CoverDir, SafeLeafName(bd.Substring("/covers/".Length)));
                    if (File.Exists(f)) return f;
                }
                string leaf = SafeLeafName(bd);
                if (!string.IsNullOrEmpty(leaf))
                {
                    string f2 = Path.Combine(CoverDir, leaf);
                    if (File.Exists(f2)) return f2;
                }
            }
            if (!string.IsNullOrEmpty(item.Meta.DoubanId))
            {
                string byId = Path.Combine(CoverDir, "bd_" + SafeLeafName(item.Meta.DoubanId) + ".jpg");
                if (File.Exists(byId)) return byId;
            }
            return null;
        }

        public string ResolveCoverLocalPath(MediaItem item)
        {
            if (item == null) return null;
            string c = item.Cover;
            if (!string.IsNullOrEmpty(c))
            {
                try
                {
                    if (!c.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                        && !c.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                        && File.Exists(c))
                        return c;
                }
                catch { }
                if (c.StartsWith("/covers/", StringComparison.OrdinalIgnoreCase))
                {
                    string f = Path.Combine(CoverDir, SafeLeafName(c.Substring("/covers/".Length)));
                    if (File.Exists(f)) return f;
                }
                string leaf = SafeLeafName(c);
                if (!string.IsNullOrEmpty(leaf))
                {
                    string f2 = Path.Combine(CoverDir, leaf);
                    if (File.Exists(f2)) return f2;
                }
            }
            if (item.Meta != null && !string.IsNullOrEmpty(item.Meta.DoubanId))
            {
                string byId = Path.Combine(CoverDir, SafeLeafName(item.Meta.DoubanId) + ".jpg");
                if (File.Exists(byId)) return byId;
            }
            if (!string.IsNullOrEmpty(item.Id))
            {
                string byItemId = Path.Combine(CoverDir, SafeLeafName(item.Id) + ".jpg");
                if (File.Exists(byItemId)) return byItemId;
            }
            return null;
        }

        private static string SafeLeafName(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            int q = s.IndexOfAny(new[] { '?', '#' });
            if (q >= 0) s = s.Substring(0, q);
            int slash = s.LastIndexOfAny(new[] { '/', '\\' });
            if (slash >= 0) s = s.Substring(slash + 1);
            return System.Text.RegularExpressions.Regex.Replace(s, @"[^a-zA-Z0-9._-]", "");
        }

        private static string SafeSubtitleExt(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return ".srt";
            int dot = fileName.LastIndexOf('.');
            if (dot < 0 || dot >= fileName.Length - 1) return ".srt";
            string ext = fileName.Substring(dot).ToLowerInvariant();
            if (System.Text.RegularExpressions.Regex.IsMatch(ext, @"^\.[a-z0-9]{1,8}$")) return ext;
            return ".srt";
        }

        private static bool IsBinarySubtitleExt(string ext)
        {
            return string.Equals(ext, ".sup", StringComparison.OrdinalIgnoreCase);
        }

        public string SaveSubtitleUtf8(string fid, string fileName, byte[] rawBytes)
        {
            TryMkdir(SubDir);
            string ext = SafeSubtitleExt(fileName);
            string dest = Path.Combine(SubDir, Sha1Short(fid, 16) + ext);
            bool binary = IsBinarySubtitleExt(ext);
            string text = binary ? null : DecodeSubtitleBytes(rawBytes);
            lock (_lock)
            {
                string tmp = dest + "." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".tmp";
                if (binary) File.WriteAllBytes(tmp, rawBytes ?? new byte[0]);
                else File.WriteAllText(tmp, text, new UTF8Encoding(true));
                try
                {
                    if (File.Exists(dest)) File.Replace(tmp, dest, null, true);
                    else File.Move(tmp, dest);
                }
                catch
                {
                    try { File.Copy(tmp, dest, true); } catch { }
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
            }
            return dest;
        }

        public string GetCachedSubtitlePath(string fid, string fileName)
        {
            string ext = SafeSubtitleExt(fileName);
            string dest = Path.Combine(SubDir, Sha1Short(fid, 16) + ext);
            if (!File.Exists(dest)) return null;
            if (IsBinarySubtitleExt(ext)) return dest;
            lock (_lock)
            {
                try
                {
                    // Auto-upgrade legacy cached non-UTF8 (e.g. GBK/GB18030) or double-encoded subtitles in-place
                    byte[] raw = File.ReadAllBytes(dest);
                    bool hasUtf8Bom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
                    string decoded = DecodeSubtitleBytes(raw);
                    bool needsRewrite = !hasUtf8Bom;
                    if (!needsRewrite)
                    {
                        string existing = Encoding.UTF8.GetString(raw, 3, raw.Length - 3);
                        if (existing != decoded) needsRewrite = true;
                    }
                    if (needsRewrite)
                    {
                        string tmp = dest + "." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".tmp";
                        File.WriteAllText(tmp, decoded, new UTF8Encoding(true));
                        try
                        {
                            if (File.Exists(dest)) File.Replace(tmp, dest, null, true);
                            else File.Move(tmp, dest);
                        }
                        catch
                        {
                            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                        }
                    }
                }
                catch { }
            }
            return dest;
        }

        public static string DecodeSubtitleBytes(byte[] buf)
        {
            if (buf == null || buf.Length == 0) return "";
            if (buf.Length >= 3 && buf[0] == 0xEF && buf[1] == 0xBB && buf[2] == 0xBF)
            {
                return RepairLatin1Mojibake(Encoding.UTF8.GetString(buf, 3, buf.Length - 3));
            }
            if (buf.Length >= 2 && buf[0] == 0xFF && buf[1] == 0xFE)
                return Encoding.Unicode.GetString(buf, 2, buf.Length - 2);
            if (buf.Length >= 2 && buf[0] == 0xFE && buf[1] == 0xFF)
                return Encoding.BigEndianUnicode.GetString(buf, 2, buf.Length - 2);

            // Detect BOM-less UTF-16 LE / BE (many NUL bytes in even or odd positions)
            int checkLen = Math.Min(buf.Length, 4096);
            int nulEven = 0, nulOdd = 0;
            for (int i = 0; i < checkLen; i++)
            {
                if (buf[i] == 0)
                {
                    if ((i & 1) == 0) nulEven++;
                    else nulOdd++;
                }
            }
            if (nulOdd > checkLen / 8 && nulEven < nulOdd / 4)
                return Encoding.Unicode.GetString(buf);
            if (nulEven > checkLen / 8 && nulOdd < nulEven / 4)
                return Encoding.BigEndianUnicode.GetString(buf);

            try
            {
                var strictUtf8 = new UTF8Encoding(false, true);
                string s = strictUtf8.GetString(buf);
                return RepairLatin1Mojibake(s);
            }
            catch
            {
                try { return Encoding.GetEncoding(54936).GetString(buf); }
                catch
                {
                    try { return Encoding.GetEncoding(936).GetString(buf); }
                    catch { return Encoding.UTF8.GetString(buf); }
                }
            }
        }

        private static string RepairLatin1Mojibake(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            int cjk = 0, latinExt = 0, consecPairs = 0;
            int limit = Math.Min(text.Length, 16000);
            for (int i = 0; i < limit; i++)
            {
                char c = text[i];
                if (c >= 0x4E00 && c <= 0x9FFF) cjk++;
                else if (c >= 0x00A1 && c <= 0x00FF)
                {
                    latinExt++;
                    if (i + 1 < limit && text[i + 1] >= 0x00A1 && text[i + 1] <= 0x00FF)
                    {
                        consecPairs++;
                        i++;
                        latinExt++;
                    }
                }
            }
            // Genuine GBK-as-Latin1 mojibake has dense consecutive high-byte pairs (e.g. "¿ìµã»ï¼Æ"),
            // whereas European UTF-8 subtitles (French/German/Spanish) have isolated accented vowels.
            if (cjk < 5 && latinExt >= 24 && consecPairs >= 8 && consecPairs * 3 >= latinExt)
            {
                try
                {
                    byte[] latinBytes = Encoding.GetEncoding(28591).GetBytes(text);
                    string candidate = Encoding.GetEncoding(54936).GetString(latinBytes);
                    int candCjk = 0, candRep = 0;
                    int cLim = Math.Min(candidate.Length, 16000);
                    for (int i = 0; i < cLim; i++)
                    {
                        char c = candidate[i];
                        if (c >= 0x4E00 && c <= 0x9FFF) candCjk++;
                        else if (c == '\uFFFD') candRep++;
                    }
                    if (candCjk > latinExt / 4 && candRep < candCjk / 5)
                        return candidate;
                }
                catch { }
            }
            return text;
        }

        public object SyncLock { get { return _lock; } }

        public List<MediaItem> GetLibrarySnapshot()
        {
            lock (_lock) return new List<MediaItem>(Library);
        }

        public void ReplaceLibrary(List<MediaItem> items)
        {
            lock (_lock)
            {
                Library.Clear();
                if (items != null) Library.AddRange(items);
            }
        }

        private void LoadAll()
        {
            LoadConfig();
            LoadLibrary();
            LoadProgress();
            LoadPrefs();
        }

        private Dictionary<string, object> ReadJsonDict(string file)
        {
            string[] candidates = new[] { file, file + ".bak" };
            foreach (string path in candidates)
            {
                try
                {
                    string txt = null;
                    lock (_lock)
                    {
                        if (!File.Exists(path)) continue;
                        txt = File.ReadAllText(path, Encoding.UTF8).TrimStart('\uFEFF');
                    }
                    if (string.IsNullOrWhiteSpace(txt)) continue;
                    var parsed = _json.Value.DeserializeObject(txt) as Dictionary<string, object>;
                    if (parsed != null) return parsed;
                }
                catch (Exception ex)
                {
                    Log("ReadJsonDict failed " + path + ": " + ex.Message);
                }
            }
            return null;
        }

        private void WriteJsonAtomic(string file, object obj)
        {
            lock (_lock)
            {
                TryMkdir(Path.GetDirectoryName(file));
                string txt = _json.Value.Serialize(obj);
                string tmp = file + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
                byte[] bytes = new UTF8Encoding(false).GetBytes(txt);
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }

                try
                {
                    for (int attempt = 0; attempt < 4; attempt++)
                    {
                        try
                        {
                            if (File.Exists(file))
                            {
                                File.Replace(tmp, file, file + ".bak", true);
                            }
                            else
                            {
                                File.Move(tmp, file);
                            }
                            tmp = null;
                            return;
                        }
                        catch (Exception ex)
                        {
                            if (!(ex is IOException || ex is UnauthorizedAccessException) || attempt == 3) throw;
                            System.Threading.Thread.Sleep(50 * (attempt + 1));
                        }
                    }
                }
                finally
                {
                    if (!string.IsNullOrEmpty(tmp)) { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
                }
            }
        }

        private void LoadConfig()
        {
            var d = ReadJsonDict(Path.Combine(DataDir, "config.json"));
            if (d == null) return;

            var cfg = new AppConfig();
            cfg.Cookies = JsonHelper.Str(d, "cookies");
            cfg.Cookies115 = JsonHelper.Str(d, "cookies115");
            cfg.LastScanAt = JsonHelper.Long(d, "lastScanAt");
            cfg.PreferOriginalStream = JsonHelper.Bool(d, "preferOriginalStream", false);

            var settingsDict = JsonHelper.Dict(d, "settings");
            if (settingsDict != null && settingsDict.ContainsKey("autoMatch"))
                cfg.AutoMatch = JsonHelper.Bool(settingsDict, "autoMatch", true);
            else if (d.ContainsKey("autoMatch"))
                cfg.AutoMatch = JsonHelper.Bool(d, "autoMatch", true);
            if (settingsDict != null && settingsDict.ContainsKey("preferOriginalStream"))
                cfg.PreferOriginalStream = JsonHelper.Bool(settingsDict, "preferOriginalStream", cfg.PreferOriginalStream);

            var u = JsonHelper.Dict(d, "user");
            if (u != null)
            {
                var raw = JsonHelper.Dict(u, "raw");
                string av = JsonHelper.Str(u, "avatar");
                if (string.IsNullOrEmpty(av) && raw != null) av = JsonHelper.Str(raw, "avatarUri");
                cfg.User = new QuarkUser
                {
                    Nickname = JsonHelper.Str(u, "nickname", "夸克用户"),
                    Avatar = av,
                    Mobile = JsonHelper.Str(u, "mobile"),
                    MemberType = JsonHelper.Str(u, "memberType")
                };
            }

            var m = JsonHelper.Dict(d, "member");
            if (m != null)
            {
                cfg.Member = new QuarkMember
                {
                    MemberType = JsonHelper.Str(m, "memberType"),
                    TotalCapacity = JsonHelper.Long(m, "totalCapacity"),
                    UseCapacity = JsonHelper.Long(m, "useCapacity")
                };
            }

            var u115 = JsonHelper.Dict(d, "user115");
            if (u115 != null)
            {
                cfg.User115 = new QuarkUser
                {
                    Nickname = JsonHelper.Str(u115, "nickname", "115 用户"),
                    Avatar = JsonHelper.Str(u115, "avatar"),
                    MemberType = JsonHelper.Str(u115, "memberType")
                };
            }

            var m115 = JsonHelper.Dict(d, "member115");
            if (m115 != null)
            {
                cfg.Member115 = new QuarkMember
                {
                    MemberType = JsonHelper.Str(m115, "memberType"),
                    TotalCapacity = JsonHelper.Long(m115, "totalCapacity"),
                    UseCapacity = JsonHelper.Long(m115, "useCapacity")
                };
            }

            foreach (var o in JsonHelper.List(d, "scanRoots"))
            {
                var rd = o as Dictionary<string, object>;
                if (rd == null) continue;
                cfg.ScanRoots.Add(new ScanRoot
                {
                    Provider = JsonHelper.Str(rd, "provider", "quark"),
                    Fid = JsonHelper.Str(rd, "fid", "0"),
                    Name = JsonHelper.Str(rd, "name", "全部文件"),
                    Path = JsonHelper.Str(rd, "path", "/")
                });
            }

            Config = cfg;
        }

        public void SaveConfig()
        {
            lock (_lock)
            {
                var roots = new List<Dictionary<string, object>>();
                foreach (var r in Config.ScanRoots)
                {
                    roots.Add(new Dictionary<string, object>
                    {
                        { "provider", string.IsNullOrEmpty(r.Provider) ? "quark" : r.Provider },
                        { "fid", r.Fid },
                        { "name", r.Name },
                        { "path", r.Path }
                    });
                }

                var payload = new Dictionary<string, object>
                {
                    { "cookies", Config.Cookies ?? "" },
                    { "cookies115", Config.Cookies115 ?? "" },
                    { "scanRoots", roots },
                    { "autoMatch", Config.AutoMatch },
                    { "preferOriginalStream", Config.PreferOriginalStream },
                    { "lastScanAt", Config.LastScanAt },
                    { "settings", new Dictionary<string, object> { { "autoMatch", Config.AutoMatch }, { "preferOriginalStream", Config.PreferOriginalStream } } }
                };

                if (Config.User != null)
                {
                    payload["user"] = new Dictionary<string, object>
                    {
                        { "nickname", Config.User.Nickname ?? "" },
                        { "avatar", Config.User.Avatar ?? "" },
                        { "mobile", Config.User.Mobile ?? "" },
                        { "memberType", Config.User.MemberType ?? "" }
                    };
                }
                if (Config.Member != null)
                {
                    payload["member"] = new Dictionary<string, object>
                    {
                        { "memberType", Config.Member.MemberType ?? "" },
                        { "totalCapacity", Config.Member.TotalCapacity },
                        { "useCapacity", Config.Member.UseCapacity }
                    };
                }
                if (Config.User115 != null)
                {
                    payload["user115"] = new Dictionary<string, object>
                    {
                        { "nickname", Config.User115.Nickname ?? "" },
                        { "avatar", Config.User115.Avatar ?? "" },
                        { "memberType", Config.User115.MemberType ?? "" }
                    };
                }
                if (Config.Member115 != null)
                {
                    payload["member115"] = new Dictionary<string, object>
                    {
                        { "memberType", Config.Member115.MemberType ?? "" },
                        { "totalCapacity", Config.Member115.TotalCapacity },
                        { "useCapacity", Config.Member115.UseCapacity }
                    };
                }

                WriteJsonAtomic(Path.Combine(DataDir, "config.json"), payload);
            }
        }

        private void LoadLibrary()
        {
            var d = ReadJsonDict(Path.Combine(DataDir, "library.json"));
            if (d == null) return;
            var list = new List<MediaItem>();
            foreach (var o in JsonHelper.List(d, "items"))
            {
                var idict = o as Dictionary<string, object>;
                if (idict == null) continue;
                var item = ParseMediaItem(idict);
                if (item != null && !string.IsNullOrEmpty(item.Id)) list.Add(item);
            }
            lock (_lock)
            {
                Library = list;
            }
        }

        private static MediaItem ParseMediaItem(Dictionary<string, object> d)
        {
            var item = new MediaItem
            {
                Id = JsonHelper.Str(d, "id"),
                Key = JsonHelper.Str(d, "key"),
                Provider = JsonHelper.Str(d, "provider", "quark"),
                ManualLocked = JsonHelper.Bool(d, "manualLocked", false),
                Kind = JsonHelper.Str(d, "kind", "movie"),
                Category = JsonHelper.Str(d, "category"),
                Title = JsonHelper.Str(d, "title"),
                RawTitle = JsonHelper.Str(d, "rawTitle"),
                AltTitle = JsonHelper.Str(d, "altTitle"),
                Year = JsonHelper.NullableInt(d, "year"),
                Season = JsonHelper.NullableInt(d, "season"),
                DefaultFid = JsonHelper.Str(d, "defaultFid"),
                Cover = JsonHelper.Str(d, "cover"),
                CoverRemote = JsonHelper.Str(d, "coverRemote"),
                AddedAt = JsonHelper.Long(d, "addedAt"),
                UpdatedAt = JsonHelper.Long(d, "updatedAt"),
                DefaultSubtitle = JsonHelper.Str(d, "defaultSubtitle")
            };

            var src = JsonHelper.Dict(d, "source");
            if (src != null)
            {
                item.SourceRootName = JsonHelper.Str(src, "rootName");
                item.SourcePath = JsonHelper.Str(src, "path");
            }

            foreach (var fo in JsonHelper.List(d, "files"))
            {
                var fd = fo as Dictionary<string, object>;
                if (fd == null) continue;
                var qd = JsonHelper.Dict(fd, "quality");
                item.Files.Add(new MediaFile
                {
                    Provider = JsonHelper.Str(fd, "provider", item.Provider),
                    Fid = JsonHelper.Str(fd, "fid"),
                    PickCode = JsonHelper.Str(fd, "pickCode"),
                    ContentHash = JsonHelper.Str(fd,"contentHash"),
                    Name = JsonHelper.Str(fd, "name"),
                    Path = JsonHelper.Str(fd, "path"),
                    Size = JsonHelper.Long(fd, "size"),
                    Season = JsonHelper.NullableInt(fd, "season"),
                    Episode = JsonHelper.NullableInt(fd, "episode"),
                    Ext = JsonHelper.Str(fd, "ext"),
                    UpdatedAt = JsonHelper.Long(fd, "updatedAt"),
                    Quality = qd == null ? new MediaQuality() : new MediaQuality
                    {
                        Resolution = JsonHelper.Str(qd, "resolution"),
                        Source = JsonHelper.Str(qd, "source"),
                        Hdr = JsonHelper.Bool(qd, "hdr"),
                        Codec = JsonHelper.Str(qd, "codec"),
                        Label = JsonHelper.Str(qd, "label")
                    }
                });
            }

            foreach (var so in JsonHelper.List(d, "subtitles"))
            {
                var sd = so as Dictionary<string, object>;
                if (sd == null) continue;
                item.Subtitles.Add(new SubtitleTrack
                {
                    Provider = JsonHelper.Str(sd, "provider", item.Provider),
                    Fid = JsonHelper.Str(sd, "fid"),
                    PickCode = JsonHelper.Str(sd, "pickCode"),
                    Name = JsonHelper.Str(sd, "name"),
                    Path = JsonHelper.Str(sd, "path"),
                    Ext = JsonHelper.Str(sd, "ext"),
                    IsDefault = JsonHelper.Bool(sd, "default")
                });
            }

            var md = JsonHelper.Dict(d, "meta");
            if (md != null)
            {
                item.Meta = new MediaMeta
                {
                    DoubanId = JsonHelper.Str(md, "doubanId"),
                    IsTv = JsonHelper.Bool(md, "isTv"),
                    Title = JsonHelper.Str(md, "title"),
                    OriginalTitle = JsonHelper.Str(md, "originalTitle"),
                    Year = JsonHelper.NullableInt(md, "year"),
                    Rating = JsonHelper.Double(md, "rating"),
                    RatingCount = JsonHelper.Int(md, "ratingCount"),
                    Genres = JsonHelper.StrList(md, "genres"),
                    Countries = JsonHelper.StrList(md, "countries"),
                    Intro = JsonHelper.Str(md, "intro"),
                    CoverUrl = JsonHelper.Str(md, "coverUrl"),
                    Cover = JsonHelper.Str(md, "cover"),
                    CoverRemote = JsonHelper.Str(md, "coverRemote"),
                    Backdrop = JsonHelper.Str(md, "backdrop"),
                    BackdropRemote = JsonHelper.Str(md, "backdropRemote"),
                    Directors = JsonHelper.StrList(md, "directors"),
                    Actors = JsonHelper.StrList(md, "actors"),
                    Durations = JsonHelper.StrList(md, "durations"),
                    EpisodesCount = JsonHelper.Int(md, "episodesCount"),
                    DetailLoaded = JsonHelper.Bool(md, "detailLoaded"),
                    Source = JsonHelper.Str(md, "source")
                };
            }
            return item;
        }

        public void SaveLibrary()
        {
            lock (_lock)
            {
                var items = new List<Dictionary<string, object>>();
                foreach (var it in Library)
                {
                    var files = new List<Dictionary<string, object>>();
                    foreach (var f in it.Files)
                    {
                        files.Add(new Dictionary<string, object>
                        {
                            { "provider", string.IsNullOrEmpty(f.Provider) ? it.Provider : f.Provider },
                            { "fid", f.Fid },
                            { "pickCode", f.PickCode ?? "" },
                            { "contentHash", f.ContentHash ?? "" },
                            { "name", f.Name },
                            { "path", f.Path },
                            { "size", f.Size },
                            { "season", f.Season },
                            { "episode", f.Episode },
                            { "ext", f.Ext },
                            { "updatedAt", f.UpdatedAt },
                            { "quality", new Dictionary<string, object>
                                {
                                    { "resolution", f.Quality != null ? f.Quality.Resolution : "" },
                                    { "source", f.Quality != null ? f.Quality.Source : "" },
                                    { "hdr", f.Quality != null && f.Quality.Hdr },
                                    { "codec", f.Quality != null ? f.Quality.Codec : "" },
                                    { "label", f.Quality != null ? f.Quality.Label : "" }
                                }
                            }
                        });
                    }

                    var subs = new List<Dictionary<string, object>>();
                    foreach (var s in it.Subtitles)
                    {
                        subs.Add(new Dictionary<string, object>
                        {
                            { "provider", string.IsNullOrEmpty(s.Provider) ? it.Provider : s.Provider },
                            { "fid", s.Fid },
                            { "pickCode", s.PickCode ?? "" },
                            { "name", s.Name },
                            { "path", s.Path ?? "" },
                            { "ext", s.Ext },
                            { "default", s.IsDefault }
                        });
                    }

                    Dictionary<string, object> metaObj = null;
                    if (it.Meta != null)
                    {
                        metaObj = new Dictionary<string, object>
                        {
                            { "doubanId", it.Meta.DoubanId },
                            { "isTv", it.Meta.IsTv },
                            { "title", it.Meta.Title },
                            { "originalTitle", it.Meta.OriginalTitle },
                            { "year", it.Meta.Year },
                            { "rating", it.Meta.Rating },
                            { "ratingCount", it.Meta.RatingCount },
                            { "genres", it.Meta.Genres },
                            { "countries", it.Meta.Countries },
                            { "intro", it.Meta.Intro },
                            { "coverUrl", it.Meta.CoverUrl },
                            { "cover", it.Meta.Cover },
                            { "coverRemote", it.Meta.CoverRemote },
                            { "backdrop", it.Meta.Backdrop ?? "" },
                            { "backdropRemote", it.Meta.BackdropRemote ?? "" },
                            { "directors", it.Meta.Directors },
                            { "actors", it.Meta.Actors },
                            { "durations", it.Meta.Durations },
                            { "episodesCount", it.Meta.EpisodesCount },
                            { "detailLoaded", it.Meta.DetailLoaded },
                            { "source", it.Meta.Source }
                        };
                    }

                    items.Add(new Dictionary<string, object>
                    {
                        { "id", it.Id },
                        { "key", it.Key },
                        { "provider", string.IsNullOrEmpty(it.Provider) ? "quark" : it.Provider },
                        { "manualLocked", it.ManualLocked },
                        { "kind", it.Kind },
                        { "category", it.Category ?? "" },
                        { "title", it.Title },
                        { "rawTitle", it.RawTitle ?? "" },
                        { "altTitle", it.AltTitle ?? "" },
                        { "year", it.Year },
                        { "season", it.Season },
                        { "files", files },
                        { "defaultFid", it.DefaultFid },
                        { "cover", it.Cover },
                        { "coverRemote", it.CoverRemote },
                        { "meta", metaObj },
                        { "addedAt", it.AddedAt },
                        { "updatedAt", it.UpdatedAt },
                        { "source", new Dictionary<string, object> { { "rootName", it.SourceRootName }, { "path", it.SourcePath } } },
                        { "subtitles", subs },
                        { "defaultSubtitle", it.DefaultSubtitle }
                    });
                }

                var payload = new Dictionary<string, object>
                {
                    { "version", 2 },
                    { "updatedAt", JsonHelper.NowMs() },
                    { "items", items }
                };
                WriteJsonAtomic(Path.Combine(DataDir, "library.json"), payload);
            }
        }

        private void LoadProgress()
        {
            var d = ReadJsonDict(Path.Combine(DataDir, "progress.json"));
            if (d == null) return;
            var map = new Dictionary<string, ItemProgress>();
            var items = JsonHelper.Dict(d, "items") ?? d;
            foreach (var kv in items)
            {
                var entry = kv.Value as Dictionary<string, object>;
                if (entry == null) continue;
                var ip = new ItemProgress
                {
                    Hidden = JsonHelper.Bool(entry,"hidden"),
                    LastFid = JsonHelper.Str(entry, "lastFid"),
                    LastAt = JsonHelper.Long(entry, "lastAt")
                };
                var files = JsonHelper.Dict(entry, "files");
                if (files != null)
                {
                    foreach (var fkv in files)
                    {
                        var fd = fkv.Value as Dictionary<string, object>;
                        if (fd == null) continue;
                        ip.Files[fkv.Key] = new FileProgress
                        {
                            Marked = JsonHelper.Bool(fd,"marked"),
                            Time = JsonHelper.Double(fd, "time"),
                            Duration = JsonHelper.Double(fd, "duration"),
                            At = JsonHelper.Long(fd, "at")
                        };
                    }
                }
                map[kv.Key] = ip;
            }
            lock (_lock)
            {
                Progress = map;
            }
        }

        public void SaveProgress(string itemId, string fid, double time, double duration)
        {
            if (string.IsNullOrEmpty(itemId) || string.IsNullOrEmpty(fid)) return;
            lock (_lock)
            {
                long now = JsonHelper.NowMs();
                ItemProgress ip;
                if (!Progress.TryGetValue(itemId, out ip))
                {
                    ip = new ItemProgress();
                    Progress[itemId] = ip;
                }
                ip.Hidden=false;
                ip.LastFid = fid;
                ip.LastAt = now;
                ip.Files[fid] = new FileProgress { Time = time, Duration = duration, At = now };
                PersistProgress();
            }
        }

        void PersistProgress()
        {
                var ser = new Dictionary<string, object>();
                foreach (var kv in Progress)
                {
                    var filesObj = new Dictionary<string, object>();
                    foreach (var fkv in kv.Value.Files)
                    {
                        filesObj[fkv.Key] = new Dictionary<string, object>
                        {
                            { "marked", fkv.Value.Marked },
                            { "time", fkv.Value.Time },
                            { "duration", fkv.Value.Duration },
                            { "at", fkv.Value.At }
                        };
                    }
                    ser[kv.Key] = new Dictionary<string, object>
                    {
                        { "hidden", kv.Value.Hidden },
                        { "lastFid", kv.Value.LastFid },
                        { "lastAt", kv.Value.LastAt },
                        { "files", filesObj }
                    };
                }
                WriteJsonAtomic(Path.Combine(DataDir, "progress.json"),
                    new Dictionary<string, object> { { "version", 2 }, { "items", ser } });
        }

        public FileProgress GetFileProgress(string itemId, string fid)
        {
            lock (_lock)
            {
                ItemProgress ip;
                if (!Progress.TryGetValue(itemId ?? "", out ip)) return null;
                FileProgress fp;
                if (!ip.Files.TryGetValue(fid ?? "", out fp)) return null;
                return fp;
            }
        }

        private void LoadPrefs()
        {
            var d = ReadJsonDict(Path.Combine(DataDir, "prefs.json"));
            if (d != null) PlayerPrefs = d;
        }

        public void SavePref(string key, object value)
        {
            lock (_lock)
            {
                PlayerPrefs[key] = value;
                try
                {
                    WriteJsonAtomic(Path.Combine(DataDir, "prefs.json"), new Dictionary<string, object>(PlayerPrefs));
                }
                catch (Exception ex) { Log("SavePref warn: " + ex.Message); }
            }
        }

        public double GetPrefDouble(string key, double fallback)
        {
            lock (_lock) return JsonHelper.Double(PlayerPrefs, key, fallback);
        }

        public string GetPrefStr(string key, string fallback)
        {
            lock (_lock) return JsonHelper.Str(PlayerPrefs, key, fallback);
        }

        /* ==================== Incremental Dir Cache & Meta Cooldowns ==================== */

        public Dictionary<string, CachedDirEntry> LoadDirCache()
        {
            var result = new Dictionary<string, CachedDirEntry>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var d = ReadJsonDict(Path.Combine(DataDir, "dir_cache.json"));
                if (d == null) return result;
                var dirs = JsonHelper.Dict(d, "dirs");
                if (dirs == null) return result;
                foreach (var kv in dirs)
                {
                    var cd = kv.Value as Dictionary<string, object>;
                    if (cd == null) continue;
                    var entry = new CachedDirEntry
                    {
                        Provider = JsonHelper.Str(cd, "provider", "quark"),
                        Fid = JsonHelper.Str(cd, "fid"),
                        UpdatedAt = JsonHelper.Long(cd, "updatedAt"),
                        IncludeItems = JsonHelper.Int(cd, "includeItems", -1),
                        HasSubDirs = JsonHelper.Bool(cd, "hasSubDirs", false),
                        CachedAt = JsonHelper.Long(cd, "cachedAt")
                    };
                    foreach (var fo in JsonHelper.List(cd, "entries"))
                    {
                        var fd = fo as Dictionary<string, object>;
                        if (fd == null) continue;
                        bool? sub = null;
                        if (fd.ContainsKey("hasSubDirs") && fd["hasSubDirs"] != null)
                            sub = JsonHelper.Bool(fd, "hasSubDirs", false);
                        entry.Entries.Add(new QuarkFileEntry
                        {
                            Provider = entry.Provider,
                            Fid = JsonHelper.Str(fd, "fid"),
                            PickCode = JsonHelper.Str(fd, "pickCode"),
                            ContentHash = JsonHelper.Str(fd,"contentHash"),
                            Name = JsonHelper.Str(fd, "name"),
                            Size = JsonHelper.Long(fd, "size"),
                            IsDir = JsonHelper.Bool(fd, "isDir", false),
                            Category = JsonHelper.Int(fd, "category"),
                            UpdatedAt = JsonHelper.Long(fd, "updatedAt"),
                            IncludeItems = JsonHelper.Int(fd, "includeItems", -1),
                            HasSubDirs = sub
                        });
                    }
                    result[kv.Key] = entry;
                }
            }
            catch (Exception ex) { Log("LoadDirCache warn: " + ex.Message); }
            return result;
        }

        public void SaveDirCache(Dictionary<string, CachedDirEntry> cache)
        {
            if (cache == null) return;
            lock (_lock)
            {
                try
                {
                    var dirs = new Dictionary<string, object>();
                    foreach (var kv in cache)
                    {
                        var ce = kv.Value;
                        if (ce == null) continue;
                        var elist = new List<Dictionary<string, object>>();
                        foreach (var f in ce.Entries)
                        {
                            var fd = new Dictionary<string, object>
                            {
                                { "fid", f.Fid ?? "" },
                                { "pickCode", f.PickCode ?? "" },
                                { "contentHash", f.ContentHash ?? "" },
                                { "name", f.Name ?? "" },
                                { "size", f.Size },
                                { "isDir", f.IsDir },
                                { "category", f.Category },
                                { "updatedAt", f.UpdatedAt },
                                { "includeItems", f.IncludeItems }
                            };
                            if (f.HasSubDirs.HasValue) fd["hasSubDirs"] = f.HasSubDirs.Value;
                            elist.Add(fd);
                        }
                        dirs[kv.Key] = new Dictionary<string, object>
                        {
                            { "provider", ce.Provider ?? "quark" },
                            { "fid", ce.Fid ?? "" },
                            { "updatedAt", ce.UpdatedAt },
                            { "includeItems", ce.IncludeItems },
                            { "hasSubDirs", ce.HasSubDirs },
                            { "cachedAt", ce.CachedAt },
                            { "entries", elist }
                        };
                    }
                    WriteJsonAtomic(Path.Combine(DataDir, "dir_cache.json"),
                        new Dictionary<string, object> { { "version", 1 }, { "updatedAt", JsonHelper.NowMs() }, { "dirs", dirs } });
                }
                catch (Exception ex) { Log("SaveDirCache warn: " + ex.Message); }
            }
        }

        public void ClearDirCache()
        {
            lock (_lock)
            {
                try
                {
                    string p = Path.Combine(DataDir, "dir_cache.json");
                    if (File.Exists(p)) File.Delete(p);
                    string b = p + ".bak";
                    if (File.Exists(b)) File.Delete(b);
                }
                catch { }
            }
        }

        public Dictionary<string, long> LoadMetaCooldowns()
        {
            var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var d = ReadJsonDict(Path.Combine(DataDir, "meta_skip.json"));
                if (d == null) return map;
                var items = JsonHelper.Dict(d, "items");
                if (items == null) return map;
                long now = JsonHelper.NowMs();
                foreach (var kv in items)
                {
                    long until = JsonHelper.Long(items, kv.Key, 0);
                    if (until > now) map[kv.Key] = until;
                }
            }
            catch { }
            return map;
        }

        public void SaveMetaCooldowns(Dictionary<string, long> map)
        {
            if (map == null) return;
            lock (_lock)
            {
                try
                {
                    long now = JsonHelper.NowMs();
                    var clean = new Dictionary<string, object>();
                    foreach (var kv in map)
                    {
                        if (kv.Value > now) clean[kv.Key] = kv.Value;
                    }
                    WriteJsonAtomic(Path.Combine(DataDir, "meta_skip.json"),
                        new Dictionary<string, object> { { "version", 1 }, { "items", clean } });
                }
                catch { }
            }
        }
    }
}
