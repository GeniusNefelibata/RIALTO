using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Rialto
{
    public class QuarkAuthException : Exception
    {
        public QuarkAuthException(string message) : base(message) { }
    }

    public class QrSessionInfo
    {
        public string Token = "";
        public string QrUrl = "";
        public long ExpiresAt;
    }

    public class QrPollResult
    {
        public string Status = "waiting"; // waiting | success | expired | failed
        public string Message = "";
    }

    public class QuarkClient
    {
        public const string WEB_UA =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
        public const string PC_CLIENT_UA =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) quark-cloud-drive/3.12.1 Chrome/112.0.5615.165 Electron/24.1.3.8 Safari/537.36 Channel/pckk_other_ch";
        private const string PC_API = "https://drive-pc.quark.cn/1/clouddrive";
        private const string PAN_API = "https://pan.quark.cn";

        private readonly AppStore _store;
        private readonly HttpClient _http;
        private readonly HttpClient _freshHttp;
        private readonly HttpClient _noRedirectHttp;
        private readonly ThreadLocal<JavaScriptSerializer> _jsonTls = new ThreadLocal<JavaScriptSerializer>(delegate { return new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 }; });
        private JavaScriptSerializer _json { get { return _jsonTls.Value; } }
        private readonly Dictionary<string, Task<PlayStreamInfo>> _streamCache = new Dictionary<string, Task<PlayStreamInfo>>();
        private readonly Dictionary<string, Tuple<string, long>> _dlCache = new Dictionary<string, Tuple<string, long>>();
        private readonly object _cacheLock = new object();
        private readonly object _cookieLock = new object();
        private int _authGen;

        public string Cookie { get; private set; }

        public QuarkClient(AppStore store)
        {
            _store = store;

            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                UseCookies = false,
                AllowAutoRedirect = true,
                UseProxy = false
            };
            try { ServicePointManager.DefaultConnectionLimit = 64; } catch { }
            try { ServicePointManager.UseNagleAlgorithm = false; } catch { }
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };

            var freshHandler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                UseCookies = false,
                AllowAutoRedirect = true,
                UseProxy = false
            };
            _freshHttp = new HttpClient(freshHandler) { Timeout = TimeSpan.FromSeconds(20) };

            var noRedir = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                UseCookies = false,
                AllowAutoRedirect = false,
                UseProxy = false
            };
            _noRedirectHttp = new HttpClient(noRedir) { Timeout = TimeSpan.FromSeconds(20) };

            Cookie = _store.Config.Cookies ?? "";
        }

        public bool HasCookie()
        {
            return !string.IsNullOrEmpty(Cookie) && (Cookie.Contains("__puus=") || Cookie.Contains("__pus="));
        }

        public void SetCookie(string cookie, bool persist = true)
        {
            string clean = (cookie ?? "").Replace("\r", "").Replace("\n", "").Trim();
            lock (_cookieLock)
            {
                _authGen++;
                Cookie = clean;
            }
            lock (_cacheLock)
            {
                _streamCache.Clear();
                _dlCache.Clear();
            }
            if (persist)
            {
                _store.Config.Cookies = clean;
                _store.SaveConfig();
            }
        }

        public void ClearAuth()
        {
            SetCookie("", true);
            _store.Config.User = null;
            _store.Config.Member = null;
            _store.SaveConfig();
        }

        private static string UnescapeHtml(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("&amp;", "&").Replace("&lt;", "<").Replace("&gt;", ">")
                 .Replace("&quot;", "\"").Replace("&#39;", "'");
            return Regex.Replace(s, @"&#(\d+);", delegate(Match m)
            {
                int cp;
                if (int.TryParse(m.Groups[1].Value, out cp))
                {
                    try { return char.ConvertFromUtf32(cp); } catch { }
                }
                return m.Value;
            });
        }

        private static Dictionary<string, string> ParseCookieMap(string cookie)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(cookie)) return map;
            foreach (var part in cookie.Split(';'))
            {
                int idx = part.IndexOf('=');
                if (idx <= 0) continue;
                string k = part.Substring(0, idx).Trim();
                string v = part.Substring(idx + 1).Trim();
                if (k.Length > 0) map[k] = v;
            }
            return map;
        }

        private static string StringifyCookieMap(Dictionary<string, string> map)
        {
            var parts = new List<string>();
            foreach (var kv in map) parts.Add(kv.Key + "=" + kv.Value);
            return string.Join("; ", parts.ToArray());
        }

        private void CaptureSetCookies(HttpResponseMessage res, int reqAuthGen)
        {
            IEnumerable<string> vals;
            if (!res.Headers.TryGetValues("Set-Cookie", out vals)) return;
            string updatedCookie = null;
            lock (_cookieLock)
            {
                if (reqAuthGen != _authGen) return;
                var map = ParseCookieMap(Cookie);
                bool changed = false;
                foreach (var raw in vals)
                {
                    string first = raw.Split(';')[0];
                    int idx = first.IndexOf('=');
                    if (idx <= 0) continue;
                    string k = first.Substring(0, idx).Trim();
                    string v = first.Substring(idx + 1).Trim();
                    if (k.Length == 0 || v.Length == 0 || v == "deleted") continue;
                    string old;
                    if (!map.TryGetValue(k, out old) || old != v)
                    {
                        map[k] = v;
                        changed = true;
                    }
                }
                if (changed)
                {
                    Cookie = StringifyCookieMap(map);
                    updatedCookie = Cookie;
                }
            }
            if (updatedCookie != null)
            {
                _store.Config.Cookies = updatedCookie;
                try { _store.SaveConfig(); } catch { }
            }
        }

        private static bool HasActiveSystemProxyFor(string url)
        {
            try
            {
                var uri = new Uri(url);
                var proxy = WebRequest.GetSystemWebProxy();
                if (proxy == null || proxy.IsBypassed(uri)) return false;
                var pUri = proxy.GetProxy(uri);
                return pUri != null && !string.Equals(pUri.AbsoluteUri, uri.AbsoluteUri, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private async Task<Dictionary<string, object>> RequestJsonAsync(
            string url,
            HttpMethod method,
            Dictionary<string, string> query = null,
            object bodyObj = null,
            CancellationToken ct = default(CancellationToken),
            string userAgentOverride = null,
            int timeoutMs = 0,
            bool freshConnection = false,
            bool useSystemProxy = false)
        {
            var q = new Dictionary<string, string>
            {
                { "pr", "ucpro" },
                { "fr", "pc" },
                { "uc_param_str", "" }
            };
            if (query != null)
            {
                foreach (var kv in query) q[kv.Key] = kv.Value;
            }
            var qs = new List<string>();
            foreach (var kv in q) qs.Add(Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value ?? ""));
            string fullUrl = url + (url.Contains("?") ? "&" : "?") + string.Join("&", qs.ToArray());

            using (var req = new HttpRequestMessage(method, fullUrl))
            {
                req.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
                req.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9");
                req.Headers.TryAddWithoutValidation("Referer", "https://pan.quark.cn/");
                req.Headers.TryAddWithoutValidation("Origin", "https://pan.quark.cn");
                req.Headers.TryAddWithoutValidation("User-Agent", string.IsNullOrEmpty(userAgentOverride) ? WEB_UA : userAgentOverride);
                if (freshConnection) req.Headers.ConnectionClose = true;
                int reqAuthGen;
                string reqCookie;
                lock (_cookieLock)
                {
                    reqAuthGen = _authGen;
                    reqCookie = Cookie;
                }
                if (!string.IsNullOrEmpty(reqCookie))
                    req.Headers.TryAddWithoutValidation("Cookie", reqCookie);

                if (bodyObj != null)
                {
                    string jsonBody = _json.Serialize(bodyObj);
                    req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                }

                HttpResponseMessage res = null;
                CancellationTokenSource reqCts = null;
                HttpClient proxyClient = null;
                try
                {
                    try
                    {
                        CancellationToken sendToken = ct;
                        if (timeoutMs > 0)
                        {
                            reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            reqCts.CancelAfter(timeoutMs);
                            sendToken = reqCts.Token;
                        }
                        HttpClient client = freshConnection ? _freshHttp : _http;
                        if (useSystemProxy)
                        {
                            var ph = new HttpClientHandler
                            {
                                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                                UseCookies = false,
                                AllowAutoRedirect = true,
                                UseProxy = true,
                                Proxy = WebRequest.GetSystemWebProxy()
                            };
                            proxyClient = new HttpClient(ph) { Timeout = TimeSpan.FromSeconds(15) };
                            client = proxyClient;
                        }
                        res = await client.SendAsync(req, sendToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        if (ct.IsCancellationRequested) throw;
                        throw new TimeoutException("夸克接口请求超时，请检查网络连接");
                    }
                    catch (Exception ex)
                    {
                        throw new Exception("网络请求失败：" + ex.Message, ex);
                    }
                    finally
                    {
                        if (reqCts != null) { try { reqCts.Dispose(); } catch { } }
                    }

                    using (res)
                    {
                        CaptureSetCookies(res, reqAuthGen);
                        string text = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if ((int)res.StatusCode == 401)
                        {
                            throw new QuarkAuthException("登录已失效，请重新扫码登录");
                        }
                        Dictionary<string, object> json = null;
                        try
                        {
                            if (!string.IsNullOrWhiteSpace(text))
                                json = _json.DeserializeObject(text) as Dictionary<string, object>;
                        }
                        catch
                        {
                            throw new Exception("夸克接口返回异常（HTTP " + (int)res.StatusCode + "）");
                        }
                        if (json == null) json = new Dictionary<string, object>();

                        int code = JsonHelper.Int(json, "code", 0);
                        if ((int)res.StatusCode == 401 || code == 31001 || code == 20002 || code == 31023)
                        {
                            throw new QuarkAuthException(UnescapeHtml(JsonHelper.Str(json, "message", JsonHelper.Str(json, "msg", "登录已失效，请重新扫码登录"))));
                        }

                        bool hasCode = json.ContainsKey("code") && json["code"] != null && json["code"].ToString() != "";
                        bool successFalse = json.ContainsKey("success") && json["success"] is bool && !(bool)json["success"];
                        if ((int)res.StatusCode >= 400 || successFalse || (hasCode && code != 0))
                        {
                            string msg = UnescapeHtml(JsonHelper.Str(json, "message", JsonHelper.Str(json, "msg", "接口错误 " + code)));
                            throw new Exception(msg);
                        }
                        return json;
                    }
                }
                finally
                {
                    if (proxyClient != null) { try { proxyClient.Dispose(); } catch { } }
                }
            }
        }

        public async Task<QuarkUser> GetAccountInfoAsync(CancellationToken ct = default(CancellationToken))
        {
            var json = await RequestJsonAsync(PAN_API + "/account/info", HttpMethod.Get,
                new Dictionary<string, string> { { "fr", "pc" }, { "platform", "pc" } }, null, ct).ConfigureAwait(false);
            var data = JsonHelper.Dict(json, "data");
            if (data == null || data.Count == 0)
                throw new QuarkAuthException("登录状态无效，请重新扫码登录");

            string avatar = JsonHelper.Str(data, "avatar",
                JsonHelper.Str(data, "avatar_url",
                JsonHelper.Str(data, "avatarUri",
                JsonHelper.Str(data, "head_image"))));
            return new QuarkUser
            {
                Nickname = JsonHelper.Str(data, "nickname", JsonHelper.Str(data, "nick_name", "夸克用户")),
                Avatar = avatar,
                Mobile = JsonHelper.Str(data, "mobile", JsonHelper.Str(data, "phone")),
                MemberType = JsonHelper.Str(data, "member_type")
            };
        }

        public async Task<QuarkMember> GetMemberInfoAsync(CancellationToken ct = default(CancellationToken))
        {
            try
            {
                var json = await RequestJsonAsync(PAN_API + "/1/clouddrive/member", HttpMethod.Get, null, null, ct).ConfigureAwait(false);
                var data = JsonHelper.Dict(json, "data");
                if (data == null) return null;
                return new QuarkMember
                {
                    MemberType = JsonHelper.Str(data, "member_type"),
                    TotalCapacity = JsonHelper.Long(data, "total_capacity"),
                    UseCapacity = JsonHelper.Long(data, "use_capacity")
                };
            }
            catch
            {
                return null;
            }
        }

        public async Task<Tuple<QuarkUser, QuarkMember>> ValidateAndSaveAsync(CancellationToken ct = default(CancellationToken))
        {
            var user = await GetAccountInfoAsync(ct).ConfigureAwait(false);
            var member = await GetMemberInfoAsync(ct).ConfigureAwait(false);
            _store.Config.User = user;
            _store.Config.Member = member;
            _store.Config.Cookies = Cookie;
            _store.SaveConfig();
            return Tuple.Create(user, member);
        }

        public async Task<List<QuarkFileEntry>> ListDirAsync(string fid, CancellationToken ct = default(CancellationToken))
        {
            var outList = new List<QuarkFileEntry>();
            int page = 1;
            const int size = 100;
            while (page <= 200)
            {
                ct.ThrowIfCancellationRequested();
                var q = new Dictionary<string, string>
                {
                    { "pdir_fid", string.IsNullOrEmpty(fid) ? "0" : fid },
                    { "_page", page.ToString() },
                    { "_size", size.ToString() },
                    { "_fetch_total", "1" },
                    { "_fetch_sub_dirs", "1" },
                    { "_sort", "file_type:asc,file_name:asc" },
                    { "fetch_all_file", "1" },
                    { "fetch_risk_file_name", "1" }
                };
                Dictionary<string, object> json = null;
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    bool retry = false;
                    try
                    {
                        json = await RequestJsonAsync(PC_API + "/file/sort", HttpMethod.Get, q, null, ct, null, 15000, attempt > 0).ConfigureAwait(false);
                        break;
                    }
                    catch (QuarkAuthException) { throw; }
                    catch (OperationCanceledException) { throw; }
                    catch
                    {
                        if (attempt >= 2) throw;
                        retry = true;
                    }
                    if (retry) await Task.Delay(250 * (attempt + 1), ct).ConfigureAwait(false);
                }
                var data = JsonHelper.Dict(json, "data");
                var meta = JsonHelper.Dict(json, "metadata");
                var list = JsonHelper.List(data, "list");
                int total = (meta != null && meta.ContainsKey("_total") && meta["_total"] != null)
                    ? JsonHelper.Int(meta, "_total", int.MaxValue)
                    : int.MaxValue;

                foreach (var obj in list)
                {
                    var f = obj as Dictionary<string, object>;
                    if (f == null) continue;
                    bool isFile = JsonHelper.Bool(f, "file", false);
                    int incItems = (f.ContainsKey("include_items") && f["include_items"] != null)
                        ? JsonHelper.Int(f, "include_items", -1)
                        : -1;
                    bool? hasSub = null;
                    if (!isFile && f.ContainsKey("has_sub_dirs") && f["has_sub_dirs"] != null)
                        hasSub = JsonHelper.Bool(f, "has_sub_dirs", true);
                    outList.Add(new QuarkFileEntry
                    {
                        Fid = JsonHelper.Str(f, "fid"),
                        ContentHash = SourceChoice.Hash(JsonHelper.Str(f,"sha1"),JsonHelper.Str(f,"md5")),
                        Name = UnescapeHtml(JsonHelper.Str(f, "file_name")),
                        Size = JsonHelper.Long(f, "size"),
                        IsDir = !isFile,
                        Category = JsonHelper.Int(f, "category"),
                        UpdatedAt = JsonHelper.Long(f, "updated_at", JsonHelper.Long(f, "l_updated_at")),
                        IncludeItems = incItems,
                        HasSubDirs = hasSub
                    });
                }
                if (outList.Count >= total || list.Count < size) break;
                page++;
            }
            return outList;
        }

        public Task<PlayStreamInfo> GetTranscodeStreamAsync(
            string fid,
            string prefer = "auto",
            bool forceRefresh = false,
            CancellationToken ct = default(CancellationToken))
        {
            string key = fid + ":" + (prefer ?? "auto") + ":" + (_store.Config.PreferOriginalStream ? "raw" : "hls");
            lock (_cacheLock)
            {
                Task<PlayStreamInfo> pending;
                if (!forceRefresh && !ct.CanBeCanceled && _streamCache.TryGetValue(key, out pending))
                {
                    if (!pending.IsCompleted) return pending;
                    if (pending.Status == TaskStatus.RanToCompletion && pending.Result != null
                        && pending.Result.ExpiresAt > JsonHelper.NowMs() + 60000)
                        return pending;
                }
                // Detail prewarm and Play share one operation. Private cancellation stays private.
                var task = ResolveStreamAsync(fid, prefer, forceRefresh, ct);
                if (!ct.CanBeCanceled) _streamCache[key] = task;
                return task;
            }
        }

        private async Task<PlayStreamInfo> ResolveStreamAsync(string fid, string prefer, bool forceRefresh, CancellationToken ct)
        {
            var body = new Dictionary<string, object>
            {
                { "fid", fid },
                { "resolutions", "low,normal,high,super,2k,4k" },
                { "supports", "fmp4,m3u8" }
            };
            var videos = new List<VideoVariant>();
            Dictionary<string, object> data = null;
            QuarkAuthException authErr = null;
            string rawErr = null;
            string playErr = null;

            var rawTask = Task.Run(async delegate
            {
                try
                {
                    return await GetDownloadUrlAsync(fid, forceRefresh, ct).ConfigureAwait(false);
                }
                catch (QuarkAuthException ex) { authErr = ex; return ""; }
                catch (OperationCanceledException)
                {
                    if (ct.IsCancellationRequested) throw;
                    rawErr = "获取夸克原画直链超时，请检查网络连接";
                    _store.Log("Quark raw direct URL timeout");
                    return "";
                }
                catch (Exception ex)
                {
                    rawErr = ex.Message;
                    _store.Log("Quark raw direct URL unavailable: " + ex.Message);
                    return "";
                }
            }, ct);

            bool wantsRawFirst = string.Equals(prefer, "raw", StringComparison.OrdinalIgnoreCase)
                || ((string.IsNullOrEmpty(prefer) || prefer == "auto") && _store.Config.PreferOriginalStream);

            var playTask = Task.Run(async delegate
            {
                try
                {
                    if (wantsRawFirst) await Task.WhenAny(rawTask, Task.Delay(400, ct)).ConfigureAwait(false);
                    bool retryFresh = false;
                    try
                    {
                        return await RequestJsonAsync(PC_API + "/file/v2/play", HttpMethod.Post, null, body, ct, null, 10000, false).ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        if (rawTask.IsCompleted && !string.IsNullOrEmpty(rawTask.Result)) return null;
                        retryFresh = true;
                    }
                    if (retryFresh)
                        return await RequestJsonAsync(PC_API + "/file/v2/play", HttpMethod.Post, null, body, ct, null, 9000, true).ConfigureAwait(false);
                    return null;
                }
                catch (QuarkAuthException ex) { authErr = ex; return null; }
                catch (OperationCanceledException)
                {
                    if (ct.IsCancellationRequested) throw;
                    playErr = "获取夸克视频流超时，请检查网络连接";
                    _store.Log("Quark /file/v2/play warn (will try raw direct URL): 请求超时");
                    return null;
                }
                catch (Exception ex)
                {
                    playErr = ex.Message;
                    _store.Log("Quark /file/v2/play warn (will try raw direct URL): " + ex.Message);
                    return null;
                }
            }, ct);

            string rawUrl = "";
            Dictionary<string, object> playJson = null;
            Task<List<VideoVariant>> remaining = null;
            if (wantsRawFirst)
            {
                rawUrl = await rawTask.ConfigureAwait(false);
                if (!string.IsNullOrEmpty(rawUrl) && !playTask.IsCompleted)
                    remaining = LateVariantsAsync(playTask, null);
                else playJson = await playTask.ConfigureAwait(false);
            }
            else playJson = await playTask.ConfigureAwait(false);
            if (playJson != null)
            {
                data = JsonHelper.Dict(playJson, "data");
                videos = ParseVariants(data);
            }
            if (!wantsRawFirst)
            {
                bool canStart = videos.Count > 0 && (string.IsNullOrEmpty(prefer) || prefer == "auto"
                    || videos.Exists(v => string.Equals(v.Resolution, prefer, StringComparison.OrdinalIgnoreCase)));
                if (canStart && !rawTask.IsCompleted) remaining = LateVariantsAsync(null, rawTask);
                else rawUrl = await rawTask.ConfigureAwait(false);
            }
            if (!string.IsNullOrEmpty(rawUrl)) videos.Add(RawVariant(rawUrl));

            if (videos.Count == 0)
            {
                if (authErr != null) throw authErr;
                if (!string.IsNullOrEmpty(rawErr)) throw new Exception(rawErr);
                if (!string.IsNullOrEmpty(playErr)) throw new Exception(playErr);
                return null;
            }

            var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                { "raw", 7 }, { "4k", 6 }, { "2k", 5 }, { "super", 4 }, { "high", 3 }, { "normal", 2 }, { "low", 1 }
            };
            videos.Sort(delegate(VideoVariant a, VideoVariant b)
            {
                int ra, rb;
                rank.TryGetValue(a.Resolution ?? "", out ra);
                rank.TryGetValue(b.Resolution ?? "", out rb);
                return rb.CompareTo(ra);
            });

            bool isSuperVip = _store.Config.Member != null
                && string.Equals(_store.Config.Member.MemberType, "SUPER_VIP", StringComparison.OrdinalIgnoreCase);

            VideoVariant picked = null;
            if (string.IsNullOrEmpty(prefer) || prefer == "auto")
            {
                if (_store.Config.PreferOriginalStream)
                {
                    picked = videos.Find(delegate(VideoVariant x) { return x.Resolution == "raw"; });
                }
                if (picked == null)
                {
                    picked = videos.Find(delegate(VideoVariant x) { return x.Resolution == "4k"; })
                          ?? videos.Find(delegate(VideoVariant x) { return x.Resolution == "2k"; })
                          ?? videos.Find(delegate(VideoVariant x) { return x.Resolution == "super"; })
                          ?? videos.Find(delegate(VideoVariant x) { return x.Resolution != "raw"; })
                          ?? videos[0];
                }
            }
            else
            {
                picked = videos.Find(delegate(VideoVariant x) { return string.Equals(x.Resolution, prefer, StringComparison.OrdinalIgnoreCase); });
                if (picked == null)
                {
                    if (isSuperVip || _store.Config.PreferOriginalStream)
                    {
                        picked = videos.Find(delegate(VideoVariant x) { return x.Resolution == "raw"; }) ?? videos[0];
                    }
                    else
                    {
                        picked = videos.Find(delegate(VideoVariant x) { return x.Resolution == "4k"; })
                              ?? videos.Find(delegate(VideoVariant x) { return x.Resolution == "2k"; })
                              ?? videos.Find(delegate(VideoVariant x) { return x.Resolution == "super"; })
                              ?? videos.Find(delegate(VideoVariant x) { return x.Resolution != "raw"; })
                              ?? videos[0];
                    }
                }
            }

            var result = new PlayStreamInfo
            {
                Fid = fid,
                Selected = picked,
                All = videos,
                DefaultResolution = data != null ? JsonHelper.Str(data, "default_resolution") : "",
                ExpiresAt = JsonHelper.NowMs() + 7 * 60 * 1000
            };

            if (remaining != null) result.PendingVariants = MergeVariantsAsync(result, remaining);
            return result;
        }

        private static VideoVariant RawVariant(string rawUrl)
        {
            return new VideoVariant
                {
                    Resolution = "raw",
                    Url = rawUrl,
                    Format = "direct",
                    UserAgent = PC_CLIENT_UA,
                    Referer = "https://pan.quark.cn/"
                };
        }

        private static List<VideoVariant> ParseVariants(Dictionary<string, object> data)
        {
            var videos = new List<VideoVariant>();
            var vlist = JsonHelper.List(data, "video_list");
            foreach (var obj in vlist)
            {
                var v = obj as Dictionary<string, object>;
                if (v == null) continue;
                var vi = JsonHelper.Dict(v, "video_info");
                if (vi == null) continue;
                string u = JsonHelper.Str(vi, "url");
                if (string.IsNullOrEmpty(u)) continue;
                var audio = JsonHelper.Dict(vi, "audio");
                videos.Add(new VideoVariant
                {
                    Resolution = JsonHelper.Str(v, "resolution", JsonHelper.Str(vi, "resolution")),
                    Url = u,
                    Width = JsonHelper.Int(vi, "width"),
                    Height = JsonHelper.Int(vi, "height"),
                    Duration = JsonHelper.Double(vi, "duration"),
                    Size = JsonHelper.Long(vi, "size"),
                    Format = JsonHelper.Str(vi, "format"),
                    Codec = JsonHelper.Str(vi, "codec"),
                    AudioCodec = JsonHelper.Str(audio, "codec"),
                    Bitrate = JsonHelper.Long(vi, "bitrate")
                });
            }
            return videos;
        }

        private static async Task<List<VideoVariant>> LateVariantsAsync(
            Task<Dictionary<string, object>> play, Task<string> raw)
        {
            if (play != null)
            {
                var json = await play.ConfigureAwait(false);
                if (json != null) return ParseVariants(JsonHelper.Dict(json, "data"));
            }
            if (raw != null)
            {
                string url = await raw.ConfigureAwait(false);
                if (!string.IsNullOrEmpty(url)) return new List<VideoVariant> { RawVariant(url) };
            }
            return new List<VideoVariant>();
        }

        private static async Task MergeVariantsAsync(PlayStreamInfo stream, Task<List<VideoVariant>> pending)
        {
            try
            {
                var extra = await pending.ConfigureAwait(false);
                if (extra.Count == 0) return;
                var all = new List<VideoVariant>(stream.All);
                all.AddRange(extra);
                var order = new List<string> { "low", "normal", "high", "super", "2k", "4k", "raw" };
                all.Sort((a,b) => order.IndexOf((b.Resolution ?? "").ToLowerInvariant()).CompareTo(order.IndexOf((a.Resolution ?? "").ToLowerInvariant())));
                stream.All = all; // publish a new snapshot, never mutate a list in use by WPF
            }
            catch { /* playback already has a usable variant */ }
        }

        public async Task<string> GetDownloadUrlAsync(string fid, bool force = false, CancellationToken ct = default(CancellationToken))
        {
            int generation = Volatile.Read(ref _authGen);
            lock (_cacheLock)
            {
                Tuple<string, long> cached;
                if (!force && _dlCache.TryGetValue(fid, out cached) && cached.Item2 > JsonHelper.NowMs())
                    return cached.Item1;
            }
            var body = new Dictionary<string, object> { { "fids", new[] { fid } } };
            // Quark rejects /file/download for large movies with code 23018 ("download file size limit") unless PC Client UA is used!
            // Attempt 0: fast pooled direct socket (6s). Attempt 1: fresh TCP connection (9s) to escape half-open sockets after proxy/TUN/Wi-Fi switch.
            // Attempt 2 (only if direct failed & system proxy is active): live system proxy fallback for corporate networks.
            Dictionary<string, object> json = null;
            Exception lastErr = null;
            int maxAttempts = HasActiveSystemProxyFor(PC_API + "/file/download") ? 3 : 2;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                bool retryable = false;
                int timeoutMs = attempt == 0 ? 6000 : (attempt == 1 ? 9000 : 8000);
                bool fresh = attempt >= 1;
                bool useProxy = attempt == 2;
                try
                {
                    json = await RequestJsonAsync(PC_API + "/file/download", HttpMethod.Post, null, body, ct, PC_CLIENT_UA, timeoutMs, fresh, useProxy).ConfigureAwait(false);
                    lastErr = null;
                    break;
                }
                catch (QuarkAuthException) { throw; }
                catch (OperationCanceledException)
                {
                    if (ct.IsCancellationRequested) throw;
                    lastErr = new TimeoutException("获取夸克原画直链超时，请检查网络连接或稍后重试");
                    retryable = (attempt + 1 < maxAttempts);
                }
                catch (TimeoutException)
                {
                    lastErr = new TimeoutException("获取夸克原画直链超时，请检查网络连接或稍后重试");
                    retryable = (attempt + 1 < maxAttempts);
                }
                catch (Exception ex)
                {
                    lastErr = ex;
                    retryable = (attempt + 1 < maxAttempts);
                }
                if (!retryable) break;
                try { await Task.Delay(150, ct).ConfigureAwait(false); } catch { break; }
            }
            if (json == null) throw lastErr ?? new Exception("无法获取文件下载地址");
            var list = JsonHelper.List(json, "data");
            string url = list.Count > 0 ? JsonHelper.Str(list[0] as Dictionary<string, object>, "download_url") : "";
            if (string.IsNullOrEmpty(url)) throw new Exception("无法获取文件下载地址");
            lock (_cacheLock)
            {
                if (generation == Volatile.Read(ref _authGen)) _dlCache[fid] = Tuple.Create(url, JsonHelper.NowMs() + 10 * 60 * 1000);
            }
            return url;
        }

        public async Task<string> DownloadSubtitleToLocalAsync(SubtitleTrack sub, CancellationToken ct = default(CancellationToken))
        {
            if (sub == null || string.IsNullOrEmpty(sub.Fid)) return null;
            string cached = _store.GetCachedSubtitlePath(sub.Fid, sub.Name);
            if (!string.IsNullOrEmpty(cached))
            {
                sub.LocalPath = cached;
                return cached;
            }
            for (int attempt = 0; attempt < 2; attempt++)
            {
                string url = await GetDownloadUrlAsync(sub.Fid, attempt > 0, ct).ConfigureAwait(false);
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", PC_CLIENT_UA);
                    req.Headers.TryAddWithoutValidation("Referer", "https://pan.quark.cn/");
                    req.Headers.TryAddWithoutValidation("Cookie", Cookie);
                    using (var res = await _http.SendAsync(req, ct).ConfigureAwait(false))
                    {
                        if ((res.StatusCode == HttpStatusCode.Unauthorized || res.StatusCode == HttpStatusCode.Forbidden) && attempt == 0)
                            continue;
                        if (!res.IsSuccessStatusCode)
                            throw new Exception("字幕下载失败（HTTP " + (int)res.StatusCode + "）");
                        byte[] bytes = await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        string saved = _store.SaveSubtitleUtf8(sub.Fid, sub.Name, bytes);
                        sub.LocalPath = saved;
                        return saved;
                    }
                }
            }
            return null;
        }

        /* ==================== QR Code Login ==================== */

        public async Task<QrSessionInfo> StartQrLoginAsync(CancellationToken ct = default(CancellationToken))
        {
            string reqId = Guid.NewGuid().ToString();
            string url = "https://uop.quark.cn/cas/ajax/getTokenForQrcodeLogin?client_id=532&v=1.2&request_id=" + Uri.EscapeDataString(reqId);
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                req.Headers.TryAddWithoutValidation("User-Agent", WEB_UA);
                req.Headers.TryAddWithoutValidation("Referer", "https://pan.quark.cn/");
                req.Headers.TryAddWithoutValidation("Origin", "https://pan.quark.cn");
                using (var res = await _http.SendAsync(req, ct).ConfigureAwait(false))
                {
                    string txt = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var json = _json.DeserializeObject(txt) as Dictionary<string, object>;
                    int status = JsonHelper.Int(json, "status");
                    if (status != 2000000)
                        throw new Exception(JsonHelper.Str(json, "message", "获取二维码失败"));
                    var data = JsonHelper.Dict(json, "data");
                    var members = JsonHelper.Dict(data, "members");
                    string token = JsonHelper.Str(members, "token");
                    if (string.IsNullOrEmpty(token)) throw new Exception("响应中缺少二维码 token");
                    string qrUrl = "https://su.quark.cn/4_eMHBJ?token=" + Uri.EscapeDataString(token) +
                        "&client_id=532&ssb=weblogin&uc_param_str=&uc_biz_str=" +
                        Uri.EscapeDataString("S:custom|OPT:SAREA@0|OPT:IMMERSIVE@1|OPT:BACK_BTN_STYLE@0");
                    return new QrSessionInfo
                    {
                        Token = token,
                        QrUrl = qrUrl,
                        ExpiresAt = JsonHelper.NowMs() + 5 * 60 * 1000
                    };
                }
            }
        }

        public async Task<QrPollResult> PollQrLoginAsync(string token, CancellationToken ct = default(CancellationToken))
        {
            string reqId = Guid.NewGuid().ToString();
            string url = "https://uop.quark.cn/cas/ajax/getServiceTicketByQrcodeToken?client_id=532&v=1.2&token=" +
                Uri.EscapeDataString(token) + "&request_id=" + Uri.EscapeDataString(reqId);
            Dictionary<string, object> json;
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", WEB_UA);
                    req.Headers.TryAddWithoutValidation("Referer", "https://pan.quark.cn/");
                    using (var res = await _http.SendAsync(req, ct).ConfigureAwait(false))
                    {
                        string txt = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                        json = _json.DeserializeObject(txt) as Dictionary<string, object>;
                    }
                }
            }
            catch
            {
                return new QrPollResult { Status = "waiting", Message = "等待扫码…" };
            }

            int status = JsonHelper.Int(json, "status");
            var members = JsonHelper.Dict(JsonHelper.Dict(json, "data"), "members");
            string ticket = JsonHelper.Str(members, "service_ticket");

            if (status == 2000000 && !string.IsNullOrEmpty(ticket))
            {
                string prevCookie = Cookie;
                try
                {
                    string cookie = await ExchangeTicketAsync(ticket, ct).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(cookie) || (!cookie.Contains("__puus=") && !cookie.Contains("__pus=")))
                    {
                        return new QrPollResult { Status = "failed", Message = "获取登录凭据失败，请重试或使用 Cookie 登录" };
                    }
                    SetCookie(cookie, false);
                    await ValidateAndSaveAsync(ct).ConfigureAwait(false);
                    SetCookie(Cookie, true);
                    return new QrPollResult { Status = "success", Message = "登录成功" };
                }
                catch (OperationCanceledException) { SetCookie(prevCookie, false); throw; }
                catch (Exception ex)
                {
                    SetCookie(prevCookie, false);
                    return new QrPollResult { Status = "failed", Message = "校验失败：" + ex.Message };
                }
            }

            if (status == 50004001)
                return new QrPollResult { Status = "waiting", Message = "等待扫码确认…" };
            if (status == 50004002 || status == 50004003 || status == 50004004)
                return new QrPollResult { Status = "expired", Message = "二维码已失效，请刷新" };

            return new QrPollResult { Status = "waiting", Message = JsonHelper.Str(json, "message", "等待扫码…") };
        }

        private async Task<string> ExchangeTicketAsync(string ticket, CancellationToken ct)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            string url = "https://pan.quark.cn/account/info?st=" + Uri.EscapeDataString(ticket) + "&lw=scan";

            for (int i = 0; i < 6; i++)
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", WEB_UA);
                    req.Headers.TryAddWithoutValidation("Referer", "https://pan.quark.cn/");
                    string c = StringifyCookieMap(map);
                    if (c.Length > 0) req.Headers.TryAddWithoutValidation("Cookie", c);

                    using (var res = await _noRedirectHttp.SendAsync(req, ct).ConfigureAwait(false))
                    {
                        IEnumerable<string> sc;
                        if (res.Headers.TryGetValues("Set-Cookie", out sc))
                        {
                            foreach (var raw in sc)
                            {
                                string first = raw.Split(';')[0];
                                int idx = first.IndexOf('=');
                                if (idx <= 0) continue;
                                string k = first.Substring(0, idx).Trim();
                                string v = first.Substring(idx + 1).Trim();
                                if (k.Length > 0 && v.Length > 0 && v != "deleted") map[k] = v;
                            }
                        }
                        int code = (int)res.StatusCode;
                        if (code >= 300 && code < 400 && res.Headers.Location != null)
                        {
                            url = new Uri(new Uri(url), res.Headers.Location).ToString();
                            continue;
                        }
                        break;
                    }
                }
            }

            string result = StringifyCookieMap(map);
            if (!result.Contains("__puus=") && !result.Contains("__pus="))
            {
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, "https://pan.quark.cn/"))
                    {
                        req.Headers.TryAddWithoutValidation("User-Agent", WEB_UA);
                        if (result.Length > 0) req.Headers.TryAddWithoutValidation("Cookie", result);
                        using (var res = await _http.SendAsync(req, ct).ConfigureAwait(false))
                        {
                            IEnumerable<string> sc;
                            if (res.Headers.TryGetValues("Set-Cookie", out sc))
                            {
                                foreach (var raw in sc)
                                {
                                    string first = raw.Split(';')[0];
                                    int idx = first.IndexOf('=');
                                    if (idx <= 0) continue;
                                    string k = first.Substring(0, idx).Trim();
                                    string v = first.Substring(idx + 1).Trim();
                                    if (k.Length > 0 && v.Length > 0 && v != "deleted") map[k] = v;
                                }
                            }
                        }
                    }
                    result = StringifyCookieMap(map);
                }
                catch { }
            }
            return result;
        }
    }
}
