using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Rialto
{
    public class LibraryScanner
    {
        private static readonly HashSet<string> SkippedDirNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "AUXDATA", "BACKUP", "BDJO", "CLIPINF", "JAR", "META", "PLAYLIST",
            "CERTIFICATE", "AACS", "ANY!", "MAKEMKV",
            "@eaDir", "#recycle", "$RECYCLE.BIN", "System Volume Information",
            "__MACOSX", ".Trash", ".Trashes", ".Spotlight-V100", ".fseventsd"
        };

        private class WalkStats
        {
            public int CacheHits;
            public int ApiCalls;
            public int PrunedDirs;
            public int FailedDirs;
            public long LastEmitMs;
        }

        private readonly AppStore _store;
        private readonly QuarkClient _quark;
        private readonly Netdisk115Client _net115;
        private readonly MetadataService _meta;
        private readonly object _ctsLock = new object();
        private CancellationTokenSource _cts;

        public ScanProgressState State { get; private set; }
        public event Action<ScanProgressState> ProgressChanged;
        public event Action LibraryUpdated;

        public LibraryScanner(AppStore store, QuarkClient quark, MetadataService meta, Netdisk115Client net115 = null)
        {
            _store = store;
            _quark = quark;
            _net115 = net115;
            _meta = meta;
            State = new ScanProgressState();
        }

        public bool IsRunning { get { return State.Running; } }

        public void Cancel()
        {
            lock (_ctsLock)
            {
                if (_cts != null)
                {
                    try { _cts.Cancel(); } catch { }
                }
            }
        }

        private void Emit()
        {
            var h = ProgressChanged;
            if (h == null) return;
            var s = State;
            var snap = new ScanProgressState
            {
                Running = s.Running,
                Phase = s.Phase,
                FilesFound = s.FilesFound,
                ItemsTotal = s.ItemsTotal,
                MetadataDone = s.MetadataDone,
                MetadataTotal = s.MetadataTotal,
                Message = s.Message,
                Error = s.Error
            };
            h(snap);
        }

        public async Task StartScanAsync(List<ScanRoot> roots = null, bool forceFull = false)
        {
            CancellationTokenSource localCts;
            lock (_ctsLock)
            {
                if (State.Running) return;
                State = new ScanProgressState { Running = true, Phase = "scanning", Message = forceFull ? "正在全量连接网盘…" : "正在极速增量同步网盘…" };
                localCts = new CancellationTokenSource();
                _cts = localCts;
            }
            var sw = Stopwatch.StartNew();
            var ct = localCts.Token;

            List<ScanRoot> useRoots;
            if (roots != null && roots.Count > 0)
                useRoots = roots;
            else if (_store.Config.ScanRoots.Count > 0)
                useRoots = _store.Config.ScanRoots;
            else
            {
                useRoots = new List<ScanRoot>();
                if (_quark != null && _quark.HasCookie())
                    useRoots.Add(new ScanRoot { Provider = "quark", Fid = "0", Name = "夸克全部文件", Path = "/" });
                if (_net115 != null && _net115.HasCookie())
                    useRoots.Add(new ScanRoot { Provider = "115", Fid = "0", Name = "115 全部文件", Path = "/" });
                if (useRoots.Count == 0)
                    useRoots.Add(new ScanRoot { Provider = "quark", Fid = "0", Name = "全部文件", Path = "/" });
            }

            Emit();

            var quarkSem = new SemaphoreSlim(6, 6);
            var net115Sem = new SemaphoreSlim(1, 1);

            try
            {
                if (forceFull) _meta.ClearAllFailedCooldowns();
                var oldDirCache = forceFull
                    ? new Dictionary<string, CachedDirEntry>(StringComparer.OrdinalIgnoreCase)
                    : _store.LoadDirCache();
                var newDirCache = new ConcurrentDictionary<string, CachedDirEntry>(StringComparer.OrdinalIgnoreCase);

                var videos = new List<QuarkFileEntry>();
                var subs = new List<QuarkFileEntry>();
                var listLock = new object();
                var visited = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
                var stats = new WalkStats();

                foreach (var root in useRoots)
                {
                    ct.ThrowIfCancellationRequested();
                    string prov = string.IsNullOrEmpty(root.Provider) ? "quark" : root.Provider;
                    if (prov == "115" && (_net115 == null || !_net115.HasCookie())) continue;
                    if (prov != "115" && (_quark == null || !_quark.HasCookie())) continue;
                    await WalkDirAsync(
                        prov, root.Fid, root.Path == "/" ? "" : root.Path.TrimEnd('/'), null,
                        forceFull, oldDirCache, newDirCache, quarkSem, net115Sem,
                        visited, videos, subs, listLock, stats, ct).ConfigureAwait(false);
                }

                if (stats.FailedDirs > 0)
                {
                    State.Running = false;
                    State.Phase = "error";
                    State.Message = "同步中断：有 " + stats.FailedDirs + " 个网盘目录读取失败，已保留原片库，请稍后重试";
                    _store.Log("Scan aborted without replacing library: FailedDirs=" + stats.FailedDirs);
                    Emit();
                    return;
                }

                // Persist fresh directory cache for future sub-second incremental syncs
                _store.SaveDirCache(new Dictionary<string, CachedDirEntry>(newDirCache, StringComparer.OrdinalIgnoreCase));

                State.Phase = "parsing";
                State.Message = "正在进行影视意图识别与智能归类…";
                Emit();

                string rootName = useRoots.Count == 1 ? useRoots[0].Name : "多个目录";
                var grpRes = MediaParser.GroupMediaWithIntent(videos, subs, rootName, true);
                var grouped = MergeDuplicateItemsByMeta(grpRes.Items);
                int noiseCount = grpRes.FilteredNoiseCount;

                // Self-healing metadata preservation + 100% permanent protection for ManualLocked & matched items!
                var oldByKey = new Dictionary<string, MediaItem>(StringComparer.OrdinalIgnoreCase);
                var oldLockedByFid = new Dictionary<string, MediaItem>(StringComparer.OrdinalIgnoreCase);
                var oldMetaByFid = new Dictionary<string, MediaItem>(StringComparer.OrdinalIgnoreCase);
                var oldSnapshot = _store.GetLibrarySnapshot();
                foreach (var old in oldSnapshot)
                {
                    if (!string.IsNullOrEmpty(old.Key)) oldByKey[old.Key] = old;
                    if (old.Files != null)
                    {
                        if (old.ManualLocked)
                        {
                            foreach (var of in old.Files)
                                if (!string.IsNullOrEmpty(of.Fid)) oldLockedByFid[of.Fid] = old;
                        }
                        else if (old.Meta != null)
                        {
                            foreach (var of in old.Files)
                                if (!string.IsNullOrEmpty(of.Fid) && !oldMetaByFid.ContainsKey(of.Fid))
                                    oldMetaByFid[of.Fid] = old;
                        }
                    }
                }
                // Count how many distinct newly-grouped items reference each previously locked/matched item.
                // If an old multi-file movie stayed intact (refCount <= 1), always preserve its state;
                // only guard with IsMetaConsistentWithLocal when a mis-merged legacy container is split across 2+ new items.
                var lockedRefCount = new Dictionary<MediaItem, int>();
                var metaRefCount = new Dictionary<MediaItem, int>();
                foreach (var item in grouped)
                {
                    var touchedLocked = new HashSet<MediaItem>();
                    var touchedMeta = new HashSet<MediaItem>();
                    if (item.Files != null)
                    {
                        foreach (var nf in item.Files)
                        {
                            if (string.IsNullOrEmpty(nf.Fid)) continue;
                            MediaItem cand;
                            if (oldLockedByFid.TryGetValue(nf.Fid, out cand))
                                touchedLocked.Add(cand);
                            if (oldMetaByFid.TryGetValue(nf.Fid, out cand))
                                touchedMeta.Add(cand);
                        }
                    }
                    foreach (var cand in touchedLocked)
                    {
                        int c;
                        lockedRefCount.TryGetValue(cand, out c);
                        lockedRefCount[cand] = c + 1;
                    }
                    foreach (var cand in touchedMeta)
                    {
                        int c;
                        metaRefCount.TryGetValue(cand, out c);
                        metaRefCount[cand] = c + 1;
                    }
                }

                var claimedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in grouped)
                {
                    MediaItem prev = null;
                    if (item.Files != null)
                    {
                        foreach (var nf in item.Files)
                        {
                            MediaItem cand;
                            if (!string.IsNullOrEmpty(nf.Fid) && oldLockedByFid.TryGetValue(nf.Fid, out cand))
                            {
                                int refs = 0;
                                lockedRefCount.TryGetValue(cand, out refs);
                                bool safeMovieLock = cand.Kind == "tv" || cand.Files.Count <= 1 || refs <= 1
                                    || (cand.Meta != null && MetadataService.IsMetaConsistentWithLocal(item, cand.Meta));
                                if (safeMovieLock)
                                {
                                    prev = cand;
                                    break;
                                }
                            }
                        }
                    }
                    if (prev == null)
                    {
                        MediaItem byKeyCand;
                        if (oldByKey.TryGetValue(item.Key, out byKeyCand))
                        {
                            int refs = 0;
                            lockedRefCount.TryGetValue(byKeyCand, out refs);
                            bool safeKeyLock = !byKeyCand.ManualLocked || byKeyCand.Kind == "tv" || byKeyCand.Files.Count <= 1 || refs <= 1
                                || (byKeyCand.Meta != null && MetadataService.IsMetaConsistentWithLocal(item, byKeyCand.Meta));
                            if (safeKeyLock) prev = byKeyCand;
                        }
                    }
                    // Fallback by Fid for already-matched items (e.g. canonicalized TV key or renamed folder)
                    // so re-syncing never throws away valid metadata and triggers random re-matching!
                    if (prev == null && item.Files != null)
                    {
                        foreach (var nf in item.Files)
                        {
                            MediaItem cand;
                            if (!string.IsNullOrEmpty(nf.Fid) && oldMetaByFid.TryGetValue(nf.Fid, out cand)
                                && cand.Kind == item.Kind && cand.Meta != null)
                            {
                                int refs = 0;
                                metaRefCount.TryGetValue(cand, out refs);
                                if ((refs <= 1 || cand.Kind == "tv") && MetadataService.IsMetaConsistentWithLocal(item, cand.Meta))
                                {
                                    prev = cand;
                                    break;
                                }
                            }
                        }
                    }

                    if (prev != null && !string.IsNullOrEmpty(prev.Id) && claimedIds.Add(prev.Id))
                    {
                        item.Id = prev.Id;
                    }

                    if (prev != null && prev.ManualLocked)
                    {
                        item.ManualLocked = true;
                        if (!string.IsNullOrWhiteSpace(prev.Title)) item.Title = prev.Title;
                        if (prev.Year.HasValue) item.Year = prev.Year;
                        if (!string.IsNullOrWhiteSpace(prev.Kind)) item.Kind = prev.Kind;
                        item.Meta = prev.Meta;
                        item.Cover = prev.Cover;
                        item.CoverRemote = prev.CoverRemote;
                    }
                    else if (prev != null && prev.Meta != null &&
                        MetadataService.IsMetaConsistentWithLocal(item, prev.Meta))
                    {
                        item.Meta = prev.Meta;
                        item.Cover = prev.Cover;
                        item.CoverRemote = prev.CoverRemote;
                        var seasons = new HashSet<int>();
                        foreach (var f in item.Files) if (f.Season.HasValue) seasons.Add(f.Season.Value);
                        string dispTitle = (item.Kind == "tv" && seasons.Count >= 2)
                            ? MetadataService.StripSeasonSuffix(prev.Meta.Title)
                            : prev.Meta.Title;
                        if (!string.IsNullOrWhiteSpace(dispTitle)) item.Title = dispTitle;
                        if (prev.Meta.Year.HasValue) item.Year = prev.Meta.Year;
                    }
                }

                _store.ReplaceLibrary(grouped);
                _store.Config.LastScanAt = JsonHelper.NowMs();
                _store.SaveLibrary();
                _store.SaveConfig();

                State.ItemsTotal = grouped.Count;
                var lu = LibraryUpdated;
                if (lu != null) lu();

                if (_store.Config.AutoMatch)
                {
                    var needMeta = grouped.FindAll(delegate(MediaItem x)
                    {
                        bool needOverseasPoster = MetadataService.NeedsOverseasEnglishPoster(x) && !_meta.HasOverseasPosterFailed(x);
                        if (x.ManualLocked) return needOverseasPoster;
                        if (x.Meta == null) return forceFull || !_meta.HasAutoMatchFailed(x);
                        return !MetadataService.IsMetaConsistentWithLocal(x, x.Meta)
                            || string.IsNullOrEmpty(_store.ResolveCoverLocalPath(x))
                            || (x.Meta.Source == "imdb" && string.IsNullOrWhiteSpace(x.Meta.Intro))
                            || needOverseasPoster;
                    });
                    if (needMeta.Count > 0)
                    {
                        State.Phase = "metadata";
                        State.MetadataTotal = needMeta.Count;
                        State.MetadataDone = 0;
                        Emit();

                        int doneCount = 0;
                        int unsavedCount = 0;
                        var metaLock = new object();
                        var metaSem = new SemaphoreSlim(Math.Min(3, needMeta.Count), Math.Min(3, needMeta.Count));
                        var metaTasks = new List<Task>();

                        try
                        {
                            for (int i = 0; i < needMeta.Count; i++)
                            {
                                var it = needMeta[i];
                                metaTasks.Add(Task.Run(async delegate
                                {
                                    await metaSem.WaitAsync(ct).ConfigureAwait(false);
                                    try
                                    {
                                        ct.ThrowIfCancellationRequested();
                                        if (!it.ManualLocked && it.Meta != null && !MetadataService.IsMetaConsistentWithLocal(it, it.Meta))
                                        {
                                            it.Title = !string.IsNullOrWhiteSpace(it.RawTitle) ? it.RawTitle : it.Title;
                                            it.Meta = null;
                                            it.Cover = "";
                                            it.CoverRemote = "";
                                        }
                                        lock (metaLock)
                                        {
                                            State.Message = "正在高速匹配海报 (" + Math.Min(doneCount + 1, needMeta.Count) + "/" + needMeta.Count + ")：" + it.Title;
                                        }
                                        Emit();
                                        try
                                        {
                                            bool canEnrichInPlace = it.Meta != null && !string.IsNullOrEmpty(it.Meta.DoubanId) && (
                                                it.ManualLocked
                                                || (it.Meta.Source == "imdb" && it.Meta.DoubanId.StartsWith("tt", StringComparison.OrdinalIgnoreCase))
                                                || (MetadataService.NeedsOverseasEnglishPoster(it) && !_meta.HasOverseasPosterFailed(it))
                                            );
                                            if (canEnrichInPlace)
                                            {
                                                await _meta.EnrichExistingMetaAsync(it, ct).ConfigureAwait(false);
                                            }
                                            else
                                            {
                                                bool ok = await _meta.MatchAndApplyAsync(it, ct).ConfigureAwait(false);
                                                if (!ok && it.Meta == null) _meta.MarkAutoMatchFailed(it);
                                            }
                                        }
                                        catch (OperationCanceledException)
                                        {
                                            if (ct.IsCancellationRequested) throw;
                                        }
                                        catch { }

                                        bool shouldFlush = false;
                                        lock (metaLock)
                                        {
                                            doneCount++;
                                            unsavedCount++;
                                            State.MetadataDone = doneCount;
                                            if (unsavedCount >= 3 || doneCount == needMeta.Count)
                                            {
                                                unsavedCount = 0;
                                                shouldFlush = true;
                                            }
                                        }
                                        Emit();
                                        if (shouldFlush)
                                        {
                                            _store.SaveLibrary();
                                            var lu2 = LibraryUpdated;
                                            if (lu2 != null) lu2();
                                        }
                                    }
                                    finally
                                    {
                                        metaSem.Release();
                                    }
                                }, ct));
                            }
                            await Task.WhenAll(metaTasks.ToArray()).ConfigureAwait(false);
                        }
                        finally
                        {
                            try { metaSem.Dispose(); } catch { }
                        }
                    }
                }

                // Post-metadata cross-folder & multi-season & sibling-mask deduplication
                var deduped = MergeDuplicateItemsByMeta(grouped);
                if (deduped.Count != grouped.Count)
                {
                    _store.ReplaceLibrary(deduped);
                    _store.SaveLibrary();
                    var lu3 = LibraryUpdated;
                    if (lu3 != null) lu3();
                }

                sw.Stop();
                string elapsedStr = sw.Elapsed.TotalSeconds < 10
                    ? (sw.Elapsed.TotalSeconds.ToString("0.0") + " 秒")
                    : (((int)Math.Round(sw.Elapsed.TotalSeconds)) + " 秒");
                string cacheNote = stats.CacheHits > 0 ? (" · 缓存跳过 " + stats.CacheHits + " 个未变动目录") : "";
                string noiseNote = noiseCount > 0 ? (" · 过滤 " + noiseCount + " 项花絮") : "";

                State.Running = false;
                State.Phase = "done";
                State.Message = "同步完成（" + elapsedStr + "）：" + deduped.Count + " 部影视" + cacheNote + noiseNote;
                Emit();
            }
            catch (OperationCanceledException)
            {
                State.Running = false;
                State.Phase = "cancelled";
                State.Message = "已取消扫描";
                Emit();
            }
            catch (Exception ex)
            {
                _store.Log("Scan error: " + ex);
                State.Running = false;
                State.Phase = "error";
                State.Error = ex.Message;
                State.Message = "扫描失败：" + ex.Message;
                Emit();
            }
            finally
            {
                try { quarkSem.Dispose(); } catch { }
                try { net115Sem.Dispose(); } catch { }
                lock (_ctsLock)
                {
                    if (_cts == localCts) _cts = null;
                }
                try { localCts.Dispose(); } catch { }
            }
        }

        public static List<MediaItem> MergeDuplicateItemsByMeta(List<MediaItem> items)
        {
            if (items == null || items.Count <= 1) return items ?? new List<MediaItem>();

            // Pass 0: Title / RawTitle / AltTitle + compatible-year unification
            // Merges identical movies/shows across Quark + 115 even before metadata scraping,
            // or when one cloud copy carries a release year (`盗梦空间 (2010)`) and the other omits it (`盗梦空间`),
            // or when one uses English (`Inception`) and the other is bilingual (`盗梦空间 Inception`).
            var absorbed = new HashSet<MediaItem>();
            var titleWork = new List<MediaItem>(items);
            // Deterministic merge target priority so async directory scan order never flips Season 1 -> Season 2/3!
            titleWork.Sort(delegate(MediaItem a, MediaItem b)
            {
                if (a.ManualLocked != b.ManualLocked) return a.ManualLocked ? -1 : 1;
                bool ma = a.Meta != null, mb = b.Meta != null;
                if (ma != mb) return ma ? -1 : 1;
                int sa = a.Season ?? 99, sb = b.Season ?? 99;
                if (a.Kind == "tv" && b.Kind == "tv" && sa != sb) return sa.CompareTo(sb);
                int ya = a.Year ?? 9999, yb = b.Year ?? 9999;
                if (ya != yb) return ya.CompareTo(yb);
                return string.Compare(a.Key ?? "", b.Key ?? "", StringComparison.OrdinalIgnoreCase);
            });
            for (int i = 0; i < titleWork.Count; i++)
            {
                var a = titleWork[i];
                if (absorbed.Contains(a)) continue;
                var keysA = ExtractComparableTitleKeys(a);
                if (keysA.Count == 0) continue;

                for (int j = i + 1; j < titleWork.Count; j++)
                {
                    var b = titleWork[j];
                    if (absorbed.Contains(b) || a.Kind != b.Kind) continue;
                    // Never force-merge two items with distinct verified Douban IDs and distant years (remakes)
                    if (a.Meta != null && b.Meta != null &&
                        a.Meta.Source == "douban" && b.Meta.Source == "douban" &&
                        !string.IsNullOrEmpty(a.Meta.DoubanId) && !string.IsNullOrEmpty(b.Meta.DoubanId) &&
                        !string.Equals(a.Meta.DoubanId, b.Meta.DoubanId, StringComparison.OrdinalIgnoreCase) &&
                        a.Year.HasValue && b.Year.HasValue && Math.Abs(a.Year.Value - b.Year.Value) >= 3)
                        continue;

                    if (!AreYearsCompatibleForMerge(a, b)) continue;
                    var keysB = ExtractComparableTitleKeys(b);
                    bool titleMatch = false;
                    foreach (var ka in keysA)
                    {
                        if (keysB.Contains(ka)) { titleMatch = true; break; }
                    }
                    if (!titleMatch) continue;

                    MergeIntoTarget(a, b);
                    foreach (var kb in keysB) keysA.Add(kb);
                    absorbed.Add(b);
                }
            }

            var afterTitle = titleWork.FindAll(delegate(MediaItem x) { return !absorbed.Contains(x); });
            absorbed.Clear();

            // Pass 1: Sibling obfuscated mask unification (e.g. unmatched `是II相` S1 1986 merges into matched `是，首相` S2 1987!)
            var matchedItems = afterTitle.FindAll(delegate(MediaItem x) { return x.Meta != null && !string.IsNullOrEmpty(x.Meta.Title); });
            foreach (var unmatched in afterTitle)
            {
                if (unmatched.Meta != null) continue;
                string raw = !string.IsNullOrWhiteSpace(unmatched.RawTitle) ? unmatched.RawTitle : unmatched.Title;
                foreach (var target in matchedItems)
                {
                    if (target.Kind != unmatched.Kind) continue;
                    if (!MetadataService.MatchesWildcardMask(raw, target.Meta.Title)) continue;
                    if (unmatched.Year.HasValue && target.Year.HasValue && Math.Abs(unmatched.Year.Value - target.Year.Value) > 6) continue;
                    if (unmatched.Kind == "tv" && HasSeasonOverlap(target, unmatched) && !HasDifferentCloudProvider(target, unmatched)) continue;

                    MergeIntoTarget(target, unmatched);
                    absorbed.Add(unmatched);
                    break;
                }
            }

            // Pass 2: Merge matched items sharing the exact same DoubanId, OR same normalized Meta.Title / Meta.OriginalTitle
            // across different metadata engines (Douban vs Maoyan) or across different clouds (Quark + 115)!
            var byMetaId = new Dictionary<string, MediaItem>(StringComparer.OrdinalIgnoreCase);
            var byCanonicalTitle = new Dictionary<string, List<MediaItem>>(StringComparer.OrdinalIgnoreCase);
            var outList = new List<MediaItem>();

            foreach (var it in afterTitle)
            {
                if (absorbed.Contains(it)) continue;
                string mid = it.Meta != null ? (it.Meta.DoubanId ?? "") : "";
                string mk = !string.IsNullOrEmpty(mid) ? (it.Kind + ":" + mid) : "";

                if (!string.IsNullOrEmpty(mk))
                {
                    MediaItem existing;
                    if (byMetaId.TryGetValue(mk, out existing))
                    {
                        MergeIntoTarget(existing, it);
                        continue;
                    }
                }

                // Cross-source / Cross-cloud canonical title match (handles Douban vs Maoyan ID mismatch & Quark+115 overlap!)
                var canonKeys = ExtractCanonicalMetaKeys(it);
                MediaItem canonTarget = null;
                foreach (var ck in canonKeys)
                {
                    List<MediaItem> bucket;
                    if (!byCanonicalTitle.TryGetValue(ck, out bucket)) continue;
                    foreach (var cand in bucket)
                    {
                        if (cand.Kind != it.Kind) continue;
                        if (cand.Meta != null && it.Meta != null &&
                            cand.Meta.Source == "douban" && it.Meta.Source == "douban" &&
                            !string.IsNullOrEmpty(cand.Meta.DoubanId) && !string.IsNullOrEmpty(it.Meta.DoubanId) &&
                            !string.Equals(cand.Meta.DoubanId, it.Meta.DoubanId, StringComparison.OrdinalIgnoreCase) &&
                            cand.Year.HasValue && it.Year.HasValue && Math.Abs(cand.Year.Value - it.Year.Value) >= 3)
                            continue;
                        if (!AreYearsCompatibleForMerge(cand, it)) continue;
                        if (it.Kind == "tv" && HasSeasonOverlap(cand, it) && !HasDifferentCloudProvider(cand, it))
                        {
                            // Same cloud & overlapping seasons: still merge if exact same meta title (e.g. duplicate copies across folders)
                            string mtA = cand.Meta != null ? MediaParser.NormalizeKey(MetadataService.StripSeasonSuffix(cand.Meta.Title)) : "";
                            string mtB = it.Meta != null ? MediaParser.NormalizeKey(MetadataService.StripSeasonSuffix(it.Meta.Title)) : "";
                            if (mtA.Length < 2 || mtA != mtB) continue;
                        }
                        canonTarget = cand;
                        break;
                    }
                    if (canonTarget != null) break;
                }

                if (canonTarget != null)
                {
                    MergeIntoTarget(canonTarget, it);
                    if (!string.IsNullOrEmpty(mk) && !byMetaId.ContainsKey(mk)) byMetaId[mk] = canonTarget;
                    continue;
                }

                if (!string.IsNullOrEmpty(mk)) byMetaId[mk] = it;
                foreach (var ck in canonKeys)
                {
                    List<MediaItem> bucket;
                    if (!byCanonicalTitle.TryGetValue(ck, out bucket))
                    {
                        bucket = new List<MediaItem>();
                        byCanonicalTitle[ck] = bucket;
                    }
                    bucket.Add(it);
                }
                outList.Add(it);
            }
            return outList;
        }

        private static bool AreYearsCompatibleForMerge(MediaItem a, MediaItem b)
        {
            int? ya = a.Year ?? (a.Meta != null ? a.Meta.Year : null);
            int? yb = b.Year ?? (b.Meta != null ? b.Meta.Year : null);
            if (!ya.HasValue || !yb.HasValue) return true;
            int maxDiff = a.Kind == "tv" ? 15 : 1;
            return Math.Abs(ya.Value - yb.Value) <= maxDiff;
        }

        private static bool HasDifferentCloudProvider(MediaItem a, MediaItem b)
        {
            return (a.HasQuark && b.Has115) || (a.Has115 && b.HasQuark);
        }

        private static HashSet<string> ExtractComparableTitleKeys(MediaItem item)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string, int> add = delegate(string raw, int minLen)
            {
                if (string.IsNullOrWhiteSpace(raw)) return;
                string k = MediaParser.NormalizeKey(MetadataService.StripSeasonSuffix(raw));
                if (k.Length >= minLen) keys.Add(k);
            };
            add(item.Title, 2);
            add(item.RawTitle, 2);
            add(item.AltTitle, 3);
            if (item.Meta != null)
            {
                add(item.Meta.Title, 2);
                add(item.Meta.OriginalTitle, 4);
            }
            return keys;
        }

        private static List<string> ExtractCanonicalMetaKeys(MediaItem item)
        {
            var keys = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string, int> add = delegate(string raw, int minLen)
            {
                if (string.IsNullOrWhiteSpace(raw)) return;
                string k = MediaParser.NormalizeKey(MetadataService.StripSeasonSuffix(raw));
                if (k.Length >= minLen)
                {
                    string typed = item.Kind + ":" + k;
                    if (seen.Add(typed)) keys.Add(typed);
                }
            };
            if (item.Meta != null)
            {
                add(item.Meta.Title, 2);
                add(item.Meta.OriginalTitle, 4);
            }
            add(item.Title, 2);
            add(item.AltTitle, 4);
            return keys;
        }

        private static bool HasSeasonOverlap(MediaItem a, MediaItem b)
        {
            var sa = new HashSet<int>();
            foreach (var f in a.Files) if (f.Season.HasValue) sa.Add(f.Season.Value);
            foreach (var f in b.Files) if (f.Season.HasValue && sa.Contains(f.Season.Value)) return true;
            return false;
        }

        private static void MergeIntoTarget(MediaItem target, MediaItem src)
        {
            var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in target.Files)
                seenFiles.Add((string.IsNullOrEmpty(f.Provider) ? "quark" : f.Provider) + ":" + f.Fid);
            foreach (var f in src.Files)
            {
                string fk = (string.IsNullOrEmpty(f.Provider) ? "quark" : f.Provider) + ":" + f.Fid;
                if (seenFiles.Add(fk)) target.Files.Add(f);
            }

            if (!target.ManualLocked && src.Meta != null && (target.Meta == null ||
                (src.Meta.Source == "douban" && target.Meta.Source != "douban") ||
                (src.Meta.DetailLoaded && !target.Meta.DetailLoaded) ||
                src.ManualLocked))
            {
                target.Meta = src.Meta;
                if (!string.IsNullOrEmpty(src.Cover)) target.Cover = src.Cover;
                if (!string.IsNullOrEmpty(src.CoverRemote)) target.CoverRemote = src.CoverRemote;
            }
            else if (!target.ManualLocked && src.ManualLocked && !string.IsNullOrEmpty(src.Cover))
            {
                target.Cover = src.Cover;
                if (!string.IsNullOrEmpty(src.CoverRemote)) target.CoverRemote = src.CoverRemote;
            }
            if (string.IsNullOrEmpty(target.AltTitle) && !string.IsNullOrEmpty(src.AltTitle))
                target.AltTitle = src.AltTitle;

            if (target.Kind == "tv")
            {
                target.Files = MediaParser.DeduplicateTvEpisodes(target.Files);
                target.Files.Sort(delegate(MediaFile a, MediaFile b)
                {
                    int sa = a.Season ?? 1, sb = b.Season ?? 1;
                    if (sa != sb) return sa.CompareTo(sb);
                    int ea = a.Episode ?? 0, eb = b.Episode ?? 0;
                    if (ea != eb) return ea.CompareTo(eb);
                    int sc = MediaParser.ScoreTvEditionFile(b).CompareTo(MediaParser.ScoreTvEditionFile(a));
                    if (sc != 0) return sc;
                    return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                });

                var seasons = new HashSet<int>();
                foreach (var f in target.Files) if (f.Season.HasValue) seasons.Add(f.Season.Value);
                if (seasons.Count >= 2)
                {
                    string baseTitle = (!target.ManualLocked && target.Meta != null && !string.IsNullOrWhiteSpace(target.Meta.Title))
                        ? target.Meta.Title
                        : target.Title;
                    string stripped = MetadataService.StripSeasonSuffix(baseTitle);
                    if (!string.IsNullOrWhiteSpace(stripped)) target.Title = stripped;
                    string strippedRaw = MetadataService.StripSeasonSuffix(target.RawTitle);
                    if (!string.IsNullOrWhiteSpace(strippedRaw))
                    {
                        target.RawTitle = strippedRaw;
                        target.Key = "tv:" + MediaParser.NormalizeKey(strippedRaw) + ":";
                    }
                }
                else if (!target.ManualLocked && !MediaParser.HasCjk(target.Title) && MediaParser.HasCjk(src.Title))
                {
                    target.Title = src.Title;
                }
                if (src.Year.HasValue && (!target.Year.HasValue || src.Year.Value < target.Year.Value))
                    target.Year = src.Year;
            }
            else
            {
                target.Files.Sort(delegate(MediaFile a, MediaFile b)
                {
                    int sc = MediaParser.ScoreTvEditionFile(b).CompareTo(MediaParser.ScoreTvEditionFile(a));
                    if (sc != 0) return sc;
                    return b.Size.CompareTo(a.Size);
                });
                if (!target.ManualLocked && !MediaParser.HasCjk(target.Title) && MediaParser.HasCjk(src.Title))
                    target.Title = src.Title;
                if (!target.Year.HasValue && src.Year.HasValue)
                    target.Year = src.Year;
            }

            if (src.ManualLocked && !target.ManualLocked)
            {
                target.ManualLocked = true;
                if (!string.IsNullOrWhiteSpace(src.Title)) target.Title = src.Title;
            }

            if (target.Files.Count > 0)
            {
                target.DefaultFid = target.Files[0].Fid;
                target.Provider = string.IsNullOrEmpty(target.Files[0].Provider) ? "quark" : target.Files[0].Provider;
            }

            var seenSubs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in target.Subtitles)
                seenSubs.Add((string.IsNullOrEmpty(s.Provider) ? "quark" : s.Provider) + ":" + s.Fid);
            foreach (var s in src.Subtitles)
            {
                string sk = (string.IsNullOrEmpty(s.Provider) ? "quark" : s.Provider) + ":" + s.Fid;
                if (seenSubs.Add(sk)) target.Subtitles.Add(s);
            }
            if (string.IsNullOrEmpty(target.DefaultSubtitle) && target.Subtitles.Count > 0)
                target.DefaultSubtitle = target.Subtitles[0].Fid;
        }

        private void EmitThrottled(WalkStats stats, string message, int filesFound)
        {
            long now = JsonHelper.NowMs();
            long prev = Interlocked.Read(ref stats.LastEmitMs);
            if (now - prev < 110) return;
            if (Interlocked.CompareExchange(ref stats.LastEmitMs, now, prev) != prev) return;
            if (!string.IsNullOrEmpty(message)) State.Message = message;
            State.FilesFound = filesFound;
            Emit();
        }

        private async Task WalkDirAsync(
            string provider,
            string fid,
            string prefix,
            QuarkFileEntry knownMeta,
            bool forceFull,
            Dictionary<string, CachedDirEntry> oldDirCache,
            ConcurrentDictionary<string, CachedDirEntry> newDirCache,
            SemaphoreSlim quarkSem,
            SemaphoreSlim net115Sem,
            ConcurrentDictionary<string, byte> visited,
            List<QuarkFileEntry> videos,
            List<QuarkFileEntry> subs,
            object listLock,
            WalkStats stats,
            CancellationToken ct)
        {
            string dirKey = provider + ":" + fid;
            if (!visited.TryAdd(dirKey, 0)) return;
            ct.ThrowIfCancellationRequested();

            // Exact incremental cache hit for unchanged leaf directories (0 subfolders + identical UpdatedAt & IncludeItems)
            if (!forceFull && provider != "115" && knownMeta != null && oldDirCache != null)
            {
                CachedDirEntry cached;
                if (oldDirCache.TryGetValue(dirKey, out cached) && cached != null)
                {
                    bool isExactLeaf = knownMeta.HasSubDirs.HasValue && !knownMeta.HasSubDirs.Value && !cached.HasSubDirs;
                    bool sameTime = knownMeta.UpdatedAt > 0 && cached.UpdatedAt == knownMeta.UpdatedAt;
                    bool sameCount = (knownMeta.IncludeItems >= 0 && cached.IncludeItems == knownMeta.IncludeItems)
                        || (knownMeta.IncludeItems <= 0 && cached.IncludeItems <= 0 && cached.Entries.Count == 0);
                    if (isExactLeaf && sameTime && sameCount)
                    {
                        Interlocked.Increment(ref stats.CacheHits);
                        newDirCache[dirKey] = cached;
                        int vCount = 0;
                        lock (listLock)
                        {
                            foreach (var ce in cached.Entries)
                            {
                                var clone = new QuarkFileEntry
                                {
                                    Provider = provider,
                                    Fid = ce.Fid,
                                    PickCode = ce.PickCode,
                                    ContentHash = ce.ContentHash,
                                    Name = ce.Name,
                                    Size = ce.Size,
                                    IsDir = ce.IsDir,
                                    Category = ce.Category,
                                    UpdatedAt = ce.UpdatedAt,
                                    IncludeItems = ce.IncludeItems,
                                    HasSubDirs = ce.HasSubDirs,
                                    Path = prefix + "/" + ce.Name
                                };
                                if (!clone.IsDir)
                                {
                                    if (MediaParser.IsVideo(clone.Name)) videos.Add(clone);
                                    else if (MediaParser.IsSubtitle(clone.Name)) subs.Add(clone);
                                }
                            }
                            vCount = videos.Count;
                        }
                        EmitThrottled(stats, "极速增量扫描中（已跳过 " + stats.CacheHits + " 个未变动目录）…", vCount);
                        return;
                    }
                }
            }

            List<QuarkFileEntry> entries;
            var sem = provider == "115" ? net115Sem : quarkSem;
            await sem.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ct.ThrowIfCancellationRequested();
                Interlocked.Increment(ref stats.ApiCalls);
                entries = provider == "115"
                    ? await _net115.ListDirAsync(fid, ct).ConfigureAwait(false)
                    : await _quark.ListDirAsync(fid, ct).ConfigureAwait(false);
            }
            catch (QuarkAuthException)
            {
                throw;
            }
            catch (Netdisk115AuthException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                if (ct.IsCancellationRequested) throw;
                Interlocked.Increment(ref stats.FailedDirs);
                _store.Log("WalkDir timeout [" + provider + "] " + prefix);
                return;
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref stats.FailedDirs);
                _store.Log("WalkDir error [" + provider + "] " + prefix + ": " + ex.Message);
                return;
            }
            finally
            {
                sem.Release();
            }

            var childTasks = new List<Task>();
            var cacheChildren = new List<QuarkFileEntry>();
            bool hasChildDir = false;

            foreach (var e in entries)
            {
                ct.ThrowIfCancellationRequested();
                e.Provider = provider;
                e.Path = prefix + "/" + e.Name;
                if (e.IsDir)
                {
                    hasChildDir = true;
                    if (SkippedDirNames.Contains((e.Name ?? "").Trim()))
                    {
                        Interlocked.Increment(ref stats.PrunedDirs);
                        continue;
                    }
                    cacheChildren.Add(e);
                    int vNow;
                    lock (listLock) vNow = videos.Count;
                    EmitThrottled(stats, "正在并发扫描 (" + (provider == "115" ? "115" : "夸克") + ")：" + e.Name, vNow);

                    var childEntry = e;
                    childTasks.Add(WalkDirAsync(
                        provider, childEntry.Fid, childEntry.Path, childEntry,
                        forceFull, oldDirCache, newDirCache, quarkSem, net115Sem,
                        visited, videos, subs, listLock, stats, ct));
                }
                else if (MediaParser.IsVideo(e.Name))
                {
                    cacheChildren.Add(e);
                    int vNow;
                    lock (listLock)
                    {
                        videos.Add(e);
                        vNow = videos.Count;
                    }
                    EmitThrottled(stats, null, vNow);
                }
                else if (MediaParser.IsSubtitle(e.Name))
                {
                    cacheChildren.Add(e);
                    lock (listLock) subs.Add(e);
                }
            }

            if (provider != "115" && knownMeta != null)
            {
                newDirCache[dirKey] = new CachedDirEntry
                {
                    Provider = provider,
                    Fid = fid,
                    UpdatedAt = knownMeta.UpdatedAt,
                    IncludeItems = knownMeta.IncludeItems,
                    HasSubDirs = hasChildDir || (knownMeta.HasSubDirs.HasValue && knownMeta.HasSubDirs.Value),
                    CachedAt = JsonHelper.NowMs(),
                    Entries = cacheChildren
                };
            }

            if (childTasks.Count > 0)
            {
                await Task.WhenAll(childTasks.ToArray()).ConfigureAwait(false);
            }
        }

        public async Task<Tuple<int, int>> EnrichMissingAsync(CancellationToken ct = default(CancellationToken))
        {
            CancellationTokenSource localCts;
            lock (_ctsLock)
            {
                if (State.Running) return Tuple.Create(0, 0);
                State = new ScanProgressState { Running = true, Phase = "matching", Message = "正在检查缺失的影片信息与海报…" };
                localCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                _cts = localCts;
            }
            _meta.ClearAllFailedCooldowns();
            var snapshot = _store.GetLibrarySnapshot();
            var missing = snapshot.FindAll(delegate(MediaItem x)
            {
                bool needOverseasPoster = MetadataService.NeedsOverseasEnglishPoster(x) && !_meta.HasOverseasPosterFailed(x);
                if (x.ManualLocked) return needOverseasPoster;
                return x.Meta == null
                    || !MetadataService.IsMetaConsistentWithLocal(x, x.Meta)
                    || string.IsNullOrEmpty(_store.ResolveCoverLocalPath(x))
                    || (x.Meta.Source == "imdb" && string.IsNullOrWhiteSpace(x.Meta.Intro))
                    || needOverseasPoster;
            });
            if (missing.Count == 0)
            {
                lock (_ctsLock)
                {
                    State.Running = false;
                    State.Phase = "idle";
                    if (_cts == localCts) _cts = null;
                }
                localCts.Dispose();
                return Tuple.Create(0, 0);
            }

            var effCt = localCts.Token;

            State = new ScanProgressState
            {
                Running = true,
                Phase = "metadata",
                MetadataTotal = missing.Count,
                MetadataDone = 0,
                Message = "正在智能校验与补全海报…"
            };
            Emit();

            int matched = 0;
            bool cancelled = false;
            try
            {
                for (int i = 0; i < missing.Count; i++)
                {
                    effCt.ThrowIfCancellationRequested();
                    var it = missing[i];
                    if (!it.ManualLocked && it.Meta != null && !MetadataService.IsMetaConsistentWithLocal(it, it.Meta))
                    {
                        it.Title = !string.IsNullOrWhiteSpace(it.RawTitle) ? it.RawTitle : it.Title;
                        it.Meta = null;
                        it.Cover = "";
                        it.CoverRemote = "";
                    }
                    State.Message = "正在匹配海报 (" + (i + 1) + "/" + missing.Count + ")：" + it.Title;
                    Emit();
                    try
                    {
                        bool ok;
                        bool canEnrichInPlace = it.Meta != null && !string.IsNullOrEmpty(it.Meta.DoubanId) && (
                            it.ManualLocked
                            || (it.Meta.Source == "imdb" && it.Meta.DoubanId.StartsWith("tt", StringComparison.OrdinalIgnoreCase))
                            || (MetadataService.NeedsOverseasEnglishPoster(it) && !_meta.HasOverseasPosterFailed(it))
                        );
                        if (canEnrichInPlace)
                        {
                            ok = await _meta.EnrichExistingMetaAsync(it, effCt).ConfigureAwait(false);
                        }
                        else
                        {
                            ok = await _meta.MatchAndApplyAsync(it, effCt).ConfigureAwait(false);
                        }
                        if (ok)
                        {
                            matched++;
                            _store.SaveLibrary();
                            var lu = LibraryUpdated;
                            if (lu != null) lu();
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        if (effCt.IsCancellationRequested) throw;
                    }
                    catch { }
                    State.MetadataDone = i + 1;
                    Emit();
                }
                var curSnap = _store.GetLibrarySnapshot();
                var deduped = MergeDuplicateItemsByMeta(curSnap);
                if (deduped.Count != curSnap.Count)
                {
                    _store.ReplaceLibrary(deduped);
                    _store.SaveLibrary();
                    var lu2 = LibraryUpdated;
                    if (lu2 != null) lu2();
                }
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            finally
            {
                lock (_ctsLock)
                {
                    if (_cts == localCts) _cts = null;
                }
                try { localCts.Dispose(); } catch { }
                State.Running = false;
                State.Phase = cancelled ? "cancelled" : "done";
                State.Message = cancelled
                    ? "已取消补全"
                    : (matched > 0 ? ("已匹配 " + matched + " 张影视海报") : "海报检查完成");
                Emit();
            }
            return Tuple.Create(matched, missing.Count);
        }
    }
}
