using System;
using System.Collections.Concurrent;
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

namespace Rialto
{
    public class MetadataService
    {
        private readonly AppStore _store;
        private readonly HttpClient _http;
        private readonly ThreadLocal<JavaScriptSerializer> _jsonTls = new ThreadLocal<JavaScriptSerializer>(delegate { return new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 }; });
        private JavaScriptSerializer _json { get { return _jsonTls.Value; } }
        private long _doubanSearchBlockedUntil;
        private long _doubanDetailBlockedUntil;
        private long _maoyanBlockedUntil;
        private long _lastDoubanAt;
        private long _lastMaoyanAt;
        private long _lastWikidataAt;
        private long _lastWmdbAt;
        private readonly SemaphoreSlim _doubanGate = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _maoyanGate = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _wikidataGate = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _wmdbGate = new SemaphoreSlim(1, 1);
        private readonly object _cooldownLock = new object();
        private readonly Dictionary<string, long> _failedCooldowns;
        private readonly ConcurrentDictionary<string, Task<string>> _inFlightCovers = new ConcurrentDictionary<string, Task<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, Task<string>> _inFlightBackdrops = new ConcurrentDictionary<string, Task<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _backdropFailedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static readonly HashSet<string> LegitTrailingAcronyms = new HashSet<string>(StringComparer.Ordinal)
        {
            "FA", "TV", "HD", "4K", "2K", "3D", "SP", "OVA", "OAD", "OST", "EX", "DX", "GT", "GX", "II", "III", "IV", "VI", "AI", "VR", "AR", "VIP"
        };

