using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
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
    public partial class MainWindow : Window
    {
        private readonly AppStore _store;
        private readonly QuarkClient _quark;
        private readonly Netdisk115Client _net115;
        private readonly MetadataService _meta;
        private readonly LibraryScanner _scanner;

        private readonly Grid _root;
        private readonly Grid _appLayer;
        private readonly ScrollViewer _pageScroll;
        private readonly ContentControl _pageHost;
        private readonly TranslateTransform _pageTx;
        private readonly StackPanel _navInk=new StackPanel { Orientation=Orientation.Horizontal, IsHitTestVisible=false };
        private int _movieCount=-1, _seriesCount=-1;
        private readonly Border _topBar;
        private readonly StackPanel _navPanel;
        private readonly TextBox _searchBox;
        private readonly Button _syncBtn;
        private readonly Button _avatarBtn;
        private readonly Border _avatarMenu;
        private readonly TranslateTransform _avatarMenuTx;
        private readonly TranslateTransform _toastBannerTx;
        private readonly CubicEase _easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        private readonly QuinticEase _quintOut = new QuinticEase { EasingMode = EasingMode.EaseOut };

        private readonly Grid _loginLayer;
        private LoginView _loginView;

        private readonly Grid _playerLayer;
        private MpvVideoHost _mpvHost;
        private PlayerOverlayWindow _playerOverlay;
        private MiniPlayerWindow _miniPlayer;
        private bool _playerOpen;
        private bool _inMiniMode;
        private bool _wasFullscreenBeforeMini;
        private bool _isFullscreen;
        private bool _togglingFullscreen;
        private WindowState _prevWindowState;
        private WindowStyle _prevWindowStyle;
        private ResizeMode _prevResizeMode;

        private readonly Border _scanToast;
        private readonly TextBlock _scanToastTitle;
        private readonly TextBlock _scanToastDesc;
        private readonly Border _scanProgressFg;
        private readonly Border _scanProgressBg;
        private readonly Button _scanCancelBtn;

        private readonly Border _toastBanner;
        private readonly TextBlock _toastText;
        private readonly DispatcherTimer _toastTimer;
        private readonly DispatcherTimer _libRefreshTimer;
        internal static readonly Brush FloatingPillBrush;
        const double NavTabWidth=84, NavTabHeight=36, NavInset=6, NavRadius=NavTabHeight/2;
        static readonly Brush TabInk=new SolidColorBrush(Color.FromRgb(32,26,19));

        static MainWindow()
        {
            FloatingPillBrush=Liquid.Fade(45,"#E01F2937","#E4141C28","#E80D131D","#E0192330");
        }

        private string _route = "home"; // home | movies | tv | search | detail | settings
        private string _searchQuery = "";
        private string _detailItemId = "";
        private string _prevRoute = "home";
        private bool _authed;
        private bool _checkingUpdate;


        // Smooth inertial vertical scroll for main page
        private double _scrollTargetY;
        private bool _smoothScrollActive;
        private bool _updatingScrollInternally;

        public MainWindow(AppStore store)
        {
            _store = store;
            _quark = new QuarkClient(_store);
            _net115 = new Netdisk115Client(_store);
            _meta = new MetadataService(_store);
            _scanner = new LibraryScanner(_store, _quark, _meta, _net115);

            Presentation.InstallHints();
            Title = Presentation.VersionLabel;
            var work = SystemParameters.WorkArea;
            Width = Math.Min(1400, work.Width * .92);
            Height = Math.Min(880, work.Height * .92);
            MinWidth = 1020;
            MinHeight = 640;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = work.Left + Math.Max(0, (work.Width - Math.Max(MinWidth, Width)) / 2);
            Top = work.Top + Math.Max(0, (work.Height - Math.Max(MinHeight, Height)) / 2);
            WindowState = WindowState.Maximized;
            Background = CinemaTheme.BgBrush;
            Foreground = CinemaTheme.TextBrush;
            FontFamily = CinemaTheme.UiFont;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);

            SourceInitialized += delegate { CinemaTheme.ApplyDarkTitleBar(this); };

            _root = new Grid { Background = CinemaTheme.BgBrush };
            Content = _root;

            /* ==================== MAIN APP LAYER ==================== */
            _appLayer = new Grid { Visibility = Visibility.Collapsed };

            _pageScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                CanContentScroll = false
            };
            _pageTx = new TranslateTransform(0, 0);
            _pageHost = new ContentControl
            {
                HorizontalContentAlignment=HorizontalAlignment.Stretch,
                RenderTransformOrigin = new Point(0.5, 0.08),
                RenderTransform = _pageTx
            };
            Liquid.ScrollStyle(_pageScroll);
            _pageScroll.Content = _pageHost;
            _appLayer.Children.Add(_pageScroll);
            _appLayer.Children.Add(_dissolve);

            // Capture mouse wheel everywhere on the main shell for silky smooth vertical scrolling
            // (unless Shift is held over a horizontal shelf).
            _appLayer.PreviewMouseWheel += OnAppLayerPreviewMouseWheel;
            _pageScroll.PreviewMouseWheel+=delegate{++_restoreId;};
            _pageScroll.PreviewMouseDown+=delegate{++_restoreId;StopScroll();};
            _pageScroll.PreviewKeyDown+=delegate{++_restoreId;StopScroll();};

            // Floating Glass TopBar — transparent chrome so content scrolls cleanly behind fixed controls
            _topBar = new Border
            {
                Height=84,
                VerticalAlignment = VerticalAlignment.Top,
                Background = null,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0)
            };

            _pageScroll.ScrollChanged += delegate
            {
                if (!_updatingScrollInternally && !_smoothScrollActive)
                    _scrollTargetY = _pageScroll.VerticalOffset;
                double p=Math.Max(0,Math.Min(1,(_pageScroll.VerticalOffset-8)/80));
                double ease=p*p*(3-2*p);
                _brandPill.Opacity=ease;
                if (framePill!=null) framePill.Opacity=ease;
            };

            var tbInner = new Grid { MaxWidth = 1480, Margin = new Thickness(58, 0, 58, 0) };
            tbInner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tbInner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tbInner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var leftBrandNav = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var brandWrap = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(-14, 0, 14, 0) };
            _brandPill = new Border
            {
                Height = 42,
                CornerRadius = new CornerRadius(21),
                Background = FloatingPillBrush,
                BorderBrush = Liquid.Rim,
                BorderThickness = new Thickness(1),
                Opacity = 0,
                IsHitTestVisible = false
            };
            brandWrap.Children.Add(_brandPill);

            var brandBtn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(15, 9, 16, 9),
                Margin = new Thickness(0),
                Cursor = Cursors.Hand,
                Template = CinemaTheme.RoundedButtonTemplate(21)
            };
            brandBtn.Content = RialtoBrand.Logo(18.5);
            Liquid.Press(brandBtn);
            brandBtn.Click += delegate { Navigate("home"); };
            brandWrap.Children.Add(brandBtn);
            leftBrandNav.Children.Add(brandWrap);

            _navPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var tabs=new Grid{Margin=new Thickness(NavInset-1)};
            _navMarker=new Border{Width=NavTabWidth,Height=NavTabHeight,CornerRadius=new CornerRadius(NavRadius),HorizontalAlignment=HorizontalAlignment.Left,
                Background=Liquid.Fade(35,"#E8C189","#F8DBAA","#FFF1D8")};
            // The gold surface and the dark text mask share a single animation.
            _navMarker.IsHitTestVisible=false;
            _navMarker.RenderTransform=_navTx;
            _navInk.Clip=new RectangleGeometry(new Rect(0,0,NavTabWidth,NavTabHeight),NavRadius,NavRadius){Transform=_navTx};
            tabs.Children.Add(_navPanel);
            tabs.Children.Add(_navMarker);
            tabs.Children.Add(_navInk);
            // WPF measures the outline radius at the middle of its one-DIP stroke.
            _navGlass=Liquid.Capsule(tabs,NavRadius+NavInset-.5);
            _navGlass.Background=FloatingPillBrush;
            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(_navGlass,true);
            _navGlass.UseLayoutRounding=false;
            _navGlass.SnapsToDevicePixels=false;
            _navGlass.VerticalAlignment=VerticalAlignment.Center;
            _navGlass.HorizontalAlignment=HorizontalAlignment.Center;
            Grid.SetColumnSpan(_navGlass,3);tbInner.Children.Add(_navGlass);Liquid.Shine(_navGlass);
            Grid.SetColumn(leftBrandNav, 0);
            tbInner.Children.Add(leftBrandNav);

            // Search and account controls
            var rightBar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

            var searchBorder = new Border
            {
                Height=38,Width=154,CornerRadius=new CornerRadius(19),
                Background=FloatingPillBrush,BorderBrush=Liquid.Rim,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 12, 0)
            };
            var sg = new Grid();
            sg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            sg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var sic = CinemaTheme.MakeIcon("search", 15, CinemaTheme.MutedBrush);
            sic.Margin = new Thickness(0, 0, 8, 0);
            Grid.SetColumn(sic, 0);
            sg.Children.Add(sic);
            _searchBox = new TextBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = CinemaTheme.TextBrush,
                CaretBrush = CinemaTheme.AccentBrush,
                FontSize = 13,
                VerticalContentAlignment = VerticalAlignment.Center,
                ToolTip = "搜索片名、演员 (Ctrl+K)"
            };
            var placeholder = new TextBlock
            {
                Text = "搜索   Ctrl + K",
                FontSize = 12.5,
                Foreground = CinemaTheme.Muted2Brush,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            _searchBox.TextChanged += delegate { placeholder.Visibility = string.IsNullOrEmpty(_searchBox.Text) ? Visibility.Visible : Visibility.Collapsed; };
            SearchMotion(searchBorder,tbInner);
            searchBorder.PreviewMouseLeftButtonDown+=(s,e)=>{e.Handled=true;OpenFinder();};
            _searchBox.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Enter)
                {
                    string q = _searchBox.Text.Trim();
                    if (q.Length > 0) NavigateQuery("search",q);
                    else if (_route == "search") Navigate("home");
                }
                else if (e.Key == Key.Escape)
                {
                    _searchBox.Text = "";
                    Keyboard.ClearFocus();
                    if (_route == "search") Navigate("home");
                }
            };
            var sInputWrap = new Grid();
            sInputWrap.Children.Add(placeholder);
            sInputWrap.Children.Add(_searchBox);
            Grid.SetColumn(sInputWrap, 1);
            sg.Children.Add(sInputWrap);
            searchBorder.Child = sg;
            rightBar.Children.Add(searchBorder);

            _syncBtn = CinemaTheme.CreateGlassButton("同步", "refresh", 38, 12.5);
            _syncBtn.Background = FloatingPillBrush;
            _syncBtn.MouseLeave += delegate { _syncBtn.Background = FloatingPillBrush; };
            _syncBtn.Margin = new Thickness(0, 0, 12, 0);
            _syncBtn.ToolTip = "极速增量同步（仅扫描新增/变更目录；按住 Ctrl 点击可全量重扫）";
            _syncBtn.Click += delegate
            {
                bool forceFull = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
                TriggerScanSmart(forceFull);
            };
            var syncGlyph=((StackPanel)_syncBtn.Content).Children[0];syncGlyph.RenderTransformOrigin=new Point(.5,.5);syncGlyph.RenderTransform=_spin;
            rightBar.Children.Add(_syncBtn);

            _avatarBtn = new Button
            {
                Width=38,Height=38,Background=Liquid.Fade(45,"#82755D","#44414A","#253343"),
                BorderBrush = new SolidColorBrush(Color.FromArgb(65, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Template = CinemaTheme.RoundedButtonTemplate(19),
                Content = new TextBlock { Text = "Q", FontSize = 14, FontWeight = FontWeights.ExtraBold, Foreground = CinemaTheme.TextBrush }
            };
            _avatarBtn.Click += delegate
            {
                ToggleAvatarMenu(_avatarMenu.Visibility != Visibility.Visible || !_avatarMenu.IsHitTestVisible);
            };
            rightBar.Children.Add(_avatarBtn);

            Grid.SetColumn(rightBar, 2);
            tbInner.Children.Add(rightBar);
            _topBar.Child=tbInner;
            _appLayer.Children.Add(_topBar);


            _avatarMenuTx = new TranslateTransform(0, -8);
            _avatarMenu = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin=new Thickness(0,77,48,0),Width=228,
                CornerRadius=new CornerRadius(21),Background=Liquid.Panel,BorderBrush=Liquid.Rim,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8),
                RenderTransform = _avatarMenuTx,
                Opacity = 0,
                Visibility = Visibility.Collapsed
            };
            _appLayer.Children.Add(_avatarMenu);

            _appLayer.PreviewMouseDown += delegate(object s, MouseButtonEventArgs e)
            {
                if (_avatarMenu.Visibility == Visibility.Visible && !_avatarMenu.IsMouseOver && !_avatarBtn.IsMouseOver)
                    ToggleAvatarMenu(false);
            };

            // Floating Scan Status Card
            _scanToast = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 24, 24),
                Width = 320,
                CornerRadius=new CornerRadius(19),Background=Liquid.Panel,BorderBrush=Liquid.Rim,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16, 14, 16, 14),
                Visibility = Visibility.Collapsed
            };
            var stStack = new StackPanel();
            var stHead = new Grid();
            _scanToastTitle = new TextBlock { Text = "正在同步网盘", FontSize = 13.5, FontWeight = FontWeights.Bold, Foreground = CinemaTheme.TextBrush };
            _scanCancelBtn = new Button
            {
                Content = new TextBlock { Text = "取消", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = CinemaTheme.Accent2Brush },
                HorizontalAlignment = HorizontalAlignment.Right,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Template = CinemaTheme.RoundedButtonTemplate(4)
            };
            _scanCancelBtn.Click += delegate { _scanner.Cancel(); };
            stHead.Children.Add(_scanToastTitle);
            stHead.Children.Add(_scanCancelBtn);
            stStack.Children.Add(stHead);

            _scanToastDesc = new TextBlock { Text = "", FontSize = 12, Foreground = CinemaTheme.MutedBrush, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 10) };
            stStack.Children.Add(_scanToastDesc);

            _scanProgressBg = new Border { Height = 3.5, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Color.FromArgb(45, 255, 255, 255)), ClipToBounds = true };
            _scanProgressFg = new Border { Height = 3.5, Width = 60, CornerRadius = new CornerRadius(2), Background = CinemaTheme.AccentBrush, HorizontalAlignment = HorizontalAlignment.Left };
            _scanProgressBg.Child = _scanProgressFg;
            stStack.Children.Add(_scanProgressBg);
            _scanToast.Child = stStack;
            _appLayer.Children.Add(_scanToast);

            _root.Children.Add(_appLayer);

            /* ==================== LOGIN LAYER ==================== */
            _loginLayer = new Grid { Visibility = Visibility.Collapsed };
            _root.Children.Add(_loginLayer);

            /* ==================== NATIVE MPV PLAYER LAYER ==================== */
            _playerLayer = new Grid { Background = Brushes.Black, Visibility = Visibility.Collapsed };
            _root.Children.Add(_playerLayer);

            /* ==================== GLOBAL TOAST ==================== */
            _toastBannerTx = new TranslateTransform(0, -14);
            _toastBanner = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 76, 0, 0),
                CornerRadius=new CornerRadius(19),Background=Liquid.Panel,
                BorderBrush = CinemaTheme.AccentBorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(18, 9, 18, 9),
                RenderTransform = _toastBannerTx,
                Opacity = 0,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            _toastText = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = CinemaTheme.TextBrush };
            _toastBanner.Child = _toastText;
            _toastBanner.MouseLeftButtonUp+=delegate{if(_toastBanner.IsHitTestVisible){_toastBanner.Visibility=Visibility.Collapsed;Wordmarks.Manage(this,_store);}};
            _root.Children.Add(_toastBanner);

            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.0) };
            _toastTimer.Tick += delegate
            {
                _toastTimer.Stop();
                var fadeOut = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = _easeOut };
                fadeOut.Completed += delegate { if (!_toastTimer.IsEnabled) _toastBanner.Visibility = Visibility.Collapsed; };
                _toastBanner.BeginAnimation(UIElement.OpacityProperty, fadeOut);
                _toastBannerTx.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-12.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = _easeOut });
            };

            /* ==================== EVENTS ==================== */
            _libRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(380) };
            _libRefreshTimer.Tick += delegate
            {
                _libRefreshTimer.Stop();
                if (_authed && !_playerOpen) EpisodeCatalog.Scan(_store, _store.GetLibrarySnapshot());
                if (_authed && !_playerOpen) Wordmarks.Scan(_store, _store.GetLibrarySnapshot());
                RefreshCurrentView();
            };
            _scanner.ProgressChanged += OnScanProgress;
            _scanner.LibraryUpdated += delegate
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (!_libRefreshTimer.IsEnabled) _libRefreshTimer.Start();
                }));
            };

            PreviewKeyDown += OnGlobalKeyDown;
            PreviewMouseDown += SideMouse;
            LocationChanged += delegate { SyncOverlay(); };
            SizeChanged += delegate { SyncOverlay(); };
            StateChanged += OnWindowStateChanged;
            Closing += OnWindowClosing;
            InstallFrame();
            Loaded += OnWindowLoaded;
        }

        private async void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            try
            {
                await _store.EnsureLibraryLoadedAsync();
                if (_quark.HasCookie() || _net115.HasCookie())
                {
                    // Optimistically show library immediately if cached, then validate active cloud sessions in background
                    _authed = true;
                    ShowAppShell();
                    bool anyValid = false;
                    string lastAuthErr = "";
                    if (_quark.HasCookie())
                    {
                        try
                        {
                            await _quark.ValidateAndSaveAsync();
                            anyValid = true;
                        }
                        catch (QuarkAuthException ex) { lastAuthErr = ex.Message; }
                        catch { anyValid = true; }
                    }
                    if (_net115.HasCookie())
                    {
                        try
                        {
                            await _net115.ValidateAndSaveAsync();
                            anyValid = true;
                        }
                        catch (Netdisk115AuthException ex) { if (string.IsNullOrEmpty(lastAuthErr)) lastAuthErr = ex.Message; }
                        catch { anyValid = true; }
                    }
                    if (!anyValid && !string.IsNullOrEmpty(lastAuthErr))
                    {
                        ForgetShelf(); _authed = false;
                        ShowLoginScreen(lastAuthErr);
                        return;
                    }
                    UpdateAvatarDisplay();
                    if (_route == "settings" && !_playerOpen) RenderCurrentView();
                }
                else
                {
                    ShowLoginScreen("");
                }
            }
            catch (Exception ex)
            {
                _store.Log("OnWindowLoaded error: " + ex);
                ShowLoginScreen("初始化失败：" + ex.Message);
            }
        }

        private void ShowLoginScreen(string err)
        {
            if (_playerOpen && _playerOverlay != null) _playerOverlay.ClosePlayer();
            _scanner.Cancel();
            if (_dismissFilms != null) _dismissFilms();
            ResetVisits();
            CancelDetailWarmup();
            EndDissolve();
            _appLayer.Visibility = Visibility.Collapsed;
            _loginLayer.Visibility = Visibility.Visible;
            if (_loginView != null) _loginView.StopTimers();
            _loginLayer.Children.Clear();

            _loginView = new LoginView(
                _quark,
                err,
                delegate
                {
                    _authed = true;
                    ShowAppShell();
                    ShowToast("登录成功，欢迎进入私人影院");
                    if (_store.Library.Count == 0) TriggerScanSmart();
                },
                async delegate(string provider)
                {
                    string cookie = Dialogs.ShowCookieDialog(this, provider);
                    if (string.IsNullOrEmpty(cookie)) return;
                    if (provider == "115")
                    {
                        _net115.SetCookie(cookie, true);
                        try
                        {
                            await _net115.ValidateAndSaveAsync();
                            _authed = true;
                            ShowAppShell();
                            ShowToast("115 网盘登录成功");
                            if (_store.Library.Count == 0) TriggerScanSmart();
                        }
                        catch (Exception ex)
                        {
                            _net115.ClearAuth();
                            ShowToast("115 Cookie 校验失败：" + ex.Message, true);
                        }
                    }
                    else
                    {
                        _quark.SetCookie(cookie, true);
                        try
                        {
                            await _quark.ValidateAndSaveAsync();
                            _authed = true;
                            ShowAppShell();
                            ShowToast("夸克登录成功");
                            if (_store.Library.Count == 0) TriggerScanSmart();
                        }
                        catch (Exception ex)
                        {
                            _quark.ClearAuth();
                            ShowToast("Cookie 校验失败：" + ex.Message, true);
                        }
                    }
                },
                _net115);
            _loginLayer.Children.Add(_loginView);
        }

        private void ShowAppShell()
        {
            if (_loginView != null) { _loginView.StopTimers(); _loginView = null; }
            _loginLayer.Children.Clear();
            _loginLayer.Visibility = Visibility.Collapsed;
            _appLayer.Visibility = Visibility.Visible;
            UpdateAvatarDisplay();
            BuildNavBar();
            RenderCurrentView();
            PlayLaunchReveal();

            // Automatically heal missing posters in background on launch if autoMatch is enabled
            var libSnap = _store.GetLibrarySnapshot();
            if (_store.Config.AutoMatch && !_scanner.IsRunning && libSnap.Count > 0)
            {
                bool hasMissing = libSnap.Any(delegate(MediaItem x)
                {
                    return x.Meta == null || string.IsNullOrEmpty(_store.ResolveCoverLocalPath(x));
                });
                if (hasMissing)
                {
                    var _enrichTask = _scanner.EnrichMissingAsync();
                }
            }
            IdleWarmMpvAsync();
        }

        private bool _mpvIdleWarmed;
        private async void IdleWarmMpvAsync()
        {
            if (_mpvIdleWarmed || _store.GetPrefDouble("fastStart", 1) == 0) return;
            _mpvIdleWarmed = true;
            try
            {
                await Task.Delay(900);
                if (!IsLoaded || _playerOpen) return;
                if (_mpvHost == null)
                {
                    string dll = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "libmpv-2.dll");
                    if (!System.IO.File.Exists(dll)) return;
                    _playerLayer.Visibility = Visibility.Hidden;
                    EnsureVideoHost();
                    _playerLayer.UpdateLayout();
                }
                if (_route == "home" && !_playerOpen) PrewarmHomeTop();
            }
            catch { /* cold init on Play remains available */ }
        }

        private void OnAppLayerPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_playerOpen || !_authed || _films!=null) return;
            // Let Shift+Wheel reach horizontal shelves
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) return;

            e.Handled = true;
            ++_restoreId;
            if (!_smoothScrollActive)
                _scrollTargetY = _pageScroll.VerticalOffset;

            double step = -e.Delta * 1.15;
            _scrollTargetY = Liquid.WheelTarget(_pageScroll.VerticalOffset,_scrollTargetY,step,_pageScroll.ScrollableHeight);

            if (!_smoothScrollActive)
            {
                _smoothScrollActive = true;
                _scrollStamp=0;
                CompositionTarget.Rendering += OnSmoothScrollTick;
            }
        }

        private void OnSmoothScrollTick(object sender, EventArgs e)
        {
            _scrollTargetY=Math.Min(_scrollTargetY,_pageScroll.ScrollableHeight);
            double cur = _pageScroll.VerticalOffset;
            double diff = _scrollTargetY - cur;
            if (Math.Abs(diff) < 0.75)
            {
                _updatingScrollInternally = true;
                _pageScroll.ScrollToVerticalOffset(_scrollTargetY);
                _updatingScrollInternally = false;
                _smoothScrollActive = false;
                CompositionTarget.Rendering -= OnSmoothScrollTick;
                return;
            }
            _updatingScrollInternally = true;
            _pageScroll.ScrollToVerticalOffset(cur + Liquid.ScrollFrame(diff,ref _scrollStamp));
            _updatingScrollInternally = false;
        }

        private void StopScroll()
        {
            if (!_smoothScrollActive) return;
            _smoothScrollActive = false;
            CompositionTarget.Rendering -= OnSmoothScrollTick;
        }

        private void ResetPageScroll()
        {
            ++_restoreId;
            StopScroll();
            _scrollTargetY = 0;
            _pageScroll.ScrollToTop();
        }

        private void UpdateAvatarDisplay()
        {
            string nick = _quark.HasCookie() && _store.Config.User != null && !string.IsNullOrEmpty(_store.Config.User.Nickname)
                ? _store.Config.User.Nickname
                : (_net115.HasCookie() && _store.Config.User115 != null && !string.IsNullOrEmpty(_store.Config.User115.Nickname)
                    ? _store.Config.User115.Nickname : "影院用户");
            string avatarChar = string.IsNullOrEmpty(nick) ? "Q" : System.Globalization.StringInfo.GetNextTextElement(nick, 0);
            _avatarBtn.Content = new TextBlock { Text = avatarChar, FontSize = 14, FontWeight = FontWeights.ExtraBold, Foreground = CinemaTheme.TextBrush };

            var menuStack = new StackPanel();
            var head = new StackPanel { Margin = new Thickness(10, 6, 10, 10) };
            head.Children.Add(new TextBlock { Text = nick, FontSize = 14, FontWeight = FontWeights.Bold, Foreground = CinemaTheme.TextBrush, TextTrimming = TextTrimming.CharacterEllipsis });
            string mem = (_quark.HasCookie() && _net115.HasCookie()) ? "夸克 + 115 双网盘已连接"
                : (_net115.HasCookie() ? "115 网盘已连接"
                : (_store.Config.Member != null && !string.IsNullOrEmpty(_store.Config.Member.MemberType) ? _store.Config.Member.MemberType : "夸克网盘已连接"));
            head.Children.Add(new TextBlock { Text = mem, FontSize = 11.5, Foreground = CinemaTheme.AccentBrush, Margin = new Thickness(0, 2, 0, 0) });
            menuStack.Children.Add(head);
            menuStack.Children.Add(new Border { Height = 1, Background = CinemaTheme.LineBrush, Margin = new Thickness(4, 0, 4, 6) });

            menuStack.Children.Add(MakeMenuItem("settings", "片库与账号设置", false, delegate { _avatarMenu.Visibility = Visibility.Collapsed; Navigate("settings"); }));
            menuStack.Children.Add(MakeMenuItem("picture","素材管理",false,delegate{_avatarMenu.Visibility=Visibility.Collapsed;Wordmarks.Manage(this,_store);}));
            menuStack.Children.Add(MakeMenuItem("scan", "立即同步网盘", false, delegate { _avatarMenu.Visibility = Visibility.Collapsed; TriggerScanSmart(); }));
            menuStack.Children.Add(MakeMenuItem("refresh", "检查更新 (v" + UpdateService.CurrentVersion + ")", false, delegate { _avatarMenu.Visibility = Visibility.Collapsed; DoCheckUpdateAsync(); }));
            menuStack.Children.Add(new Border { Height = 1, Background = CinemaTheme.LineBrush, Margin = new Thickness(4, 6, 4, 6) });
            menuStack.Children.Add(MakeMenuItem("logout", "退出登录", true, delegate { _avatarMenu.Visibility = Visibility.Collapsed; DoLogout(); }));
            _avatarMenu.Child = menuStack;
        }

        private static Button MakeMenuItem(string icon, string label, bool danger, Action onClick)
        {
            var fg = danger ? CinemaTheme.DangerBrush : CinemaTheme.TextBrush;
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var ic = CinemaTheme.MakeIcon(icon, 15, fg);
            ic.Margin = new Thickness(0, 0, 10, 0);
            sp.Children.Add(ic);
            sp.Children.Add(new TextBlock { Text = label, FontSize = 13, Foreground = fg, VerticalAlignment = VerticalAlignment.Center });

            var btn = new Button
            {
                Content = sp,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(10, 9, 10, 9),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Template = CinemaTheme.RoundedButtonTemplate(9)
            };
            btn.MouseEnter += delegate { btn.Background = danger ? CinemaTheme.DangerSoftBrush : CinemaTheme.GlassLightBrush; };
            btn.MouseLeave += delegate { btn.Background = Brushes.Transparent; };
            btn.Click += delegate { if (onClick != null) onClick(); };
            return btn;
        }

        private void BuildNavBar()
        {

            var snap = _store.GetLibrarySnapshot();
            Wordmarks.Scan(_store,snap);
            foreach(var entry in snap)EpisodeCatalog.QueueIntro(_store,_meta,entry);
            EpisodeCatalog.Scan(_store,snap);
            int mc = snap.Count(delegate(MediaItem x) { return x.Kind == "movie"; });
            int tc = snap.Count(delegate(MediaItem x) { return x.Kind == "tv"; });
            string r=NavRoute;
            bool selected=r=="home" || r=="movies" || r=="tv";
            _navMarker.Opacity=_navInk.Opacity=selected?1:0;
            SlideTo(!selected?double.NaN:r=="movies"?NavTabWidth:r=="tv"?2*NavTabWidth:0);
            if(mc==_movieCount && tc==_seriesCount)return;
            _movieCount=mc;
            _seriesCount=tc;
            _navPanel.Children.Clear();
            _navInk.Children.Clear();
            AddNavTab("home", "首页", 0);
            AddNavTab("movies", "电影", mc);
            AddNavTab("tv", "剧集", tc);
        }

        private static StackPanel NavLabel(string label, int count, bool active)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var lblTb = new TextBlock
            {
                Text = label,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = active ? TabInk : CinemaTheme.TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            sp.Children.Add(lblTb);
            if (count > 0)
            {
                sp.Children.Add(new TextBlock
                {
                    Text = count>999?"999+":count.ToString(),
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = active ? TabInk : CinemaTheme.MutedBrush,
                    Margin = new Thickness(5, 1, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            sp.HorizontalAlignment=HorizontalAlignment.Center;
            return sp;
        }

        private void AddNavTab(string id, string label, int count)
        {
            var sp=NavLabel(label,count,false);
            var lblTb=(TextBlock)sp.Children[0];
            _navInk.Children.Add(new Border{Width=NavTabWidth,Height=NavTabHeight,Child=NavLabel(label,count,true),
                HorizontalAlignment=HorizontalAlignment.Center});
            var btn = new Button
            {
                Content = sp,
                Height=NavTabHeight,Width=NavTabWidth,Padding=new Thickness(0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Template = CinemaTheme.RoundedButtonTemplate(4)
            };
            btn.MouseEnter += delegate { lblTb.Foreground = CinemaTheme.Accent2Brush; };
            btn.MouseLeave += delegate { lblTb.Foreground = CinemaTheme.TextBrush; };
            btn.Click += delegate { if(_route==id)ResetPageScroll();else Navigate(id); };
            _navPanel.Children.Add(btn);
        }

        public void Navigate(string route){NavigateQuery(route,route=="search"?_searchQuery:"");}

        private void NavigateQuery(string route,string query)
        {
            RecordVisit(route,null,query);
            _browse=new BrowseMemory();
            _searchQuery=query;_searchBox.Text=query;
            CancelDetailWarmup();
            ForgetShelf();
            if (route != "detail") _prevRoute = _route;
            _route = route;
            BuildNavBar();
            RenderCurrentView(true);
            ResetPageScroll();
        }

        private void OpenDetail(MediaItem item)
        {
            CancelHoverPrewarm();
            if (!IsItemPrepared(item)) CancelDetailWarmup();
            if (item == null) return;
            RecordVisit("detail",item.Id,_searchQuery);
            bool related=_route=="detail";
            if(!related){_shelfMemory=_browse;SaveShelf(item);}
            _browse=new BrowseMemory();
            if(!related)_prevRoute = _route;else _card=null;
            _detailItemId = item.Id;
            _route = "detail";
            BuildNavBar();
            RenderCurrentView(true);
            ResetPageScroll();
            
        }

        private void RefreshCurrentView()
        {
            if (!_authed || _playerOpen) return;
            BuildNavBar();
            var visit=CurrentVisit();
            if(_route=="detail")ForgetShelf();
            RenderCurrentView(false);
            RestorePosition(visit);
        }

        private void ToggleAvatarMenu(bool open)
        {
            bool visible = _avatarMenu.Visibility==Visibility.Visible;
            if (!open && (!visible || !_avatarMenu.IsHitTestVisible)) return;
            double alpha=visible?_avatarMenu.Opacity:0, y=visible?_avatarMenuTx.Y:-7;
            _avatarMenu.IsHitTestVisible=open;
            _avatarMenu.Visibility=Visibility.Visible;
            var fade=Liquid.Between(alpha,open?1:0,open?170:120);
            if (!open) fade.Completed+=delegate {
                if (!_avatarMenu.IsHitTestVisible) _avatarMenu.Visibility=Visibility.Collapsed;
            };
            _avatarMenu.BeginAnimation(OpacityProperty,fade);
            _avatarMenuTx.BeginAnimation(TranslateTransform.YProperty,Liquid.Between(y,open?0:-5,open?190:120));
        }

        private void AnimatePageEntrance(bool isDetail)
        {
            bool tab=_route=="home" || _route=="movies" || _route=="tv";
            var fade=Liquid.Between(tab ? .62:0,1,isDetail?350:220);
            if(isDetail)fade.EasingFunction=_quintOut;
            _pageHost.BeginAnimation(UIElement.OpacityProperty,fade);
            _pageTx.BeginAnimation(TranslateTransform.YProperty,isDetail?null:Liquid.Between(tab?4:9,0,220));
        }

        private void RenderCurrentView(bool animate = false)
        {
            if (!_authed) return;
            var previous=_shownRoute;
            bool dissolve=PrepareDissolve(animate);
            StopFly(); SetNavImage(null);
            if (_route == "home")
            {
                _pageHost.Content = MainViews.BuildHomeView(
                    _store, _meta, _scanner.IsRunning,
                    OpenDetail, OpenPlayer, Navigate, PickFolderAndScan, ScanEntireDrive, delegate { TriggerScanSmart(); });
                if (!historyRefresh && _mpvHost != null && _mpvHost.IsReady) PrewarmHomeTop();
            }
            else if (_route == "movies" || _route == "tv" || _route == "search" || _route=="library")
            {
                string kind = _route == "movies" ? "movie" : (_route == "tv" ? "tv" : "all");
                _pageHost.Content = MainViews.BuildLibraryView(
                    kind, _route == "search" ? _searchQuery : "",
                    _store, _meta, _scanner.IsRunning,
                    OpenDetail, OpenPlayer,
                    delegate { Navigate("home"); },
                    PickFolderAndScan, ScanEntireDrive, _browse);
            }
            else if (_route == "detail")
            {
                var item = _store.GetLibrarySnapshot().Find(delegate(MediaItem x) { return x.Id == _detailItemId; });
                if (item == null)
                {
                    _route = "home";
                    _detailItemId = "";
                    BuildNavBar();
                    _pageHost.Content = MainViews.BuildHomeView(
                        _store, _meta, _scanner.IsRunning,
                        OpenDetail, OpenPlayer, Navigate, PickFolderAndScan, ScanEntireDrive, delegate { TriggerScanSmart(); });
                }
                else
                {
                    _pageHost.Content = MainViews.BuildDetailView(
                        item, _store, _meta,
                        BackToShelf,
                        OpenPlayer, DoRematch, DoRefreshItemMeta, OpenDetail, sourceFocus, _browse);
                    EpisodeCatalog.QueueIntro(_store,_meta,item);
                    if(!historyRefresh)PrewarmStreamAsync(item);
                }
            }
            else if (_route == "settings")
            {
                _pageHost.Content = MainViews.BuildSettingsView(
                    _store, _meta, _scanner.IsRunning,
                    DoRefreshAccount, DoLogout, AddScanRoot, RemoveScanRoot, ToggleAutoMatch,
                    delegate { TriggerScanSmart(false); }, ScanEntireDrive, delegate { _scanner.Cancel(); },
                    DoEnrichMissing, DoClearLibrary, delegate { DoCheckUpdateAsync(); },
                    DoConnect115, DoDisconnect115, AddScanRoot115, TogglePreferOriginalStream, DoConnectQuark,
                    delegate { TriggerScanSmart(true); });
            }
            if(dissolve)StartDissolve(previous);
            else if (animate) AnimatePageEntrance(_route == "detail");
        }

        /* ==================== ACTIONS ==================== */

        private async void DoCheckUpdateAsync()
        {
            if (_checkingUpdate) { ShowToast("正在检查更新，请稍候…"); return; }
            _checkingUpdate = true;
            ShowToast("正在检查 GitHub 最新版本…");
            try
            {
                var info = await UpdateService.CheckForUpdateAsync();
                if (info.HasUpdate)
                {
                    bool restartForUpdate = Dialogs.ShowUpdateDialog(this, info, _store);
                    if (restartForUpdate)
                    {
                        try { _scanner.Cancel(); } catch { }
                        Application.Current.Shutdown();
                    }
                }
                else
                {
                    ShowToast("当前已是最新版本 (v" + UpdateService.CurrentVersion + ")");
                }
            }
            catch (Exception ex)
            {
                _store.Log("CheckUpdate error: " + ex.Message);
                ShowToast("检查更新失败：" + ex.Message, true);
            }
            finally
            {
                _checkingUpdate = false;
            }
        }

        private void TriggerScanSmart(bool forceFull = false)
        {
            if (_scanner.IsRunning) { ShowToast("正在同步片库，请稍候"); return; }
            if (_store.Config.ScanRoots.Count > 0) { var _t = _scanner.StartScanAsync(null, forceFull); }
            else PickFolderAndScan();
        }

        private void PickFolderAndScan()
        {
            string prov = (!_quark.HasCookie() && _net115.HasCookie()) ? "115" : "quark";
            var root = Dialogs.ShowFolderPicker(this, _quark, _net115, prov);
            if (root == null) return;
            _store.Config.ScanRoots = new List<ScanRoot> { root };
            _store.SaveConfig();
            var _t = _scanner.StartScanAsync(_store.Config.ScanRoots);
        }

        private void AddScanRoot()
        {
            if (!_quark.HasCookie()) { ShowToast("请先连接夸克网盘账号", true); return; }
            var root = Dialogs.ShowFolderPicker(this, _quark, _net115, "quark");
            if (root == null) return;
            _store.Config.ScanRoots.RemoveAll(delegate(ScanRoot r) { return (r.Provider ?? "quark") == "quark" && r.Fid == root.Fid; });
            _store.Config.ScanRoots.Add(root);
            _store.SaveConfig();
            ShowToast("已添加夸克目录：" + root.Name);
            RenderCurrentView();
        }

        private void AddScanRoot115()
        {
            if (!_net115.HasCookie()) { DoConnect115(); return; }
            var root = Dialogs.ShowFolderPicker(this, _quark, _net115, "115");
            if (root == null) return;
            _store.Config.ScanRoots.RemoveAll(delegate(ScanRoot r) { return r.Provider == "115" && r.Fid == root.Fid; });
            _store.Config.ScanRoots.Add(root);
            _store.SaveConfig();
            ShowToast("已添加 115 目录：" + root.Name);
            RenderCurrentView();
        }

        private void RemoveScanRoot(string provAndFid)
        {
            string prov = "quark";
            string fid = provAndFid ?? "";
            int idx = fid.IndexOf(':');
            if (idx > 0)
            {
                prov = fid.Substring(0, idx);
                fid = fid.Substring(idx + 1);
            }
            _store.Config.ScanRoots.RemoveAll(delegate(ScanRoot r) { return (r.Provider ?? "quark") == prov && r.Fid == fid; });
            _store.SaveConfig();
            ShowToast("已移除扫描目录");
            RenderCurrentView();
        }

        private void ToggleAutoMatch(bool val)
        {
            _store.Config.AutoMatch = val;
            if(val){Wordmarks.Scan(_store,_store.GetLibrarySnapshot());foreach(var entry in _store.GetLibrarySnapshot())EpisodeCatalog.QueueIntro(_store,_meta,entry);}
            _store.SaveConfig();
        }

        private void TogglePreferOriginalStream(bool val)
        {
            _store.Config.PreferOriginalStream = val;
            _store.SaveConfig();
            ShowToast(val ? "已设为默认优先「原画直链」播放" : "已恢复默认自动选择最佳清晰度");
        }

        private void DoConnect115()
        {
            if (Dialogs.Show115QrLoginDialog(this, _net115))
            {
                UpdateAvatarDisplay();
                RenderCurrentView();
                ShowToast("115 网盘已连接，可添加 115 目录同步片库");
            }
        }

        private void DoDisconnect115()
        {
            if (!Dialogs.ShowConfirm(this, "断开 115 网盘连接？", "将清除本机 115 登录凭据；若尚未连接夸克网盘则返回登录页。", "确认断开", true))
                return;
            _net115.ClearAuth();
            _store.Config.ScanRoots.RemoveAll(delegate(ScanRoot r) { return r.Provider == "115"; });
            _store.SaveConfig();
            if (!_quark.HasCookie())
            {
                ForgetShelf(); _authed = false;
                ShowLoginScreen("");
            }
            else
            {
                UpdateAvatarDisplay();
                RenderCurrentView();
                ShowToast("已断开 115 网盘");
            }
        }

        private async void DoConnectQuark()
        {
            string cookie = Dialogs.ShowCookieDialog(this, "quark");
            if (string.IsNullOrWhiteSpace(cookie)) return;
            _quark.SetCookie(cookie, true);
            try
            {
                await _quark.ValidateAndSaveAsync();
                UpdateAvatarDisplay();
                RenderCurrentView();
                ShowToast("夸克网盘已连接");
            }
            catch (Exception ex)
            {
                _quark.ClearAuth();
                ShowToast("夸克 Cookie 校验失败：" + ex.Message, true);
            }
        }

        private void ScanEntireDrive()
        {
            var all = new List<ScanRoot>();
            if (_quark.HasCookie()) all.Add(new ScanRoot { Provider = "quark", Fid = "0", Name = "夸克全部文件", Path = "/" });
            if (_net115.HasCookie()) all.Add(new ScanRoot { Provider = "115", Fid = "0", Name = "115 全部文件", Path = "/" });
            if (all.Count == 0) all.Add(new ScanRoot { Provider = "quark", Fid = "0", Name = "全部文件", Path = "/" });
            _store.Config.ScanRoots = all;
            _store.SaveConfig();
            var _t = _scanner.StartScanAsync(all);
        }

        private async void DoRefreshAccount()
        {
            try
            {
                if (_quark.HasCookie()) await _quark.ValidateAndSaveAsync();
                if (_net115.HasCookie()) await _net115.ValidateAndSaveAsync();
                UpdateAvatarDisplay();
                if (!_playerOpen) RenderCurrentView();
                ShowToast("账号状态已刷新");
            }
            catch (Exception ex)
            {
                ShowToast(ex.Message, true);
            }
        }

        private void DoLogout()
        {
            CancelDetailWarmup();
            bool hasQuark = _quark.HasCookie();
            bool has115 = _net115.HasCookie();
            string title = (hasQuark && has115) ? "退出夸克账号？" : (has115 && !hasQuark ? "退出当前 115 账号？" : "退出当前夸克账号？");
            if (!Dialogs.ShowConfirm(this, title, "本机片库和观看记录会保留，下次扫码登录即可恢复。", "退出登录", true))
                return;
            _scanner.Cancel();
            if (hasQuark)
            {
                _quark.ClearAuth();
                _store.Config.ScanRoots.RemoveAll(delegate(ScanRoot r) { return string.IsNullOrEmpty(r.Provider) || r.Provider == "quark"; });
                _store.SaveConfig();
            }
            else if (has115)
            {
                _net115.ClearAuth();
                _store.Config.ScanRoots.RemoveAll(delegate(ScanRoot r) { return r.Provider == "115"; });
                _store.SaveConfig();
            }
            if (!_quark.HasCookie() && !_net115.HasCookie())
            {
                ForgetShelf(); _authed = false;
                ShowLoginScreen("");
            }
            else
            {
                UpdateAvatarDisplay();
                RenderCurrentView();
                ShowToast("已退出夸克账号（115 仍保持连接）");
            }
        }

        private async void DoRematch(MediaItem item)
        {
            try
            {
                var res = Dialogs.ShowManualEditDialog(this, item, _store, _meta);
                if (res == null) return;
                if (res.Action == "save_title")
                {
                    item.Title = res.Title;
                    item.Year = res.Year;
                    if (!string.IsNullOrEmpty(res.Kind)) item.Kind = res.Kind;
                    if (item.Meta != null) item.Meta.Title = res.Title;
                    item.ManualLocked = true;
                    item.UpdatedAt = JsonHelper.NowMs();
                    _store.SaveLibrary();
                    ForgetShelf();
                    BuildNavBar();
                    if (!_playerOpen) RenderCurrentView();
                    ShowToast("已保存本地片名并锁定（不改网盘原文件）");
                }
                else if (res.Action == "apply_meta" && res.PickedMeta != null)
                {
                    ShowToast("正在更新海报与详情并锁定…");
                    if (!string.IsNullOrEmpty(res.Kind)) item.Kind = res.Kind;
                    await _meta.ApplySearchResultAsync(item, res.PickedMeta, default(System.Threading.CancellationToken), res.PickedMeta.Img, false, true);
                    if (res.Year.HasValue) item.Year = res.Year;
                    item.ManualLocked = true;
                    _store.SaveLibrary();
                    ForgetShelf();
                    BuildNavBar();
                    if (!_playerOpen) RenderCurrentView();
                    ShowToast("已绑定所选海报并锁定，下次同步不会被覆盖");
                }
                else if (res.Action == "set_cover" && !string.IsNullOrEmpty(res.CustomCoverPath))
                {
                    string covRel = _store.SaveCustomCover(item.Id, res.CustomCoverPath);
                    if (!string.IsNullOrWhiteSpace(res.Title)) item.Title = res.Title;
                    if (res.Year.HasValue) item.Year = res.Year;
                    if (!string.IsNullOrEmpty(res.Kind)) item.Kind = res.Kind;
                    item.Cover = covRel;
                    item.CoverRemote = "";
                    if (item.Meta != null)
                    {
                        item.Meta.Cover = covRel;
                        item.Meta.CoverUrl = "";
                        item.Meta.CoverRemote = "";
                    }
                    item.ManualLocked = true;
                    item.UpdatedAt = JsonHelper.NowMs();
                    _store.SaveLibrary();
                    ForgetShelf();
                    BuildNavBar();
                    if (!_playerOpen) RenderCurrentView();
                    ShowToast("已更换本地自定义海报并锁定");
                }
                else if (res.Action == "unlock")
                {
                    item.ManualLocked = false;
                    _store.SaveLibrary();
                    DoRefreshItemMeta(item);
                }
            }
            catch (Exception ex)
            {
                _store.Log("DoRematch error: " + ex);
                ShowToast("更新影片信息失败：" + ex.Message, true);
            }
        }

        private int _prepareGeneration;
        private bool IsItemPrepared(MediaItem item)
        {
            if (item == null || _mpvHost == null) return false;
            var resume = MainViews.PrimaryResume(item, _store);
            var target = resume != null ? item.Files.Find(f => f.Fid == resume.Fid) : null;
            if (target == null) target = SourceChoice.Primary(item, _store);
            return target != null && _mpvHost.HasPreparedFile(target.Fid);
        }

        private void CancelDetailWarmup()
        {
            CancelHoverPrewarm();
            ++_prepareGeneration;
            if (!_playerOpen && _mpvHost != null) _mpvHost.CancelPreparation();
        }

        private DispatcherTimer _hoverPrewarmTimer;
        private MediaItem _hoverPrewarmItem;
        private string _hoverPrewarmFid;
        private string _lastUrlPrewarmFid = "";
        private long _lastUrlPrewarmAt;

        internal void ScheduleHoverPrewarm(MediaItem item, string fid = null)
        {
            if (item == null || _playerOpen || _store.GetPrefDouble("fastStart", 1) == 0) return;
            _hoverPrewarmItem = item;
            _hoverPrewarmFid = fid;
            if (_hoverPrewarmTimer == null)
            {
                _hoverPrewarmTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(340) };
                _hoverPrewarmTimer.Tick += delegate
                {
                    _hoverPrewarmTimer.Stop();
                    if (_hoverPrewarmItem != null && !_playerOpen)
                        TriggerUrlPrewarmAsync(_hoverPrewarmItem, _hoverPrewarmFid);
                };
            }
            _hoverPrewarmTimer.Stop();
            _hoverPrewarmTimer.Start();
        }

        internal void CancelHoverPrewarm()
        {
            if (_hoverPrewarmTimer != null) _hoverPrewarmTimer.Stop();
            _hoverPrewarmItem = null;
            _hoverPrewarmFid = null;
        }

        internal async void TriggerUrlPrewarmAsync(MediaItem item, string fid = null)
        {
            if (item == null || _playerOpen || _store.GetPrefDouble("fastStart", 1) == 0) return;
            try
            {
                MediaFile target = !string.IsNullOrEmpty(fid) ? item.Files.Find(f => f.Fid == fid) : null;
                if (target == null)
                {
                    var resume = MainViews.PrimaryResume(item, _store);
                    target = resume != null ? item.Files.Find(f => f.Fid == resume.Fid) : null;
                }
                if (target == null) target = SourceChoice.Primary(item, _store);
                if (target == null || string.IsNullOrEmpty(target.Fid)) return;

                long now = JsonHelper.NowMs();
                if (target.Fid == _lastUrlPrewarmFid && now - _lastUrlPrewarmAt < 45000) return;
                _lastUrlPrewarmFid = target.Fid;
                _lastUrlPrewarmAt = now;

                string pref = _store.GetPrefStr("quality", "auto");
                if (string.Equals(target.Provider, "115", StringComparison.OrdinalIgnoreCase))
                {
                    if (_net115 != null && _net115.HasCookie())
                        await _net115.GetPlayStreamAsync(target.Fid, pref);
                }
                else if (_quark.HasCookie())
                {
                    await _quark.GetTranscodeStreamAsync(target.Fid, pref);
                }
            }
            catch { /* lightweight URL prewarm is strictly best-effort */ }
        }

        private void PrewarmHomeTop()
        {
            if (!_authed || _playerOpen || _route != "home" || _store.GetPrefDouble("fastStart", 1) == 0) return;
            var items = _store.GetLibrarySnapshot();
            if (items == null || items.Count == 0) return;

            MediaItem topItem = null;
            long bestAt = long.MinValue;
            foreach (var it in items)
            {
                if (_store.IsHidden(it.Id)) continue;
                var r = MainViews.PrimaryResume(it, _store);
                if (r != null && r.At > bestAt)
                {
                    bestAt = r.At;
                    topItem = it;
                }
            }
            if (topItem == null)
            {
                var slides = Panorama.SelectSlides(items, _store);
                if (slides != null && slides.Count > 0) topItem = slides[0];
            }
            if (topItem != null) PrewarmStreamAsync(topItem, true);
        }

        private async void PrewarmStreamAsync(MediaItem item, bool fromHome = false)
        {
            if (item == null || _playerOpen || _store.GetPrefDouble("fastStart", 1) == 0) return;
            int gen = ++_prepareGeneration;
            try
            {
                var resume = MainViews.PrimaryResume(item, _store);
                var target = resume != null ? item.Files.Find(f => f.Fid == resume.Fid) : null;
                if (target == null) target = SourceChoice.Primary(item,_store);
                if (target == null) return;
                if (_mpvHost != null && _mpvHost.HasPreparedFile(target.Fid)) return;
                bool is115 = string.Equals(target.Provider, "115", StringComparison.OrdinalIgnoreCase);
                if (is115 ? !_net115.HasCookie() : !_quark.HasCookie()) return;
                await Task.Delay(fromHome ? 450 : 150);
                bool stillOnRoute = fromHome ? (_route == "home") : (_route == "detail" && _detailItemId == item.Id);
                if (gen != _prepareGeneration || _playerOpen || !stillOnRoute) return;
                string pref = _store.GetPrefStr("quality", "auto");
                EpisodeCatalog.DeferForWarmup();
                PlayStreamInfo stream = is115
                    ? await _net115.GetPlayStreamAsync(target.Fid, pref)
                    : await _quark.GetTranscodeStreamAsync(target.Fid, pref);
                stillOnRoute = fromHome ? (_route == "home") : (_route == "detail" && _detailItemId == item.Id);
                if (gen != _prepareGeneration || _playerOpen || !stillOnRoute
                    || stream == null || stream.Selected == null || stream.Selected.Resolution != "raw") return;

                if (_mpvHost == null || !_mpvHost.IsReady)
                {
                    _playerLayer.Visibility = Visibility.Hidden;
                    EnsureVideoHost();
                    _playerLayer.UpdateLayout();
                }
                var saved = _store.GetFileProgress(item.Id, target.Fid);
                double start = saved != null && saved.Resumable ? saved.Time : 0;
                string ck = is115
                    ? (!string.IsNullOrEmpty(stream.Selected.Cookie) ? stream.Selected.Cookie : _net115.Cookie)
                    : _quark.Cookie;
                string orig = is115 ? Netdisk115Client.ORIGIN_115 : "https://pan.quark.cn";
                string fid = target.Fid;
                Func<System.Threading.CancellationToken, Task<LocalStreamProxy.StreamRefreshResult>> refreshCb = is115
                    ? (Func<System.Threading.CancellationToken, Task<LocalStreamProxy.StreamRefreshResult>>)(async delegate(System.Threading.CancellationToken token)
                    {
                        var dl = await _net115.GetDownloadUrlWithCookieAsync(fid, true, token).ConfigureAwait(false);
                        return dl != null ? new LocalStreamProxy.StreamRefreshResult { Url = dl.Item1, Cookie = dl.Item2 } : null;
                    })
                    : (Func<System.Threading.CancellationToken, Task<LocalStreamProxy.StreamRefreshResult>>)(async delegate(System.Threading.CancellationToken token)
                    {
                        string u = await _quark.GetDownloadUrlAsync(fid, true, token).ConfigureAwait(false);
                        return !string.IsNullOrEmpty(u) ? new LocalStreamProxy.StreamRefreshResult { Url = u, Cookie = _quark.Cookie } : null;
                    });
                _mpvHost.PrepareRaw(stream, target, ck, start, orig, refreshCb);
            }
            catch { /* a cold open remains available */ }
        }

        private async void DoRefreshItemMeta(MediaItem item)
        {
            try
            {
                _meta.ClearFailedCooldown(item);
                ShowToast("正在刷新影片信息与简介…");
                bool ok = false;
                if (item.Meta != null && !string.IsNullOrEmpty(item.Meta.DoubanId)
                    && (item.ManualLocked || item.Meta.Source == "imdb" || string.IsNullOrWhiteSpace(item.Meta.Intro) || MetadataService.NeedsOverseasEnglishPoster(item)))
                {
                    ok = await _meta.EnrichExistingMetaAsync(item);
                    if (item.Meta!=null && string.IsNullOrWhiteSpace(item.Meta.Intro)){
                        if(ok){_store.SaveLibrary();ForgetShelf();RenderCurrentView(false);}
                        EpisodeCatalog.QueueIntro(_store,_meta,item,true);
                        ShowToast("正在后台查找中文简介");
                        return;
                    }
                    if (!ok && item.ManualLocked)
                    {
                        ShowToast("已锁定影片信息已是最新（如需换绑请点「编辑片名 / 手动匹配」）");
                        return;
                    }
                }
                if (!ok)
                {
                    ok = await _meta.MatchAndApplyAsync(item);
                }
                if (ok)
                {
                    _store.SaveLibrary();
                    ForgetShelf(); if (!_playerOpen) RenderCurrentView(false);
                    ShowToast("已更新海报、简介与评分");
                }
                else
                {
                    ShowToast("未找到匹配，可点击「编辑片名 / 手动匹配」手动搜索", true);
                }
            }
            catch (Exception ex)
            {
                _store.Log("DoRefreshItemMeta error: " + ex);
                ShowToast("刷新失败：" + ex.Message, true);
            }
        }

        private async void DoEnrichMissing()
        {
            try
            {
                ShowToast("正在后台补全缺失海报…");
                var r = await _scanner.EnrichMissingAsync();
                if (!_playerOpen) RenderCurrentView();
                ShowToast("已补全 " + r.Item1 + " / " + r.Item2 + " 部影片信息");
            }
            catch (Exception ex)
            {
                _store.Log("DoEnrichMissing error: " + ex);
                ShowToast("补全失败：" + ex.Message, true);
            }
        }

        private void DoClearLibrary()
        {
            if (!Dialogs.ShowConfirm(this, "清空当前片库？", "只会清除本机索引，不会删除网盘里的任何视频文件。", "确认清空", true))
                return;
            _scanner.Cancel();
            _store.ReplaceLibrary(new List<MediaItem>());
            _store.SaveLibrary();
            _store.ClearDirCache();
            _meta.ClearAllFailedCooldowns();
            ResetVisits();
            BuildNavBar();
            Navigate("home");
            ShowToast("片库已清空");
        }

        private HashSet<string> _beforeSync;
        private void OnScanProgress(ScanProgressState st)
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                SyncMotion(st.Running);
                if (st.Running)
                {
                    if(_beforeSync==null)_beforeSync=new HashSet<string>(_store.GetLibrarySnapshot().Select(i=>i.Id));
                    _scanToast.Visibility = Visibility.Visible;
                    _scanCancelBtn.Visibility = Visibility.Visible;
                    _scanToastTitle.Text = st.Phase == "metadata"
                        ? ("匹配海报 (" + st.MetadataDone + "/" + st.MetadataTotal + ")")
                        : ("同步片库 · 已发现 " + st.FilesFound + " 个视频");
                    _scanToastDesc.Text = st.Message;
                    double pct = (st.Phase == "metadata" && st.MetadataTotal > 0)
                        ? ((double)st.MetadataDone / st.MetadataTotal)
                        : 0.45;
                    _scanProgressFg.Width = Math.Max(24, _scanProgressBg.ActualWidth * pct);
                }
                else
                {
                    _scanToast.Visibility = Visibility.Collapsed;
                    var before=_beforeSync;_beforeSync=null;
                    if (st.Phase == "done") ShowToast(st.Message+(before==null?"":"    新增 "+_store.GetLibrarySnapshot().Count(i=>!before.Contains(i.Id))+" 部")+"\n"+Wordmarks.Summary(_store)+"    查看素材");
                    else if (st.Phase == "error") ShowToast(st.Message, true);
                    RefreshCurrentView();
                }
            }));
        }

        /* ==================== NATIVE MPV PLAYER HOSTING ==================== */

        private void EnsureVideoHost()
        {
            if (_mpvHost == null)
            {
                _mpvHost = new MpvVideoHost(_store);
                _playerLayer.Children.Add(_mpvHost);
            }
        }

        private void EnsurePlayerInitialized()
        {
            EnsureVideoHost();
            if (_playerOverlay == null)
            {
                _playerOverlay = new PlayerOverlayWindow(
                    this, _store, _quark, _mpvHost,
                    ClosePlayer, ToggleFullscreen, delegate { return _isFullscreen; }, _net115, ToggleMiniMode, ToggleMiniFullscreenByDoubleClick);
            }
        }

        private async void PrimeOnClickAsync(MediaFile file)
        {
            if (file == null || string.IsNullOrEmpty(file.Fid)) return;
            try
            {
                string pref = _store.GetPrefStr("quality", "auto");
                if (string.Equals(file.Provider, "115", StringComparison.OrdinalIgnoreCase))
                {
                    if (_net115 != null && _net115.HasCookie())
                        await _net115.GetPlayStreamAsync(file.Fid, pref);
                }
                else if (_quark.HasCookie())
                {
                    await _quark.GetTranscodeStreamAsync(file.Fid, pref);
                }
            }
            catch { /* ReloadCurrentAsync displays errors on the active player */ }
        }

        private void OpenPlayer(MediaItem item, string fid)
        {
            if (item == null || item.Files.Count == 0)
            {
                ShowToast("没有可播放的视频文件", true);
                return;
            }
            var file = (!string.IsNullOrEmpty(fid) ? item.Files.Find(delegate(MediaFile f) { return f.Fid == fid; }) : null) ?? SourceChoice.Primary(item,_store);

            if(!_replaying)_future.Clear();
            long clickedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            CancelHoverPrewarm();
            ++_prepareGeneration;
            if (_mpvHost != null && !_mpvHost.HasPreparedFile(file.Fid)) _mpvHost.CancelPreparation();
            EpisodeCatalog.Pause(true);
            Wordmarks.Pause(true);
            PrimeOnClickAsync(file);
            EnsurePlayerInitialized();
            if (_playerOpen)
            {
                if (_inMiniMode)
                {
                    bool samePlaying = item.Id == _playerOverlay.CurrentItemId && file.Fid == _playerOverlay.CurrentFid;
                    ExitMiniMode(true);
                    if (samePlaying) return;
                }
                _playerOverlay.OpenMedia(item, file, clickedAt);
                _playerOverlay.Activate();
                return;
            }
            StopScroll();
            ClearClosingPanel();
            _playerOverlay.BeginPlaybackSession();
            _playerOpen = true;
            EndDissolve();
            _appLayer.Visibility = Visibility.Collapsed;
            _playerLayer.Visibility = Visibility.Visible;

            // Ensure HWND is created before calling OpenMedia
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate
            {
                if (!_playerOpen || !IsLoaded) return;
                if (!string.IsNullOrEmpty(_mpvHost.InitError))
                {
                    ShowToast(_mpvHost.InitError, true);
                    ClosePlayer();
                    return;
                }
                EnterFullscreen();
                _playerOverlay.Show();
                SyncOverlay();
                _playerOverlay.OpenMedia(item, file, clickedAt);
                _playerOverlay.UpdateFullscreenIcon();
                _playerOverlay.Activate();
            }));
        }

        private void ToggleMiniMode()
        {
            if (!_playerOpen || _playerOverlay == null || _mpvHost == null) return;
            if (_inMiniMode) ExitMiniMode(true, false);
            else EnterMiniMode();
        }

        private void ToggleMiniFullscreenByDoubleClick()
        {
            if (!_playerOpen || _playerOverlay == null || _mpvHost == null) return;
            if (_inMiniMode) ExitMiniMode(true, true);
            else EnterMiniMode();
        }

        private void EnterMiniMode()
        {
            if (!_playerOpen || _inMiniMode || _mpvHost == null || _playerOverlay == null) return;
            if (_mpvHost.ChildHwnd == IntPtr.Zero) return;

            _inMiniMode = true;
            _wasFullscreenBeforeMini = _isFullscreen;

            if (_miniPlayer == null)
            {
                _miniPlayer = new MiniPlayerWindow(
                    delegate
                    {
                        if (_playerOverlay != null) _playerOverlay.ClosePlayer();
                        else ClosePlayer();
                    },
                    delegate(double left, double top, double width)
                    {
                        try
                        {
                            _store.SavePref("miniLeft", Math.Round(left));
                            _store.SavePref("miniTop", Math.Round(top));
                            _store.SavePref("miniWidth", Math.Round(width));
                        }
                        catch { }
                    });
            }

            if (_isFullscreen) ExitFullscreen();
            _playerLayer.Visibility = Visibility.Collapsed;
            _appLayer.Opacity = 1.0;
            _appLayer.Visibility = Visibility.Visible;
            UpdateFrame();

            double aspect = _mpvHost.GetVideoAspectRatio();
            _miniPlayer.PlaceInitialBounds(_store, aspect);
            _miniPlayer.BindAttachedWindows(_mpvHost, _playerOverlay);
            _miniPlayer.Show();

            int cw, ch;
            _miniPlayer.GetClientSizePx(out cw, out ch);
            _mpvHost.AttachToParent(_miniPlayer.Hwnd, cw, ch);

            _playerOverlay.Owner = _miniPlayer;
            _playerOverlay.SetMiniMode(true, _miniPlayer);
            if (!_playerOverlay.IsVisible) _playerOverlay.Show();
            _miniPlayer.SetPinned(true);
            _miniPlayer.SyncAttachedWindows();
            _playerOverlay.Activate();

            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate
            {
                if (_inMiniMode && _miniPlayer != null && _miniPlayer.IsVisible)
                {
                    _miniPlayer.ApplyTopmostWin32(_miniPlayer.IsPinned);
                    _miniPlayer.SyncAttachedWindows();
                }
            }));
        }

        private void ExitMiniMode(bool restoreFullView, bool forceFullscreen = false)
        {
            if (!_inMiniMode) return;
            _inMiniMode = false;

            if (_miniPlayer != null)
            {
                _miniPlayer.ApplyTopmostWin32(false);
                _miniPlayer.UnbindAttachedWindows();
            }
            if (_playerOverlay != null)
            {
                _playerOverlay.SetMiniMode(false, null);
                _playerOverlay.Topmost = false;
                _playerOverlay.Owner = this;
            }

            if (restoreFullView)
            {
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                _appLayer.Visibility = Visibility.Collapsed;
                _playerLayer.Visibility = Visibility.Visible;
                if (_mpvHost != null) _mpvHost.RestoreOriginalParent();
                if (_miniPlayer != null && _miniPlayer.IsVisible) _miniPlayer.Hide();

                if (forceFullscreen || _wasFullscreenBeforeMini) EnterFullscreen();
                else UpdateFrame();

                Activate();
                if (_playerOverlay != null)
                {
                    if (!_playerOverlay.IsVisible) _playerOverlay.Show();
                    SyncOverlay();
                    _playerOverlay.UpdateFullscreenIcon();
                    _playerOverlay.Activate();
                }

                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate
                {
                    if (_playerOpen && !_inMiniMode)
                    {
                        if (_mpvHost != null) _mpvHost.UpdateWindowPos();
                        SyncOverlay();
                        if (_playerOverlay != null && _playerOverlay.IsVisible) _playerOverlay.Activate();
                    }
                }));
            }
            else
            {
                if (_mpvHost != null) _mpvHost.RestoreOriginalParent();
                if (_miniPlayer != null && _miniPlayer.IsVisible) _miniPlayer.Hide();
            }
        }

        private void ClosePlayer()
        {
            bool wasMini = _inMiniMode;
            if (_inMiniMode) ExitMiniMode(false);
            if (_isFullscreen) ExitFullscreen();
            _playerOpen = false;
            UpdateFrame();
            EpisodeCatalog.Pause(false);
            Wordmarks.Pause(false);
            foreach(var entry in _store.GetLibrarySnapshot())EpisodeCatalog.QueueIntro(_store,_meta,entry);
            EpisodeCatalog.Scan(_store,_store.GetLibrarySnapshot());
            _playerLayer.Visibility = Visibility.Collapsed;
            if (!wasMini)
            {
                _appLayer.Opacity = 0;
                _appLayer.Visibility = Visibility.Visible;
                _appLayer.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = _easeOut });
                Activate();
            }
            else
            {
                _appLayer.Opacity = 1;
                _appLayer.Visibility = Visibility.Visible;
            }
            ReturnFromPlayback(_playerOverlay.PlayedItemId, _playerOverlay.PlayedFid);
        }

        private void SyncOverlay()
        {
            if (_inMiniMode)
            {
                if (_miniPlayer != null && _miniPlayer.IsVisible) _miniPlayer.SyncAttachedWindows();
                return;
            }
            if (_playerOpen && _playerOverlay != null && _playerOverlay.IsVisible)
            {
                _playerOverlay.SyncBoundsTo(_playerLayer);
            }
        }

        private void ToggleFullscreen()
        {
            if (_isFullscreen) ExitFullscreen();
            else EnterFullscreen();
        }

        private void EnterFullscreen()
        {
            if (_isFullscreen) return;
            _prevWindowStyle = WindowStyle;
            _prevWindowState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
            _prevResizeMode = ResizeMode;

            _togglingFullscreen = true;
            try
            {
                // WPF bug workaround: if already Maximized, must restore to Normal first
                // so Windows recalculates the borderless maximized bounds over the taskbar.
                if (WindowState == WindowState.Maximized)
                {
                    WindowState = WindowState.Normal;
                }
                System.Windows.Shell.WindowChrome.SetWindowChrome(this,null);
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                WindowState = WindowState.Maximized;
                _isFullscreen = true;
            }
            finally
            {
                _togglingFullscreen = false;
                UpdateFrame();
            }
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate
            {
                SyncOverlay();
                if (_playerOverlay != null && _playerOverlay.IsVisible) _playerOverlay.Activate();
            }));
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(SyncOverlay));
        }

        private void ExitFullscreen()
        {
            if (!_isFullscreen) return;
            _togglingFullscreen = true;
            try
            {
                if (_prevWindowState == WindowState.Maximized)
                {
                    WindowState = WindowState.Normal;
                }
                WindowStyle = _prevWindowStyle;
                ResizeMode = _prevResizeMode;
                System.Windows.Shell.WindowChrome.SetWindowChrome(this,frame);
                WindowState = _prevWindowState;
                _isFullscreen = false;
                CinemaTheme.ApplyDarkTitleBar(this);
            }
            finally
            {
                _togglingFullscreen = false;
                UpdateFrame();
            }
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(SyncOverlay));
        }

        private void OnWindowStateChanged(object sender, EventArgs e)
        {
            if (_togglingFullscreen) return;
            if (_inMiniMode) return;
            if (!_playerOpen || _playerOverlay == null) return;
            if (WindowState == WindowState.Minimized) _playerOverlay.Hide();
            else
            {
                _playerOverlay.Show();
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(SyncOverlay));
            }
        }

        private void OnGlobalKeyDown(object sender, KeyEventArgs e)
        {
            if(e.Key==Key.BrowserBack||e.Key==Key.BrowserForward||(e.Key==Key.System&&Keyboard.Modifiers==ModifierKeys.Alt&&(e.SystemKey==Key.Left||e.SystemKey==Key.Right))){
                e.Handled=true;Travel(e.Key==Key.BrowserForward||e.SystemKey==Key.Right);return;
            }
            if(_films!=null){if(e.Key==Key.Escape){e.Handled=true;_dismissFilms();}return;}
            if (_playerOpen && !_inMiniMode) return;
            if(e.Key==Key.Escape && _route=="detail" && !_searchBox.IsKeyboardFocusWithin){
                e.Handled=true;BackToShelf();return;
            }
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && e.Key == Key.K)
            {
                e.Handled = true;
                OpenFinder();
            }
        }

        private void ShowToast(string msg, bool error = false)
        {
            _toastBanner.IsHitTestVisible=msg!=null && msg.EndsWith("查看素材");
            _toastBanner.Cursor=_toastBanner.IsHitTestVisible?Cursors.Hand:Cursors.Arrow;
            _toastText.Text = msg;
            _toastText.Foreground = error ? CinemaTheme.DangerBrush : CinemaTheme.TextBrush;
            _toastBanner.BorderBrush = error ? CinemaTheme.DangerBrush : CinemaTheme.AccentBorderBrush;
            _toastBanner.Visibility = Visibility.Visible;
            _toastBanner.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(200)) { EasingFunction = _easeOut });
            _toastBannerTx.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-14.0, 0.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = _quintOut });
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        private void OnWindowClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            EpisodeCatalog.Pause(true);
            try
            {
                _scanner.Cancel();
                _toastTimer.Stop();
                _libRefreshTimer.Stop();
                if (_smoothScrollActive)
                {
                    _smoothScrollActive = false;
                    CompositionTarget.Rendering -= OnSmoothScrollTick;
                }
                if (_loginView != null) _loginView.StopTimers();
                if (_inMiniMode) ExitMiniMode(false);
                if (_miniPlayer != null)
                {
                    _miniPlayer.AllowTrueClose();
                    _miniPlayer.Close();
                    _miniPlayer = null;
                }
                if (_playerOverlay != null)
                {
                    _playerOverlay.FlushPendingPrefs();
                    if (_playerOpen) _playerOverlay.SaveProgressNow();
                    _playerOverlay.AllowTrueClose();
                    _playerOverlay.Close();
                }
                if (_mpvHost != null) { _mpvHost.CancelPreparation(); _mpvHost.Shutdown(); }
                LocalStreamProxy.Instance.Dispose();
            }
            catch { }
        }
    }
}





