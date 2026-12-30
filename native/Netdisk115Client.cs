using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Rialto
{
    public class Netdisk115AuthException : Exception
    {
        public Netdisk115AuthException(string msg) : base(msg) { }
    }

    public class Qr115SessionInfo
    {
        public string Uid = "";
        public string Sign = "";
        public long Time;
        public string QrUrl = "";
        public long ExpiresAt;
    }

    /// <summary>
    /// Standard 115 M115 payload cipher (1024-bit RSA PKCS#1 v1.5 + custom XOR transform)
    /// matching open-source 115driver specification for proapi.115.com/app/chrome/downurl.
    /// </summary>
    public static class M115Crypto
    {
        private static readonly byte[] XorKeySeed = new byte[]
        {
            0xf0, 0xe5, 0x69, 0xae, 0xbf, 0xdc, 0xbf, 0x8a,
            0x1a, 0x45, 0xe8, 0xbe, 0x7d, 0xa6, 0x73, 0xb8,
            0xde, 0x8f, 0xe7, 0xc4, 0x45, 0xda, 0x86, 0xc4,
            0x9b, 0x64, 0x8b, 0x14, 0x6a, 0xb4, 0xf1, 0xaa,
            0x38, 0x01, 0x35, 0x9e, 0x26, 0x69, 0x2c, 0x86,
            0x00, 0x6b, 0x4f, 0xa5, 0x36, 0x34, 0x62, 0xa6,
            0x2a, 0x96, 0x68, 0x18, 0xf2, 0x4a, 0xfd, 0xbd,
            0x6b, 0x97, 0x8f, 0x4d, 0x8f, 0x89, 0x13, 0xb7,
            0x6c, 0x8e, 0x93, 0xed, 0x0e, 0x0d, 0x48, 0x3e,
            0xd7, 0x2f, 0x88, 0xd8, 0xfe, 0xfe, 0x7e, 0x86,
            0x50, 0x95, 0x4f, 0xd1, 0xeb, 0x83, 0x26, 0x34,
            0xdb, 0x66, 0x7b, 0x9c, 0x7e, 0x9d, 0x7a, 0x81,
            0x32, 0xea, 0xb6, 0x33, 0xde, 0x3a, 0xa9, 0x59,
            0x34, 0x66, 0x3b, 0xaa, 0xba, 0x81, 0x60, 0x48,
            0xb9, 0xd5, 0x81, 0x9c, 0xf8, 0x6c, 0x84, 0x77,
            0xff, 0x54, 0x78, 0x26, 0x5f, 0xbe, 0xe8, 0x1e,
            0x36, 0x9f, 0x34, 0x80, 0x5c, 0x45, 0x2c, 0x9b,
            0x76, 0xd5, 0x1b, 0x8f, 0xcc, 0xc3, 0xb8, 0xf5
        };

        private static readonly byte[] XorClientKey = new byte[]
        {
            0x78, 0x06, 0xad, 0x4c, 0x33, 0x86, 0x5d, 0x18,
            0x4c, 0x01, 0x3f, 0x46
        };

        private const string ModHex =
            "8686980c0f5a24c4b9d43020cd2c22703ff3f450756529058b1cf88f09b86021" +
            "36477198a6e2683149659bd122c33592fdb5ad47944ad1ea4d36c6b172aad633" +
            "8c3bb6ac6227502d010993ac967d1aef00f0c8e038de2e4d3bc2ec368af2e9f1" +
            "0a6f1eda4f7262f136420c07c331b871bf139f74f3010e3c4fe57df3afb71683";

        private static readonly BigInteger RsaN = FromBigEndianHex(ModHex);
        private static readonly BigInteger RsaE = new BigInteger(0x10001);
        private const int KeyLength = 128;

        private static BigInteger FromBigEndianHex(string hex)
        {
            int n = hex.Length / 2;
            byte[] be = new byte[n];
            for (int i = 0; i < n; i++)
                be[i] = byte.Parse(hex.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return FromBigEndianBytes(be);
        }

        private static BigInteger FromBigEndianBytes(byte[] be)
        {
            byte[] le = new byte[be.Length + 1];
            for (int i = 0; i < be.Length; i++)
                le[i] = be[be.Length - 1 - i];
            le[be.Length] = 0; // force positive unsigned
            return new BigInteger(le);
        }

        private static byte[] ToBigEndianBytes(BigInteger val)
        {
            byte[] le = val.ToByteArray();
            int len = le.Length;
            while (len > 1 && le[len - 1] == 0) len--;
            byte[] be = new byte[len];
            for (int i = 0; i < len; i++)
                be[i] = le[len - 1 - i];
            return be;
        }

        public static byte[] GenerateKey()
        {
            var key = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(key);
            return key;
        }

        private static byte[] XorDeriveKey(byte[] seed, int size)
        {
            var key = new byte[size];
            for (int i = 0; i < size; i++)
            {
                key[i] = (byte)((seed[i] + XorKeySeed[size * i]) & 0xff);
                key[i] ^= XorKeySeed[size * (size - i - 1)];
            }
            return key;
        }

        private static void XorTransform(byte[] data, int offset, int length, byte[] key)
        {
            int keySize = key.Length;
            int mod = length % 4;
            if (mod > 0)
            {
                for (int i = 0; i < mod; i++)
                    data[offset + i] ^= key[i % keySize];
            }
            for (int i = mod; i < length; i++)
                data[offset + i] ^= key[(i - mod) % keySize];
        }

        private static void ReverseRange(byte[] data, int offset, int length)
        {
            int i = offset, j = offset + length - 1;
            while (i < j)
            {
                byte t = data[i];
                data[i] = data[j];
                data[j] = t;
                i++;
                j--;
            }
        }

        private static byte[] RsaEncrypt(byte[] input)
        {
            var outList = new List<byte>();
            using (var rng = RandomNumberGenerator.Create())
            {
                int pos = 0;
                while (pos < input.Length)
                {
                    int sliceSize = Math.Min(KeyLength - 11, input.Length - pos);
                    int padSize = KeyLength - sliceSize - 3;
                    byte[] padData = new byte[padSize];
                    rng.GetBytes(padData);

                    byte[] block = new byte[KeyLength];
                    block[0] = 0;
                    block[1] = 2;
                    for (int i = 0; i < padSize; i++)
                        block[2 + i] = (byte)((padData[i] % 0xff) + 0x01);
                    block[padSize + 2] = 0;
                    Buffer.BlockCopy(input, pos, block, padSize + 3, sliceSize);

                    BigInteger msg = FromBigEndianBytes(block);
                    byte[] enc = ToBigEndianBytes(BigInteger.ModPow(msg, RsaE, RsaN));
                    if (enc.Length < KeyLength)
                    {
                        for (int z = 0; z < KeyLength - enc.Length; z++) outList.Add(0);
                    }
                    outList.AddRange(enc);
                    pos += sliceSize;
                }
            }
            return outList.ToArray();
        }

        private static byte[] RsaDecrypt(byte[] input)
        {
            var outList = new List<byte>();
            int pos = 0;
            while (pos < input.Length)
            {
                int sliceSize = Math.Min(KeyLength, input.Length - pos);
                byte[] chunk = new byte[sliceSize];
                Buffer.BlockCopy(input, pos, chunk, 0, sliceSize);
                BigInteger msg = FromBigEndianBytes(chunk);
                byte[] dec = ToBigEndianBytes(BigInteger.ModPow(msg, RsaE, RsaN));
                for (int i = 1; i < dec.Length; i++)
                {
                    if (dec[i] == 0)
                    {
                        for (int j = i + 1; j < dec.Length; j++) outList.Add(dec[j]);
                        break;
                    }
                }
                pos += sliceSize;
            }
            return outList.ToArray();
        }

        public static string Encode(byte[] input, byte[] key)
        {
            byte[] buf = new byte[16 + input.Length];
            Buffer.BlockCopy(key, 0, buf, 0, 16);
            Buffer.BlockCopy(input, 0, buf, 16, input.Length);
            XorTransform(buf, 16, input.Length, XorDeriveKey(key, 4));
            ReverseRange(buf, 16, input.Length);
            XorTransform(buf, 16, input.Length, XorClientKey);
            return Convert.ToBase64String(RsaEncrypt(buf));
        }

        public static byte[] Decode(string b64Input, byte[] key)
        {
            byte[] raw = Convert.FromBase64String(b64Input);
            byte[] dec = RsaDecrypt(raw);
            if (dec.Length <= 16) throw new Exception("115 解密响应长度无效");
            byte[] seed = new byte[16];
            Buffer.BlockCopy(dec, 0, seed, 0, 16);
            byte[] output = new byte[dec.Length - 16];
            Buffer.BlockCopy(dec, 16, output, 0, output.Length);
            XorTransform(output, 0, output.Length, XorDeriveKey(seed, 12));
            ReverseRange(output, 0, output.Length);
            XorTransform(output, 0, output.Length, XorDeriveKey(key, 4));
            return output;
        }
    }

    /// <summary>
    /// Native 115 Cloud Drive client: QR login, Cookie auth, directory scan,
    /// M115 encrypted original direct links + cloud M3U8 multi-resolution streaming.
    /// </summary>
    public class Netdisk115Client
    {
        public const string UA_115_BROWSER = "Mozilla/5.0 115Browser/27.0.5.7";
        public const string REFERER_115 = "https://115.com/";
        public const string ORIGIN_115 = "https://115.com";

        private readonly AppStore _store;
        private readonly HttpClient _http;
        private static readonly ThreadLocal<JavaScriptSerializer> _json =
            new ThreadLocal<JavaScriptSerializer>(() => new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 });
        private readonly object _cacheLock = new object();
        private readonly Dictionary<string, PlayStreamInfo> _streamCache = new Dictionary<string, PlayStreamInfo>();
        private readonly Dictionary<string, Tuple<string, string, long>> _dlCache = new Dictionary<string, Tuple<string, string, long>>();
        private readonly SemaphoreSlim _rateGate = new SemaphoreSlim(1, 1);
        private long _lastReqMs;

        private readonly object _cookieLock = new object();
        private int _authGen;

        public string Cookie { get; private set; }

        public Netdisk115Client(AppStore store)
        {
            _store = store;
            Cookie = NormalizeCookie(store.Config.Cookies115);

            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                UseCookies = false,
                UseProxy = false
            };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        }

        public bool HasCookie()
        {
            string c;
            lock (_cookieLock) c = Cookie;
            if (string.IsNullOrWhiteSpace(c)) return false;
            var map = ParseCookieMap(c);
            string u, ci, s;
            return map.TryGetValue("UID", out u) && !string.IsNullOrWhiteSpace(u)
                && map.TryGetValue("CID", out ci) && !string.IsNullOrWhiteSpace(ci)
                && map.TryGetValue("SEID", out s) && !string.IsNullOrWhiteSpace(s);
        }

        public void SetCookie(string raw, bool save = true)
        {
            string clean = NormalizeCookie(raw);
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
            _store.Config.Cookies115 = clean;
            if (save) _store.SaveConfig();
        }

        public void ClearAuth()
        {
            lock (_cookieLock)
            {
                _authGen++;
                Cookie = "";
            }
            _store.Config.Cookies115 = "";
            _store.Config.User115 = null;
            _store.Config.Member115 = null;
            lock (_cacheLock)
            {
                _streamCache.Clear();
                _dlCache.Clear();
            }
            _store.SaveConfig();
        }

        private static string NormalizeCookie(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            return raw.Replace("\r", "").Replace("\n", "").Trim();
        }

        private static Dictionary<string, string> ParseCookieMap(string raw)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(raw)) return map;
            foreach (var part in raw.Split(';'))
            {
                string p = part.Trim();
                int idx = p.IndexOf('=');
                if (idx <= 0) continue;
                string k = p.Substring(0, idx).Trim();
                string v = p.Substring(idx + 1).Trim();
                if (k.Length > 0) map[k] = v;
            }
            return map;
        }

        private void MergeSetCookies(HttpResponseMessage res, int reqAuthGen = -1)
        {
            IEnumerable<string> headers;
            if (!res.Headers.TryGetValues("Set-Cookie", out headers)) return;
            string updatedCookie = null;
            lock (_cookieLock)
            {
                if (reqAuthGen >= 0 && reqAuthGen != _authGen) return;
                var map = ParseCookieMap(Cookie);
                bool changed = false;
                foreach (var raw in headers)
                {
                    string first = raw.Split(';')[0];
                    int idx = first.IndexOf('=');
                    if (idx <= 0) continue;
                    string k = first.Substring(0, idx).Trim();
                    string v = first.Substring(idx + 1).Trim();
                    if (k.Length == 0 || v.Length == 0 || v == "deleted") continue;
                    string existing;
                    if (!map.TryGetValue(k, out existing) || existing != v)
                    {
                        map[k] = v;
                        changed = true;
                    }
                }
                if (changed)
                {
                    var sb = new StringBuilder();
                    foreach (var kv in map)
                    {
                        if (sb.Length > 0) sb.Append("; ");
                        sb.Append(kv.Key).Append('=').Append(kv.Value);
                    }
                    Cookie = sb.ToString();
                    updatedCookie = Cookie;
                }
            }
            if (updatedCookie != null)
            {
                _store.Config.Cookies115 = updatedCookie;
                try { _store.SaveConfig(); } catch { }
            }
        }

        private async Task WaitThrottleAsync(CancellationToken ct)
        {
            await _rateGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                long now = JsonHelper.NowMs();
                long wait = 260 - (now - _lastReqMs);
                if (wait > 0 && wait < 1500)
                    await Task.Delay((int)wait, ct).ConfigureAwait(false);
                _lastReqMs = JsonHelper.NowMs();
            }
            finally
            {
                _rateGate.Release();
            }
        }

        private async Task<Dictionary<string, object>> GetJsonAsync(string url, string ua = UA_115_BROWSER, bool needAuth = true, CancellationToken ct = default(CancellationToken))
        {
            if (needAuth && !HasCookie())
                throw new Netdisk115AuthException("请先登录 115 网盘账号");
            int reqGen;
            string reqCookie;
            lock (_cookieLock) { reqGen = _authGen; reqCookie = Cookie; }
            await WaitThrottleAsync(ct).ConfigureAwait(false);
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                req.Headers.TryAddWithoutValidation("User-Agent", ua);
                req.Headers.TryAddWithoutValidation("Referer", REFERER_115);
                req.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
                if (needAuth && !string.IsNullOrEmpty(reqCookie))
                    req.Headers.TryAddWithoutValidation("Cookie", reqCookie);
                using (var res = await _http.SendAsync(req, ct).ConfigureAwait(false))
                {
                    if (needAuth) MergeSetCookies(res, reqGen);
                    string txt = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var dict = _json.Value.DeserializeObject(txt) as Dictionary<string, object>;
                    if (dict == null) throw new Exception("115 接口返回异常格式");
                    return dict;
                }
            }
        }

        /* ==================== QR Code Login ==================== */

        public async Task<Qr115SessionInfo> StartQrLoginAsync(CancellationToken ct = default(CancellationToken))
        {
            var dict = await GetJsonAsync("https://qrcodeapi.115.com/api/1.0/web/1.0/token", UA_115_BROWSER, false, ct).ConfigureAwait(false);
            if (JsonHelper.Int(dict, "state") != 1)
                throw new Exception(JsonHelper.Str(dict, "message", "获取 115 二维码失败"));
            var data = JsonHelper.Dict(dict, "data");
            string uid = JsonHelper.Str(data, "uid");
            string sign = JsonHelper.Str(data, "sign");
            long time = JsonHelper.Long(data, "time");
            string qrcode = JsonHelper.Str(data, "qrcode");
            if (string.IsNullOrEmpty(uid) || string.IsNullOrEmpty(qrcode))
                throw new Exception("115 二维码响应缺少 uid 或内容");
            return new Qr115SessionInfo
            {
                Uid = uid,
                Sign = sign,
                Time = time,
                QrUrl = qrcode,
                ExpiresAt = JsonHelper.NowMs() + 4 * 60 * 1000
            };
        }

        public async Task<QrPollResult> PollQrLoginAsync(Qr115SessionInfo session, CancellationToken ct = default(CancellationToken))
        {
            if (session == null || string.IsNullOrEmpty(session.Uid))
                return new QrPollResult { Status = "expired", Message = "二维码已失效，请刷新" };

            string url = "https://qrcodeapi.115.com/get/status/?uid=" + Uri.EscapeDataString(session.Uid) +
                "&time=" + session.Time +
                "&sign=" + Uri.EscapeDataString(session.Sign) +
                "&_=" + (JsonHelper.NowMs() / 1000);

            Dictionary<string, object> dict;
            try
            {
                dict = await GetJsonAsync(url, UA_115_BROWSER, false, ct).ConfigureAwait(false);
            }
            catch
            {
                return new QrPollResult { Status = "waiting", Message = "等待 115 App 扫码…" };
            }

            if (JsonHelper.Int(dict, "state") != 1)
            {
                int code = JsonHelper.Int(dict, "code");
                if (code == 40199002)
                    return new QrPollResult { Status = "expired", Message = "二维码已过期，请刷新" };
                return new QrPollResult { Status = "waiting", Message = "等待扫码…" };
            }

            var data = JsonHelper.Dict(dict, "data");
            int st = JsonHelper.Int(data, "status", 0);
            if (st == 1)
                return new QrPollResult { Status = "waiting", Message = "已扫码，请在手机 115 App 点击确认登录" };
            if (st == -1)
                return new QrPollResult { Status = "expired", Message = "二维码已失效，请刷新" };
            if (st == -2)
                return new QrPollResult { Status = "expired", Message = "已取消登录，请重新扫码" };
            if (st == 2)
            {
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Post, "https://passportapi.115.com/app/1.0/web/1.0/login/qrcode"))
                    {
                        req.Headers.TryAddWithoutValidation("User-Agent", UA_115_BROWSER);
                        req.Headers.TryAddWithoutValidation("Referer", REFERER_115);
                        req.Content = new FormUrlEncodedContent(new[]
                        {
                            new KeyValuePair<string, string>("account", session.Uid),
                            new KeyValuePair<string, string>("app", "web")
                        });
                        using (var res = await _http.SendAsync(req, ct).ConfigureAwait(false))
                        {
                            string txt = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                            var loginDict = _json.Value.DeserializeObject(txt) as Dictionary<string, object>;
                            if (JsonHelper.Int(loginDict, "state") != 1)
                                return new QrPollResult { Status = "failed", Message = JsonHelper.Str(loginDict, "message", "115 登录确认失败") };
                            var ldata = JsonHelper.Dict(loginDict, "data");
                            var ck = JsonHelper.Dict(ldata, "cookie");
                            string uid = JsonHelper.Str(ck, "UID");
                            string cid = JsonHelper.Str(ck, "CID");
                            string seid = JsonHelper.Str(ck, "SEID");
                            string kid = JsonHelper.Str(ck, "KID");
                            if (string.IsNullOrEmpty(uid) || string.IsNullOrEmpty(cid) || string.IsNullOrEmpty(seid))
                                return new QrPollResult { Status = "failed", Message = "未获取到完整的 115 登录凭据" };
                            string prevCookie = Cookie;
                            string cookieStr = "UID=" + uid + "; CID=" + cid + "; SEID=" + seid + (string.IsNullOrEmpty(kid) ? "" : "; KID=" + kid);
                            SetCookie(cookieStr, false);
                            try
                            {
                                await ValidateAndSaveAsync(ct).ConfigureAwait(false);
                                SetCookie(Cookie, true);
                                return new QrPollResult { Status = "success", Message = "115 登录成功" };
                            }
                            catch
                            {
                                SetCookie(prevCookie, false);
                                throw;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    return new QrPollResult { Status = "failed", Message = "115 校验失败：" + ex.Message };
                }
            }
            return new QrPollResult { Status = "waiting", Message = "等待 115 App 扫码…" };
        }

        /* ==================== Account & Space Info ==================== */

        public async Task<QuarkUser> ValidateAndSaveAsync(CancellationToken ct = default(CancellationToken))
        {
            var nav = await GetJsonAsync("https://my.115.com/?ct=ajax&ac=nav&_=" + (JsonHelper.NowMs() / 1000), UA_115_BROWSER, true, ct).ConfigureAwait(false);
            if (!JsonHelper.Bool(nav, "state", false))
                throw new Netdisk115AuthException("115 登录态已失效，请重新扫码或更新 Cookie");

            var data = JsonHelper.Dict(nav, "data");
            string nick = JsonHelper.Str(data, "user_name", "115 用户");
            string face = JsonHelper.Str(data, "face");
            int vip = JsonHelper.Int(data, "vip", 0);
            bool forever = JsonHelper.Int(data, "forever", 0) != 0;
            string memType = forever ? "115 永久 VIP" : (vip > 0 ? "115 VIP" : "115 普通用户");

            var user = new QuarkUser
            {
                Nickname = nick,
                Avatar = face,
                MemberType = memType
            };
            _store.Config.User115 = user;

            var member = new QuarkMember { MemberType = memType };
            try
            {
                var info = await GetJsonAsync("https://webapi.115.com/files/index_info", UA_115_BROWSER, true, ct).ConfigureAwait(false);
                var idata = JsonHelper.Dict(info, "data");
                var sp = JsonHelper.Dict(idata, "space_info");
                var allTot = JsonHelper.Dict(sp, "all_total");
                var allUse = JsonHelper.Dict(sp, "all_use");
                member.TotalCapacity = (long)JsonHelper.Double(allTot, "size", 0);
                member.UseCapacity = (long)JsonHelper.Double(allUse, "size", 0);
            }
            catch { }

            _store.Config.Member115 = member;
            _store.SaveConfig();
            return user;
        }

        /* ==================== Directory Listing ==================== */

        public async Task<List<QuarkFileEntry>> ListDirAsync(string cid = "0", CancellationToken ct = default(CancellationToken))
        {
            var outList = new List<QuarkFileEntry>();
            string dirId = string.IsNullOrEmpty(cid) ? "0" : cid;
            int offset = 0;
            const int limit = 200;

            for (int page = 0; page < 50; page++)
            {
                ct.ThrowIfCancellationRequested();
                string url = "https://webapi.115.com/files?aid=1&cid=" + Uri.EscapeDataString(dirId) +
                    "&o=user_ptime&asc=0&offset=" + offset +
                    "&show_dir=1&limit=" + limit +
                    "&snap=0&natsort=0&record_open_time=1&format=json&fc_mix=0";
                Dictionary<string, object> dict = null;
                Exception lastErr = null;
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        dict = await GetJsonAsync(url, UA_115_BROWSER, true, ct).ConfigureAwait(false);
                        lastErr = null;
                        break;
                    }
                    catch (Netdisk115AuthException) { throw; }
                    catch (OperationCanceledException)
                    {
                        if (ct.IsCancellationRequested) throw;
                        lastErr = new TimeoutException("读取 115 目录超时");
                    }
                    catch (Exception ex)
                    {
                        lastErr = ex;
                    }
                    if (attempt < 2)
                        await Task.Delay(500 * (attempt + 1), ct).ConfigureAwait(false);
                }
                if (dict == null)
                    throw lastErr ?? new Exception("读取 115 目录失败");
                if (!JsonHelper.Bool(dict, "state", false))
                {
                    int errno = JsonHelper.Int(dict, "errNo", JsonHelper.Int(dict, "errno"));
                    if (errno == 99 || errno == 990001)
                        throw new Netdisk115AuthException("115 登录状态已失效，请重新登录");
                    throw new Exception(JsonHelper.Str(dict, "error", "读取 115 目录失败 (errno=" + errno + ")"));
                }

                int total = JsonHelper.Int(dict, "count", 0);
                var list = JsonHelper.List(dict, "data");
                foreach (var obj in list)
                {
                    var f = obj as Dictionary<string, object>;
                    if (f == null) continue;
                    string fid = JsonHelper.Str(f, "fid");
                    string subCid = JsonHelper.Str(f, "cid");
                    string pc = JsonHelper.Str(f, "pc");
                    string name = JsonHelper.Str(f, "n");
                    if (string.IsNullOrEmpty(name)) continue;

                    bool isDir = string.IsNullOrEmpty(fid);
                    outList.Add(new QuarkFileEntry
                    {
                        Provider = "115",
                        Fid = isDir ? subCid : (!string.IsNullOrEmpty(pc) ? pc : fid),
                        PickCode = pc,
                        ContentHash = SourceChoice.Hash(JsonHelper.Str(f,"sha"),JsonHelper.Str(f,"sha1")),
                        Name = name,
                        Size = JsonHelper.Long(f, "s"),
                        IsDir = isDir,
                        UpdatedAt = JsonHelper.Long(f, "tp") * 1000
                    });
                }

                offset += list.Count;
                if (offset >= total || list.Count == 0) break;
            }
            return outList;
        }

        /* ==================== Encrypted Direct Download + Multi-Res Video ==================== */

        public async Task<Tuple<string, string>> GetDownloadUrlWithCookieAsync(string pickCode, bool force = false, CancellationToken ct = default(CancellationToken))
        {
            if (string.IsNullOrEmpty(pickCode)) throw new Exception("缺少 115 文件提取码 (pickcode)");
            lock (_cacheLock)
            {
                Tuple<string, string, long> cached;
                if (!force && _dlCache.TryGetValue(pickCode, out cached) && cached.Item3 > JsonHelper.NowMs())
                    return Tuple.Create(cached.Item1, cached.Item2);
            }

            if (!HasCookie()) throw new Netdisk115AuthException("请先登录 115 网盘");
            int reqGen;
            string reqCookie;
            lock (_cookieLock) { reqGen = _authGen; reqCookie = Cookie; }
            await WaitThrottleAsync(ct).ConfigureAwait(false);

            string foundUrl = "";
            string streamCookie = reqCookie;

            // 1. Primary: proapi.115.com/app/chrome/downurl with M115 RSA+XOR crypto
            try
            {
                byte[] key = M115Crypto.GenerateKey();
                string paramJson = _json.Value.Serialize(new Dictionary<string, string> { { "pickcode", pickCode } });
                string encoded = M115Crypto.Encode(Encoding.UTF8.GetBytes(paramJson), key);
                string url = "https://proapi.115.com/app/chrome/downurl?t=" + (JsonHelper.NowMs() / 1000);
                using (var req = new HttpRequestMessage(HttpMethod.Post, url))
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", UA_115_BROWSER);
                    req.Headers.TryAddWithoutValidation("Referer", REFERER_115);
                    req.Headers.TryAddWithoutValidation("Cookie", reqCookie);
                    req.Content = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("data", encoded) });
                    using (var res = await _http.SendAsync(req, ct).ConfigureAwait(false))
                    {
                        MergeSetCookies(res, reqGen);
                        lock (_cookieLock) { streamCookie = reqGen == _authGen ? Cookie : reqCookie; }
                        string txt = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                        var respDict = _json.Value.DeserializeObject(txt) as Dictionary<string, object>;
                        if (respDict != null && !JsonHelper.Bool(respDict, "state", false))
                        {
                            int eno = JsonHelper.Int(respDict, "errno", JsonHelper.Int(respDict, "errNo"));
                            if (eno == 99 || eno == 990001)
                                throw new Netdisk115AuthException("115 登录状态已失效，请重新登录");
                        }
                        if (respDict != null && JsonHelper.Bool(respDict, "state", false))
                        {
                            string encData = JsonHelper.Str(respDict, "data");
                            if (!string.IsNullOrEmpty(encData))
                            {
                                byte[] decBytes = M115Crypto.Decode(encData, key);
                                string decJson = Encoding.UTF8.GetString(decBytes);
                                var map = _json.Value.DeserializeObject(decJson) as Dictionary<string, object>;
                                if (map != null)
                                {
                                    foreach (var kv in map)
                                    {
                                        var item = kv.Value as Dictionary<string, object>;
                                        var urlObj = JsonHelper.Dict(item, "url");
                                        string u = JsonHelper.Str(urlObj, "url");
                                        if (!string.IsNullOrEmpty(u)) { foundUrl = u; break; }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Netdisk115AuthException) { throw; }
            catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }
            catch (Exception ex)
            {
                _store.Log("115 chrome downurl warn: " + ex.Message);
            }

            // 2. Fallback: Android M115 download endpoint
            if (string.IsNullOrEmpty(foundUrl))
            {
                try
                {
                    await WaitThrottleAsync(ct).ConfigureAwait(false);
                    byte[] key = M115Crypto.GenerateKey();
                    string paramJson = _json.Value.Serialize(new Dictionary<string, string> { { "pick_code", pickCode } });
                    string encoded = M115Crypto.Encode(Encoding.UTF8.GetBytes(paramJson), key);
                    string url = "https://proapi.115.com/android/2.0/ufile/download?t=" + (JsonHelper.NowMs() / 1000);
                    using (var req = new HttpRequestMessage(HttpMethod.Post, url))
                    {
                        req.Headers.TryAddWithoutValidation("User-Agent", UA_115_BROWSER);
                        req.Headers.TryAddWithoutValidation("Cookie", reqCookie);
                        req.Content = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("data", encoded) });
                        using (var res = await _http.SendAsync(req, ct).ConfigureAwait(false))
                        {
                            MergeSetCookies(res, reqGen);
                            lock (_cookieLock) { streamCookie = reqGen == _authGen ? Cookie : reqCookie; }
                            string txt = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                            var respDict = _json.Value.DeserializeObject(txt) as Dictionary<string, object>;
                            if (respDict != null && !JsonHelper.Bool(respDict, "state", false))
                        {
                            int eno = JsonHelper.Int(respDict, "errno", JsonHelper.Int(respDict, "errNo"));
                            if (eno == 99 || eno == 990001)
                                throw new Netdisk115AuthException("115 登录状态已失效，请重新登录");
                        }
                        if (respDict != null && JsonHelper.Bool(respDict, "state", false))
                            {
                                string encData = JsonHelper.Str(respDict, "data");
                                if (!string.IsNullOrEmpty(encData))
                                {
                                    byte[] decBytes = M115Crypto.Decode(encData, key);
                                    var info = _json.Value.DeserializeObject(Encoding.UTF8.GetString(decBytes)) as Dictionary<string, object>;
                                    foundUrl = JsonHelper.Str(info, "url");
                                }
                            }
                        }
                    }
                }
                catch (Netdisk115AuthException) { throw; }
                catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }
                catch (Exception ex)
                {
                    _store.Log("115 android downurl warn: " + ex.Message);
                }
            }

            if (string.IsNullOrEmpty(foundUrl))
                throw new Exception("无法获取 115 原画直链（请确认 115 登录有效或稍后重试）");

            bool sameAuth;
            lock (_cookieLock) { sameAuth = (reqGen == _authGen); }
            if (sameAuth)
            {
                lock (_cacheLock)
                {
                    _dlCache[pickCode] = Tuple.Create(foundUrl, streamCookie, JsonHelper.NowMs() + 10 * 60 * 1000);
                }
            }
            return Tuple.Create(foundUrl, streamCookie);
        }

        public async Task<PlayStreamInfo> GetPlayStreamAsync(
            string pickCode,
            string prefer = "auto",
            bool forceRefresh = false,
            CancellationToken ct = default(CancellationToken))
        {
            string key = "115:" + pickCode + ":" + (prefer ?? "auto") + ":" + (_store.Config.PreferOriginalStream ? "raw" : "hls");
            lock (_cacheLock)
            {
                PlayStreamInfo cached;
                if (!forceRefresh && _streamCache.TryGetValue(key, out cached) && cached.ExpiresAt > JsonHelper.NowMs())
                    return cached;
            }

            int streamAuthGen;
            lock (_cookieLock) { streamAuthGen = _authGen; }
            var variants = new List<VideoVariant>();

            // 1. Original direct link (preserves MKV embedded subtitles, multi-audio & Dolby Vision!)
            try
            {
                var dl = await GetDownloadUrlWithCookieAsync(pickCode, forceRefresh, ct).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(dl.Item1))
                {
                    variants.Add(new VideoVariant
                    {
                        Resolution = "raw",
                        Url = dl.Item1,
                        Format = "direct",
                        UserAgent = UA_115_BROWSER,
                        Cookie = dl.Item2,
                        Referer = REFERER_115
                    });
                }
            }
            catch (Netdisk115AuthException) { throw; }
            catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }
            catch { }

            // 2. Cloud HLS transcode streams via webapi.115.com/files/video
            try
            {
                string vUrl = "https://webapi.115.com/files/video?pickcode=" + Uri.EscapeDataString(pickCode) + "&share_id=0&local=1";
                var vdict = await GetJsonAsync(vUrl, UA_115_BROWSER, true, ct).ConfigureAwait(false);
                if (JsonHelper.Bool(vdict, "state", false))
                {
                    int w = JsonHelper.Int(vdict, "width");
                    int h = JsonHelper.Int(vdict, "height");
                    double dur = JsonHelper.Double(vdict, "play_long");
                    string mainUrl = JsonHelper.Str(vdict, "video_url");
                    var vlist = JsonHelper.List(vdict, "video_url_list");
                    if (vlist.Count == 0) vlist = JsonHelper.List(vdict, "list");

                    foreach (var obj in vlist)
                    {
                        var vd = obj as Dictionary<string, object>;
                        if (vd == null) continue;
                        string u = JsonHelper.Str(vd, "url");
                        if (string.IsNullOrEmpty(u)) continue;
                        int defn = JsonHelper.Int(vd, "definition");
                        string resCode = Map115Def(defn);
                        variants.Add(new VideoVariant
                        {
                            Resolution = resCode,
                            Url = u,
                            Width = JsonHelper.Int(vd, "width", w),
                            Height = JsonHelper.Int(vd, "height", h),
                            Duration = dur,
                            Format = "m3u8",
                            UserAgent = UA_115_BROWSER,
                            Cookie = Cookie,
                            Referer = REFERER_115
                        });
                    }
                    if (vlist.Count == 0 && !string.IsNullOrEmpty(mainUrl))
                    {
                        variants.Add(new VideoVariant
                        {
                            Resolution = h >= 2000 ? "4k" : (h >= 1000 ? "super" : "high"),
                            Url = mainUrl,
                            Width = w,
                            Height = h,
                            Duration = dur,
                            Format = "m3u8",
                            UserAgent = UA_115_BROWSER,
                            Cookie = Cookie,
                            Referer = REFERER_115
                        });
                    }
                }
            }
            catch (Netdisk115AuthException) { throw; }
            catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }
            catch (Exception ex)
            {
                _store.Log("115 files/video warn: " + ex.Message);
            }

            if (variants.Count == 0)
                throw new Exception("无法获取 115 视频播放地址，请检查账号会员或 Cookie 状态");

            var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                { "raw", 7 }, { "4k", 6 }, { "2k", 5 }, { "super", 4 }, { "high", 3 }, { "normal", 2 }, { "low", 1 }
            };
            variants.Sort(delegate(VideoVariant a, VideoVariant b)
            {
                int ra, rb;
                rank.TryGetValue(a.Resolution ?? "", out ra);
                rank.TryGetValue(b.Resolution ?? "", out rb);
                return rb.CompareTo(ra);
            });

            VideoVariant picked = null;
            if (string.IsNullOrEmpty(prefer) || prefer == "auto")
            {
                if (_store.Config.PreferOriginalStream)
                    picked = variants.Find(x => x.Resolution == "raw") ?? variants[0];
                else
                    picked = variants.Find(x => x.Resolution != "raw") ?? variants[0];
            }
            else
            {
                picked = variants.Find(x => string.Equals(x.Resolution, prefer, StringComparison.OrdinalIgnoreCase))
                      ?? variants[0];
            }

            var result = new PlayStreamInfo
            {
                Fid = pickCode,
                Selected = picked,
                All = variants,
                DefaultResolution = picked.Resolution,
                ExpiresAt = JsonHelper.NowMs() + 7 * 60 * 1000
            };
            bool streamSameAuth;
            lock (_cookieLock) { streamSameAuth = (streamAuthGen == _authGen); }
            if (streamSameAuth)
            {
                lock (_cacheLock) { _streamCache[key] = result; }
            }
            return result;
        }

        private static string Map115Def(int defn)
        {
            switch (defn)
            {
                case 100: return "4k";
                case 5: return "4k";
                case 4: return "2k";
                case 3: return "super";
                case 2: return "high";
                case 1: return "normal";
                default: return "high";
            }
        }

        public async Task<string> DownloadSubtitleToLocalAsync(SubtitleTrack sub, CancellationToken ct = default(CancellationToken))
        {
            if (sub == null || (string.IsNullOrEmpty(sub.Fid) && string.IsNullOrEmpty(sub.PickCode))) return null;
            string pc = !string.IsNullOrEmpty(sub.PickCode) ? sub.PickCode : sub.Fid;
            string cached = _store.GetCachedSubtitlePath("115_" + pc, sub.Name);
            if (!string.IsNullOrEmpty(cached))
            {
                sub.LocalPath = cached;
                return cached;
            }
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var dl = await GetDownloadUrlWithCookieAsync(pc, attempt > 0, ct).ConfigureAwait(false);
                using (var req = new HttpRequestMessage(HttpMethod.Get, dl.Item1))
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", UA_115_BROWSER);
                    req.Headers.TryAddWithoutValidation("Referer", REFERER_115);
                    if (!string.IsNullOrEmpty(dl.Item2))
                        req.Headers.TryAddWithoutValidation("Cookie", dl.Item2);
                    using (var res = await _http.SendAsync(req, ct).ConfigureAwait(false))
                    {
                        if ((res.StatusCode == HttpStatusCode.Unauthorized || res.StatusCode == HttpStatusCode.Forbidden) && attempt == 0)
                            continue;
                        if (!res.IsSuccessStatusCode) throw new Exception("115 字幕下载失败 HTTP " + (int)res.StatusCode);
                        byte[] bytes = await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        string saved = _store.SaveSubtitleUtf8("115_" + pc, sub.Name, bytes);
                        sub.LocalPath = saved;
                        return saved;
                    }
                }
            }
            return null;
        }
    }
}