        public MetadataService(AppStore store)
        {
            _store = store;
            _failedCooldowns = store.LoadMetaCooldowns();
            var h = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                UseCookies = false
            };
            _http = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(18) };
        }

        /* ==================== Obfuscated Wildcard Mask Engine ==================== */

        public static bool TryExtractMaskedCjk(string rawTitle, out string demaskedQuery, out Regex anchoredRegex, out int anchorCount)
        {
            demaskedQuery = "";
            anchoredRegex = null;
            anchorCount = 0;
            string s = StripSeasonSuffix(rawTitle ?? "").Trim();
            if (!MediaParser.HasCjk(s)) return false;

            // First restore known emojis & split-char radicals; turn any remaining unmapped emojis/radicals into '？' wildcards.
            string pre = TitleDeobfuscator.Deobfuscate(s, Regex.IsMatch(s, @"王\s*[丨丶、\|｜]") && TitleDeobfuscator.HasEmojiOrRadical(s), true);

            // Detect uppercase masks (是A首A, 大BB朝1566), inline lowercase/mixed pinyin masks (玉茗cha骨, 庆yu年, 长相si),
            // or unmapped emoji/radical wildcards ('？') mixed into a CJK title.
            var tokens = Regex.Matches(pre, @"[\u4e00-\u9fa5\d]+|[A-Za-z]{1,6}|\uFF1F+");
            if (tokens.Count < 2) return false;

            var sbQuery = new StringBuilder();
            var sbRegex = new StringBuilder("^");
            int maskCount = 0;
            int cjkChars = 0;

            for (int i = 0; i < tokens.Count; i++)
            {
                string tok = tokens[i].Value;
                bool isWildcardSentinel = tok[0] == '\uFF1F';
                bool isUpperLetters = tok.All(delegate(char ch) { return ch >= 'A' && ch <= 'Z'; });
                bool isLowerPinyin = tok.All(delegate(char ch) { return ch >= 'a' && ch <= 'z'; });
                bool isTrailing = (i == tokens.Count - 1);
                bool prevIsCjk = i > 0 && MediaParser.HasCjk(tokens[i - 1].Value);
                bool nextIsCjk = i + 1 < tokens.Count && MediaParser.HasCjk(tokens[i + 1].Value);
                // Adjacent without space check for trailing lowercase pinyin (e.g. "长相si", "大明风hua" vs "黑镜 black")
                bool gluedToPrev = i > 0 && (tokens[i - 1].Index + tokens[i - 1].Length == tokens[i].Index);
                bool gluedToNext = i + 1 < tokens.Count && (tokens[i].Index + tokens[i].Length == tokens[i + 1].Index);

                bool isMask = false;
                int maxSpan = 2;
                if (isWildcardSentinel)
                {
                    isMask = true;
                    maxSpan = Math.Min(4, tok.Length + 1);
                }
                else if (isUpperLetters && tok.Length <= 3 && (prevIsCjk || nextIsCjk) && !(isTrailing && LegitTrailingAcronyms.Contains(tok)))
                {
                    isMask = true;
                    maxSpan = Math.Min(4, tok.Length + 2);
                }
                else if (isLowerPinyin && ((prevIsCjk && nextIsCjk) || (prevIsCjk && gluedToPrev && isTrailing) || (nextIsCjk && gluedToNext && i == 0)))
                {
                    isMask = true;
                    maxSpan = 2;
                }

                if (isMask)
                {
                    maskCount++;
                    sbRegex.Append(".{0,").Append(maxSpan).Append("}");
                }
                else
                {
                    string normTok = MediaParser.NormalizeKey(tok);
                    sbQuery.Append(tok);
                    sbRegex.Append(Regex.Escape(normTok));
                    foreach (char ch in tok)
                    {
                        if (ch >= '\u4E00' && ch <= '\u9FFF') cjkChars++;
                    }
                    anchorCount += normTok.Length;
                }
            }

            if (maskCount == 0 || cjkChars < 2 || anchorCount < 2) return false;
            sbRegex.Append("$");
            demaskedQuery = sbQuery.ToString().Trim();
            anchoredRegex = new Regex(sbRegex.ToString(), RegexOptions.IgnoreCase);
            return demaskedQuery.Length >= 2;
        }

        public static bool MatchesWildcardMask(string maskedLocalTitle, string candTitle)
        {
            int anchorCount;
            return MatchesWildcardMask(maskedLocalTitle, candTitle, out anchorCount);
        }

        public static bool MatchesWildcardMask(string maskedLocalTitle, string candTitle, out int anchorCount)
        {
            string dq;
            Regex re;
            anchorCount = 0;
            if (!TryExtractMaskedCjk(maskedLocalTitle, out dq, out re, out anchorCount)) return false;
            string normCand = MediaParser.NormalizeKey(StripSeasonSuffix(candTitle ?? ""));
            if (normCand.Length < anchorCount + 1) return false;
            return re.IsMatch(normCand);
        }

        public static List<string> BuildQueryVariants(string rawTitle, string altTitle = "")
        {
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string> add = delegate(string q)
            {
                string t = (q ?? "").Trim(' ', '-', '_', '.', ':', '：', '/', '|');
                t = Regex.Replace(t, @"\s{2,}", " ");
                bool okLen = t.Length >= 2 || (t.Length == 1 && (char.IsLetterOrDigit(t[0]) || (t[0] >= '\u4E00' && t[0] <= '\u9FFF')));
                if (okLen && seen.Add(t)) list.Add(t);
            };

            string baseQ = (rawTitle ?? "").Trim();
            string clean = Regex.Replace(baseQ, @"\[[^\]]*\]|【[^】]*】|「[^」]*」|『[^』]*』|\([^)]*\)|（[^）]*）", " ");
            clean = Regex.Replace(clean, @"(限定版|加长版|导演剪辑版|未删减版?|重映版|修复版|珍藏版|国英双语|国粤双语|中英双字|特效字幕)", " ", RegexOptions.IgnoreCase);
            clean = Regex.Replace(clean, @"\s{2,}", " ").Trim();

            // Emit de-obfuscated variants first (handles emojis like 🍵->茶, split chars like 艹名->茗, 王丨->玉/王)
            foreach (var dv in TitleDeobfuscator.GetDeobfuscatedVariants(clean))
            {
                string dm;
                Regex mr;
                int mac;
                if (TryExtractMaskedCjk(dv, out dm, out mr, out mac)) add(dm);
                if (!TitleDeobfuscator.HasEmojiOrRadical(dv)) add(dv);
            }

            clean = MediaParser.CollapseSpacedCjk(clean);

            // If masked CJK title (e.g. 是A首A -> 是首, 玉艹名cha骨 -> 玉茗骨), search de-masked variant FIRST!
            string demasked;
            Regex maskRe;
            int ac;
            if (TryExtractMaskedCjk(clean, out demasked, out maskRe, out ac))
            {
                add(demasked);
            }

            add(clean);

            Match cnMatch = Regex.Match(clean, @"^([\u4e00-\u9fa5][\u4e00-\u9fa5\d：:·\-\s]{1,32})\s+[A-Za-z]");
            if (cnMatch.Success) add(cnMatch.Groups[1].Value);

            int colonIdx = clean.IndexOfAny(new[] { ':', '：' });
            if (colonIdx > 1)
            {
                add(clean.Substring(0, colonIdx));
                add(clean.Replace(":", " ").Replace("：", " "));
            }

            if (!string.IsNullOrWhiteSpace(altTitle)) add(altTitle);

            Match enMatch = Regex.Match(clean, @"([A-Za-z][A-Za-z0-9\s:'\-]{3,})");
            if (enMatch.Success)
            {
                string en = enMatch.Groups[1].Value.Trim();
                add(en);
                // Franchise-prefix fallback for 3+ word English movie sequels (e.g. "Resident Evil Retribution" -> "Resident Evil")
                // so Maoyan's strict subtitle search still recalls the franchise; strict confidence gate still validates the full title!
                var enWords = Regex.Matches(en, @"[A-Za-z0-9]+");
                if (enWords.Count >= 3)
                {
                    string prefix2 = enWords[0].Value + " " + enWords[1].Value;
                    if (prefix2.Length >= 5) add(prefix2);
                }
            }

            add(baseQ);
            return list;
        }

        /// <summary>
        /// Searches Douban Rexxar + Maoyan + WMDB and fuses results, cross-enriching Douban
        /// search results with original English titles (`enm`) from Maoyan so pure English
        /// filenames like `Blade Runner` / `The Odyssey` verify cleanly against Douban's
        /// Chinese titles (`银翼杀手` / `奥德赛`).
        /// </summary>
        public async Task<List<MetaSearchResult>> SearchAsync(string query, CancellationToken ct = default(CancellationToken), string altTitle = "", int? hintYear = null, bool includeAllSources = false)
        {
            var variants = BuildQueryVariants(query, altTitle);
            if (includeAllSources && variants.Count > 2) variants = variants.GetRange(0, 2);
            var collected = new List<MetaSearchResult>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Action<List<MetaSearchResult>> absorb = delegate(List<MetaSearchResult> items)
            {
                foreach (var r in items)
                {
                    string k = r.Source + ":" + r.Id + ":" + MediaParser.NormalizeKey(r.Title);
                    if (seen.Add(k)) collected.Add(r);
                }
            };

            Func<bool> hasGoodMatch = delegate
            {
                return collected.Any(delegate(MetaSearchResult r)
                {
                    double sim = TitleSimilarity(query, altTitle, r.Title, r.OriginalTitle);
                    if (sim < 0.78) return false;
                    if (hintYear.HasValue && r.Year.HasValue && Math.Abs(hintYear.Value - r.Year.Value) > 2) return false;
                    return true;
                });
            };

            foreach (var q in variants)
            {
                ct.ThrowIfCancellationRequested();
                bool needCrossLangEnrich = !MediaParser.HasCjk(q) || !string.IsNullOrWhiteSpace(altTitle);

                // Tier 1a: Douban Web Suggest FIRST (fast 200 OK; avoids hitting 403 Rexxar search endpoint)
                try
                {
                    var suggest = await SearchDoubanSuggestAsync(q, ct).ConfigureAwait(false);
                    absorb(suggest);
                }
                catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }
                catch { }

                if (!includeAllSources && hasGoodMatch()) return collected;

                // Tier 1b: Douban Rexxar search fallback (only when Suggest didn't hit and not blocked)
                if ((includeAllSources || !hasGoodMatch()) && JsonHelper.NowMs() > _doubanSearchBlockedUntil)
                {
                    try
                    {
                        var douban = await SearchDoubanAsync(q, ct).ConfigureAwait(false);
                        absorb(douban);
                    }
                    catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }
                    catch { }
                }

                // Tier 2: Maoyan (rate-limited + 406 backoff; used when Douban didn't find a strong match or user wants all poster choices)
                if ((includeAllSources || !hasGoodMatch()) && JsonHelper.NowMs() > _maoyanBlockedUntil)
                {
                    try
                    {
                        var maoyan = await SearchMaoyanAsync(q, ct).ConfigureAwait(false);
                        absorb(maoyan);
                    }
                    catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }
                    catch { }
                }

                CrossEnrichOriginalTitles(collected);
                if (!includeAllSources && hasGoodMatch()) return collected;

                // Tier 3: Wikidata English -> Douban ID (P4529) & Chinese title bridge
                if (!includeAllSources && (needCrossLangEnrich || collected.Count == 0))
                {
                    try
                    {
                        var wd = await SearchWikidataDoubanBridgeAsync(q, ct).ConfigureAwait(false);
                        absorb(wd);
                    }
                    catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }
                    catch { }
                    CrossEnrichOriginalTitles(collected);
                    if (hasGoodMatch()) return collected;
                }

                // Tier 4: IMDb Suggest (English posters + international fallback)
                if (includeAllSources || needCrossLangEnrich || collected.Count == 0)
                {
                    string imdbQ = q;
                    if (includeAllSources && MediaParser.HasCjk(q))
                    {
                        // Also query IMDb using the discovered English OriginalTitle so Chinese searches show English original posters too!
                        var withEn = collected.FirstOrDefault(delegate(MetaSearchResult r) { return !string.IsNullOrWhiteSpace(r.OriginalTitle) && !MediaParser.HasCjk(r.OriginalTitle); });
                        if (withEn != null) imdbQ = StripSeasonSuffix(withEn.OriginalTitle);
                    }
                    try
                    {
                        var imdb = await SearchImdbSuggestAsync(imdbQ, ct).ConfigureAwait(false);
                        absorb(imdb);
                    }
                    catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }
                    catch { }
                    if (!includeAllSources && hasGoodMatch()) return collected;
                }

                if (includeAllSources && collected.Count > 0) return collected;

                // Tier 5: WMDB fallback only if everything above produced zero results
                if (collected.Count == 0)
                {
                    try
                    {
                        var wmdb = await SearchWmdbAsync(q, ct).ConfigureAwait(false);
                        absorb(wmdb);
                    }
                    catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }
                    catch { }
                    CrossEnrichOriginalTitles(collected);
                }
            }
            return collected;
        }

        private static void CrossEnrichOriginalTitles(List<MetaSearchResult> list)
        {
            // Map (normTitle, year) and (normTitle) -> originalTitle from Maoyan/WMDB/Suggest
            var origByTitleYear = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var origByTitle = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var r in list)
            {
                if (string.IsNullOrWhiteSpace(r.OriginalTitle)) continue;
                string nt = MediaParser.NormalizeKey(StripSeasonSuffix(r.Title));
                if (nt.Length == 0) continue;
                if (r.Year.HasValue)
                {
                    string ty = nt + ":" + r.Year.Value;
                    if (!origByTitleYear.ContainsKey(ty)) origByTitleYear[ty] = r.OriginalTitle;
                }
                if (!origByTitle.ContainsKey(nt)) origByTitle[nt] = r.OriginalTitle;
            }

            foreach (var r in list)
            {
                if (!string.IsNullOrWhiteSpace(r.OriginalTitle)) continue;
                string nt = MediaParser.NormalizeKey(StripSeasonSuffix(r.Title));
                if (nt.Length == 0) continue;
                string found;
                if (r.Year.HasValue && origByTitleYear.TryGetValue(nt + ":" + r.Year.Value, out found))
                {
                    r.OriginalTitle = found;
                }
                else if (origByTitle.TryGetValue(nt, out found))
                {
                    r.OriginalTitle = found;
                }
            }
        }

        private async Task WaitDoubanSlotAsync(CancellationToken ct)
        {
            await _doubanGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                long wait = _lastDoubanAt + 320 - JsonHelper.NowMs();
                if (wait > 0) await Task.Delay((int)wait, ct).ConfigureAwait(false);
                _lastDoubanAt = JsonHelper.NowMs();
            }
            finally
            {
                _doubanGate.Release();
            }
        }

        private static string UpgradeDoubanPosterUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return "";
            return Regex.Replace(url, @"/h/\d+/", "/h/800/");
        }

        private async Task WaitMaoyanSlotAsync(CancellationToken ct)
        {
            await _maoyanGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                long wait = _lastMaoyanAt + 700 - JsonHelper.NowMs();
                if (wait > 0) await Task.Delay((int)wait, ct).ConfigureAwait(false);
                _lastMaoyanAt = JsonHelper.NowMs();
            }
            finally
            {
                _maoyanGate.Release();
            }
        }

        private async Task WaitWikidataSlotAsync(CancellationToken ct)
        {
            await _wikidataGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                long wait = _lastWikidataAt + 900 - JsonHelper.NowMs();
                if (wait > 0) await Task.Delay((int)wait, ct).ConfigureAwait(false);
                _lastWikidataAt = JsonHelper.NowMs();
            }
            finally
            {
                _wikidataGate.Release();
            }
        }

        private async Task<string> SendWikidataGetAsync(string url, CancellationToken ct)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                await WaitWikidataSlotAsync(ct).ConfigureAwait(false);
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", "RIALTO/1.0 (https://github.com/GeniusNefelibata/RIALTO; desktop cinema)");
                    req.Headers.TryAddWithoutValidation("Accept", "application/json");
                    using (var res = await _http.SendAsync(req, ct).ConfigureAwait(false))
                    {
                        int code = (int)res.StatusCode;
                        if (code == 429 || code == 503)
                        {
                            if (attempt == 0)
                            {
                                await Task.Delay(3200, ct).ConfigureAwait(false);
                                continue;
                            }
                            return "";
                        }
                        if (!res.IsSuccessStatusCode) return "";
                        return await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                    }
                }
            }
            return "";
        }

        private async Task<Tuple<string, string>> ResolveDoubanFromImdbViaWikidataAsync(string imdbId, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(imdbId) || !imdbId.StartsWith("tt", StringComparison.OrdinalIgnoreCase))
                return Tuple.Create("", "");
            try
            {
                string searchUrl = "https://www.wikidata.org/w/api.php?action=query&list=search&srsearch="
                    + Uri.EscapeDataString("haswbstatement:P345=" + imdbId) + "&srlimit=2&format=json";
                string sTxt = await SendWikidataGetAsync(searchUrl, ct).ConfigureAwait(false);
                if (string.IsNullOrEmpty(sTxt)) return Tuple.Create("", "");
                var sRoot = _json.DeserializeObject(sTxt) as Dictionary<string, object>;
                var qObj = JsonHelper.Dict(sRoot, "query");
                string qid = "";
                foreach (var o in JsonHelper.List(qObj, "search"))
                {
                    var it = o as Dictionary<string, object>;
                    string t = JsonHelper.Str(it, "title").Trim();
                    if (t.StartsWith("Q", StringComparison.OrdinalIgnoreCase)) { qid = t; break; }
                }
                if (string.IsNullOrEmpty(qid)) return Tuple.Create("", "");

                string entUrl = "https://www.wikidata.org/w/api.php?action=wbgetentities&ids="
                    + Uri.EscapeDataString(qid) + "&props=labels|claims&languages=zh-cn|zh-hans|zh|en&format=json";
                string eTxt = await SendWikidataGetAsync(entUrl, ct).ConfigureAwait(false);
                if (string.IsNullOrEmpty(eTxt)) return Tuple.Create("", "");
                var eRoot = _json.DeserializeObject(eTxt) as Dictionary<string, object>;
                var ent = JsonHelper.Dict(JsonHelper.Dict(eRoot, "entities"), qid);
                if (ent == null) return Tuple.Create("", "");

                var claims = JsonHelper.Dict(ent, "claims");
                var labels = JsonHelper.Dict(ent, "labels");
                string doubanId = ExtractWikidataStringClaim(claims, "P4529");
                string zhLabel = ExtractWikidataLabel(labels, "zh-cn");
                if (string.IsNullOrEmpty(zhLabel)) zhLabel = ExtractWikidataLabel(labels, "zh-hans");
                if (string.IsNullOrEmpty(zhLabel)) zhLabel = ExtractWikidataLabel(labels, "zh");
                return Tuple.Create(doubanId, zhLabel);
            }
            catch
            {
                return Tuple.Create("", "");
            }
        }

        private async Task EnrichImdbToDoubanAsync(MetaSearchResult r, CancellationToken ct)
        {
            if (r == null || r.Source != "imdb" || string.IsNullOrEmpty(r.Id)) return;
            string origEnTitle = !string.IsNullOrEmpty(r.OriginalTitle) ? r.OriginalTitle : r.Title;
            string imdbPoster = r.Img;
            string doubanId = "";
            string zhLabel = "";

            // 1. Try direct Douban Suggest by English title first (fast, no Wikidata call needed for Arrival/The Revenant/etc.)
            if (!string.IsNullOrEmpty(origEnTitle))
            {
                try
                {
                    var sug = await SearchDoubanSuggestAsync(origEnTitle, ct).ConfigureAwait(false);
                    var hit = PickMatchingSuggest(sug, origEnTitle, r.Year, r.IsTv);
                    if (hit != null) doubanId = hit.Id;
                }
                catch { }
            }

            // 2. Exact IMDb ID (P345) -> Wikidata -> Douban Subject ID (P4529) & Chinese title
            if (string.IsNullOrEmpty(doubanId))
            {
                var wd = await ResolveDoubanFromImdbViaWikidataAsync(r.Id, ct).ConfigureAwait(false);
                doubanId = wd.Item1;
                zhLabel = wd.Item2;
            }

            // 3. If Wikidata gave a Chinese title without P4529, query Douban Suggest by Chinese title
            if (string.IsNullOrEmpty(doubanId) && !string.IsNullOrEmpty(zhLabel))
            {
                try
                {
                    var sugZh = await SearchDoubanSuggestAsync(zhLabel, ct).ConfigureAwait(false);
                    var hitZh = PickMatchingSuggest(sugZh, zhLabel, r.Year, r.IsTv);
                    if (hitZh != null) doubanId = hitZh.Id;
                }
                catch { }
            }

            if (!string.IsNullOrEmpty(doubanId))
            {
                r.Source = "douban";
                r.Id = doubanId;
                r.OriginalTitle = origEnTitle;
                if (!string.IsNullOrEmpty(zhLabel)) r.Title = zhLabel;
                await EnrichDoubanDetailAsync(r, ct).ConfigureAwait(false);
                if (string.IsNullOrEmpty(r.OriginalTitle)) r.OriginalTitle = origEnTitle;
                if (string.IsNullOrEmpty(r.Img)) r.Img = imdbPoster;
                return;
            }

            // 4. Last fallback: Maoyan search by Chinese label (or English title)
            string mq = !string.IsNullOrEmpty(zhLabel) ? zhLabel : origEnTitle;
            if (!string.IsNullOrEmpty(mq) && JsonHelper.NowMs() > _maoyanBlockedUntil)
            {
                try
                {
                    var ml = await SearchMaoyanAsync(mq, ct).ConfigureAwait(false);
                    var mhit = PickMatchingSuggest(ml, origEnTitle, r.Year, r.IsTv);
                    if (mhit == null && !string.IsNullOrEmpty(zhLabel))
                        mhit = PickMatchingSuggest(ml, zhLabel, r.Year, r.IsTv);
                    if (mhit != null)
                    {
                        r.Source = "maoyan";
                        r.Id = mhit.Id;
                        r.Title = mhit.Title;
                        r.OriginalTitle = !string.IsNullOrEmpty(mhit.OriginalTitle) ? mhit.OriginalTitle : origEnTitle;
                        if (mhit.Rating > 0) r.Rating = mhit.Rating;
                        if (!string.IsNullOrEmpty(mhit.Img)) r.Img = mhit.Img;
                        await EnrichMaoyanDetailAsync(r, ct).ConfigureAwait(false);
                        if (string.IsNullOrEmpty(r.Img)) r.Img = imdbPoster;
                        return;
                    }
                }
                catch { }
            }

            if (!string.IsNullOrEmpty(zhLabel) && MediaParser.HasCjk(zhLabel))
            {
                r.Title = zhLabel;
                r.OriginalTitle = origEnTitle;
            }
        }

        private static MetaSearchResult PickMatchingSuggest(List<MetaSearchResult> list, string targetTitle, int? targetYear, bool isTv)
        {
            if (list == null || list.Count == 0) return null;
            MetaSearchResult best = null;
            double bestScore = 0;
            foreach (var c in list)
            {
                double sim = TitleSimilarity(targetTitle, "", c.Title, c.OriginalTitle);
                if (sim < 0.72) continue;
                if (targetYear.HasValue && c.Year.HasValue && Math.Abs(targetYear.Value - c.Year.Value) > 2) continue;
                double sc = sim * 100.0 + (c.IsTv == isTv ? 15.0 : -15.0);
                if (targetYear.HasValue && c.Year.HasValue)
                    sc += (targetYear.Value == c.Year.Value) ? 20.0 : 8.0;
                if (sc > bestScore)
                {
                    bestScore = sc;
                    best = c;
                }
            }
            return best;
        }

        private async Task<List<MetaSearchResult>> SearchDoubanSuggestAsync(string query, CancellationToken ct)
        {
            var outList = new List<MetaSearchResult>();
            if (string.IsNullOrWhiteSpace(query)) return outList;
            await WaitDoubanSlotAsync(ct).ConfigureAwait(false);
            string url = "https://movie.douban.com/j/subject_suggest?q=" + Uri.EscapeDataString(query);
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                req.Headers.TryAddWithoutValidation("User-Agent", QuarkClient.WEB_UA);
                req.Headers.TryAddWithoutValidation("Referer", "https://movie.douban.com/");
                req.Headers.TryAddWithoutValidation("Accept", "application/json");
                using (var res = await _http.SendAsync(req, ct).ConfigureAwait(false))
                {
                    if (!res.IsSuccessStatusCode) return outList;
                    string txt = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var arr = _json.DeserializeObject(txt) as object[];
                    if (arr == null) return outList;
                    foreach (var o in arr)
                    {
                        var it = o as Dictionary<string, object>;
                        if (it == null) continue;
                        string tt = JsonHelper.Str(it, "type");
                        if (tt != "movie" && tt != "tv") continue;
                        string id = JsonHelper.Str(it, "id").Trim();
                        string title = WebUtility.HtmlDecode(JsonHelper.Str(it, "title").Trim());
                        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(title)) continue;
                        string sub = WebUtility.HtmlDecode(JsonHelper.Str(it, "sub_title").Trim());
                        string ep = JsonHelper.Str(it, "episode").Trim();
                        int epCount = 0;
                        int.TryParse(ep, out epCount);
                        outList.Add(new MetaSearchResult
                        {
                            Id = id,
                            Title = title,
                            OriginalTitle = sub,
                            Year = JsonHelper.NullableInt(it, "year"),
                            Img = JsonHelper.Str(it, "img").Trim(),
                            IsTv = tt == "tv" || epCount > 0,
                            EpisodesCount = epCount,
                            Source = "douban"
                        });
                    }
                }
            }
            return outList;
        }

        private async Task<List<MetaSearchResult>> SearchWikidataDoubanBridgeAsync(string query, CancellationToken ct)
        {
            var outList = new List<MetaSearchResult>();
            if (string.IsNullOrWhiteSpace(query)) return outList;

            string searchUrl = "https://www.wikidata.org/w/api.php?action=wbsearchentities&search="
                + Uri.EscapeDataString(query) + "&language=en&format=json&limit=6";
            var qids = new List<string>();
            string sTxt = await SendWikidataGetAsync(searchUrl, ct).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(sTxt))
            {
                var root = _json.DeserializeObject(sTxt) as Dictionary<string, object>;
                foreach (var o in JsonHelper.List(root, "search"))
                {
                    var d = o as Dictionary<string, object>;
                    if (d == null) continue;
                    string qid = JsonHelper.Str(d, "id");
                    if (!string.IsNullOrEmpty(qid)) qids.Add(qid);
                }
            }
            if (qids.Count == 0) return outList;

            string entUrl = "https://www.wikidata.org/w/api.php?action=wbgetentities&ids="
                + Uri.EscapeDataString(string.Join("|", qids.ToArray()))
                + "&props=labels|claims&languages=zh-cn|zh-hans|zh|en&format=json";
            var zhTitlesToSearch = new List<string>();
            string eTxt = await SendWikidataGetAsync(entUrl, ct).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(eTxt))
            {
                var root = _json.DeserializeObject(eTxt) as Dictionary<string, object>;
                var entities = JsonHelper.Dict(root, "entities");
                if (entities == null) return outList;

                foreach (string qid in qids)
                {
                    var ent = JsonHelper.Dict(entities, qid);
                    if (ent == null) continue;
                    var claims = JsonHelper.Dict(ent, "claims");
                    if (claims == null) continue;

                    string doubanId = ExtractWikidataStringClaim(claims, "P4529");
                    string imdbId = ExtractWikidataStringClaim(claims, "P345");
                    bool hasMediaId = !string.IsNullOrEmpty(doubanId) || (!string.IsNullOrEmpty(imdbId) && imdbId.StartsWith("tt", StringComparison.OrdinalIgnoreCase));
                    if (!hasMediaId) continue;

                    var labels = JsonHelper.Dict(ent, "labels");
                    string enLabel = ExtractWikidataLabel(labels, "en");
                    string zhLabel = ExtractWikidataLabel(labels, "zh-cn");
                    if (string.IsNullOrEmpty(zhLabel)) zhLabel = ExtractWikidataLabel(labels, "zh-hans");
                    if (string.IsNullOrEmpty(zhLabel)) zhLabel = ExtractWikidataLabel(labels, "zh");

                    int? pubYear = ExtractWikidataYearClaim(claims, "P577");
                    if (!pubYear.HasValue) pubYear = ExtractWikidataYearClaim(claims, "P580");
                    bool isTv = HasWikidataEntityClaim(claims, "P31", "Q5398426") || HasWikidataEntityClaim(claims, "P31", "Q1259759");

                    if (!string.IsNullOrEmpty(doubanId))
                    {
                        outList.Add(new MetaSearchResult
                        {
                            Id = doubanId,
                            Title = !string.IsNullOrEmpty(zhLabel) ? zhLabel : enLabel,
                            OriginalTitle = enLabel,
                            Year = pubYear,
                            IsTv = isTv,
                            Source = "douban"
                        });
                    }
                    else if (!string.IsNullOrEmpty(zhLabel) && MediaParser.HasCjk(zhLabel) && zhTitlesToSearch.Count < 2)
                    {
                        zhTitlesToSearch.Add(zhLabel);
                    }
                }
            }

            foreach (var zt in zhTitlesToSearch)
            {
                try
                {
                    var sug = await SearchDoubanSuggestAsync(zt, ct).ConfigureAwait(false);
                    outList.AddRange(sug);
                }
                catch { }
            }
            return outList;
        }

        private static string ExtractWikidataLabel(Dictionary<string, object> labels, string lang)
        {
            if (labels == null) return "";
            var d = JsonHelper.Dict(labels, lang);
            return d != null ? JsonHelper.Str(d, "value").Trim() : "";
        }

        private static string ExtractWikidataStringClaim(Dictionary<string, object> claims, string prop)
        {
            foreach (var o in JsonHelper.List(claims, prop))
            {
                var c = o as Dictionary<string, object>;
                var ms = JsonHelper.Dict(c, "mainsnak");
                var dv = JsonHelper.Dict(ms, "datavalue");
                string val = JsonHelper.Str(dv, "value").Trim();
                if (!string.IsNullOrEmpty(val)) return val;
            }
            return "";
        }

        private static int? ExtractWikidataYearClaim(Dictionary<string, object> claims, string prop)
        {
            int? earliest = null;
            foreach (var o in JsonHelper.List(claims, prop))
            {
                var c = o as Dictionary<string, object>;
                var ms = JsonHelper.Dict(c, "mainsnak");
                var dv = JsonHelper.Dict(ms, "datavalue");
                var v = JsonHelper.Dict(dv, "value");
                string t = JsonHelper.Str(v, "time");
                Match m = Regex.Match(t, @"\+?(19\d{2}|20\d{2})");
                if (m.Success)
                {
                    int y = int.Parse(m.Groups[1].Value);
                    if (!earliest.HasValue || y < earliest.Value) earliest = y;
                }
            }
            return earliest;
        }

        private static bool HasWikidataEntityClaim(Dictionary<string, object> claims, string prop, string targetQid)
        {
            foreach (var o in JsonHelper.List(claims, prop))
            {
                var c = o as Dictionary<string, object>;
                var ms = JsonHelper.Dict(c, "mainsnak");
                var dv = JsonHelper.Dict(ms, "datavalue");
                var v = JsonHelper.Dict(dv, "value");
                if (string.Equals(JsonHelper.Str(v, "id"), targetQid, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private async Task<List<MetaSearchResult>> SearchImdbSuggestAsync(string query, CancellationToken ct)
        {
            var outList = new List<MetaSearchResult>();
            if (string.IsNullOrWhiteSpace(query)) return outList;
            string url = "https://v3.sg.media-imdb.com/suggestion/x/" + Uri.EscapeDataString(query) + ".json";
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                req.Headers.TryAddWithoutValidation("User-Agent", QuarkClient.WEB_UA);
                req.Headers.TryAddWithoutValidation("Accept", "application/json");
                using (var res = await _http.SendAsync(req, ct).ConfigureAwait(false))
                {
                    if (!res.IsSuccessStatusCode) return outList;
                    string txt = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var root = _json.DeserializeObject(txt) as Dictionary<string, object>;
                    foreach (var o in JsonHelper.List(root, "d"))
                    {
                        var it = o as Dictionary<string, object>;
                        if (it == null) continue;
                        string id = JsonHelper.Str(it, "id").Trim();
                        if (!id.StartsWith("tt", StringComparison.OrdinalIgnoreCase)) continue;
                        string qid = JsonHelper.Str(it, "qid").Trim();
                        if (qid != "movie" && qid != "tvSeries" && qid != "tvMiniSeries" && qid != "tvMovie" && qid != "tvSpecial" && qid != "short") continue;
                        string title = JsonHelper.Str(it, "l").Trim();
                        if (string.IsNullOrEmpty(title)) continue;
                        var imgObj = JsonHelper.Dict(it, "i");
                        string imgUrl = JsonHelper.Str(imgObj, "imageUrl").Trim();
                        if (!string.IsNullOrEmpty(imgUrl) && imgUrl.EndsWith("._V1_.jpg", StringComparison.OrdinalIgnoreCase))
                            imgUrl = imgUrl.Substring(0, imgUrl.Length - 9) + "._V1_SX600.jpg";

                        var r = new MetaSearchResult
                        {
                            Id = id,
                            Title = title,
                            OriginalTitle = title,
                            Year = JsonHelper.NullableInt(it, "y"),
                            Img = imgUrl,
                            IsTv = qid == "tvSeries" || qid == "tvMiniSeries",
                            Source = "imdb"
                        };
                        foreach (var a in JsonHelper.Str(it, "s").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                            if (r.Actors.Count < 6) r.Actors.Add(a.Trim());
                        outList.Add(r);
                    }
                }
            }
            return outList;
        }

        private async Task<List<MetaSearchResult>> SearchDoubanAsync(string query, CancellationToken ct)
        {
            var outList = new List<MetaSearchResult>();
            string url = "https://m.douban.com/rexxar/api/v2/search?q=" + Uri.EscapeDataString(query) + "&count=12";

            await WaitDoubanSlotAsync(ct).ConfigureAwait(false);
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                req.Headers.TryAddWithoutValidation("User-Agent", QuarkClient.WEB_UA);
                req.Headers.TryAddWithoutValidation("Referer", "https://m.douban.com/search/");
                req.Headers.TryAddWithoutValidation("Accept", "application/json");
                using (var res = await _http.SendAsync(req, ct).ConfigureAwait(false))
                {
                    int code = (int)res.StatusCode;
                    if (code == 403 || code == 429)
                    {
                        _doubanSearchBlockedUntil = JsonHelper.NowMs() + 30 * 60 * 1000;
                        return outList;
                    }
                    if (!res.IsSuccessStatusCode) return outList;

                    string txt = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var json = _json.DeserializeObject(txt) as Dictionary<string, object>;
                    var subj = JsonHelper.Dict(json, "subjects");
                    foreach (var o in JsonHelper.List(subj, "items"))
                    {
                        var it = o as Dictionary<string, object>;
                        if (it == null) continue;
                        string tt = JsonHelper.Str(it, "target_type");
                        if (tt != "movie" && tt != "tv") continue;
                        var target = JsonHelper.Dict(it, "target");
                        if (target == null) continue;
                        var rating = JsonHelper.Dict(target, "rating");
                        string rawCover = JsonHelper.Str(target, "cover_url");
                        var r = new MetaSearchResult
                        {
                            Id = JsonHelper.Str(target, "id"),
                            Title = JsonHelper.Str(target, "title"),
                            Year = JsonHelper.NullableInt(target, "year"),
                            Img = UpgradeDoubanPosterUrl(rawCover),
                            IsTv = tt == "tv",
                            Rating = JsonHelper.Double(rating, "value"),
                            RatingCount = JsonHelper.Int(rating, "count"),
                            EpisodesCount = JsonHelper.Int(target, "episodes_count"),
                            Source = "douban"
                        };
                        ParseCardSubtitle(JsonHelper.Str(target, "card_subtitle"), r);
                        outList.Add(r);
                    }
                }
            }
            return outList;
        }

        private async Task EnrichDoubanDetailAsync(MetaSearchResult r, CancellationToken ct)
        {
            if (r == null || r.Source != "douban" || string.IsNullOrEmpty(r.Id)) return;
            if (JsonHelper.NowMs() <= _doubanDetailBlockedUntil) return;
            try
            {
                string[] endpoints = r.IsTv ? new[] { "tv", "movie" } : new[] { "movie", "tv" };
                foreach (string endpoint in endpoints)
                {
                    await WaitDoubanSlotAsync(ct).ConfigureAwait(false);
                    string url = "https://m.douban.com/rexxar/api/v2/" + endpoint + "/" + Uri.EscapeDataString(r.Id);
                    using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        req.Headers.TryAddWithoutValidation("User-Agent", QuarkClient.WEB_UA);
                        req.Headers.TryAddWithoutValidation("Referer", "https://m.douban.com/movie/subject/" + r.Id + "/");
                        req.Headers.TryAddWithoutValidation("Accept", "application/json");
                        using (var res = await _http.SendAsync(req, ct).ConfigureAwait(false))
                        {
                            int code = (int)res.StatusCode;
                            if (code == 403 || code == 429)
                            {
                                _doubanDetailBlockedUntil = JsonHelper.NowMs() + 60 * 1000;
                                return;
                            }
                            if (code == 404) continue;
                            if (!res.IsSuccessStatusCode) return;

                            string txt = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                            var d = _json.DeserializeObject(txt) as Dictionary<string, object>;
                            if (d == null) return;

                            string title = JsonHelper.Str(d, "title").Trim();
                            if (!string.IsNullOrEmpty(title)) r.Title = title;

                            int? yr = JsonHelper.NullableInt(d, "year");
                            if (yr.HasValue) r.Year = yr;

                            if (JsonHelper.Bool(d, "is_tv") || JsonHelper.Str(d, "type") == "tv") r.IsTv = true;

                            var rating = JsonHelper.Dict(d, "rating");
                            double rv = JsonHelper.Double(rating, "value");
                            int rc = JsonHelper.Int(rating, "count");
                            if (rv > 0) r.Rating = rv;
                            if (rc > 0) r.RatingCount = rc;

                            string intro = JsonHelper.Str(d, "intro").Trim();
                            if (!string.IsNullOrEmpty(intro)) r.Intro = intro;

                            string orig = JsonHelper.Str(d, "original_title").Trim();
                            if (!string.IsNullOrEmpty(orig)) r.OriginalTitle = orig;

                            var pic = JsonHelper.Dict(d, "pic");
                            string largePic = JsonHelper.Str(pic, "large");
                            if (string.IsNullOrEmpty(largePic)) largePic = JsonHelper.Str(d, "cover_url");
                            if (!string.IsNullOrEmpty(largePic)) r.Img = largePic;

                            var genres = JsonHelper.StrList(d, "genres");
                            if (genres.Count > 0) r.Genres = genres;
                            var countries = JsonHelper.StrList(d, "countries");
                            if (countries.Count > 0) r.Countries = countries;
                            var durs = JsonHelper.StrList(d, "durations");
                            if (durs.Count > 0) r.Durations = durs;

                            int eps = JsonHelper.Int(d, "episodes_count");
                            if (eps > 0) r.EpisodesCount = eps;

                            var dirs = ExtractDoubanPeople(JsonHelper.List(d, "directors"), 5);
                            if (dirs.Count > 0) r.Directors = dirs;
                            var acts = ExtractDoubanPeople(JsonHelper.List(d, "actors"), 12);
                            if (acts.Count > 0) r.Actors = acts;
                            return;
                        }
                    }
                }
            }
            catch { }
        }

        private static List<string> ExtractDoubanPeople(List<object> arr, int max)
        {
            var outList = new List<string>();
            foreach (var o in arr)
            {
                var d = o as Dictionary<string, object>;
                if (d == null) continue;
                string name = JsonHelper.Str(d, "name").Trim();
                if (name.Length > 0 && outList.Count < max) outList.Add(name);
            }
            return outList;
        }

        private async Task<List<MetaSearchResult>> SearchMaoyanAsync(string query, CancellationToken ct)
        {
            var outList = new List<MetaSearchResult>();
            if (JsonHelper.NowMs() <= _maoyanBlockedUntil) return outList;
            await WaitMaoyanSlotAsync(ct).ConfigureAwait(false);
            string url = "https://m.maoyan.com/ajax/search?kw=" + Uri.EscapeDataString(query) + "&cityId=1&stype=-1";
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                req.Headers.TryAddWithoutValidation("User-Agent", QuarkClient.WEB_UA);
                req.Headers.TryAddWithoutValidation("Referer", "https://m.maoyan.com/");
                req.Headers.TryAddWithoutValidation("Accept", "application/json");
                using (var res = await _http.SendAsync(req, ct).ConfigureAwait(false))
                {
                    if (!res.IsSuccessStatusCode) return outList;
                    string txt = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (txt.Contains("verifyPageUrl") || txt.Contains("\"code\":406"))
                    {
                        _maoyanBlockedUntil = JsonHelper.NowMs() + 60 * 1000;
                        return outList;
                    }
                    var json = _json.DeserializeObject(txt) as Dictionary<string, object>;
                    var movies = JsonHelper.Dict(json, "movies");
                    foreach (var o in JsonHelper.List(movies, "list"))
                    {
                        var m = o as Dictionary<string, object>;
                        if (m == null) continue;
                        string nm = JsonHelper.Str(m, "nm").Trim();
                        if (string.IsNullOrEmpty(nm)) continue;

                        string img = JsonHelper.Str(m, "img").Replace("/w.h/", "/464.644/");
                        int? yr = null;
                        string rt = JsonHelper.Str(m, "rt", JsonHelper.Str(m, "pubDesc"));
                        Match ym = Regex.Match(rt, @"(19|20)\d{2}");
                        if (ym.Success) yr = int.Parse(ym.Value);

                        int dur = JsonHelper.Int(m, "dur");
                        string pubDesc = JsonHelper.Str(m, "pubDesc");
                        bool isTv = pubDesc.Contains("开播") || JsonHelper.Int(m, "type") == 2 || Regex.IsMatch(nm, @"第[一二三四五六七八九十\d]+季");

                        var r = new MetaSearchResult
                        {
                            Id = "my_" + JsonHelper.Str(m, "id"),
                            Title = nm,
                            OriginalTitle = JsonHelper.Str(m, "enm"),
                            Year = yr,
                            Img = img,
                            IsTv = isTv,
                            Rating = JsonHelper.Double(m, "sc"),
                            Source = "maoyan"
                        };
                        if (dur > 0) r.Durations.Add(dur + "分钟");
                        foreach (var g in JsonHelper.Str(m, "cat").Split(new[] { ',', '，', '/' }, StringSplitOptions.RemoveEmptyEntries))
                            r.Genres.Add(g.Trim());
                        string srcCountry = JsonHelper.Str(m, "src").Trim();
                        string countryRaw = !string.IsNullOrEmpty(srcCountry) ? srcCountry : JsonHelper.Str(m, "fra");
                        foreach (var c in countryRaw.Split(new[] { ',', '，', '/' }, StringSplitOptions.RemoveEmptyEntries))
                            if (r.Countries.Count < 4) r.Countries.Add(c.Trim());
                        foreach (var d in JsonHelper.Str(m, "dir").Split(new[] { ',', '，', '/' }, StringSplitOptions.RemoveEmptyEntries))
                            if (r.Directors.Count < 5) r.Directors.Add(d.Trim());
                        foreach (var a in JsonHelper.Str(m, "star").Split(new[] { ',', '，', '/' }, StringSplitOptions.RemoveEmptyEntries))
                            if (r.Actors.Count < 10) r.Actors.Add(a.Trim());
                        outList.Add(r);
                    }
                }
            }
            return outList;
        }

        private async Task EnrichMaoyanDetailAsync(MetaSearchResult r, CancellationToken ct)
        {
            if (r == null || r.Source != "maoyan" || string.IsNullOrEmpty(r.Id)) return;
            if (JsonHelper.NowMs() <= _maoyanBlockedUntil) return;
            string movieId = r.Id.StartsWith("my_", StringComparison.OrdinalIgnoreCase) ? r.Id.Substring(3) : r.Id;
            if (string.IsNullOrEmpty(movieId)) return;
            try
            {
                await WaitMaoyanSlotAsync(ct).ConfigureAwait(false);
                string url = "https://m.maoyan.com/ajax/detailmovie?movieId=" + Uri.EscapeDataString(movieId);
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", QuarkClient.WEB_UA);
                    req.Headers.TryAddWithoutValidation("Referer", "https://m.maoyan.com/");
                    req.Headers.TryAddWithoutValidation("Accept", "application/json");
                    using (var res = await _http.SendAsync(req, ct).ConfigureAwait(false))
                    {
                        if (!res.IsSuccessStatusCode) return;
                        string txt = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (txt.Contains("verifyPageUrl") || txt.Contains("\"code\":406"))
                        {
                            _maoyanBlockedUntil = JsonHelper.NowMs() + 60 * 1000;
                            return;
                        }
                        var root = _json.DeserializeObject(txt) as Dictionary<string, object>;
                        var dm = JsonHelper.Dict(root, "detailMovie");
                        if (dm == null) return;

                        string dra = JsonHelper.Str(dm, "dra").Trim();
                        if (!string.IsNullOrEmpty(dra)) r.Intro = dra;

                        string enm = JsonHelper.Str(dm, "enm").Trim();
                        if (!string.IsNullOrEmpty(enm) && string.IsNullOrEmpty(r.OriginalTitle)) r.OriginalTitle = enm;

                        string src = JsonHelper.Str(dm, "src").Trim();
                        if (!string.IsNullOrEmpty(src))
                        {
                            var cl = new List<string>();
                            foreach (var c in src.Split(new[] { ',', '，', '/' }, StringSplitOptions.RemoveEmptyEntries))
                                if (cl.Count < 4) cl.Add(c.Trim());
                            if (cl.Count > 0) r.Countries = cl;
                        }

                        int snum = JsonHelper.Int(dm, "snum");
                        if (snum > 0) r.RatingCount = snum;

                        int eps = JsonHelper.Int(dm, "episodes");
                        if (eps > 0) r.EpisodesCount = eps;

                        int dur = JsonHelper.Int(dm, "dur");
                        if (dur > 0 && r.Durations.Count == 0) r.Durations.Add(dur + "分钟");

                        string cat = JsonHelper.Str(dm, "cat").Trim();
                        if (!string.IsNullOrEmpty(cat))
                        {
                            var gl = new List<string>();
                            foreach (var g in cat.Split(new[] { ',', '，', '/' }, StringSplitOptions.RemoveEmptyEntries))
                                gl.Add(g.Trim());
                            if (gl.Count > 0) r.Genres = gl;
                        }

                        string dir = JsonHelper.Str(dm, "dir").Trim();
                        if (!string.IsNullOrEmpty(dir))
                        {
                            var dl = new List<string>();
                            foreach (var d in dir.Split(new[] { ',', '，', '/' }, StringSplitOptions.RemoveEmptyEntries))
                                if (dl.Count < 5) dl.Add(d.Trim());
                            if (dl.Count > 0) r.Directors = dl;
                        }

                        string star = JsonHelper.Str(dm, "star").Trim();
                        if (!string.IsNullOrEmpty(star))
                        {
                            var al = new List<string>();
                            foreach (var a in star.Split(new[] { ',', '，', '/' }, StringSplitOptions.RemoveEmptyEntries))
                                if (al.Count < 10) al.Add(a.Trim());
                            if (al.Count > 0) r.Actors = al;
                        }
                    }
                }
            }
            catch { }
        }

        public async Task EnrichDetailAsync(MetaSearchResult r, CancellationToken ct = default(CancellationToken))
        {
            if (r == null) return;
            if (r.Source == "douban")
                await EnrichDoubanDetailAsync(r, ct).ConfigureAwait(false);
            else if (r.Source == "maoyan")
                await EnrichMaoyanDetailAsync(r, ct).ConfigureAwait(false);
            else if (r.Source == "imdb")
                await EnrichImdbToDoubanAsync(r, ct).ConfigureAwait(false);
        }

        public static bool IsChineseOrigin(List<string> countries, string originalTitle, string title)
        {
            if (countries != null && countries.Count > 0)
            {
                string first = (countries[0] ?? "").Trim();
                string[] parts = first.Split(new[] { ',', '，', '/' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 0)
                {
                    string c0 = parts[0].Trim();
                    if (c0 == "中国大陆" || c0 == "中国" || c0 == "中国香港" || c0 == "香港" || c0 == "中国台湾" || c0 == "台湾"
                        || string.Equals(c0, "China", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(c0, "Hong Kong", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(c0, "Taiwan", StringComparison.OrdinalIgnoreCase))
                        return true;
                    return false;
                }
            }
            if (string.IsNullOrWhiteSpace(originalTitle) || MediaParser.HasCjk(originalTitle))
                return true;
            return false;
        }

        public async Task<Tuple<string, string>> TryFetchOverseasEnglishPosterAsync(string originalTitle, int? year, bool isTv, CancellationToken ct)
        {
            string cleanOrig = StripSeasonSuffix(originalTitle ?? "").Trim();
            if (string.IsNullOrEmpty(cleanOrig) || MediaParser.HasCjk(cleanOrig)) return null;
            try
            {
                var list = await SearchImdbSuggestAsync(cleanOrig, ct).ConfigureAwait(false);
                var best = PickBestImdbPosterCandidate(list, cleanOrig, year, isTv);
                if (best == null && year.HasValue && cleanOrig.Length <= 10)
                {
                    var listWithYear = await SearchImdbSuggestAsync(cleanOrig + " " + year.Value, ct).ConfigureAwait(false);
                    best = PickBestImdbPosterCandidate(listWithYear, cleanOrig, year, isTv);
                }
                if (best != null) return Tuple.Create(best.Id, best.Img);
            }
            catch { }
            return null;
        }

        private static MetaSearchResult PickBestImdbPosterCandidate(List<MetaSearchResult> list, string cleanOrig, int? year, bool isTv)
        {
            if (list == null || list.Count == 0) return null;
            MetaSearchResult best = null;
            double bestScore = -1;
            foreach (var c in list)
            {
                if (string.IsNullOrEmpty(c.Img)) continue;
                double sim = TitleSimilarity(cleanOrig, "", c.Title, c.OriginalTitle);
                if (sim < 0.72) continue;
                if (year.HasValue && c.Year.HasValue)
                {
                    int diff = Math.Abs(year.Value - c.Year.Value);
                    int maxDiff = isTv ? 4 : (sim >= 0.95 ? 5 : 2);
                    if (diff > maxDiff) continue;
                }
                double sc = sim * 100.0 + (c.IsTv == isTv ? 20.0 : -15.0);
                if (year.HasValue && c.Year.HasValue)
                    sc += Math.Max(0, 15 - Math.Abs(year.Value - c.Year.Value) * 3);
                if (sc > bestScore)
                {
                    bestScore = sc;
                    best = c;
                }
            }
            return best;
        }

        private static string EnPosterCooldownKey(MediaItem item)
        {
            if (item == null || item.Meta == null) return "";
            return "en:" + (item.Meta.OriginalTitle ?? "") + "|" + (item.Meta.Year ?? item.Year ?? 0);
        }

        private static string AutoMatchCooldownKey(MediaItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.Key)) return "";
            return "match:" + item.Key;
        }

        public bool HasOverseasPosterFailed(MediaItem item)
        {
            string k = EnPosterCooldownKey(item);
            if (string.IsNullOrEmpty(k)) return false;
            long until;
            lock (_cooldownLock)
            {
                return _failedCooldowns.TryGetValue(k, out until) && until > JsonHelper.NowMs();
            }
        }

        public void MarkOverseasPosterFailed(MediaItem item)
        {
            string k = EnPosterCooldownKey(item);
            if (string.IsNullOrEmpty(k)) return;
            MarkOverseasPosterFailedKey(k);
        }

        private void MarkOverseasPosterFailedKey(string k)
        {
            if (string.IsNullOrEmpty(k)) return;
            Dictionary<string, long> snap;
            lock (_cooldownLock)
            {
                _failedCooldowns[k] = JsonHelper.NowMs() + 7L * 24 * 3600 * 1000;
                snap = new Dictionary<string, long>(_failedCooldowns, StringComparer.OrdinalIgnoreCase);
            }
            _store.SaveMetaCooldowns(snap);
        }

        public bool HasAutoMatchFailed(MediaItem item)
        {
            string k = AutoMatchCooldownKey(item);
            if (string.IsNullOrEmpty(k)) return false;
            long until;
            lock (_cooldownLock)
            {
                return _failedCooldowns.TryGetValue(k, out until) && until > JsonHelper.NowMs();
            }
        }

        public void MarkAutoMatchFailed(MediaItem item)
        {
            string k = AutoMatchCooldownKey(item);
            if (string.IsNullOrEmpty(k)) return;
            Dictionary<string, long> snap;
            lock (_cooldownLock)
            {
                _failedCooldowns[k] = JsonHelper.NowMs() + 24L * 3600 * 1000;
                snap = new Dictionary<string, long>(_failedCooldowns, StringComparer.OrdinalIgnoreCase);
            }
            _store.SaveMetaCooldowns(snap);
        }

        public void ClearFailedCooldown(MediaItem item)
        {
            if (item == null) return;
            bool changed = false;
            Dictionary<string, long> snap = null;
            lock (_cooldownLock)
            {
                string k1 = EnPosterCooldownKey(item);
                string k2 = AutoMatchCooldownKey(item);
                if (!string.IsNullOrEmpty(k1) && _failedCooldowns.Remove(k1)) changed = true;
                if (!string.IsNullOrEmpty(k2) && _failedCooldowns.Remove(k2)) changed = true;
                if (changed) snap = new Dictionary<string, long>(_failedCooldowns, StringComparer.OrdinalIgnoreCase);
            }
            if (changed) _store.SaveMetaCooldowns(snap);
        }

        public void ClearAllFailedCooldowns()
        {
            Dictionary<string, long> snap;
            lock (_cooldownLock)
            {
                if (_failedCooldowns.Count == 0) return;
                _failedCooldowns.Clear();
                snap = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            }
            _store.SaveMetaCooldowns(snap);
        }

        public static bool NeedsOverseasEnglishPoster(MediaItem x)
        {
            if (x == null || x.Meta == null) return false;
            if (x.ManualLocked) return false;
            string cov = x.Cover ?? "";
            if (cov.StartsWith("/covers/en_", StringComparison.OrdinalIgnoreCase)
                || cov.StartsWith("/covers/man_", StringComparison.OrdinalIgnoreCase)
                || cov.StartsWith("/covers/custom_", StringComparison.OrdinalIgnoreCase))
                return false;
            if (IsChineseOrigin(x.Meta.Countries, x.Meta.OriginalTitle, x.Meta.Title)) return false;
            string orig = StripSeasonSuffix(x.Meta.OriginalTitle ?? "").Trim();
            if (string.IsNullOrEmpty(orig) || MediaParser.HasCjk(orig)) return false;
            return true;
        }

        public async Task<bool> EnrichExistingMetaAsync(MediaItem item, CancellationToken ct = default(CancellationToken))
        {
            if (item == null || item.Meta == null || string.IsNullOrEmpty(item.Meta.DoubanId)) return false;
            string src = item.Meta.Source;
            if (string.IsNullOrEmpty(src))
            {
                if (item.Meta.DoubanId.StartsWith("my_", StringComparison.OrdinalIgnoreCase)) src = "maoyan";
                else if (item.Meta.DoubanId.StartsWith("tt", StringComparison.OrdinalIgnoreCase)) src = "imdb";
                else src = "douban";
            }

            var r = new MetaSearchResult
            {
                Id = item.Meta.DoubanId,
                Title = item.Meta.Title,
                OriginalTitle = item.Meta.OriginalTitle,
                Year = item.Meta.Year,
                Img = item.Meta.CoverUrl,
                IsTv = item.Meta.IsTv,
                Rating = item.Meta.Rating,
                RatingCount = item.Meta.RatingCount,
                EpisodesCount = item.Meta.EpisodesCount,
                Intro = item.Meta.Intro,
                Source = src,
                Genres = new List<string>(item.Meta.Genres),
                Countries = new List<string>(item.Meta.Countries),
                Directors = new List<string>(item.Meta.Directors),
                Actors = new List<string>(item.Meta.Actors),
                Durations = new List<string>(item.Meta.Durations)
            };

            string prevIntro = item.Meta.Intro ?? "";
            string prevTitle = item.Title ?? "";
            string prevSource = src;
            string prevImg = item.Meta.CoverUrl ?? "";
            int prevCountries = item.Meta.Countries != null ? item.Meta.Countries.Count : 0;

            bool needRemoteDetail = src == "imdb"
                || string.IsNullOrWhiteSpace(prevIntro)
                || item.Meta.Rating <= 0
                || prevCountries == 0
                || prevCountries > 4
                || string.IsNullOrWhiteSpace(item.Meta.OriginalTitle);
            if (needRemoteDetail)
            {
                await EnrichDetailAsync(r, ct).ConfigureAwait(false);
            }

            bool changed = false;
            if (r.Source != prevSource)
            {
                item.Meta.Source = r.Source;
                item.Meta.DoubanId = r.Id;
                changed = true;
            }
            if (!string.IsNullOrWhiteSpace(r.Title))
            {
                var seasons = new HashSet<int>();
                if (item.Files != null)
                    foreach (var f in item.Files) if (f.Season.HasValue) seasons.Add(f.Season.Value);
                string dispTitle = (item.Kind == "tv" && seasons.Count >= 2) ? StripSeasonSuffix(r.Title) : r.Title;
                if (string.IsNullOrWhiteSpace(dispTitle)) dispTitle = r.Title;
                item.Meta.Title = r.Title;
                if (!item.ManualLocked && dispTitle != prevTitle)
                {
                    item.Title = dispTitle;
                    changed = true;
                }
            }
            if (!string.IsNullOrWhiteSpace(r.Intro) && string.IsNullOrWhiteSpace(item.Meta.Intro))
            {
                item.Meta.Intro = r.Intro;
                item.Meta.DetailLoaded = true;
                changed = true;
            }
            if (r.Countries.Count > 0 && (prevCountries == 0 || prevCountries > 4))
            {
                item.Meta.Countries = new List<string>(r.Countries);
                changed = true;
            }
            if (r.Rating > 0 && item.Meta.Rating <= 0) { item.Meta.Rating = r.Rating; changed = true; }
            if (r.RatingCount > 0 && item.Meta.RatingCount == 0) { item.Meta.RatingCount = r.RatingCount; changed = true; }
            if (r.EpisodesCount > 0 && item.Meta.EpisodesCount == 0) { item.Meta.EpisodesCount = r.EpisodesCount; changed = true; }
            if (r.Genres.Count > 0) item.Meta.Genres = new List<string>(r.Genres);
            if (r.Directors.Count > 0) item.Meta.Directors = new List<string>(r.Directors);
            if (r.Actors.Count > 0) item.Meta.Actors = new List<string>(r.Actors);
            if (r.Durations.Count > 0 && item.Meta.Durations.Count == 0) item.Meta.Durations = new List<string>(r.Durations);
            if (!string.IsNullOrEmpty(r.OriginalTitle) && string.IsNullOrEmpty(item.Meta.OriginalTitle)) { item.Meta.OriginalTitle = r.OriginalTitle; changed = true; }

            // Prefer original English poster for overseas movies/shows; never overwrite a ManualLocked poster
            if (!item.ManualLocked && NeedsOverseasEnglishPoster(item))
            {
                bool gotEnPoster = false;
                var enPoster = await TryFetchOverseasEnglishPosterAsync(item.Meta.OriginalTitle, item.Meta.Year ?? item.Year, item.Meta.IsTv || item.Kind == "tv", ct).ConfigureAwait(false);
                if (enPoster != null && !string.IsNullOrEmpty(enPoster.Item2))
                {
                    string localEn = await DownloadCoverAsync("en_" + enPoster.Item1, enPoster.Item2, ct).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(localEn))
                    {
                        item.Meta.CoverUrl = enPoster.Item2;
                        item.Meta.CoverRemote = enPoster.Item2;
                        item.Meta.Cover = "/covers/" + Path.GetFileName(localEn);
                        item.Cover = item.Meta.Cover;
                        item.CoverRemote = enPoster.Item2;
                        changed = true;
                        gotEnPoster = true;
                    }
                }
                if (!gotEnPoster)
                {
                    MarkOverseasPosterFailed(item);
                }
            }
            else if (!item.ManualLocked && !string.IsNullOrEmpty(r.Img)
                && (r.Img != prevImg || string.IsNullOrEmpty(_store.ResolveCoverLocalPath(item)))
                && !(item.Cover ?? "").StartsWith("/covers/en_", StringComparison.OrdinalIgnoreCase))
            {
                string localCover = await DownloadCoverAsync(r.Id, r.Img, ct).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(localCover))
                {
                    item.Meta.CoverUrl = r.Img;
                    item.Meta.CoverRemote = r.Img;
                    item.Meta.Cover = "/covers/" + Path.GetFileName(localCover);
                    item.Cover = item.Meta.Cover;
                    item.CoverRemote = r.Img;
                    changed = true;
                }
            }

            if (changed) item.UpdatedAt = JsonHelper.NowMs();
            return changed;
        }

        private static void ParseCardSubtitle(string card, MetaSearchResult r)
        {
            if (string.IsNullOrWhiteSpace(card)) return;
            var parts = card.Split(new[] { " / " }, StringSplitOptions.None);
            if (parts.Length > 0)
                foreach (var x in parts[0].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) r.Countries.Add(x);
            if (parts.Length > 1)
                foreach (var x in parts[1].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) r.Genres.Add(x);
            if (parts.Length > 2)
                foreach (var x in parts[2].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) r.Directors.Add(x);
            if (parts.Length > 3)
                foreach (var x in parts[3].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) r.Actors.Add(x);
        }

        private async Task<List<MetaSearchResult>> SearchWmdbAsync(string query, CancellationToken ct)
        {
            await _wmdbGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                long wait = _lastWmdbAt > 0 ? (_lastWmdbAt + 5000 - JsonHelper.NowMs()) : 0;
                if (wait > 0) await Task.Delay((int)wait, ct).ConfigureAwait(false);
                _lastWmdbAt = JsonHelper.NowMs();
            }
            finally
            {
                _wmdbGate.Release();
            }

            var outList = new List<MetaSearchResult>();
            string url = "https://api.wmdb.tv/api/v1/movie/search?q=" + Uri.EscapeDataString(query) + "&limit=8";
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                req.Headers.TryAddWithoutValidation("User-Agent", QuarkClient.WEB_UA);
                req.Headers.TryAddWithoutValidation("Referer", "https://wmdb.tv/");
                using (var res = await _http.SendAsync(req, ct).ConfigureAwait(false))
                {
                    if (!res.IsSuccessStatusCode) return outList;
                    string txt = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                    object parsed = _json.DeserializeObject(txt);
                    var itemsArr = new List<object>();
                    if (parsed is object[]) itemsArr.AddRange((object[])parsed);
                    else if (parsed is Dictionary<string, object>)
                        itemsArr.AddRange(JsonHelper.List(parsed as Dictionary<string, object>, "data"));

                    foreach (var o in itemsArr)
                    {
                        var it = o as Dictionary<string, object>;
                        if (it == null) continue;
                        var dataList = JsonHelper.List(it, "data");
                        var data = dataList.Count > 0 ? dataList[0] as Dictionary<string, object> : null;
                        if (data == null) continue;

                        int? yr = null;
                        var ym = Regex.Match(JsonHelper.Str(it, "year"), @"(19|20)\d{2}");
                        if (ym.Success) yr = int.Parse(ym.Value);

                        int dur = JsonHelper.Int(it, "duration");
                        var r = new MetaSearchResult
                        {
                            Id = JsonHelper.Str(it, "doubanId", JsonHelper.Str(it, "imdbId")),
                            Title = JsonHelper.Str(data, "name", JsonHelper.Str(it, "originalName")),
                            OriginalTitle = JsonHelper.Str(it, "originalName"),
                            Year = yr,
                            Img = JsonHelper.Str(data, "poster"),
                            IsTv = JsonHelper.Str(it, "type") == "TVSeries",
                            Rating = JsonHelper.Double(it, "doubanRating"),
                            RatingCount = JsonHelper.Int(it, "doubanVotes"),
                            EpisodesCount = JsonHelper.Int(it, "episodes"),
                            Intro = JsonHelper.Str(data, "description").Trim(),
                            Source = "wmdb"
                        };
                        if (dur > 0) r.Durations.Add((int)Math.Round(dur / 60.0) + "分钟");
                        foreach (var g in JsonHelper.Str(data, "genre").Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))
                            r.Genres.Add(g.Trim());
                        foreach (var c in JsonHelper.Str(data, "country").Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))
                            r.Countries.Add(c.Trim());
                        foreach (var name in FlattenWmdbNames(JsonHelper.List(it, "director"))) r.Directors.Add(name);
                        foreach (var name in FlattenWmdbNames(JsonHelper.List(it, "actor"))) r.Actors.Add(name);
                        outList.Add(r);
                    }
                }
            }
            return outList;
        }

        private static List<string> FlattenWmdbNames(List<object> entries)
        {
            var r = new List<string>();
            foreach (var o in entries)
            {
                var d = o as Dictionary<string, object>;
                if (d == null) continue;
                foreach (var inner in JsonHelper.List(d, "data"))
                {
                    string name = JsonHelper.Str(inner as Dictionary<string, object>, "name");
                    if (name.Length > 0 && r.Count < 14) r.Add(name);
                }
            }
            return r;
        }

        public static double TitleSimilarity(string localTitle, string altTitle, string candTitle, string candOrig)
        {
            var localVars = new List<string>();
            string l1 = StripSeasonSuffix(localTitle);
            string l2 = StripSeasonSuffix(altTitle);
            if (l1.Length > 0) localVars.Add(l1);
            if (l2.Length > 0 && l2 != l1) localVars.Add(l2);

            var candVars = new List<string>();
            string c1 = StripSeasonSuffix(candTitle);
            string c2 = StripSeasonSuffix(candOrig);
            if (c1.Length > 0) candVars.Add(c1);
            if (c2.Length > 0 && c2 != c1) candVars.Add(c2);

            double best = 0;
            foreach (var a in localVars)
            {
                foreach (var b in candVars)
                {
                    double s = PairSimilarity(a, b);
                    if (s > best) best = s;
                }
            }
            return best;
        }

        private static double PairSimilarity(string aRaw, string bRaw)
        {
            string a = MediaParser.NormalizeKey(aRaw);
            string b = MediaParser.NormalizeKey(bRaw);
            if (a.Length == 0 || b.Length == 0) return 0;
            if (a == b) return 1.0;

            if (a.Contains(b) || b.Contains(a))
            {
                double ratio = (double)Math.Min(a.Length, b.Length) / Math.Max(a.Length, b.Length);
                return 0.62 + 0.35 * ratio;
            }

            if (MediaParser.HasCjk(a) && MediaParser.HasCjk(b))
            {
                string sh = a.Length <= b.Length ? a : b;
                string lo = a.Length <= b.Length ? b : a;
                if (sh.Length >= 3 && IsSubsequence(sh, lo))
                {
                    double ratio = (double)sh.Length / lo.Length;
                    if (ratio >= 0.45) return 0.55 + 0.35 * ratio;
                }
                return DiceBigram(a, b);
            }

            var stop = new HashSet<string> { "the", "a", "an", "of", "in", "on", "to", "and", "or", "at", "for" };
            var wa = new HashSet<string>();
            foreach (Match m in Regex.Matches((aRaw ?? "").ToLowerInvariant(), @"[a-z0-9]+"))
                if (!stop.Contains(m.Value)) wa.Add(m.Value);
            var wb = new HashSet<string>();
            foreach (Match m in Regex.Matches((bRaw ?? "").ToLowerInvariant(), @"[a-z0-9]+"))
                if (!stop.Contains(m.Value)) wb.Add(m.Value);
            if (wa.Count == 0 || wb.Count == 0) return DiceBigram(a, b);

            int inter = 0;
            foreach (var w in wa) if (wb.Contains(w)) inter++;
            int union = wa.Count + wb.Count - inter;
            return union > 0 ? (double)inter / union : 0;
        }

        private static bool IsSubsequence(string sh, string lo)
        {
            int i = 0;
            for (int j = 0; j < lo.Length && i < sh.Length; j++)
                if (lo[j] == sh[i]) i++;
            return i == sh.Length;
        }

        private static double DiceBigram(string a, string b)
        {
            if (a.Length < 2 || b.Length < 2) return a == b ? 1.0 : 0.0;
            var map = new Dictionary<string, int>();
            for (int i = 0; i < a.Length - 1; i++)
            {
                string g = a.Substring(i, 2);
                int c;
                map.TryGetValue(g, out c);
                map[g] = c + 1;
            }
            int overlap = 0;
            for (int i = 0; i < b.Length - 1; i++)
            {
                string g = b.Substring(i, 2);
                int c;
                if (map.TryGetValue(g, out c) && c > 0)
                {
                    overlap++;
                    map[g] = c - 1;
                }
            }
            return (2.0 * overlap) / ((a.Length - 1) + (b.Length - 1));
        }

        public static string StripSeasonSuffix(string s)
        {
            return Regex.Replace((s ?? "").Trim(), @"[\s·:：\-]*(?:第\s*(?:\d{1,2}|[一二三四五六七八九十]+)\s*季|Season\s*\d{1,2}|S0?\d{1,2})$", "", RegexOptions.IgnoreCase).Trim();
        }

        public static bool IsMetaConsistentWithLocal(MediaItem item, MediaMeta meta)
        {
            if (item == null || meta == null) return false;
            string local = !string.IsNullOrWhiteSpace(item.RawTitle) ? item.RawTitle : item.Title;
            if (MediaParser.HasCjk(local) && !MediaParser.HasCjk(meta.Title))
            {
                double enSim = !string.IsNullOrEmpty(item.AltTitle) ? PairSimilarity(item.AltTitle, meta.Title) : 0;
                if (enSim < 0.80) return false;
            }

            double sim = TitleSimilarity(local, item.AltTitle, meta.Title, meta.OriginalTitle);
            foreach (var dv in TitleDeobfuscator.GetDeobfuscatedVariants(local))
            {
                double dsim = TitleSimilarity(dv, item.AltTitle, meta.Title, meta.OriginalTitle);
                if (dsim > sim) sim = dsim;
            }
            if (sim < 0.42)
            {
                // Allow verified masked Quark titles (e.g. 是A首A / 玉艹名cha骨 -> 玉茗茶骨)
                int maskAnchors;
                bool yearOk = !item.Year.HasValue || !meta.Year.HasValue || Math.Abs(item.Year.Value - meta.Year.Value) <= 2;
                bool maskOk = MatchesWildcardMask(local, meta.Title, out maskAnchors)
                    && ((maskAnchors >= 3 && yearOk) || (item.Year.HasValue && meta.Year.HasValue && Math.Abs(item.Year.Value - meta.Year.Value) <= 2));
                if (!maskOk) return false;
                sim = 0.84;
            }

            // Purge stale remake/adaptation mismatches (e.g. 钢之炼金术师 2003 wrongly holding 钢之炼金术师FA 2009!)
            if (item.Year.HasValue && meta.Year.HasValue && Math.Abs(item.Year.Value - meta.Year.Value) >= 5 && sim < 0.96)
                return false;
            return true;
        }

        private static double EffectiveSimilarity(MediaItem item, MetaSearchResult c, bool hasConsensus)
        {
            string local = !string.IsNullOrWhiteSpace(item.RawTitle) ? item.RawTitle : item.Title;
            double sim = TitleSimilarity(local, item.AltTitle, c.Title, c.OriginalTitle);
            foreach (var dv in TitleDeobfuscator.GetDeobfuscatedVariants(local))
            {
                double dsim = TitleSimilarity(dv, item.AltTitle, c.Title, c.OriginalTitle);
                if (dsim > sim) sim = dsim;
            }

            // Anchored wildcard mask match for Quark obfuscated titles
            // (e.g. 是A首A (1987) -> 是，首相 (1987), 玉艹名cha骨 -> 玉茗茶骨)
            int maskAnchors;
            if (sim < 0.80 && MatchesWildcardMask(local, c.Title, out maskAnchors))
            {
                bool wantTv = item.Kind == "tv";
                bool yearClose = item.Year.HasValue && c.Year.HasValue && Math.Abs(item.Year.Value - c.Year.Value) <= 1;
                bool strongNoYear = maskAnchors >= 3 && (!item.Year.HasValue || !c.Year.HasValue || Math.Abs(item.Year.Value - c.Year.Value) <= 2);
                if (c.IsTv == wantTv && (yearClose || strongNoYear))
                {
                    sim = Math.Max(sim, 0.85);
                }
            }

            // Cross-engine homophone consensus (e.g. `澳德塞` 2026 where BOTH Douban & Maoyan agree on `奥德赛` 2026)
            if (sim < 0.72 && hasConsensus && MediaParser.HasCjk(local) && MediaParser.HasCjk(c.Title))
            {
                string na = MediaParser.NormalizeKey(local);
                string nb = MediaParser.NormalizeKey(StripSeasonSuffix(c.Title));
                bool wantTv = item.Kind == "tv";
                if (c.IsTv == wantTv && item.Year.HasValue && c.Year.HasValue && item.Year.Value == c.Year.Value &&
                    na.Length >= 2 && na.Length <= 8 && Math.Abs(na.Length - nb.Length) <= 1)
                {
                    sim = Math.Max(sim, 0.78);
                }
            }
            return sim;
        }

        private static int ScoreCandidate(MediaItem item, MetaSearchResult c, bool hasConsensus)
        {
            string local = !string.IsNullOrWhiteSpace(item.RawTitle) ? item.RawTitle : item.Title;
            if (MediaParser.HasCjk(local) && !MediaParser.HasCjk(c.Title))
            {
                double enSim = !string.IsNullOrEmpty(item.AltTitle) ? PairSimilarity(item.AltTitle, c.Title) : 0;
                if (enSim < 0.80) return -500;
            }
            double sim = EffectiveSimilarity(item, c, hasConsensus);
            if (sim < 0.35) return -500;

            int sc = (int)Math.Round(sim * 85.0);
            bool wantTv = item.Kind == "tv";
            sc += (c.IsTv == wantTv) ? 20 : -12;
            if (item.Year.HasValue && c.Year.HasValue)
            {
                int diff = Math.Abs(item.Year.Value - c.Year.Value);
                if (diff == 0) sc += 35;
                else if (diff == 1) sc += 18;
                else if (diff > 3) sc -= Math.Min(45, diff * 6);
            }
            if (!string.IsNullOrEmpty(c.Img)) sc += 6;
            if (c.Rating > 0) sc += 4;
            if (c.Source == "douban") sc += 12;
            else if (c.Source == "maoyan") sc += 4;

            // For multi-season TV series (or series without an explicit season > 1 in the local title),
            // prefer the Season 1 / unseasoned series entry so the premiere year aligns with TMDB artwork.
            if (wantTv)
            {
                int localSeasonHint = ExtractSeasonNumberFromTitle(local);
                bool multiSeason = HasMultipleSeasons(item);
                if (multiSeason || localSeasonHint <= 1)
                {
                    int candSeason = ExtractSeasonNumberFromTitle(c.Title);
                    if (candSeason <= 0) candSeason = ExtractSeasonNumberFromTitle(c.OriginalTitle);
                    if (candSeason == 0 || candSeason == 1) sc += 12;
                    else if (candSeason >= 2) sc -= 14;
                }
            }
            return sc;
        }

        private static bool HasMultipleSeasons(MediaItem item)
        {
            if (item == null || item.Files == null || item.Files.Count < 2) return false;
            int first = -1;
            for (int i = 0; i < item.Files.Count; i++)
            {
                if (!item.Files[i].Season.HasValue) continue;
                int s = item.Files[i].Season.Value;
                if (first < 0) first = s;
                else if (s != first) return true;
            }
            return false;
        }

        internal static int ExtractSeasonNumberFromTitle(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return 0;
            var m = Regex.Match(title, @"(?:第\s*(\d{1,2}|[一二两三四五六七八九十]+)\s*季|Season\s*(\d{1,2})|(?<![a-z])S0?(\d{1,2})(?!\d))", RegexOptions.IgnoreCase);
            if (!m.Success) return 0;
            string g = m.Groups[1].Success ? m.Groups[1].Value : (m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value);
            int num;
            if (int.TryParse(g, out num)) return num;
            const string cn = "一二三四五六七八九";
            if (g == "十") return 10;
            if (g.Length == 1)
            {
                if (g[0] == '两') return 2;
                int idx = cn.IndexOf(g[0]);
                if (idx >= 0) return idx + 1;
            }
            if (g.IndexOf('十') >= 0)
            {
                int ti = g.IndexOf('十');
                int tens = ti == 0 ? 1 : (cn.IndexOf(g[0]) + 1);
                int ones = ti + 1 < g.Length ? (cn.IndexOf(g[ti + 1]) + 1) : 0;
                if (tens > 0 && ones >= 0) return tens * 10 + ones;
            }
            return 0;
        }

        private static HashSet<string> FindCrossEngineConsensusKeys(List<MetaSearchResult> results)
        {
            var doubanKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var maoyanKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in results)
            {
                if (!r.Year.HasValue) continue;
                string k = MediaParser.NormalizeKey(StripSeasonSuffix(r.Title)) + ":" + r.Year.Value;
                if (r.Source == "douban") doubanKeys.Add(k);
                else if (r.Source == "maoyan") maoyanKeys.Add(k);
            }
            doubanKeys.IntersectWith(maoyanKeys);
            return doubanKeys;
        }

        public async Task<bool> MatchAndApplyAsync(MediaItem item, CancellationToken ct = default(CancellationToken))
        {
            string queryTitle = !string.IsNullOrWhiteSpace(item.RawTitle) ? item.RawTitle : item.Title;
            var results = await SearchAsync(queryTitle, ct, item.AltTitle, item.Year).ConfigureAwait(false);
            if (results.Count == 0 && !string.IsNullOrWhiteSpace(item.AltTitle))
                results = await SearchAsync(item.AltTitle, ct, "", item.Year).ConfigureAwait(false);
            if (results.Count == 0) return false;

            var consensusKeys = FindCrossEngineConsensusKeys(results);

            MetaSearchResult best;
            int bestScore;
            double bestSim;
            PickBestCandidate(item, results, consensusKeys, out best, out bestScore, out bestSim);

            // Pre-score fallback: if Douban search omitted `original_title` and Maoyan didn't cover it,
            // inspect top 2 year-matching Douban candidates' detail to verify their real `original_title`!
            if ((best == null || bestScore < 58 || bestSim < 0.42) && (!MediaParser.HasCjk(queryTitle) || !string.IsNullOrWhiteSpace(item.AltTitle)))
            {
                var doubanToVerify = results
                    .Where(delegate(MetaSearchResult r) { return r.Source == "douban" && string.IsNullOrWhiteSpace(r.OriginalTitle); })
                    .OrderBy(delegate(MetaSearchResult r)
                    {
                        int yDiff = (item.Year.HasValue && r.Year.HasValue) ? Math.Abs(item.Year.Value - r.Year.Value) : 50;
                        int kindPen = (r.IsTv == (item.Kind == "tv")) ? 0 : 20;
                        return yDiff + kindPen;
                    })
                    .Take(2)
                    .ToList();

                foreach (var dc in doubanToVerify)
                {
                    await EnrichDoubanDetailAsync(dc, ct).ConfigureAwait(false);
                }
                if (doubanToVerify.Count > 0)
                {
                    PickBestCandidate(item, results, consensusKeys, out best, out bestScore, out bestSim);
                }
            }

            if (best == null || bestScore < 58 || bestSim < 0.42) return false;

            string searchThumb = best.Img;
            bool enrichedHere = false;
            if (string.IsNullOrEmpty(best.Intro) || string.IsNullOrEmpty(best.Img) || best.Rating <= 0)
            {
                await EnrichDetailAsync(best, ct).ConfigureAwait(false);
                enrichedHere = true;
            }

            // If a Douban ID from Wikidata failed to hydrate a poster, fall back to the next candidate that has a poster (e.g. IMDb)
            if (string.IsNullOrEmpty(best.Img))
            {
                var withImg = results.Where(delegate(MetaSearchResult r) { return !string.IsNullOrEmpty(r.Img) && r != best; }).ToList();
                if (withImg.Count > 0)
                {
                    MetaSearchResult fb;
                    int fbScore;
                    double fbSim;
                    PickBestCandidate(item, withImg, consensusKeys, out fb, out fbScore, out fbSim);
                    if (fb != null && fbScore >= 58 && fbSim >= 0.42)
                    {
                        best = fb;
                        searchThumb = fb.Img;
                        enrichedHere = false;
                    }
                }
            }
            await ApplySearchResultAsync(item, best, ct, searchThumb, enrichedHere).ConfigureAwait(false);
            return true;
        }

        private static void PickBestCandidate(
            MediaItem item,
            List<MetaSearchResult> results,
            HashSet<string> consensusKeys,
            out MetaSearchResult best,
            out int bestScore,
            out double bestSim)
        {
            best = null;
            bestScore = int.MinValue;
            bestSim = 0;

            foreach (var c in results)
            {
                string ck = c.Year.HasValue ? (MediaParser.NormalizeKey(StripSeasonSuffix(c.Title)) + ":" + c.Year.Value) : "";
                bool hasConsensus = ck.Length > 0 && consensusKeys.Contains(ck);
                int sc = ScoreCandidate(item, c, hasConsensus);
                if (sc > bestScore)
                {
                    bestScore = sc;
                    best = c;
                    bestSim = EffectiveSimilarity(item, c, hasConsensus);
                }
            }
        }

        public async Task ApplySearchResultAsync(MediaItem item, MetaSearchResult r, CancellationToken ct = default(CancellationToken), string fallbackImg = "", bool skipEnrich = false, bool isManualPick = false)
        {
            string manualPickedImg = isManualPick ? (r.Img ?? "") : "";
            Task<Tuple<string, string>> preEnPosterTask = null;
            bool needEnrich = !skipEnrich && (string.IsNullOrEmpty(r.Intro) || r.Rating <= 0 || r.Source == "imdb");
            if (!isManualPick && needEnrich && !string.IsNullOrWhiteSpace(r.OriginalTitle) && !MediaParser.HasCjk(r.OriginalTitle) && !IsChineseOrigin(r.Countries, r.OriginalTitle, r.Title))
            {
                // Run Douban detail enrichment and IMDb English poster lookup in parallel!
                preEnPosterTask = TryFetchOverseasEnglishPosterAsync(r.OriginalTitle, r.Year ?? item.Year, r.IsTv || item.Kind == "tv", ct);
            }
            if (needEnrich)
            {
                if (string.IsNullOrEmpty(fallbackImg)) fallbackImg = r.Img;
                await EnrichDetailAsync(r, ct).ConfigureAwait(false);
            }
            string localCover = "";
            string chosenPosterUrl = (isManualPick && !string.IsNullOrEmpty(manualPickedImg)) ? manualPickedImg : r.Img;

            if (isManualPick)
            {
                // Always honor the exact poster the user clicked in the manual picker (do NOT auto-swap to another source's poster)
                string targetUrl = !string.IsNullOrEmpty(manualPickedImg)
                    ? manualPickedImg
                    : (!string.IsNullOrEmpty(r.Img) ? r.Img : fallbackImg);
                if (!string.IsNullOrEmpty(targetUrl))
                {
                    chosenPosterUrl = targetUrl;
                    string manKey = "man_" + AppStore.Sha1Short(targetUrl, 12);
                    string manDest = Path.Combine(_store.CoverDir, manKey + ".jpg");
                    // Fast path: reuse already-downloaded thumbnail from the picker dialog if present
                    string previewPath = Path.Combine(_store.CoverDir, AppStore.Sha1Short(targetUrl, 16) + ".jpg");
                    try
                    {
                        if (File.Exists(previewPath) && new FileInfo(previewPath).Length > 1500)
                        {
                            Directory.CreateDirectory(_store.CoverDir);
                            File.Copy(previewPath, manDest, true);
                            localCover = manDest;
                        }
                    }
                    catch { }
                    if (string.IsNullOrEmpty(localCover))
                        localCover = await DownloadCoverAsync(manKey, targetUrl, ct).ConfigureAwait(false);
                }
                if (string.IsNullOrEmpty(localCover) && !string.IsNullOrEmpty(r.Img) && r.Img != chosenPosterUrl)
                {
                    chosenPosterUrl = r.Img;
                    localCover = await DownloadCoverAsync("man_" + AppStore.Sha1Short(r.Img, 12), r.Img, ct).ConfigureAwait(false);
                }
            }
            else
            {
                bool wantedOverseasPoster = !IsChineseOrigin(r.Countries, r.OriginalTitle, r.Title) && !string.IsNullOrWhiteSpace(r.OriginalTitle);
                bool gotEnPoster = false;
                if (wantedOverseasPoster)
                {
                    Tuple<string, string> enPoster = preEnPosterTask != null
                        ? await preEnPosterTask.ConfigureAwait(false)
                        : await TryFetchOverseasEnglishPosterAsync(r.OriginalTitle, r.Year ?? item.Year, r.IsTv || item.Kind == "tv", ct).ConfigureAwait(false);
                    if (enPoster != null && !string.IsNullOrEmpty(enPoster.Item2))
                    {
                        localCover = await DownloadCoverAsync("en_" + enPoster.Item1, enPoster.Item2, ct).ConfigureAwait(false);
                        if (!string.IsNullOrEmpty(localCover))
                        {
                            chosenPosterUrl = enPoster.Item2;
                            gotEnPoster = true;
                        }
                    }
                }
                if (string.IsNullOrEmpty(localCover) && !string.IsNullOrEmpty(r.Img))
                    localCover = await DownloadCoverAsync(r.Id, r.Img, ct).ConfigureAwait(false);
                if (string.IsNullOrEmpty(localCover) && !string.IsNullOrEmpty(fallbackImg) && fallbackImg != r.Img)
                    localCover = await DownloadCoverAsync(r.Id, fallbackImg, ct).ConfigureAwait(false);
                if (wantedOverseasPoster && !gotEnPoster)
                {
                    // Remember overseas poster lookup failure without mutating live item.Meta
                    string failKey = "en:" + (r.OriginalTitle ?? "") + "|" + (r.Year ?? item.Year ?? 0);
                    MarkOverseasPosterFailedKey(failKey);
                }
            }
            if (!string.IsNullOrEmpty(localCover))
                ImageCache.Invalidate(localCover);

            // Protect against a background auto-match worker overwriting a user's ManualLocked edit made mid-scan
            if (!isManualPick && item.ManualLocked)
            {
                if (!string.IsNullOrEmpty(localCover) && !string.IsNullOrEmpty(chosenPosterUrl))
                {
                    item.Cover = "/covers/" + Path.GetFileName(localCover);
                    item.CoverRemote = chosenPosterUrl;
                    if (item.Meta != null) { item.Meta.Cover = item.Cover; item.Meta.CoverUrl = chosenPosterUrl; item.Meta.CoverRemote = chosenPosterUrl; }
                    item.UpdatedAt = JsonHelper.NowMs();
                }
                return;
            }

            if(item.Meta!=null && !string.IsNullOrEmpty(r.Id) && item.Meta.DoubanId==r.Id && !string.IsNullOrWhiteSpace(item.Meta.Intro))r.Intro=item.Meta.Intro;
            item.Meta = new MediaMeta
            {
                DoubanId = r.Id,
                IsTv = r.IsTv,
                Title = r.Title,
                OriginalTitle = r.OriginalTitle,
                Year = r.Year ?? item.Year,
                Rating = r.Rating,
                RatingCount = r.RatingCount,
                Genres = new List<string>(r.Genres),
                Countries = new List<string>(r.Countries),
                Intro = r.Intro,
                CoverUrl = chosenPosterUrl,
                Cover = string.IsNullOrEmpty(localCover) ? "" : ("/covers/" + Path.GetFileName(localCover)),
                CoverRemote = chosenPosterUrl,
                Directors = new List<string>(r.Directors),
                Actors = new List<string>(r.Actors),
                Durations = new List<string>(r.Durations),
                EpisodesCount = r.EpisodesCount,
                DetailLoaded = !string.IsNullOrEmpty(r.Intro),
                Source = r.Source
            };

            var seasons = new HashSet<int>();
            foreach (var f in item.Files) if (f.Season.HasValue) seasons.Add(f.Season.Value);
            string displayTitle = (item.Kind == "tv" && seasons.Count >= 2)
                ? StripSeasonSuffix(r.Title)
                : r.Title;
            if (!string.IsNullOrWhiteSpace(displayTitle)) item.Title = displayTitle;
            else if (!string.IsNullOrEmpty(r.Title)) item.Title = r.Title;

            if (r.Year.HasValue) item.Year = r.Year;
            if (!string.IsNullOrEmpty(localCover)) item.Cover = "/covers/" + Path.GetFileName(localCover);
            else if (isManualPick) item.Cover = "";
            if (!string.IsNullOrEmpty(chosenPosterUrl)) item.CoverRemote = chosenPosterUrl;
            item.UpdatedAt = JsonHelper.NowMs();
        }

        public Task<string> DownloadCoverAsync(string id, string url, CancellationToken ct = default(CancellationToken))
        {
            if (string.IsNullOrEmpty(url)) return Task.FromResult("");
            string key = string.IsNullOrEmpty(id) ? AppStore.Sha1Short(url, 16) : Regex.Replace(id, @"[^a-zA-Z0-9_-]", "");
            if (string.IsNullOrEmpty(key)) key = AppStore.Sha1Short(url, 16);
            string dest = Path.Combine(_store.CoverDir, key + ".jpg");
            try
            {
                if (File.Exists(dest) && new FileInfo(dest).Length > 2000) return Task.FromResult(dest);
            }
            catch { }

            return _inFlightCovers.GetOrAdd(key, delegate(string k)
            {
                return DownloadCoverCoreAsync(k, dest, url, ct);
            });
        }

        private async Task<string> DownloadCoverCoreAsync(string key, string dest, string url, CancellationToken ct)
        {
            string tmp = null;
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", QuarkClient.WEB_UA);
                    if (url.Contains("douban")) req.Headers.TryAddWithoutValidation("Referer", "https://movie.douban.com/");
                    else if (url.Contains("pipi.cn") || url.Contains("meituan")) req.Headers.TryAddWithoutValidation("Referer", "https://m.maoyan.com/");
                    using (var res = await _http.SendAsync(req, ct).ConfigureAwait(false))
                    {
                        if (!res.IsSuccessStatusCode) return "";
                        byte[] bytes = await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        if (bytes.Length < 1500) return "";
                        Directory.CreateDirectory(_store.CoverDir);
                        tmp = dest + "." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".tmp";
                        File.WriteAllBytes(tmp, bytes);
                        try
                        {
                            if (File.Exists(dest)) File.Replace(tmp, dest, null, true);
                            else File.Move(tmp, dest);
                            tmp = null;
                        }
                        catch
                        {
                            File.Copy(tmp, dest, true);
                        }
                        return dest;
                    }
                }
            }
            catch
            {
                return "";
            }
            finally
            {
                if (!string.IsNullOrEmpty(tmp)) { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
                Task<string> removed;
                _inFlightCovers.TryRemove(key, out removed);
            }
        }

        /// <summary>
        /// Fetches a real 16:9 widescreen still / backdrop for Netflix-style Hero Banner, Continue Watching, and Detail headers.
        /// Uses Douban Rexxar photos API (with strict landscape aspect filtering) and Maoyan stills as fallback.
        /// </summary>
        public Task<string> FetchBackdropAsync(MediaItem item, CancellationToken ct = default(CancellationToken))
        {
            if (item == null || item.Meta == null) return Task.FromResult("");
            string existing = _store.ResolveBackdropLocalPath(item);
            if (!string.IsNullOrEmpty(existing)) return Task.FromResult(existing);

            string did = item.Meta.DoubanId ?? "";
            string key = !string.IsNullOrEmpty(did) ? did : item.Id;
            if (string.IsNullOrEmpty(key)) return Task.FromResult("");
            lock (_backdropFailedIds)
            {
                if (_backdropFailedIds.Contains(key)) return Task.FromResult("");
            }

            return _inFlightBackdrops.GetOrAdd(key, delegate(string k)
            {
                return FetchBackdropCoreAsync(item, k);
            });
        }

        private async Task<string> FetchBackdropCoreAsync(MediaItem item, string key)
        {
            try
            {
                string did = item.Meta != null ? (item.Meta.DoubanId ?? "") : "";
                bool isTv = item.Kind == "tv" || (item.Meta != null && item.Meta.IsTv);
                string bestUrl = "";

                // 1. If we already have a cached BackdropRemote, download it directly
                if (item.Meta != null && !string.IsNullOrEmpty(item.Meta.BackdropRemote))
                {
                    bestUrl = item.Meta.BackdropRemote;
                }

                // 2. Douban Rexxar photos endpoint (returns exact width/height so we pick crisp widescreen 16:9 stills!)
                if (string.IsNullOrEmpty(bestUrl) && Regex.IsMatch(did, @"^\d+$"))
                {
                    bestUrl = await FetchDoubanStillUrlAsync(did, isTv).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(bestUrl))
                        bestUrl = await FetchDoubanStillUrlAsync(did, !isTv).ConfigureAwait(false);
                }

                // 3. Maoyan detailMovie.photos fallback
                if (string.IsNullOrEmpty(bestUrl) && did.StartsWith("my_", StringComparison.OrdinalIgnoreCase))
                {
                    bestUrl = await FetchMaoyanStillUrlAsync(did.Substring(3)).ConfigureAwait(false);
                }

                // 4. For IMDb-only or missing-DoubanId items, resolve a Douban ID once via Web Suggest to get a 16:9 still
                if (string.IsNullOrEmpty(bestUrl) && !Regex.IsMatch(did, @"^\d+$"))
                {
                    string q = !string.IsNullOrWhiteSpace(item.DisplayTitle) ? item.DisplayTitle : (item.Meta != null ? item.Meta.OriginalTitle : "");
                    if (!string.IsNullOrWhiteSpace(q))
                    {
                        var sugg = await SearchDoubanSuggestAsync(q, CancellationToken.None).ConfigureAwait(false);
                        foreach (var s in sugg)
                        {
                            if (!Regex.IsMatch(s.Id ?? "", @"^\d+$")) continue;
                            if (item.Year.HasValue && s.Year.HasValue && Math.Abs(item.Year.Value - s.Year.Value) > 2) continue;
                            double sim = TitleSimilarity(item.DisplayTitle, item.Meta != null ? item.Meta.OriginalTitle : "", s.Title, s.OriginalTitle);
                            if (sim >= 0.72)
                            {
                                bestUrl = await FetchDoubanStillUrlAsync(s.Id, isTv).ConfigureAwait(false);
                                if (!string.IsNullOrEmpty(bestUrl)) break;
                            }
                        }
                    }
                }

                if (!string.IsNullOrEmpty(bestUrl))
                {
                    string safeKey = "bd_" + Regex.Replace(key, @"[^a-zA-Z0-9_-]", "");
                    string local = await DownloadCoverAsync(safeKey, bestUrl, CancellationToken.None).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(local))
                    {
                        if (item.Meta != null)
                        {
                            item.Meta.Backdrop = "/covers/" + Path.GetFileName(local);
                            item.Meta.BackdropRemote = bestUrl;
                            _store.SaveLibrary();
                        }
                        return local;
                    }
                }

                lock (_backdropFailedIds) _backdropFailedIds.Add(key);
                return "";
            }
            catch
            {
                lock (_backdropFailedIds) _backdropFailedIds.Add(key);
                return "";
            }
            finally
            {
                Task<string> removed;
                _inFlightBackdrops.TryRemove(key, out removed);
            }
        }

        private async Task<string> FetchDoubanStillUrlAsync(string doubanId, bool isTv)
        {
            if (JsonHelper.NowMs() <= _doubanDetailBlockedUntil) return "";
            try
            {
                await WaitDoubanSlotAsync(CancellationToken.None).ConfigureAwait(false);
                string kind = isTv ? "tv" : "movie";
                string url = "https://m.douban.com/rexxar/api/v2/" + kind + "/" + Uri.EscapeDataString(doubanId) + "/photos?start=0&count=16";
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.0 Mobile/15E148 Safari/604.1");
                    req.Headers.TryAddWithoutValidation("Referer", "https://m.douban.com/movie/subject/" + doubanId + "/");
                    using (var res = await _http.SendAsync(req).ConfigureAwait(false))
                    {
                        if (!res.IsSuccessStatusCode) return "";
                        string txt = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                        var root = _json.DeserializeObject(txt) as Dictionary<string, object>;
                        var photos = JsonHelper.List(root, "photos");
                        string bestUrl = "";
                        double bestScore = -1;
                        foreach (var o in photos)
                        {
                            var pd = o as Dictionary<string, object>;
                            if (pd == null) continue;
                            var img = JsonHelper.Dict(pd, "image");
                            var large = JsonHelper.Dict(img, "large") ?? JsonHelper.Dict(img, "normal");
                            if (large == null) continue;
                            int w = JsonHelper.Int(large, "width");
                            int h = JsonHelper.Int(large, "height");
                            string purl = JsonHelper.Str(large, "url");
                            if (string.IsNullOrEmpty(purl) || w <= 0 || h <= 0) continue;
                            double ratio = (double)w / h;
                            // Strictly landscape widescreen stills (reject portrait posters & square crops)
                            if (ratio < 1.28) continue;
                            double aspectScore = 100.0 - Math.Abs(ratio - 1.78) * 35.0;
                            double resScore = w >= 1200 ? 60.0 : (w >= 900 ? 45.0 : (w >= 600 ? 25.0 : 0.0));
                            // Slightly prefer direct high-res doubanio CDN over w/600 resized thumbs
                            double hostScore = purl.Contains("/view/photo/l/") ? 20.0 : 0.0;
                            double sc = aspectScore + resScore + hostScore;
                            if (sc > bestScore)
                            {
                                bestScore = sc;
                                bestUrl = purl;
                            }
                        }
                        return bestUrl;
                    }
                }
            }
            catch
            {
                return "";
            }
        }

        private async Task<string> FetchMaoyanStillUrlAsync(string movieId)
        {
            if (JsonHelper.NowMs() <= _maoyanBlockedUntil || string.IsNullOrEmpty(movieId)) return "";
            try
            {
                await WaitMaoyanSlotAsync(CancellationToken.None).ConfigureAwait(false);
                string url = "https://m.maoyan.com/ajax/detailmovie?movieId=" + Uri.EscapeDataString(movieId);
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", QuarkClient.WEB_UA);
                    req.Headers.TryAddWithoutValidation("Referer", "https://m.maoyan.com/");
                    using (var res = await _http.SendAsync(req).ConfigureAwait(false))
                    {
                        if (!res.IsSuccessStatusCode) return "";
                        string txt = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (txt.Contains("verifyPageUrl") || txt.Contains("\"code\":406"))
                        {
                            _maoyanBlockedUntil = JsonHelper.NowMs() + 60 * 1000;
                            return "";
                        }
                        var root = _json.DeserializeObject(txt) as Dictionary<string, object>;
                        var dm = JsonHelper.Dict(root, "detailMovie");
                        var photos = JsonHelper.StrList(dm, "photos");
                        foreach (var raw in photos)
                        {
                            if (string.IsNullOrWhiteSpace(raw)) continue;
                            string u = raw.Replace("/w.h/", "/1280.720/");
                            if (u.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                                u = "https://" + u.Substring(7);
                            return u;
                        }
                    }
                }
            }
            catch { }
            return "";
        }
    }
}
