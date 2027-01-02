using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Rialto
{
    /// <summary>
    /// Borderless transparent WPF overlay floating directly over the Win32 libmpv surface.
    /// Avoids WPF HwndHost airspace limitations while providing 60fps frosted glass controls.
    /// </summary>
    public partial class PlayerOverlayWindow : Window
    {
        private readonly MainWindow _mainOwner;
        private readonly AppStore _store;
        private readonly QuarkClient _quark;
        private readonly Netdisk115Client _net115;
        private readonly MpvVideoHost _mpv;
        private readonly Action _onCloseRequested;
        private readonly Action _onToggleFullscreen;
        private readonly Func<bool> _isFullscreen;
        private readonly Action _onToggleMiniMode;
        private readonly Action _onCenterDoubleClick;

        private MediaItem _item;
        private MediaFile _file;
        private PlayStreamInfo _streamInfo;
        private VideoVariant _currentVariant;
        private List<SubtitleTrack> _cloudSubs = new List<SubtitleTrack>();
        private string _activeExternalSubPath = "";
        private string _activeExternalSubTitle = "";
        private string _activeCloudSubFid = "";
        private bool _subEnabled = true;
        private double _subScale = 1.0;
        private double _subDelay = 0.0;
        private double _speed = 1.0;
        private double _volume = 100.0;
        private bool _muted = false;
        private double _vidBrightness = 0.0;
        private double _vidContrast = 0.0;
        private double _vidSaturation = 0.0;
        private double _vidGamma = 0.0;
        private string _aspectMode = "auto";
        private bool _hwdecEnabled = true;
        private bool _statsVisible = false;
        private int _statsPollCounter = 0;
        private bool _reattachSubPending = false;
        private int _loadGeneration = 0;
        private int _subGeneration = 0;
        private bool _isLoadingMedia = false;
        private bool? _lastPausedState = null;
        private long _lastTrackCount = -1;
        private readonly List<Ellipse> _loadingDots = new List<Ellipse>();
        private readonly Dictionary<string, object> _pendingPrefs = new Dictionary<string, object>();
        private readonly DispatcherTimer _prefSaveTimer;

        // UI elements
        private readonly Grid _root;
        private readonly Border _topBar;
        private readonly TranslateTransform _topBarTx;
        private readonly Grid _bottomArea;
        private readonly Grid _bottomBar;
        private readonly TranslateTransform _bottomBarTx;
        private readonly TextBlock _titleText;
        private readonly TextBlock _epText;
        private readonly TextBlock _resBadge;
        private readonly TextBlock _clockText;
        private readonly Button _infoToggleBtn;
        private readonly Button _epToggleBtn;
        private readonly Grid _statsCard;
        private readonly TextBlock _statsBodyText;
        private readonly Border _toastPill;
        private readonly TranslateTransform _toastTx;
        private readonly TextBlock _toastText;
        private readonly Border _loadingOverlay;
        private readonly TextBlock _loadingText;
        private readonly Border _errorOverlay;
        private readonly TextBlock _errorText;

        // Center / side micro-interaction badges
        private readonly Border _centerBadge;
        private readonly ScaleTransform _centerBadgeScale;
        private readonly StackPanel _centerBadgeContent;
        private readonly Border _volHud;
        private readonly Border _volHudFill;
        private readonly TextBlock _volHudText;
        private readonly DispatcherTimer _volHudTimer;

        private readonly Grid _seekHitArea;
        private readonly Border _seekTrack;
        private readonly Border _seekBuffered;
        private readonly Border _seekPlayed;
        private readonly Ellipse _seekKnob;
        private readonly ScrollViewer _menuScroll;
        private readonly TranslateTransform _previewMarker = new TranslateTransform();
        private readonly Border _seekTooltip;
        private readonly TextBlock _seekTooltipText;

        private readonly Button _playBtn;
        private readonly Button _prevBtn;
        private readonly Button _nextBtn;
        private readonly Button _muteBtn;
        private readonly Slider _volSlider;
        private readonly TextBlock _timeText;
        private readonly TextBlock _remainText;
        private readonly Button _speedBtn;
        private readonly Button _audioBtn;
        private readonly Button _subBtn;
        private readonly Button _qualityBtn;
        private readonly Button _settingsBtn;
        private readonly Button _miniBtn;
        private readonly Button _fsBtn;

        private readonly Border _popupBackdrop;
        private readonly Grid _popupContainer;
        private readonly TranslateTransform _popupTx;
        private readonly ScaleTransform _popupScale;
        private readonly StackPanel _popupContent;
        private readonly Grid _episodeDrawer;
        private readonly TranslateTransform _drawerTx;
        private readonly System.Windows.Controls.Primitives.UniformGrid _seasonBar;
        private readonly ScrollViewer _drawerScroll;
        private readonly System.Windows.Controls.Primitives.UniformGrid _episodeGrid;

        private readonly CubicEase _easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        private readonly CubicEase _easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };

        private readonly DispatcherTimer _pollTimer;
        private readonly DispatcherTimer _hideTimer;
        private readonly DispatcherTimer _fullLeaveTimer;
        private readonly DispatcherTimer _toastTimer;
        private bool _wasOverBottomBar;
        private long _leftBottomBarAtMs;

        private bool _isDraggingSeek;
        private double _dragSeekTime;
        private double _lastDuration;
        private double _lastTimePos;
        private long _lastProgressSaveMs;
        private string _openPopup = ""; // quality | sub | speed | audio
        private bool _episodeDrawerOpen;
        private int _activeSeason = 1;
        private bool _uiVisible = true;
        private bool _eofHandled;
        private int _autoRecoverCount;
        private long _autoRecoverWindowStartMs;
        private bool _allowTrueClose;

        public void AllowTrueClose()
        {
            _allowTrueClose = true;
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (!_allowTrueClose)
            {
                e.Cancel = true;
                ClosePlayer();
                return;
            }
            FlushPendingPrefs();
            base.OnClosing(e);
        }

        public PlayerOverlayWindow(
            Window owner,
            AppStore store,
            QuarkClient quark,
            MpvVideoHost mpv,
            Action onCloseRequested,
            Action onToggleFullscreen,
            Func<bool> isFullscreen,
            Netdisk115Client net115 = null,
            Action onToggleMiniMode = null,
            Action onCenterDoubleClick = null)
        {
            Owner = owner;
            _mainOwner = owner as MainWindow;
            _store = store;
            _quark = quark;
            _net115 = net115;
            _mpv = mpv;
            _onCloseRequested = onCloseRequested;
            _onToggleFullscreen = onToggleFullscreen;
            _isFullscreen = isFullscreen;
            _onToggleMiniMode = onToggleMiniMode;
            _onCenterDoubleClick = onCenterDoubleClick;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            AllowDrop = true;
            FontFamily = CinemaTheme.UiFont;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);

            _volume = _store.GetPrefDouble("volume", 100.0);
            _speed = _store.GetPrefDouble("speed", 1.0);
            _subScale = _store.GetPrefDouble("subScale", 1.0);
            _vidBrightness = _store.GetPrefDouble("videoBrightness", 0.0);
            _vidContrast = _store.GetPrefDouble("videoContrast", 0.0);
            _vidSaturation = _store.GetPrefDouble("videoSaturation", 0.0);
            _vidGamma = _store.GetPrefDouble("videoGamma", 0.0);
            _aspectMode = _store.GetPrefStr("aspectMode", "auto");
            _hwdecEnabled = _store.GetPrefDouble("hwdecEnabled", 1.0) >= 0.5;

            // Root with 1/255 alpha catches mouse movement, clicks, wheel, and drag-drop everywhere over the video!
            _root = new Grid
            {
                Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
                ClipToBounds = true
            };
            Content = _root;
            Liquid.ScrollStyle(_root);

            /* ---------------- TOP BAR ---------------- */
            _topBarTx = new TranslateTransform(0, 0);
            _topBar = new Border
            {
                VerticalAlignment = VerticalAlignment.Top,
                Padding = new Thickness(32, 22, 32, 48),
                RenderTransform = _topBarTx,
                Background = new LinearGradientBrush(
                    Color.FromArgb(228, 0, 0, 0),
                    Color.FromArgb(0, 0, 0, 0),
                    90)
            };
            var topGrid = new Grid();
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var backBtn = CinemaTheme.CreateGlassButton("返回", "back", 36, 13);
            backBtn.ToolTip = "返回片库 (Esc)";
            backBtn.Click += delegate { ClosePlayer(); };
            Grid.SetColumn(backBtn, 0);
            topGrid.Children.Add(backBtn);

            var titleStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14, 0, 16, 0)
            };
            _titleText = new TextBlock
            {
                FontSize = 17.5,
                FontWeight = FontWeights.Bold,
                Foreground = CinemaTheme.TextBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 560,
                VerticalAlignment = VerticalAlignment.Center
            };
            _epText = new TextBlock
            {
                FontSize = 14,
                Foreground = CinemaTheme.Accent2Brush,
                Margin = new Thickness(10, 1, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            titleStack.Children.Add(_titleText);
            titleStack.Children.Add(_epText);
            Grid.SetColumn(titleStack, 1);
            topGrid.Children.Add(titleStack);

            var topRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var resBadgeBorder = new Border
            {
                CornerRadius = new CornerRadius(16),
                Background = Liquid.Glass,
                BorderBrush = Liquid.Rim,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _resBadge = new TextBlock
            {
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                Foreground = CinemaTheme.Accent2Brush,
                Text = "准备中"
            };
            resBadgeBorder.Child = _resBadge;
            resBadgeBorder.Cursor = Cursors.Hand;
            resBadgeBorder.ToolTip = "点击查看播放诊断与实时码率 (快捷键 I)";
            resBadgeBorder.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                ToggleStatsOverlay();
            };
            topRight.Children.Add(resBadgeBorder);

            // Subtle cinema wall clock
            var clockBorder = new Border
            {
                CornerRadius = new CornerRadius(16),
                Background = Liquid.Glass,
                BorderBrush = Liquid.Rim,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(9, 4, 9, 4),
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _clockText = new TextBlock
            {
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = CinemaTheme.MutedBrush,
                Text = DateTime.Now.ToString("HH:mm")
            };
            clockBorder.Child = _clockText;
            topRight.Children.Add(clockBorder);

            _infoToggleBtn = CinemaTheme.CreateGlassButton("信息", "info", 34, 12.5);
            _infoToggleBtn.Margin = new Thickness(0, 0, 8, 0);
            _infoToggleBtn.Focusable = false;
            _infoToggleBtn.ToolTip = "播放诊断与实时码率 (I)";
            _infoToggleBtn.Click += delegate { ToggleStatsOverlay(); };
            topRight.Children.Add(_infoToggleBtn);

            _epToggleBtn = CinemaTheme.CreateGlassButton("选集", "list", 34, 13);
            _epToggleBtn.Focusable = false;
            _epToggleBtn.Visibility = Visibility.Collapsed;
            _epToggleBtn.Click += delegate { ToggleEpisodeDrawer(); };
            topRight.Children.Add(_epToggleBtn);

            Grid.SetColumn(topRight, 2);
            topGrid.Children.Add(topRight);
            _topBar.Child = topGrid;
            _root.Children.Add(_topBar);

            /* ---------------- LIVE VIDEO STATS / BITRATE HUD ---------------- */
            var statsSurface = new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(238, 20, 20, 20)),
                BorderBrush = CinemaTheme.LineStrongBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16, 12, 16, 12)
            };
            var statsStack = new StackPanel();
            var statsHead = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            statsHead.Children.Add(new TextBlock
            {
                Text = "播放诊断    ·    I",
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = CinemaTheme.Accent2Brush,
                VerticalAlignment = VerticalAlignment.Center
            });
            diagState=Liquid.Text("起播中",12,Brushes.LightSteelBlue,FontWeights.Normal);
            diagState.HorizontalAlignment=HorizontalAlignment.Right;
            diagState.Margin=new Thickness(0,0,38,0);
            statsHead.Children.Add(diagState);
            var statsClose = CinemaTheme.CreateIconButton("close", 24, 12);
            statsClose.HorizontalAlignment = HorizontalAlignment.Right;
            statsClose.Click += delegate { SetStatsVisible(false); };
            statsHead.Children.Add(statsClose);
            statsStack.Children.Add(statsHead);
            statsStack.Children.Add(new Border { Height = 1, Background = CinemaTheme.LineBrush, Margin = new Thickness(0, 0, 0, 8) });
            _statsBodyText = new TextBlock
            {
                FontFamily = new FontFamily("Consolas, Noto Sans SC, Microsoft YaHei UI"),
                FontSize = 12,
                LineHeight = 20,
                Foreground = CinemaTheme.TextBrush,
                TextWrapping = TextWrapping.Wrap,
                Text = "正在读取媒体流参数…"
            };
            statsSurface.Background=Liquid.Panel;
            statsSurface.CornerRadius=new CornerRadius(20);
            statsSurface.BorderBrush=Liquid.Rim;
            BuildDiagnostics(statsSurface,statsStack);
            _statsCard = WrapCrispShadowCard(statsSurface, 22, 6, 0.62);
            _statsCard.HorizontalAlignment = HorizontalAlignment.Right;
            _statsCard.VerticalAlignment = VerticalAlignment.Top;
            _statsCard.Margin = new Thickness(10, 78, 26, 151);
            _statsCard.Width = 407;
            _statsCard.Visibility = Visibility.Collapsed;
            _root.Children.Add(_statsCard);

            /* ---------------- LOADING & ERROR OVERLAYS ---------------- */
            _loadingOverlay = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(24),
                IsHitTestVisible = false,
                Background = Liquid.Fade(45,"#DC263344","#E5101722"),
                BorderBrush = CinemaTheme.LineStrongBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(18, 10, 20, 10),
                Visibility = Visibility.Collapsed
            };
            var loadStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            // 3 pulsing amber wave dots (animations started in ShowLoading and stopped in HideLoading)
            var dotsWrap = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
            for (int di = 0; di < 3; di++)
            {
                var dot = new Ellipse
                {
                    Width = 6, Height = 6, Fill = CinemaTheme.AccentBrush,
                    Margin = new Thickness(di == 0 ? 0 : 5, 0, 0, 0),
                    Opacity = 0.35
                };
                _loadingDots.Add(dot);
                dotsWrap.Children.Add(dot);
            }
            _loadingText = new TextBlock { Text = "正在缓冲视频流…", FontSize = 13, Foreground = CinemaTheme.TextBrush, FontWeight = FontWeights.SemiBold };
            loadStack.Children.Add(dotsWrap);
            loadStack.Children.Add(_loadingText);
            _loadingOverlay.Child = loadStack;
            _root.Children.Add(_loadingOverlay);

            /* ---------------- CENTER INTERACTION FEEDBACK BADGE ---------------- */
            _centerBadgeScale = new ScaleTransform(0.85, 0.85);
            _centerBadge = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                MinWidth = 86,
                Height = 86,
                CornerRadius = new CornerRadius(43),
                Background = new SolidColorBrush(Color.FromArgb(224, 20, 20, 20)),
                BorderBrush = CinemaTheme.LineStrongBrush,
                BorderThickness = new Thickness(1.2),
                Padding = new Thickness(20, 0, 20, 0),
                Opacity = 0,
                IsHitTestVisible = false,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = _centerBadgeScale
            };
            _centerBadgeContent = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _centerBadge.Child = _centerBadgeContent;
            _root.Children.Add(_centerBadge);

            /* ---------------- TOP-CENTER VOLUME HUD CAPSULE ---------------- */
            _volHud = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 76, 0, 0),
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(238, 20, 20, 20)),
                BorderBrush = CinemaTheme.LineStrongBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16, 9, 16, 9),
                Opacity = 0,
                IsHitTestVisible = false
            };
            var volHudRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var volHudIcon = CinemaTheme.MakeIcon("volume", 16, CinemaTheme.AccentBrush);
            volHudIcon.Margin = new Thickness(0, 0, 10, 0);
            volHudRow.Children.Add(volHudIcon);
            var volHudTrack = new Border
            {
                Width = 110,
                Height = 5,
                CornerRadius = new CornerRadius(2.5),
                Background = new SolidColorBrush(Color.FromArgb(55, 255, 255, 255)),
                VerticalAlignment = VerticalAlignment.Center
            };
            _volHudFill = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = 110,
                Height = 5,
                CornerRadius = new CornerRadius(2.5),
                Background = CinemaTheme.AccentBrush
            };
            volHudTrack.Child = _volHudFill;
            volHudRow.Children.Add(volHudTrack);
            _volHudText = new TextBlock
            {
                Text = "100%",
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = CinemaTheme.TextBrush,
                Margin = new Thickness(10, 0, 0, 0),
                MinWidth = 36
            };
            volHudRow.Children.Add(_volHudText);
            _volHud.Child = volHudRow;
            _root.Children.Add(_volHud);

            _errorOverlay = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Color.FromArgb(245, 24, 24, 24)),
                BorderBrush = CinemaTheme.LineStrongBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(28, 24, 28, 24),
                MaxWidth = 440,
                Visibility = Visibility.Collapsed
            };
            var errStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            errStack.Children.Add(new TextBlock
            {
                Text = "播放遇到问题",
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = CinemaTheme.TextBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 8)
            });
            _errorText = new TextBlock
            {
                Text = "",
                FontSize = 13.5,
                Foreground = CinemaTheme.MutedBrush,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 0, 0, 18)
            };
            errStack.Children.Add(_errorText);
            var errBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            var retryBtn = CinemaTheme.CreateIvoryButton("重新加载", "refresh", 38, 13.5);
            retryBtn.Click += delegate { _autoRecoverCount = 0; ReloadCurrentAsync(true, _lastTimePos > 2 ? (double?)_lastTimePos : null); };
            errBtns.Children.Add(retryBtn);
            var switchResBtn = CinemaTheme.CreateGlassButton("切换清晰度", null, 38, 13.5);
            switchResBtn.Margin = new Thickness(10, 0, 0, 0);
            switchResBtn.Click += delegate
            {
                _errorOverlay.Visibility = Visibility.Collapsed;
                OpenPopup("quality");
            };
            errBtns.Children.Add(switchResBtn);
            errStack.Children.Add(errBtns);
            _errorOverlay.Child = errStack;
            _root.Children.Add(_errorOverlay);

            /* ---------------- CORNER STATUS TOAST ---------------- */
            _toastTx = new TranslateTransform(0, 10);
            _toastPill = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(34, 0, 0, 159),
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(Color.FromArgb(242, 24, 24, 24)),
                BorderBrush = CinemaTheme.LineStrongBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 8, 14, 8),
                Opacity = 0,
                RenderTransform = _toastTx,
                IsHitTestVisible = false
            };
            _toastText = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = CinemaTheme.TextBrush };
            _toastPill.Child = _toastText;
            _root.Children.Add(_toastPill);

            /* ---------------- NETFLIX FULL-WIDTH CINEMA BOTTOM SCRIM ---------------- */
            _bottomBarTx = new TranslateTransform(0, 0);
            _bottomArea = new Grid
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                RenderTransform = _bottomBarTx
            };
            _bottomArea.Children.Add(new Border
            {
                Height = 185,
                VerticalAlignment = VerticalAlignment.Bottom,
                IsHitTestVisible = false,
                Background = new LinearGradientBrush(
                    new GradientStopCollection
                    {
                        new GradientStop(Color.FromArgb(0, 0, 0, 0), 0),
                        new GradientStop(Color.FromArgb(62, 0, 0, 0), 0.45),
                        new GradientStop(Color.FromArgb(135, 0, 0, 0), 1)
                    }, 90)
            });

            var bottomBarSurface = new Border
            {
                CornerRadius=new CornerRadius(22),Padding=new Thickness(24,8,24,7),
                Margin=new Thickness(20,0,20,20),MaxWidth=1280,
                Background=Liquid.Fade(45,"#D9283342","#DC131D29","#DC0B111B","#D01B2633"),
                BorderBrush=Liquid.Rim,BorderThickness=new Thickness(1)
            };
            var botStack = new StackPanel();

            // Iconic Champagne Timeline Scrubber with hover tooltip
            _seekHitArea = new Grid { Height = 26, Background = Brushes.Transparent, Cursor = Cursors.Hand };
            _seekTrack = new Border
            {
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(Color.FromArgb(80, 255, 255, 255)),
                VerticalAlignment = VerticalAlignment.Center
            };
            _seekBuffered = new Border
            {
                Height = 4,
                Width = 0,
                CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(Color.FromArgb(168, 174, 208, 245)),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
            _seekPlayed = new Border
            {
                Height = 4,
                Width = 0,
                CornerRadius = new CornerRadius(2),
                Background = Liquid.Gold,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
            _seekKnob = new Ellipse
            {
                Width = 15,
                Height = 15,
                Fill = CinemaTheme.AccentBrush,
                Stroke = CinemaTheme.TextBrush,
                StrokeThickness = 1.5,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0,
                IsHitTestVisible = false
            };
            _seekTooltip = new Border
            {
                CornerRadius = new CornerRadius(14), Background = Liquid.Fade(60,"#EF253349","#F218202E"),
                BorderBrush = CinemaTheme.LineStrongBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(9, 4, 9, 4),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                RenderTransform = new TranslateTransform(),
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            _seekTooltipText = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = CinemaTheme.Accent2Brush };
            _seekTooltip.Child = _seekTooltipText;

            _seekHitArea.Children.Add(_seekTrack);
            _seekHitArea.Children.Add(_seekBuffered);
            _seekHitArea.Children.Add(_seekPlayed);
            _seekHitArea.Children.Add(_seekKnob);
            var marker = new Border {
                Width = 2, Height = 16, CornerRadius = new CornerRadius(1),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false, Background = Brushes.White, RenderTransform = _previewMarker
            };
            marker.SetBinding(UIElement.VisibilityProperty, new System.Windows.Data.Binding("Visibility") { Source = _seekTooltip });
            _seekHitArea.Children.Add(marker);
            

            foreach (var rail in new[] { _seekTrack, _seekBuffered, _seekPlayed })
            {
                rail.RenderTransformOrigin = new Point(.5, .5);
                rail.RenderTransform = _railScale;
                rail.IsHitTestVisible = false;
            }
            _seekHitArea.MouseEnter += delegate { SetSeekHover(true); };
            _seekHitArea.MouseLeave += delegate { if (!_isDraggingSeek) SetSeekHover(false); };
            _seekHitArea.MouseLeftButtonDown += OnSeekMouseDown;
            _seekHitArea.MouseMove += OnSeekMouseMove;
            _seekHitArea.MouseLeftButtonUp += OnSeekMouseUp;
            _seekHitArea.LostMouseCapture += OnSeekLostMouseCapture;

            botStack.Children.Add(_seekHitArea);

            // Controls row
            var ctrlGrid = new Grid { Margin = new Thickness(0, 2, 0, 0) };
            ctrlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ctrlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var leftCtrl = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _playBtn = new Button {
                Width=42, Height=42, Cursor=Cursors.Hand, Template=CinemaTheme.RoundedButtonTemplate(21),
                Background=Liquid.Gold, BorderThickness=new Thickness(0),
                Content=CinemaTheme.MakeIcon("pause",22,CinemaTheme.BgBrush)
            };
            _playBtn.MouseEnter += delegate { _playBtn.Background=Brushes.White; };
            _playBtn.MouseLeave += delegate { _playBtn.Background=Liquid.Gold; };
            Liquid.Press(_playBtn);
            _playBtn.ToolTip = "播放 / 暂停 (空格)";
            _playBtn.Click += delegate { TogglePlayPauseWithFeedback(); };
            leftCtrl.Children.Add(_playBtn);

            var rw10Btn = MakeCompactSeekBtn("-10s", -10);
            var ff10Btn = MakeCompactSeekBtn("+10s", 10);
            leftCtrl.Children.Add(rw10Btn);
            leftCtrl.Children.Add(ff10Btn);

            _prevBtn = CinemaTheme.CreateIconButton("skipPrev", 36, 18);
            _prevBtn.ToolTip = "上一集";
            _prevBtn.Visibility = Visibility.Collapsed;
            _prevBtn.Click += delegate { PlayAdjacentEpisode(-1); };
            leftCtrl.Children.Add(_prevBtn);

            _nextBtn = CinemaTheme.CreateIconButton("skipNext", 36, 18);
            _nextBtn.ToolTip = "下一集";
            _nextBtn.Visibility = Visibility.Collapsed;
            _nextBtn.Click += delegate { PlayAdjacentEpisode(1); };
            leftCtrl.Children.Add(_nextBtn);

            _muteBtn = CinemaTheme.CreateIconButton("volume", 36, 18);
            _muteBtn.Margin = new Thickness(6, 0, 0, 0);
            _muteBtn.ToolTip = "静音 (M)";
            _muteBtn.Click += delegate
            {
                _muted = !_muted;
                _mpv.SetMute(_muted);
                UpdateVolumeIcon();
                ShowVolumeHud();
            };
            leftCtrl.Children.Add(_muteBtn);

            _volSlider = new Slider
            {
                Minimum = 0,
                Maximum = 100,
                Value = _volume,
                Width = 86,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 14, 0),
                IsMoveToPointEnabled = true,
                Template = CinemaTheme.CinemaSliderTemplate()
            };
            _volSlider.ValueChanged += delegate
            {
                _volume = _volSlider.Value;
                if (_volume > 0 && _muted)
                {
                    _muted = false;
                    _mpv.SetMute(false);
                }
                _mpv.SetVolume(_volume);
                QueueSavePref("volume", Math.Round(_volume));
                UpdateVolumeIcon();
            };


            _timeText = new TextBlock
            {
                Text = "00:00 / 00:00",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = CinemaTheme.TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            };


            _remainText = new TextBlock
            {
                Text = "",
                FontSize = 11.5,
                Foreground = CinemaTheme.Muted2Brush,
                Margin = new Thickness(8, 1, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };


            Grid.SetColumn(leftCtrl, 0);
            ctrlGrid.Children.Add(leftCtrl);

            var rightCtrl = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            _speedBtn = MakePlayerPillBtn("1×");
            _speedBtn.ToolTip = "播放倍速";
            _speedBtn.Click += delegate { TogglePopup("speed"); };
            rightCtrl.Children.Add(_speedBtn);

            _audioBtn = MakePlayerPillBtn("音轨");
            _audioBtn.Visibility = Visibility.Collapsed;
            _audioBtn.Click += delegate { TogglePopup("audio"); };
            rightCtrl.Children.Add(_audioBtn);

            _subBtn = MakePlayerPillBtn("字幕", "subtitles");
            _subBtn.ToolTip = "字幕轨道与设置";
            _subBtn.Click += delegate { TogglePopup("sub"); };
            rightCtrl.Children.Add(_subBtn);

            _qualityBtn = MakePlayerPillBtn("清晰度");
            _qualityBtn.ToolTip = "切换视频清晰度";
            _qualityBtn.Click += delegate { TogglePopup("quality"); };
            rightCtrl.Children.Add(_qualityBtn);

            _settingsBtn = MakePlayerPillBtn("设置", "settings");
            _settingsBtn.ToolTip = "播放设置与画面调节";
            _settingsBtn.Click += delegate { TogglePopup("settings"); };
            rightCtrl.Children.Add(_settingsBtn);

            _miniBtn = CinemaTheme.CreateIconButton("pip", 38, 18);
            _miniBtn.Margin = new Thickness(4, 0, 0, 0);
            _miniBtn.ToolTip = "小窗播放 (P)";
            _miniBtn.Click += delegate { if (_onToggleMiniMode != null) _onToggleMiniMode(); };
            rightCtrl.Children.Add(_miniBtn);

            _fsBtn = CinemaTheme.CreateIconButton("maximize", 38, 18);
            _fsBtn.Margin = new Thickness(4, 0, 0, 0);
            _fsBtn.ToolTip = "全屏 (F)";
            _fsBtn.Click += delegate
            {
                if (_onToggleFullscreen != null) _onToggleFullscreen();
                UpdateFullscreenIcon();
            };
            rightCtrl.Children.Add(_fsBtn);

            Grid.SetColumn(rightCtrl, 1);
            ctrlGrid.Children.Add(rightCtrl);
            // Keep all tracks, episode controls and time labels visible on narrow displays.
            var fitted=new Viewbox{Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly,Child=ctrlGrid};
            ctrlGrid.SetBinding(FrameworkElement.MinWidthProperty,new System.Windows.Data.Binding("ActualWidth"){Source=botStack});
            botStack.Children.Add(fitted);
            bottomBarSurface.Child = botStack;
            Liquid.Shine(bottomBarSurface);
            _bottomBar = new Grid { VerticalAlignment = VerticalAlignment.Bottom };
            _bottomBar.Children.Add(bottomBarSurface);
            _bottomBar.Children.Add(_seekTooltip);
            _bottomArea.Children.Add(_bottomBar);
            _root.Children.Add(_bottomArea);

            /* ---------------- POPUP BACKDROP & ANIMATED CONTAINER ---------------- */
            _popupBackdrop = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
                Visibility = Visibility.Collapsed
            };
            _popupBackdrop.MouseDown += delegate(object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                ClosePopups();
            };
            _root.Children.Add(_popupBackdrop);

            _popupTx = new TranslateTransform(0, 12);
            _popupScale = new ScaleTransform(0.97, 0.97);
            var popGroup = new TransformGroup();
            popGroup.Children.Add(_popupScale);
            popGroup.Children.Add(_popupTx);

            var popupSurface = new Border
            {
                CornerRadius=new CornerRadius(22),Background=Liquid.Fade(55,"#EE2F4056","#DF141C2B","#EA202A3A"),BorderBrush=Liquid.Rim,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10)
            };
            _menuScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            _popupContent = new StackPanel();
            _menuScroll.Content = _popupContent;
            popupSurface.Child = _menuScroll;

            // Keep DropShadowEffect on a dedicated sibling backing border so WPF never rasterizes popup text blurry!
            _popupContainer = WrapCrispShadowCard(popupSurface, 26, 8, 0.68);
            _popupContainer.HorizontalAlignment = HorizontalAlignment.Left;
            _popupContainer.VerticalAlignment = VerticalAlignment.Bottom;
            _popupContainer.Margin = new Thickness(0, 0, 34, 128);
            _popupContainer.MinWidth = 250;
            _popupContainer.MaxWidth = 350;
            _popupContainer.MaxHeight = 460;
            _popupContainer.Opacity = 0;
            _popupContainer.RenderTransformOrigin = new Point(1.0, 1.0);
            _popupContainer.RenderTransform = popGroup;
            _popupContainer.Visibility = Visibility.Collapsed;
            _root.Children.Add(_popupContainer);
            BuildPlayerPanels(botStack);

            /* ---------------- ANIMATED EPISODE DRAWER ---------------- */
            _drawerTx = new TranslateTransform(350, 0);
            var drawerSurface = new Border
            {
                Background=Liquid.Panel,CornerRadius=new CornerRadius(22),
                BorderBrush=Liquid.Rim,BorderThickness=new Thickness(1),
                Padding = new Thickness(16,20,16,16)
            };
            var epDock = new DockPanel();
            var epHead = new Grid { Margin = new Thickness(4, 0, 4, 10) };
            epHead.Children.Add(new TextBlock
            {
                Text = "选集播放",
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                Foreground = CinemaTheme.TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            var epClose = CinemaTheme.CreateIconButton("close", 32, 15);
            epClose.HorizontalAlignment = HorizontalAlignment.Right;
            epClose.Click += delegate { ClosePopups(); };
            epHead.Children.Add(epClose);
            DockPanel.SetDock(epHead, Dock.Top);
            epDock.Children.Add(epHead);

            // Share a viewport so both grids stay aligned when a scrollbar appears.
            var list = new StackPanel();
            _seasonBar = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4, Margin = new Thickness(0,0,0,8) };
            _episodeGrid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4 };
            list.Children.Add(_seasonBar);
            list.Children.Add(_episodeGrid);
            _drawerScroll = new ScrollViewer {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = list
            };
            epDock.Children.Add(_drawerScroll);
            drawerSurface.Child = epDock;
            _episodeDrawer = WrapCrispShadowCard(drawerSurface, 28, 0, 0.66);
            _episodeDrawer.HorizontalAlignment = HorizontalAlignment.Right;
            _episodeDrawer.VerticalAlignment = VerticalAlignment.Center;
            _episodeDrawer.Width = 346;
            _episodeDrawer.Margin=new Thickness(0,12,12,12);
            _episodeDrawer.RenderTransform = _drawerTx;
            _episodeDrawer.Visibility = Visibility.Collapsed;
            _root.Children.Add(_episodeDrawer);
            BuildMiniHud();
            BuildSurfaceGestures();

            /* ---------------- INTERACTIONS ---------------- */
            _root.MouseMove += delegate(object s, MouseEventArgs e)
            {
                if (_isMiniMode) OnMiniRootMouseMove(e);
                else
                {
                    bool overBottom = _bottomBar.IsMouseOver || volumePanel.IsMouseOver || _volSlider.IsMouseCaptureWithin;
                    bool overTop = _topBar.IsMouseOver;
                    long now = NowMs();
                    if (_wasOverBottomBar && !overBottom && !overTop) _leftBottomBarAtMs = now;
                    _wasOverBottomBar = overBottom;
                    int hideMs = (!overBottom && !overTop && _leftBottomBarAtMs > 0 && now - _leftBottomBarAtMs <= 450) ? 1000 : 2000;
                    WakeUi(hideMs);
                }
            };
            _root.MouseLeftButtonDown += OnRootMouseDown;
            _root.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
            {
                if (_isMiniMode) OnMiniRootMouseUp(e);
            };
            _root.MouseLeave += delegate
            {
                if (_isMiniMode) OnMiniRootMouseLeave();
                else
                {
                    _wasOverBottomBar = false;
                    _fullLeaveTimer.Stop();
                    _fullLeaveTimer.Start();
                }
            };
            _root.MouseWheel += OnRootMouseWheel;
            PreviewKeyDown += OnOverlayKeyDown;
            PreviewMouseDown+=delegate(object sender,MouseButtonEventArgs e){
                if (pendingEpisode != null && (nextPanel == null || !nextPanel.IsMouseOver)) CancelNext();
                if(e.ChangedButton==MouseButton.XButton1){e.Handled=true;SideBack();}
            };
            Drop += OnSubtitleDrop;
            AddHandler(ToolTipService.ToolTipOpeningEvent, new ToolTipEventHandler(delegate(object s, ToolTipEventArgs e)
            {
                var fe = e.OriginalSource as FrameworkElement;
                if (!_uiVisible || fe == null || !fe.IsMouseOver) e.Handled = true;
            }), true);

            /* ---------------- TIMERS ---------------- */
            _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            _pollTimer.Tick += OnPollTick;
            ConfigureNext();

            _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.0) };
            _hideTimer.Tick += delegate
            {
                _hideTimer.Stop();
                if (_isMiniMode)
                {
                    if (_miniDraggingSeek || pendingEpisode != null) return;
                    if (IsMiniControlHovered() && _lastPausedState != true) { _hideTimer.Start(); return; }
                    if (_mpv.IsReady && _lastPausedState != true) SetUiVisible(false);
                    return;
                }
                if (!string.IsNullOrEmpty(_openPopup) || _episodeDrawerOpen || _isDraggingSeek || pendingEpisode != null) return;
                if (((_bottomBar.IsMouseOver || _topBar.IsMouseOver) && _lastPausedState != true) || volumePanel.IsMouseOver || _volSlider.IsMouseCaptureWithin)
                {
                    _hideTimer.Interval = TimeSpan.FromSeconds(2.0);
                    _hideTimer.Start();
                    return;
                }
                if (_mpv.IsReady) SetUiVisible(false);
            };

            _fullLeaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _fullLeaveTimer.Tick += delegate
            {
                _fullLeaveTimer.Stop();
                if (_isMiniMode || _root.IsMouseOver) return;
                if (!string.IsNullOrEmpty(_openPopup) || _episodeDrawerOpen || _isDraggingSeek || pendingEpisode != null) return;
                if (volumePanel.IsMouseOver || _volSlider.IsMouseCaptureWithin) return;
                if (_mpv.IsReady) SetUiVisible(false);
            };

            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.6) };
            _toastTimer.Tick += delegate
            {
                _toastTimer.Stop();
                _toastPill.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, Liquid.Duration(Liquid.EnterMs)) { EasingFunction = _easeIn });
                _toastTx.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10.0, Liquid.Duration(Liquid.EnterMs)) { EasingFunction = _easeIn });
            };

            _volHudTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            _volHudTimer.Tick += delegate
            {
                _volHudTimer.Stop();
                _volHud.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, Liquid.Duration(Liquid.EnterMs)) { EasingFunction = _easeIn });
            };

            _prefSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _prefSaveTimer.Tick += delegate
            {
                _prefSaveTimer.Stop();
                FlushPendingPrefs();
            };
        }

        private void QueueSavePref(string key, object value)
        {
            _pendingPrefs[key] = value;
            _prefSaveTimer.Stop();
            _prefSaveTimer.Start();
        }

        public void FlushPendingPrefs()
        {
            _prefSaveTimer.Stop();
            if (_pendingPrefs.Count == 0) return;
            foreach (var kv in _pendingPrefs)
            {
                try { _store.SavePref(kv.Key, kv.Value); } catch { }
            }
            _pendingPrefs.Clear();
        }

        private static string SafeFileNameWithoutExtension(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            int slash = name.LastIndexOfAny(new[] { '/', '\\' });
            string leaf = slash >= 0 ? name.Substring(slash + 1) : name;
            int dot = leaf.LastIndexOf('.');
            return dot > 0 ? leaf.Substring(0, dot) : leaf;
        }

        private static Grid WrapCrispShadowCard(Border contentSurface, double blurRadius, double shadowDepth, double opacity)
        {
            var host = new Grid { UseLayoutRounding = true, SnapsToDevicePixels = true };
            var shadow = new Border
            {
                CornerRadius = contentSurface.CornerRadius,
                Background = new SolidColorBrush(Color.FromArgb(220, 8, 10, 16)),
                IsHitTestVisible = false,
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = blurRadius,
                    ShadowDepth = shadowDepth,
                    Opacity = opacity
                }
            };
            contentSurface.Effect = null;
            host.Children.Add(shadow);
            host.Children.Add(contentSurface);
            return host;
        }

        private Button MakeCompactSeekBtn(string label, double deltaSec)
        {
            var btn = new Button
            {
                Content = new TextBlock
                {
                    Text = label,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = CinemaTheme.MutedBrush
                },
                Height = 30,
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(2, 0, 2, 0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = deltaSec < 0 ? "快退 10 秒 (←)" : "快进 10 秒 (→)",
                Template = CinemaTheme.RoundedButtonTemplate(15)
            };
            btn.MouseEnter += delegate
            {
                btn.Background = CinemaTheme.GlassLightBrush;
                ((TextBlock)btn.Content).Foreground = CinemaTheme.Accent2Brush;
            };
            btn.MouseLeave += delegate
            {
                btn.Background = Brushes.Transparent;
                ((TextBlock)btn.Content).Foreground = CinemaTheme.MutedBrush;
            };
            btn.Click += delegate { SeekWithFeedback(deltaSec); };
            return btn;
        }

        private bool IsNearRealEnd(double pos, double dur)
        {
            if (dur <= 10) return false;
            return pos >= dur - 25 || (dur < 60 && pos >= dur * 0.85);
        }

        private string FriendlyStartupError(Exception ex)
        {
            if (ex == null) return "播放加载失败，请点击「重新加载」重试。";
            string msg = ex.Message ?? "";
            if (ex is OperationCanceledException || ex is TimeoutException || msg.IndexOf("已取消一个任务", StringComparison.Ordinal) >= 0)
            {
                return "获取" + (Is115Current() ? " 115 " : "夸克") + "视频流超时，请检查网络连接（若刚切换代理/网络，请点击「重新加载」重试）。";
            }
            return msg;
        }

        private string FormatPlaybackError(string baseErr)
        {
            int upStatus = LocalStreamProxy.Instance.LastUpstreamStatus;
            string upErr = LocalStreamProxy.Instance.LastUpstreamError ?? "";
            if (upStatus == 412)
            {
                return (Is115Current() ? "115 网盘" : "夸克网盘")
                    + "当前触发临时风控拦截（HTTP 412），常见于多端同时使用或短时间高频请求。请暂停另一端并静置几分钟，或重新扫码登录后重试。";
            }
            if (upStatus == 401 || upStatus == 403)
            {
                return (Is115Current() ? "115 网盘" : "夸克网盘")
                    + "直链鉴权已失效（HTTP " + upStatus + "），请点击「重新加载」或在设置中重新登录。";
            }
            if (upStatus == 429 || upStatus == 503)
            {
                return (Is115Current() ? "115 网盘" : "夸克网盘")
                    + "当前并发限流（HTTP " + upStatus + "），请稍等几秒后点击「重新加载」。";
            }
            if (upStatus == 0 && !string.IsNullOrEmpty(upErr) &&
                (upErr.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0
                 || upErr.IndexOf("TaskCanceledException", StringComparison.OrdinalIgnoreCase) >= 0
                 || upErr.IndexOf("已取消一个任务", StringComparison.Ordinal) >= 0))
            {
                return "连接" + (Is115Current() ? " 115 网盘" : "夸克网盘")
                    + "视频节点超时（可能是当前 CDN 节点短暂拥堵或网络波动），请点击「重新加载」自动切换节点重试，或尝试切换清晰度。";
            }
            if (!string.IsNullOrEmpty(upErr))
                return baseErr + "\n（上游异常：" + upErr + "）";
            return baseErr;
        }

        private void TogglePlayPauseWithFeedback()
        {
            CancelNext();
            if (_mpv.IsEofReached() && !_isLoadingMedia)
            {
                double dur = _lastDuration > 0 ? _lastDuration : _mpv.GetDuration();
                double pos = _lastTimePos > 0 ? _lastTimePos : _mpv.GetTimePos();
                if (dur > 10 && !IsNearRealEnd(pos, dur))
                {
                    if (_item != null && _file != null && pos > 2)
                        _store.SaveProgress(_item.Id, _file.Fid, pos, dur);
                    _autoRecoverCount = 0;
                    ShowCenterFeedback("play", "正在续连");
                    ReloadCurrentAsync(true, pos);
                    WakeUi();
                    return;
                }
                _eofHandled = false;
                _mpv.SeekAbsolute(0);
                _mpv.SetPaused(false);
                ShowCenterFeedback("play", "重新播放");
                WakeUi();
                return;
            }
            bool willPause = !_mpv.GetPaused();
            _mpv.TogglePause();
            ShowCenterFeedback(willPause ? "pause" : "play", willPause ? "已暂停" : "继续播放");
            WakeUi();
        }

        private void SeekWithFeedback(double deltaSec)
        {
            CancelNext();
            metrics.Seek(NowMs());
            _mpv.SeekRelative(deltaSec);
            string txt = deltaSec > 0 ? ("+" + (int)deltaSec + "s") : ((int)deltaSec + "s");
            ShowCenterFeedback(deltaSec > 0 ? "skipNext" : "skipPrev", txt);
            WakeUi();
        }

        private void ShowCenterFeedback(string iconName, string label)
        {
            if (_isMiniMode)
            {
                ShowMiniFeedback(iconName, label);
                return;
            }
            _centerBadgeContent.Children.Clear();
            var ic = CinemaTheme.MakeIcon(iconName, 26, CinemaTheme.Accent2Brush);
            _centerBadgeContent.Children.Add(ic);
            if (!string.IsNullOrEmpty(label))
            {
                _centerBadgeContent.Children.Add(new TextBlock
                {
                    Text = label,
                    FontSize = 15,
                    FontWeight = FontWeights.Bold,
                    Foreground = CinemaTheme.TextBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 0, 0)
                });
            }

            var fade = new DoubleAnimationUsingKeyFrames();
            fade.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            fade.KeyFrames.Add(new EasingDoubleKeyFrame(0.96, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(110)), _easeOut));
            fade.KeyFrames.Add(new EasingDoubleKeyFrame(0.96, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(360))));
            fade.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(620)), _easeIn));
            _centerBadge.BeginAnimation(UIElement.OpacityProperty, fade);

            var scaleX = new DoubleAnimationUsingKeyFrames();
            scaleX.KeyFrames.Add(new EasingDoubleKeyFrame(0.76, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            scaleX.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(140)), _easeOut));
            scaleX.KeyFrames.Add(new EasingDoubleKeyFrame(1.08, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(620)), _easeIn));
            _centerBadgeScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleX);
            _centerBadgeScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleX.Clone());
        }

        private void ShowVolumeHud()
        {
            double pct = _muted ? 0 : Math.Max(0, Math.Min(100, _volume));
            _volHudFill.Width = 110.0 * (pct / 100.0);
            _volHudText.Text = _muted ? "静音" : (Math.Round(pct) + "%");
            _volHud.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1.0, Liquid.Duration(Liquid.EnterMs)) { EasingFunction = _easeOut });
            _volHudTimer.Stop();
            _volHudTimer.Start();
        }

        private Button MakePlayerPillBtn(string text, string iconName = null)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (!string.IsNullOrEmpty(iconName))
            {
                var ic = CinemaTheme.MakeIcon(iconName, 16, CinemaTheme.TextBrush);
                ic.Margin = new Thickness(0, 0, 6, 0);
                sp.Children.Add(ic);
            }
            sp.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = CinemaTheme.TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            var btn = new Button
            {
                Content = sp,
                Height = 34,
                Padding = new Thickness(11, 0, 11, 0),
                Margin = new Thickness(4, 0, 0, 0),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Template = CinemaTheme.RoundedButtonTemplate(17)
            };
            Liquid.Press(btn);
            btn.MouseEnter += delegate { btn.Background = new SolidColorBrush(Color.FromArgb(42, 255, 255, 255)); };
            btn.MouseLeave += delegate { btn.Background = Brushes.Transparent; };
            return btn;
        }

        private static void SetPillBtnText(Button btn, string text, string iconName = null, bool active = false)
        {
            var fg = active ? CinemaTheme.Accent2Brush : CinemaTheme.TextBrush;
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (!string.IsNullOrEmpty(iconName))
            {
                var ic = CinemaTheme.MakeIcon(iconName, 16, fg);
                ic.Margin = new Thickness(0, 0, 6, 0);
                sp.Children.Add(ic);
            }
            sp.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = fg,
                VerticalAlignment = VerticalAlignment.Center
            });
            btn.Content = sp;
            btn.BorderBrush = active ? CinemaTheme.AccentBorderBrush : Brushes.Transparent;
        }

        public void SyncBoundsTo(FrameworkElement hostElement)
        {
            if (hostElement == null || !IsVisible) return;
            try
            {
                if (PresentationSource.FromVisual(hostElement) == null) return;
                Point topLeft = hostElement.PointToScreen(new Point(0, 0));
                var source = PresentationSource.FromVisual(hostElement);
                double dpiX = source.CompositionTarget.TransformToDevice.M11;
                double dpiY = source.CompositionTarget.TransformToDevice.M22;
                Left = topLeft.X / dpiX;
                Top = topLeft.Y / dpiY;
                Width = Math.Max(100, hostElement.ActualWidth);
                Height = Math.Max(100, hostElement.ActualHeight);
            }
            catch { }
        }

        private long _playStarted;
        internal string PlayedItemId { get; private set; }
        internal string PlayedFid { get; private set; }
        internal string CurrentItemId { get { return _item != null ? _item.Id : null; } }
        internal string CurrentFid { get { return _file != null ? _file.Fid : null; } }
        internal void BeginPlaybackSession()
        {
            PlayedItemId = PlayedFid = null;
        }
        private long _urlReadyMs;
        private bool _warmStart;
        private long StartupMs()
        {
            return (System.Diagnostics.Stopwatch.GetTimestamp() - _playStarted) * 1000 / System.Diagnostics.Stopwatch.Frequency;
        }

        public void OpenMedia(MediaItem item, MediaFile file, long clickedAt = 0)
        {
            var nextFile = file ?? (item != null && item.Files.Count > 0 ? item.Files[0] : null);
            if (item == null || nextFile == null) return;
            CancelPendingSurfaceGestures();
            CancelNext();
            stopAfterEpisode = false;

            // Stop previous media & gate polling BEFORE swapping _item/_file so old episode progress/EOF cannot bleed over
            _playStarted = clickedAt != 0 ? clickedAt : System.Diagnostics.Stopwatch.GetTimestamp();
            _isLoadingMedia = true;
            _subGeneration++;
            if (!_mpv.HasPreparedFile(nextFile.Fid))
            {
                _mpv.CancelPreparation();
                _mpv.StopPlayback();
            }
            _streamInfo = null;
            _currentVariant = null;

            _item = item;
            _file = nextFile;

            _cloudSubs = item.Subtitles != null ? new List<SubtitleTrack>(item.Subtitles) : new List<SubtitleTrack>();
            _activeExternalSubPath = "";
            _activeCloudSubFid = "";
            _prewarmedNextFid = "";
            ReadTrackChoices();
            _subDelay = 0.0;
            _eofHandled = false;
            _autoRecoverCount = 0;
            _autoRecoverWindowStartMs = 0;
            _lastDuration = 0;
            _lastTimePos = 0;
            _lastPausedState = null;
            HideVolumePanel(); SetPausePanel(false); previewEnd=0; cacheLabel.Text="";
            _seekTooltip.Visibility=Visibility.Collapsed;
            _seekPlayed.Width=_seekBuffered.Width=0;
            _seekKnob.Margin=new Thickness(0);
            _timeText.Text="00:00 / 00:00";
            _remainText.Text="";
            _lastTrackCount = -1;

            _titleText.Text = item.DisplayTitle;
            _epText.Text = (item.Kind == "tv" && _file.Episode.HasValue)
                ? ("第 " + (_file.Season ?? item.Season ?? 1) + " 季  ·  第 " + _file.Episode.Value + " 集")
                : "";

            bool isMultiEp = item.Kind == "tv" && item.Files.Count > 1;
            _epToggleBtn.Visibility = isMultiEp ? Visibility.Visible : Visibility.Collapsed;
            _prevBtn.Visibility = isMultiEp && GetAdjacentEpisode(-1) != null ? Visibility.Visible : Visibility.Collapsed;
            _nextBtn.Visibility = isMultiEp && GetAdjacentEpisode(1) != null ? Visibility.Visible : Visibility.Collapsed;
            if (isMultiEp) _activeSeason = _file.Season ?? item.Season ?? 1;
            SyncMiniMetadata();

            ClosePopups();
            WakeUi();
            UpdateFullscreenIcon();
            _pollTimer.Interval = TimeSpan.FromMilliseconds(50);
            _pollTimer.Start();

            ReloadCurrentAsync(false);
        }

        private bool Is115Current()
        {
            if (_file != null && !string.IsNullOrEmpty(_file.Provider))
                return string.Equals(_file.Provider, "115", StringComparison.OrdinalIgnoreCase);
            return _item != null && string.Equals(_item.Provider, "115", StringComparison.OrdinalIgnoreCase);
        }

        private string ResolvePlayableUrl(VideoVariant variant, double startSec = 0)
        {
            if (variant == null || string.IsNullOrEmpty(variant.Url)) return "";
            bool isRaw = string.Equals(variant.Resolution, "raw", StringComparison.OrdinalIgnoreCase)
                || string.Equals(variant.Resolution, "original", StringComparison.OrdinalIgnoreCase)
                || string.Equals(variant.Format, "direct", StringComparison.OrdinalIgnoreCase);
            if (!isRaw)
            {
                try { LocalStreamProxy.Instance.ClearStreams(); } catch { }
                return variant.Url;
            }

            // Use the local range relay for original streams with seamless URL + Cookie auto-refresh.
            string ck, ua, rf, orig;
            Func<CancellationToken, Task<LocalStreamProxy.StreamRefreshResult>> refreshCb = null;
            string currentFid = _file != null ? _file.Fid : "";
            if (Is115Current())
            {
                ck = !string.IsNullOrEmpty(variant.Cookie) ? variant.Cookie : (_net115 != null ? _net115.Cookie : "");
                ua = !string.IsNullOrEmpty(variant.UserAgent) ? variant.UserAgent : Netdisk115Client.UA_115_BROWSER;
                rf = !string.IsNullOrEmpty(variant.Referer) ? variant.Referer : Netdisk115Client.REFERER_115;
                orig = Netdisk115Client.ORIGIN_115;
                if (_net115 != null && !string.IsNullOrEmpty(currentFid))
                {
                    var cli115 = _net115;
                    refreshCb = async delegate(CancellationToken token)
                    {
                        var dl = await cli115.GetDownloadUrlWithCookieAsync(currentFid, true, token).ConfigureAwait(false);
                        return dl != null ? new LocalStreamProxy.StreamRefreshResult { Url = dl.Item1, Cookie = dl.Item2 } : null;
                    };
                }
            }
            else
            {
                ck = _quark != null ? _quark.Cookie : "";
                ua = !string.IsNullOrEmpty(variant.UserAgent) ? variant.UserAgent : QuarkClient.PC_CLIENT_UA;
                rf = !string.IsNullOrEmpty(variant.Referer) ? variant.Referer : "https://pan.quark.cn/";
                orig = "https://pan.quark.cn";
                if (_quark != null && !string.IsNullOrEmpty(currentFid))
                {
                    var cliQuark = _quark;
                    refreshCb = async delegate(CancellationToken token)
                    {
                        string u = await cliQuark.GetDownloadUrlAsync(currentFid, true, token).ConfigureAwait(false);
                        return !string.IsNullOrEmpty(u) ? new LocalStreamProxy.StreamRefreshResult { Url = u, Cookie = cliQuark.Cookie } : null;
                    };
                }
            }
            long knownSize = variant.Size > 0 ? variant.Size : (_file != null ? _file.Size : 0);
            string ext = (_file != null && !string.IsNullOrEmpty(_file.Ext)) ? _file.Ext : "mkv";
            try
            {
                return LocalStreamProxy.Instance.RegisterStream(variant.Url, ck, ua, rf, orig, knownSize, ext, refreshCb, startSec > 2);
            }
            catch
            {
                return variant.Url;
            }
        }

        private void ApplyHeadersForCurrentVariant()
        {
            if (Is115Current())
            {
                string ck = (_currentVariant != null && !string.IsNullOrEmpty(_currentVariant.Cookie))
                    ? _currentVariant.Cookie : (_net115 != null ? _net115.Cookie : "");
                string ua = (_currentVariant != null && !string.IsNullOrEmpty(_currentVariant.UserAgent))
                    ? _currentVariant.UserAgent : Netdisk115Client.UA_115_BROWSER;
                string rf = (_currentVariant != null && !string.IsNullOrEmpty(_currentVariant.Referer))
                    ? _currentVariant.Referer : Netdisk115Client.REFERER_115;
                _mpv.SetCookieHeaders(ck, rf, Netdisk115Client.ORIGIN_115, ua);
            }
            else
            {
                string ua = (_currentVariant != null && !string.IsNullOrEmpty(_currentVariant.UserAgent))
                    ? _currentVariant.UserAgent : QuarkClient.WEB_UA;
                string rf = (_currentVariant != null && !string.IsNullOrEmpty(_currentVariant.Referer))
                    ? _currentVariant.Referer : "https://pan.quark.cn/";
                _mpv.SetCookieHeaders(_quark.Cookie, rf, "https://pan.quark.cn", ua);
            }
        }

        private bool _steadyBufferSet;
        private string _prewarmedNextFid = "";

        private async void PrewarmNextEpisodeUrlAsync(MediaFile next)
        {
            if (next == null || string.IsNullOrEmpty(next.Fid)) return;
            try
            {
                string pref = _store.GetPrefStr("quality", "auto");
                if (string.Equals(next.Provider, "115", StringComparison.OrdinalIgnoreCase))
                {
                    if (_net115 != null && _net115.HasCookie())
                        await _net115.GetPlayStreamAsync(next.Fid, pref);
                }
                else if (_quark != null && _quark.HasCookie())
                {
                    await _quark.GetTranscodeStreamAsync(next.Fid, pref);
                }
            }
            catch { }
        }

        private async void ReloadCurrentAsync(bool forceRefresh, double? resumeOverrideSec = null)
        {
            CancelNext();
            int gen = ++_loadGeneration;
            _steadyBufferSet = false;
            _eofHandled = false;
            if (!string.IsNullOrEmpty(_activeExternalSubPath) && File.Exists(_activeExternalSubPath))
                _reattachSubPending = true;
            _pollTimer.Interval = TimeSpan.FromMilliseconds(50);
            _mpv.SetSteadyPauseWait(false);
            if(forceRefresh) _playStarted=System.Diagnostics.Stopwatch.GetTimestamp();
            ResetMetrics();
            chooseAudio=chooseSub=true;
            _isLoadingMedia = true;
            _errorOverlay.Visibility = Visibility.Collapsed;
            ShowLoading(resumeOverrideSec.HasValue
                ? "检测到视频流中断，正在自动续连…"
                : (Is115Current() ? "正在从 115 获取高清视频流…" : "正在获取高清视频流…"));

            try
            {
                string prefRes = _store.GetPrefStr("quality", "auto");
                if (Is115Current() && _net115 != null)
                {
                    var next = await _net115.GetPlayStreamAsync(_file.Fid, prefRes, forceRefresh);
                    if (gen != _loadGeneration) return;
                    _streamInfo = next;
                }
                else
                {
                    var next = await _quark.GetTranscodeStreamAsync(_file.Fid, prefRes, forceRefresh);
                    if (gen != _loadGeneration) return;
                    _streamInfo = next;

                    if (_streamInfo == null || _streamInfo.Selected == null)
                    {
                        string dlUrl = await _quark.GetDownloadUrlAsync(_file.Fid, forceRefresh);
                        if (gen != _loadGeneration) return;
                        var directVar = new VideoVariant
                        {
                            Resolution = "raw",
                            Url = dlUrl,
                            Format = "direct",
                            UserAgent = QuarkClient.PC_CLIENT_UA,
                            Referer = "https://pan.quark.cn/"
                        };
                        _streamInfo = new PlayStreamInfo
                        {
                            Fid = _file.Fid,
                            Selected = directVar,
                            All = new List<VideoVariant> { directVar }
                        };
                    }
                }

                if (_streamInfo == null || _streamInfo.Selected == null)
                    throw new Exception("未能获取到可用的视频播放地址");

                _currentVariant = _streamInfo.Selected;
                UpdateQualityLabel();

                // Compute resume position
                double startSec = 0;
                if (resumeOverrideSec.HasValue && resumeOverrideSec.Value > 2)
                {
                    startSec = resumeOverrideSec.Value;
                    ShowToast("正在从 " + FmtTime(startSec) + " 续连播放");
                }
                else
                {
                    var saved = _store.GetFileProgress(_item.Id, _file.Fid);
                    if (saved != null && saved.Resumable)
                    {
                        startSec = saved.Time;
                        ShowToast("已从 " + FmtTime(startSec) + " 继续播放");
                    }
                }

                _urlReadyMs = StartupMs();
                WatchVariants(_streamInfo);
                if (!_mpv.IsPrepared(_streamInfo, startSec)) _mpv.CancelPreparation();
                _mpv.SetVolume(_volume);
                _mpv.SetMute(_muted);
                _mpv.SetSpeed(_speed);
                _mpv.SetSubVisible(_subEnabled);
                _mpv.SetSubScale(_subScale);
                _mpv.SetSubDelay(_subDelay);
                _mpv.SetBrightness(_vidBrightness);
                _mpv.SetContrast(_vidContrast);
                _mpv.SetSaturation(_vidSaturation);
                _mpv.SetGamma(_vidGamma);
                _mpv.SetAspectMode(_aspectMode);
                if (!_mpv.IsPrepared(_streamInfo, startSec)) _mpv.SetHwdec(_hwdecEnabled);
                SetPillBtnText(_speedBtn, _speed.ToString("0.##", CultureInfo.InvariantCulture) + "×");
                UpdateSettingsBtnState();
                UpdateVolumeIcon();

                _warmStart = _mpv.AdoptPreparation(_streamInfo, startSec);
                if (!_warmStart)
                {
                    ApplyHeadersForCurrentVariant();
                    _mpv.PollEndFileError();
                    _mpv.LoadMedia(ResolvePlayableUrl(_currentVariant, startSec), startSec);
                }
                else if (_mpv.GetDuration() > 0 && !_mpv.IsBuffering()) HideLoading();
                _isLoadingMedia = false;

                // Apply choices on the first ready track list, outside the startup path.
            }
            catch (Exception ex)
            {
                if (gen != _loadGeneration) return;
                _mpv.CancelPreparation();
                _playStarted = 0;
                _isLoadingMedia = false;
                HideLoading();
                ShowError(FriendlyStartupError(ex));
            }
        }

        private void RemoveActiveExternalSubtitle()
        {
            if (string.IsNullOrEmpty(_activeExternalSubPath)) return;
            try
            {
                var prevExt = _mpv.GetTracks().Find(delegate(MpvTrackInfo t)
                {
                    return t.Type == "sub" && t.External &&
                           string.Equals(t.ExternalFilename, _activeExternalSubPath, StringComparison.OrdinalIgnoreCase);
                });
                if (prevExt != null) _mpv.RemoveSubtitle(prevExt.Id);
            }
            catch { }
        }

        private async Task<bool> AttachCloudSubtitleAsync(SubtitleTrack sub, int gen, bool silent = false)
        {
            if (sub == null) return false;
            if (!silent) chooseSub=false;
            int subGen = ++_subGeneration;
            try
            {
                string localPath = (sub.Provider == "115" && _net115 != null)
                    ? await _net115.DownloadSubtitleToLocalAsync(sub)
                    : await _quark.DownloadSubtitleToLocalAsync(sub);
                if (gen != _loadGeneration || subGen != _subGeneration || string.IsNullOrEmpty(localPath)) return false;

                // Wait until mpv has opened the video stream before calling sub-add
                for (int i = 0; i < 40; i++)
                {
                    if (gen != _loadGeneration || subGen != _subGeneration) return false;
                    if (_mpv.GetDuration() > 0 && _mpv.GetInt64("video-params/w", 0) > 0) break;
                    await Task.Delay(250);
                }
                if (gen != _loadGeneration || subGen != _subGeneration || (silent && _eofHandled)) return false;

                // Remove previous cloud external subtitle track to avoid stacking stale tracks
                if (!string.IsNullOrEmpty(_activeExternalSubPath) &&
                    !string.Equals(_activeExternalSubPath, localPath, StringComparison.OrdinalIgnoreCase))
                {
                    var prevExt = _mpv.GetTracks().Find(delegate(MpvTrackInfo t)
                    {
                        return t.Type == "sub" && t.External &&
                               string.Equals(t.ExternalFilename, _activeExternalSubPath, StringComparison.OrdinalIgnoreCase);
                    });
                    if (prevExt != null) _mpv.RemoveSubtitle(prevExt.Id);
                }

                string shortName = SafeFileNameWithoutExtension(sub.Name);
                bool added = _mpv.AddSubtitle(localPath, true, shortName);
                if (!added)
                {
                    if (!silent) ShowToast("字幕加载失败：播放器无法解析该字幕文件");
                    return false;
                }
                _activeExternalSubPath = localPath;
                _activeExternalSubTitle = shortName;
                _activeCloudSubFid = sub.Fid;
                var cloudTrackInfo = TrackChoice.Cloud(sub);
                string extLow = (sub.Ext ?? "").Trim().ToLowerInvariant();
                if (extLow != "sup" && extLow != "sub" && extLow != "idx")
                {
                    string metaLang = TrackChoice.MetadataLanguage(cloudTrackInfo);
                    if (metaLang == "" || metaLang == "zh")
                    {
                        string det = SubtitleContentProbe.ClassifyTextFile(localPath);
                        if (!string.IsNullOrEmpty(det))
                        {
                            cloudTrackInfo.DetectedLang = det;
                            _cloudSubDetectedLang[sub.Fid] = det;
                        }
                    }
                }
                if (!silent) RememberChoice(false, TrackChoice.Remember(cloudTrackInfo));
                _subEnabled = true;
                _mpv.SetSubScale(_subScale);
                _mpv.SetSubDelay(_subDelay);
                UpdateSubBtnState();
                if (!silent)
                {
                    string detLbl = !string.IsNullOrEmpty(cloudTrackInfo.DetectedLang)
                        ? "（" + SubtitleContentProbe.FriendlyLabelForLang(cloudTrackInfo.DetectedLang, false) + "）"
                        : "";
                    ShowToast("已切换字幕：" + shortName + detLbl);
                }
                return true;
            }
            catch (Exception ex)
            {
                if (!silent && gen == _loadGeneration && subGen == _subGeneration) ShowToast("字幕加载失败：" + ex.Message);
                return false;
            }
        }

        private async void SwitchResolution(VideoVariant target)
        {
            CancelNext();
            if (target == null || _streamInfo == null) return;
            ClosePopups();

            double keepTime = _mpv.GetTimePos();
            if (keepTime <= 0) keepTime = _lastTimePos;
            bool wasPaused = _mpv.GetPaused();

            // Snapshot active audio & embedded subtitle selection before reloading stream
            var preTracks = _mpv.GetTracks();
            var activeAudio = preTracks.Find(delegate(MpvTrackInfo t) { return t.Type == "audio" && t.Selected; });
            var beforeAudioPreference = audioPreference;
            var keepAudio = audioPreference!="" || activeAudio==null ? audioPreference : TrackChoice.Remember(activeAudio);
            int switchSub=++_subGeneration;
            chooseSub=chooseAudio=false;

            _playStarted = 0;
            _isLoadingMedia = true;
            switchPending=true;
            metrics.Interrupt(NowMs(),PlaybackMetrics.Phase.Switching);
            _currentVariant = target;
            _store.SavePref("quality", target.Resolution);
            UpdateQualityLabel();
            ShowLoading("正在切换至 " + target.DisplayLabel + "…");

            int gen = ++_loadGeneration;
            try
            {
                // Refresh URL if close to expiry
                if (_streamInfo.ExpiresAt - JsonHelper.NowMs() < 60000)
                {
                    var refreshed = (Is115Current() && _net115 != null)
                        ? await _net115.GetPlayStreamAsync(_file.Fid, target.Resolution, true)
                        : await _quark.GetTranscodeStreamAsync(_file.Fid, target.Resolution, true);
                    if (gen != _loadGeneration) return;
                    if (refreshed == null || refreshed.Selected == null)
                        throw new Exception("无法刷新视频流地址");
                    _streamInfo = refreshed;
                    WatchVariants(_streamInfo);
                    _currentVariant = _streamInfo.Selected;
                }

                ApplyHeadersForCurrentVariant();
                _reattachSubPending = !string.IsNullOrEmpty(_activeExternalSubPath);
                string playUrl = ResolvePlayableUrl(_currentVariant, keepTime);
                _mpv.StopPlayback();
                _mpv.PollEndFileError();
                _mpv.LoadMedia(playUrl, keepTime);
                if (wasPaused) _mpv.SetPaused(true);

                // Wait for new stream URL to load, then restore subtitle state (including OFF!), audio track & speed
                string targetUrl = playUrl;
                bool loaded = false;
                for (int i = 0; i < 40; i++)
                {
                    if (gen != _loadGeneration) return;
                    await Task.Delay(250);
                    if (gen!=_loadGeneration) return;
                    string mpvErr = _mpv.PollEndFileError();
                    if (!string.IsNullOrEmpty(mpvErr))
                        throw new Exception(mpvErr);
                    string curPath = _mpv.GetString("path") ?? "";
                    if (curPath == targetUrl && _mpv.GetDuration() > 0 && _mpv.GetInt64("video-params/w", 0) > 0)
                    {
                        loaded = true;
                        _mpv.SetSpeed(_speed);
                        var after=_mpv.GetTracks();
                        if (switchSub==_subGeneration)
                        {
                            if (!_subEnabled)
                            {
                                _mpv.SetSubTrack(0);
                                _mpv.SetSubVisible(false);
                            }
                            else if (_reattachSubPending && !string.IsNullOrEmpty(_activeExternalSubPath))
                            {
                                string subTitle = !string.IsNullOrEmpty(_activeExternalSubTitle)
                                    ? _activeExternalSubTitle : SafeFileNameWithoutExtension(_activeExternalSubPath);
                                _mpv.AddSubtitle(_activeExternalSubPath, true, subTitle);
                                _mpv.SetSubScale(_subScale);
                                _mpv.SetSubDelay(_subDelay);
                            }
                            else MatchSubtitle(after);
                        }
                        if(beforeAudioPreference==audioPreference) SelectAudio(after,keepAudio);

                        _reattachSubPending = false;
                        UpdateSubBtnState();
                        HideLoading();
                        break;
                    }
                }
                if (gen != _loadGeneration) return;
                switchPending=false;
                _isLoadingMedia = false;
                if (loaded) metrics.Interrupt(NowMs(),PlaybackMetrics.Phase.Loading);
                if (loaded)
                    ShowToast("已切换至 " + _currentVariant.DisplayLabel + (_currentVariant.Height > 0 ? " (" + _currentVariant.Height + "p)" : ""));
                else
                {
                    HideLoading();
                    chooseAudio=chooseSub=true;
                    ShowToast("清晰度切换较慢，仍在继续缓冲…");
                }
            }
            catch (Exception ex)
            {
                if (gen != _loadGeneration) return;
                switchPending = false;
                _isLoadingMedia = false;
                HideLoading();
                ShowError("切换清晰度失败：" + FriendlyStartupError(ex));
            }
        }

        private void OnPollTick(object sender, EventArgs e)
        {
            if (!_mpv.IsReady || _isLoadingMedia) return;

            string mpvErr = _mpv.PollEndFileError();
            if (!string.IsNullOrEmpty(mpvErr))
            {
                HideLoading();
                _playStarted = 0;
                CancelNext();
                int upStatus = LocalStreamProxy.Instance.LastUpstreamStatus;
                string upErr = LocalStreamProxy.Instance.LastUpstreamError ?? "";
                _store.Log("PlaybackEndError: " + mpvErr + " | upStatus=" + upStatus + " | upErr=" + upErr + " | warm=" + _warmStart + " | res=" + (_currentVariant != null ? _currentVariant.Resolution : ""));
                ShowError(FormatPlaybackError(mpvErr));
                return;
            }

            double dur = _mpv.GetDuration();
            double pos = _mpv.GetTimePos();
            double cache = _mpv.GetCacheEnd();
            if (dur > 1 && _file != null && _currentVariant != null && _currentVariant.Resolution == "raw")
                _mpv.TuneBuffer((_file.Size / dur) * Math.Max(1.0, _speed), Math.Max(0, cache - pos));
            bool paused = _mpv.GetPaused();
            bool buffering = _mpv.IsBuffering();
            bool seeking = _mpv.GetFlag("seeking");
            bool coreIdle = _mpv.GetFlag("core-idle");
            long vw = _mpv.GetInt64("video-params/w", 0);
            long vh = _mpv.GetInt64("video-params/h", 0);
            bool frameDecoded = vw > 0 && (!string.IsNullOrEmpty(_mpv.GetString("video-params/pixelformat")) || _mpv.GetDouble("estimated-vf-fps", 0) > 0);
            bool playbackReady = vw > 0 && dur > 0 && !seeking && (frameDecoded || !coreIdle);

            if (_playStarted != 0 && !paused && !buffering && pos > 0 && playbackReady)
            {
                // Only a confirmed start counts. A pending autoplay or failed load keeps the prior episode.
                if (_item != null && _file != null)
                {
                    PlayedItemId = _item.Id;
                    PlayedFid = _file.Fid;
                }
                _store.Log("Startup warm=" + _warmStart + " readyMs=" + _urlReadyMs + " playingMs=" + StartupMs());
                _playStarted = 0;
            }
            if (dur > 0) _lastDuration = dur;
            if (pos > 0) _lastTimePos = pos;

            UpdateBufferHint((buffering || seeking) && !paused && _errorOverlay.Visibility != Visibility.Visible, playbackReady, NowMs());

            // Update Play/Pause icon only when state actually changes
            if (!_lastPausedState.HasValue || _lastPausedState.Value != paused)
            {
                _lastPausedState = paused;
                if (paused) WakeUi();
                _playBtn.Content = CinemaTheme.MakeIcon(paused ? "play" : "pause", 22, CinemaTheme.BgBrush);
                SyncMiniPlayIcon(paused);
            }

            // Live resolution badge from mpv video-params
            if (vw > 0 && vh > 0)
            {
                string tag = _currentVariant != null ? _currentVariant.ShortLabel : "";
                _resBadge.Text = (tag.Length > 0 ? tag + " · " : "") + vw + "×" + vh;
                SyncMiniAspectIfNeeded();
            }

            bool endOfStream=_mpv.IsEofReached();
            bool nearRealEnd = IsNearRealEnd(pos > 0 ? pos : _lastTimePos, _lastDuration);
            bool trueEof = endOfStream && nearRealEnd;
            bool prematureEof = endOfStream && !nearRealEnd && _lastDuration > 30 && (_lastTimePos > 2 || pos > 2);
            if (metrics.State==PlaybackMetrics.Phase.Switching && _loadingOverlay.Visibility!=Visibility.Visible &&
                playbackReady && !buffering && !_isLoadingMedia && !switchPending)
                metrics.Interrupt(NowMs(),PlaybackMetrics.Phase.Loading);
            metrics.Sample(NowMs(),pos,cache,dur,playbackReady,paused,buffering,
                _isDraggingSeek,trueEof,seeking);
            if (!_steadyBufferSet && metrics.PlayingMs >= 3000)
            {
                _steadyBufferSet = true;
                _mpv.SetSteadyPauseWait(true);
            }
            if (metrics.Startup >= 0 && !seeking && !buffering && _loadingOverlay.Visibility != Visibility.Visible
                && _pollTimer.Interval.TotalMilliseconds < 200)
            {
                _pollTimer.Interval = TimeSpan.FromMilliseconds(220);
            }
            if (_item != null && _item.Kind == "tv" && dur > 60 && pos > 10 && dur - pos <= 35 && !paused && !endOfStream && !_eofHandled)
            {
                var upcomingNext = GetAdjacentEpisode(1);
                if (upcomingNext != null && !string.IsNullOrEmpty(upcomingNext.Fid) && upcomingNext.Fid != _prewarmedNextFid)
                {
                    _prewarmedNextFid = upcomingNext.Fid;
                    PrewarmNextEpisodeUrlAsync(upcomingNext);
                }
            }
            if (_statsVisible)
            {
                _statsPollCounter++;
                if (_statsPollCounter >= 3)
                {
                    _statsPollCounter = 0;
                    RefreshStatsCard();
                }
            }

            // Show audio button if >1 audio track (only deserialize track-list when count changes)
            long tc = _mpv.GetInt64("track-list/count", -1);
            bool readyForChoice=(chooseSub || chooseAudio) && tc>0 && vw>0 && dur>0;
            if (tc != _lastTrackCount || readyForChoice)
            {
                _lastTrackCount = tc;
                var tracks = _mpv.GetTracks();
                int audioCount = tracks.Count(delegate(MpvTrackInfo t) { return t.Type == "audio"; });
                _audioBtn.Visibility = audioCount > 1 || (audioCount>0 && audioPreference!="") ? Visibility.Visible : Visibility.Collapsed;
                if (readyForChoice && tracks.Count>0) ApplyTrackChoices(tracks);
            }

            RefreshPlayerInfo(pos,cache,paused,buffering);
            // Update timeline visuals & live cinema clock
            double displayPos = _isDraggingSeek ? _dragSeekTime : pos;
            _timeText.Text = FmtTime(displayPos) + " / " + FmtTime(_lastDuration);
            _clockText.Text = DateTime.Now.ToString("HH:mm");
            if (_lastDuration > displayPos + 1)
                _remainText.Text = "剩余 " + FmtTime(_lastDuration - displayPos);
            else
                _remainText.Text = "";

            double trackW = _seekHitArea.ActualWidth;
            if (trackW > 0 && _lastDuration > 0)
            {
                double pct = Math.Max(0, Math.Min(1, displayPos / _lastDuration));
                double bufPct = Math.Max(0, Math.Min(1, cache / _lastDuration));
                _seekPlayed.Width = trackW * pct;
                _seekBuffered.Width = trackW * bufPct;
                _seekKnob.Margin = new Thickness(Math.Max(0, Math.Min(trackW - 14, trackW * pct - 7)), 0, 0, 0);
            }
            SyncMiniTimeline(pos, cache);

            // Periodically save progress every 5s
            long now = JsonHelper.NowMs();
            bool atEnd = trueEof;
            if (prematureEof && !_eofHandled)
            {
                double resumePos = pos > 2 ? pos : _lastTimePos;
                if (_item != null && _file != null && resumePos > 2 && _lastDuration > 30)
                    _store.SaveProgress(_item.Id, _file.Fid, resumePos, _lastDuration);

                if (now - _autoRecoverWindowStartMs > 60000)
                {
                    _autoRecoverWindowStartMs = now;
                    _autoRecoverCount = 0;
                }
                int upStatus = LocalStreamProxy.Instance.LastUpstreamStatus;
                string upErr = LocalStreamProxy.Instance.LastUpstreamError ?? "";
                _store.Log("PrematureEOF pos=" + Math.Round(resumePos, 1) + "/" + Math.Round(_lastDuration, 1)
                    + " | upStatus=" + upStatus + " | upErr=" + upErr + " | attempt=" + (_autoRecoverCount + 1));

                if (_autoRecoverCount < 2 && upStatus != 412)
                {
                    _autoRecoverCount++;
                    _eofHandled = true;
                    ReloadCurrentAsync(true, resumePos);
                    return;
                }
                _eofHandled = true;
                HideLoading();
                _playStarted = 0;
                ShowError(FormatPlaybackError("视频流在中途意外中断（" + FmtTime(resumePos) + "），自动续连未成功"));
                return;
            }
            if (!atEnd && _item != null && _file != null && _lastDuration > 30 && pos > 5 && now - _lastProgressSaveMs >= 5000)
            {
                _lastProgressSaveMs = now;
                _store.SaveProgress(_item.Id, _file.Fid, pos, _lastDuration);
            }

            // Only a new end-of-file event may create a countdown.
            if (!atEnd && _eofHandled && dur > 0 && pos < dur - 1) { CancelNext(); _eofHandled = false; }
            if (atEnd && !_eofHandled)
            {
                _eofHandled = true;
                if(_item!=null && _file!=null)_store.SaveProgress(_item.Id,_file.Fid,_lastDuration,_lastDuration);
                if (IsVisible && _errorOverlay.Visibility != Visibility.Visible) OfferNext();
            }
            else if (pendingEpisode != null)
            {
                if (!atEnd) CancelNext();
                else if (nextPanel != null) AdvanceNext(false);
            }
        }

        private void UpdateQualityLabel()
        {
            if (_currentVariant == null) return;
            SetPillBtnText(_qualityBtn, _currentVariant.ShortLabel);
            if (_currentVariant.Width > 0 && _currentVariant.Height > 0)
                _resBadge.Text = _currentVariant.ShortLabel + " · " + _currentVariant.Width + "×" + _currentVariant.Height;
            else
                _resBadge.Text = _currentVariant.DisplayLabel;
        }

        private void UpdateSubBtnState()
        {
            bool active = _subEnabled && (_mpv.GetTracks().Any(delegate(MpvTrackInfo t) { return t.Type == "sub" && t.Selected; }) || !string.IsNullOrEmpty(_activeExternalSubPath));
            SetPillBtnText(_subBtn, "字幕", "subtitles", active);
        }

        private void UpdateVolumeIcon()
        {
            bool isOff = _muted || _volume <= 0.1;
            UpdateVolumeLabel();
            _muteBtn.Content = CinemaTheme.MakeIcon(isOff ? "volumeOff" : "volume", 18, CinemaTheme.TextBrush);
            SyncMiniVolumeControls();
        }

        public void UpdateFullscreenIcon()
        {
            bool fs = _isFullscreen != null && _isFullscreen();
            _fsBtn.Content = CinemaTheme.MakeIcon(fs ? "minimize" : "maximize", 18, CinemaTheme.TextBrush);
        }

        /* ==================== POPUPS ==================== */

        private void TogglePopup(string kind)
        {
            if (_openPopup == kind) ClosePopups();
            else OpenPopup(kind);
        }

        private void OpenPopup(string kind)
        {
            CancelPendingSurfaceGestures();
            CancelNext();
            bool alreadySameOpen = (_openPopup == kind && _popupContainer.Visibility == Visibility.Visible);
            if (_episodeDrawerOpen)
            {
                _episodeDrawerOpen = false;
                AnimateDrawer(false);
            }
            if (!alreadySameOpen) _menuScroll.ScrollToTop();
            _openPopup = kind;
            _popupContent.Children.Clear();

            if (kind == "quality") BuildQualityPopup();
            else if (kind == "sub") BuildSubtitlePopup();
            else if (kind == "speed") BuildSpeedPopup();
            else if (kind == "audio") BuildAudioPopup();
            else if (kind == "settings") BuildSettingsPopup();

            _popupBackdrop.Visibility = Visibility.Visible;
            _popupContainer.Visibility = Visibility.Visible;
            HideVolumePanel(); SetPausePanel(false); PositionPanels();
            if (!alreadySameOpen)
            {
                var fadeIn = new DoubleAnimation(0.0, 1.0, Liquid.Duration(Liquid.EnterMs)) { EasingFunction = _easeOut };
                var slideUp = new DoubleAnimation(6.0, 0.0, Liquid.Duration(Liquid.EnterMs)) { EasingFunction = _easeOut };
                var scaleIn = new DoubleAnimation(0.985, 1.0, Liquid.Duration(Liquid.EnterMs)) { EasingFunction = _easeOut };
                scaleIn.Completed += delegate
                {
                    // Release animation clock so final matrix is exact 1:1 pixel-aligned (prevents WPF subpixel text blur)
                    if (_openPopup == kind)
                    {
                        _popupScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                        _popupScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                        _popupTx.BeginAnimation(TranslateTransform.YProperty, null);
                        _popupScale.ScaleX = 1.0;
                        _popupScale.ScaleY = 1.0;
                        _popupTx.Y = 0.0;
                    }
                };
                _popupContainer.BeginAnimation(UIElement.OpacityProperty, fadeIn);
                _popupTx.BeginAnimation(TranslateTransform.YProperty, slideUp);
                _popupScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleIn);
                _popupScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleIn.Clone());
            }
            else
            {
                _popupContainer.BeginAnimation(UIElement.OpacityProperty, null);
                _popupContainer.Opacity = 1.0;
                _popupScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                _popupScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                _popupTx.BeginAnimation(TranslateTransform.YProperty, null);
                _popupScale.ScaleX = 1.0;
                _popupScale.ScaleY = 1.0;
                _popupTx.Y = 0.0;
            }
            SetUiVisible(true);
            _hideTimer.Stop();
        }

        private void ToggleEpisodeDrawer()
        {
            CancelPendingSurfaceGestures();
            CancelNext();
            if (_episodeDrawerOpen)
            {
                ClosePopups();
                return;
            }
            _openPopup = "";
            _popupContainer.Visibility = Visibility.Collapsed;
            HideVolumePanel(); SetPausePanel(false);
            _episodeDrawerOpen = true;
            if (_file != null) _activeSeason = _file.Season ?? _item.Season ?? 1;
            BuildEpisodeDrawer();
            _popupBackdrop.Visibility = Visibility.Visible;
            AnimateDrawer(true);
            SetUiVisible(true);
            _hideTimer.Stop();
        }

        private void AnimateDrawer(bool open)
        {
            if (open)
            {
                _episodeDrawer.Visibility = Visibility.Visible;
                _drawerTx.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(350.0, 0.0, Liquid.Duration(220)) { EasingFunction = _easeOut });
            }
            else
            {
                var slideOut = new DoubleAnimation(350.0, Liquid.Duration(Liquid.EnterMs)) { EasingFunction = _easeIn };
                slideOut.Completed += delegate
                {
                    if (!_episodeDrawerOpen) _episodeDrawer.Visibility = Visibility.Collapsed;
                };
                _drawerTx.BeginAnimation(TranslateTransform.XProperty, slideOut);
            }
        }

        private void ClosePopups()
        {
            bool hadPopup = !string.IsNullOrEmpty(_openPopup);
            bool hadDrawer = _episodeDrawerOpen;
            _openPopup = "";
            _episodeDrawerOpen = false;
            _popupBackdrop.Visibility = Visibility.Collapsed;

            if (hadPopup)
            {
                var fadeOut = new DoubleAnimation(0.0, Liquid.Duration(Liquid.ExitMs)) { EasingFunction = _easeIn };
                fadeOut.Completed += delegate
                {
                    if (string.IsNullOrEmpty(_openPopup)) _popupContainer.Visibility = Visibility.Collapsed;
                };
                _popupContainer.BeginAnimation(UIElement.OpacityProperty, fadeOut);
                _popupTx.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6.0, Liquid.Duration(Liquid.ExitMs)) { EasingFunction = _easeIn });
            }
            else
            {
                _popupContainer.Visibility = Visibility.Collapsed;
            }

            if (hadDrawer) AnimateDrawer(false);
            else _episodeDrawer.Visibility = Visibility.Collapsed;

            WakeUi();
        }

        private void AddPopupHeader(string title)
        {
            _popupContent.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = CinemaTheme.MutedBrush,
                Margin = new Thickness(10, 4, 10, 8)
            });
            _popupContent.Children.Add(new Border { Height = 1, Background = CinemaTheme.LineBrush, Margin = new Thickness(4, 0, 4, 6) });
        }

        private Button AddPopupItem(string label, string subLabel, bool active, Action onClick)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var tb = new TextBlock
            {
                Text = label,
                TextWrapping = (_openPopup == "sub" || _openPopup == "audio") ? TextWrapping.Wrap : TextWrapping.NoWrap,
                MaxHeight = 40,
                FontSize = 13.5,
                FontWeight = active ? FontWeights.Bold : FontWeights.Normal,
                Foreground = active ? CinemaTheme.Accent2Brush : CinemaTheme.TextBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(tb, 0);
            g.Children.Add(tb);

            if (!string.IsNullOrEmpty(subLabel))
            {
                var sb = new TextBlock
                {
                    Text = subLabel,
                    FontSize = 12,
                    MaxWidth = 115, TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = active ? CinemaTheme.AccentBrush : CinemaTheme.MutedBrush,
                    Margin = new Thickness(10, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(sb, 1);
                g.Children.Add(sb);
            }

            if (active)
            {
                var ck = CinemaTheme.MakeIcon("check", 15, CinemaTheme.AccentBrush);
                ck.Margin = new Thickness(6, 0, 0, 0);
                Grid.SetColumn(ck, 2);
                g.Children.Add(ck);
            }

            var btn = new Button
            {
                Content = g,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(10, 9, 10, 9),
                Background = active ? CinemaTheme.AccentSoftBrush : Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Template = CinemaTheme.RoundedButtonTemplate(8)
            };
            btn.MouseEnter += delegate { if (!active) btn.Background = CinemaTheme.GlassLightBrush; };
            btn.MouseLeave += delegate { if (!active) btn.Background = Brushes.Transparent; };
            btn.Click += delegate { if (onClick != null) onClick(); };
            _popupContent.Children.Add(btn);
            return btn;
        }

        private async void WatchVariants(PlayStreamInfo stream)
        {
            if (stream.PendingVariants == null || stream.PendingVariants.IsCompleted) return;
            await stream.PendingVariants;
            if (_streamInfo == stream && IsVisible && _openPopup == "quality") OpenPopup("quality");
        }

        private void BuildQualityPopup()
        {
            AddPopupHeader("清晰度切换");
            if (_streamInfo == null || _streamInfo.All.Count == 0)
            {
                AddPopupItem("默认画质", "", true, delegate { ClosePopups(); });
                return;
            }
            if (_streamInfo.PendingVariants != null && !_streamInfo.PendingVariants.IsCompleted)
                AddPopupHeader("其他清晰度加载中…");
            foreach (var v in _streamInfo.All)
            {
                var localV = v;
                bool isCur = _currentVariant != null && string.Equals(_currentVariant.Resolution, localV.Resolution, StringComparison.OrdinalIgnoreCase);
                string dim;
                if (string.Equals(localV.Resolution, "raw", StringComparison.OrdinalIgnoreCase))
                {
                    dim = "原片真码率 / HDR / 内嵌字幕";
                }
                else
                {
                    dim = localV.Height > 0 ? (localV.Width + "×" + localV.Height) : "";
                    double normBr = NormalizeBitrateBps(localV.Bitrate);
                    if (normBr > 1000) dim += (dim.Length > 0 ? " · " : "") + FormatBitrate(normBr);
                    dim += (dim.Length > 0 ? " · " : "") + "云端转码";
                }
                AddPopupItem(localV.DisplayLabel, dim, isCur, delegate { SwitchResolution(localV); });
            }
        }

        private void BuildSpeedPopup()
        {
            AddPopupHeader("播放速度");
            double[] rates = { 0.5, 0.75, 1.0, 1.25, 1.5, 2.0 };
            foreach (var r in rates)
            {
                double lr = r;
                bool active = Math.Abs(_speed - lr) < 0.01;
                AddPopupItem(lr.ToString("0.##", CultureInfo.InvariantCulture) + "×", lr == 1.0 ? "正常" : "", active, delegate
                {
                    _speed = lr;
                    _mpv.SetSpeed(lr);
                    _store.SavePref("speed", lr);
                    SetPillBtnText(_speedBtn, lr.ToString("0.##", CultureInfo.InvariantCulture) + "×");
                    ShowToast("播放速度 " + lr.ToString("0.##", CultureInfo.InvariantCulture) + "×");
                    ClosePopups();
                });
            }
        }

        private void BuildAudioPopup()
        {
            
            var audios = _mpv.GetTracks().FindAll(delegate(MpvTrackInfo t) { return t.Type == "audio"; });
            AudioModes(audios);
            AddPopupHeader("音轨切换");
            foreach (var a in audios)
            {
                var la = a;
                AddPopupItem(la.DisplayName, la.Codec.ToUpperInvariant(), la.Selected, delegate
                {
                    RememberChoice(true,TrackChoice.Remember(la));
                    _mpv.SetAudioTrack(la.Id);
                    ShowToast("已切换音轨：" + la.DisplayName);
                    ClosePopups();
                });
            }
        }

        private void ToggleStatsOverlay()
        {
            SetStatsVisible(!_statsVisible);
        }

        private void SetStatsVisible(bool visible)
        {
            _statsVisible = visible;
            _statsCard.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            _infoToggleBtn.BorderBrush = visible ? CinemaTheme.AccentBorderBrush : CinemaTheme.LineStrongBrush;
            if (visible)
            {
                if (_episodeDrawerOpen) ClosePopups();
                _statsPollCounter = 0;
                diagScroll.ScrollToTop();
                RefreshStatsCard();
            }
        }

        private void UpdateSettingsBtnState()
        {
            bool custom = Math.Abs(_vidBrightness) >= 0.5 || Math.Abs(_vidContrast) >= 0.5
                || Math.Abs(_vidSaturation) >= 0.5 || Math.Abs(_vidGamma) >= 0.5
                || _aspectMode != "auto" || !_hwdecEnabled;
            SetPillBtnText(_settingsBtn, "设置", "settings", custom);
        }

        private static string FormatCleanVideoCodec(string rawCodec, string rawFmt)
        {
            string s = (rawCodec ?? "").Trim();
            string lo = (s + " " + (rawFmt ?? "")).ToLowerInvariant();
            if (lo.Contains("hevc") || lo.Contains("h265") || lo.Contains("h.265")) return "H.265 (HEVC)";
            if (lo.Contains("h264") || lo.Contains("h.264") || lo.Contains("avc")) return "H.264 (AVC)";
            if (lo.Contains("av01") || lo.Contains("av1")) return "AV1";
            if (lo.Contains("vp9")) return "VP9";
            if (lo.Contains("mpeg2")) return "MPEG-2";
            if (lo.Contains("mpeg4")) return "MPEG-4";
            if (!string.IsNullOrEmpty(s)) return s.Length > 26 ? s.Substring(0, 26) + "…" : s;
            return !string.IsNullOrEmpty(rawFmt) ? rawFmt.ToUpperInvariant() : "读取中…";
        }

        private static string FormatBitDepthAndPixFmt(string pixFmt, string hwPixFmt)
        {
            string p = (pixFmt ?? "").Trim();
            string hw = (hwPixFmt ?? "").Trim();
            string eff = (!string.IsNullOrEmpty(hw) && (p.Equals("d3d11", StringComparison.OrdinalIgnoreCase)
                || p.Equals("dxva2_vld", StringComparison.OrdinalIgnoreCase)
                || p.Equals("cuda", StringComparison.OrdinalIgnoreCase)
                || p.Equals("vulkan", StringComparison.OrdinalIgnoreCase)
                || p.Equals("videotoolbox", StringComparison.OrdinalIgnoreCase))) ? hw : p;
            if (string.IsNullOrEmpty(eff)) return "";
            string lo = eff.ToLowerInvariant();
            if (lo.Contains("p010") || lo.Contains("10le") || lo.Contains("10be") || lo.Contains("p10")) return "10-bit (" + eff + ")";
            if (lo.Contains("p016") || lo.Contains("12le") || lo.Contains("12be")) return "12-bit (" + eff + ")";
            if (lo.Contains("nv12") || lo.Contains("yuv420p") || lo.Contains("yuvj420p")) return "8-bit (" + eff + ")";
            return eff;
        }

        private static double NormalizeBitrateBps(long rawBitrate)
        {
            if (rawBitrate <= 0) return 0;
            // Quark / 115 APIs occasionally report bitrate in kbps (e.g. 4500) instead of bps (4500000)
            return rawBitrate < 100000L ? rawBitrate * 1000.0 : (double)rawBitrate;
        }

        private void RefreshStatsCard()
        {
            UpdateMetrics();
            if (!_mpv.IsReady || _isLoadingMedia) return;
            long vw = _mpv.GetInt64("video-params/w", 0);
            long vh = _mpv.GetInt64("video-params/h", 0);
            double dur = _mpv.GetDuration();
            if (dur <= 0) dur = _lastDuration;
            bool isRaw = _currentVariant == null
                || string.Equals(_currentVariant.Resolution, "raw", StringComparison.OrdinalIgnoreCase)
                || string.Equals(_currentVariant.Format, "direct", StringComparison.OrdinalIgnoreCase);
            double cacheSpeed = _mpv.GetDouble("cache-speed", 0);
            double proxySpeed = isRaw ? LocalStreamProxy.Instance.CurrentSpeedBytesPerSec : 0;
            double effectiveSpeed = Math.Max(cacheSpeed, proxySpeed);
            if (!captureSummary && metrics.State == PlaybackMetrics.Phase.Loading && metrics.Startup < 0 && vw <= 0 && dur <= 0 && effectiveSpeed <= 1024)
            {
                _statsBodyText.Text = "起播后显示视频与网络参数";
                return;
            }
            double fps = _mpv.GetDouble("container-fps", 0);
            double vfFps = _mpv.GetDouble("estimated-vf-fps", 0);
            string vCodec = FormatCleanVideoCodec(_mpv.GetString("video-codec"), _mpv.GetString("video-format"));
            string pixFmtRaw = _mpv.GetString("video-params/pixelformat") ?? "";
            string hwPixFmtRaw = _mpv.GetString("video-params/hw-pixelformat") ?? "";
            string pixTag = FormatBitDepthAndPixFmt(pixFmtRaw, hwPixFmtRaw);
            string prim = _mpv.GetString("video-params/primaries") ?? "";
            string gamma = _mpv.GetString("video-params/gamma") ?? "";
            double vBps = _mpv.GetDouble("video-bitrate", 0);
            double hlsBps = _mpv.GetDouble("hls-bitrate", 0);
            double aBps = _mpv.GetDouble("audio-bitrate", 0);
            long mpvFileBytes = _mpv.GetInt64("file-size", 0);
            long origFileBytes = (_file != null && _file.Size > 0) ? _file.Size : 0;
            long varBytes = (_currentVariant != null && _currentVariant.Size > 0) ? _currentVariant.Size : 0;

            string aCodec = _mpv.GetString("audio-codec-name") ?? "";
            string aCh = _mpv.GetString("audio-params/channels") ?? "";
            long aRate = _mpv.GetInt64("audio-params/samplerate", 0);
            string hwdecRaw = _mpv.GetString("hwdec-current") ?? "";
            string hwdec = string.IsNullOrEmpty(hwdecRaw) ? "no" : hwdecRaw;
            bool frameDecoded = !string.IsNullOrEmpty(pixFmtRaw) || vfFps > 0 || hwdec != "no";
            string curVo = _mpv.GetString("current-vo") ?? "";
            long displayDrops = _mpv.GetInt64("frame-drop-count", -1);
            long decoderDrops = _mpv.GetInt64("decoder-frame-drop-count", -1);
            double cacheDur = metrics.Current;

            string provLabel = Is115Current() ? "115网盘" : "夸克网盘";
            string varLabel = _currentVariant != null ? _currentVariant.DisplayLabel : "默认流";
            string streamTag = isRaw ? (varLabel + "（原画）") : (varLabel + "（云端转码）");
            string sizeStr = "";
            if (isRaw)
            {
                long sz = mpvFileBytes > 0 ? mpvFileBytes : origFileBytes;
                if (sz > 0) sizeStr = " · " + FormatBytes(sz);
            }
            else
            {
                if (varBytes > 0) sizeStr = " · 转码 " + FormatBytes(varBytes);
                if (origFileBytes > 0) sizeStr += " · 原片 " + FormatBytes(origFileBytes);
            }

            string colorTag;
            if (gamma.Equals("pq", StringComparison.OrdinalIgnoreCase)) colorTag = "HDR10 / PQ";
            else if (gamma.Equals("hlg", StringComparison.OrdinalIgnoreCase)) colorTag = "HDR HLG";
            else if (gamma.IndexOf("dovi", StringComparison.OrdinalIgnoreCase) >= 0) colorTag = "Dolby Vision";
            else if (!frameDecoded && string.IsNullOrEmpty(gamma) && string.IsNullOrEmpty(prim)) colorTag = "检测中…";
            else colorTag = "SDR";
            if (!string.IsNullOrEmpty(prim)) colorTag += " · " + prim.ToUpperInvariant();

            double apiBps = _currentVariant != null ? NormalizeBitrateBps(_currentVariant.Bitrate) : 0;
            string vBitrateStr;
            if (vBps > 1000)
                vBitrateStr = FormatBitrate(vBps) + "（实时视频码率）";
            else if (hlsBps > 1000)
                vBitrateStr = FormatBitrate(hlsBps) + "（HLS 流码率）";
            else if (apiBps > 1000)
                vBitrateStr = FormatBitrate(apiBps) + (isRaw ? "（原片码率）" : "（转码档位码率）");
            else if (isRaw && (mpvFileBytes > 0 || origFileBytes > 0) && dur > 1)
                vBitrateStr = "~" + FormatBitrate(((mpvFileBytes > 0 ? mpvFileBytes : origFileBytes) * 8.0) / dur) + "（原片平均总码率）";
            else if (!isRaw && varBytes > 0 && dur > 1)
                vBitrateStr = "~" + FormatBitrate((varBytes * 8.0) / dur) + "（转码流平均码率）";
            else if (!isRaw && origFileBytes > 0 && dur > 1)
                vBitrateStr = "原片均码 ~" + FormatBitrate((origFileBytes * 8.0) / dur) + "（当前转码流受限）";
            else
                vBitrateStr = "读取中…";

            string fpsStr = fps > 0
                ? (fps.ToString("0.##", CultureInfo.InvariantCulture) + " fps" + (vfFps > 0 ? "（实测 " + vfFps.ToString("0.#", CultureInfo.InvariantCulture) + "）" : ""))
                : (vfFps > 0 ? vfFps.ToString("0.##", CultureInfo.InvariantCulture) + " fps" : "—");
            string audioLine = string.IsNullOrEmpty(aCodec)
                ? (frameDecoded ? "无音轨" : "检测中…")
                : (aCodec.ToUpperInvariant()
                    + (string.IsNullOrEmpty(aCh) ? "" : " · " + aCh)
                    + (aRate > 0 ? " · " + (aRate / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + " kHz" : "")
                    + (aBps > 1000 ? " · " + FormatBitrate(aBps) : ""));
            string hwLine = hwdec != "no"
                ? ("硬解 " + hwdec.ToUpperInvariant())
                : (frameDecoded ? "软件解码" : "初始化中…");
            if (!string.IsNullOrEmpty(curVo)) hwLine += " · " + curVo;
            string speedStr = effectiveSpeed > 1024 ? FormatBytes((long)effectiveSpeed) + "/s" : "空闲";

            string body =
                "当前缓存：" + (cacheDur<0?"—":cacheDur.ToString("0.0", CultureInfo.InvariantCulture)+" 秒") + " · 读取 " + speedStr + "\n" +
                (isRaw && _file!=null && _lastDuration>1 ? "原画平均所需速度：" + FormatBytes((long)(_file.Size/_lastDuration*_speed))+"/s\n" : "") +
                "片源通道：" + provLabel + " · " + streamTag + sizeStr + "\n" +
                "画面规格：" + (vw > 0 ? (vw + "×" + vh) : "—") + " · " + fpsStr + "\n" +
                "视频编码：" + vCodec + (string.IsNullOrEmpty(pixTag) ? "" : " · " + pixTag) + "\n" +
                "色彩动态：" + colorTag + "\n" +
                "视频码率：" + vBitrateStr + "\n" +
                "音频参数：" + audioLine + "\n" +
                "解码渲染：" + hwLine + "\n" +
                "当前流丢帧：显示 " + DropLabel(displayDrops) + "  ·  解码 " + DropLabel(decoderDrops);
            if (!isRaw)
                body += "\n提示：云端转码会压低码率并转为 SDR/立体声，切换「清晰度 → 原画直链」可享原片高码率";
            _statsBodyText.Text = body;
            string decodeMode = hwdec != "no" ? "硬件解码" : (frameDecoded ? "软件解码" : "初始化中");
            if (captureSummary) exportSnapshot=DiagnosticText(vw,vh,fps,decodeMode,displayDrops,decoderDrops,cacheDur,effectiveSpeed);
        }

        private static string FormatBitrate(double bps)
        {
            if (bps >= 1000000.0) return (bps / 1000000.0).ToString("0.00", CultureInfo.InvariantCulture) + " Mbps";
            return Math.Round(bps / 1000.0).ToString("0", CultureInfo.InvariantCulture) + " Kbps";
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes >= 1073741824L) return (bytes / 1073741824.0).ToString("0.00", CultureInfo.InvariantCulture) + " GB";
            if (bytes >= 1048576L) return (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
            return (bytes / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB";
        }

        private void BuildSettingsPopup()
        {
            AddNextSettings();
            AddPopupHeader("播放与画面调节");

            _popupContent.Children.Add(BuildEqSliderRow("亮度", _vidBrightness, delegate(double v)
            {
                _vidBrightness = v;
                _mpv.SetBrightness(v);
                QueueSavePref("videoBrightness", v);
                UpdateSettingsBtnState();
            }));
            _popupContent.Children.Add(BuildEqSliderRow("对比度", _vidContrast, delegate(double v)
            {
                _vidContrast = v;
                _mpv.SetContrast(v);
                QueueSavePref("videoContrast", v);
                UpdateSettingsBtnState();
            }));
            _popupContent.Children.Add(BuildEqSliderRow("饱和度", _vidSaturation, delegate(double v)
            {
                _vidSaturation = v;
                _mpv.SetSaturation(v);
                QueueSavePref("videoSaturation", v);
                UpdateSettingsBtnState();
            }));
            _popupContent.Children.Add(BuildEqSliderRow("伽马", _vidGamma, delegate(double v)
            {
                _vidGamma = v;
                _mpv.SetGamma(v);
                QueueSavePref("videoGamma", v);
                UpdateSettingsBtnState();
            }));

            var resetBtn = CinemaTheme.CreateGlassButton("重置画面参数为默认 (0)", null, 30, 12);
            resetBtn.Margin = new Thickness(8, 6, 8, 6);
            resetBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
            resetBtn.Click += delegate
            {
                _vidBrightness = 0; _vidContrast = 0; _vidSaturation = 0; _vidGamma = 0;
                _mpv.SetBrightness(0); _mpv.SetContrast(0); _mpv.SetSaturation(0); _mpv.SetGamma(0);
                _store.SavePref("videoBrightness", 0);
                _store.SavePref("videoContrast", 0);
                _store.SavePref("videoSaturation", 0);
                _store.SavePref("videoGamma", 0);
                UpdateSettingsBtnState();
                ShowToast("画面参数已恢复默认");
                OpenPopup("settings");
            };
            _popupContent.Children.Add(resetBtn);

            _popupContent.Children.Add(new Border { Height = 1, Background = CinemaTheme.LineBrush, Margin = new Thickness(4, 6, 4, 8) });
            _popupContent.Children.Add(new TextBlock
            {
                Text = "画面比例",
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                Foreground = CinemaTheme.Muted2Brush,
                Margin = new Thickness(10, 0, 10, 6)
            });

            var aspectWrap = new WrapPanel { Margin = new Thickness(8, 0, 8, 6) };
            var aspects = new[]
            {
                Tuple.Create("auto", "自动"),
                Tuple.Create("fill", "铺满"),
                Tuple.Create("16:9", "16:9"),
                Tuple.Create("21:9", "21:9"),
                Tuple.Create("4:3", "4:3")
            };
            foreach (var a in aspects)
            {
                var la = a;
                bool active = string.Equals(_aspectMode, la.Item1, StringComparison.OrdinalIgnoreCase);
                var ab = active
                    ? CinemaTheme.CreateIvoryButton(la.Item2, null, 28, 11.5)
                    : CinemaTheme.CreateGlassButton(la.Item2, null, 28, 11.5);
                ab.Margin = new Thickness(0, 0, 6, 6);
                ab.Padding = new Thickness(10, 0, 10, 0);
                ab.Click += delegate
                {
                    _aspectMode = la.Item1;
                    _mpv.SetAspectMode(_aspectMode);
                    _store.SavePref("aspectMode", _aspectMode);
                    UpdateSettingsBtnState();
                    ShowToast("画面比例：" + la.Item2);
                    OpenPopup("settings");
                };
                aspectWrap.Children.Add(ab);
            }
            _popupContent.Children.Add(aspectWrap);

            _popupContent.Children.Add(new Border { Height = 1, Background = CinemaTheme.LineBrush, Margin = new Thickness(4, 4, 4, 6) });

            AddPopupItem("硬件解码加速", _hwdecEnabled ? "已开启" : "软件解码", _hwdecEnabled, delegate
            {
                _hwdecEnabled = !_hwdecEnabled;
                _mpv.SetHwdec(_hwdecEnabled);
                _store.SavePref("hwdecEnabled", _hwdecEnabled ? 1.0 : 0.0);
                UpdateSettingsBtnState();
                ShowToast(_hwdecEnabled ? "已开启 GPU 硬件解码" : "已切换为 CPU 软件解码");
                OpenPopup("settings");
            });

            AddPopupItem("播放诊断与实时码率", _statsVisible ? "显示中 (I)" : "隐藏 (I)", _statsVisible, delegate
            {
                ToggleStatsOverlay();
                OpenPopup("settings");
            });
        }

        private UIElement BuildEqSliderRow(string label, double initialVal, Action<double> onChanged)
        {
            var g = new Grid { Margin = new Thickness(10, 4, 10, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });

            var lbl = new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                Foreground = CinemaTheme.MutedBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(lbl, 0);
            g.Children.Add(lbl);

            var valTb = new TextBlock
            {
                Text = (initialVal > 0 ? "+" : "") + Math.Round(initialVal).ToString("0", CultureInfo.InvariantCulture),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = Math.Abs(initialVal) >= 0.5 ? CinemaTheme.Accent2Brush : CinemaTheme.Muted2Brush,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(valTb, 2);
            g.Children.Add(valTb);

            var sl = new Slider
            {
                Minimum = -50,
                Maximum = 50,
                Value = Math.Max(-50, Math.Min(50, initialVal)),
                TickFrequency = 1,
                IsSnapToTickEnabled = true,
                IsMoveToPointEnabled = true,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 6, 0),
                Template = CinemaTheme.CinemaSliderTemplate()
            };
            sl.ValueChanged += delegate
            {
                double v = Math.Round(sl.Value);
                valTb.Text = (v > 0 ? "+" : "") + v.ToString("0", CultureInfo.InvariantCulture);
                valTb.Foreground = Math.Abs(v) >= 0.5 ? CinemaTheme.Accent2Brush : CinemaTheme.Muted2Brush;
                onChanged(v);
            };
            Grid.SetColumn(sl, 1);
            g.Children.Add(sl);
            return g;
        }

        private void BuildSubtitlePopup()
        {
            SubtitleModes();
            AddPopupHeader("字幕轨道");

            var mpvSubs = _mpv.GetTracks().FindAll(delegate(MpvTrackInfo t) { return t.Type == "sub"; });
            EnrichTracksWithDetected(mpvSubs);
            if (HasAmbiguousEmbeddedSubs(mpvSubs) && !_subProbeDone && !_subProbeRunning)
            {
                var _ = RunEmbeddedSubProbeAsync(_loadGeneration, false);
            }
            bool anyActive = _subEnabled && mpvSubs.Any(delegate(MpvTrackInfo t) { return t.Selected; });

            // If playing cloud transcode stream with 0 embedded subtitles, offer 1-click switch to Original direct link!
            if (_currentVariant != null && !string.Equals(_currentVariant.Resolution, "raw", StringComparison.OrdinalIgnoreCase) &&
                mpvSubs.FindAll(delegate(MpvTrackInfo t) { return !t.External; }).Count == 0 && _streamInfo != null)
            {
                var rawVar = _streamInfo.All.Find(delegate(VideoVariant v) { return string.Equals(v.Resolution, "raw", StringComparison.OrdinalIgnoreCase); });
                if (rawVar != null)
                {
                    var tipBtn = AddPopupItem("切换「原画直链」加载内嵌字幕", "转码流不含内封字幕", false, delegate
                    {
                        _subGeneration++;
                        _subEnabled = true;
                        if (subPreference=="off") RememberChoice(false,"");
                        _activeCloudSubFid = "";
                        _activeExternalSubPath = "";
                        SwitchResolution(rawVar);
                    });
                    tipBtn.Background = CinemaTheme.AccentSoftBrush;
                }
            }

            AddPopupItem("关闭字幕", "", !anyActive, delegate
            {
                _subGeneration++;
                _subEnabled = false;
                RememberChoice(false,"off");
                _activeCloudSubFid = "";
                _activeExternalSubPath = "";
                _mpv.SetSubTrack(0);
                _mpv.SetSubVisible(false);
                UpdateSubBtnState();
                ShowToast("已关闭字幕");
                ClosePopups();
            });

            // 1. Quark / 115 Cloud external subtitles (show matching episode first; avoid dumping 170 unrelated episodes)
            var rankedSubs = _cloudSubs.Select(x => new { Sub = x, Fit = TrackChoice.EpisodeRankTrack(_item, _file, x) })
                .OrderByDescending(x => x.Fit).ToList();
            var displaySubs = (_item != null && _item.Kind == "tv" && rankedSubs.Any(x => x.Fit > 0))
                ? rankedSubs.Where(x => x.Fit > 0).Select(x => x.Sub).ToList()
                : rankedSubs.Take(16).Select(x => x.Sub).ToList();
            foreach (var cs in displaySubs)
            {
                var lcs = cs;
                bool active = _subEnabled && _activeCloudSubFid == lcs.Fid && !string.IsNullOrEmpty(_activeExternalSubPath) &&
                    mpvSubs.Any(delegate(MpvTrackInfo t)
                    {
                        return t.Selected && t.External &&
                            string.Equals(t.ExternalFilename, _activeExternalSubPath, StringComparison.OrdinalIgnoreCase);
                    });
                string shortName = SafeFileNameWithoutExtension(lcs.Name);
                string detCloudLang;
                if (_cloudSubDetectedLang.TryGetValue(lcs.Fid, out detCloudLang) && !string.IsNullOrEmpty(detCloudLang))
                {
                    string lbl = SubtitleContentProbe.FriendlyLabelForLang(detCloudLang, false);
                    if (!string.IsNullOrEmpty(lbl) && shortName.IndexOf(lbl, StringComparison.OrdinalIgnoreCase) < 0)
                        shortName = shortName + "（" + lbl + "）";
                }
                AddPopupItem(shortName, "网盘 · " + lcs.Ext.ToUpperInvariant(), active, async delegate
                {
                    ClosePopups();
                    ShowToast("正在加载网盘字幕…");
                    await AttachCloudSubtitleAsync(lcs, _loadGeneration, false);
                });
            }

            // 2. Embedded / locally added mpv tracks (avoid duplicate listing of the currently loaded cloud sub)
            var dupCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var ms in mpvSubs)
            {
                if (ms.External) continue;
                string dn = ms.DisplayName;
                int c;
                dupCounts[dn] = dupCounts.TryGetValue(dn, out c) ? c + 1 : 1;
            }
            var dupSeen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var ms in mpvSubs)
            {
                if (ms.External && !string.IsNullOrEmpty(_activeCloudSubFid) && !string.IsNullOrEmpty(_activeExternalSubPath) &&
                    string.Equals(ms.ExternalFilename, _activeExternalSubPath, StringComparison.OrdinalIgnoreCase))
                    continue;
                var lms = ms;
                string title = lms.DisplayName;
                if (!lms.External)
                {
                    int totalDup;
                    if (dupCounts.TryGetValue(title, out totalDup) && totalDup > 1)
                    {
                        int seq;
                        dupSeen[title] = dupSeen.TryGetValue(title, out seq) ? seq + 1 : 1;
                        title = title + " · 轨道 " + dupSeen[title];
                    }
                    if (!string.IsNullOrEmpty(lms.DetectedLabel) &&
                        title.IndexOf(lms.DetectedLabel, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        title = title + "（" + lms.DetectedLabel + "）";
                    }
                }
                string codecBadge = lms.CodecBadge;
                string subTag = (lms.External ? "本地" : "内挂") + (codecBadge.Length > 0 ? " · " + codecBadge : "");
                string toastTitle = title;
                AddPopupItem(title, subTag, _subEnabled && lms.Selected, delegate
                {
                    _subGeneration++;
                    _subEnabled = true;
                    _activeCloudSubFid = "";
                    _activeExternalSubPath = lms.External ? (lms.ExternalFilename ?? "") : "";
                    chooseSub=false;
                    if (!lms.External) RememberChoice(false, TrackChoice.Remember(lms, mpvSubs));
                    _mpv.SetSubTrack(lms.Id);
                    _mpv.SetSubVisible(true);
                    UpdateSubBtnState();
                    ShowToast("已切换字幕：" + toastTitle);
                    ClosePopups();
                });
            }

            // 3. Load local subtitle file button
            AddPopupItem("+ 加载本地字幕文件…", "SRT / ASS / VTT / SUP", false, delegate
            {
                ClosePopups();
                PickLocalSubtitle();
            });

            // 4. Subtitle size & delay tuning
            _popupContent.Children.Add(new Border { Height = 1, Background = CinemaTheme.LineBrush, Margin = new Thickness(4, 8, 4, 8) });

            _popupContent.Children.Add(BuildTuneRow("字号", Math.Round(_subScale * 100) + "%",
                delegate
                {
                    _subScale = Math.Max(0.5, Math.Round(_subScale - 0.1, 2));
                    _mpv.SetSubScale(_subScale);
                    _store.SavePref("subScale", _subScale);
                    OpenPopup("sub");
                },
                delegate
                {
                    _subScale = Math.Min(2.2, Math.Round(_subScale + 0.1, 2));
                    _mpv.SetSubScale(_subScale);
                    _store.SavePref("subScale", _subScale);
                    OpenPopup("sub");
                }));

            _popupContent.Children.Add(BuildTuneRow("同步", (_subDelay >= 0 ? "+" : "") + _subDelay.ToString("0.0", CultureInfo.InvariantCulture) + "s",
                delegate
                {
                    _subDelay = Math.Round(_subDelay - 0.5, 1);
                    _mpv.SetSubDelay(_subDelay);
                    OpenPopup("sub");
                },
                delegate
                {
                    _subDelay = Math.Round(_subDelay + 0.5, 1);
                    _mpv.SetSubDelay(_subDelay);
                    OpenPopup("sub");
                }));

            _popupContent.Children.Add(new TextBlock
            {
                Text = "提示：也可以直接把本地 .ass / .srt / .sup 字幕文件拖进播放画面",
                FontSize = 11,
                Foreground = CinemaTheme.Muted2Brush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(10, 6, 10, 2)
            });
        }

        private UIElement BuildTuneRow(string label, string valText, Action onMinus, Action onPlus)
        {
            var g = new Grid { Margin = new Thickness(10, 4, 10, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            g.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                Foreground = CinemaTheme.MutedBrush,
                VerticalAlignment = VerticalAlignment.Center
            });

            var ctrl = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var minus = CinemaTheme.CreateGlassButton("−", null, 26, 13);
            minus.Width = 30;
            minus.Padding = new Thickness(0);
            minus.Click += delegate { onMinus(); };
            var val = new TextBlock
            {
                Text = valText,
                FontSize = 12,
                Foreground = CinemaTheme.Accent2Brush,
                Width = 48,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var plus = CinemaTheme.CreateGlassButton("+", null, 26, 13);
            plus.Width = 30;
            plus.Padding = new Thickness(0);
            plus.Click += delegate { onPlus(); };
            ctrl.Children.Add(minus);
            ctrl.Children.Add(val);
            ctrl.Children.Add(plus);
            Grid.SetColumn(ctrl, 1);
            g.Children.Add(ctrl);
            return g;
        }

        private void PickLocalSubtitle()
        {
            var dlg = new OpenFileDialog
            {
                Title = "选择字幕文件",
                Filter = "字幕文件 (*.ass;*.ssa;*.srt;*.vtt;*.sup)|*.ass;*.ssa;*.srt;*.vtt;*.sup|所有文件 (*.*)|*.*"
            };
            if (dlg.ShowDialog(this) == true && File.Exists(dlg.FileName))
            {
                LoadLocalSubtitleFile(dlg.FileName);
            }
        }

        private void OnSubtitleDrop(object sender, DragEventArgs e)
        {
            try
            {
                if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files == null) return;
                foreach (var f in files)
                {
                    if (MediaParser.IsSubtitle(f))
                    {
                        LoadLocalSubtitleFile(f);
                        break;
                    }
                }
            }
            catch { }
        }

        private void LoadLocalSubtitleFile(string filePath)
        {
            _subGeneration++;
            try
            {
                byte[] bytes = File.ReadAllBytes(filePath);
                string utf8Path = _store.SaveSubtitleUtf8("local:" + filePath, System.IO.Path.GetFileName(filePath), bytes);
                string shortName = SafeFileNameWithoutExtension(filePath);
                if (!_mpv.AddSubtitle(utf8Path, true, shortName))
                {
                    ShowToast("加载字幕失败：播放器无法解析该字幕文件");
                    return;
                }
                chooseSub=false;
                _activeExternalSubPath = utf8Path;
                _activeExternalSubTitle = shortName;
                _activeCloudSubFid = "";
                _subEnabled = true;
                _mpv.SetSubScale(_subScale);
                _mpv.SetSubDelay(_subDelay);
                UpdateSubBtnState();
                ShowToast("已加载本地字幕：" + System.IO.Path.GetFileName(filePath));
            }
            catch (Exception ex)
            {
                ShowToast("加载字幕失败：" + ex.Message);
            }
        }

        private void BuildEpisodeDrawer()
        {
            _seasonBar.Children.Clear();
            _episodeGrid.Children.Clear();
            if (_item == null) return;

            var seasons = _item.Files.Select(delegate(MediaFile f) { return f.Season ?? _item.Season ?? 1; }).Distinct().OrderBy(delegate(int x) { return x; }).ToList();
            _drawerScroll.ScrollToTop();
            _seasonBar.Visibility = seasons.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            _seasonBar.Columns = Math.Min(4, Math.Max(1, seasons.Count));
            if (seasons.Count > 1)
            {
                foreach (var s in seasons)
                {
                    int ls = s;
                    bool active = ls == _activeSeason;
                    var btn = active
                        ? CinemaTheme.CreateIvoryButton("第 " + ls + " 季", null, 34, 14)
                        : CinemaTheme.CreateGlassButton("第 " + ls + " 季", null, 34, 14);
                    btn.Padding = new Thickness(0);
                    btn.Margin = new Thickness(4);
                    btn.Click += delegate
                    {
                        _activeSeason = ls;
                        BuildEpisodeDrawer();
                    };
                    _seasonBar.Children.Add(btn);
                }
            }

            var eps = SourceChoice.Episodes(_item,_store,_item.GetDisplayFiles("all"))
                .Where(delegate(MediaFile f) { return (f.Season ?? _item.Season ?? 1) == _activeSeason; })
                .OrderBy(delegate(MediaFile f) { return f.Episode ?? 0; })
                .ToList();

            foreach (var ep in eps)
            {
                var lep = ep;
                bool isCur = _file != null && (lep.Fid == _file.Fid ||
                    (lep.Episode.HasValue && _file.Episode.HasValue &&
                     (lep.Season ?? 1) == (_file.Season ?? 1) && lep.Episode.Value == _file.Episode.Value));
                string num = lep.Episode.HasValue ? lep.Episode.Value.ToString("00") : "—";
                var btn = new Button
                {
                    Content = new TextBlock
                    {
                        Text = num,
                        FontSize = 16,
                        FontWeight = FontWeights.Bold,
                        Foreground = isCur ? CinemaTheme.DarkTextBrush : CinemaTheme.TextBrush
                    },
                    Height = 50,
                    Margin = new Thickness(4),
                    Background = isCur ? CinemaTheme.AccentBrush : CinemaTheme.SurfaceBrush,
                    BorderBrush = isCur ? CinemaTheme.AccentBrush : CinemaTheme.LineBrush,
                    BorderThickness = new Thickness(1),
                    ToolTip = lep.Name,
                    Cursor = Cursors.Hand,
                    Template = CinemaTheme.RoundedButtonTemplate(12)
                };
                btn.Click += delegate
                {
                    SaveProgressNow();
                    OpenMedia(_item, lep);
                };
                _episodeGrid.Children.Add(btn);
            }
        }

        /* ==================== SEEK / INPUT / LIFECYCLE ==================== */

        private double TimeFromMouseX(MouseEventArgs e)
        {
            double w = _seekHitArea.ActualWidth;
            if (w <= 0 || _lastDuration <= 0) return 0;
            double x = Math.Max(0, Math.Min(w, e.GetPosition(_seekHitArea).X));
            return (x / w) * _lastDuration;
        }

        private void OnSeekMouseDown(object sender, MouseButtonEventArgs e)
        {
            CancelNext();
            e.Handled = true;
            HideVolumePanel();
            _isDraggingSeek = true;
            _seekHitArea.CaptureMouse();
            _dragSeekTime = TimeFromMouseX(e);
            UpdateSeekPreview(e);
        }

        private void OnSeekMouseMove(object sender, MouseEventArgs e)
        {
            if (_lastDuration <= 0) return;
            UpdateSeekPreview(e);
            if (_isDraggingSeek) _dragSeekTime = TimeFromMouseX(e);
        }

        private void UpdateSeekPreview(MouseEventArgs e)
        {
            double w = _seekHitArea.ActualWidth;
            if (w <= 0 || _lastDuration <= 0) return;
            double x = Math.Max(0, Math.Min(w, e.GetPosition(_seekHitArea).X));
            if (volumePanel.Visibility!=Visibility.Visible) PreviewTime(x,w);
        }

        private void OnSeekMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isDraggingSeek) return;
            e.Handled = true;
            _isDraggingSeek = false;
            _seekHitArea.ReleaseMouseCapture();
            double t = TimeFromMouseX(e);
            metrics.Seek(NowMs());
            _mpv.SeekAbsolute(t);
            if (!_seekHitArea.IsMouseOver) SetSeekHover(false);
            WakeUi();
        }

        private void OnSeekLostMouseCapture(object sender, MouseEventArgs e)
        {
            if (_isDraggingSeek)
            {
                _isDraggingSeek = false;
                if (!_seekHitArea.IsMouseOver) SetSeekHover(false);
            }
        }

        // Scale the three rails together without resizing the pointer target.
        private readonly ScaleTransform _railScale = new ScaleTransform();
        private void SetSeekHover(bool active)
        {
            int ms = active ? 110 : Liquid.ExitMs;
            _railScale.BeginAnimation(ScaleTransform.ScaleYProperty, Liquid.To(active ? 1.5 : 1, ms));
            _seekKnob.BeginAnimation(UIElement.OpacityProperty, Liquid.To(active ? 1 : 0, ms));
            if (!active) _seekTooltip.Visibility = Visibility.Collapsed;
        }

        private void OnRootMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_isMiniMode)
            {
                OnMiniRootMouseDown(e);
                return;
            }
            // Ignore clicks inside bars, stats card, or popups
            if ((nextPanel != null && nextPanel.IsMouseOver) || volumePanel.IsMouseOver || _topBar.IsMouseOver || _bottomBar.IsMouseOver || _popupContainer.IsMouseOver || _episodeDrawer.IsMouseOver || _errorOverlay.IsMouseOver || _statsCard.IsMouseOver)
                return;

            HandleSurfaceClick(e.GetPosition(_root));
        }

        private void OnRootMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (!string.IsNullOrEmpty(_openPopup) || _episodeDrawerOpen || _statsCard.IsMouseOver) return;
            double delta = e.Delta > 0 ? 5 : -5;
            _volSlider.Value = Math.Max(0, Math.Min(100, _volSlider.Value + delta));
            ShowVolumeHud();
            WakeUi();
        }

        internal void SideBack(){
            if(!string.IsNullOrEmpty(_openPopup)||_episodeDrawerOpen){ClosePopups();return;}
            if(_isMiniMode){if(_onToggleMiniMode!=null)_onToggleMiniMode();return;}
            if(_mainOwner!=null)_mainOwner.RememberPlayback(_item,_file);
            ClosePlayer();
        }
        private void OnOverlayKeyDown(object sender, KeyEventArgs e)
        {
            if (pendingEpisode != null)
            {
                if (e.Key == Key.Escape || e.Key == Key.Space || e.Key == Key.K)
                { e.Handled = true; CancelNext(); WakeUi(); return; }
                if (e.Key == Key.Enter && nextPanel != null && !nextPanel.IsKeyboardFocusWithin)
                { e.Handled = true; AdvanceNext(true); return; }
            }
            if(e.Key==Key.BrowserBack||(e.Key==Key.System&&e.SystemKey==Key.Left&&Keyboard.Modifiers==ModifierKeys.Alt)){e.Handled=true;SideBack();return;}
            switch (e.Key)
            {
                case Key.Escape:
                    e.Handled = true;
                    if (_isMiniMode) { if (_onToggleMiniMode != null) _onToggleMiniMode(); }
                    else if (!string.IsNullOrEmpty(_openPopup) || _episodeDrawerOpen) ClosePopups();
                    else ClosePlayer();
                    break;
                case Key.P:
                    e.Handled = true;
                    if (_onToggleMiniMode != null) _onToggleMiniMode();
                    break;
                case Key.Space:
                case Key.K:
                    e.Handled = true;
                    TogglePlayPauseWithFeedback();
                    break;
                case Key.Right:
                    e.Handled = true;
                    SeekWithFeedback(10);
                    break;
                case Key.Left:
                    e.Handled = true;
                    SeekWithFeedback(-10);
                    break;
                case Key.Up:
                    e.Handled = true;
                    _volSlider.Value = Math.Min(100, _volSlider.Value + 5);
                    ShowVolumeHud();
                    WakeUi();
                    break;
                case Key.Down:
                    e.Handled = true;
                    _volSlider.Value = Math.Max(0, _volSlider.Value - 5);
                    ShowVolumeHud();
                    WakeUi();
                    break;
                case Key.F:
                    e.Handled = true;
                    if (_isMiniMode) { if (_onToggleMiniMode != null) _onToggleMiniMode(); }
                    else if (_onToggleFullscreen != null) _onToggleFullscreen();
                    UpdateFullscreenIcon();
                    break;
                case Key.M:
                    e.Handled = true;
                    _muted = !_muted;
                    _mpv.SetMute(_muted);
                    UpdateVolumeIcon();
                    ShowVolumeHud();
                    WakeUi();
                    break;
                case Key.I:
                case Key.Tab:
                    if (_isMiniMode) break;
                    e.Handled = true;
                    ToggleStatsOverlay();
                    break;
            }
        }

        private MediaFile GetAdjacentEpisode(int delta)
        {
            return SourceChoice.Resolve(_item,_store,MainViews.Adjacent(_item,_file,delta));
        }

        private void PlayAdjacentEpisode(int delta)
        {
            var target = GetAdjacentEpisode(delta);
            if (target == null) return;
            SaveProgressNow();
            OpenMedia(_item, target);
        }

        public void SaveProgressNow()
        {
            if (_item == null || _file == null || _isLoadingMedia || (_eofHandled && _mpv.IsEofReached())) return;
            double pos = _mpv.GetTimePos();
            double dur = _mpv.GetDuration();
            if (pos <= 0) pos = _lastTimePos;
            if (dur <= 0) dur = _lastDuration;
            if (dur > 20 && pos > 5)
            {
                _store.SaveProgress(_item.Id, _file.Fid, pos, dur);
            }
        }

        public void ClosePlayer()
        {
            CancelPendingSurfaceGestures();
            CancelNext();
            _loadGeneration++;
            _subGeneration++;
            FlushPendingPrefs();
            SaveProgressNow();
            _isLoadingMedia = false;
            ClosePopups();
            _streamInfo = null;
            _pollTimer.Stop();
            _hideTimer.Stop();
            _fullLeaveTimer.Stop();
            _toastTimer.Stop();
            _volHudTimer.Stop();
            HideVolumePanel(); SetPausePanel(false);
            HideLoading();
            _mpv.CancelPreparation();
            _mpv.StopPlayback();
            try { LocalStreamProxy.Instance.ClearStreams(); } catch { }
            Hide();
            if (_onCloseRequested != null) _onCloseRequested();
        }

        private void WakeUi(int delayMs = 2000)
        {
            _fullLeaveTimer.Stop();
            SetUiVisible(true);
            _hideTimer.Stop();
            _hideTimer.Interval = TimeSpan.FromMilliseconds(_isMiniMode ? 2200 : delayMs);
            _hideTimer.Start();
        }

        private void SetUiVisible(bool visible)
        {
            if (_isMiniMode)
            {
                _uiVisible = visible;
                SetMiniHudVisible(visible);
                return;
            }
            if (_uiVisible == visible) return;
            _uiVisible = visible;
            if (!visible) { HideVolumePanel(); SetPausePanel(false); Keyboard.ClearFocus(); }
            _topBar.IsHitTestVisible = visible;
            _bottomArea.IsHitTestVisible = visible;
            var dur = Liquid.Duration(visible ? Liquid.EnterMs : 210);
            var ease = visible ? _easeOut : _easeIn;

            _topBar.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(visible ? 1.0 : 0.0, dur) { EasingFunction = ease });
            _topBarTx.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(visible ? 0.0 : -8.0, dur) { EasingFunction = ease });

            _bottomArea.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(visible ? 1.0 : 0.0, dur) { EasingFunction = ease });
            _bottomBarTx.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(visible ? 0.0 : 10.0, dur) { EasingFunction = ease });

            Cursor = visible ? Cursors.Arrow : Cursors.None;
        }

        private long _bufferSince = -1;

        // Only debounce the central hint. Playback metrics sample every event.
        private void UpdateBufferHint(bool stalled, bool ready, long now)
        {
            if (!stalled)
            {
                _bufferSince = -1;
                if (ready) HideLoading();
                return;
            }
            if (_bufferSince < 0) _bufferSince = now;
            if (now - _bufferSince >= 300)
            {
                if (_loadingOverlay.Visibility != Visibility.Visible)
                    ShowLoading("正在缓冲…");
                else if (_loadingText.Text != "正在缓冲…")
                    _loadingText.Text = "正在缓冲…";
            }
        }

        private void ShowLoading(string text)
        {
            _bufferSince = -1;
            _loadingText.Text = text;
            if (_loadingOverlay.Visibility != Visibility.Visible)
            {
                _loadingOverlay.Opacity = 0;
                _loadingOverlay.Visibility = Visibility.Visible;
                _loadingOverlay.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1.0, Liquid.Duration(Liquid.EnterMs)) { EasingFunction = _easeOut });
                if (!Liquid.Motion) return;
                for (int di = 0; di < _loadingDots.Count; di++)
                {
                    var pulse = new DoubleAnimation(0.25, 1.0, TimeSpan.FromMilliseconds(520))
                    {
                        AutoReverse = true,
                        RepeatBehavior = RepeatBehavior.Forever,
                        BeginTime = TimeSpan.FromMilliseconds(di * 160),
                        EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                    };
                    _loadingDots[di].BeginAnimation(UIElement.OpacityProperty, pulse);
                }
            }
        }

        private void HideLoading()
        {
            _bufferSince = -1;
            if (_loadingOverlay.Visibility == Visibility.Visible)
            {
                _loadingOverlay.Visibility = Visibility.Collapsed;
                for (int di = 0; di < _loadingDots.Count; di++)
                {
                    _loadingDots[di].BeginAnimation(UIElement.OpacityProperty, null);
                    _loadingDots[di].Opacity = 0.35;
                }
            }
        }

        private void ShowError(string msg)
        {
            metrics.Interrupt(NowMs(),PlaybackMetrics.Phase.Error);
            _errorText.Text = msg;
            _errorOverlay.Visibility = Visibility.Visible;
            WakeUi();
        }

        private void ShowToast(string msg)
        {
            _toastText.Text = msg;
            _toastPill.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1.0, Liquid.Duration(Liquid.EnterMs)) { EasingFunction = _easeOut });
            _toastTx.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0.0, Liquid.Duration(Liquid.EnterMs)) { EasingFunction = _easeOut });
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        private static string FmtTime(double seconds)
        {
            int total = Math.Max(0, (int)Math.Floor(seconds));
            int h = total / 3600;
            int m = (total % 3600) / 60;
            int s = total % 60;
            if (h > 0) return string.Format("{0}:{1:00}:{2:00}", h, m, s);
            return string.Format("{0:00}:{1:00}", m, s);
        }
    }
}

