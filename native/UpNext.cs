using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Rialto
{
    public partial class PlayerOverlayWindow
    {
        private const int NextSeconds = 8;
        private bool autoNext, stopAfterEpisode;
        private MediaFile pendingEpisode;
        private Border nextPanel;
        private int nextRevision;
        private readonly Stopwatch nextWatch = new Stopwatch();
        private TextBlock nextClock;
        private ScaleTransform nextFill;

        private void ConfigureNext()
        {
            autoNext = _store.GetPrefDouble("autoNext", 1) >= .5;
            IsVisibleChanged += delegate { if (!IsVisible) CancelNext(); };
            Closed += delegate { CancelNext(); };
        }

        private void AddNextSettings()
        {
            if (_item == null || _item.Kind != "tv") return;
            AddPopupHeader("连续播放");
            AddPopupItem("自动播放下一集", autoNext ? "倒计时 8 秒" : "已关闭", autoNext, delegate {
                autoNext = !autoNext;
                QueueSavePref("autoNext", autoNext ? 1 : 0);
                stopAfterEpisode = false;
                CancelNext();
                OpenPopup("settings");
            });
            if (autoNext && !_eofHandled)
                AddPopupItem("本集播完停止", "仅本集", stopAfterEpisode, delegate {
                    stopAfterEpisode = !stopAfterEpisode;
                    OpenPopup("settings");
                });
        }

        private void CancelNext()
        {
            ++nextRevision;
            nextWatch.Reset();
            pendingEpisode = null;
            if (nextPanel != null) _root.Children.Remove(nextPanel);
            nextPanel = null;
            nextFill = null;
            nextClock = null;
        }

        private static bool IsConsecutive(int season, int number, int nextSeason, int nextNumber, bool moreInSeason)
        {
            if (season == nextSeason) return nextNumber == number + 1;
            return nextSeason == season + 1 && nextNumber == 1 && !moreInSeason;
        }

        private async void OfferNext()
        {
            CancelNext();
            WakeUi();
            if (!autoNext || stopAfterEpisode || _episodeDrawerOpen || !string.IsNullOrEmpty(_openPopup)
                || _isDraggingSeek || _item == null || _item.Kind != "tv" || _file == null || !_file.Episode.HasValue) return;
            var next = GetAdjacentEpisode(1);
            if (next == null || !next.Episode.HasValue) return;
            int season = _file.Season ?? _item.Season ?? 1, number = _file.Episode.Value;
            int ns = next.Season ?? _item.Season ?? 1, ne = next.Episode.Value;
            int revision = nextRevision;
            pendingEpisode = next;
            string folder = EpisodeCatalog.Folder(_store, _item);
            EpisodeInfo info = null;
            ImageSource still = null;
            bool more = false;
            try
            {
                await Task.Run(delegate {
                    var rows = EpisodeCatalog.ReadForDisplay(folder);
                    more = rows.Any(x => x.Season == season && x.Number > number);
                    info = rows.FirstOrDefault(x => x.Season == ns && x.Number == ne);
                    if (info != null)
                    {
                        var path = EpisodeCatalog.PhotoPath(folder, info);
                        if (File.Exists(path)) still = ImageCache.LoadLocal(path, 480);
                    }
                });
            }
            catch (Exception ex) { Debug.WriteLine(ex.GetType().Name); }
            if (revision != nextRevision) return;
            if (!IsConsecutive(season, number, ns, ne, more))
            {
                CancelNext();
                ShowToast("下一集不在片库中，已暂停连播");
                return;
            }
            ShowNextCard(ns, ne, info, still);
        }

        private void ShowNextCard(int season, int episode, EpisodeInfo info, ImageSource still)
        {
            HideVolumePanel();
            SetPausePanel(false);
            var content = new StackPanel { Width = 438 };
            var head = new DockPanel { Margin = new Thickness(0,0,0,13) };
            nextClock = Liquid.Text("",13,CinemaTheme.Accent2Brush,FontWeights.SemiBold);
            DockPanel.SetDock(nextClock,Dock.Right);
            head.Children.Add(nextClock);
            head.Children.Add(Liquid.Text("接下来    ·    第 "+season+" 季  第 "+episode+" 集",14,Brushes.White,FontWeights.SemiBold));
            content.Children.Add(head);

            var body = new DockPanel();
            if (still != null)
            {
                var art = new Border { Width=168, Height=94.5, CornerRadius=new CornerRadius(11),
                    Margin=new Thickness(0,0,16,0), Background=new ImageBrush(still){Stretch=Stretch.UniformToFill} };
                body.Children.Add(art);
            }
            var copy = new StackPanel { VerticalAlignment=VerticalAlignment.Center };
            var title = PlayerLabel(18,Brushes.White);
            title.Text = info == null || string.IsNullOrWhiteSpace(info.Title) ? _item.DisplayTitle : info.Title;
            title.FontWeight = FontWeights.SemiBold;
            title.ToolTip = title.Text;
            copy.Children.Add(title);
            string description = info == null ? "" : info.Summary ?? "";
            if (description.Any(c => c >= 0x3400 && c <= 0x9fff))
            {
                var text = PlayerLabel(13,new SolidColorBrush(Color.FromRgb(205,216,230)));
                text.Text = description.Trim();
                text.TextWrapping = TextWrapping.Wrap;
                text.LineHeight = 20;
                text.MaxHeight = 60;
                text.Margin = new Thickness(0,5,0,0);
                copy.Children.Add(text);
            }
            body.Children.Add(copy);
            content.Children.Add(body);

            nextFill = new ScaleTransform(1,1);
            var line = new Border { Height=3, Background=CinemaTheme.LineStrongBrush, Margin=new Thickness(0,16,0,14),
                Child=new Border { Background=CinemaTheme.Accent2Brush, RenderTransform=nextFill } };
            content.Children.Add(line);
            var actions = new StackPanel { Orientation=Orientation.Horizontal, HorizontalAlignment=HorizontalAlignment.Right };
            var cancel = CinemaTheme.CreateGlassButton("取消连播",null,36,13);
            cancel.Margin = new Thickness(0,0,10,0);
            cancel.Click += delegate { CancelNext(); WakeUi(); };
            actions.Children.Add(cancel);
            var play = CinemaTheme.CreateIvoryButton("立即播放","play",36,13);
            play.Click += delegate { AdvanceNext(true); };
            actions.Children.Add(play);
            content.Children.Add(actions);
            nextPanel = GlassPanel(new Viewbox { Child=content, StretchDirection=StretchDirection.DownOnly });
            nextPanel.Padding = _isMiniMode ? new Thickness(12,10,12,10) : new Thickness(20,18,20,18);
            nextPanel.HorizontalAlignment = HorizontalAlignment.Right;
            nextPanel.Margin = _isMiniMode ? new Thickness(10,32,10,56) : new Thickness(12,80,24,158);
            nextPanel.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(160)));
            _root.Children.Add(nextPanel);
            nextWatch.Restart();
            UpdateNextClock();
        }

        private void UpdateNextClock()
        {
            double remaining = Math.Max(0,NextSeconds-nextWatch.Elapsed.TotalSeconds);
            nextClock.Text = Math.Ceiling(remaining)+" 秒后播放";
            nextFill.ScaleX = remaining/NextSeconds;
        }

        private MediaFile TakeNext(bool immediate)
        {
            if (nextPanel == null || !nextWatch.IsRunning) return null;
            if (!immediate && nextWatch.Elapsed.TotalSeconds < NextSeconds) { UpdateNextClock(); return null; }
            var target = pendingEpisode;
            CancelNext();
            return target;
        }

        private void AdvanceNext(bool immediate)
        {
            if (!IsVisible || !_eofHandled || !_mpv.IsEofReached() || _isLoadingMedia) { CancelNext(); return; }
            var target = TakeNext(immediate);
            if (target != null) OpenMedia(_item, target);
        }
    }
}
