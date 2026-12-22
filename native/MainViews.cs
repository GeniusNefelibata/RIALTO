using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Rialto
{
    public class ResumeSummary
    {
        public string Fid = "";
        public double Time;
        public double Duration;
        public long At;
        public double Pct;
        public string EpLabel = "";
        public int Mins;
        public int RemainMins;
        public bool UpNext;
    }

    public static partial class MainViews
    {
        static ScrollViewer FindPageScroll(DependencyObject x){while(x!=null&&!(x is ScrollViewer))x=VisualTreeHelper.GetParent(x);return x as ScrollViewer;}
        public static ResumeSummary GetResume(MediaItem item, AppStore store)
        {
            if (item == null || store == null || item.Files == null || item.Files.Count == 0) return null;
            ItemProgress ip;
            string fid;
            FileProgress fp;
            lock(store.SyncLock){
                if (!store.Progress.TryGetValue(item.Id, out ip) || ip == null) return null;
                fid=ip.LastFid;
                if(!ip.Files.TryGetValue(fid??"",out fp) || !item.Files.Any(file=>file.Fid==fid)){
                    var best=ip.Files.Where(kv=>item.Files.Any(file=>file.Fid==kv.Key)).OrderByDescending(kv=>kv.Value.At).FirstOrDefault();
                    fp=best.Value;fid=best.Key;
                }
                if(fp==null)return null;
                if(fp.Done){
                    if(item.Kind!="tv")return null;
                    var next=NextUnfinished(item,ip,fid);
                    if(next==null)return null;
                    if(!ip.Files.ContainsKey(next.Fid) || !ip.Files[next.Fid].Resumable)
                        next=SourceChoice.Resolve(item,store,next);
                    fid=next.Fid;
                    if(!ip.Files.TryGetValue(fid,out fp) || !fp.Resumable)
                        return new ResumeSummary{Fid=fid,At=ip.LastAt,UpNext=true,EpLabel=EpisodeLabel(item,next)};
                }else if(!fp.Resumable){
                    if(item.Kind=="tv" && item.Files.Any(x=>x.Fid==fid && x.Episode.HasValue) && ip.Files.Values.Any(p=>p.Done))
                        return new ResumeSummary{Fid=fid,At=ip.LastAt,UpNext=true,EpLabel=EpisodeLabel(item,item.Files.First(x=>x.Fid==fid))};
                    var best=ip.Files.Where(kv=>kv.Value.Resumable && item.Files.Any(file=>file.Fid==kv.Key)).OrderByDescending(kv=>kv.Value.At).FirstOrDefault();
                    fp=best.Value;fid=best.Key;
                    if(fp==null)return null;
                }
            }
            var f = item.Files.Find(delegate(MediaFile x) { return x.Fid == fid; });
            return new ResumeSummary
            {
                Fid = fid,
                Time = fp.Time,
                Duration = fp.Duration,
                At = Math.Max(ip.LastAt,fp.At),
                Pct = fp.Duration > 0 ? Math.Min(99, (fp.Time / fp.Duration) * 100.0) : 0,
                EpLabel = (item.Kind == "tv" && f != null && f.Episode.HasValue) ? EpisodeLabel(item,f) : "",
                Mins = Math.Max(1, (int)Math.Floor(fp.Time / 60.0)),
                RemainMins = fp.Duration > fp.Time ? Math.Max(1, (int)Math.Ceiling((fp.Duration - fp.Time) / 60.0)) : 0
            };
        }

        private static string CleanIntro(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string[] lines = raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var cleaned = new List<string>();
            foreach (var line in lines)
            {
                string t = line.Trim(' ', '\t', '\u3000', '\u00A0');
                if (t.Length > 0) cleaned.Add(t);
            }
            return string.Join("\n", cleaned.ToArray());
        }

        /* =================================================================
           PosterCard — Clean 2:3 Cinema Cinema Poster
           ================================================================= */
        public static FrameworkElement CreatePosterCard(
            MediaItem item,
            AppStore store,
            MetadataService meta,
            Action<MediaItem> onOpen,
            Action<MediaItem, string> onPlay,
            double width = 176, bool deferCover = false)
        {
            double height = Math.Round(width * 1.5);
            var resume = PrimaryResume(item, store);

            var root = new StackPanel
            {
                Width = width,
                Margin = new Thickness(0, 0, 14, 22),
                Cursor = Cursors.Hand
            };

            var artBorder = new Border
            {
                Width = width,
                Height = height,
                CornerRadius = new CornerRadius(15),
                Background = ImageCache.FallbackPosterBrush(item.DisplayTitle),
                BorderBrush = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                ClipToBounds = true
            };

            var artGrid = new Grid
            {
                Clip = new RectangleGeometry(new Rect(0, 0, width-2, height-2), 14, 14)
            };

            // Fallback title text behind image
            var fbStack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(14)
            };
            fbStack.Children.Add(new TextBlock
            {
                Text = item.DisplayTitle.Length > 0 ? System.Globalization.StringInfo.GetNextTextElement(item.DisplayTitle, 0) : "?",
                FontSize = 42,
                FontWeight = FontWeights.ExtraBold,
                Foreground = new SolidColorBrush(Color.FromArgb(44, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            fbStack.Children.Add(new TextBlock
            {
                Text = item.DisplayTitle,
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                Foreground = CinemaTheme.TextBrush,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 56,
                Margin = new Thickness(0, 6, 0, 0)
            });
            artGrid.Children.Add(fbStack);

            var imgScale = new ScaleTransform(1.0, 1.0);
            var img = new Image
            {
                Stretch = Stretch.UniformToFill,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = imgScale
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            if(deferCover) ImageCache.LoadShelfCover(img,item,store,meta,340);
            else ImageCache.LoadCoverInto(img, item, store, meta, 340);
            artGrid.Children.Add(img);

            // Champagne progress bar if partially watched
            if (resume != null)
            {
                var pb = new Grid { VerticalAlignment = VerticalAlignment.Bottom, Height = 3.5, Background = new SolidColorBrush(Color.FromArgb(75, 255, 255, 255)) };
                pb.Children.Add(new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Width = width * (resume.Pct / 100.0),
                    Background = CinemaTheme.AccentBrush
                });
                artGrid.Children.Add(pb);
            }

            var cardShadow = new DropShadowEffect { Color = Colors.Black, BlurRadius = 10, ShadowDepth = 3, Opacity = 0.45 };
            var shadowLayer = new Border
            {
                Width = width,
                Height = height,
                CornerRadius = artBorder.CornerRadius,
                Background = CinemaTheme.SurfaceBrush,
                IsHitTestVisible = false,
                Effect = cardShadow
            };
            artBorder.Child = artGrid;
            var cardFrame = new Grid { Width = width, Height = height };
            cardFrame.Children.Add(shadowLayer);
            cardFrame.Children.Add(artBorder);
            root.Children.Add(cardFrame);
            cardFrame.Tag=item.Id;
            root.Uid="poster:"+item.Id;root.Focusable=true;
            root.KeyDown+=delegate(object sender,KeyEventArgs e){
                if(e.OriginalSource==root && e.Key==Key.Enter && onOpen!=null){e.Handled=true;onOpen(item);}
            };
            root.PreviewMouseLeftButtonDown+=delegate{
                var w=Window.GetWindow(root) as MainWindow;
                if(w!=null&&onPlay!=null)w.RememberCard(cardFrame,item.Id);
            };

            // Title & metadata subtitle
            var titleTb = new TextBlock
            {
                Text = item.DisplayTitle,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(230, 230, 230)),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(1, 8, 1, 0),
                ToolTip = item.DisplayTitle
            };
            root.Children.Add(titleTb);

            string subLine = (item.Year.HasValue ? item.Year.Value.ToString() : "—") + " · " +
                (item.Kind == "tv" ? (item.EpisodeTotal > 0 ? ("全 " + item.EpisodeTotal + " 集") : "剧集") : "电影");
            if (item.HasMultipleProviders) subLine += " · 双源";
            root.Children.Add(new TextBlock
            {
                Text = subLine,
                FontSize = 12,
                Foreground = CinemaTheme.Muted2Brush,
                Margin = new Thickness(1, 2, 1, 0)
            });

            WirePoster(root,cardFrame,artBorder,artGrid,imgScale,titleTb,item,store,resume,onPlay);
            root.MouseLeftButtonUp += delegate
            {
                if (onOpen != null) onOpen(item);
            };

            return root;
        }

        /* =================================================================
           ContinueCard — 16:9 Real Cinema Still + Champagne Progress Bar
           ================================================================= */
        private static FrameworkElement CreateContinueCard(
            MediaItem item,
            ResumeSummary resume,
            AppStore store,
            MetadataService meta,
            Action<MediaItem> onOpen,
            Action<MediaItem, string> onPlay)
        {
            const double w = 296;
            const double h = 166;

            var card = new Border
            {
                Width = w,
                Height = h,
                CornerRadius = new CornerRadius(16),
                Background = ImageCache.FallbackPosterBrush(item.DisplayTitle),
                BorderBrush = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 14, 0),
                Cursor = Cursors.Hand,
                ClipToBounds = true
            };

            var g = new Grid { Clip = new RectangleGeometry(new Rect(0, 0, w-2, h-2), 15, 15) };

            var cImgScale = new ScaleTransform(1.0, 1.0);
            var img = new Image
            {
                Stretch = Stretch.UniformToFill,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = cImgScale
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            ImageCache.LoadBackdropInto(img, item, store, meta, 540, delegate(bool isReal16x9)
            {
                img.VerticalAlignment = isReal16x9 ? VerticalAlignment.Center : VerticalAlignment.Top;
            });
            g.Children.Add(img);

            g.Children.Add(new Border
            {
                Background = new LinearGradientBrush(
                    new GradientStopCollection
                    {
                        new GradientStop(Color.FromArgb(20, 0, 0, 0), 0),
                        new GradientStop(Color.FromArgb(75, 0, 0, 0), 0.48),
                        new GradientStop(Color.FromArgb(236, 12, 12, 12), 1)
                    }, 90)
            });

            var playScale = new ScaleTransform(1.0, 1.0);
            var playCircle = new Border
            {
                Width = 46,
                Height = 46,
                CornerRadius = new CornerRadius(23),
                Background = Liquid.Glass, BorderBrush = Liquid.Rim, BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 22),
                Padding = new Thickness(2, 0, 0, 0),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = playScale,
                Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 14, ShadowDepth = 2, Opacity = 0.6 },
                Child = CinemaTheme.MakeIcon("play", 18, CinemaTheme.TextBrush)
            };
            g.Children.Add(playCircle);

            var infoBtn = CinemaTheme.CreateIconButton("info", 30, 15);
            infoBtn.HorizontalAlignment = HorizontalAlignment.Right;
            infoBtn.VerticalAlignment = VerticalAlignment.Top;
            infoBtn.Margin = new Thickness(0, 8, 8, 0);
            infoBtn.Background = new SolidColorBrush(Color.FromArgb(175, 16, 16, 16));
            infoBtn.Opacity = 0;
            infoBtn.ToolTip = "影片详情";
            infoBtn.Click += delegate(object s, RoutedEventArgs e)
            {
                e.Handled = true;
                if (onOpen != null) onOpen(item);
            };
            g.Children.Add(infoBtn);

            var metaStack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(13, 0, 13, 12)
            };
            metaStack.Children.Add(new TextBlock
            {
                Text = item.DisplayTitle,
                FontSize = 14.5,
                FontWeight = FontWeights.Bold,
                Foreground = CinemaTheme.TextBrush,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            string sub = resume.UpNext ? "接着看  ·  "+resume.EpLabel : (resume.EpLabel.Length > 0 ? resume.EpLabel + " · " : "") +
                (resume.Duration>0?Math.Max(1,(int)resume.Pct)+"%  ·  ":"") +
                (resume.RemainMins > 0 ? ("剩余 " + resume.RemainMins + " 分钟") : ("已看 " + resume.Mins + " 分钟"));
            metaStack.Children.Add(new TextBlock
            {
                Text = sub,
                FontSize = 12,
                Foreground = CinemaTheme.MutedBrush,
                Margin = new Thickness(0, 2, 0, 0)
            });
            g.Children.Add(metaStack);

            // Signature Champagne progress bar across bottom edge
            var pb = new Grid { VerticalAlignment = VerticalAlignment.Bottom, Height = 3.5, Background = new SolidColorBrush(Color.FromArgb(80, 255, 255, 255)) };
            pb.Children.Add(new Border { HorizontalAlignment = HorizontalAlignment.Left, Width = w * (resume.Pct / 100.0), Background = CinemaTheme.AccentBrush });
            g.Children.Add(pb);

            var cLift = new TranslateTransform(0, 0);
            var cShadow = new DropShadowEffect { Color = Colors.Black, BlurRadius = 10, ShadowDepth = 4, Opacity = 0.45 };
            var cShadowLayer = new Border
            {
                Width = w,
                Height = h,
                CornerRadius = card.CornerRadius,
                Background = CinemaTheme.SurfaceBrush,
                IsHitTestVisible = false,
                Effect = cShadow
            };
            card.Child = g;
            card.Margin = new Thickness(0);
            var cHost = new Grid { Uid="resume:"+item.Id, Width = w, Height = h, Margin = new Thickness(0, 0, 14, 0), Cursor = Cursors.Hand, RenderTransform = cLift };
            cHost.Children.Add(cShadowLayer);
            cHost.Children.Add(card);
            var cEase = new CubicEase { EasingMode = EasingMode.EaseOut };
            cHost.MouseEnter += delegate
            {
                Wordmarks.WarmPeople(store,item,cHost);
                var mw = Window.GetWindow(cHost) as MainWindow;
                if (mw != null) mw.ScheduleHoverPrewarm(item, resume.Fid);
                card.BorderBrush = new SolidColorBrush(Color.FromArgb(145, 255, 255, 255));
                playCircle.Background = Liquid.Light;
                playCircle.BorderBrush = CinemaTheme.AccentBrush;
                cLift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-4.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = cEase });
                cImgScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.06, TimeSpan.FromMilliseconds(260)) { EasingFunction = cEase });
                cImgScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.06, TimeSpan.FromMilliseconds(260)) { EasingFunction = cEase });
                playScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.10, TimeSpan.FromMilliseconds(180)) { EasingFunction = cEase });
                playScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.10, TimeSpan.FromMilliseconds(180)) { EasingFunction = cEase });
                infoBtn.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = cEase });
                cShadow.BeginAnimation(DropShadowEffect.BlurRadiusProperty, new DoubleAnimation(22.0, TimeSpan.FromMilliseconds(180)));
            };
            cHost.MouseLeave += delegate
            {
                var mw = Window.GetWindow(cHost) as MainWindow;
                if (mw != null) mw.CancelHoverPrewarm();
                card.BorderBrush = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255));
                playCircle.Background = new SolidColorBrush(Color.FromArgb(165, 16, 16, 16));
                playCircle.BorderBrush = new SolidColorBrush(Color.FromArgb(225, 255, 255, 255));
                cLift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(200)) { EasingFunction = cEase });
                cImgScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(240)) { EasingFunction = cEase });
                cImgScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(240)) { EasingFunction = cEase });
                playScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = cEase });
                playScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = cEase });
                infoBtn.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = cEase });
                cShadow.BeginAnimation(DropShadowEffect.BlurRadiusProperty, new DoubleAnimation(10.0, TimeSpan.FromMilliseconds(200)));
            };
            cHost.MouseLeftButtonUp += delegate { if (onPlay != null) onPlay(item, resume.Fid); };
            AddHistoryMenu(cHost,store,item,resume,infoBtn);
            return cHost;
        }

        private static FrameworkElement CreateHorizontalShelf(
            string title,
            string subtitle,
            List<FrameworkElement> cards,
            Action onMore = null)
        {
            if (cards == null || cards.Count == 0) return null;
            var section = new StackPanel { Margin = new Thickness(0, 0, 0, 24) };

            var head = new Grid { Margin = new Thickness(0, 0, 0, 1) };
            var left = new StackPanel();
            left.Children.Add(new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeights.Bold, Foreground = CinemaTheme.TextBrush });
            if (!string.IsNullOrEmpty(subtitle))
                left.Children.Add(new TextBlock { Text = subtitle, FontSize = 12, Foreground = CinemaTheme.Muted2Brush, Margin = new Thickness(0, 2, 0, 0) });
            head.Children.Add(left);

            var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            var sv = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Uid = "shelf:"+title, PanningMode = PanningMode.HorizontalOnly
            };
            var rowPanel = new StackPanel { Margin=new Thickness(5,12,5,6), Orientation = Orientation.Horizontal };
            foreach (var c in cards) rowPanel.Children.Add(c);
            sv.Content = rowPanel;

            // Smooth horizontal scroll helper for < / > buttons & Shift+Wheel
            double hTarget = 0;
            bool hAnimating = false; long prevFrame=0;
            EventHandler hTick = null;
            hTick = delegate
            {
                hTarget=Math.Min(hTarget,sv.ScrollableWidth);
                double cur = sv.HorizontalOffset;
                double diff = hTarget - cur;
                if (Math.Abs(diff) < 0.8)
                {
                    sv.ScrollToHorizontalOffset(hTarget);
                    hAnimating = false;
                    CompositionTarget.Rendering -= hTick;
                }
                else
                {
                    sv.ScrollToHorizontalOffset(cur + Liquid.ScrollFrame(diff,ref prevFrame));
                }
            };
            Action<double> smoothScrollH = delegate(double delta)
            {
                if (!hAnimating) { hTarget = sv.HorizontalOffset; prevFrame=0; }
                hTarget = Liquid.WheelTarget(sv.HorizontalOffset,hTarget,delta,sv.ScrollableWidth);
                if (!hAnimating)
                {
                    hAnimating = true;
                    CompositionTarget.Rendering += hTick;
                }
            };
            sv.Unloaded += delegate
            {
                if (hAnimating)
                {
                    hAnimating = false;
                    CompositionTarget.Rendering -= hTick;
                }
            };

            // CRITICAL FIX: Nested WPF ScrollViewer swallows vertical MouseWheel even when VerticalScrollBarVisibility=Disabled!
            // Shift+Wheel scrolls shelf horizontally; normal Wheel bubbles up to outer vertical page ScrollViewer.
            sv.PreviewMouseWheel += delegate(object sender, MouseWheelEventArgs e)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                {
                    e.Handled = true;
                    smoothScrollH(-e.Delta * 1.4);
                    return;
                }
                e.Handled = true;
                var parent = sv.Parent as UIElement;
                if (parent != null)
                {
                    var bubble = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
                    {
                        RoutedEvent = UIElement.MouseWheelEvent,
                        Source = sender
                    };
                    parent.RaiseEvent(bubble);
                }
            };

            var btnL = CinemaTheme.CreateIconButton("back", 32, 15, CinemaTheme.MutedBrush);
            var btnR = CinemaTheme.CreateIconButton("chevronRight", 32, 15, CinemaTheme.MutedBrush);
            btnL.Click += delegate { smoothScrollH(-560); };
            btnR.Click += delegate { smoothScrollH(560); };
            var arrows=new StackPanel{Orientation=Orientation.Horizontal};
            arrows.Children.Add(btnL);arrows.Children.Add(btnR);
            var pair=Liquid.Capsule(arrows);
            pair.Background=Liquid.Veil;pair.Visibility=Visibility.Collapsed;
            sv.ScrollChanged+=delegate{
                pair.Visibility=sv.ScrollableWidth>1?Visibility.Visible:Visibility.Collapsed;
                btnL.IsEnabled=sv.HorizontalOffset>1;btnR.IsEnabled=sv.ScrollableWidth-sv.HorizontalOffset>1;
            };
            right.Children.Add(pair);

            if (onMore != null)
            {
                var more = new Button
                {
                    Content = new TextBlock { Text = "全部 ›", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = CinemaTheme.MutedBrush },
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(10, 4, 4, 4),
                    Cursor = Cursors.Hand,
                    Template = CinemaTheme.RoundedButtonTemplate(6)
                };
                more.MouseEnter += delegate { ((TextBlock)more.Content).Foreground = CinemaTheme.Accent2Brush; };
                more.MouseLeave += delegate { ((TextBlock)more.Content).Foreground = CinemaTheme.MutedBrush; };
                more.Click += delegate { onMore(); };
                right.Children.Add(more);
            }
            head.Children.Add(right);
            section.Children.Add(head);
            section.Children.Add(sv);
            return section;
        }

        /* =================================================================
           HomeView
           ================================================================= */
        public static FrameworkElement BuildHomeView(
            AppStore store,
            MetadataService meta,
            bool scanning,
            Action<MediaItem> onOpen,
            Action<MediaItem, string> onPlay,
            Action<string> onNavigate,
            Action onPickFolder,
            Action onScanAll,
            Action onSync = null)
        {
            var items = store.GetLibrarySnapshot();
            if (items.Count == 0)
            {
                return BuildEmptyLibrary(scanning, onPickFolder, onScanAll);
            }

            var root = new BrowsePage { Margin = new Thickness(0, 0, 0, 48) };

            // Only verified UHD landscapes qualify for the carousel.
            var heroList=Panorama.SelectSlides(items,store);
            root.Hero=new Panorama(heroList,store,meta,onOpen,onPlay);
            root.Children.Add(root.Hero);

            var body = new StackPanel { MaxWidth = 1480, Margin = new Thickness(52, -16, 52, 0) };

            // 2. Continue watching (16:9 real stills + Champagne progress bar)
            var contPairs = new List<Tuple<MediaItem, ResumeSummary>>();
            foreach (var it in items)
            {
                var r = PrimaryResume(it, store);
                if (r != null && !store.IsHidden(it.Id)) contPairs.Add(Tuple.Create(it, r));
            }
            contPairs.Sort(delegate(Tuple<MediaItem, ResumeSummary> a, Tuple<MediaItem, ResumeSummary> b) { return b.Item2.At.CompareTo(a.Item2.At); });
            if (contPairs.Count > 0)
            {
                var cCards = new List<FrameworkElement>();
                foreach (var pair in contPairs.Take(10))
                    cCards.Add(CreateContinueCard(pair.Item1, pair.Item2, store, meta, onOpen, onPlay));
                body.Children.Add(CreateHorizontalShelf("继续观看", "", cCards));
            }

            var recent = items.OrderByDescending(delegate(MediaItem x) { return x.AddedAt; }).Take(14).ToList();
            var rCards = new List<FrameworkElement>();
            foreach (var it in recent) rCards.Add(CreatePosterCard(it, store, meta, onOpen, onPlay, 176, true));
            body.Children.Add(CreateHorizontalShelf("最近入库", "", rCards, delegate { onNavigate("library"); }));

            // 4. Top movies
            var movies = items.Where(delegate(MediaItem x) { return x.Kind == "movie"; })
                .OrderByDescending(delegate(MediaItem x) { return x.RatingValue; }).Take(14).ToList();
            if (movies.Count > 0)
            {
                var mCards = new List<FrameworkElement>();
                foreach (var it in movies) mCards.Add(CreatePosterCard(it, store, meta, onOpen, onPlay, 176, true));
                body.Children.Add(CreateHorizontalShelf("精选电影", "", mCards, delegate { onNavigate("movies"); }));
            }

            // 5. Top TV
            var tvs = items.Where(delegate(MediaItem x) { return x.Kind == "tv"; })
                .OrderByDescending(delegate(MediaItem x) { return x.RatingValue; }).Take(14).ToList();
            if (tvs.Count > 0)
            {
                var tCards = new List<FrameworkElement>();
                foreach (var it in tvs) tCards.Add(CreatePosterCard(it, store, meta, onOpen, onPlay, 176, true));
                body.Children.Add(CreateHorizontalShelf("精选剧集", "", tCards, delegate { onNavigate("tv"); }));
            }

            // Minimal footer
            var foot = new Border
            {
                BorderBrush = CinemaTheme.LineBrush,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(0, 20, 0, 0),
                Margin = new Thickness(0, 10, 0, 0)
            };
            var fg = new Grid();
            fg.Children.Add(new TextBlock
            {
                Text = "私人片库 · 已收录 " + items.Count + " 部作品",
                FontSize = 12.5,
                Foreground = CinemaTheme.Muted2Brush,
                VerticalAlignment = VerticalAlignment.Center
            });
            var syncBtn = CinemaTheme.CreateGlassButton(scanning ? "正在同步…" : "同步片库", "refresh", 34, 12.5);
            syncBtn.IsEnabled = !scanning;
            syncBtn.HorizontalAlignment = HorizontalAlignment.Right;
            syncBtn.Click += delegate { if (onSync != null) onSync(); else if (onScanAll != null) onScanAll(); };
            fg.Children.Add(syncBtn);
            foot.Child = fg;
            body.Children.Add(foot);

            root.Posters=body;
            root.Children.Add(body);
            return root;
        }


        private static Border MakePill(string text, Brush bg, Brush border, Brush fg)
        {
            return new Border
            {
                CornerRadius = new CornerRadius(4),
                Background = bg,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(0, 0, 8, 0),
                Child = new TextBlock { Text = text, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = fg }
            };
        }

        private static FrameworkElement BuildEmptyLibrary(bool scanning, Action onPickFolder, Action onScanAll)
        {
            var stack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 130, 0, 80),
                MaxWidth = 480
            };
            var iconBox = new Border
            {
                Width = 82,
                Height = 82,
                CornerRadius = new CornerRadius(22),
                Background = CinemaTheme.AccentSoftBrush,
                BorderBrush = CinemaTheme.AccentBorderBrush,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 22),
                Child = CinemaTheme.MakeIcon(scanning ? "scan" : "film", 36, CinemaTheme.AccentBrush)
            };
            stack.Children.Add(iconBox);
            stack.Children.Add(new TextBlock
            {
                Text = scanning ? "正在构建你的片库…" : "导入你的第一批影片",
                FontSize = 24,
                FontWeight = FontWeights.Bold,
                Foreground = CinemaTheme.TextBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 10)
            });
            stack.Children.Add(new TextBlock
            {
                Text = scanning
                    ? "正在扫描网盘里的电影与剧集，稍候会自动呈现海报墙。"
                    : "选择网盘中存放影视资源的文件夹，RIALTO 会自动整理剧集并匹配精美海报墙。",
                FontSize = 14,
                LineHeight = 23,
                Foreground = CinemaTheme.MutedBrush,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 26)
            });
            if (!scanning)
            {
                var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                var pickBtn = CinemaTheme.CreateIvoryButton("选择文件夹导入", "folder", 44, 14.5);
                pickBtn.Click += delegate { if (onPickFolder != null) onPickFolder(); };
                var allBtn = CinemaTheme.CreateGlassButton("扫描整个网盘", "scan", 44, 14.5);
                allBtn.Margin = new Thickness(12, 0, 0, 0);
                allBtn.Click += delegate { if (onScanAll != null) onScanAll(); };
                btns.Children.Add(pickBtn);
                btns.Children.Add(allBtn);
                stack.Children.Add(btns);
            }
            return stack;
        }

        /* =================================================================
           LibraryView — Movies / TV / Search with Dynamic Genre Filter
           ================================================================= */
        public static FrameworkElement BuildLibraryView(
            string kind,
            string searchQuery,
            AppStore store,
            MetadataService meta,
            bool scanning,
            Action<MediaItem> onOpen,
            Action<MediaItem, string> onPlay,
            Action onClearSearch,
            Action onPickFolder,
            Action onScanAll, BrowseMemory memory=null)
        {
            if (store.GetLibrarySnapshot().Count == 0)
                return BuildEmptyLibrary(scanning, onPickFolder, onScanAll);

            memory=memory??new BrowseMemory();
            string curFilter = memory.Kind ?? (string.IsNullOrEmpty(kind) ? "all" : kind);
            string genre=memory.Genre,decade=memory.Decade,country=memory.Country,quality=memory.Quality,status=memory.Status;
            string curSort = memory.Sort ?? "recent";

            var root = new BrowsePage { MaxWidth = 1420, Margin = new Thickness(52, 106, 52, 60) };

            var head = new Grid { Margin = new Thickness(0, 0, 0, 20) };
            var headLeft = new StackPanel{Margin=new Thickness(0,0,string.IsNullOrEmpty(searchQuery)?0:140,0)};
            var hTitle = new TextBlock
            {
                Text = !string.IsNullOrEmpty(searchQuery) ? ("搜索 “" + searchQuery + "”") : (kind == "tv" ? "剧集" : (kind == "movie" ? "电影" : "全部片库")),
                TextTrimming=TextTrimming.CharacterEllipsis, FontSize = 30,
                FontWeight = FontWeights.ExtraBold,
                Foreground = CinemaTheme.TextBrush
            };
            var hSub = new TextBlock { FontSize = 13.5, Foreground = CinemaTheme.MutedBrush, Margin = new Thickness(0, 4, 0, 0) };
            headLeft.Children.Add(hTitle);
            headLeft.Children.Add(hSub);
            head.Children.Add(headLeft);

            if (!string.IsNullOrEmpty(searchQuery))
            {
                var clr = CinemaTheme.CreateGlassButton("清除搜索", "close", 34, 13);
                clr.HorizontalAlignment = HorizontalAlignment.Right;
                clr.VerticalAlignment = VerticalAlignment.Center;
                clr.Click += delegate { if (onClearSearch != null) onClearSearch(); };
                head.Children.Add(clr);
            }
            root.Children.Add(head);

            var toolbar = new Grid { Margin = new Thickness(0, 0, 0, 24) };
            var leftBar = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            var sortBar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            toolbar.Children.Add(leftBar);
            sortBar.VerticalAlignment=VerticalAlignment.Bottom;
            sortBar.Margin=new Thickness(0,0,string.IsNullOrEmpty(searchQuery)?0:140,2);
            headLeft.Margin=new Thickness(0,0,string.IsNullOrEmpty(searchQuery)?248:388,0);
            head.Children.Add(sortBar);
            root.Children.Add(toolbar);

            var gridPanel = new WrapPanel {HorizontalAlignment=HorizontalAlignment.Center};
            root.Children.Add(gridPanel);
            root.Heading=head;root.Filters=toolbar;root.Posters=gridPanel;

            Action layoutCards = null;
            double lastCell=0;
            Action rebuild = null;
            rebuild = delegate
            {
                var snap = store.GetLibrarySnapshot();
                memory.Kind=curFilter;memory.Sort=curSort;
                memory.Genre=genre;memory.Decade=decade;memory.Country=country;
                memory.Quality=quality;memory.Status=status;
                var scope=snap.Where(x=>curFilter=="all"||x.Kind==curFilter).ToList();
                var metaRows=scope.Where(x=>x.Meta!=null).Select(x=>x.Meta).ToList();
                // Toolbar type & genre chips
                leftBar.Children.Clear();
                // Only mixed views need their own movie/series selector.
                if (kind == "all" || string.IsNullOrEmpty(kind))
                {
                    string[][] types = { new[] { "all", "全部" }, new[] { "movie", "电影" }, new[] { "tv", "剧集" } };
                    var typePill = new Border
                    {
                        CornerRadius = new CornerRadius(20),
                        Background = CinemaTheme.SurfaceBrush,
                        BorderBrush = CinemaTheme.LineBrush,
                        BorderThickness = new Thickness(1),
                        Padding = new Thickness(3),
                        Margin = new Thickness(0, 0, 12, 6)
                    };
                    var typeRow = new StackPanel { Orientation = Orientation.Horizontal };
                    foreach (var tp in types)
                    {
                        string tid = tp[0], tlabel = tp[1];
                        bool act = curFilter == tid;
                        var b = new Button
                        {
                            Content = new TextBlock { Text = tlabel, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = act ? CinemaTheme.DarkTextBrush : CinemaTheme.MutedBrush },
                            Height = 30,
                            Padding = new Thickness(14, 0, 14, 0),
                            Background = act ? Liquid.Gold : Brushes.Transparent,
                            BorderThickness = new Thickness(0),
                            Cursor = Cursors.Hand,
                            Template = CinemaTheme.RoundedButtonTemplate(16)
                        };
                        b.Click += delegate { curFilter = tid; genre=decade=country=quality=status=null; rebuild(); };
                        typeRow.Children.Add(b);
                    }
                    typePill.Child = typeRow;
                    leftBar.Children.Add(typePill);
                }

                Facet(leftBar,"类型",metaRows.SelectMany(x=>x.Genres).GroupBy(x=>x).OrderByDescending(g=>g.Count()).Select(g=>g.Key),genre,x=>{genre=x;rebuild();});
                Facet(leftBar,"年代",scope.Select(Decade).OrderByDescending(x=>x),decade,x=>{decade=x;rebuild();});
                Facet(leftBar,"地区",metaRows.SelectMany(x=>x.Countries).OrderBy(x=>x),country,x=>{country=x;rebuild();});
                Facet(leftBar,"画质",scope.SelectMany(Qualities),quality,x=>{quality=x;rebuild();});
                Facet(leftBar,"观看状态",new[]{"未观看","观看中","已看完"},status,x=>{status=x;rebuild();});
                bool filteredByFacet=genre!=null||country!=null||quality!=null||decade!=null||status!=null;
                if(filteredByFacet){
                    var reset=CinemaTheme.CreateGlassButton("重置","close",34,12);
                    reset.Margin=new Thickness(0,2,0,8);
                    reset.Click+=delegate{genre=decade=country=quality=status=null;rebuild();};
                    leftBar.Children.Add(reset);
                }

                // Sort buttons
                sortBar.Children.Clear();
                string[][] sorts = { new[] { "recent", "最近入库" }, new[] { "rating", "高分" }, new[] { "year", "年份" }, new[] { "title", "片名" } };
                foreach (var sp in sorts)
                {
                    string sid = sp[0], slabel = sp[1];
                    bool act = curSort == sid;
                    var sb = new Button
                    {
                        Content = new TextBlock { Text = slabel, FontSize = 12.5, FontWeight = act ? FontWeights.Bold : FontWeights.Normal, Foreground = act ? CinemaTheme.Accent2Brush : CinemaTheme.Muted2Brush },
                        Background = act ? CinemaTheme.AccentSoftBrush : Brushes.Transparent,
                        BorderThickness = new Thickness(0),
                        Padding = new Thickness(10, 5, 10, 5),
                        Margin = new Thickness(4, 0, 0, 0),
                        Cursor = Cursors.Hand,
                        Template = CinemaTheme.RoundedButtonTemplate(8)
                    };
                    sb.Click += delegate { curSort = sid; rebuild(); };
                    sortBar.Children.Add(sb);
                }

                // Filter & sort items
                IEnumerable<MediaItem> seq = snap;
                if (curFilter != "all") seq = seq.Where(delegate(MediaItem x) { return x.Kind == curFilter; });
                if(genre!=null)seq=seq.Where(x=>x.Meta!=null && x.Meta.Genres.Contains(genre));
                if(country!=null)seq=seq.Where(x=>x.Meta!=null && x.Meta.Countries.Contains(country));
                if(decade!=null)seq=seq.Where(x=>Decade(x)==decade);
                if(quality!=null)seq=seq.Where(x=>Qualities(x).Contains(quality));
                if(status!=null)seq=seq.Where(x=>WatchState(x,store)==status);
                if(!string.IsNullOrWhiteSpace(searchQuery)){
                    var match=Discovery.Query(searchQuery);
                    seq=seq.Where(x=>match(new Discovery(x)));
                }

                List<MediaItem> filtered;
                if (curSort == "rating") filtered = seq.OrderByDescending(delegate(MediaItem x) { return x.RatingValue; }).ToList();
                else if (curSort == "year") filtered = seq.OrderByDescending(delegate(MediaItem x) { return x.Year ?? 0; }).ToList();
                else if (curSort == "title") filtered = seq.OrderBy(delegate(MediaItem x) { return x.DisplayTitle; }, StringComparer.CurrentCultureIgnoreCase).ToList();
                else filtered = seq.OrderByDescending(delegate(MediaItem x) { return x.AddedAt; }).ToList();

                if (string.IsNullOrEmpty(searchQuery))
                    hTitle.Text = curFilter == "tv" ? "剧集" : (curFilter == "movie" ? "电影" : "全部片库");
                hSub.Text = "共 " + filtered.Count + " 部作品";
                layoutCards=null;
                gridPanel.Children.Clear();
                if (filtered.Count == 0)
                {
                    gridPanel.Children.Add(Presentation.EmptyResults(!string.IsNullOrEmpty(searchQuery),filteredByFacet));
                    return;
                }
                lastCell=0;
                layoutCards=delegate{
                    double available=root.ActualWidth;
                    if(available<=10)return;
                    int columns=Math.Max(3,(int)Math.Round(available/192));
                    double cell=Math.Max(115,Math.Floor(available/columns)-15);
                    if(cell==lastCell)return;
                    lastCell=cell;
                    gridPanel.Children.Clear();
                    foreach(var it in filtered)gridPanel.Children.Add(CreatePosterCard(it,store,meta,onOpen,onPlay,cell,true));
                };
                layoutCards();
            };

            var resize=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(155)};
            resize.Tick+=delegate{resize.Stop();if(root.IsLoaded && layoutCards!=null)layoutCards();};
            root.SizeChanged+=delegate(object sender,SizeChangedEventArgs e){
                if(!e.WidthChanged || layoutCards==null)return;
                resize.Stop();
                if(lastCell==0 || e.PreviousSize.Width==0)layoutCards();else resize.Start();
            };
            root.Unloaded+=delegate{resize.Stop();};
            rebuild();
            return root;
        }

        /* =================================================================
           DetailView — Cinema Detail & Episodes
           ================================================================= */
        /* =================================================================
           SettingsView — Clean Commercial Control Center
           ================================================================= */
        public static FrameworkElement BuildSettingsView(
            AppStore store,
            MetadataService meta,
            bool scanning,
            Action onRefreshAccount,
            Action onLogout,
            Action onAddRoot,
            Action<string> onRemoveRoot,
            Action<bool> onToggleAutoMatch,
            Action onStartScan,
            Action onScanAll,
            Action onCancelScan,
            Action onEnrich,
            Action onClearLibrary,
            Action onCheckUpdate,
            Action onConnect115 = null,
            Action onDisconnect115 = null,
            Action onAddRoot115 = null,
            Action<bool> onTogglePreferOrig = null,
            Action onConnectQuark = null,
            Action onForceFullScan = null)
        {
            var root = new StackPanel { MaxWidth = 980, Margin = new Thickness(44, 106, 44, 60) };
            root.Children.Add(new TextBlock { Text = "设置", FontSize = 30, FontWeight = FontWeights.ExtraBold, Foreground = CinemaTheme.TextBrush });
            root.Children.Add(new TextBlock { Text = "管理网盘账号、片库同步与播放偏好", FontSize = 13.5, Foreground = CinemaTheme.MutedBrush, Margin = new Thickness(0, 4, 0, 24) });

            var topGrid = new Grid { Margin = new Thickness(0, 0, 0, 18) };
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            /* ---- Card 1: Account ---- */
            var accCard = MakeSettingsCard("user", "夸克账号", "刷新状态", onRefreshAccount);
            var accStack = (StackPanel)accCard.Child;

            var u = store.Config.User;
            var m = store.Config.Member;
            var accRow = new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(Color.FromArgb(12, 255, 255, 255)),
                BorderBrush = CinemaTheme.LineBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14)
            };
            var ag = new Grid();
            ag.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ag.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ag.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var avBorder = new Border
            {
                Width = 44,
                Height = 44,
                CornerRadius = new CornerRadius(22),
                Background = CinemaTheme.AccentBrush,
                ClipToBounds = true,
                Margin = new Thickness(0, 0, 14, 0)
            };
            string nick = u != null && !string.IsNullOrEmpty(u.Nickname) ? u.Nickname : "夸克用户";
            string nickInitial = System.Globalization.StringInfo.GetNextTextElement(nick, 0);
            var avGrid = new Grid { Clip = new EllipseGeometry(new Point(22, 22), 22, 22) };
            avGrid.Children.Add(new TextBlock { Text = nickInitial, FontSize = 18, FontWeight = FontWeights.Bold, Foreground = CinemaTheme.DarkTextBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            if (u != null && !string.IsNullOrEmpty(u.Avatar))
            {
                var avImg = new Image { Stretch = Stretch.UniformToFill };
                ImageCache.LoadRemoteUrlInto(avImg, u.Avatar, store, meta, 96);
                avGrid.Children.Add(avImg);
            }
            avBorder.Child = avGrid;
            Grid.SetColumn(avBorder, 0);
            ag.Children.Add(avBorder);

            bool hasQuark = !string.IsNullOrEmpty(store.Config.Cookies);
            var accInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            accInfo.Children.Add(new TextBlock { Text = hasQuark ? nick : "未连接夸克网盘", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = CinemaTheme.TextBrush });
            accInfo.Children.Add(new TextBlock { Text = hasQuark ? (((m != null && !string.IsNullOrEmpty(m.MemberType)) ? m.MemberType : "夸克网盘") + " · 已连接") : "点击下方按钮登录夸克网盘", FontSize = 12, Foreground = CinemaTheme.MutedBrush, Margin = new Thickness(0, 2, 0, 0) });
            Grid.SetColumn(accInfo, 1);
            ag.Children.Add(accInfo);

            var dot = new Ellipse { Width = 9, Height = 9, Fill = hasQuark ? CinemaTheme.GreenBrush : CinemaTheme.Muted2Brush, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(dot, 2);
            ag.Children.Add(dot);
            accRow.Child = ag;
            accStack.Children.Add(accRow);

            if (hasQuark && m != null && m.TotalCapacity > 0)
            {
                double pct = Math.Min(1.0, (double)m.UseCapacity / m.TotalCapacity);
                var capStack = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
                var capLbl = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                capLbl.Children.Add(new TextBlock { Text = "网盘空间", FontSize = 12, Foreground = CinemaTheme.MutedBrush });
                capLbl.Children.Add(new TextBlock { Text = JsonHelper.FormatBytes(m.UseCapacity) + " / " + JsonHelper.FormatBytes(m.TotalCapacity), FontSize = 12, Foreground = CinemaTheme.MutedBrush, HorizontalAlignment = HorizontalAlignment.Right });
                capStack.Children.Add(capLbl);
                var barBg = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255)), ClipToBounds = true };
                var barFg = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = CinemaTheme.AccentBrush, HorizontalAlignment = HorizontalAlignment.Left };
                barBg.SizeChanged += delegate { barFg.Width = barBg.ActualWidth * pct; };
                barBg.Child = barFg;
                capStack.Children.Add(barBg);
                accStack.Children.Add(capStack);
            }

            if (hasQuark)
            {
                var logoutBtn = CinemaTheme.CreateGlassButton("退出夸克", "logout", 36, 13, true);
                logoutBtn.HorizontalAlignment = HorizontalAlignment.Left;
                logoutBtn.Margin = new Thickness(0, 18, 0, 0);
                logoutBtn.Click += delegate { if (onLogout != null) onLogout(); };
                accStack.Children.Add(logoutBtn);
            }
            else if (onConnectQuark != null)
            {
                var connQBtn = CinemaTheme.CreateIvoryButton("连接夸克网盘", "cloud", 36, 13);
                connQBtn.HorizontalAlignment = HorizontalAlignment.Left;
                connQBtn.Margin = new Thickness(0, 18, 0, 0);
                connQBtn.Click += delegate { onConnectQuark(); };
                accStack.Children.Add(connQBtn);
            }

            Grid.SetColumn(accCard, 0);
            topGrid.Children.Add(accCard);

            /* ---- Card 2: Stats ---- */
            int movies = 0, tvs = 0, files = 0, unmatched = 0;
            long totalBytes = 0;
            foreach (var it in store.GetLibrarySnapshot())
            {
                if (it.Kind == "tv") tvs++; else movies++;
                files += it.Files.Count;
                foreach (var f in it.Files) totalBytes += f.Size;
                if (it.Meta == null) unmatched++;
            }

            var statCard = MakeSettingsCard("film", "片库概览", null, null);
            var statStack = (StackPanel)statCard.Child;

            var sGrid = new Grid();
            for (int i = 0; i < 4; i++) sGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            AddStatTile(sGrid, 0, movies.ToString(), "电影");
            AddStatTile(sGrid, 1, tvs.ToString(), "剧集");
            AddStatTile(sGrid, 2, files.ToString(), "视频文件");
            AddStatTile(sGrid, 3, JsonHelper.FormatBytes(totalBytes).Length > 0 ? JsonHelper.FormatBytes(totalBytes) : "0", "片源体积");
            statStack.Children.Add(sGrid);

            var note = new Border
            {
                Margin = new Thickness(0, 16, 0, 0),
                Padding = new Thickness(12, 9, 12, 9),
                CornerRadius = new CornerRadius(11),
                Background = unmatched == 0 ? CinemaTheme.GreenSoftBrush : new SolidColorBrush(Color.FromArgb(12, 255, 255, 255)),
                BorderBrush = unmatched == 0 ? Brushes.Transparent : CinemaTheme.LineBrush,
                BorderThickness = new Thickness(1)
            };
            var ng = new Grid();
            ng.Children.Add(new TextBlock
            {
                Text = movies+tvs==0 ? "同步网盘后，影片会显示在片库中" : unmatched > 0 ? ("还有 " + unmatched + " 部作品待匹配") : "✓  片库中的作品均已匹配资料",
                FontSize = 12.5,
                Foreground = unmatched == 0 ? CinemaTheme.GreenBrush : CinemaTheme.MutedBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            if (unmatched > 0)
            {
                var enrBtn = new Button
                {
                    Content = new TextBlock { Text = "一键补全", FontSize = 12.5, FontWeight = FontWeights.Bold, Foreground = CinemaTheme.AccentBrush },
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    Template = CinemaTheme.RoundedButtonTemplate(6)
                };
                enrBtn.Click += delegate { if (onEnrich != null) onEnrich(); };
                ng.Children.Add(enrBtn);
            }
            note.Child = ng;
            statStack.Children.Add(note);

            var clrBtn = CinemaTheme.CreateGlassButton("清空片库", "trash", 36, 13, true);
            clrBtn.HorizontalAlignment = HorizontalAlignment.Left;
            clrBtn.Margin = new Thickness(0, 18, 0, 0);
            clrBtn.Click += delegate { if (onClearLibrary != null) onClearLibrary(); };
            statStack.Children.Add(clrBtn);

            Grid.SetColumn(statCard, 2);
            topGrid.Children.Add(statCard);
            root.Children.Add(topGrid);

            /* ---- Card 2.5: 115 Cloud Account ---- */
            bool has115 = !string.IsNullOrEmpty(store.Config.Cookies115);
            var card115 = MakeSettingsCard("cloud", "115 网盘账号", has115 ? "+ 添加 115 目录" : null, onAddRoot115);
            card115.Margin = new Thickness(0, 0, 0, 18);
            var s115 = (StackPanel)card115.Child;
            var g115 = new Grid();
            g115.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g115.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var info115 = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            string nick115 = (store.Config.User115 != null && !string.IsNullOrEmpty(store.Config.User115.Nickname)) ? store.Config.User115.Nickname : "115 网盘用户";
            string sub115 = has115
                ? ((store.Config.Member115 != null && !string.IsNullOrEmpty(store.Config.Member115.MemberType) ? store.Config.Member115.MemberType : "115 网盘") + " · 已连接" +
                   (store.Config.Member115 != null && store.Config.Member115.TotalCapacity > 0
                    ? (" · " + JsonHelper.FormatBytes(store.Config.Member115.UseCapacity) + " / " + JsonHelper.FormatBytes(store.Config.Member115.TotalCapacity)) : ""))
                : "扫码或导入 Cookie 后，115 网盘和夸克的影片会在同一片库显示。";
            info115.Children.Add(new TextBlock { Text = has115 ? nick115 : "尚未连接 115 网盘", FontSize = 14.5, FontWeight = FontWeights.Bold, Foreground = CinemaTheme.TextBrush });
            info115.Children.Add(new TextBlock { Text = sub115, FontSize = 12.5, Foreground = CinemaTheme.MutedBrush, Margin = new Thickness(0, 4, 16, 0), TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(info115, 0);
            g115.Children.Add(info115);

            var btns115 = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (has115)
            {
                var relog115 = CinemaTheme.CreateGlassButton("重新登录", "refresh", 36, 12.5);
                relog115.Click += delegate { if (onConnect115 != null) onConnect115(); };
                var out115 = CinemaTheme.CreateGlassButton("断开 115", "logout", 36, 12.5, true);
                out115.Margin = new Thickness(8, 0, 0, 0);
                out115.Click += delegate { if (onDisconnect115 != null) onDisconnect115(); };
                btns115.Children.Add(relog115);
                btns115.Children.Add(out115);
            }
            else
            {
                var conn115 = CinemaTheme.CreateIvoryButton("连接 115 网盘", "cloud", 38, 13.5);
                conn115.Click += delegate { if (onConnect115 != null) onConnect115(); };
                btns115.Children.Add(conn115);
            }
            Grid.SetColumn(btns115, 1);
            g115.Children.Add(btns115);
            s115.Children.Add(g115);
            root.Children.Add(card115);

            /* ---- Card 3: Scan Folders ---- */
            var scanCard = MakeSettingsCard("folder", "扫描文件夹", "+ 添加夸克目录", onAddRoot);
            var scanStack = (StackPanel)scanCard.Child;

            if (store.Config.ScanRoots.Count == 0)
            {
                scanStack.Children.Add(new Border
                {
                    Padding = new Thickness(14),
                    CornerRadius = new CornerRadius(11),
                    BorderBrush = CinemaTheme.LineStrongBrush,
                    BorderThickness = new Thickness(1),
                    Child = new TextBlock { Text = "尚未指定扫描文件夹，默认同步已连接网盘中的视频文件。", FontSize = 13, Foreground = CinemaTheme.Muted2Brush }
                });
            }
            else
            {
                foreach (var r in store.Config.ScanRoots)
                {
                    var lr = r;
                    var row = new Border
                    {
                        Padding = new Thickness(12, 10, 12, 10),
                        Margin = new Thickness(0, 0, 0, 8),
                        CornerRadius = new CornerRadius(11),
                        Background = new SolidColorBrush(Color.FromArgb(12, 255, 255, 255)),
                        BorderBrush = CinemaTheme.LineBrush,
                        BorderThickness = new Thickness(1)
                    };
                    var rg = new Grid();
                    rg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    rg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    rg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var ric = new Border
                    {
                        Width = 34,
                        Height = 34,
                        CornerRadius = new CornerRadius(9),
                        Background = CinemaTheme.AccentSoftBrush,
                        Margin = new Thickness(0, 0, 12, 0),
                        Child = CinemaTheme.MakeIcon("folder", 16, CinemaTheme.AccentBrush)
                    };
                    Grid.SetColumn(ric, 0);
                    rg.Children.Add(ric);

                    var rm = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    string provTag = lr.Provider == "115" ? "[115] " : "[夸克] ";
                    rm.Children.Add(new TextBlock { Text = provTag + lr.Name, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = CinemaTheme.TextBrush });
                    rm.Children.Add(new TextBlock { Text = lr.Path, FontSize = 12, Foreground = CinemaTheme.Muted2Brush });
                    Grid.SetColumn(rm, 1);
                    rg.Children.Add(rm);

                    var del = CinemaTheme.CreateIconButton("close", 28, 13, CinemaTheme.Muted2Brush);
                    del.Click += delegate { if (onRemoveRoot != null) onRemoveRoot((lr.Provider ?? "quark") + ":" + lr.Fid); };
                    Grid.SetColumn(del, 2);
                    rg.Children.Add(del);

                    row.Child = rg;
                    scanStack.Children.Add(row);
                }
            }

            var matchCard = MakeSettingsCard("picture","影片资料",null,null,2);
            var matchStack = (StackPanel)matchCard.Child;
            var autoChk = Presentation.Preference("同步时自动匹配","获取海报、简介和评分，保留手动改名和匹配的结果。",store.Config.AutoMatch,true);
            autoChk.Checked += delegate { if (onToggleAutoMatch != null) onToggleAutoMatch(true); };
            autoChk.Unchecked += delegate { if (onToggleAutoMatch != null) onToggleAutoMatch(false); };
            matchStack.Children.Add(autoChk);
            var logos=Presentation.Preference("英文 Logo","自动匹配时，用公开片名在 TMDB 查询英文片名标志。",store.GetPrefStr("autoWordmarks","yes")!="no");
            logos.Checked+=delegate{store.SavePref("autoWordmarks","yes");Wordmarks.Scan(store,store.GetLibrarySnapshot());};
            logos.Unchecked+=delegate{store.SavePref("autoWordmarks","no");};
            matchStack.Children.Add(logos);

            var uhd=Presentation.Preference("4K 全景海报","自动匹配时，用公开片名在 TMDB 查询无字 4K 横图。",store.GetPrefStr("autoUhdArt","yes")!="no");
            uhd.Checked+=delegate{store.SavePref("autoUhdArt","yes");Wordmarks.Scan(store,store.GetLibrarySnapshot());};
            uhd.Unchecked+=delegate{store.SavePref("autoUhdArt","no");};
            matchStack.Children.Add(uhd);
            var playCard = MakeSettingsCard("play","播放偏好",null,null,2);
            var playStack = (StackPanel)playCard.Child;
            var origChk = Presentation.Preference("优先播放原画","保留内嵌字幕、多音轨和杜比视界。网速受限时，可在播放器里切换清晰度。",store.Config.PreferOriginalStream,true);
            origChk.Checked += delegate { if (onTogglePreferOrig != null) onTogglePreferOrig(true); };
            origChk.Unchecked += delegate { if (onTogglePreferOrig != null) onTogglePreferOrig(false); };
            playStack.Children.Add(origChk);
            var fast = Presentation.Preference("预加载夸克原画","打开详情页时提前缓冲当前影片或续播集，会消耗少量流量。",store.GetPrefDouble("fastStart",1)!=0);
            fast.Checked += delegate { store.SavePref("fastStart", 1); };
            fast.Unchecked += delegate { store.SavePref("fastStart", 0); };
            playStack.Children.Add(fast);

            var scanBtns = new WrapPanel { Margin = new Thickness(0,16,0,0) };
            var goBtn = CinemaTheme.CreateIvoryButton(scanning ? "正在同步…" : "极速增量同步", "scan", 40, 13.5);
            goBtn.IsEnabled = !scanning;
            goBtn.ToolTip = "并发扫描并自动跳过未变动的子目录，新增影片几秒即完成";
            goBtn.Click += delegate { if (onStartScan != null) onStartScan(); };
            scanBtns.Children.Add(goBtn);

            if (onForceFullScan != null)
            {
                var fullBtn = CinemaTheme.CreateGlassButton("全量重扫", "refresh", 40, 13);
                fullBtn.IsEnabled = !scanning;
                fullBtn.Margin = new Thickness(10, 0, 0, 0);
                fullBtn.ToolTip = "忽略本地目录缓存，重新完整扫描一次";
                fullBtn.Click += delegate { onForceFullScan(); };
                scanBtns.Children.Add(fullBtn);
            }

            var allBtn = CinemaTheme.CreateGlassButton("扫描整个网盘", null, 40, 13);
            allBtn.IsEnabled = !scanning;
            allBtn.Margin = new Thickness(10, 0, 0, 0);
            allBtn.Click += delegate { if (onScanAll != null) onScanAll(); };
            scanBtns.Children.Add(allBtn);

            if (scanning)
            {
                var cancelBtn = CinemaTheme.CreateGlassButton("取消同步", "close", 40, 13, true);
                cancelBtn.Margin = new Thickness(10, 0, 0, 0);
                cancelBtn.Click += delegate { if (onCancelScan != null) onCancelScan(); };
                scanBtns.Children.Add(cancelBtn);
            }
            scanStack.Children.Add(scanBtns);

            if (store.Config.LastScanAt > 0)
            {
                var dt = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(store.Config.LastScanAt).ToLocalTime();
                scanStack.Children.Add(new TextBlock
                {
                    Text = "上次同步：" + dt.ToString("yyyy-MM-dd HH:mm:ss"),
                    FontSize = 12,
                    Foreground = CinemaTheme.Muted2Brush,
                    Margin = new Thickness(0, 12, 0, 0)
                });
            }

            root.Children.Add(scanCard);
            foreach(var group in new[]{matchCard,playCard}){
                group.Margin=new Thickness(0,18,0,0);
                group.Padding=new Thickness(22,20,22,10);
                root.Children.Add(group);
            }

            /* ---- Card 4: Software Version & Auto Update ---- */
            var updCard = MakeSettingsCard("refresh", "软件版本与更新", null, null);
            updCard.Margin = new Thickness(0, 18, 0, 0);
            var updStack = (StackPanel)updCard.Child;

            var updRow = new Grid();
            updRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            updRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var updInfo = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            updInfo.Children.Add(new TextBlock
            {
                Text = Presentation.VersionLabel,
                FontSize = 14.5,
                FontWeight = FontWeights.Bold,
                Foreground = CinemaTheme.TextBrush
            });
            updInfo.Children.Add(new TextBlock
            {
                Text = "从 GitHub 检查更新。确认后下载并校验安装包，保留本地片库。",
                FontSize = 12.5,
                Foreground = CinemaTheme.MutedBrush,
                Margin = new Thickness(0, 4, 16, 0),
                TextWrapping = TextWrapping.Wrap
            });
            Grid.SetColumn(updInfo, 0);
            updRow.Children.Add(updInfo);

            var checkUpdBtn = CinemaTheme.CreateGlassButton("检查更新", "refresh", 38, 13.5);
            checkUpdBtn.VerticalAlignment = VerticalAlignment.Center;
            checkUpdBtn.Click += delegate { if (onCheckUpdate != null) onCheckUpdate(); };
            Grid.SetColumn(checkUpdBtn, 1);
            updRow.Children.Add(checkUpdBtn);

            updStack.Children.Add(updRow);
            root.Children.Add(updCard);

            root.Children.Add(new TextBlock
            {
                Text = "Windows x64   ·   更新通道版本 v" + UpdateService.CurrentVersion,
                FontSize = 12,
                Foreground = CinemaTheme.Muted2Brush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 28, 0, 0)
            });

            return root;
        }

        private static Border MakeSettingsCard(string icon, string title, string actionText, Action onAction, double headingGap=16)
        {
            var stack = new StackPanel();
            var head = new Grid { Margin = new Thickness(0, 0, 0, headingGap) };
            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(CinemaTheme.MakeIcon(icon, 17, CinemaTheme.AccentBrush));
            left.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.Bold, Foreground = CinemaTheme.TextBrush, Margin = new Thickness(9, 0, 0, 0) });
            head.Children.Add(left);

            if (!string.IsNullOrEmpty(actionText))
            {
                var btn = new Button
                {
                    Content = new TextBlock { Text = actionText, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = CinemaTheme.AccentBrush },
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(8, 4, 8, 4),
                    Cursor = Cursors.Hand,
                    Template = CinemaTheme.RoundedButtonTemplate(7)
                };
                btn.MouseEnter += delegate { btn.Background = CinemaTheme.AccentSoftBrush; };
                btn.MouseLeave += delegate { btn.Background = Brushes.Transparent; };
                btn.Click += delegate { if (onAction != null) onAction(); };
                head.Children.Add(btn);
            }
            stack.Children.Add(head);

            return new Border
            {
                Padding = new Thickness(22),
                CornerRadius=new CornerRadius(22),Background=Liquid.Veil,BorderBrush=Liquid.Rim,
                BorderThickness = new Thickness(1),
                Child = stack
            };
        }

        private static void AddStatTile(Grid g, int col, string val, string label)
        {
            var b = new Border
            {
                Margin = new Thickness(col == 0 ? 0 : 4, 0, col == 3 ? 0 : 4, 0),
                Padding = new Thickness(6, 12, 6, 12),
                CornerRadius = new CornerRadius(12),
                Background = CinemaTheme.SurfaceBrush,
                BorderBrush = CinemaTheme.LineBrush,
                BorderThickness = new Thickness(1)
            };
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            sp.Children.Add(new TextBlock { Text = val, FontSize = 17, FontWeight = FontWeights.ExtraBold, Foreground = CinemaTheme.TextBrush, HorizontalAlignment = HorizontalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = CinemaTheme.Muted2Brush, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) });
            b.Child = sp;
            Grid.SetColumn(b, col);
            g.Children.Add(b);
        }
    }
}

