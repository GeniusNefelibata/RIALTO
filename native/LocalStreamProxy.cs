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
        private const int MAX_ACCEL_CONCURRENCY = 4;
        private const int PREFETCH_AHEAD = MAX_ACCEL_CONCURRENCY + 2;
        private const int MAX_RAM_CHUNKS = 20;               // 80 MiB hot RAM LRU
        private const long MAX_DISK_POOL_BYTES = 384L * MIB; // 384 MiB secondary disk pool per stream
        private const long MIN_FREE_DISK_BYTES = 256L * MIB; // Auto-disable disk spill when < 256 MiB free
        private const int CHAIN_CONCURRENCY = 2;             // Gentle background chained prefetch workers
        private const int THROTTLED_AHEAD = 2;
        private const int HEADER_CACHE_MAX = 1024 * 1024;
        private const int TAIL_CACHE_MAX = 256 * 1024;
        private const int CONNECT_TIMEOUT_MS = 6500;
        private const int READ_STALL_TIMEOUT_MS = 7500;
        private const int MAX_CHUNK_ATTEMPTS = 4;
        public int HedgeDelayMs = 3500;
        public int DirectHedgeDelayMs = 2500;
        public int StragglerWindowMs = 3500;
        public double StragglerThresholdBps = 120 * 1024;
        public int RateLimitCooldownMs = 20000;
        public bool EnableDiskPool = true;
        public volatile int LastUpstreamStatus;
        public volatile string LastUpstreamError = "";
        private long _lastUpstreamErrMs;

        // One writer per range. All consumers may read the immutable prefix.
        // Wake readers in batches only when mpv actually catches up with prefetch.
        private sealed class ChunkRead
        {
            public byte[] Data;
            public Task<byte[]> Complete;
            private int published;
            private TaskCompletionSource<bool> changed;

            public int Published { get { return Volatile.Read(ref published); } }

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
            public bool IsResume;
            public volatile int Ahead;
            public int ChainChunks;
            public long ThrottleUntilMs;
            public string DiskDir;
            public bool DiskEnabled;
            public long DiskBytes;
            public Func<CancellationToken, Task<StreamRefreshResult>> RefreshUrl;
            public readonly SemaphoreSlim RefreshLock = new SemaphoreSlim(1, 1);
            public long LastRefreshMs;
            public long UrlUpdatedAtMs;
            public int ProactiveRefreshing;
            public int RefreshCooldownMs = 5000;
            public readonly Dictionary<long, CancellationTokenSource> Speculative = new Dictionary<long, CancellationTokenSource>();
            public readonly Dictionary<long, CancellationTokenSource> DemandSources = new Dictionary<long, CancellationTokenSource>();
            public readonly object CacheLock = new object();
            public byte[] HeaderCache; // bytes 0 .. HeaderCache.Length-1
            public long TailCacheStart = -1;
            public byte[] TailCache;   // bytes TailCacheStart .. TailCacheStart+TailCache.Length-1
            public readonly Dictionary<long, byte[]> Chunks = new Dictionary<long, byte[]>();
            public readonly Dictionary<long, int> DiskChunks = new Dictionary<long, int>();
            public readonly Dictionary<long, ChunkRead> InFlight = new Dictionary<long, ChunkRead>();
            public readonly LinkedList<long> Lru = new LinkedList<long>();
            public readonly LinkedList<long> DiskLru = new LinkedList<long>();
            public readonly CancellationTokenSource Cts = new CancellationTokenSource();
        }

        private static readonly Lazy<LocalStreamProxy> _lazy = new Lazy<LocalStreamProxy>(() => new LocalStreamProxy());
        public static LocalStreamProxy Instance { get { return _lazy.Value; } }

        private readonly HttpClient _http;
        private readonly HttpClient _freshHttp;
        // Reserve independent slots for uncached seeks and hedged retries so rapid seeks cannot starve active playback.
        private readonly SemaphoreSlim _readerSlots = new SemaphoreSlim(4, 4);
        private readonly SemaphoreSlim _accelSlots = new SemaphoreSlim(MAX_ACCEL_CONCURRENCY, MAX_ACCEL_CONCURRENCY);
        private readonly ConcurrentDictionary<string, StreamEntry> _entries = new ConcurrentDictionary<string, StreamEntry>(StringComparer.Ordinal);
        private readonly object _startLock = new object();
        private readonly string _diskRoot = Path.Combine(Path.GetTempPath(), "RIALTO-StreamCache");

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
            var freshHandler = new HttpClientHandler
            {
                UseCookies = false,
                AllowAutoRedirect = true,
                AutomaticDecompression = DecompressionMethods.None,
                UseProxy = false
            };
            _freshHttp = new HttpClient(freshHandler)
            {
                Timeout = Timeout.InfiniteTimeSpan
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

        private void RecordUpstreamError(int status, string detail)
        {
            if (status > 0) LastUpstreamStatus = status;
            if (!string.IsNullOrEmpty(detail)) LastUpstreamError = detail;
            Interlocked.Exchange(ref _lastUpstreamErrMs, JsonHelper.NowMs());
        }

        private static string FormatExceptionShort(Exception ex)
        {
            if (ex == null) return "";
            Exception inner = ex;
            while (inner.InnerException != null) inner = inner.InnerException;
            string msg = inner.Message ?? "";
            if (msg.Length > 120) msg = msg.Substring(0, 120);
            return inner.GetType().Name + ": " + msg;
        }

        private async Task<HttpResponseMessage> SendUpstreamAsync(StreamEntry entry, long start, long end, bool freshConnection, CancellationToken ct, bool isSpeculative = false)
        {
            using (var req = BuildUpstreamRequest(entry, start, end, freshConnection))
            {
                var client = freshConnection ? _freshHttp : _http;
                var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                int sc = (int)res.StatusCode;
                if (sc == 200 || sc == 206)
                {
                    if (!isSpeculative && (JsonHelper.NowMs() - Interlocked.Read(ref _lastUpstreamErrMs) > 4000))
                    {
                        LastUpstreamStatus = 0;
                        LastUpstreamError = "";
                    }
                }
                else if (sc >= 400)
                {
                    RecordUpstreamError(sc, "HTTP " + sc + " (" + (res.ReasonPhrase ?? "") + ") range=" + start + "-" + end);
                }
                return res;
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
                Task.Run(() => CleanupStaleDiskDirs());
                Task.Run(() => AcceptLoopAsync(_serverCts.Token));
            }
        }

        private static bool HasEnoughDiskSpace(string dir)
        {
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(dir));
                if (string.IsNullOrEmpty(root)) return false;
                var di = new DriveInfo(root);
                return di.IsReady && di.AvailableFreeSpace >= MIN_FREE_DISK_BYTES;
            }
            catch { return false; }
        }

        private static void TryDeleteFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static void TryDeleteDir(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }

        private void CleanupStaleDiskDirs()
        {
            try
            {
                if (!Directory.Exists(_diskRoot)) return;
                foreach (var dir in Directory.GetDirectories(_diskRoot))
                {
                    string leaf = Path.GetFileName(dir);
                    if (string.IsNullOrEmpty(leaf) || !_entries.ContainsKey(leaf))
                        TryDeleteDir(dir);
                }
            }
            catch { }
        }

        public void ClearStreams()
        {
            foreach (var kv in _entries)
            {
                StreamEntry old;
                if (_entries.TryRemove(kv.Key, out old))
                {
                    try { old.Cts.Cancel(); } catch { }
                    string oldDir = old.DiskDir;
                    lock (old.CacheLock)
                    {
                        old.HeaderCache = null;
                        old.TailCache = null;
                        old.Chunks.Clear();
                        old.DiskChunks.Clear();
                        old.DiskBytes = 0;
                        old.InFlight.Clear();
                        old.Speculative.Clear();
                        old.DemandSources.Clear();
                        old.Lru.Clear();
                        old.DiskLru.Clear();
                    }
                    if (!string.IsNullOrEmpty(oldDir))
                    {
                        string captureDir = oldDir;
                        Task.Run(delegate { TryDeleteDir(captureDir); });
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
            LastUpstreamStatus = 0;
            LastUpstreamError = "";
            Interlocked.Exchange(ref _lastUpstreamErrMs, 0);
            Interlocked.Exchange(ref _bytesWindow, 0);
            Interlocked.Exchange(ref _windowStartMs, JsonHelper.NowMs());
            _lastSpeedBps = 0;

            string cleanExt = string.IsNullOrWhiteSpace(ext) ? "mkv" : ext.Trim().TrimStart('.').ToLowerInvariant();
            if (cleanExt.Length > 6) cleanExt = "mkv";
            string token = Guid.NewGuid().ToString("N").Substring(0, 14);
            bool diskOk = EnableDiskPool && HasEnoughDiskSpace(_diskRoot);
            string diskDir = diskOk ? Path.Combine(_diskRoot, token) : "";
            var entry = new StreamEntry
            {
                Token = token,
                RemoteUrl = remoteUrl,
                Cookie = cookie ?? "",
                UserAgent = string.IsNullOrEmpty(userAgent) ? QuarkClient.PC_CLIENT_UA : userAgent,
                Referer = string.IsNullOrEmpty(referer) ? "https://pan.quark.cn/" : referer,
                Origin = origin ?? "",
                ContentType = GuessContentType(cleanExt),
                Ahead = knownSize >= 2L * 1024 * 1024 * 1024 ? 4 : 3,
                // Chain 96 MiB on standard streams and 192 MiB on >=2 GiB high-bitrate streams.
                ChainChunks = knownSize >= 2L * 1024 * 1024 * 1024 ? 48 : 24,
                // Reduce request overhead on large originals without adding connections.
                ChunkSize = knownSize >= 32L * 1024 * MIB ? 6 * MIB : 4 * MIB,
                Segmented = knownSize >= 64L * 1024 * 1024,
                IsResume = prefetchTail,
                DiskDir = diskDir,
                DiskEnabled = diskOk,
                TotalSize = knownSize > 0 ? knownSize : -1,
                RefreshUrl = refreshUrl,
                UrlUpdatedAtMs = JsonHelper.NowMs()
            };
            _entries[token] = entry;
            if (prefetchTail && knownSize > 4L * 1024 * 1024)
            {
                var _ = Task.Run(() => PrefetchTailAsync(entry));
            }
            return "http://127.0.0.1:" + _port + "/s/" + token + "." + cleanExt;
        }

        public sealed class CachedRangeSnapshot
        {
            public byte[] Header;
            public List<byte[]> ContiguousRuns = new List<byte[]>();
            public int TotalBytes;
        }

        /// <summary>
        /// Captures a read-only snapshot of already-cached Header + RAM/Disk chunks for a proxied stream.
        /// Makes zero upstream HTTP requests.
        /// </summary>
        public CachedRangeSnapshot CaptureCachedSnapshot(string proxyUrl, int maxChunkBytes = 24 * 1024 * 1024)
        {
            if (string.IsNullOrEmpty(proxyUrl)) return null;
            int idx = proxyUrl.IndexOf("/s/", StringComparison.Ordinal);
            if (idx < 0) return null;
            string seg = proxyUrl.Substring(idx + 3);
            int dot = seg.IndexOf('.');
            string token = dot > 0 ? seg.Substring(0, dot) : seg;
            StreamEntry entry;
            if (!_entries.TryGetValue(token, out entry) || entry == null) return null;

            byte[] header;
            long anchor;
            var ramRefs = new List<KeyValuePair<long, byte[]>>();
            var diskKeys = new List<long>();
            string diskDir;

            lock (entry.CacheLock)
            {
                header = entry.HeaderCache;
                anchor = entry.LastReadChunk;
                diskDir = entry.DiskDir;
                foreach (var kv in entry.Chunks)
                {
                    if (kv.Value != null && kv.Value.Length > 0)
                        ramRefs.Add(new KeyValuePair<long, byte[]>(kv.Key, kv.Value));
                }
                if (entry.DiskEnabled && !string.IsNullOrEmpty(diskDir))
                {
                    foreach (var kv in entry.DiskChunks)
                    {
                        if (!entry.Chunks.ContainsKey(kv.Key))
                            diskKeys.Add(kv.Key);
                    }
                }
            }

            if (header == null || header.Length < 64) return null;

            // Gather all available chunk indices, preferring chunks around LastReadChunk so mid-movie resumes inspect active dialogue
            var byChunkIdx = new SortedDictionary<long, byte[]>();
            for (int i = 0; i < ramRefs.Count; i++) byChunkIdx[ramRefs[i].Key] = ramRefs[i].Value;

            var allIndices = new List<long>(byChunkIdx.Keys);
            for (int i = 0; i < diskKeys.Count; i++) allIndices.Add(diskKeys[i]);
            allIndices.Sort();

            // Pick a contiguous window starting near anchor (or earliest cached chunk) within maxChunkBytes
            var selectedIndices = new List<long>();
            if (allIndices.Count > 0)
            {
                int startPos = 0;
                if (anchor > 0)
                {
                    for (int i = 0; i < allIndices.Count; i++)
                    {
                        if (allIndices[i] >= anchor - 1) { startPos = i; break; }
                    }
                }
                int estBytes = 0;
                int chunkEst = entry.ChunkSize > 0 ? entry.ChunkSize : 4 * MIB;
                for (int i = startPos; i < allIndices.Count && estBytes < maxChunkBytes; i++)
                {
                    selectedIndices.Add(allIndices[i]);
                    estBytes += chunkEst;
                }
                // Backfill earlier cached chunks if forward window is still small
                for (int i = startPos - 1; i >= 0 && estBytes < maxChunkBytes; i--)
                {
                    selectedIndices.Insert(0, allIndices[i]);
                    estBytes += chunkEst;
                }
            }

            var snap = new CachedRangeSnapshot { Header = header, TotalBytes = header.Length };
            if (selectedIndices.Count == 0) return snap;

            // Resolve chunk bytes (reading disk-only chunks outside CacheLock) and merge adjacent chunks up to 12 MiB per run
            const int MAX_RUN_BYTES = 12 * MIB;
            long prevIdx = -10;
            var curRun = new List<byte[]>();
            int curRunBytes = 0;
            int addedBytes = 0;

            Action flushRun = delegate
            {
                if (curRun.Count == 0) return;
                if (curRun.Count == 1)
                {
                    snap.ContiguousRuns.Add(curRun[0]);
                }
                else
                {
                    byte[] merged = new byte[curRunBytes];
                    int off = 0;
                    for (int k = 0; k < curRun.Count; k++)
                    {
                        Buffer.BlockCopy(curRun[k], 0, merged, off, curRun[k].Length);
                        off += curRun[k].Length;
                    }
                    snap.ContiguousRuns.Add(merged);
                }
                snap.TotalBytes += curRunBytes;
                curRun.Clear();
                curRunBytes = 0;
            };

            for (int i = 0; i < selectedIndices.Count && addedBytes < maxChunkBytes; i++)
            {
                long cIdx = selectedIndices[i];
                byte[] data;
                if (!byChunkIdx.TryGetValue(cIdx, out data))
                {
                    string path = DiskChunkPath(entry, cIdx);
                    if (string.IsNullOrEmpty(path) || !File.Exists(path)) continue;
                    try { data = File.ReadAllBytes(path); } catch { continue; }
                }
                if (data == null || data.Length == 0) continue;

                if (curRun.Count > 0 && (cIdx != prevIdx + 1 || curRunBytes + data.Length > MAX_RUN_BYTES))
                    flushRun();

                curRun.Add(data);
                curRunBytes += data.Length;
                addedBytes += data.Length;
                prevIdx = cIdx;
            }
            flushRun();

            return snap;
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
                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    cts.CancelAfter(CONNECT_TIMEOUT_MS);
                    using (var res = await SendUpstreamAsync(entry, tailStart, tailEnd, false, cts.Token, true).ConfigureAwait(false))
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
                || code == HttpStatusCode.Gone
                || code == HttpStatusCode.PreconditionFailed;
        }

        private static bool IsRateLimitStatus(HttpStatusCode code)
        {
            return (int)code == 429 || code == HttpStatusCode.ServiceUnavailable;
        }

        private int ParseRetryAfterMs(HttpResponseMessage res)
        {
            try
            {
                var ra = res != null ? res.Headers.RetryAfter : null;
                if (ra != null)
                {
                    if (ra.Delta.HasValue)
                    {
                        double ms = ra.Delta.Value.TotalMilliseconds;
                        if (ms > 0) return (int)Math.Max(2000, Math.Min(60000, ms));
                    }
                    else if (ra.Date.HasValue)
                    {
                        double ms = (ra.Date.Value - DateTimeOffset.UtcNow).TotalMilliseconds;
                        if (ms > 0) return (int)Math.Max(2000, Math.Min(60000, ms));
                    }
                }
            }
            catch { }
            return Math.Max(2000, RateLimitCooldownMs);
        }

        private int RecordRateLimit(StreamEntry entry, HttpResponseMessage res)
        {
            int retryMs = ParseRetryAfterMs(res);
            RecordSoftThrottle(entry, Math.Max(RateLimitCooldownMs, retryMs));
            return retryMs;
        }

        private void RecordSoftThrottle(StreamEntry entry, long cooldownMs)
        {
            if (entry == null || cooldownMs <= 0) return;
            long until = JsonHelper.NowMs() + cooldownMs;
            while (true)
            {
                long cur = Interlocked.Read(ref entry.ThrottleUntilMs);
                if (until <= cur) break;
                if (Interlocked.CompareExchange(ref entry.ThrottleUntilMs, until, cur) == cur) break;
            }
        }

        private static bool IsThrottled(StreamEntry entry)
        {
            long until = Interlocked.Read(ref entry.ThrottleUntilMs);
            return until > 0 && JsonHelper.NowMs() < until;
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
                        long refreshedAt = JsonHelper.NowMs();
                        entry.LastRefreshMs = refreshedAt;
                        Interlocked.Exchange(ref entry.UrlUpdatedAtMs, refreshedAt);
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
                        bool shortUncachedRange = rangeEnd - pos < entry.ChunkSize;
                        if (shortUncachedRange && entry.Segmented && pos >= HEADER_CACHE_MAX && !tailProbe)
                        {
                            long probeChunkIdx = 1 + (pos - HEADER_CACHE_MAX) / entry.ChunkSize;
                            lock (entry.CacheLock)
                            {
                                if (entry.Chunks.ContainsKey(probeChunkIdx) || entry.DiskChunks.ContainsKey(probeChunkIdx))
                                    shortUncachedRange = false;
                            }
                        }
                        if (!entry.Segmented || pos < HEADER_CACHE_MAX || tailProbe || shortUncachedRange)
                        {
                            long directEnd = entry.Segmented && pos < HEADER_CACHE_MAX ? Math.Min(rangeEnd, HEADER_CACHE_MAX - 1L) : rangeEnd;
                            // On resume (startSec > 2), mpv only probes the MKV header then jumps straight to EOF + resume offset;
                            // avoid wasting 6 connections prefetching chunks 1..6 at the beginning of the file.
                            long prefetchAnchor = (entry.Segmented && pos < HEADER_CACHE_MAX && !entry.IsResume) ? 0 : -1;
                            long next = await StreamDirectPassthroughAsync(entry, net, isRange, rangeStart, rangeEnd,
                                total, pos, headersSent, ct, directEnd, prefetchAnchor).ConfigureAwait(false);
                            if (next < 0 || next > rangeEnd) return;
                            pos = next;
                            headersSent = true;
                        }
                        else if (entry.Segmented && pos >= HEADER_CACHE_MAX)
                        {
                            // Exact-offset fast-start on uncached mid-chunk resume/seek: avoid downloading an unwanted
                            // multi-MiB chunk prefix before pos while keeping the remainder aligned to chunk boundaries.
                            long firstChunkIdx = 1 + (pos - HEADER_CACHE_MAX) / entry.ChunkSize;
                            long firstChunkStart = HEADER_CACHE_MAX + (firstChunkIdx - 1) * entry.ChunkSize;
                            int firstOffset = (int)(pos - firstChunkStart);
                            if (firstOffset >= 256 * 1024)
                            {
                                bool alreadyPresent;
                                lock (entry.CacheLock)
                                {
                                    alreadyPresent = entry.Chunks.ContainsKey(firstChunkIdx)
                                        || entry.DiskChunks.ContainsKey(firstChunkIdx)
                                        || entry.InFlight.ContainsKey(firstChunkIdx);
                                }
                                if (!alreadyPresent)
                                {
                                    if (rangeEnd - pos > 4L * entry.ChunkSize)
                                    {
                                        DropDistantPrefetch(entry, firstChunkIdx);
                                        if (entry.TotalSize >= 16L * 1024 * 1024 * 1024) entry.Ahead = MAX_ACCEL_CONCURRENCY;
                                    }
                                    entry.LastReadChunk = firstChunkIdx;
                                    long firstChunkEnd = Math.Min(rangeEnd, Math.Min(total - 1, firstChunkStart + entry.ChunkSize - 1));
                                    long next = await StreamDirectPassthroughAsync(entry, net, isRange, rangeStart, rangeEnd,
                                        total, pos, headersSent, ct, firstChunkEnd, firstChunkIdx).ConfigureAwait(false);
                                    if (next < 0 || next > rangeEnd) return;
                                    pos = next;
                                    headersSent = true;
                                }
                            }
                        }

                        while (pos <= rangeEnd && !ct.IsCancellationRequested)
                        {
                            long chunkIdx = 1 + (pos - HEADER_CACHE_MAX) / entry.ChunkSize;
                            if (pos == rangeStart && rangeEnd - pos > 4L * entry.ChunkSize)
                            {
                                DropDistantPrefetch(entry, chunkIdx);
                                if (entry.TotalSize >= 16L * 1024 * 1024 * 1024) entry.Ahead = MAX_ACCEL_CONCURRENCY;
                            }
                            if (client.Client.Poll(0, SelectMode.SelectRead) && client.Available == 0) return;
                            entry.LastReadChunk = chunkIdx;

                            bool wasCachedOrInFlight;
                            lock (entry.CacheLock)
                            {
                                wasCachedOrInFlight = entry.Chunks.ContainsKey(chunkIdx)
                                    || entry.DiskChunks.ContainsKey(chunkIdx)
                                    || entry.InFlight.ContainsKey(chunkIdx);
                            }
                            var demand = GetOrFetchChunk(entry, chunkIdx);
                            bool prefetchedChunk = false;
                            if (wasCachedOrInFlight && rangeEnd - pos >= entry.ChunkSize)
                            {
                                TriggerPrefetch(entry, chunkIdx);
                                prefetchedChunk = true;
                            }
                            long chunkStart = HEADER_CACHE_MAX + (chunkIdx - 1) * entry.ChunkSize;
                            long chunkEnd = Math.Min(total - 1, chunkStart + entry.ChunkSize - 1);
                            int chunkLen = (int)(chunkEnd - chunkStart + 1);
                            int offset = (int)(pos - chunkStart);
                            ChunkRead activeRead = demand;
                            int activeBase = 0;
                            ChunkRead bgHedgeRead = null;
                            int bgHedgeBase = 0;
                            CancellationTokenSource hedgeCts = null;
                            Task hedgeTask = null;
                            int hedgeCount = 0;
                            long rateWindowStartMs = JsonHelper.NowMs();
                            int rateWindowBytes = 0;
                            try
                            {
                                do
                                {
                                    // If a background straggler hedge has overtaken the slow primary by >= 64 KiB, switch seamlessly.
                                    if (bgHedgeRead != null)
                                    {
                                        int bgEnd = bgHedgeBase + bgHedgeRead.Published;
                                        if (bgHedgeRead.Complete.IsCompleted)
                                        {
                                            if (bgHedgeRead.Complete.Status == TaskStatus.RanToCompletion && bgHedgeRead.Complete.Result != null && bgHedgeRead.Complete.Result.Length > 0)
                                                bgEnd = bgHedgeBase + bgHedgeRead.Complete.Result.Length;
                                            else
                                            {
                                                CancelAndDisposeLater(hedgeCts, hedgeTask);
                                                hedgeCts = null;
                                                hedgeTask = null;
                                                bgHedgeRead = null;
                                            }
                                        }
                                        if (bgHedgeRead != null && bgEnd > offset + 65536)
                                        {
                                            activeRead = bgHedgeRead;
                                            activeBase = bgHedgeBase;
                                            bgHedgeRead = null;
                                            rateWindowStartMs = JsonHelper.NowMs();
                                            rateWindowBytes = 0;
                                        }
                                    }

                                    int relOff = offset - activeBase;
                                    Task<int> waitTask = activeRead.AvailableAsync(relOff);
                                    int available;
                                    if (hedgeCts == null && hedgeCount < 1 && !waitTask.IsCompleted && !activeRead.Complete.IsCompleted
                                        && !IsThrottled(entry) && HedgeDelayMs > 0)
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
                                            // Demand chunk stalled on slow CDN node: race a fresh hedged reader on reserved lane.
                                            hedgeCount++;
                                            hedgeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                                            var hedgeRead = new ChunkRead();
                                            int hedgeBase = offset;
                                            hedgeRead.Complete = FetchRangeBytesAsync(entry, chunkStart + hedgeBase, chunkEnd, hedgeRead, _readerSlots, hedgeCts.Token, true, false);
                                            hedgeTask = hedgeRead.Complete;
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
                                                    rateWindowStartMs = JsonHelper.NowMs();
                                                    rateWindowBytes = 0;
                                                }
                                                else
                                                {
                                                    CancelAndDisposeLater(hedgeCts, hedgeTask);
                                                    hedgeCts = null;
                                                    hedgeTask = null;
                                                    available = await waitTask.ConfigureAwait(false);
                                                }
                                            }
                                            else
                                            {
                                                CancelAndDisposeLater(hedgeCts, hedgeTask);
                                                hedgeCts = null;
                                                hedgeTask = null;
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
                                        if (hedgeCts != null)
                                        {
                                            CancelAndDisposeLater(hedgeCts, hedgeTask);
                                            hedgeCts = null;
                                            hedgeTask = null;
                                            bgHedgeRead = null;
                                        }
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
                                    // Mid-stream resilience: if a chunk failed (e.g. Quark signed URL expired after ~15 min
                                    // or transient CDN edge drop), force a fresh URL refresh + fresh socket retry BEFORE
                                    // closing the TCP stream to mpv (which would otherwise cause premature mid-movie EOF).
                                    for (int recover = 0; available <= (offset - activeBase) && recover < 2 && !ct.IsCancellationRequested; recover++)
                                    {
                                        if (hedgeCts != null)
                                        {
                                            CancelAndDisposeLater(hedgeCts, hedgeTask);
                                            hedgeCts = null;
                                            hedgeTask = null;
                                            bgHedgeRead = null;
                                        }
                                        string failedUrl = entry.RemoteUrl;
                                        bool refreshed = await TryRefreshUrlAsync(entry, failedUrl, ct).ConfigureAwait(false);
                                        if (!refreshed)
                                        {
                                            int waitMs = IsThrottled(entry) ? 1200 : (recover == 0 ? 350 : 800);
                                            try { await Task.Delay(waitMs, ct).ConfigureAwait(false); } catch { break; }
                                        }
                                        if (ct.IsCancellationRequested) break;
                                        var retryRead = new ChunkRead();
                                        int retryBase = offset;
                                        retryRead.Complete = FetchRangeBytesAsync(entry, chunkStart + retryBase, chunkEnd, retryRead, _readerSlots, ct, true, false);
                                        int rAvail = await retryRead.AvailableAsync(0).ConfigureAwait(false);
                                        if (rAvail > 0)
                                        {
                                            activeRead = retryRead;
                                            activeBase = retryBase;
                                            available = rAvail;
                                            rateWindowStartMs = JsonHelper.NowMs();
                                            rateWindowBytes = 0;
                                            break;
                                        }
                                    }
                                    if (available <= (offset - activeBase))
                                    {
                                        if (string.IsNullOrEmpty(LastUpstreamError))
                                            RecordUpstreamError(0, "Chunk " + chunkIdx + " read failed at offset " + pos);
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
                                    rateWindowBytes += need;

                                    // Straggler detection: if active chunk is trickling below threshold for >= StragglerWindowMs
                                    // with >= 512 KiB left (and not in 429/503 cooldown), race a fresh connection once.
                                    if (bgHedgeRead == null && hedgeCts == null && hedgeCount < 1 && !activeRead.Complete.IsCompleted
                                        && !IsThrottled(entry) && (chunkLen - offset) >= 512 * 1024 && StragglerWindowMs > 0)
                                    {
                                        long nowMs = JsonHelper.NowMs();
                                        long winElapsed = nowMs - rateWindowStartMs;
                                        if (winElapsed >= StragglerWindowMs)
                                        {
                                            double winBps = (rateWindowBytes * 1000.0) / winElapsed;
                                            if (winBps < StragglerThresholdBps)
                                            {
                                                hedgeCount++;
                                                hedgeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                                                bgHedgeRead = new ChunkRead();
                                                bgHedgeBase = offset;
                                                bgHedgeRead.Complete = FetchRangeBytesAsync(entry, chunkStart + bgHedgeBase, chunkEnd, bgHedgeRead, _readerSlots, hedgeCts.Token, true, false);
                                                hedgeTask = bgHedgeRead.Complete;
                                            }
                                            rateWindowStartMs = nowMs;
                                            rateWindowBytes = 0;
                                        }
                                    }

                                    if (!prefetchedChunk && rangeEnd - pos >= entry.ChunkSize)
                                    {
                                        TriggerPrefetch(entry, chunkIdx);
                                        prefetchedChunk = true;
                                    }
                                } while (offset < chunkLen && pos <= rangeEnd && !ct.IsCancellationRequested);
                            }
                            finally
                            {
                                if (hedgeCts != null)
                                {
                                    CancelAndDisposeLater(hedgeCts, hedgeTask);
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

        private static void CancelAndDisposeLater(CancellationTokenSource cts, Task ownerTask)
        {
            if (cts == null) return;
            try { cts.Cancel(); } catch { }
            if (ownerTask == null || ownerTask.IsCompleted)
            {
                try { cts.Dispose(); } catch { }
                return;
            }
            ownerTask.ContinueWith(delegate { try { cts.Dispose(); } catch { } }, TaskContinuationOptions.ExecuteSynchronously);
        }

        private sealed class DirectFirstRead : IDisposable
        {
            public HttpResponseMessage Response;
            public Stream Stream;
            public byte[] FirstBuf;
            public int FirstCount;
            public bool ValidStatus;

            public void Dispose()
            {
                try { if (Stream != null) Stream.Dispose(); } catch { }
                try { if (Response != null) Response.Dispose(); } catch { }
            }
        }

        private async Task<DirectFirstRead> OpenDirectAndReadFirstAsync(StreamEntry entry, long pos, long directEnd, bool freshConnection, CancellationToken ct, int connectTimeoutMs = CONNECT_TIMEOUT_MS)
        {
            HttpResponseMessage res = null;
            Stream upstream = null;
            bool gotHeaders = false;
            try
            {
                using (var opCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    opCts.CancelAfter(connectTimeoutMs);
                    res = await SendUpstreamAsync(entry, pos, directEnd, freshConnection, opCts.Token).ConfigureAwait(false);
                    gotHeaders = true;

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
                        RecordUpstreamError((int)res.StatusCode, "Direct unexpected HTTP " + (int)res.StatusCode + " range=" + pos + "-" + directEnd);
                        var bad = new DirectFirstRead { Response = res, ValidStatus = false };
                        res = null;
                        return bad;
                    }

                    upstream = await res.Content.ReadAsStreamAsync().ConfigureAwait(false);
                    var firstBuf = new byte[32768];
                    int want = (int)Math.Min(firstBuf.Length, directEnd - pos + 1);
                    opCts.CancelAfter(READ_STALL_TIMEOUT_MS);
                    int n;
                    using (opCts.Token.Register(delegate { try { if (res != null) res.Dispose(); } catch { } }))
                    {
                        n = await upstream.ReadAsync(firstBuf, 0, want, opCts.Token).ConfigureAwait(false);
                    }
                    opCts.CancelAfter(Timeout.Infinite);
                    var ok = new DirectFirstRead
                    {
                        Response = res,
                        Stream = upstream,
                        FirstBuf = firstBuf,
                        FirstCount = n,
                        ValidStatus = true
                    };
                    res = null;
                    upstream = null;
                    return ok;
                }
            }
            catch (OperationCanceledException)
            {
                if (!ct.IsCancellationRequested)
                {
                    if (!gotHeaders) RecordSoftThrottle(entry, RateLimitCooldownMs);
                    string phase = gotHeaders
                        ? ("Direct read timeout (" + READ_STALL_TIMEOUT_MS + "ms)")
                        : ("Direct connect timeout (" + connectTimeoutMs + "ms)");
                    RecordUpstreamError(0, phase + " range=" + pos + "-" + directEnd);
                }
                try { if (upstream != null) upstream.Dispose(); } catch { }
                try { if (res != null) res.Dispose(); } catch { }
                return null;
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                    RecordUpstreamError(0, "Direct " + FormatExceptionShort(ex) + " range=" + pos + "-" + directEnd);
                try { if (upstream != null) upstream.Dispose(); } catch { }
                try { if (res != null) res.Dispose(); } catch { }
                return null;
            }
        }

        private static void CleanupDirectLoser(Task<DirectFirstRead> loserTask, CancellationTokenSource loserCts)
        {
            try { if (loserCts != null) loserCts.Cancel(); } catch { }
            if (loserTask == null)
            {
                try { if (loserCts != null) loserCts.Dispose(); } catch { }
                return;
            }
            loserTask.ContinueWith(delegate(Task<DirectFirstRead> t)
            {
                try
                {
                    if (t.Status == TaskStatus.RanToCompletion && t.Result != null)
                        t.Result.Dispose();
                }
                catch { }
                try { if (loserCts != null) loserCts.Dispose(); } catch { }
            }, TaskContinuationOptions.ExecuteSynchronously);
        }

        private async Task<DirectFirstRead> OpenDirectWithFastHedgeAsync(StreamEntry entry, long pos, long directEnd, bool allowHedge, bool freshPrimary, CancellationToken ct, int connectTimeoutMs = CONNECT_TIMEOUT_MS)
        {
            if (!allowHedge || DirectHedgeDelayMs <= 0)
                return await OpenDirectAndReadFirstAsync(entry, pos, directEnd, freshPrimary, ct, connectTimeoutMs).ConfigureAwait(false);

            var primaryCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task<DirectFirstRead> primaryTask = OpenDirectAndReadFirstAsync(entry, pos, directEnd, freshPrimary, primaryCts.Token, connectTimeoutMs);
            Task delayTask = Task.Delay(DirectHedgeDelayMs, ct);
            Task first = await Task.WhenAny(primaryTask, delayTask).ConfigureAwait(false);
            if (first == primaryTask)
            {
                DirectFirstRead r = await primaryTask.ConfigureAwait(false);
                try { primaryCts.Dispose(); } catch { }
                return r;
            }

            if (ct.IsCancellationRequested)
            {
                CleanupDirectLoser(primaryTask, primaryCts);
                return null;
            }

            // Primary connection stalled on connect or first byte: race a fresh TCP socket (rotates DNS IP via EnableDnsRoundRobin) and keep whichever delivers first.
            var hedgeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task<DirectFirstRead> hedgeTask = OpenDirectAndReadFirstAsync(entry, pos, directEnd, true, hedgeCts.Token, connectTimeoutMs);
            Task winner = await Task.WhenAny(primaryTask, hedgeTask).ConfigureAwait(false);
            if (winner == hedgeTask)
            {
                DirectFirstRead hRes = await hedgeTask.ConfigureAwait(false);
                if (hRes != null && (hRes.ValidStatus || (hRes.Response != null && IsAuthOrExpiredStatus(hRes.Response.StatusCode))))
                {
                    CleanupDirectLoser(primaryTask, primaryCts);
                    try { hedgeCts.Dispose(); } catch { }
                    return hRes;
                }
                if (hRes != null) hRes.Dispose();
                try { hedgeCts.Dispose(); } catch { }
                DirectFirstRead pRes = await primaryTask.ConfigureAwait(false);
                try { primaryCts.Dispose(); } catch { }
                return pRes;
            }
            else
            {
                DirectFirstRead pRes = await primaryTask.ConfigureAwait(false);
                if (pRes != null && (pRes.ValidStatus || (pRes.Response != null && IsAuthOrExpiredStatus(pRes.Response.StatusCode))))
                {
                    CleanupDirectLoser(hedgeTask, hedgeCts);
                    try { primaryCts.Dispose(); } catch { }
                    return pRes;
                }
                if (pRes != null) pRes.Dispose();
                try { primaryCts.Dispose(); } catch { }
                DirectFirstRead hRes = await hedgeTask.ConfigureAwait(false);
                try { hedgeCts.Dispose(); } catch { }
                return hRes;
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
            CancellationToken ct, long directEnd, long prefetchAnchorChunk = -1)
        {
            bool captureHeader = (pos == 0 && entry.HeaderCache == null);
            bool captureTail = (pos >= total - TAIL_CACHE_MAX && total > 4 * 1024 * 1024 && entry.TailCache == null);
            MemoryStream headBuf = captureHeader ? new MemoryStream(HEADER_CACHE_MAX) : null;
            MemoryStream tailBuf = captureTail ? new MemoryStream((int)Math.Min(TAIL_CACHE_MAX, directEnd - pos + 1)) : null;
            long tailCaptureStart = pos;
            long bytesForwarded = 0;
            long prefetchThreshold = prefetchAnchorChunk > 0 ? 64 * 1024 : 128 * 1024;


            bool detached = false, prefetched = false;

            try
            {
                int attempt = 0;
                while (attempt < 3 && pos <= directEnd && !ct.IsCancellationRequested)
                {
                    bool shouldRetry = false;
                    bool refreshedNow = false;
                    bool madeProgress = false;
                    int rateLimitWaitMs = 0;
                    string urlSnap = entry.RemoteUrl;
                    bool allowHedge = (attempt == 0 && bytesForwarded == 0 && !IsThrottled(entry));
                    int connectTimeoutMs = attempt == 0 ? CONNECT_TIMEOUT_MS : (attempt == 1 ? 8000 : 9500);
                    DirectFirstRead opened = await OpenDirectWithFastHedgeAsync(entry, pos, directEnd, allowHedge, attempt > 0, ct, connectTimeoutMs).ConfigureAwait(false);
                    if (ct.IsCancellationRequested)
                    {
                        if (opened != null) opened.Dispose();
                        return -1;
                    }
                    if (opened == null || opened.Response == null)
                    {
                        if (opened != null) opened.Dispose();
                        if (attempt >= 1) refreshedNow = await TryRefreshUrlAsync(entry, urlSnap, ct).ConfigureAwait(false);
                        shouldRetry = (attempt < 2);
                    }
                    else
                    {
                        using (opened)
                        {
                            if (!opened.ValidStatus)
                            {
                                if (IsRateLimitStatus(opened.Response.StatusCode))
                                {
                                    rateLimitWaitMs = Math.Min(RecordRateLimit(entry, opened.Response), 2500);
                                    shouldRetry = (attempt < 2);
                                }
                                else
                                {
                                    if (IsAuthOrExpiredStatus(opened.Response.StatusCode))
                                        refreshedNow = await TryRefreshUrlAsync(entry, urlSnap, ct).ConfigureAwait(false);
                                    shouldRetry = (attempt < 2 && (refreshedNow || !IsAuthOrExpiredStatus(opened.Response.StatusCode)));
                                }
                            }
                            else
                            {
                                if (!headersSent)
                                {
                                    await WriteSuccessHeadersAsync(net, isRange, headerStart, rangeEnd, total, entry.ContentType, ct).ConfigureAwait(false);
                                    headersSent = true;
                                }

                                var upstream = opened.Stream;
                                using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                                using (readCts.Token.Register(delegate { try { opened.Response.Dispose(); } catch { } }))
                                {
                                    var buf = opened.FirstBuf ?? new byte[32768];
                                    int firstPending = opened.FirstCount;
                                    bool firstChunkUsed = false;
                                    while (pos <= directEnd && !ct.IsCancellationRequested)
                                    {
                                        int n;
                                        if (!firstChunkUsed)
                                        {
                                            firstChunkUsed = true;
                                            n = firstPending;
                                        }
                                        else
                                        {
                                            int want = (int)Math.Min(buf.Length, directEnd - pos + 1);
                                            readCts.CancelAfter(READ_STALL_TIMEOUT_MS);
                                            try
                                            {
                                                n = await upstream.ReadAsync(buf, 0, want, readCts.Token).ConfigureAwait(false);
                                            }
                                            catch
                                            {
                                                break;
                                            }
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
                                        // the beginning. Finish only the bounded first MiB after a disconnect (skip on resume).
                                        if (!detached)
                                        {
                                            try { await net.WriteAsync(buf, 0, n, ct).ConfigureAwait(false); }
                                            catch (IOException)
                                            {
                                                if (headBuf == null || entry.IsResume || directEnd == rangeEnd || ct.IsCancellationRequested) throw;
                                                detached = true;
                                            }
                                            if (!detached) bytesForwarded += n;
                                        }
                                        if (!detached && !prefetched && prefetchAnchorChunk >= 0 && directEnd < rangeEnd && bytesForwarded >= prefetchThreshold)
                                        {
                                            TriggerPrefetch(entry, prefetchAnchorChunk);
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

                    if (!shouldRetry) break;
                    if (!madeProgress) attempt++;
                    if (!refreshedNow)
                    {
                        int waitMs = rateLimitWaitMs > 0 ? rateLimitWaitMs : (attempt <= 1 ? 120 : 300);
                        try { await Task.Delay(waitMs, ct).ConfigureAwait(false); } catch { break; }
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
                            lock (entry.CacheLock)
                            {
                                if (entry.HeaderCache == null || arr.Length > entry.HeaderCache.Length)
                                    entry.HeaderCache = arr;
                            }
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
                        using (var res = await SendUpstreamAsync(entry, 0, 65535, attempt > 0, probeCts.Token).ConfigureAwait(false))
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
                                entry.Ahead = entry.TotalSize >= 2L * 1024 * 1024 * 1024 ? 6 : 4;
                                entry.ChainChunks = entry.TotalSize >= 2L * 1024 * 1024 * 1024 ? 48 : 24;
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

        private HttpRequestMessage BuildUpstreamRequest(StreamEntry entry, long start, long end, bool freshConnection = false)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, entry.RemoteUrl);
            if (!string.IsNullOrEmpty(entry.UserAgent)) req.Headers.TryAddWithoutValidation("User-Agent", entry.UserAgent);
            if (!string.IsNullOrEmpty(entry.Referer)) req.Headers.TryAddWithoutValidation("Referer", entry.Referer);
            if (!string.IsNullOrEmpty(entry.Origin)) req.Headers.TryAddWithoutValidation("Origin", entry.Origin);
            if (!string.IsNullOrEmpty(entry.Cookie)) req.Headers.TryAddWithoutValidation("Cookie", entry.Cookie);
            req.Headers.Range = new RangeHeaderValue(start, end);
            if (freshConnection) req.Headers.ConnectionClose = true;
            return req;
        }

        public void AdjustWindow(double rate, double buffered)
        {
            foreach (var entry in _entries.Values)
            {
                // Keep concurrency WAF-friendly (2..4) so peak-hour throttling never snowballs into connection storms.
                if (buffered < 35)
                    entry.Ahead = rate >= 4 * MIB ? MAX_ACCEL_CONCURRENCY : 3;
                else if (buffered < 90)
                    entry.Ahead = 3;
                else
                    entry.Ahead = 2;
            }
        }

        private static void DropDistantPrefetch(StreamEntry entry, long next)
        {
            var obsolete = new List<CancellationTokenSource>();
            int keepAhead = Math.Max(PREFETCH_AHEAD, entry.ChainChunks) + 2;
            lock (entry.CacheLock)
            {
                foreach (var pair in entry.Speculative)
                    if (pair.Key < next - 2 || pair.Key > next + keepAhead) obsolete.Add(pair.Value);
                foreach (var pair in entry.DemandSources)
                    if (pair.Key < next - 2 || pair.Key > next + PREFETCH_AHEAD + 2) obsolete.Add(pair.Value);
            }
            foreach (var source in obsolete)
                try { source.Cancel(); } catch (ObjectDisposedException) { }
        }

        private int EffectiveAhead(StreamEntry entry)
        {
            int ahead = entry.Ahead;
            if (IsThrottled(entry)) return Math.Min(ahead, THROTTLED_AHEAD);
            return ahead;
        }

        private void TriggerPrefetch(StreamEntry entry, long currentChunk)
        {
            long maxChunk = 1 + (entry.TotalSize - 1 - HEADER_CACHE_MAX) / entry.ChunkSize;
            int eff = EffectiveAhead(entry);
            int limit = currentChunk == 0 ? Math.Min(6, eff) : eff;
            for (long offset = 1; offset <= limit; offset++)
            {
                long idx = currentChunk + offset;
                if (idx > maxChunk) break;
                bool needed;
                lock (entry.CacheLock)
                {
                    needed = !entry.Chunks.ContainsKey(idx)
                        && !entry.DiskChunks.ContainsKey(idx)
                        && !entry.InFlight.ContainsKey(idx);
                }
                if (needed)
                {
                    GetOrFetchChunk(entry, idx, true);
                }
            }
        }

        private void ContinueChainedPrefetch(StreamEntry entry)
        {
            if (entry == null || !entry.Segmented || entry.Cts.IsCancellationRequested || IsThrottled(entry)) return;
            long anchor = entry.LastReadChunk;
            if (anchor < 1) return;
            long maxChunk = 1 + (entry.TotalSize - 1 - HEADER_CACHE_MAX) / entry.ChunkSize;
            int chainTarget = entry.DiskEnabled ? entry.ChainChunks : Math.Min(16, entry.ChainChunks);
            long frontierEnd = Math.Min(maxChunk, anchor + chainTarget);
            long nextToFetch = -1;
            lock (entry.CacheLock)
            {
                if (entry.Speculative.Count >= CHAIN_CONCURRENCY) return;
                for (long idx = anchor + 1; idx <= frontierEnd; idx++)
                {
                    if (!entry.Chunks.ContainsKey(idx) && !entry.DiskChunks.ContainsKey(idx) && !entry.InFlight.ContainsKey(idx))
                    {
                        nextToFetch = idx;
                        break;
                    }
                }
            }
            if (nextToFetch > 0)
            {
                GetOrFetchChunk(entry, nextToFetch, true);
            }
        }

        private static string DiskChunkPath(StreamEntry entry, long chunkIdx)
        {
            return Path.Combine(entry.DiskDir, "c_" + chunkIdx + ".bin");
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

                bool hasDisk = entry.DiskEnabled && entry.DiskChunks.ContainsKey(chunkIdx);
                long start = HEADER_CACHE_MAX + (chunkIdx - 1) * entry.ChunkSize;
                long end = Math.Min(entry.TotalSize - 1, start + entry.ChunkSize - 1);
                var source = CancellationTokenSource.CreateLinkedTokenSource(entry.Cts.Token);
                if (speculative) entry.Speculative[chunkIdx] = source;
                else entry.DemandSources[chunkIdx] = source;
                var read = new ChunkRead();
                read.Complete = hasDisk
                    ? LoadDiskOrFetchChunkAsync(entry, chunkIdx, start, end, source, speculative, read)
                    : FetchAndStoreChunkAsync(entry, chunkIdx, start, end, source, speculative, read);
                if (!read.Complete.IsCompleted) entry.InFlight[chunkIdx] = read;
                return read;
            }
        }

        private async Task<byte[]> LoadDiskOrFetchChunkAsync(StreamEntry entry, long chunkIdx, long start, long end, CancellationTokenSource source, bool speculative, ChunkRead read)
        {
            byte[] diskData = null;
            string path = DiskChunkPath(entry, chunkIdx);
            try
            {
                if (File.Exists(path))
                {
                    diskData = await Task.Run(delegate { return File.ReadAllBytes(path); }).ConfigureAwait(false);
                }
            }
            catch { diskData = null; }

            long expectedLen = end - start + 1;
            if (diskData != null && diskData.Length == expectedLen)
            {
                read.Data = diskData;
                read.Publish(diskData.Length);
                var spilled = StoreChunkInRamAndCollectSpills(entry, chunkIdx, diskData);
                if (spilled != null && spilled.Count > 0) SpillChunksToDiskAsync(entry, spilled);
                source.Dispose();
                return diskData;
            }

            // Disk copy missing or corrupted: remove stale entry and fall back seamlessly to upstream fetch.
            lock (entry.CacheLock)
            {
                int oldLen;
                if (entry.DiskChunks.TryGetValue(chunkIdx, out oldLen))
                {
                    entry.DiskChunks.Remove(chunkIdx);
                    entry.DiskLru.Remove(chunkIdx);
                    entry.DiskBytes = Math.Max(0, entry.DiskBytes - oldLen);
                }
            }
            TryDeleteFile(path);
            return await FetchAndStoreChunkAsync(entry, chunkIdx, start, end, source, speculative, read).ConfigureAwait(false);
        }

        private List<Tuple<long, byte[]>> StoreChunkInRamAndCollectSpills(StreamEntry entry, long chunkIdx, byte[] data)
        {
            List<Tuple<long, byte[]>> spilled = null;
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
                    while (entry.Chunks.Count > MAX_RAM_CHUNKS && entry.Lru.First != null)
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
                        byte[] evictBytes;
                        entry.Chunks.TryGetValue(evict, out evictBytes);
                        entry.Lru.Remove(evict);
                        entry.Chunks.Remove(evict);
                        if (entry.DiskEnabled && evictBytes != null && evictBytes.Length > 0 && !entry.DiskChunks.ContainsKey(evict))
                        {
                            if (spilled == null) spilled = new List<Tuple<long, byte[]>>();
                            spilled.Add(Tuple.Create(evict, evictBytes));
                        }
                    }
                }
            }
            return spilled;
        }

        private void SpillChunksToDiskAsync(StreamEntry entry, List<Tuple<long, byte[]>> spilled)
        {
            if (entry == null || !entry.DiskEnabled || spilled == null || spilled.Count == 0 || entry.Cts.IsCancellationRequested) return;
            Task.Run(delegate
            {
                if (entry.Cts.IsCancellationRequested || !HasEnoughDiskSpace(_diskRoot))
                {
                    entry.DiskEnabled = false;
                    return;
                }
                try { Directory.CreateDirectory(entry.DiskDir); }
                catch { entry.DiskEnabled = false; return; }

                foreach (var item in spilled)
                {
                    if (entry.Cts.IsCancellationRequested) return;
                    long idx = item.Item1;
                    byte[] bytes = item.Item2;
                    string targetPath = DiskChunkPath(entry, idx);
                    string tmpPath = targetPath + ".tmp";
                    try
                    {
                        File.WriteAllBytes(tmpPath, bytes);
                        if (File.Exists(targetPath)) File.Delete(targetPath);
                        File.Move(tmpPath, targetPath);
                    }
                    catch
                    {
                        TryDeleteFile(tmpPath);
                        continue;
                    }

                    List<string> toDelete = null;
                    lock (entry.CacheLock)
                    {
                        if (entry.Cts.IsCancellationRequested)
                        {
                            TryDeleteFile(targetPath);
                            return;
                        }
                        if (!entry.DiskChunks.ContainsKey(idx))
                        {
                            entry.DiskChunks[idx] = bytes.Length;
                            entry.DiskBytes += bytes.Length;
                        }
                        entry.DiskLru.Remove(idx);
                        entry.DiskLru.AddLast(idx);

                        while (entry.DiskBytes > MAX_DISK_POOL_BYTES && entry.DiskLru.First != null)
                        {
                            long evict = entry.DiskLru.First.Value;
                            if (evict >= entry.LastReadChunk && evict <= entry.LastReadChunk + entry.ChainChunks)
                            {
                                var node = entry.DiskLru.First;
                                long bestEvict = evict;
                                while (node != null)
                                {
                                    if (node.Value < entry.LastReadChunk || node.Value > entry.LastReadChunk + entry.ChainChunks + 2)
                                    {
                                        bestEvict = node.Value;
                                        break;
                                    }
                                    node = node.Next;
                                }
                                evict = bestEvict;
                            }
                            int oldLen;
                            if (entry.DiskChunks.TryGetValue(evict, out oldLen))
                            {
                                entry.DiskChunks.Remove(evict);
                                entry.DiskBytes = Math.Max(0, entry.DiskBytes - oldLen);
                            }
                            entry.DiskLru.Remove(evict);
                            if (toDelete == null) toDelete = new List<string>();
                            toDelete.Add(DiskChunkPath(entry, evict));
                        }
                    }
                    if (toDelete != null)
                    {
                        foreach (var p in toDelete) TryDeleteFile(p);
                    }
                }
            });
        }

        private async Task<byte[]> FetchAndStoreChunkAsync(StreamEntry entry, long chunkIdx, long start, long end, CancellationTokenSource source, bool speculative, ChunkRead read)
        {
            try
            {
                byte[] data = await FetchRangeBytesAsync(entry, start, end, read, speculative ? _accelSlots : _readerSlots, source.Token, false, speculative).ConfigureAwait(false);
                var spilled = StoreChunkInRamAndCollectSpills(entry, chunkIdx, data);
                if (spilled != null && spilled.Count > 0) SpillChunksToDiskAsync(entry, spilled);
                if (data != null && data.Length > 0 && !source.IsCancellationRequested)
                    ContinueChainedPrefetch(entry);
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

        private void MaybeProactiveRefresh(StreamEntry entry)
        {
            if (entry == null || entry.RefreshUrl == null || entry.Cts.IsCancellationRequested) return;
            long ageMs = JsonHelper.NowMs() - Interlocked.Read(ref entry.UrlUpdatedAtMs);
            if (ageMs < 9L * 60 * 1000) return;
            if (Interlocked.CompareExchange(ref entry.ProactiveRefreshing, 1, 0) != 0) return;
            string snap = entry.RemoteUrl;
            Task.Run(async delegate
            {
                try
                {
                    bool ok = await TryRefreshUrlAsync(entry, snap, entry.Cts.Token).ConfigureAwait(false);
                    if (!ok)
                    {
                        // Back off 60s before next proactive check so a transient API hiccup never spams RefreshUrl.
                        Interlocked.Exchange(ref entry.UrlUpdatedAtMs, JsonHelper.NowMs() - 8L * 60 * 1000);
                    }
                }
                catch { }
                finally { Interlocked.Exchange(ref entry.ProactiveRefreshing, 0); }
            });
        }

        private async Task<byte[]> FetchRangeBytesAsync(StreamEntry entry, long start, long end, ChunkRead read, SemaphoreSlim slots, CancellationToken ct, bool freshConnection = false, bool isSpeculative = false)
        {
            long expectedLen = end - start + 1;
            if (expectedLen <= 0) return null;
            MaybeProactiveRefresh(entry);

            bool gotSlot = false;
            try
            {
                await slots.WaitAsync(ct).ConfigureAwait(false);
                gotSlot = true;
                var buf = read.Data = new byte[(int)expectedLen];
                int totalRead = 0;
                int progressBonus = 0;

                for (int attempt = 0; attempt < MAX_CHUNK_ATTEMPTS; attempt++)
                {
                    bool shouldRetry = false;
                    bool refreshedNow = false;
                    int rateLimitWaitMs = 0;
                    string urlSnap = entry.RemoteUrl;
                    bool needRefreshOnError = false;
                    bool useFresh = freshConnection || attempt > 0;
                    int beforeAttemptBytes = totalRead;
                    bool gotHeaders = false;
                    bool evictedSlow = false;
                    try
                    {
                        using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            connectCts.CancelAfter(CONNECT_TIMEOUT_MS);
                            using (var res = await SendUpstreamAsync(entry, start + totalRead, end, useFresh, connectCts.Token, isSpeculative).ConfigureAwait(false))
                            {
                                gotHeaders = true;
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
                                    if (IsRateLimitStatus(res.StatusCode))
                                    {
                                        int ra = RecordRateLimit(entry, res);
                                        rateLimitWaitMs = Math.Min(ra, isSpeculative ? 6000 : 3000);
                                        shouldRetry = (attempt + 1 < MAX_CHUNK_ATTEMPTS && !ct.IsCancellationRequested);
                                    }
                                    else
                                    {
                                        if (IsAuthOrExpiredStatus(res.StatusCode))
                                            refreshedNow = await TryRefreshUrlAsync(entry, urlSnap, ct).ConfigureAwait(false);
                                        shouldRetry = (attempt + 1 < MAX_CHUNK_ATTEMPTS && (refreshedNow || !IsAuthOrExpiredStatus(res.StatusCode)));
                                    }
                                }
                                else
                                {
                                    using (var stream = await res.Content.ReadAsStreamAsync().ConfigureAwait(false))
                                    using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                                    using (readCts.Token.Register(delegate { try { res.Dispose(); } catch { } }))
                                    {
                                        long attemptStartMs = JsonHelper.NowMs();
                                        int attemptStartBytes = totalRead;
                                        while (totalRead < expectedLen)
                                        {
                                            int toRead = buf.Length - totalRead;
                                            readCts.CancelAfter(READ_STALL_TIMEOUT_MS);
                                            int n = await stream.ReadAsync(buf, totalRead, toRead, readCts.Token).ConfigureAwait(false);
                                            if (n <= 0) break;
                                            totalRead += n;
                                            read.Publish(totalRead);
                                            RecordBytes(n);
                                            // Evict only truly dead/zombie speculative sockets (<48 KB/s after 8s) and never during throttle cooldown.
                                            if (isSpeculative && !IsThrottled(entry) && attempt + 1 < MAX_CHUNK_ATTEMPTS && totalRead < expectedLen)
                                            {
                                                long elapsedMs = JsonHelper.NowMs() - attemptStartMs;
                                                if (elapsedMs >= 8000)
                                                {
                                                    double avgBps = ((totalRead - attemptStartBytes) * 1000.0) / elapsedMs;
                                                    if (avgBps < 48 * 1024)
                                                    {
                                                        evictedSlow = true;
                                                        break;
                                                    }
                                                }
                                            }
                                        }
                                        readCts.CancelAfter(Timeout.Infinite);

                                        if (totalRead == expectedLen)
                                            return buf;
                                        if (!evictedSlow && totalRead > beforeAttemptBytes && progressBonus < 2)
                                        {
                                            progressBonus++;
                                            attempt = Math.Max(0, attempt - 1);
                                        }
                                        shouldRetry = (attempt + 1 < MAX_CHUNK_ATTEMPTS && !ct.IsCancellationRequested);
                                    }
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        if (!gotHeaders && ex is OperationCanceledException && !ct.IsCancellationRequested)
                        {
                            RecordSoftThrottle(entry, RateLimitCooldownMs);
                            rateLimitWaitMs = Math.Max(rateLimitWaitMs, isSpeculative ? 1500 : 600);
                        }
                        if (!isSpeculative && !ct.IsCancellationRequested)
                            RecordUpstreamError(0, "Chunk " + FormatExceptionShort(ex) + " range=" + (start + totalRead) + "-" + end);
                        if (!evictedSlow && totalRead > beforeAttemptBytes && progressBonus < 2)
                        {
                            progressBonus++;
                            attempt = Math.Max(0, attempt - 1);
                        }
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
                            int delayMs = rateLimitWaitMs > 0 ? rateLimitWaitMs : (attempt == 0 ? 350 : (attempt == 1 ? 800 : 1500));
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
            try { _freshHttp.Dispose(); } catch { }
            try { _readerSlots.Dispose(); } catch { }
            try { _accelSlots.Dispose(); } catch { }
            TryDeleteDir(_diskRoot);
        }
    }
}
