using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Rialto
{
    public static class ImageCache
    {
        private const int MAX_CACHE = 240;
        private static readonly Dictionary<string, BitmapImage> Cache = new Dictionary<string, BitmapImage>(StringComparer.OrdinalIgnoreCase);
        private static readonly LinkedList<string> Lru = new LinkedList<string>();
        private static readonly Dictionary<string, LinkedListNode<string>> LruNodes = new Dictionary<string, LinkedListNode<string>>(StringComparer.OrdinalIgnoreCase);
        private static readonly object LockObj = new object();
        private static long _reqSeq;

        private static readonly DependencyProperty RequestTokenProperty = DependencyProperty.RegisterAttached(
            "RequestToken", typeof(long), typeof(ImageCache), new PropertyMetadata(0L));

        private static long StampRequestToken(Image target)
        {
            long tok = Interlocked.Increment(ref _reqSeq);
            target.SetValue(RequestTokenProperty, tok);
            return tok;
        }

        private static long GetRequestToken(Image target)
        {
            return (long)target.GetValue(RequestTokenProperty);
        }

        public static void Invalidate(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            string prefix = path + "@";
            lock (LockObj)
            {
                var toRemove = new List<string>();
                foreach (var k in Cache.Keys)
                {
                    if (k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        toRemove.Add(k);
                }
                foreach (var k in toRemove)
                {
                    Cache.Remove(k);
                    LinkedListNode<string> node;
                    if (LruNodes.TryGetValue(k, out node))
                    {
                        Lru.Remove(node);
                        LruNodes.Remove(k);
                    }
                }
            }
        }

        private static BitmapImage CachedImage(string key)
        {
            lock (LockObj)
            {
                BitmapImage cached;
                if (Cache.TryGetValue(key, out cached))
                {
                    LinkedListNode<string> node;
                    if (LruNodes.TryGetValue(key, out node))
                    {
                        Lru.Remove(node);
                        Lru.AddLast(node);
                    }
                    return cached;
                }
            }
            return null;
        }

        internal static BitmapImage Peek(string path,int width)
        {
            return string.IsNullOrEmpty(path)?null:CachedImage(path+"@"+width);
        }

        public static BitmapImage LoadLocal(string path, int decodeWidth = 360)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            string key = path + "@" + decodeWidth;
            var hit=CachedImage(key);
            if(hit!=null)return hit;
            try
            {
                var bi = new BitmapImage();
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                    if (decodeWidth > 0) bi.DecodePixelWidth = decodeWidth;
                    // Negative width limits large transparent titles without enlarging smaller originals.
                    if (decodeWidth < 0) {
                        var frame=BitmapFrame.Create(fs,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
                        int width=frame.PixelWidth, height=frame.PixelHeight;
                        fs.Position=0;
                        int bound=Math.Min(-decodeWidth,(int)(720.0*width/Math.Max(1,height)));
                        if(width>bound && bound>0)bi.DecodePixelWidth=bound;
                    }
                    bi.StreamSource = fs;
                    bi.EndInit();
                }
                bi.Freeze();
                lock (LockObj)
                {
                    LinkedListNode<string> existing;
                    if (LruNodes.TryGetValue(key, out existing))
                    {
                        Lru.Remove(existing);
                        LruNodes.Remove(key);
                    }
                    Cache[key] = bi;
                    LruNodes[key] = Lru.AddLast(key);
                    // Keep at most three full-resolution carousel frames in the shared cache.
                    if(decodeWidth==3840){
                        int count=0;
                        for(var n=Lru.Last;n!=null;){
                            var prev=n.Previous;
                            if(n.Value.EndsWith("@3840",StringComparison.Ordinal)&&++count>3){
                                Cache.Remove(n.Value);LruNodes.Remove(n.Value);Lru.Remove(n);
                            }
                            n=prev;
                        }
                    }
                    while (Cache.Count > MAX_CACHE && Lru.First != null)
                    {
                        string evict = Lru.First.Value;
                        Lru.RemoveFirst();
                        LruNodes.Remove(evict);
                        Cache.Remove(evict);
                    }
                }
                return bi;
            }
            catch
            {
                return null;
            }
        }

        static readonly SemaphoreSlim ShelfSlots=new SemaphoreSlim(4);
        internal static void LoadShelfCover(Image target, MediaItem item, AppStore store, MetadataService meta, int width)
        {
            string path=store.ResolveCoverLocalPath(item);
            if(string.IsNullOrEmpty(path)){
                LoadCoverInto(target,item,store,meta,width);
                return;
            }
            var cached=CachedImage(path+"@"+width);
            if(cached!=null){StampRequestToken(target);target.Source=cached;return;}
            long token=StampRequestToken(target);
            int started=0;
            DependencyPropertyChangedEventHandler load=null;
            load=delegate{
                if(!target.IsVisible || Interlocked.CompareExchange(ref started,1,0)!=0)return;
                target.IsVisibleChanged-=load;
                var _ = Task.Run(async delegate{
                    await ShelfSlots.WaitAsync().ConfigureAwait(false);
                    BitmapImage source=null;
                    try{ source=LoadLocal(path,width); }
                    finally{ ShelfSlots.Release(); }
                    target.Dispatcher.BeginInvoke(new Action(delegate{
                        if(GetRequestToken(target)!=token)return;
                        if(source!=null){
                            target.Source=source;
                            if(Liquid.Motion && target.IsVisible)
                                target.BeginAnimation(UIElement.OpacityProperty,Liquid.Between(.65,1,115));
                        }
                        else LoadRemoteCover(target,item,meta,width,token);
                    }));
                });
            };
            if(target.IsVisible) load(target,new DependencyPropertyChangedEventArgs());
            else target.IsVisibleChanged+=load;
        }

        public static void LoadCoverInto(Image target, MediaItem item, AppStore store, MetadataService meta, int decodeWidth = 360)
        {
            if (target == null || item == null) return;
            long reqToken = StampRequestToken(target);
            string local = store.ResolveCoverLocalPath(item);
            if (!string.IsNullOrEmpty(local))
            {
                var img = LoadLocal(local, decodeWidth);
                if (img != null)
                {
                    target.Source = img;
                    return;
                }
            }
            LoadRemoteCover(target,item,meta,decodeWidth,reqToken);
        }

        private static void LoadRemoteCover(Image target, MediaItem item, MetadataService meta, int decodeWidth, long reqToken)
        {
            string remote = item.CoverRemote;
            if (string.IsNullOrEmpty(remote) && item.Meta != null) remote = item.Meta.CoverRemote;
            if (string.IsNullOrEmpty(remote)) return;

            string id = item.Meta != null && !string.IsNullOrEmpty(item.Meta.DoubanId) ? item.Meta.DoubanId : item.Id;
            Task.Run(async delegate
            {
                string saved = await meta.DownloadCoverAsync(id, remote).ConfigureAwait(false);
                if (string.IsNullOrEmpty(saved)) return;
                var bmp = LoadLocal(saved, decodeWidth);
                if (bmp == null) return;
                var _op = target.Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (GetRequestToken(target) == reqToken)
                        target.Source = bmp;
                }));
            });
        }

        /// <summary>
        /// Loads a real 16:9 movie still/backdrop into target. Immediately displays local 16:9 cache if present,
        /// or gracefully falls back to the local poster while fetching the 16:9 still asynchronously.
        /// Invokes onBackdropState(true) when a real 16:9 still is shown, false while showing poster fallback.
        /// </summary>
        public static void LoadBackdropInto(
            Image target,
            MediaItem item,
            AppStore store,
            MetadataService meta,
            int decodeWidth = 1280,
            Action<bool> onBackdropState = null)
        {
            if (target == null || item == null) return;
            long reqToken = StampRequestToken(target);

            string localBd = store.ResolveBackdropLocalPath(item);
            if (!string.IsNullOrEmpty(localBd))
            {
                var bdImg = LoadLocal(localBd, decodeWidth);
                if (bdImg != null)
                {
                    target.Source = bdImg;
                    if (onBackdropState != null) onBackdropState(true);
                    return;
                }
            }

            // Show existing local cover as temporary fallback so UI is never blank
            string localCov = store.ResolveCoverLocalPath(item);
            if (!string.IsNullOrEmpty(localCov))
            {
                var covImg = LoadLocal(localCov, Math.Min(decodeWidth, 640));
                if (covImg != null) target.Source = covImg;
            }
            if (onBackdropState != null) onBackdropState(false);

            Task.Run(async delegate
            {
                string saved = await meta.FetchBackdropAsync(item).ConfigureAwait(false);
                if (string.IsNullOrEmpty(saved)) return;
                var bmp = LoadLocal(saved, decodeWidth);
                if (bmp == null) return;
                var _op = target.Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (GetRequestToken(target) == reqToken)
                    {
                        target.Source = bmp;
                        if (onBackdropState != null) onBackdropState(true);
                    }
                }));
            });
        }

        public static void LoadRemoteUrlInto(Image target, string url, AppStore store, MetadataService meta, int decodeWidth = 180)
        {
            if (target == null || string.IsNullOrEmpty(url)) return;
            long reqToken = StampRequestToken(target);
            string key = AppStore.Sha1Short(url, 16);
            string local = Path.Combine(store.CoverDir, key + ".jpg");
            if (File.Exists(local))
            {
                var cached = LoadLocal(local, decodeWidth);
                if (cached != null) { target.Source = cached; return; }
            }
            Task.Run(async delegate
            {
                string saved = await meta.DownloadCoverAsync(key, url).ConfigureAwait(false);
                if (string.IsNullOrEmpty(saved)) return;
                var bmp = LoadLocal(saved, decodeWidth);
                if (bmp == null) return;
                var _op = target.Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (GetRequestToken(target) == reqToken)
                        target.Source = bmp;
                }));
            });
        }

        public static Brush FallbackPosterBrush(string title)
        {
            Color[][] pairs = new Color[][]
            {
                new[] { Color.FromRgb(42, 20, 22), Color.FromRgb(18, 18, 18) },
                new[] { Color.FromRgb(34, 34, 38), Color.FromRgb(16, 16, 16) },
                new[] { Color.FromRgb(48, 24, 20), Color.FromRgb(18, 16, 16) },
                new[] { Color.FromRgb(30, 36, 40), Color.FromRgb(16, 18, 18) },
                new[] { Color.FromRgb(44, 28, 32), Color.FromRgb(18, 16, 18) },
                new[] { Color.FromRgb(36, 30, 26), Color.FromRgb(18, 18, 18) }
            };
            int h = 0;
            foreach (char ch in (title ?? "")) h = (h * 31 + ch) % 9973;
            var p = pairs[Math.Abs(h) % pairs.Length];
            var b = new LinearGradientBrush(p[0], p[1], 135);
            b.Freeze();
            return b;
        }
    }
}
