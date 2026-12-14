using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Rialto
{
    public class LoginView : Grid
    {
        private readonly QuarkClient _quark;
        private readonly Netdisk115Client _net115;
        private readonly Action _onLoginSuccess;
        private readonly Action<string> _onCookieClick;

        private string _provider = "quark"; // "quark" | "115"
        private readonly Button _tabQuark;
        private readonly Button _tab115;
        private readonly TextBlock _cardTitle;
        private readonly TextBlock _cardSub;
        private readonly Image _qrImage;
        private readonly Border _qrOverlay;
        private readonly TextBlock _qrOverlayText;
        private readonly Button _qrRefreshBtn;
        private readonly TextBlock _statusText;
        private readonly TextBlock _countdownText;
        private readonly Ellipse _statusDot;
        private readonly TextBlock _errorBanner;

        private readonly DispatcherTimer _pollTimer;
        private readonly DispatcherTimer _secTimer;
        private QrSessionInfo _session;
        private Qr115SessionInfo _session115;
        private int _remainSec;
        private bool _polling;
        private bool _disposed;
        private int _qrRequestId;
        private CancellationTokenSource _qrCts;

        public LoginView(QuarkClient quark, string initialError, Action onLoginSuccess, Action<string> onCookieClick, Netdisk115Client net115 = null)
        {
            _quark = quark;
            _net115 = net115;
            _onLoginSuccess = onLoginSuccess;
            _onCookieClick = onCookieClick;

            Background = Liquid.Base;

            // Soft ambient light
            var glow1 = new Ellipse
            {
                Width = 680,
                Height = 680,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(-220, -240, 0, 0),
                IsHitTestVisible = false,
                Fill = new RadialGradientBrush(Color.FromArgb(42, 221, 186, 139), Color.FromArgb(0, 221, 186, 139))
            };
            var glow2 = new Ellipse
            {
                Width = 560,
                Height = 560,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, -200, -220),
                IsHitTestVisible = false,
                Fill = new RadialGradientBrush(Color.FromArgb(24, 221, 186, 139), Color.FromArgb(0, 221, 186, 139))
            };
            Children.Add(glow1);
            Children.Add(glow2);

            var center = new Grid
            {
                MaxWidth = 1000,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(40)
            };
            center.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
            center.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
            center.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(385) });

            /* ---- Left editorial column ---- */
            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };

            var brandRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 26) };
            brandRow.Children.Add(RialtoBrand.Logo(28));
            left.Children.Add(brandRow);

            var h1 = new TextBlock
            {
                FontSize = 42,
                FontWeight = FontWeights.ExtraBold,
                LineHeight = 52,
                Foreground = CinemaTheme.TextBrush,
                Margin = new Thickness(0, 0, 0, 16)
            };
            h1.Inlines.Add(new System.Windows.Documents.Run("连接夸克 / 115 网盘，\n开启你的"));
            h1.Inlines.Add(new System.Windows.Documents.Run("私人影院") { Foreground = CinemaTheme.AccentBrush });
            left.Children.Add(h1);

            left.Children.Add(new TextBlock
            {
                Text = "Windows 原生桌面影院客户端。同时支持夸克网盘与 115 网盘直连，扫码登录一次，即可自动整理电影剧集、匹配精美海报墙并硬解播放 4K 原画与内嵌字幕。",
                FontSize = 14.5,
                LineHeight = 24,
                Foreground = CinemaTheme.MutedBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 28)
            });

            left.Children.Add(BuildPillar("cloud", "原生直连网盘", "无需下载占硬盘，4K / 超清 / 高清自由无缝切换"));
            left.Children.Add(BuildPillar("sparkles", "智能海报墙", "自动识别剧集分季、匹配海报评分与演职员表"));
            left.Children.Add(BuildPillar("subtitles", "原生 libmpv 硬件解码", "完美渲染 ASS / SSA / SRT 字幕，支持拖拽加载与同步微调"));

            _errorBanner = new TextBlock
            {
                Text = initialError ?? "",
                FontSize = 13,
                Foreground = CinemaTheme.DangerBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 14, 0, 0),
                Visibility = string.IsNullOrEmpty(initialError) ? Visibility.Collapsed : Visibility.Visible
            };
            left.Children.Add(_errorBanner);

            Grid.SetColumn(left, 0);
            center.Children.Add(left);

            /* ---- Right QR Login Card ---- */
            var card = new Border
            {
                CornerRadius = new CornerRadius(26),
                Background = Liquid.Glass,
                BorderBrush = Liquid.Rim,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(28, 30, 28, 22)
            };
            var cardStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };

            // Provider tabs: 夸克网盘 | 115 网盘
            var tabWrap = new Border
            {
                CornerRadius = new CornerRadius(19),
                Background = Liquid.Panel,
                BorderBrush = CinemaTheme.LineBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(3),
                Margin = new Thickness(0, 0, 0, 16),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var tabRow = new StackPanel { Orientation = Orientation.Horizontal };
            _tabQuark = new Button
            {
                Content = new TextBlock { Text = "夸克网盘", FontSize = 12.5, FontWeight = FontWeights.Bold },
                Height = 30,
                Padding = new Thickness(16, 0, 16, 0),
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand,
                Template = CinemaTheme.RoundedButtonTemplate(15)
            };
            _tab115 = new Button
            {
                Content = new TextBlock { Text = "115 网盘", FontSize = 12.5, FontWeight = FontWeights.Bold },
                Height = 30,
                Padding = new Thickness(16, 0, 16, 0),
                Margin = new Thickness(4, 0, 0, 0),
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand,
                Template = CinemaTheme.RoundedButtonTemplate(15)
            };
            tabRow.Children.Add(_tabQuark);
            if (_net115 != null) tabRow.Children.Add(_tab115);
            tabWrap.Child = tabRow;
            cardStack.Children.Add(tabWrap);

            _cardTitle = new TextBlock
            {
                Text = "夸克扫码登录",
                FontSize = 20,
                FontWeight = FontWeights.Bold,
                Foreground = CinemaTheme.TextBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 6)
            };
            cardStack.Children.Add(_cardTitle);

            _cardSub = new TextBlock
            {
                Text = "打开手机夸克 App，点击「扫一扫」确认登录",
                FontSize = 12.5,
                Foreground = CinemaTheme.MutedBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 20)
            };
            cardStack.Children.Add(_cardSub);

            _tabQuark.Click += delegate { SwitchProvider("quark"); };
            _tab115.Click += delegate { SwitchProvider("115"); };
            UpdateProviderTabUi();

            var qrFrame = new Border
            {
                Width = 228,
                Height = 228,
                CornerRadius = new CornerRadius(18),
                Background = Brushes.White,
                BorderBrush = CinemaTheme.AccentBorderBrush,
                BorderThickness = new Thickness(1.5),
                Padding = new Thickness(12),
                ClipToBounds = true
            };
            var qrGrid = new Grid();
            _qrImage = new Image { Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(_qrImage, BitmapScalingMode.NearestNeighbor);
            qrGrid.Children.Add(_qrImage);

            _qrOverlay = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(232, 11, 13, 20)),
                CornerRadius = new CornerRadius(10)
            };
            var ovStack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _qrOverlayText = new TextBlock
            {
                Text = "正在获取二维码…",
                FontSize = 13,
                Foreground = CinemaTheme.TextBrush,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(12, 0, 12, 12)
            };
            _qrRefreshBtn = CinemaTheme.CreateIvoryButton("刷新二维码", "refresh", 34, 12.5);
            _qrRefreshBtn.Visibility = Visibility.Collapsed;
            _qrRefreshBtn.Click += delegate { LoadQrAsync(); };
            ovStack.Children.Add(_qrOverlayText);
            ovStack.Children.Add(_qrRefreshBtn);
            _qrOverlay.Child = ovStack;
            qrGrid.Children.Add(_qrOverlay);

            qrFrame.Child = qrGrid;
            cardStack.Children.Add(qrFrame);

            var statusPill = new Border
            {
                CornerRadius = new CornerRadius(999),
                Background = CinemaTheme.GlassLightBrush,
                Padding = new Thickness(14, 6, 14, 6),
                Margin = new Thickness(0, 18, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var statusRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _statusDot = new Ellipse { Width = 7, Height = 7, Fill = CinemaTheme.AccentBrush, Margin = new Thickness(0, 0, 8, 0) };
            _statusText = new TextBlock { Text = "等待扫码确认", FontSize = 12.5, Foreground = CinemaTheme.MutedBrush };
            _countdownText = new TextBlock { Text = "", FontSize = 12.5, FontWeight = FontWeights.Bold, Foreground = CinemaTheme.AccentBrush, Margin = new Thickness(8, 0, 0, 0) };
            statusRow.Children.Add(_statusDot);
            statusRow.Children.Add(_statusText);
            statusRow.Children.Add(_countdownText);
            statusPill.Child = statusRow;
            cardStack.Children.Add(statusPill);

            cardStack.Children.Add(new Border { Height = 1, Background = CinemaTheme.LineBrush, Margin = new Thickness(0, 22, 0, 14) });
            cardStack.Children.Add(new TextBlock
            {
                Text = "登录凭据仅保存在本机，绝不上传至第三方服务器",
                FontSize = 11.5,
                Foreground = CinemaTheme.Muted2Brush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 8)
            });

            var cookieLink = new Button
            {
                Content = new TextBlock { Text = "改用 Cookie 登录", FontSize = 12.5, Foreground = CinemaTheme.MutedBrush },
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand,
                HorizontalAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(8, 4, 8, 4),
                Template = CinemaTheme.RoundedButtonTemplate(6)
            };
            cookieLink.MouseEnter += delegate { ((TextBlock)cookieLink.Content).Foreground = CinemaTheme.AccentBrush; };
            cookieLink.MouseLeave += delegate { ((TextBlock)cookieLink.Content).Foreground = CinemaTheme.MutedBrush; };
            cookieLink.Click += delegate { if (_onCookieClick != null) _onCookieClick(_provider); };
            cardStack.Children.Add(cookieLink);

            card.Child = cardStack;
            Grid.SetColumn(card, 2);
            center.Children.Add(card);
            Children.Add(center);

            _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };
            _pollTimer.Tick += OnPollTick;

            _secTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _secTimer.Tick += delegate
            {
                if (_remainSec <= 1)
                {
                    _remainSec = 0;
                    _secTimer.Stop();
                    _pollTimer.Stop();
                    ShowExpired("二维码已过期，请刷新");
                }
                else
                {
                    _remainSec--;
                    UpdateCountdown();
                }
            };

            Unloaded += delegate { StopTimers(); };
            LoadQrAsync();
        }

        private static Border BuildPillar(string icon, string title, string desc)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(13),
                Background = new SolidColorBrush(Color.FromArgb(14, 255, 255, 255)),
                BorderBrush = CinemaTheme.LineBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 11, 14, 11),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var icBox = new Border
            {
                Width = 36,
                Height = 36,
                CornerRadius = new CornerRadius(10),
                Background = CinemaTheme.AccentSoftBrush,
                Margin = new Thickness(0, 0, 14, 0),
                Child = CinemaTheme.MakeIcon(icon, 17, CinemaTheme.AccentBrush)
            };
            Grid.SetColumn(icBox, 0);
            g.Children.Add(icBox);

            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeights.Bold, Foreground = CinemaTheme.TextBrush });
            sp.Children.Add(new TextBlock { Text = desc, FontSize = 12, Foreground = CinemaTheme.MutedBrush, Margin = new Thickness(0, 2, 0, 0) });
            Grid.SetColumn(sp, 1);
            g.Children.Add(sp);

            b.Child = g;
            return b;
        }

        public void StopTimers()
        {
            _disposed = true;
            _qrRequestId++;
            try { if (_qrCts != null) { _qrCts.Cancel(); _qrCts.Dispose(); _qrCts = null; } } catch { }
            _pollTimer.Stop();
            _secTimer.Stop();
        }

        private void SwitchProvider(string prov)
        {
            if (_provider == prov) return;
            _provider = prov;
            _session = null;
            _session115 = null;
            UpdateProviderTabUi();
            LoadQrAsync();
        }

        private void UpdateProviderTabUi()
        {
            bool is115 = _provider == "115";
            _tabQuark.Background = !is115 ? CinemaTheme.AccentBrush : Brushes.Transparent;
            ((TextBlock)_tabQuark.Content).Foreground = !is115 ? CinemaTheme.DarkTextBrush : CinemaTheme.MutedBrush;
            _tab115.Background = is115 ? CinemaTheme.AccentBrush : Brushes.Transparent;
            ((TextBlock)_tab115.Content).Foreground = is115 ? CinemaTheme.DarkTextBrush : CinemaTheme.MutedBrush;
            _cardTitle.Text = is115 ? "115 网盘扫码登录" : "夸克扫码登录";
            _cardSub.Text = is115 ? "打开手机 115 App，扫一扫确认登录" : "打开手机夸克 App，点击「扫一扫」确认登录";
        }

        private async void LoadQrAsync()
        {
            string targetProv = _provider;
            int reqId = ++_qrRequestId;
            try { if (_qrCts != null) { _qrCts.Cancel(); _qrCts.Dispose(); } } catch { }
            _qrCts = new CancellationTokenSource();
            var ct = _qrCts.Token;
            _polling = false;
            _pollTimer.Stop();
            _secTimer.Stop();
            _qrOverlay.Visibility = Visibility.Visible;
            _qrOverlayText.Text = "正在获取二维码…";
            _qrRefreshBtn.Visibility = Visibility.Collapsed;
            _statusText.Text = targetProv == "115" ? "正在连接 115 网盘…" : "正在连接夸克…";
            _countdownText.Text = "";

            try
            {
                if (targetProv == "115" && _net115 != null)
                {
                    var sess115 = await _net115.StartQrLoginAsync(ct);
                    if (_disposed || reqId != _qrRequestId || _provider != "115") return;
                    _session115 = sess115;
                    _qrImage.Source = QrCodeEncoder.RenderToBitmap(sess115.QrUrl, 6, 2);
                    _qrOverlay.Visibility = Visibility.Collapsed;
                    _remainSec = Math.Max(30, (int)((sess115.ExpiresAt - JsonHelper.NowMs()) / 1000));
                }
                else
                {
                    var sess = await _quark.StartQrLoginAsync(ct);
                    if (_disposed || reqId != _qrRequestId || _provider != "quark") return;
                    _session = sess;
                    _qrImage.Source = QrCodeEncoder.RenderToBitmap(sess.QrUrl, 6, 2);
                    _qrOverlay.Visibility = Visibility.Collapsed;
                    _remainSec = Math.Max(30, (int)((sess.ExpiresAt - JsonHelper.NowMs()) / 1000));
                }
                _statusDot.Fill = CinemaTheme.AccentBrush;
                _statusText.Text = "等待扫码确认";
                UpdateCountdown();
                _secTimer.Start();
                _pollTimer.Start();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (_disposed || reqId != _qrRequestId || _provider != targetProv) return;
                ShowExpired("获取二维码失败：" + ex.Message);
            }
        }

        private void ShowExpired(string msg)
        {
            _qrOverlay.Visibility = Visibility.Visible;
            _qrOverlayText.Text = msg;
            _qrRefreshBtn.Visibility = Visibility.Visible;
            _statusDot.Fill = CinemaTheme.Muted2Brush;
            _statusText.Text = "请刷新二维码";
            _countdownText.Text = "";
        }

        private void UpdateCountdown()
        {
            _countdownText.Text = string.Format("{0}:{1:00}", _remainSec / 60, _remainSec % 60);
        }

        private async void OnPollTick(object sender, EventArgs e)
        {
            if (_polling || _disposed) return;
            if (_provider == "115" && _session115 == null) return;
            if (_provider != "115" && _session == null) return;
            string activeProv = _provider;
            int reqId = _qrRequestId;
            var ct = _qrCts != null ? _qrCts.Token : CancellationToken.None;
            _polling = true;
            try
            {
                var res = (activeProv == "115" && _net115 != null)
                    ? await _net115.PollQrLoginAsync(_session115, ct)
                    : await _quark.PollQrLoginAsync(_session.Token, ct);
                if (_disposed || reqId != _qrRequestId || _provider != activeProv) return;
                if (res.Status == "success")
                {
                    _pollTimer.Stop();
                    _secTimer.Stop();
                    _statusDot.Fill = CinemaTheme.GreenBrush;
                    _statusText.Text = "登录成功，正在进入影院…";
                    _countdownText.Text = "";
                    _qrOverlay.Visibility = Visibility.Visible;
                    _qrOverlay.Background = new SolidColorBrush(Color.FromArgb(230, 10, 28, 22));
                    _qrOverlayText.Foreground = CinemaTheme.GreenBrush;
                    _qrOverlayText.Text = "✓ 登录成功";
                    _qrRefreshBtn.Visibility = Visibility.Collapsed;
                    await Task.Delay(500);
                    if (!_disposed && _onLoginSuccess != null) _onLoginSuccess();
                }
                else if (res.Status == "expired" || res.Status == "failed")
                {
                    _pollTimer.Stop();
                    _secTimer.Stop();
                    ShowExpired(res.Message);
                }
                else if (!string.IsNullOrEmpty(res.Message))
                {
                    _statusText.Text = res.Message;
                }
            }
            catch { }
            finally
            {
                if (reqId == _qrRequestId) _polling = false;
            }
        }
    }
}
