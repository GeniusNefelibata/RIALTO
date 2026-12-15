using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Rialto
{
    /// <summary>
    /// Built-in zero-privilege localhost HTTP Range streaming proxy.
    /// Stream the first response immediately. Bound subsequent reads on large media.
    /// </summary>
    public sealed class LocalStreamProxy : IDisposable
    {
        private static readonly byte[] CancelledRange = new byte[0];
        private const int MIB = 1024 * 1024;
        private const int MAX_ACCEL_CONCURRENCY = 10;
        private const int PREFETCH_AHEAD = MAX_ACCEL_CONCURRENCY + 2;
        private const int MAX_CACHED_CHUNKS = 24;
        private const int HEADER_CACHE_MAX = 1024 * 1024;
        private const int TAIL_CACHE_MAX = 256 * 1024;
        private const int CONNECT_TIMEOUT_MS = 6500;
        private const int READ_STALL_TIMEOUT_MS = 7500;
        private const int MAX_CHUNK_ATTEMPTS = 4;
        public int HedgeDelayMs = 2000;

        // One writer per range. All consumers may read the immutable prefix.
        // Wake readers in batches only when mpv actually catches up with prefetch.
        private sealed class ChunkRead
        {
            public byte[] Data;
            public Task<byte[]> Complete;
            private int published;
            private TaskCompletionSource<bool> changed;

            public void Publish(int length)
            {
                if (length - published < 65536) return;
                TaskCompletionSource<bool> wake;
                lock (this)
                {
                    published = length;
                    wake = changed;
                    changed = null;
                }
                if (wake != null) wake.TrySetResult(true);
            }

            public async Task<int> AvailableAsync(int offset)
            {
                while (!Complete.IsCompleted)
                {
                    Task signal;
                    lock (this)
                    {
                        if (published > offset) return published;
                        if (changed == null)
                            changed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        signal = changed.Task;
                    }
                    await Task.WhenAny(signal, Complete).ConfigureAwait(false);
                }
                var result = await Complete.ConfigureAwait(false);
                if (Object.ReferenceEquals(result, CancelledRange)) return -1;
                return result == null ? 0 : result.Length;
            }
        }

        public sealed class StreamRefreshResult
        {
            public string Url;
            public string Cookie;
        }

        private sealed class StreamEntry
        {
            public string Token;
            public volatile string RemoteUrl;
            public volatile string Cookie;
            public string UserAgent;
            public string Referer;
            public string Origin;
            public string ContentType;
            public long TotalSize;
            public int ChunkSize;
            public long LastReadChunk = -1;
            public bool Segmented;
            public volatile int Ahead;
            public Func<CancellationToken, Task<StreamRefreshResult>> RefreshUrl;
            public readonly SemaphoreSlim RefreshLock = new SemaphoreSlim(1, 1);
            public long LastRefreshMs;
            public int RefreshCooldownMs = 12000;
            public readonly Dictionary<long, CancellationTokenSource> Speculative = new Dictionary<long, CancellationTokenSource>();
            public readonly Dictionary<long, CancellationTokenSource> DemandSources = new Dictionary<long, CancellationTokenSource>();
            public readonly object CacheLock = new object();
            public byte[] HeaderCache; // bytes 0 .. HeaderCache.Length-1
            public long TailCacheStart = -1;
            public byte[] TailCache;   // bytes TailCacheStart .. TailCacheStart+TailCache.Length-1
            public readonly Dictionary<long, byte[]> Chunks = new Dictionary<long, byte[]>();
            public readonly Dictionary<long, ChunkRead> InFlight = new Dictionary<long, ChunkRead>();
            public readonly LinkedList<long> Lru = new LinkedList<long>();
            public readonly CancellationTokenSource Cts = new CancellationTokenSource();
        }

        private static readonly Lazy<LocalStreamProxy> _lazy = new Lazy<LocalStreamProxy>(() => new LocalStreamProxy());
        public static LocalStreamProxy Instance { get { return _lazy.Value; } }

        private readonly HttpClient _http;
        // Reserve independent slots for uncached seeks and hedged retries so rapid seeks cannot starve active playback.
        private readonly SemaphoreSlim _readerSlots = new SemaphoreSlim(4, 4);
        private readonly SemaphoreSlim _accelSlots = new SemaphoreSlim(MAX_ACCEL_CONCURRENCY, MAX_ACCEL_CONCURRENCY);
        private readonly ConcurrentDictionary<string, StreamEntry> _entries = new ConcurrentDictionary<string, StreamEntry>(StringComparer.Ordinal);
        private readonly object _startLock = new object();

        private TcpListener _listener;
        private CancellationTokenSource _serverCts;
        private int _port;
        private bool _disposed;

        // Rolling throughput measurement
        private long _bytesWindow;
        private long _windowStartMs;
        private double _lastSpeedBps;

        private LocalStreamProxy()
        {
            // Critical on .NET Framework 4.x: default connection limit is 2 per host
            try { ServicePointManager.DefaultConnectionLimit = 64; } catch { }
            try { ServicePointManager.Expect100Continue = false; } catch { }
            try { ServicePointManager.UseNagleAlgorithm = false; } catch { }

            var handler = new HttpClientHandler
            {
                UseCookies = false,
                AllowAutoRedirect = true,
                AutomaticDecompression = DecompressionMethods.None,
                UseProxy = false
            };
            _http = new HttpClient(handler)
            {
                Timeout = Timeout.InfiniteTimeSpan // Controlled per-operation with CTS so long direct streams never time out at 35s!
            };
            _windowStartMs = JsonHelper.NowMs();
        }

        public double CurrentSpeedBytesPerSec
        {
            get
            {
                long now = JsonHelper.NowMs();
                long elapsed = now - Interlocked.Read(ref _windowStartMs);
                if (elapsed > 5000) return 0;
                return _lastSpeedBps;
            }
        }

        private void RecordBytes(int count)
        {
            if (count <= 0) return;
            long total = Interlocked.Add(ref _bytesWindow, count);
            long now = JsonHelper.NowMs();
            long start = Interlocked.Read(ref _windowStartMs);
            long elapsed = now - start;
            if (elapsed >= 1000)
            {
                if (Interlocked.CompareExchange(ref _windowStartMs, now, start) == start)
                {
                    long snap = Interlocked.Exchange(ref _bytesWindow, 0);
                    _lastSpeedBps = (snap * 1000.0) / Math.Max(100, elapsed);
                }
            }
            else if (elapsed >= 250)
            {
                _lastSpeedBps = (total * 1000.0) / elapsed;
            }
        }

        public void EnsureStarted()
        {
            if (_disposed) throw new ObjectDisposedException("LocalStreamProxy");
            if (_listener != null && _port > 0) return;
            lock (_startLock)
            {
                if (_disposed) throw new ObjectDisposedException("LocalStreamProxy");
                if (_listener != null && _port > 0) return;
                _serverCts = new CancellationTokenSource();
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start(32);
                _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                Task.Run(() => AcceptLoopAsync(_serverCts.Token));
            }
        }

        public void ClearStreams()
        {
            foreach (var kv in _entries)
            {
                StreamEntry old;
                if (_entries.TryRemove(kv.Key, out old))
                {
                    try { old.Cts.Cancel(); } catch { }
                    lock (old.CacheLock)
                    {
                        old.HeaderCache = null;
                        old.TailCache = null;
                        old.Chunks.Clear();
                        old.InFlight.Clear();
                        old.Speculative.Clear();
                        old.DemandSources.Clear();
                        old.Lru.Clear();
                    }
                }
            }
        }

        public string RegisterStream(
            string remoteUrl,
            string cookie,
            string userAgent,
            string referer,
            string origin,
            long knownSize = 0,
            string ext = "mkv",
            Func<CancellationToken, Task<StreamRefreshResult>> refreshUrl = null,
            bool prefetchTail = false)
        {
            EnsureStarted();
            ClearStreams();

            string cleanExt = string.IsNullOrWhiteSpace(ext) ? "mkv" : ext.Trim().TrimStart('.').ToLowerInvariant();
            if (cleanExt.Length > 6) cleanExt = "mkv";
            string token = Guid.NewGuid().ToString("N").Substring(0, 14);
            var entry = new StreamEntry
            {
                Token = token,
                RemoteUrl = remoteUrl,
                Cookie = cookie ?? "",
                UserAgent = string.IsNullOrEmpty(userAgent) ? QuarkClient.PC_CLIENT_UA : userAgent,
                Referer = string.IsNullOrEmpty(referer) ? "https://pan.quark.cn/" : referer,
                Origin = origin ?? "",
                ContentType = GuessContentType(cleanExt),
                Ahead = knownSize >= 8L * 1024 * 1024 * 1024 ? 8 : (knownSize >= 2L * 1024 * 1024 * 1024 ? 4 : 2),
                // Reduce request overhead on large originals without adding connections.
                ChunkSize = knownSize >= 32L * 1024 * MIB ? 6 * MIB : 4 * MIB,
                Segmented = knownSize >= 64L * 1024 * 1024,
                TotalSize = knownSize > 0 ? knownSize : -1,
                RefreshUrl = refreshUrl
            };
            _entries[token] = entry;
            if (prefetchTail && knownSize > 4L * 1024 * 1024)
            {
                var _ = Task.Run(() => PrefetchTailAsync(entry));
            }
            return "http://127.0.0.1:" + _port + "/s/" + token + "." + cleanExt;
        }

        private async Task PrefetchTailAsync(StreamEntry entry)
        {
            try
            {
                var ct = entry.Cts.Token;
                long total = entry.TotalSize;
                if (total <= 4L * 1024 * 1024) return;
                long tailStart = Math.Max(0, total - TAIL_CACHE_MAX);
                long tailEnd = total - 1;
                using (var req = BuildUpstreamRequest(entry, tailStart, tailEnd))
                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    cts.CancelAfter(CONNECT_TIMEOUT_MS);
                    using (var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false))
                    using (cts.Token.Register(delegate { try { res.Dispose(); } catch { } }))
                    {
                        if (res.StatusCode != HttpStatusCode.PartialContent && res.StatusCode != HttpStatusCode.OK) return;
                        using (var s = await res.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var ms = new MemoryStream(TAIL_CACHE_MAX))
                        {
                            var buf = new byte[32768];
                            int n;
                            while ((n = await s.ReadAsync(buf, 0, buf.Length, cts.Token).ConfigureAwait(false)) > 0)
                            {
                                ms.Write(buf, 0, n);
                                RecordBytes(n);
                                if (ms.Length >= TAIL_CACHE_MAX) break;
                            }
                            if (ms.Length > 0)
                            {
                                byte[] arr = ms.ToArray();
                                lock (entry.CacheLock)
                                {
                                    if (entry.TailCache == null)
                                    {
                                        entry.TailCacheStart = tailStart;
                                        entry.TailCache = arr;
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch { /* passive tail prefetch is best-effort */ }
        }

        private static bool IsAuthOrExpiredStatus(HttpStatusCode code)
        {
            return code == HttpStatusCode.Unauthorized
                || code == HttpStatusCode.Forbidden
                || code == HttpStatusCode.Gone;
        }

        private async Task<bool> TryRefreshUrlAsync(StreamEntry entry, string failedUrl, CancellationToken ct)
        {
            if (entry == null || entry.RefreshUrl == null) return false;
            bool acquired = false;
            try
            {
                await entry.RefreshLock.WaitAsync(ct).ConfigureAwait(false);
                acquired = true;
                if (!string.Equals(entry.RemoteUrl, failedUrl, StringComparison.Ordinal))
                    return true;
                long now = JsonHelper.NowMs();
                if (entry.LastRefreshMs > 0 && now - entry.LastRefreshMs < entry.RefreshCooldownMs)
                    return false;
                using (var refreshCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    refreshCts.CancelAfter(8000);
                    StreamRefreshResult fresh = await entry.RefreshUrl(refreshCts.Token).ConfigureAwait(false);
                    if (fresh != null && !string.IsNullOrEmpty(fresh.Url))
                    {
                        entry.RemoteUrl = fresh.Url;
                        if (!string.IsNullOrEmpty(fresh.Cookie))
                            entry.Cookie = fresh.Cookie;
                        entry.LastRefreshMs = JsonHelper.NowMs();
                        return true;
                    }
                }
            }
            catch { }
            finally
            {
                if (acquired) { try { entry.RefreshLock.Release(); } catch { } }
            }
            return false;
        }

        private static string GuessContentType(string ext)
        {
            switch (ext)
            {
                case "mp4":
                case "m4v": return "video/mp4";
                case "mkv": return "video/x-matroska";
                case "webm": return "video/webm";
                case "ts":
                case "m2ts": return "video/mp2t";
                case "mov": return "video/quicktime";
                case "avi": return "video/x-msvideo";
                default: return "application/octet-stream";
            }
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client = null;
                bool failed = false;
                try
                {
                    client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    client.NoDelay = true;
                    client.SendBufferSize = 256 * 1024;
                    var captured = client;
                    var _ = Task.Run(() => HandleClientAsync(captured, ct));
                }
                catch
                {
                    if (client != null) { try { client.Close(); } catch { } }
                    failed = true;
                }
                if (failed)
                {
                    if (ct.IsCancellationRequested) break;
                    try { await Task.Delay(50, ct).ConfigureAwait(false); } catch { break; }
                }
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken serverCt)
        {
            using (client)
            using (var net = client.GetStream())
            {
                try
                {
                    string reqHead = await ReadHttpHeadersAsync(net, serverCt).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(reqHead)) return;

                    string[] lines = reqHead.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                    if (lines.Length == 0) return;
                    string[] reqLine = lines[0].Split(' ');
                    if (reqLine.Length < 2) return;
                    string method = reqLine[0].ToUpperInvariant();
                    string path = reqLine[1];
                    int qIdx = path.IndexOf('?');
                    if (qIdx >= 0) path = path.Substring(0, qIdx);

                    if (!path.StartsWith("/s/", StringComparison.Ordinal))
                    {
                        await WriteErrorAsync(net, 404, "Not Found").ConfigureAwait(false);
                        return;
                    }
                    string seg = path.Substring(3);
                    int dot = seg.IndexOf('.');
                    string token = dot > 0 ? seg.Substring(0, dot) : seg;

                    StreamEntry entry;
                    if (!_entries.TryGetValue(token, out entry))
                    {
                        await WriteErrorAsync(net, 404, "Stream Expired").ConfigureAwait(false);
                        return;
                    }

                    string rangeHdr = null;
                    for (int i = 1; i < lines.Length; i++)
                    {
                        int colon = lines[i].IndexOf(':');
                        if (colon > 0 && lines[i].Substring(0, colon).Trim().Equals("Range", StringComparison.OrdinalIgnoreCase))
                        {
                            rangeHdr = lines[i].Substring(colon + 1).Trim();
                            break;
                        }
                    }

                    using (var linked = CancellationTokenSource.CreateLinkedTokenSource(serverCt, entry.Cts.Token))
                    {
                        var ct = linked.Token;
                        if (entry.TotalSize <= 0)
                        {
                            bool probed = await ProbeSizeAsync(entry, ct).ConfigureAwait(false);
                            if (!probed || entry.TotalSize <= 0)
                            {
                                await WriteErrorAsync(net, 502, "Upstream Unavailable").ConfigureAwait(false);
                                return;
                            }
                        }

                        long total = entry.TotalSize;
                        long rangeStart = 0;
                        long rangeEnd = total - 1;
                        bool isRange = false;

                        if (!string.IsNullOrEmpty(rangeHdr) && rangeHdr.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
                        {
                            string spec = rangeHdr.Substring(6).Trim();
                            int comma = spec.IndexOf(',');
                            if (comma >= 0) spec = spec.Substring(0, comma).Trim();
                            int dash = spec.IndexOf('-');
                            if (dash >= 0)
                            {
                                string sPart = spec.Substring(0, dash).Trim();
                                string ePart = spec.Substring(dash + 1).Trim();
                                if (sPart.Length == 0 && ePart.Length > 0)
                                {
                                    long suffix;
                                    if (long.TryParse(ePart, out suffix) && suffix > 0)
                                    {
                                        rangeStart = Math.Max(0, total - suffix);
                                        rangeEnd = total - 1;
                                        isRange = true;
                                    }
                                }
                                else if (long.TryParse(sPart, out rangeStart))
                                {
                                    isRange = true;
                                    if (ePart.Length > 0 && long.TryParse(ePart, out rangeEnd))
                                    {
                                        if (rangeEnd >= total) rangeEnd = total - 1;
                                    }
                                    else
                                    {
                                        rangeEnd = total - 1;
                                    }
                                }
                            }
                        }

                        if (rangeStart < 0 || rangeStart >= total || rangeEnd < rangeStart)
                        {
                            string hdr416 = "HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */" + total + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                            byte[] b416 = Encoding.ASCII.GetBytes(hdr416);
                            await net.WriteAsync(b416, 0, b416.Length, ct).ConfigureAwait(false);
                            return;
                        }

                        if (method == "HEAD")
                        {
                            await WriteSuccessHeadersAsync(net, isRange, rangeStart, rangeEnd, total, entry.ContentType, ct).ConfigureAwait(false);
                            return;
                        }

                        bool headersSent = false;
                        long pos = rangeStart;

                        // 1. Instant RAM hit from passive header cache (bytes 0..512KB)
                        byte[] headSnap = null;
                        lock (entry.CacheLock) { headSnap = entry.HeaderCache; }
                        if (headSnap != null && pos < headSnap.Length)
                        {
                            await WriteSuccessHeadersAsync(net, isRange, rangeStart, rangeEnd, total, entry.ContentType, ct).ConfigureAwait(false);
                            headersSent = true;
                            int avail = headSnap.Length - (int)pos;
                            int need = (int)Math.Min(avail, rangeEnd - pos + 1);
                            await net.WriteAsync(headSnap, (int)pos, need, ct).ConfigureAwait(false);
                            pos += need;
                            if (pos > rangeEnd) return;
                        }

                        // 2. Instant RAM hit from passive EOF tail cache (MKV Cues / MP4 moov)
                        byte[] tailSnap = null;
                        long tailStart = -1;
                        lock (entry.CacheLock)
                        {
                            tailSnap = entry.TailCache;
                            tailStart = entry.TailCacheStart;
                        }
                        if (tailSnap != null && tailStart >= 0 && pos >= tailStart && pos < tailStart + tailSnap.Length)
                        {
                            if (!headersSent)
                            {
                                await WriteSuccessHeadersAsync(net, isRange, rangeStart, rangeEnd, total, entry.ContentType, ct).ConfigureAwait(false);
                                headersSent = true;
                            }
                            int off = (int)(pos - tailStart);
                            int avail = tailSnap.Length - off;
                            int need = (int)Math.Min(avail, rangeEnd - pos + 1);
                            await net.WriteAsync(tailSnap, off, need, ct).ConfigureAwait(false);
                            pos += need;
                            if (pos > rangeEnd) return;
                        }

                        // Return the first bytes as they arrive. For large files keep later requests bounded.
                        // Small files and short probes need no speculative reads.
                        bool tailProbe = pos > 0 && total - pos <= 8L * 1024 * 1024;
                        if (!entry.Segmented || pos < HEADER_CACHE_MAX || tailProbe || rangeEnd - pos < entry.ChunkSize)
                        {
                            long directEnd = entry.Segmented && pos < HEADER_CACHE_MAX ? Math.Min(rangeEnd, HEADER_CACHE_MAX - 1L) : rangeEnd;
                            long next = await StreamDirectPassthroughAsync(entry, net, isRange, rangeStart, rangeEnd,
                                total, pos, headersSent, ct, directEnd).ConfigureAwait(false);
                            if (next < 0 || next > rangeEnd) return;
                            pos = next;
                            headersSent = true;
                        }

                        while (pos <= rangeEnd && !ct.IsCancellationRequested)
                        {
                            long chunkIdx = 1 + (pos - HEADER_CACHE_MAX) / entry.ChunkSize;
                            if (pos == rangeStart && rangeEnd - pos > 4L * entry.ChunkSize)
                            {
                                DropDistantPrefetch(entry, chunkIdx);
                                if (entry.TotalSize >= 16L * 1024 * 1024 * 1024) entry.Ahead = PREFETCH_AHEAD;
                            }
                            if (client.Client.Poll(0, SelectMode.SelectRead) && client.Available == 0) return;
                            entry.LastReadChunk = chunkIdx;

                            var demand = GetOrFetchChunk(entry, chunkIdx);
                            if (rangeEnd - pos >= entry.ChunkSize) TriggerPrefetch(entry, chunkIdx);
                            long chunkStart = HEADER_CACHE_MAX + (chunkIdx - 1) * entry.ChunkSize;
                            long chunkEnd = Math.Min(total - 1, chunkStart + entry.ChunkSize - 1);
                            int chunkLen = (int)(chunkEnd - chunkStart + 1);
                            int offset = (int)(pos - chunkStart);
                            ChunkRead activeRead = demand;
                            int activeBase = 0;
                            CancellationTokenSource hedgeCts = null;
                            try
                            {
                                do
                                {
                                    int relOff = offset - activeBase;
                                    Task<int> waitTask = activeRead.AvailableAsync(relOff);
                                    int available;
                                    if (hedgeCts == null && !waitTask.IsCompleted && !activeRead.Complete.IsCompleted && HedgeDelayMs > 0)
                                    {
                                        Task delayTask = Task.Delay(HedgeDelayMs, ct);
                                        Task first = await Task.WhenAny(waitTask, delayTask).ConfigureAwait(false);
                                        if (first == waitTask)
                                        {
                                            available = await waitTask.ConfigureAwait(false);
                                        }
                                        else
                                        {
                                            ct.ThrowIfCancellationRequested();
                                            // Demand chunk stalled on slow CDN node: race a hedged reader on reserved lane.
                                            hedgeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                                            var hedgeRead = new ChunkRead();
                                            int hedgeBase = offset;
                                            hedgeRead.Complete = FetchRangeBytesAsync(entry, chunkStart + hedgeBase, chunkEnd, hedgeRead, _readerSlots, hedgeCts.Token);
                                            Task<int> hedgeWait = hedgeRead.AvailableAsync(0);
                                            Task winner = await Task.WhenAny(waitTask, hedgeWait).ConfigureAwait(false);
                                            if (winner == hedgeWait)
                                            {
                                                int hAvail = await hedgeWait.ConfigureAwait(false);
                                                if (hAvail > 0)
                                                {
                                                    activeRead = hedgeRead;
                                                    activeBase = hedgeBase;
                                                    available = hAvail;
                                                }
                                                else
                                                {
                                                    available = await waitTask.ConfigureAwait(false);
                                                }
                                            }
                                            else
                                            {
                                                try { hedgeCts.Cancel(); } catch { }
                                                available = await waitTask.ConfigureAwait(false);
                                            }
                                        }
                                    }
                                    else
                                    {
                                        available = await waitTask.ConfigureAwait(false);
                                    }

                                    if (available <= (offset - activeBase) && activeRead != demand && !ct.IsCancellationRequested)
                                    {
                                        // Hedged reader failed mid-chunk; fall back to the original demand chunk before aborting.
                                        activeRead = demand;
                                        activeBase = 0;
                                        available = await activeRead.AvailableAsync(offset).ConfigureAwait(false);
                                    }
                                    if (available < 0 && !ct.IsCancellationRequested)
                                    {
                                        activeRead = GetOrFetchChunk(entry, chunkIdx);
                                        activeBase = 0;
                                        relOff = offset;
                                        available = await activeRead.AvailableAsync(relOff).ConfigureAwait(false);
                                    }
                                    if (available <= (offset - activeBase))
                                    {
                                        if (!headersSent)
                                            await WriteErrorAsync(net, 502, "Upstream Read Failed").ConfigureAwait(false);
                                        return;
                                    }
                                    if (!headersSent)
                                    {
                                        await WriteSuccessHeadersAsync(net, isRange, rangeStart, rangeEnd, total, entry.ContentType, ct).ConfigureAwait(false);
                                        headersSent = true;
                                    }
                                    int curRel = offset - activeBase;
                                    int need = (int)Math.Min(available - curRel, rangeEnd - pos + 1);
                                    await net.WriteAsync(activeRead.Data, curRel, need, ct).ConfigureAwait(false);
                                    offset += need;
                                    pos += need;
                                } while (offset < chunkLen && pos <= rangeEnd && !ct.IsCancellationRequested);
                            }
                            finally
                            {
                                if (hedgeCts != null)
                                {
                                    try { hedgeCts.Cancel(); } catch { }
                                    try { hedgeCts.Dispose(); } catch { }
                                }
                            }
                        }
                    }
                }
                catch
                {
                    // Normal when libmpv aborts a Range connection during header probe, seek, or stop
                }
            }
        }

        /// <summary>
        /// Forward a contiguous range without waiting for a complete chunk.
        /// Return the next aligned offset, or -1 after an error or completed response.
        /// </summary>
        private async Task<long> StreamDirectPassthroughAsync(
            StreamEntry entry,
            NetworkStream net,
            bool isRange,
            long headerStart,
            long rangeEnd,
            long total,
            long pos,
            bool headersSent,
            CancellationToken ct, long directEnd)
        {
            bool captureHeader = (pos == 0 && entry.HeaderCache == null);
            bool captureTail = (pos >= total - TAIL_CACHE_MAX && total > 4 * 1024 * 1024 && entry.TailCache == null);
            MemoryStream headBuf = captureHeader ? new MemoryStream(HEADER_CACHE_MAX) : null;
            MemoryStream tailBuf = captureTail ? new MemoryStream((int)Math.Min(TAIL_CACHE_MAX, directEnd - pos + 1)) : null;
            long tailCaptureStart = pos;


            bool detached = false, prefetched = false;

            try
            {
                int attempt = 0;
                while (attempt < 3 && pos <= directEnd && !ct.IsCancellationRequested)
                {
                    bool shouldRetry = false;
                    bool refreshedNow = false;
                    bool madeProgress = false;
                    string urlSnap = entry.RemoteUrl;
                    using (var req = BuildUpstreamRequest(entry, pos, directEnd))
                    using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        connectCts.CancelAfter(CONNECT_TIMEOUT_MS);
                        HttpResponseMessage res = null;
                        bool sendFailed = false;
                        try
                        {
                            res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, connectCts.Token).ConfigureAwait(false);
                            connectCts.CancelAfter(Timeout.Infinite);
                        }
                        catch
                        {
                            if (ct.IsCancellationRequested) return -1;
                            sendFailed = true;
                        }
                        if (sendFailed)
                        {
                            if (attempt >= 1) refreshedNow = await TryRefreshUrlAsync(entry, urlSnap, ct).ConfigureAwait(false);
                            shouldRetry = (attempt < 2);
                        }

                        if (res != null)
                        {
                            using (res)
                            {
                                bool validStatus = false;
                                if (res.StatusCode == HttpStatusCode.PartialContent)
                                {
                                    var cr = res.Content.Headers.ContentRange;
                                    validStatus = (cr == null || !cr.From.HasValue || cr.From.Value == pos);
                                }
                                else if (res.StatusCode == HttpStatusCode.OK && pos == 0)
                                {
                                    validStatus = true;
                                }

                                if (!validStatus)
                                {
                                    if (IsAuthOrExpiredStatus(res.StatusCode))
                                        refreshedNow = await TryRefreshUrlAsync(entry, urlSnap, ct).ConfigureAwait(false);
                                    shouldRetry = (attempt < 2 && (refreshedNow || !IsAuthOrExpiredStatus(res.StatusCode)));
                                }
                                else
                                {
                                    if (!headersSent)
                                    {
                                        await WriteSuccessHeadersAsync(net, isRange, headerStart, rangeEnd, total, entry.ContentType, ct).ConfigureAwait(false);
                                        headersSent = true;
                                    }

                                    using (var upstream = await res.Content.ReadAsStreamAsync().ConfigureAwait(false))
                                    using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                                    using (readCts.Token.Register(delegate { try { res.Dispose(); } catch { } }))
                                    {
                                        var buf = new byte[32768];
                                        while (pos <= directEnd && !ct.IsCancellationRequested)
                                        {
                                            int want = (int)Math.Min(buf.Length, directEnd - pos + 1);
                                            readCts.CancelAfter(READ_STALL_TIMEOUT_MS);
                                            int n;
                                            try
                                            {
                                                n = await upstream.ReadAsync(buf, 0, want, readCts.Token).ConfigureAwait(false);
                                            }
                                            catch
                                            {
                                                break;
                                            }
                                            if (n <= 0) break;
                                            madeProgress = true;

                                            // Passively capture header/tail into RAM without delaying playback
                                            if (headBuf != null && headBuf.Length < HEADER_CACHE_MAX)
                                            {
                                                int take = (int)Math.Min(n, HEADER_CACHE_MAX - headBuf.Length);
                                                headBuf.Write(buf, 0, take);
                                                if (headBuf.Length >= HEADER_CACHE_MAX || pos + n > directEnd)
                                                {
                                                    byte[] arr = headBuf.ToArray();
                                                    lock (entry.CacheLock) { if (entry.HeaderCache == null) entry.HeaderCache = arr; }
                                                    headBuf.Dispose();
                                                    headBuf = null;
                                                }
                                            }
                                            if (tailBuf != null && tailBuf.Length < TAIL_CACHE_MAX)
                                            {
                                                int take = (int)Math.Min(n, TAIL_CACHE_MAX - tailBuf.Length);
                                                tailBuf.Write(buf, 0, take);
                                            }

                                            // MKV often jumps to metadata at EOF, then immediately returns to
                                            // the beginning. Finish only the bounded first MiB after a disconnect.
                                            if (!detached)
                                            {
                                                try { await net.WriteAsync(buf, 0, n, ct).ConfigureAwait(false); }
                                                catch (IOException)
                                                {
                                                    if (directEnd == rangeEnd || ct.IsCancellationRequested) throw;
                                                    detached = true;
                                                }
                                            }
                                            if (!detached && !prefetched && directEnd < rangeEnd && pos + n >= 128 * 1024)
                                            {
                                                TriggerPrefetch(entry, 0);
                                                prefetched = true;
                                            }
                                            pos += n;

                                            RecordBytes(n);

                                        }
                                        readCts.CancelAfter(Timeout.Infinite);
                                    }

                                    if (detached) return -1;
                                    if (pos > directEnd) return pos;
                                    // Retry at the first missing byte; reset consecutive error counter whenever forward progress was made.
                                    if (madeProgress) attempt = 0;
                                    shouldRetry = (attempt < 2 && !ct.IsCancellationRequested);
                                }
                            }
                        }
                    }

                    if (!shouldRetry) break;
                    if (!madeProgress) attempt++;
                    if (!refreshedNow)
                    {
                        try { await Task.Delay(attempt <= 1 ? 120 : 300, ct).ConfigureAwait(false); } catch { break; }
                    }
                }

                if (!headersSent)
                {
                    await WriteErrorAsync(net, 502, "Upstream Read Failed").ConfigureAwait(false);
                }
                return -1;
            }
            finally
            {
                if (headBuf != null)
                {
                    try
                    {
                        if (headBuf.Length >= 32768)
                        {
                            byte[] arr = headBuf.ToArray();
                            lock (entry.CacheLock) { if (entry.HeaderCache == null) entry.HeaderCache = arr; }
                        }
                        headBuf.Dispose();
                    }
                    catch { }
                }
                if (tailBuf != null)
                {
                    try
                    {
                        if (tailBuf.Length > 0 && pos > directEnd)
                        {
                            byte[] arr = tailBuf.ToArray();
                            lock (entry.CacheLock)
                            {
                                if (entry.TailCache == null)
                                {
                                    entry.TailCacheStart = tailCaptureStart;
                                    entry.TailCache = arr;
                                }
                            }
                        }
                        tailBuf.Dispose();
                    }
                    catch { }
                }
            }
        }

        private static async Task<string> ReadHttpHeadersAsync(NetworkStream net, CancellationToken ct)
        {
            var ms = new MemoryStream();
            var buf = new byte[2048];
            int total = 0;
            while (total < 16384)
            {
                int n = await net.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false);
                if (n <= 0) break;
                ms.Write(buf, 0, n);
                total += n;
                string s = Encoding.ASCII.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                int end = s.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (end >= 0) return s.Substring(0, end);
            }
            return "";
        }

        private static async Task WriteSuccessHeadersAsync(NetworkStream net, bool isRange, long rangeStart, long rangeEnd, long total, string contentType, CancellationToken ct)
        {
            long contentLen = rangeEnd - rangeStart + 1;
            var sb = new StringBuilder();
            if (isRange)
            {
                sb.Append("HTTP/1.1 206 Partial Content\r\n");
                sb.Append("Content-Range: bytes ").Append(rangeStart).Append('-').Append(rangeEnd).Append('/').Append(total).Append("\r\n");
            }
            else
            {
                sb.Append("HTTP/1.1 200 OK\r\n");
            }
            sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
            sb.Append("Accept-Ranges: bytes\r\n");
            sb.Append("Content-Length: ").Append(contentLen).Append("\r\n");
            sb.Append("Connection: close\r\n\r\n");
            byte[] headBytes = Encoding.ASCII.GetBytes(sb.ToString());
            await net.WriteAsync(headBytes, 0, headBytes.Length, ct).ConfigureAwait(false);
        }

        private static async Task WriteErrorAsync(NetworkStream net, int code, string reason)
        {
            byte[] b = Encoding.ASCII.GetBytes("HTTP/1.1 " + code + " " + reason + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            try { await net.WriteAsync(b, 0, b.Length).ConfigureAwait(false); } catch { }
        }

        private async Task<bool> ProbeSizeAsync(StreamEntry entry, CancellationToken ct)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    string urlSnap = entry.RemoteUrl;
                    using (var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        probeCts.CancelAfter(12000);
                        using (var req = BuildUpstreamRequest(entry, 0, 65535))
                        using (var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, probeCts.Token).ConfigureAwait(false))
                        {
                            if (!res.IsSuccessStatusCode)
                            {
                                if (attempt == 0 && IsAuthOrExpiredStatus(res.StatusCode) &&
                                    await TryRefreshUrlAsync(entry, urlSnap, ct).ConfigureAwait(false))
                                    continue;
                                return false;
                            }
                            if (res.Content.Headers.ContentRange != null && res.Content.Headers.ContentRange.Length.HasValue)
                                entry.TotalSize = res.Content.Headers.ContentRange.Length.Value;
                            else if (res.StatusCode == HttpStatusCode.OK && res.Content.Headers.ContentLength.HasValue)
                                entry.TotalSize = res.Content.Headers.ContentLength.Value;
                            if (res.Content.Headers.ContentType != null && !string.IsNullOrEmpty(res.Content.Headers.ContentType.MediaType))
                                entry.ContentType = res.Content.Headers.ContentType.MediaType;
                            if (entry.TotalSize > 0)
                            {
                                entry.Ahead = entry.TotalSize >= 8L * 1024 * 1024 * 1024 ? 8 : (entry.TotalSize >= 2L * 1024 * 1024 * 1024 ? 4 : 2);
                                entry.ChunkSize = entry.TotalSize >= 32L * 1024 * MIB ? 6 * MIB : 4 * MIB;
                                entry.Segmented = entry.TotalSize >= 64L * 1024 * 1024;
                                return true;
                            }
                            return false;
                        }
                    }
                }
                catch
                {
                    return false;
                }
            }
            return false;
        }

        private HttpRequestMessage BuildUpstreamRequest(StreamEntry entry, long start, long end)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, entry.RemoteUrl);
            if (!string.IsNullOrEmpty(entry.UserAgent)) req.Headers.TryAddWithoutValidation("User-Agent", entry.UserAgent);
            if (!string.IsNullOrEmpty(entry.Referer)) req.Headers.TryAddWithoutValidation("Referer", entry.Referer);
            if (!string.IsNullOrEmpty(entry.Origin)) req.Headers.TryAddWithoutValidation("Origin", entry.Origin);
            if (!string.IsNullOrEmpty(entry.Cookie)) req.Headers.TryAddWithoutValidation("Cookie", entry.Cookie);
            req.Headers.Range = new RangeHeaderValue(start, end);
            return req;
        }

        public void AdjustWindow(double rate, double buffered)
        {
            foreach (var entry in _entries.Values)
            {
                if (rate < 2 * 1048576) entry.Ahead = buffered < 15 ? 4 : 2;
                else if (rate >= 4 * MIB)
                {
                    // Maintain a deep 35-50s safety cushion for VBR 4K Remux peaks.
                    if (buffered < 25) entry.Ahead = PREFETCH_AHEAD;
                    else if (buffered > 42) entry.Ahead = 8;
                }
                else if (buffered < 15) entry.Ahead = 7;
                else if (buffered > 35) entry.Ahead = 5;
                else if (entry.Ahead < 6) entry.Ahead = 6;
            }
        }

        private static void DropDistantPrefetch(StreamEntry entry, long next)
        {
            var obsolete = new List<CancellationTokenSource>();
            lock (entry.CacheLock)
            {
                foreach (var pair in entry.Speculative)
                    if (Math.Abs(pair.Key - next) > PREFETCH_AHEAD + 1) obsolete.Add(pair.Value);
                foreach (var pair in entry.DemandSources)
                    if (Math.Abs(pair.Key - next) > PREFETCH_AHEAD + 2) obsolete.Add(pair.Value);
            }
            foreach (var source in obsolete)
                try { source.Cancel(); } catch (ObjectDisposedException) { }
        }

        private void TriggerPrefetch(StreamEntry entry, long currentChunk)
        {
            long maxChunk = 1 + (entry.TotalSize - 1 - HEADER_CACHE_MAX) / entry.ChunkSize;
            for (long offset = 1; offset <= (currentChunk == 0 ? Math.Min(4, entry.Ahead) : entry.Ahead); offset++)
            {
                long idx = currentChunk + offset;
                if (idx > maxChunk) break;
                bool needed;
                lock (entry.CacheLock)
                {
                    needed = !entry.Chunks.ContainsKey(idx) && !entry.InFlight.ContainsKey(idx);
                }
                if (needed)
                {
                    GetOrFetchChunk(entry, idx, true);
                }
            }
        }

        private ChunkRead GetOrFetchChunk(StreamEntry entry, long chunkIdx, bool speculative = false)
        {
            lock (entry.CacheLock)
            {
                byte[] cached;
                if (entry.Chunks.TryGetValue(chunkIdx, out cached))
                {
                    entry.Lru.Remove(chunkIdx);
                    entry.Lru.AddLast(chunkIdx);
                    return new ChunkRead { Data = cached, Complete = Task.FromResult(cached) };
                }
                ChunkRead existing;
                if (entry.InFlight.TryGetValue(chunkIdx, out existing))
                {
                    if (!speculative) entry.Speculative.Remove(chunkIdx);
                    return existing;
                }

                long start = HEADER_CACHE_MAX + (chunkIdx - 1) * entry.ChunkSize;
                long end = Math.Min(entry.TotalSize - 1, start + entry.ChunkSize - 1);
                var source = CancellationTokenSource.CreateLinkedTokenSource(entry.Cts.Token);
                if (speculative) entry.Speculative[chunkIdx] = source;
                else entry.DemandSources[chunkIdx] = source;
                var read = new ChunkRead();
                read.Complete = FetchAndStoreChunkAsync(entry, chunkIdx, start, end, source, speculative, read);
                if (!read.Complete.IsCompleted) entry.InFlight[chunkIdx] = read;
                return read;
            }
        }

        private async Task<byte[]> FetchAndStoreChunkAsync(StreamEntry entry, long chunkIdx, long start, long end, CancellationTokenSource source, bool speculative, ChunkRead read)
        {
            try
            {
                byte[] data = await FetchRangeBytesAsync(entry, start, end, read, speculative ? _accelSlots : _readerSlots, source.Token).ConfigureAwait(false);
                lock (entry.CacheLock)
                {
                    entry.InFlight.Remove(chunkIdx);
                    entry.Speculative.Remove(chunkIdx);
                    entry.DemandSources.Remove(chunkIdx);
                    if (data != null && data.Length > 0)
                    {
                        entry.Chunks[chunkIdx] = data;
                        entry.Lru.Remove(chunkIdx);
                        entry.Lru.AddLast(chunkIdx);
                        while (entry.Chunks.Count > MAX_CACHED_CHUNKS && entry.Lru.First != null)
                        {
                            long evict = entry.Lru.First.Value;
                            if (evict >= entry.LastReadChunk && evict <= entry.LastReadChunk + PREFETCH_AHEAD)
                            {
                                var node = entry.Lru.First;
                                long bestEvict = evict;
                                while (node != null)
                                {
                                    if (node.Value < entry.LastReadChunk || node.Value > entry.LastReadChunk + PREFETCH_AHEAD + 2)
                                    {
                                        bestEvict = node.Value;
                                        break;
                                    }
                                    node = node.Next;
                                }
                                evict = bestEvict;
                            }
                            entry.Lru.Remove(evict);
                            entry.Chunks.Remove(evict);
                        }
                    }
                }
                return data == null && source.IsCancellationRequested ? CancelledRange : data;
            }
            catch
            {
                lock (entry.CacheLock)
                {
                    entry.InFlight.Remove(chunkIdx);
                    entry.Speculative.Remove(chunkIdx);
                    entry.DemandSources.Remove(chunkIdx);
                }
                return null;
            }
            finally { source.Dispose(); }
        }

        private async Task<byte[]> FetchRangeBytesAsync(StreamEntry entry, long start, long end, ChunkRead read, SemaphoreSlim slots, CancellationToken ct)
        {
            long expectedLen = end - start + 1;
            if (expectedLen <= 0) return null;

            bool gotSlot = false;
            try
            {
                await slots.WaitAsync(ct).ConfigureAwait(false);
                gotSlot = true;
                var buf = read.Data = new byte[(int)expectedLen];
                int totalRead = 0;

                for (int attempt = 0; attempt < MAX_CHUNK_ATTEMPTS; attempt++)
                {
                    bool shouldRetry = false;
                    bool refreshedNow = false;
                    string urlSnap = entry.RemoteUrl;
                    bool needRefreshOnError = false;
                    try
                    {
                        using (var req = BuildUpstreamRequest(entry, start + totalRead, end))
                        using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            connectCts.CancelAfter(CONNECT_TIMEOUT_MS);
                            using (var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, connectCts.Token).ConfigureAwait(false))
                            {
                                connectCts.CancelAfter(Timeout.Infinite);
                                bool validStatus = false;
                                if (res.StatusCode == HttpStatusCode.PartialContent)
                                {
                                    var cr = res.Content.Headers.ContentRange;
                                    // A retry must prove that its bytes continue exactly where the prefix ended.
                                    validStatus = (totalRead == 0 && (cr == null || !cr.From.HasValue)) ||
                                        (cr != null && cr.From == start + totalRead &&
                                        (!cr.Length.HasValue || cr.Length == entry.TotalSize));
                                }
                                else if (res.StatusCode == HttpStatusCode.OK && start + totalRead == 0)
                                {
                                    validStatus = true;
                                }

                                if (!validStatus)
                                {
                                    if (IsAuthOrExpiredStatus(res.StatusCode))
                                        refreshedNow = await TryRefreshUrlAsync(entry, urlSnap, ct).ConfigureAwait(false);
                                    shouldRetry = (attempt + 1 < MAX_CHUNK_ATTEMPTS && (refreshedNow || !IsAuthOrExpiredStatus(res.StatusCode)));
                                }
                                else
                                {
                                    using (var stream = await res.Content.ReadAsStreamAsync().ConfigureAwait(false))
                                    using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                                    using (readCts.Token.Register(delegate { try { res.Dispose(); } catch { } }))
                                    {
                                        while (totalRead < expectedLen)
                                        {
                                            int toRead = buf.Length - totalRead;
                                            readCts.CancelAfter(READ_STALL_TIMEOUT_MS);
                                            int n = await stream.ReadAsync(buf, totalRead, toRead, readCts.Token).ConfigureAwait(false);
                                            if (n <= 0) break;
                                            totalRead += n;
                                            read.Publish(totalRead);
                                            RecordBytes(n);
                                        }
                                        readCts.CancelAfter(Timeout.Infinite);

                                        if (totalRead == expectedLen)
                                            return buf;
                                        shouldRetry = (attempt + 1 < MAX_CHUNK_ATTEMPTS && !ct.IsCancellationRequested);
                                    }
                                }
                            }
                        }
                    }
                    catch
                    {
                        if (ct.IsCancellationRequested || attempt + 1 >= MAX_CHUNK_ATTEMPTS) return null;
                        shouldRetry = true;
                        needRefreshOnError = (attempt >= 1);
                    }
                    if (needRefreshOnError)
                    {
                        refreshedNow = await TryRefreshUrlAsync(entry, urlSnap, ct).ConfigureAwait(false);
                    }
                    if (shouldRetry)
                    {
                        if (!refreshedNow)
                        {
                            int delayMs = attempt == 0 ? 100 : (attempt == 1 ? 250 : 500);
                            try { await Task.Delay(delayMs, ct).ConfigureAwait(false); } catch { return null; }
                        }
                    }
                    else
                    {
                        return null;
                    }
                }
                return null;
            }
            finally
            {
                if (gotSlot) { try { slots.Release(); } catch { } }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { if (_serverCts != null) _serverCts.Cancel(); } catch { }
            try { if (_listener != null) _listener.Stop(); } catch { }
            ClearStreams();
            try { if (_serverCts != null) _serverCts.Dispose(); } catch { }
            try { _http.Dispose(); } catch { }
            try { _readerSlots.Dispose(); } catch { }
            try { _accelSlots.Dispose(); } catch { }
        }
    }
}
