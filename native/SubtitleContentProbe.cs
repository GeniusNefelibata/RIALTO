using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Rialto
{
    internal sealed class DetectedSubInfo
    {
        public int TrackNumber;
        public int SubOrdinal; // 1-based ordinal among MKV subtitle tracks
        public string CodecId = "";
        public string DetectedLang = "";   // "dual", "dual-t", "hans", "hant", "zh", "en", or ""
        public string FriendlyLabel = "";  // "中英双语", "繁英双语", "简体中文", "繁体中文", "纯中文", "英文"
        public int Samples;
        public bool IsBitmap;
    }

    /// <summary>
    /// Inspects subtitle content (text SRT/ASS/VTT and Blu-ray PGS bitmaps) from
    /// already-cached stream bytes or local files with zero extra network traffic.
    /// </summary>
    internal static class SubtitleContentProbe
    {
        // Strictly unambiguous Simplified-only vs Traditional-only high-frequency characters
        private const string SIMP_CHARS =
            "这们为说个么还没来会对过时经发现进动头让给从问间样边点应该关体当实开长见听认记错难离欢乐电话车门马鸟鱼龙风气飞机场国学书画买卖钱银铁镜护杀战胜帮带决备计选择变转毁灭伤药医院号码编队军证据爱愿总绝须虽却与将刚旧红蓝绿双两几万亿无尽够净脏乱静响声戏影视网线连断续终条张颗种类阶项笔顿炉灯烟雾涛湾岛陆岭园树叶兰枣枫杨";
        private const string TRAD_CHARS =
            "這們為說個麼還沒來會對過時經發現進動頭讓給從問間樣邊點應該關體當實開長見聽認記錯難離歡樂電話車門馬鳥魚龍風氣飛機場國學書畫買賣錢銀鐵鏡護殺戰勝幫帶決備計選擇變轉毀滅傷藥醫院號碼編隊軍證據愛願總絕須雖卻與將剛舊紅藍綠雙兩幾萬億無盡夠淨髒亂靜響聲戲影視網線連斷續終條張顆種類階項筆頓爐燈煙霧濤灣島陸嶺園樹葉蘭棗楓楊";

        private static readonly HashSet<char> SimpSet = BuildCharSet(SIMP_CHARS);
        private static readonly HashSet<char> TradSet = BuildCharSet(TRAD_CHARS);

        private static readonly Regex AssDrawingRegex = new Regex(@"\{\\p[1-9][^}]*\}.*?(?:\{\\p0[^}]*\}|$)", RegexOptions.IgnoreCase);
        private static readonly Regex AssTagRegex = new Regex(@"\{[^}]*\}");
        private static readonly Regex HtmlTagRegex = new Regex(@"<[^>]+>");
        private static readonly Regex LatinWordRegex = new Regex(@"[A-Za-z]{2,}");
        private static readonly Regex CreditNoiseRegex = new Regex(
            @"字幕组|字幕組|翻译|翻譯|校对|校對|时间轴|時間軸|压制|壓制|后期|後期|听译|聽譯|统筹|統籌|特效|www\.|https?://|@|subhd|zimuku|assrt|yyets|人人影视|圣城家园|幻樱|诸神|蓝光|藍光",
            RegexOptions.IgnoreCase);

        private static HashSet<char> BuildCharSet(string s)
        {
            var set = new HashSet<char>();
            for (int i = 0; i < s.Length; i++) set.Add(s[i]);
            return set;
        }

        internal static string FormatCodecBadge(string codec)
        {
            if (string.IsNullOrWhiteSpace(codec)) return "";
            string c = codec.Trim().ToLowerInvariant();
            if (c.Contains("pgs") || c == "sup") return "PGS";
            if (c == "ass" || c == "ssa" || c.Contains("s_text/ass") || c.Contains("s_text/ssa")) return "ASS";
            if (c == "subrip" || c == "srt" || c.Contains("s_text/utf8")) return "SRT";
            if (c == "webvtt" || c == "vtt" || c.Contains("webvtt")) return "VTT";
            if (c.Contains("dvd") || c.Contains("vobsub")) return "VOB";
            if (c == "mov_text" || c == "tx3g") return "TX3G";
            if (c.Length <= 6) return c.ToUpperInvariant();
            return "";
        }

        internal static string FriendlyLabelForLang(string lang, bool isBitmap)
        {
            switch (lang ?? "")
            {
                case "dual": return "中英双语";
                case "dual-t": return "繁英双语";
                case "hans": return "简体中文";
                case "hant": return "繁体中文";
                case "zh": return isBitmap ? "纯中文" : "中文";
                case "en": return "英文";
                default: return "";
            }
        }

        /* ==================== TEXT SUBTITLE CLASSIFIER ==================== */

        internal static string ClassifyTextFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return "";
            try
            {
                byte[] buf;
                using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    int take = (int)Math.Min(fs.Length, 48 * 1024);
                    buf = new byte[take];
                    int read = 0;
                    while (read < take)
                    {
                        int n = fs.Read(buf, read, take - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    if (read < take) Array.Resize(ref buf, read);
                }
                string text = Encoding.UTF8.GetString(buf);
                return ClassifyTextContent(text);
            }
            catch { return ""; }
        }

        internal static string ClassifyTextContent(string rawText)
        {
            if (string.IsNullOrWhiteSpace(rawText)) return "";
            var cues = new List<string>();
            bool isAss = rawText.IndexOf("[Events]", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         rawText.IndexOf("Dialogue:", StringComparison.OrdinalIgnoreCase) >= 0;

            string[] lines = rawText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            if (isAss)
            {
                for (int i = 0; i < lines.Length && cues.Count < 80; i++)
                {
                    string ln = lines[i];
                    if (!ln.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase)) continue;
                    string textPart = ExtractNthCommaTail(ln, 9);
                    if (!string.IsNullOrWhiteSpace(textPart)) cues.Add(textPart);
                }
            }
            else
            {
                var cur = new StringBuilder();
                for (int i = 0; i < lines.Length && cues.Count < 80; i++)
                {
                    string ln = lines[i].Trim();
                    if (ln.Length == 0)
                    {
                        if (cur.Length > 0)
                        {
                            cues.Add(cur.ToString());
                            cur.Length = 0;
                        }
                        continue;
                    }
                    if (ln.Equals("WEBVTT", StringComparison.OrdinalIgnoreCase) || ln.StartsWith("NOTE ", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (ln.IndexOf("-->", StringComparison.Ordinal) >= 0) continue;
                    if (IsDigitsOnly(ln) && cur.Length == 0) continue;
                    if (cur.Length > 0) cur.Append('\n');
                    cur.Append(ln);
                }
                if (cur.Length > 0 && cues.Count < 80) cues.Add(cur.ToString());
            }

            int samples;
            return ClassifyTextCues(cues, out samples);
        }

        internal static string ClassifyTextCues(IList<string> cues, out int meaningfulSamples)
        {
            meaningfulSamples = 0;
            if (cues == null || cues.Count == 0) return "";

            int bothCues = 0, zhOnlyCues = 0, enOnlyCues = 0;
            int simpHits = 0, tradHits = 0;

            for (int i = 0; i < cues.Count; i++)
            {
                string raw = cues[i];
                if (string.IsNullOrWhiteSpace(raw)) continue;

                // Strip ASS vector drawings before stripping regular tags
                string cleaned = AssDrawingRegex.Replace(raw, " ");
                cleaned = AssTagRegex.Replace(cleaned, " ");
                cleaned = HtmlTagRegex.Replace(cleaned, " ");
                cleaned = cleaned.Replace("\\N", "\n").Replace("\\n", "\n").Replace("\\h", " ");
                cleaned = cleaned.Trim();
                if (cleaned.Length == 0) continue;
                if (CreditNoiseRegex.IsMatch(cleaned)) continue;

                int cjk = 0;
                for (int k = 0; k < cleaned.Length; k++)
                {
                    char ch = cleaned[k];
                    if ((ch >= '\u4E00' && ch <= '\u9FFF') || (ch >= '\u3400' && ch <= '\u4DBF'))
                    {
                        cjk++;
                        if (SimpSet.Contains(ch)) simpHits++;
                        else if (TradSet.Contains(ch)) tradHits++;
                    }
                }

                var mWords = LatinWordRegex.Matches(cleaned);
                int latinWords = mWords.Count;
                int latinLetters = 0;
                for (int w = 0; w < mWords.Count; w++) latinLetters += mWords[w].Length;

                bool hasZh = cjk >= 2;
                // Check if English appears on a separate line (e.g. short 1-word cue "Wait." / "Run!" under Chinese)
                bool hasMultiLine = cleaned.IndexOf('\n') >= 0;
                bool hasEn = (latinWords >= 2 && latinLetters >= 6) ||
                             (hasZh && hasMultiLine && latinWords >= 1 && latinLetters >= 4);

                if (hasZh && hasEn) bothCues++;
                else if (hasZh) zhOnlyCues++;
                else if (latinWords >= 2 && latinLetters >= 6) enOnlyCues++;
            }

            int total = bothCues + zhOnlyCues + enOnlyCues;
            meaningfulSamples = total;
            if (total == 0) return "";

            bool isTrad = tradHits >= 2 && tradHits > simpHits * 1.5;
            bool isSimp = simpHits >= 2 && simpHits > tradHits * 1.5;

            // Case 1: Inline bilingual cues (Chinese + English in the same Dialogue/SRT cue)
            if ((bothCues >= 2 && (double)bothCues / total >= 0.30) || (bothCues >= 1 && total <= 2))
                return isTrad ? "dual-t" : "dual";

            // Case 2: Split-event bilingual ASS (Chinese Dialogue and English Dialogue as separate events)
            if (zhOnlyCues >= 2 && enOnlyCues >= 2)
            {
                double sumSplit = zhOnlyCues + enOnlyCues;
                if (enOnlyCues / sumSplit >= 0.25 && zhOnlyCues / sumSplit >= 0.25)
                    return isTrad ? "dual-t" : "dual";
            }

            // Case 3: Pure Chinese
            if ((double)(zhOnlyCues + bothCues) / total >= 0.55)
            {
                if (isSimp) return "hans";
                if (isTrad) return "hant";
                return "zh";
            }

            // Case 4: Pure English
            if ((double)enOnlyCues / total >= 0.60) return "en";

            return "";
        }

        private static string ExtractNthCommaTail(string line, int commaCount)
        {
            int seen = 0;
            for (int i = 0; i < line.Length; i++)
            {
                if (line[i] == ',')
                {
                    seen++;
                    if (seen == commaCount) return line.Substring(i + 1);
                }
            }
            return "";
        }

        private static bool IsDigitsOnly(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
                if (s[i] < '0' || s[i] > '9') return false;
            return true;
        }

        /* ==================== MKV EBML TRACK & CLUSTER PROBE ==================== */

        private sealed class MkvSubTrackMeta
        {
            public int TrackNumber;
            public int SubOrdinal;
            public string CodecId = "";
            public string Lang = "";
            public string Name = "";
            public int CompAlgo = -1; // 0 = zlib, 3 = header stripping
            public byte[] StripHeader;
            public bool IsText;
            public bool IsAss;
            public bool IsPgs;
            public readonly List<string> TextCues = new List<string>();
            public PgsTrackState PgsState;
        }

        internal static List<DetectedSubInfo> ProbeMkvSnapshot(byte[] header, IList<byte[]> cachedRuns)
        {
            var results = new List<DetectedSubInfo>();
            if (header == null || header.Length < 64) return results;

            // Verify EBML magic 0x1A 0x45 0xDF 0xA3
            if (header[0] != 0x1A || header[1] != 0x45 || header[2] != 0xDF || header[3] != 0xA3)
                return results;

            var tracks = ParseMkvSubTracks(header);
            if (tracks.Count == 0) return results;

            var byNumber = new Dictionary<int, MkvSubTrackMeta>();
            for (int i = 0; i < tracks.Count; i++)
            {
                var tr = tracks[i];
                if (tr.IsPgs) tr.PgsState = new PgsTrackState();
                byNumber[tr.TrackNumber] = tr;
            }

            // Scan header tail (in case early clusters are already inside HeaderCache) plus all cached chunk runs
            ScanBufferForClusters(header, byNumber);
            if (cachedRuns != null)
            {
                for (int r = 0; r < cachedRuns.Count; r++)
                {
                    byte[] run = cachedRuns[r];
                    if (run == null || run.Length < 32) continue;
                    ScanBufferForClusters(run, byNumber);
                    if (AllTracksHaveEnoughSamples(tracks)) break;
                }
            }

            for (int i = 0; i < tracks.Count; i++)
            {
                var tr = tracks[i];
                string lang = "";
                int samples = 0;
                if (tr.IsText)
                {
                    lang = ClassifyTextCues(tr.TextCues, out samples);
                }
                else if (tr.IsPgs && tr.PgsState != null)
                {
                    tr.PgsState.FlushPendingDisplaySet();
                    lang = tr.PgsState.Classify(out samples);
                }

                results.Add(new DetectedSubInfo
                {
                    TrackNumber = tr.TrackNumber,
                    SubOrdinal = tr.SubOrdinal,
                    CodecId = tr.CodecId,
                    DetectedLang = lang,
                    FriendlyLabel = FriendlyLabelForLang(lang, tr.IsPgs),
                    Samples = samples,
                    IsBitmap = tr.IsPgs
                });
            }

            return results;
        }

        private static bool AllTracksHaveEnoughSamples(List<MkvSubTrackMeta> tracks)
        {
            for (int i = 0; i < tracks.Count; i++)
            {
                var tr = tracks[i];
                if (tr.IsText && tr.TextCues.Count < 14) return false;
                if (tr.IsPgs && tr.PgsState != null && tr.PgsState.FramesAnalyzed < 10) return false;
            }
            return true;
        }

        private static List<MkvSubTrackMeta> ParseMkvSubTracks(byte[] header)
        {
            var list = new List<MkvSubTrackMeta>();
            int pos = 0;
            int end = header.Length;

            // Find Tracks element 0x1654AE6B inside Segment
            int tracksBodyStart = -1;
            int tracksBodyEnd = -1;

            while (pos < end - 4)
            {
                int idLen, szLen;
                uint id;
                long size;
                if (!ReadElementHeader(header, pos, end, out id, out idLen, out size, out szLen))
                    break;
                int bodyStart = pos + idLen + szLen;

                if (id == 0x18538067) // Segment: descend into its children
                {
                    pos = bodyStart;
                    continue;
                }
                if (id == 0x1654AE6B) // Tracks
                {
                    tracksBodyStart = bodyStart;
                    tracksBodyEnd = size < 0 ? end : (int)Math.Min((long)end, (long)bodyStart + size);
                    break;
                }
                if (size < 0) break;
                long next = (long)bodyStart + size;
                if (next <= pos || next > end) break;
                pos = (int)next;
            }

            // Fallback byte scan for 0x16 0x54 0xAE 0x6B if Segment had unusual padding
            if (tracksBodyStart < 0)
            {
                for (int i = 0; i < end - 8; i++)
                {
                    if (header[i] == 0x16 && header[i + 1] == 0x54 && header[i + 2] == 0xAE && header[i + 3] == 0x6B)
                    {
                        int szLen;
                        long size;
                        if (ReadVintSize(header, i + 4, end, out size, out szLen) && size > 0 && size < 4 * 1024 * 1024)
                        {
                            tracksBodyStart = i + 4 + szLen;
                            tracksBodyEnd = (int)Math.Min((long)end, (long)tracksBodyStart + size);
                            break;
                        }
                    }
                }
            }

            if (tracksBodyStart < 0 || tracksBodyEnd <= tracksBodyStart) return list;

            int subOrd = 0;
            pos = tracksBodyStart;
            while (pos < tracksBodyEnd - 2)
            {
                int idLen, szLen;
                uint id;
                long size;
                if (!ReadElementHeader(header, pos, tracksBodyEnd, out id, out idLen, out size, out szLen))
                    break;
                int bodyStart = pos + idLen + szLen;
                if (size < 0) break;
                int bodyEnd = (int)Math.Min((long)tracksBodyEnd, (long)bodyStart + size);

                if (id == 0xAE) // TrackEntry
                {
                    var tr = ParseTrackEntry(header, bodyStart, bodyEnd);
                    if (tr != null)
                    {
                        tr.SubOrdinal = ++subOrd;
                        list.Add(tr);
                    }
                }
                if (bodyEnd <= pos) break;
                pos = bodyEnd;
            }

            return list;
        }

        private static MkvSubTrackMeta ParseTrackEntry(byte[] data, int start, int end)
        {
            int trackNum = 0;
            int trackType = 0;
            string codecId = "";
            string lang = "";
            string name = "";
            int compAlgo = -1;
            byte[] stripHeader = null;

            int pos = start;
            while (pos < end - 2)
            {
                int idLen, szLen;
                uint id;
                long size;
                if (!ReadElementHeader(data, pos, end, out id, out idLen, out size, out szLen))
                    break;
                int bStart = pos + idLen + szLen;
                if (size < 0) break;
                int bEnd = (int)Math.Min((long)end, (long)bStart + size);
                int len = bEnd - bStart;

                switch (id)
                {
                    case 0xD7: trackNum = (int)ReadUIntBE(data, bStart, len); break;
                    case 0x83: trackType = (int)ReadUIntBE(data, bStart, len); break;
                    case 0x86: codecId = Encoding.ASCII.GetString(data, bStart, len).TrimEnd('\0'); break;
                    case 0x22B59C:
                    case 0x22B59D:
                        if (string.IsNullOrEmpty(lang))
                            lang = Encoding.ASCII.GetString(data, bStart, len).TrimEnd('\0');
                        break;
                    case 0x536E: name = Encoding.UTF8.GetString(data, bStart, len).TrimEnd('\0'); break;
                    case 0x6D80: // ContentEncodings
                        ParseContentEncodings(data, bStart, bEnd, ref compAlgo, ref stripHeader);
                        break;
                }
                if (bEnd <= pos) break;
                pos = bEnd;
            }

            if (trackType != 0x11 || trackNum <= 0) return null; // 0x11 = Subtitle

            string cid = (codecId ?? "").ToUpperInvariant();
            bool isAss = cid == "S_TEXT/ASS" || cid == "S_TEXT/SSA";
            bool isText = isAss || cid == "S_TEXT/UTF8" || cid == "S_TEXT/WEBVTT" || cid == "S_TEXT/ASCII";
            bool isPgs = cid == "S_HDMV/PGS";

            return new MkvSubTrackMeta
            {
                TrackNumber = trackNum,
                CodecId = codecId,
                Lang = lang,
                Name = name,
                CompAlgo = compAlgo,
                StripHeader = stripHeader,
                IsText = isText,
                IsAss = isAss,
                IsPgs = isPgs
            };
        }

        private static void ParseContentEncodings(byte[] data, int start, int end, ref int compAlgo, ref byte[] stripHeader)
        {
            int pos = start;
            while (pos < end - 2)
            {
                int idLen, szLen;
                uint id;
                long size;
                if (!ReadElementHeader(data, pos, end, out id, out idLen, out size, out szLen))
                    break;
                int bStart = pos + idLen + szLen;
                if (size < 0) break;
                int bEnd = (int)Math.Min((long)end, (long)bStart + size);

                if (id == 0x6240 || id == 0x5034) // ContentEncoding / ContentCompression
                {
                    if (id == 0x5034 && compAlgo < 0) compAlgo = 0; // EBML spec default ContentCompAlgo = 0 (zlib)
                    ParseContentEncodings(data, bStart, bEnd, ref compAlgo, ref stripHeader);
                }
                else if (id == 0x4254) // ContentCompAlgo
                {
                    compAlgo = (int)ReadUIntBE(data, bStart, bEnd - bStart);
                }
                else if (id == 0x4255) // ContentCompSettings
                {
                    int len = bEnd - bStart;
                    if (len > 0 && len <= 64)
                    {
                        stripHeader = new byte[len];
                        Buffer.BlockCopy(data, bStart, stripHeader, 0, len);
                    }
                }
                if (bEnd <= pos) break;
                pos = bEnd;
            }
        }

        private static void ScanBufferForClusters(byte[] buf, Dictionary<int, MkvSubTrackMeta> subTracks)
        {
            int len = buf.Length;
            int i = 0;
            while (i <= len - 12)
            {
                // Fast scan for Cluster ID: 0x1F 0x43 0xB6 0x75
                if (buf[i] != 0x1F || buf[i + 1] != 0x43 || buf[i + 2] != 0xB6 || buf[i + 3] != 0x75)
                {
                    i++;
                    continue;
                }
                int szLen;
                long cSize;
                if (!ReadVintSize(buf, i + 4, len, out cSize, out szLen))
                {
                    i += 4;
                    continue;
                }
                int cStart = i + 4 + szLen;
                // Validate first child looks like a real Cluster child (Timestamp 0xE7, Position 0xA7, PrevSize 0xAB, SimpleBlock 0xA3, BlockGroup 0xA0)
                if (cStart >= len) break;
                byte firstByte = buf[cStart];
                if (firstByte != 0xE7 && firstByte != 0xA7 && firstByte != 0xAB && firstByte != 0xA3 && firstByte != 0xA0)
                {
                    i += 4;
                    continue;
                }

                int cEnd = (cSize < 0 || cSize > 64L * 1024 * 1024) ? len : (int)Math.Min((long)len, (long)cStart + cSize);
                int walked = WalkClusterElements(buf, cStart, cEnd, subTracks);
                i = Math.Max(i + 4, walked);
            }
        }

        private static int WalkClusterElements(byte[] buf, int start, int end, Dictionary<int, MkvSubTrackMeta> subTracks)
        {
            int pos = start;
            while (pos < end - 2)
            {
                // Stop if we hit the next Cluster directly (unknown-size cluster)
                if (pos + 4 <= end && buf[pos] == 0x1F && buf[pos + 1] == 0x43 && buf[pos + 2] == 0xB6 && buf[pos + 3] == 0x75)
                    return pos;

                int idLen, szLen;
                uint id;
                long size;
                if (!ReadElementHeader(buf, pos, end, out id, out idLen, out size, out szLen))
                    return pos + 1;

                int bStart = pos + idLen + szLen;
                if (size < 0) return pos + 1;
                long nextLong = (long)bStart + size;
                if (nextLong > end) return end; // truncated at chunk boundary
                int bEnd = (int)nextLong;

                if (id == 0xA3) // SimpleBlock
                {
                    ProcessBlock(buf, bStart, bEnd, subTracks);
                }
                else if (id == 0xA0) // BlockGroup
                {
                    WalkBlockGroup(buf, bStart, bEnd, subTracks);
                }

                if (bEnd <= pos) return pos + 1;
                pos = bEnd;
            }
            return pos;
        }

        private static void WalkBlockGroup(byte[] buf, int start, int end, Dictionary<int, MkvSubTrackMeta> subTracks)
        {
            int pos = start;
            while (pos < end - 2)
            {
                int idLen, szLen;
                uint id;
                long size;
                if (!ReadElementHeader(buf, pos, end, out id, out idLen, out size, out szLen))
                    break;
                int bStart = pos + idLen + szLen;
                if (size < 0) break;
                long nextLong = (long)bStart + size;
                if (nextLong > end) break;
                int bEnd = (int)nextLong;

                if (id == 0xA1) // Block
                {
                    ProcessBlock(buf, bStart, bEnd, subTracks);
                }
                if (bEnd <= pos) break;
                pos = bEnd;
            }
        }

        private static void ProcessBlock(byte[] buf, int start, int end, Dictionary<int, MkvSubTrackMeta> subTracks)
        {
            if (end - start < 5) return;
            int tnLen;
            long tnVal;
            if (!ReadVintSize(buf, start, end, out tnVal, out tnLen)) return;

            MkvSubTrackMeta tr;
            if (!subTracks.TryGetValue((int)tnVal, out tr)) return;

            // Block header: TrackNumber (VINT) + Timecode (int16 BE) + Flags (1 byte)
            int payStart = start + tnLen + 3;
            if (payStart >= end) return;
            int flags = buf[start + tnLen + 2];
            int lacing = (flags >> 1) & 0x03;
            if (lacing != 0) return; // Subtitles are virtually never laced; skip laced packets safely

            if (tr.IsText && tr.TextCues.Count >= 32) return;
            if (tr.IsPgs && tr.PgsState != null && tr.PgsState.FramesAnalyzed >= 16) return;

            byte[] payload = DecodeBlockPayload(buf, payStart, end - payStart, tr);
            if (payload == null || payload.Length == 0) return;

            if (tr.IsText)
            {
                string s = Encoding.UTF8.GetString(payload).Trim('\0', ' ', '\r', '\n');
                if (tr.IsAss)
                {
                    string tail = ExtractNthCommaTail(s, 8);
                    if (!string.IsNullOrEmpty(tail)) s = tail;
                }
                if (!string.IsNullOrWhiteSpace(s)) tr.TextCues.Add(s);
            }
            else if (tr.IsPgs && tr.PgsState != null)
            {
                tr.PgsState.FeedPacket(payload);
            }
        }

        private static byte[] DecodeBlockPayload(byte[] buf, int offset, int length, MkvSubTrackMeta tr)
        {
            if (length <= 0 || length > 2 * 1024 * 1024) return null;
            if (tr.CompAlgo == 0) // zlib
            {
                try
                {
                    // Skip 2-byte zlib header (typically 0x78 0x9C / 0x78 0x01 / 0x78 0xDA)
                    int skip = (length >= 2 && (buf[offset] & 0x0F) == 8) ? 2 : 0;
                    using (var ms = new MemoryStream(buf, offset + skip, length - skip))
                    using (var ds = new DeflateStream(ms, CompressionMode.Decompress))
                    using (var outMs = new MemoryStream())
                    {
                        byte[] tmp = new byte[4096];
                        int n;
                        while ((n = ds.Read(tmp, 0, tmp.Length)) > 0)
                        {
                            outMs.Write(tmp, 0, n);
                            if (outMs.Length > 4 * 1024 * 1024) return null;
                        }
                        return outMs.ToArray();
                    }
                }
                catch { return null; }
            }
            if (tr.CompAlgo == 3 && tr.StripHeader != null && tr.StripHeader.Length > 0)
            {
                byte[] res = new byte[tr.StripHeader.Length + length];
                Buffer.BlockCopy(tr.StripHeader, 0, res, 0, tr.StripHeader.Length);
                Buffer.BlockCopy(buf, offset, res, tr.StripHeader.Length, length);
                return res;
            }
            byte[] copy = new byte[length];
            Buffer.BlockCopy(buf, offset, copy, 0, length);
            return copy;
        }

        /* ==================== EBML VINT HELPERS ==================== */

        private static bool ReadElementHeader(byte[] data, int pos, int end, out uint id, out int idLen, out long size, out int szLen)
        {
            id = 0; idLen = 0; size = 0; szLen = 0;
            if (pos >= end) return false;
            byte b0 = data[pos];
            if (b0 == 0) return false;
            if ((b0 & 0x80) != 0) idLen = 1;
            else if ((b0 & 0x40) != 0) idLen = 2;
            else if ((b0 & 0x20) != 0) idLen = 3;
            else if ((b0 & 0x10) != 0) idLen = 4;
            else return false;

            if (pos + idLen >= end) return false;
            uint v = 0;
            for (int i = 0; i < idLen; i++) v = (v << 8) | data[pos + i];
            id = v;
            return ReadVintSize(data, pos + idLen, end, out size, out szLen);
        }

        private static bool ReadVintSize(byte[] data, int pos, int end, out long size, out int szLen)
        {
            size = 0; szLen = 0;
            if (pos >= end) return false;
            byte b0 = data[pos];
            if (b0 == 0) return false;
            int mask = 0x80;
            int len = 1;
            while (len <= 8 && (b0 & mask) == 0)
            {
                mask >>= 1;
                len++;
            }
            if (len > 8 || pos + len > end) return false;

            long val = b0 & (mask - 1);
            long allOnes = mask - 1;
            for (int i = 1; i < len; i++)
            {
                val = (val << 8) | data[pos + i];
                allOnes = (allOnes << 8) | 0xFF;
            }
            szLen = len;
            size = (val == allOnes) ? -1 : val; // -1 = unknown size
            return true;
        }

        private static ulong ReadUIntBE(byte[] data, int start, int len)
        {
            ulong v = 0;
            int take = Math.Min(len, 8);
            for (int i = 0; i < take; i++) v = (v << 8) | data[start + i];
            return v;
        }

        /* ==================== PGS BITMAP DECODER & STRUCTURAL ANALYZER ==================== */

        private sealed class PgsPaletteEntry
        {
            public byte Y;
            public byte Alpha;
        }

        private sealed class PgsObjectBuf
        {
            public int Width;
            public int Height;
            public MemoryStream Rle = new MemoryStream();
            public bool Complete;
        }

        private sealed class PgsCompRef
        {
            public int ObjId;
            public int YPos;
        }

        internal sealed class LineMetrics
        {
            public int GlobalY;
            public int Height;
            public int Width;
            public double TopToMid;
            public double MedianWidthRatio;
            public double AvgCrossings;
            public double NarrowFrac;
            public double SquareFrac;
            public int WordSpaces;
            public double CjkScore;
            public double LatinScore;
        }

        internal sealed class PgsTrackState
        {
            private readonly PgsPaletteEntry[] _palette = new PgsPaletteEntry[256];
            private bool _hasPalette;
            private readonly Dictionary<int, PgsObjectBuf> _objects = new Dictionary<int, PgsObjectBuf>();
            private readonly List<PgsCompRef> _compRefs = new List<PgsCompRef>();

            public int FramesAnalyzed;
            public int DualFrames;
            public int ZhOnlyFrames;
            public int EnOnlyFrames;

            public void FeedPacket(byte[] data)
            {
                if (data == null || data.Length < 3 || FramesAnalyzed >= 16) return;
                int pos = 0;
                while (pos + 3 <= data.Length)
                {
                    // Handle optional 10-byte .sup header ("PG" + 4-byte PTS + 4-byte DTS)
                    if (pos + 13 <= data.Length && data[pos] == 0x50 && data[pos + 1] == 0x47)
                        pos += 10;

                    byte segType = data[pos];
                    int segLen = (data[pos + 1] << 8) | data[pos + 2];
                    int bodyStart = pos + 3;
                    if (bodyStart + segLen > data.Length) break;

                    HandleSegment(segType, data, bodyStart, segLen);
                    pos = bodyStart + segLen;
                }
            }

            private void HandleSegment(byte segType, byte[] data, int start, int len)
            {
                if (segType == 0x16) // PCS (Presentation Composition Segment)
                {
                    FlushPendingDisplaySet();
                    _compRefs.Clear();
                    _objects.Clear();
                    if (len >= 11)
                    {
                        int numComp = data[start + 10];
                        int p = start + 11;
                        for (int c = 0; c < numComp && p + 8 <= start + len; c++)
                        {
                            int objId = (data[p] << 8) | data[p + 1];
                            int cropFlag = data[p + 3];
                            int yPos = (data[p + 6] << 8) | data[p + 7];
                            _compRefs.Add(new PgsCompRef { ObjId = objId, YPos = yPos });
                            p += (cropFlag == 0x40) ? 16 : 8;
                        }
                    }
                }
                else if (segType == 0x14) // PDS (Palette Definition Segment)
                {
                    if (len >= 2)
                    {
                        for (int p = start + 2; p + 5 <= start + len; p += 5)
                        {
                            byte id = data[p];
                            byte y = data[p + 1];
                            byte a = data[p + 4];
                            _palette[id] = new PgsPaletteEntry { Y = y, Alpha = a };
                            _hasPalette = true;
                        }
                    }
                }
                else if (segType == 0x15) // ODS (Object Definition Segment)
                {
                    if (len < 4) return;
                    int objId = (data[start] << 8) | data[start + 1];
                    byte seq = data[start + 3];
                    bool isFirst = (seq & 0x80) != 0;
                    bool isLast = (seq & 0x40) != 0;

                    if (isFirst)
                    {
                        if (len < 11) return;
                        int w = (data[start + 7] << 8) | data[start + 8];
                        int h = (data[start + 9] << 8) | data[start + 10];
                        if (w <= 0 || h <= 0 || w > 3840 || h > 2160) return;
                        var ob = new PgsObjectBuf { Width = w, Height = h };
                        int rleLen = len - 11;
                        if (rleLen > 0) ob.Rle.Write(data, start + 11, rleLen);
                        ob.Complete = isLast;
                        _objects[objId] = ob;
                    }
                    else
                    {
                        PgsObjectBuf ob;
                        if (_objects.TryGetValue(objId, out ob) && !ob.Complete)
                        {
                            int rleLen = len - 4;
                            if (rleLen > 0 && ob.Rle.Length + rleLen <= 512 * 1024)
                                ob.Rle.Write(data, start + 4, rleLen);
                            if (isLast) ob.Complete = true;
                        }
                    }
                }
                else if (segType == 0x80) // END of Display Set
                {
                    FlushPendingDisplaySet();
                }
            }

            public void FlushPendingDisplaySet()
            {
                if (_objects.Count == 0 || FramesAnalyzed >= 16)
                {
                    _objects.Clear();
                    return;
                }

                var allLines = new List<LineMetrics>();
                if (_compRefs.Count > 0)
                {
                    for (int i = 0; i < _compRefs.Count; i++)
                    {
                        PgsObjectBuf ob;
                        if (_objects.TryGetValue(_compRefs[i].ObjId, out ob) && ob.Complete)
                            ExtractLinesFromObject(ob, _compRefs[i].YPos, allLines);
                    }
                }
                else
                {
                    int fallbackY = 0;
                    foreach (var kv in _objects)
                    {
                        if (kv.Value.Complete)
                        {
                            ExtractLinesFromObject(kv.Value, fallbackY, allLines);
                            fallbackY += kv.Value.Height + 20;
                        }
                    }
                }

                _objects.Clear();
                if (allLines.Count == 0) return;

                allLines.Sort(delegate(LineMetrics a, LineMetrics b) { return a.GlobalY.CompareTo(b.GlobalY); });
                ClassifyDisplaySetLines(allLines);
            }

            private void ExtractLinesFromObject(PgsObjectBuf ob, int yOffset, List<LineMetrics> dest)
            {
                if (ob.Width < 36 || ob.Height < 14) return;
                byte[] idxPixels = DecodePgsRle(ob.Rle.ToArray(), ob.Width, ob.Height);
                if (idxPixels == null) return;

                bool[] fg = BinarizeForeground(idxPixels, ob.Width, ob.Height, _palette, _hasPalette);
                if (fg == null) return;

                var lines = ExtractAndScoreBitmapLines(fg, ob.Width, ob.Height, yOffset);
                if (lines.Count > 0) dest.AddRange(lines);
            }

            private void ClassifyDisplaySetLines(List<LineMetrics> lines)
            {
                int cjkLines = 0;
                int latinLines = 0;
                int maxCjkHeight = 0;

                for (int i = 0; i < lines.Count; i++)
                {
                    var lm = lines[i];
                    if (lm.CjkScore >= lm.LatinScore + 1.0)
                    {
                        cjkLines++;
                        if (lm.Height > maxCjkHeight) maxCjkHeight = lm.Height;
                    }
                    else if (lm.LatinScore >= lm.CjkScore + 1.0)
                    {
                        latinLines++;
                    }
                }

                // Multi-line bilingual height-ratio tie-breaker:
                // When an upper line is clearly CJK and a lower line is noticeably shorter (<= 0.80x height)
                // and leans Latin (not clearly CJK), count the lower line as Latin.
                if (cjkLines >= 1 && latinLines == 0 && lines.Count >= 2 && maxCjkHeight >= 22)
                {
                    for (int i = 0; i < lines.Count; i++)
                    {
                        var lm = lines[i];
                        if (lm.Height <= maxCjkHeight * 0.80 && lm.LatinScore >= lm.CjkScore - 0.5)
                        {
                            latinLines++;
                            break;
                        }
                    }
                }

                if (cjkLines == 0 && latinLines == 0) return;

                FramesAnalyzed++;
                if (cjkLines >= 1 && latinLines >= 1) DualFrames++;
                else if (cjkLines >= 1) ZhOnlyFrames++;
                else EnOnlyFrames++;
            }

            public string Classify(out int samples)
            {
                samples = FramesAnalyzed;
                if (FramesAnalyzed == 0) return "";
                if ((DualFrames >= 2 && (double)DualFrames / FramesAnalyzed >= 0.35) ||
                    (DualFrames >= 1 && FramesAnalyzed <= 2))
                    return "dual";
                if ((double)(ZhOnlyFrames + DualFrames) / FramesAnalyzed >= 0.55)
                    return "zh";
                if ((double)EnOnlyFrames / FramesAnalyzed >= 0.60)
                    return "en";
                return "";
            }
        }

        internal static byte[] DecodePgsRle(byte[] rle, int width, int height)
        {
            if (rle == null || width <= 0 || height <= 0 || (long)width * height > 4 * 1024 * 1024)
                return null;
            byte[] pixels = new byte[width * height];
            int x = 0, y = 0;
            int i = 0, len = rle.Length;

            while (i < len && y < height)
            {
                byte b = rle[i++];
                if (b != 0)
                {
                    if (x < width) pixels[y * width + x++] = b;
                    continue;
                }
                if (i >= len) break;
                byte c = rle[i++];
                if (c == 0)
                {
                    x = 0;
                    y++;
                    continue;
                }
                int flag = c >> 6;
                int count = c & 0x3F;
                byte color = 0;
                if (flag == 1)
                {
                    if (i >= len) break;
                    count = (count << 8) | rle[i++];
                }
                else if (flag == 2)
                {
                    if (i >= len) break;
                    color = rle[i++];
                }
                else if (flag == 3)
                {
                    if (i + 1 >= len) break;
                    count = (count << 8) | rle[i++];
                    color = rle[i++];
                }

                if (color == 0)
                {
                    x = Math.Min(width, x + count);
                }
                else
                {
                    int rowOff = y * width;
                    int endX = Math.Min(width, x + count);
                    for (int px = x; px < endX; px++) pixels[rowOff + px] = color;
                    x = endX;
                }
            }
            return pixels;
        }

        private static bool[] BinarizeForeground(byte[] idxPixels, int width, int height, PgsPaletteEntry[] palette, bool hasPalette)
        {
            int n = width * height;
            bool[] fg = new bool[n];

            if (hasPalette)
            {
                // Find the 90th-percentile luminance among opaque pixels to cleanly separate bright glyph body from dark outline
                int[] yHist = new int[256];
                int opaqueTotal = 0;
                for (int i = 0; i < n; i++)
                {
                    var pe = palette[idxPixels[i]];
                    if (pe != null && pe.Alpha >= 128)
                    {
                        yHist[pe.Y]++;
                        opaqueTotal++;
                    }
                }
                if (opaqueTotal < 60) return null;

                int target = (int)(opaqueTotal * 0.90);
                int acc = 0, y90 = 200;
                for (int yv = 0; yv < 256; yv++)
                {
                    acc += yHist[yv];
                    if (acc >= target) { y90 = yv; break; }
                }
                int thresh = Math.Max(90, (int)(y90 * 0.62));
                int fgCount = 0;
                for (int i = 0; i < n; i++)
                {
                    var pe = palette[idxPixels[i]];
                    if (pe != null && pe.Alpha >= 128 && pe.Y >= thresh)
                    {
                        fg[i] = true;
                        fgCount++;
                    }
                }
                return fgCount >= 50 ? fg : null;
            }
            else
            {
                // Fallback if no PDS was seen yet: treat any non-zero index as foreground (skip if image looks solid)
                int fgCount = 0;
                for (int i = 0; i < n; i++)
                {
                    if (idxPixels[i] != 0) { fg[i] = true; fgCount++; }
                }
                if (fgCount < 50 || fgCount > n * 0.75) return null;
                return fg;
            }
        }

        internal static List<LineMetrics> ExtractAndScoreBitmapLines(bool[] fg, int width, int height, int yOffset)
        {
            var result = new List<LineMetrics>();
            int[] rowInk = new int[height];
            for (int y = 0; y < height; y++)
            {
                int rowOff = y * width;
                int sum = 0;
                for (int x = 0; x < width; x++)
                    if (fg[rowOff + x]) sum++;
                rowInk[y] = sum;
            }

            // Segment horizontal text bands (allow 2px internal vertical gap within a line, e.g. dotted 'i'/'j' or split Chinese radicals)
            var rawBands = new List<int[]>();
            int yCur = 0;
            while (yCur < height)
            {
                while (yCur < height && rowInk[yCur] < 3) yCur++;
                if (yCur >= height) break;
                int y0 = yCur;
                int emptyStreak = 0;
                int lastActive = yCur;
                while (yCur < height)
                {
                    if (rowInk[yCur] >= 3)
                    {
                        lastActive = yCur;
                        emptyStreak = 0;
                    }
                    else
                    {
                        emptyStreak++;
                        if (emptyStreak >= 3) break;
                    }
                    yCur++;
                }
                int y1 = lastActive;
                int bh = y1 - y0 + 1;
                if (bh >= 14) rawBands.Add(new[] { y0, y1 });
            }

            // Merge tiny detached accent/dot band right above a main line (gap <= 3px, dot band <= 6px)
            for (int b = 0; b < rawBands.Count; b++)
            {
                int y0 = rawBands[b][0];
                int y1 = rawBands[b][1];
                var lm = ScoreSingleLine(fg, width, rowInk, y0, y1, yOffset + y0);
                if (lm != null) result.Add(lm);
            }
            return result;
        }

        private static LineMetrics ScoreSingleLine(bool[] fg, int width, int[] rowInk, int y0, int y1, int globalY)
        {
            int H = y1 - y0 + 1;
            if (H < 14) return null;

            int[] colInk = new int[width];
            int totalInk = 0;
            int minX = width, maxX = -1;
            int crossingCols = 0;
            int totalCrossings = 0;

            for (int x = 0; x < width; x++)
            {
                int cSum = 0;
                bool prev = false;
                int runs = 0;
                for (int y = y0; y <= y1; y++)
                {
                    bool on = fg[y * width + x];
                    if (on)
                    {
                        cSum++;
                        if (!prev) runs++;
                    }
                    prev = on;
                }
                colInk[x] = cSum;
                if (cSum > 0)
                {
                    totalInk += cSum;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    crossingCols++;
                    totalCrossings += runs;
                }
            }

            int activeW = maxX - minX + 1;
            if (activeW < 30 || totalInk < 60 || crossingCols < 15) return null;

            // Feature 1: Vertical ink profile (top ascender band vs middle x-height band)
            int tStart = y0 + (int)(H * 0.06);
            int tEnd = y0 + Math.Max((int)(H * 0.06), (int)(H * 0.24));
            int mStart = y0 + (int)(H * 0.38);
            int mEnd = y0 + Math.Max((int)(H * 0.38), (int)(H * 0.66));
            double topAvg = AvgSlice(rowInk, tStart, tEnd);
            double midAvg = AvgSlice(rowInk, mStart, mEnd);
            double topToMid = midAvg > 0 ? topAvg / midAvg : 1.0;

            // Feature 2 & 4: Glyph column-run width distribution & inter-word gap analysis
            var segWidths = new List<int>();
            var gaps = new List<int>();
            int xCur = minX;
            int prevSegEnd = -1;
            while (xCur <= maxX)
            {
                while (xCur <= maxX && colInk[xCur] == 0) xCur++;
                if (xCur > maxX) break;
                int sx0 = xCur;
                int segInk = 0;
                while (xCur <= maxX && colInk[xCur] > 0)
                {
                    segInk += colInk[xCur];
                    xCur++;
                }
                int sx1 = xCur - 1;
                int sw = sx1 - sx0 + 1;
                // Ignore tiny punctuation specks (periods/commas/quotes)
                if (sw >= Math.Max(2, (int)(H * 0.10)) && segInk >= Math.Max(4, (int)(H * 0.25)))
                {
                    if (prevSegEnd >= 0)
                    {
                        int gap = sx0 - prevSegEnd - 1;
                        if (gap > 0) gaps.Add(gap);
                    }
                    segWidths.Add(sw);
                    prevSegEnd = sx1;
                }
            }

            if (segWidths.Count < 3) return null;

            // Merge sub-components of split left-right CJK radicals ONLY? No — keep raw runs,
            // because even with left-right CJK radicals, most CJK characters are connected or wide,
            // while Latin letters have consistently narrow runs AND low vertical crossings AND low topToMid!
            var sortedW = new List<int>(segWidths);
            sortedW.Sort();
            double medW = sortedW[sortedW.Count / 2] / (double)H;

            int narrowCount = 0, squareCount = 0;
            for (int i = 0; i < segWidths.Count; i++)
            {
                double r = segWidths[i] / (double)H;
                if (r <= 0.55) narrowCount++;
                else if (r >= 0.68 && r <= 1.35) squareCount++;
            }
            double narrowFrac = (double)narrowCount / segWidths.Count;
            double squareFrac = (double)squareCount / segWidths.Count;

            // Feature 3: Average vertical stroke crossings per ink column
            double avgCrossings = (double)totalCrossings / crossingCols;

            // Feature 4: Word spaces (gaps significantly wider than typical inter-glyph gap)
            int wordSpaces = 0;
            if (gaps.Count >= 3)
            {
                var sortedG = new List<int>(gaps);
                sortedG.Sort();
                int medGap = sortedG[sortedG.Count / 2];
                double wordGapThresh = Math.Max(H * 0.26, medGap * 2.2);
                for (int i = 0; i < gaps.Count; i++)
                    if (gaps[i] >= wordGapThresh) wordSpaces++;
            }

            double cjkScore = 0;
            double latinScore = 0;

            if (medW >= 0.68) cjkScore += 2.5;
            else if (medW <= 0.56) latinScore += 2.5;

            if (avgCrossings >= 2.15) cjkScore += 2.2;
            else if (avgCrossings <= 1.88) latinScore += 2.2;

            // High top-to-mid ink is shared by CJK and ALL-CAPS Latin, so only credit CJK when stroke density isn't low
            if (topToMid >= 0.66 && avgCrossings >= 1.95) cjkScore += 1.8;
            else if (topToMid <= 0.52) latinScore += 2.3;

            if (squareFrac >= 0.45 && avgCrossings >= 1.95) cjkScore += 1.5;
            if (narrowFrac >= 0.52) latinScore += 1.5;

            if (wordSpaces >= 2) latinScore += (avgCrossings <= 1.92 ? 2.2 : 1.3);

            return new LineMetrics
            {
                GlobalY = globalY,
                Height = H,
                Width = activeW,
                TopToMid = topToMid,
                MedianWidthRatio = medW,
                AvgCrossings = avgCrossings,
                NarrowFrac = narrowFrac,
                SquareFrac = squareFrac,
                WordSpaces = wordSpaces,
                CjkScore = cjkScore,
                LatinScore = latinScore
            };
        }

        private static double AvgSlice(int[] arr, int s, int e)
        {
            if (s < 0) s = 0;
            if (e >= arr.Length) e = arr.Length - 1;
            if (e < s) return 0;
            double sum = 0;
            for (int i = s; i <= e; i++) sum += arr[i];
            return sum / (e - s + 1);
        }
    }
}
