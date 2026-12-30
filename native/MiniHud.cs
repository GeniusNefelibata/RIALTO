using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Rialto
{
    public partial class PlayerOverlayWindow
    {
        private bool _isMiniMode;
        private MiniPlayerWindow _miniHost;
        private bool _miniAspectApplied;
        private bool _miniUiVisible = true;
        private bool _miniPointerDown;
        private bool _miniDragged;
        private Point _miniDownPos;
        private bool _miniDraggingSeek;
        private double _miniDragSeekTime;
        private bool _syncingMiniVol;
        private DispatcherTimer _miniLeaveTimer;
        private Border _miniFeedbackPill;
        private StackPanel _miniFeedbackContent;
        private DispatcherTimer _miniFeedbackTimer;

        private Grid _miniHudRoot;
        private Border _miniFrameBorder;
        private Border _miniTopBar;
        private TextBlock _miniTitleText;
        private StackPanel _miniTopActions;
        private Button _miniPinBtn;
        private Button _miniRestoreBtn;
        private Button _miniCloseBtn;

        private StackPanel _miniTransportRow;
        private Button _miniPrevBtn;
        private Button _miniRwBtn;
        private Button _miniPlayBtn;
        private Button _miniFfBtn;
        private Button _miniNextBtn;

        private Border _miniBottomBar;
        private Grid _miniSeekHitArea;
        private Border _miniSeekTrack;
        private Border _miniSeekBuffered;
        private Border _miniSeekPlayed;
        private Ellipse _miniSeekKnob;
        private TextBlock _miniTimeText;
        private StackPanel _miniVolRow;
        private Button _miniMuteBtn;
        private Slider _miniVolSlider;

        public bool IsMiniMode { get { return _isMiniMode; } }

        private void BuildMiniHud()
        {
            _miniFrameBorder = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromArgb(48, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            _root.Children.Add(_miniFrameBorder);

            _miniHudRoot = new Grid
            {
                Visibility = Visibility.Collapsed,
                Opacity = 1.0
            };

            /* ---------------- MINI TOP BAR ---------------- */
            _miniTopBar = new Border
            {
                VerticalAlignment = VerticalAlignment.Top,
                Padding = new Thickness(12, 8, 8, 22),
                Background = new LinearGradientBrush(
                    Color.FromArgb(215, 6, 9, 15),
                    Color.FromArgb(0, 6, 9, 15),
                    90)
            };
            var topGrid = new Grid();
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _miniTitleText = new TextBlock
            {
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = CinemaTheme.TextBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                IsHitTestVisible = false
            };
            Grid.SetColumn(_miniTitleText, 0);
            topGrid.Children.Add(_miniTitleText);

            _miniTopActions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            _miniPinBtn = MakeMiniIconBtn("pin", 26, 13, CinemaTheme.Accent2Brush, "取消置顶（当前已置顶）");
            _miniPinBtn.Click += delegate
            {
                if (_miniHost == null) return;
                bool next = !_miniHost.IsPinned;
                _miniHost.SetPinned(next);
                UpdateMiniPinVisual();
                ShowToast(next ? "小窗已置顶" : "已取消小窗置顶");
                WakeUi();
            };
            _miniTopActions.Children.Add(_miniPinBtn);

            _miniRestoreBtn = MakeMiniIconBtn("restoreFull", 26, 13, CinemaTheme.TextBrush, "返回大窗 (P / 双击)");
            _miniRestoreBtn.Margin = new Thickness(3, 0, 0, 0);
            _miniRestoreBtn.Click += delegate
            {
                if (_onToggleMiniMode != null) _onToggleMiniMode();
            };
            _miniTopActions.Children.Add(_miniRestoreBtn);

            _miniCloseBtn = MakeMiniIconBtn("close", 26, 12, CinemaTheme.TextBrush, "关闭播放", true);
            _miniCloseBtn.Margin = new Thickness(3, 0, 0, 0);
            _miniCloseBtn.Click += delegate { ClosePlayer(); };
            _miniTopActions.Children.Add(_miniCloseBtn);

            Grid.SetColumn(_miniTopActions, 1);
            topGrid.Children.Add(_miniTopActions);
            _miniTopBar.Child = topGrid;
            _miniHudRoot.Children.Add(_miniTopBar);

            /* ---------------- MINI BOTTOM BAR ---------------- */
            _miniBottomBar = new Border
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                Padding = new Thickness(12, 22, 12, 8),
                Background = new LinearGradientBrush(
                    Color.FromArgb(0, 6, 9, 15),
                    Color.FromArgb(232, 6, 9, 15),
                    90)
            };
            var botStack = new StackPanel();

            _miniSeekHitArea = new Grid { Height = 18, Background = Brushes.Transparent, Cursor = Cursors.Hand };
            _miniSeekTrack = new Border
            {
                Height = 3.5,
                CornerRadius = new CornerRadius(1.75),
                Background = new SolidColorBrush(Color.FromArgb(80, 255, 255, 255)),
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            _miniSeekBuffered = new Border
            {
                Height = 3.5,
                Width = 0,
                CornerRadius = new CornerRadius(1.75),
                Background = new SolidColorBrush(Color.FromArgb(165, 174, 208, 245)),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            _miniSeekPlayed = new Border
            {
                Height = 3.5,
                Width = 0,
                CornerRadius = new CornerRadius(1.75),
                Background = Liquid.Gold,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            _miniSeekKnob = new Ellipse
            {
                Width = 11,
                Height = 11,
                Fill = CinemaTheme.AccentBrush,
                Stroke = CinemaTheme.TextBrush,
                StrokeThickness = 1.2,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0,
                IsHitTestVisible = false
            };
            _miniSeekHitArea.Children.Add(_miniSeekTrack);
            _miniSeekHitArea.Children.Add(_miniSeekBuffered);
            _miniSeekHitArea.Children.Add(_miniSeekPlayed);
            _miniSeekHitArea.Children.Add(_miniSeekKnob);

            _miniSeekHitArea.MouseEnter += delegate { _miniSeekKnob.Opacity = 1; };
            _miniSeekHitArea.MouseLeave += delegate { if (!_miniDraggingSeek) _miniSeekKnob.Opacity = 0; };
            _miniSeekHitArea.MouseLeftButtonDown += OnMiniSeekMouseDown;
            _miniSeekHitArea.MouseMove += OnMiniSeekMouseMove;
            _miniSeekHitArea.MouseLeftButtonUp += OnMiniSeekMouseUp;
            _miniSeekHitArea.LostMouseCapture += delegate
            {
                if (_miniDraggingSeek)
                {
                    _miniDraggingSeek = false;
                    if (!_miniSeekHitArea.IsMouseOver) _miniSeekKnob.Opacity = 0;
                }
            };
            botStack.Children.Add(_miniSeekHitArea);

            var botRow = new Grid { Margin = new Thickness(0, 3, 0, 0) };
            botRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            botRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            botRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _miniTimeText = new TextBlock
            {
                Text = "00:00 / 00:00",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = CinemaTheme.TextBrush,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            Grid.SetColumn(_miniTimeText, 0);
            botRow.Children.Add(_miniTimeText);

            _miniTransportRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            _miniPrevBtn = MakeMiniIconBtn("skipPrev", 26, 13, CinemaTheme.TextBrush, "上一集");
            _miniPrevBtn.Visibility = Visibility.Collapsed;
            _miniPrevBtn.Margin = new Thickness(0, 0, 2, 0);
            _miniPrevBtn.Click += delegate { PlayAdjacentEpisode(-1); };
            _miniTransportRow.Children.Add(_miniPrevBtn);

            _miniRwBtn = MakeMiniSeekBtn("-10s", -10);
            _miniTransportRow.Children.Add(_miniRwBtn);

            _miniPlayBtn = new Button
            {
                Width = 30,
                Height = 30,
                Margin = new Thickness(4, 0, 4, 0),
                Cursor = Cursors.Hand,
                Template = CinemaTheme.RoundedButtonTemplate(15),
                Background = Liquid.Gold,
                BorderThickness = new Thickness(0),
                Content = CinemaTheme.MakeIcon("pause", 14, CinemaTheme.BgBrush),
                ToolTip = "播放 / 暂停 (空格)"
            };
            _miniPlayBtn.MouseEnter += delegate { _miniPlayBtn.Background = Brushes.White; };
            _miniPlayBtn.MouseLeave += delegate { _miniPlayBtn.Background = Liquid.Gold; };
            Liquid.Press(_miniPlayBtn);
            _miniPlayBtn.Click += delegate { TogglePlayPauseWithFeedback(); };
            _miniTransportRow.Children.Add(_miniPlayBtn);

            _miniFfBtn = MakeMiniSeekBtn("+10s", 10);
            _miniTransportRow.Children.Add(_miniFfBtn);

            _miniNextBtn = MakeMiniIconBtn("skipNext", 26, 13, CinemaTheme.TextBrush, "下一集");
            _miniNextBtn.Visibility = Visibility.Collapsed;
            _miniNextBtn.Margin = new Thickness(2, 0, 0, 0);
            _miniNextBtn.Click += delegate { PlayAdjacentEpisode(1); };
            _miniTransportRow.Children.Add(_miniNextBtn);

            Grid.SetColumn(_miniTransportRow, 1);
            botRow.Children.Add(_miniTransportRow);

            _miniVolRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            _miniMuteBtn = MakeMiniIconBtn("volume", 24, 14, CinemaTheme.TextBrush, "静音 (M)");
            _miniMuteBtn.Click += delegate
            {
                _muted = !_muted;
                _mpv.SetMute(_muted);
                UpdateVolumeIcon();
                ShowVolumeHud();
            };
            _miniVolRow.Children.Add(_miniMuteBtn);

            _miniVolSlider = new Slider
            {
                Minimum = 0,
                Maximum = 100,
                Value = _volume,
                Width = 58,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(3, 0, 0, 0),
                IsMoveToPointEnabled = true,
                Template = CinemaTheme.CinemaSliderTemplate()
            };
            _miniVolSlider.ValueChanged += delegate
            {
                if (_syncingMiniVol) return;
                _syncingMiniVol = true;
                try { _volSlider.Value = _miniVolSlider.Value; }
                finally { _syncingMiniVol = false; }
            };
            _miniVolRow.Children.Add(_miniVolSlider);

            Grid.SetColumn(_miniVolRow, 2);
            botRow.Children.Add(_miniVolRow);
            botStack.Children.Add(botRow);

            _miniBottomBar.Child = botStack;
            _miniHudRoot.Children.Add(_miniBottomBar);

            _root.Children.Add(_miniHudRoot);
            _root.SizeChanged += delegate { if (_isMiniMode) UpdateMiniResponsiveLayout(); };

            _miniFeedbackPill = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 38, 0, 0),
                Height = 28,
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(Color.FromArgb(228, 13, 19, 29)),
                BorderBrush = Liquid.Rim,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(11, 0, 12, 0),
                Opacity = 0,
                IsHitTestVisible = false
            };
            _miniFeedbackContent = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            _miniFeedbackPill.Child = _miniFeedbackContent;
            _root.Children.Add(_miniFeedbackPill);

            _miniFeedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(950) };
            _miniFeedbackTimer.Tick += delegate
            {
                _miniFeedbackTimer.Stop();
                _miniFeedbackPill.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = _easeIn });
            };

            _miniLeaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(360) };
            _miniLeaveTimer.Tick += delegate
            {
                _miniLeaveTimer.Stop();
                if (!_isMiniMode) return;
                if (IsMouseOver || _miniDraggingSeek || _miniVolSlider.IsMouseCaptureWithin || pendingEpisode != null) return;
                if (_mpv.IsReady && _lastPausedState != true) SetUiVisible(false);
            };
        }

        private static Button MakeMiniIconBtn(string iconName, double size, double iconSize, Brush fg, string tooltip, bool dangerHover = false)
        {
            var btn = new Button
            {
                Content = CinemaTheme.MakeIcon(iconName, iconSize, fg),
                Width = size,
                Height = size,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = tooltip,
                Template = CinemaTheme.RoundedButtonTemplate(size / 2.0)
            };
            Brush hoverBg = dangerHover
                ? (Brush)new SolidColorBrush(Color.FromArgb(190, 196, 43, 53))
                : new SolidColorBrush(Color.FromArgb(52, 255, 255, 255));
            btn.MouseEnter += delegate { btn.Background = hoverBg; };
            btn.MouseLeave += delegate { btn.Background = Brushes.Transparent; };
            Liquid.Press(btn);
            return btn;
        }

        private Button MakeMiniSeekBtn(string label, double deltaSec)
        {
            var txt = new TextBlock
            {
                Text = label,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = CinemaTheme.MutedBrush
            };
            var btn = new Button
            {
                Content = txt,
                Height = 24,
                Padding = new Thickness(5, 0, 5, 0),
                Margin = new Thickness(1, 0, 1, 0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = deltaSec < 0 ? "快退 10 秒 (←)" : "快进 10 秒 (→)",
                Template = CinemaTheme.RoundedButtonTemplate(12)
            };
            btn.MouseEnter += delegate
            {
                btn.Background = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255));
                txt.Foreground = CinemaTheme.Accent2Brush;
            };
            btn.MouseLeave += delegate
            {
                btn.Background = Brushes.Transparent;
                txt.Foreground = CinemaTheme.MutedBrush;
            };
            btn.Click += delegate { SeekWithFeedback(deltaSec); };
            return btn;
        }

        public void SetMiniMode(bool enabled, MiniPlayerWindow miniHost)
        {
            CancelPendingSurfaceGestures();
            _isMiniMode = enabled;
            _miniHost = enabled ? miniHost : null;
            _miniPointerDown = false;
            _miniDragged = false;
            _miniDraggingSeek = false;
            _miniAspectApplied = false;
            _miniLeaveTimer.Stop();
            if (_fullLeaveTimer != null) _fullLeaveTimer.Stop();
            _wasOverBottomBar = false;
            _leftBottomBarAtMs = 0;
            UpdateSideSeekHudLayout(enabled);

            if (enabled)
            {
                ClosePopups();
                SetStatsVisible(false);
                HideVolumePanel();
                SetPausePanel(false);
                _seekTooltip.Visibility = Visibility.Collapsed;

                _topBar.Visibility = Visibility.Collapsed;
                _bottomArea.Visibility = Visibility.Collapsed;
                _miniFrameBorder.Visibility = Visibility.Visible;
                _miniHudRoot.Visibility = Visibility.Visible;

                _volHud.Margin = new Thickness(0, 38, 0, 0);
                _toastPill.Margin = new Thickness(10, 0, 0, 62);
                _loadingOverlay.VerticalAlignment = VerticalAlignment.Center;
                _loadingOverlay.Margin = new Thickness(0);
                _loadingOverlay.Padding = new Thickness(12, 6, 14, 6);
                _centerBadge.BeginAnimation(UIElement.OpacityProperty, null);
                _centerBadge.Opacity = 0;
                _errorOverlay.Padding = new Thickness(16, 14, 16, 14);

                SyncMiniMetadata();
                SyncMiniPlayIcon(_lastPausedState == true);
                SyncMiniVolumeControls();
                UpdateMiniPinVisual();
                UpdateMiniResponsiveLayout();
                SyncMiniTimeline(_lastTimePos, _mpv.IsReady ? _mpv.GetCacheEnd() : 0);

                _uiVisible = false;
                _miniUiVisible = false;
                SetUiVisible(true);
                _hideTimer.Interval = TimeSpan.FromSeconds(2.2);
                _hideTimer.Stop();
                _hideTimer.Start();
            }
            else
            {
                _miniFrameBorder.Visibility = Visibility.Collapsed;
                _miniHudRoot.Visibility = Visibility.Collapsed;
                _topBar.Visibility = Visibility.Visible;
                _bottomArea.Visibility = Visibility.Visible;

                _volHud.Margin = new Thickness(0, 76, 0, 0);
                _toastPill.Margin = new Thickness(34, 0, 0, 159);
                _loadingOverlay.VerticalAlignment = VerticalAlignment.Center;
                _loadingOverlay.Margin = new Thickness(0);
                _loadingOverlay.Padding = new Thickness(18, 10, 20, 10);
                _miniFeedbackTimer.Stop();
                _miniFeedbackPill.BeginAnimation(UIElement.OpacityProperty, null);
                _miniFeedbackPill.Opacity = 0;
                _errorOverlay.Padding = new Thickness(28, 24, 28, 24);
                Cursor = Cursors.Arrow;

                _hideTimer.Interval = TimeSpan.FromSeconds(2.0);
                _uiVisible = false;
                SetUiVisible(true);
                _hideTimer.Stop();
                _hideTimer.Start();
            }
        }

        private void UpdateMiniPinVisual()
        {
            if (_miniPinBtn == null) return;
            bool pinned = _miniHost == null || _miniHost.IsPinned;
            _miniPinBtn.Content = CinemaTheme.MakeIcon("pin", 13, pinned ? CinemaTheme.Accent2Brush : CinemaTheme.MutedBrush);
            _miniPinBtn.ToolTip = pinned ? "取消置顶（当前已置顶）" : "置顶小窗";
        }

        private void SyncMiniMetadata()
        {
            if (_miniTitleText == null) return;
            string title = _titleText.Text ?? "";
            string ep = _epText.Text ?? "";
            _miniTitleText.Text = string.IsNullOrWhiteSpace(ep) ? title : (title + "  ·  " + ep.Replace("  ·  ", " "));
            bool isMultiEp = _item != null && _item.Kind == "tv" && _item.Files.Count > 1;
            _miniPrevBtn.Visibility = isMultiEp && GetAdjacentEpisode(-1) != null ? Visibility.Visible : Visibility.Collapsed;
            _miniNextBtn.Visibility = isMultiEp && GetAdjacentEpisode(1) != null ? Visibility.Visible : Visibility.Collapsed;
            _miniSeekPlayed.Width = 0;
            _miniSeekBuffered.Width = 0;
            _miniSeekKnob.Margin = new Thickness(0);
            _miniTimeText.Text = "00:00 / 00:00";
            _miniAspectApplied = false;
        }

        private void SyncMiniPlayIcon(bool paused)
        {
            if (_miniPlayBtn == null) return;
            _miniPlayBtn.Content = CinemaTheme.MakeIcon(paused ? "play" : "pause", 14, CinemaTheme.BgBrush);
        }

        private void UpdateMiniResponsiveLayout()
        {
            if (_miniRwBtn == null || _miniFfBtn == null || _miniVolSlider == null) return;
            double w = _root.ActualWidth > 0 ? _root.ActualWidth : Width;
            bool showSeekSteps = w >= 400;
            _miniRwBtn.Visibility = showSeekSteps ? Visibility.Visible : Visibility.Collapsed;
            _miniFfBtn.Visibility = showSeekSteps ? Visibility.Visible : Visibility.Collapsed;
            _miniVolSlider.Width = w < 380 ? 46 : 58;
        }

        private void SyncMiniVolumeControls()
        {
            if (_miniMuteBtn == null || _miniVolSlider == null) return;
            bool isOff = _muted || _volume <= 0.1;
            _miniMuteBtn.Content = CinemaTheme.MakeIcon(isOff ? "volumeOff" : "volume", 14, CinemaTheme.TextBrush);
            if (!_syncingMiniVol)
            {
                _syncingMiniVol = true;
                try { _miniVolSlider.Value = _volume; }
                finally { _syncingMiniVol = false; }
            }
        }

        private void SyncMiniAspectIfNeeded()
        {
            if (!_isMiniMode || _miniHost == null || _miniAspectApplied || !_mpv.IsReady) return;
            double aspect = _mpv.GetVideoAspectRatio();
            _miniAspectApplied = true;
            _miniHost.UpdateAspectRatio(aspect, true);
        }

        private void SyncMiniTimeline(double pos, double cache)
        {
            if (!_isMiniMode || _miniTimeText == null) return;
            double displayPos = _miniDraggingSeek ? _miniDragSeekTime : pos;
            double w = _root.ActualWidth > 0 ? _root.ActualWidth : Width;
            bool compact = w > 0 && w < 445;
            _miniTimeText.Text = compact ? FmtTime(displayPos) : (FmtTime(displayPos) + " / " + FmtTime(_lastDuration));
            double trackW = _miniSeekHitArea.ActualWidth;
            if (trackW > 0 && _lastDuration > 0)
            {
                double pct = Math.Max(0, Math.Min(1, displayPos / _lastDuration));
                double bufPct = Math.Max(0, Math.Min(1, cache / _lastDuration));
                _miniSeekPlayed.Width = trackW * pct;
                _miniSeekBuffered.Width = trackW * bufPct;
                _miniSeekKnob.Margin = new Thickness(Math.Max(0, Math.Min(trackW - 11, trackW * pct - 5.5)), 0, 0, 0);
            }
        }

        private double MiniTimeFromMouseX(MouseEventArgs e)
        {
            double w = _miniSeekHitArea.ActualWidth;
            if (w <= 0 || _lastDuration <= 0) return 0;
            double x = Math.Max(0, Math.Min(w, e.GetPosition(_miniSeekHitArea).X));
            return (x / w) * _lastDuration;
        }

        private void OnMiniSeekMouseDown(object sender, MouseButtonEventArgs e)
        {
            CancelNext();
            e.Handled = true;
            _miniDraggingSeek = true;
            _miniSeekHitArea.CaptureMouse();
            _miniDragSeekTime = MiniTimeFromMouseX(e);
            SyncMiniTimeline(_miniDragSeekTime, _mpv.IsReady ? _mpv.GetCacheEnd() : 0);
        }

        private void OnMiniSeekMouseMove(object sender, MouseEventArgs e)
        {
            if (!_miniDraggingSeek || _lastDuration <= 0) return;
            _miniDragSeekTime = MiniTimeFromMouseX(e);
            SyncMiniTimeline(_miniDragSeekTime, _mpv.IsReady ? _mpv.GetCacheEnd() : 0);
        }

        private void OnMiniSeekMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_miniDraggingSeek) return;
            e.Handled = true;
            _miniDraggingSeek = false;
            _miniSeekHitArea.ReleaseMouseCapture();
            double t = MiniTimeFromMouseX(e);
            metrics.Seek(NowMs());
            _mpv.SeekAbsolute(t);
            if (!_miniSeekHitArea.IsMouseOver) _miniSeekKnob.Opacity = 0;
            WakeUi();
        }

        private bool IsOverMiniInteractiveControl()
        {
            return (_miniTopActions != null && _miniTopActions.IsMouseOver)
                || (_miniTransportRow != null && _miniTransportRow.IsMouseOver)
                || (_miniSeekHitArea != null && _miniSeekHitArea.IsMouseOver)
                || (_miniVolRow != null && _miniVolRow.IsMouseOver)
                || (nextPanel != null && nextPanel.IsMouseOver)
                || (_errorOverlay != null && _errorOverlay.Visibility == Visibility.Visible && _errorOverlay.IsMouseOver);
        }

        private static Cursor CursorForHitTest(int ht)
        {
            switch (ht)
            {
                case MiniPlayerWindow.HTLEFT:
                case MiniPlayerWindow.HTRIGHT:
                    return Cursors.SizeWE;
                case MiniPlayerWindow.HTTOP:
                case MiniPlayerWindow.HTBOTTOM:
                    return Cursors.SizeNS;
                case MiniPlayerWindow.HTTOPLEFT:
                case MiniPlayerWindow.HTBOTTOMRIGHT:
                    return Cursors.SizeNWSE;
                case MiniPlayerWindow.HTTOPRIGHT:
                case MiniPlayerWindow.HTBOTTOMLEFT:
                    return Cursors.SizeNESW;
                default:
                    return Cursors.Arrow;
            }
        }

        private void OnMiniRootMouseMove(MouseEventArgs e)
        {
            _miniLeaveTimer.Stop();
            WakeUi();
            if (_miniHost == null) return;

            Point p = e.GetPosition(_root);
            if (_miniPointerDown && e.LeftButton == MouseButtonState.Pressed)
            {
                double dx = p.X - _miniDownPos.X;
                double dy = p.Y - _miniDownPos.Y;
                if (dx * dx + dy * dy >= 16.0)
                {
                    _miniPointerDown = false;
                    _miniDragged = true;
                    CancelPendingSurfaceGestures();
                    if (_root.IsMouseCaptured) _root.ReleaseMouseCapture();
                    _miniHost.BeginNativeMove();
                    return;
                }
            }

            if (IsOverMiniInteractiveControl())
            {
                Cursor = Cursors.Arrow;
                return;
            }
            int ht = MiniPlayerWindow.HitTestBorder(p.X, p.Y, _root.ActualWidth, _root.ActualHeight, 7.0);
            Cursor = CursorForHitTest(ht);
        }

        private void OnMiniRootMouseDown(MouseButtonEventArgs e)
        {
            if (_miniHost == null) return;
            Point p = e.GetPosition(_root);

            if (IsOverMiniInteractiveControl()) return;

            int ht = MiniPlayerWindow.HitTestBorder(p.X, p.Y, _root.ActualWidth, _root.ActualHeight, 7.0);
            if (ht != MiniPlayerWindow.HTCLIENT)
            {
                e.Handled = true;
                _miniPointerDown = false;
                _miniDragged = false;
                CancelPendingSurfaceGestures();
                _miniHost.BeginNativeResize(ht);
                return;
            }

            _miniDownPos = p;
            _miniPointerDown = true;
            _miniDragged = false;
            NotifySurfacePointerDown(p);
            _root.CaptureMouse();
            e.Handled = true;
        }

        private void OnMiniRootMouseUp(MouseButtonEventArgs e)
        {
            if (_root.IsMouseCaptured) _root.ReleaseMouseCapture();
            if (!_miniPointerDown)
            {
                _miniDragged = false;
                return;
            }
            _miniPointerDown = false;
            if (_miniDragged)
            {
                _miniDragged = false;
                return;
            }

            HandleSurfaceClick(e.GetPosition(_root));
        }

        private void OnMiniRootMouseLeave()
        {
            if (!_isMiniMode) return;
            Cursor = Cursors.Arrow;
            _miniLeaveTimer.Stop();
            _miniLeaveTimer.Start();
        }

        private bool IsMiniControlHovered()
        {
            return (_miniTopActions != null && _miniTopActions.IsMouseOver)
                || (_miniBottomBar != null && _miniBottomBar.IsMouseOver)
                || (_miniVolSlider != null && _miniVolSlider.IsMouseCaptureWithin)
                || _miniDraggingSeek;
        }

        private void ShowMiniFeedback(string iconName, string label)
        {
            if (_miniFeedbackPill == null) return;
            // When the center play/pause pill is already visible, the gold play/pause button
            // switches icon directly in place, so skip redundant play/pause toast clutter.
            if (_miniUiVisible && (label == "已暂停" || label == "继续播放")) return;

            _miniFeedbackContent.Children.Clear();
            _miniFeedbackContent.Children.Add(CinemaTheme.MakeIcon(iconName, 13, CinemaTheme.Accent2Brush));
            if (!string.IsNullOrEmpty(label))
            {
                _miniFeedbackContent.Children.Add(new TextBlock
                {
                    Text = label,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = CinemaTheme.TextBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(6, 0, 0, 0)
                });
            }
            _miniFeedbackPill.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.98, TimeSpan.FromMilliseconds(110)) { EasingFunction = _easeOut });
            _miniFeedbackTimer.Stop();
            _miniFeedbackTimer.Start();
        }

        private void SetMiniHudVisible(bool visible)
        {
            if (_miniUiVisible == visible) return;
            _miniUiVisible = visible;
            _miniHudRoot.IsHitTestVisible = visible;
            var dur = Liquid.Duration(visible ? Liquid.EnterMs : 200);
            var ease = visible ? _easeOut : _easeIn;
            _miniHudRoot.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(visible ? 1.0 : 0.0, dur) { EasingFunction = ease });
        }
    }
}
