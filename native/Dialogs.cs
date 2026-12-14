using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Rialto
{
    public static class Dialogs
    {
        private static Window CreateBaseDialog(Window owner, string title, double width, double height)
        {
            var win = new Window
            {
                Title = title,
                Width = width,
                Height = height,
                Owner = owner,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                Background = Liquid.Base,
                ShowInTaskbar = false,
                Foreground = CinemaTheme.TextBrush,
                FontFamily = CinemaTheme.UiFont
            };
            win.SourceInitialized += delegate { CinemaTheme.ApplyDarkTitleBar(win); };
            return win;
        }

        public static bool ShowConfirm(Window owner, string title, string message, string confirmText = "确定", bool danger = false)
        {
            bool accepted = false;
            var win = CreateBaseDialog(owner, title, 430, 220);

            var root = new Grid { Margin = new Thickness(24) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var t = new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.Bold, Foreground = CinemaTheme.TextBrush, Margin = new Thickness(0, 0, 0, 10) };
            Grid.SetRow(t, 0);
            root.Children.Add(t);

            var m = new TextBlock { Text = message, FontSize = 13.5, LineHeight = 21, Foreground = CinemaTheme.MutedBrush, TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(m, 1);
            root.Children.Add(m);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            var cancel = CinemaTheme.CreateGlassButton("取消", null, 36, 13);
            cancel.Click += delegate { win.Close(); };
            var ok = danger
                ? CinemaTheme.CreateGlassButton(confirmText, null, 36, 13, true)
                : CinemaTheme.CreateIvoryButton(confirmText, null, 36, 13);
            ok.Margin = new Thickness(10, 0, 0, 0);
            ok.Click += delegate { accepted = true; win.Close(); };
            btns.Children.Add(cancel);
            btns.Children.Add(ok);
            Grid.SetRow(btns, 2);
            root.Children.Add(btns);

            win.Content = root;
            win.ShowDialog();
            return accepted;
        }

        public static string ShowCookieDialog(Window owner, string provider = "quark")
        {
            bool is115 = string.Equals(provider, "115", StringComparison.OrdinalIgnoreCase);
            string result = null;
            var win = CreateBaseDialog(owner, is115 ? "使用 Cookie 登录 115 网盘" : "使用 Cookie 登录", 560, 340);

            var root = new Grid { Margin = new Thickness(24) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var title = new TextBlock { Text = is115 ? "使用 Cookie 登录 115 网盘" : "使用 Cookie 登录夸克网盘", FontSize = 18, FontWeight = FontWeights.Bold, Foreground = CinemaTheme.TextBrush, Margin = new Thickness(0, 0, 0, 6) };
            Grid.SetRow(title, 0);
            root.Children.Add(title);

            var desc = new TextBlock
            {
                Text = is115
                    ? "在浏览器登录 115.com，按 F12 复制请求头里的完整 Cookie（需包含 UID、CID、SEID），粘贴至下方："
                    : "在浏览器登录 pan.quark.cn，按 F12 复制请求头里的完整 Cookie（需包含 __puus），粘贴至下方：",
                FontSize = 12.5,
                Foreground = CinemaTheme.MutedBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 14)
            };
            Grid.SetRow(desc, 1);
            root.Children.Add(desc);

            var tb = new TextBox
            {
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                Background = CinemaTheme.BgBrush,
                Foreground = CinemaTheme.TextBrush,
                CaretBrush = CinemaTheme.AccentBrush,
                BorderBrush = CinemaTheme.LineStrongBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12),
                FontFamily = new FontFamily("Consolas, Noto Sans SC, Microsoft YaHei UI"),
                FontSize = 12.5,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            Grid.SetRow(tb, 2);
            root.Children.Add(tb);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            var cancel = CinemaTheme.CreateGlassButton("取消", null, 38, 13.5);
            cancel.Click += delegate { win.Close(); };
            var ok = CinemaTheme.CreateIvoryButton("确认登录", null, 38, 13.5);
            ok.Margin = new Thickness(10, 0, 0, 0);
            ok.Click += delegate
            {
                if (!string.IsNullOrWhiteSpace(tb.Text))
                {
                    result = tb.Text.Trim();
                    win.Close();
                }
            };
            btns.Children.Add(cancel);
            btns.Children.Add(ok);
            Grid.SetRow(btns, 3);
            root.Children.Add(btns);

            win.Content = root;
            win.ShowDialog();
            return result;
        }

        public static bool Show115QrLoginDialog(Window owner, Netdisk115Client net115)
        {
            bool loggedIn = false;
            var win = CreateBaseDialog(owner, "扫码连接 115 网盘", 420, 480);
            var stack = new StackPanel { Margin = new Thickness(26), HorizontalAlignment = HorizontalAlignment.Center };

            stack.Children.Add(new TextBlock
            {
                Text = "115 网盘扫码登录",
                FontSize = 19,
                FontWeight = FontWeights.Bold,
                Foreground = CinemaTheme.TextBrush,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            stack.Children.Add(new TextBlock
            {
                Text = "打开手机 115 App 扫一扫确认，可与夸克网盘同时挂载",
                FontSize = 12.5,
                Foreground = CinemaTheme.MutedBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 18)
            });

            var qrFrame = new Border
            {
                Width = 220,
                Height = 220,
                CornerRadius = new CornerRadius(16),
                Background = Brushes.White,
                BorderBrush = CinemaTheme.AccentBorderBrush,
                BorderThickness = new Thickness(1.5),
                Padding = new Thickness(10)
            };
            var qrImg = new Image { Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(qrImg, BitmapScalingMode.NearestNeighbor);
            qrFrame.Child = qrImg;
            stack.Children.Add(qrFrame);

            var statusTb = new TextBlock
            {
                Text = "正在获取 115 二维码…",
                FontSize = 13,
                Foreground = CinemaTheme.Accent2Brush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 14, 0, 14)
            };
            stack.Children.Add(statusTb);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            var refreshBtn = CinemaTheme.CreateGlassButton("刷新二维码", "refresh", 36, 12.5);
            var cookieBtn = CinemaTheme.CreateGlassButton("改用 Cookie", null, 36, 12.5);
            cookieBtn.Margin = new Thickness(10, 0, 0, 0);
            btnRow.Children.Add(refreshBtn);
            btnRow.Children.Add(cookieBtn);
            stack.Children.Add(btnRow);

            Qr115SessionInfo sess = null;
            bool disposed = false;
            bool polling = false;
            int qrReqSeq = 0;
            var qrCts = new CancellationTokenSource();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };

            Action loadQr = async delegate
            {
                int myReq = ++qrReqSeq;
                timer.Stop();
                sess = null;
                statusTb.Foreground = CinemaTheme.Accent2Brush;
                statusTb.Text = "正在获取 115 二维码…";
                try
                {
                    var nextSess = await net115.StartQrLoginAsync(qrCts.Token);
                    if (disposed || myReq != qrReqSeq) return;
                    sess = nextSess;
                    qrImg.Source = QrCodeEncoder.RenderToBitmap(sess.QrUrl, 6, 2);
                    statusTb.Text = "等待手机 115 App 扫码确认…";
                    timer.Start();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    if (!disposed && myReq == qrReqSeq) statusTb.Text = "获取失败：" + ex.Message;
                }
            };

            timer.Tick += async delegate
            {
                if (polling || disposed || sess == null) return;
                int myReq = qrReqSeq;
                var curSess = sess;
                polling = true;
                try
                {
                    var res = await net115.PollQrLoginAsync(curSess, qrCts.Token);
                    if (disposed || myReq != qrReqSeq) return;
                    if (res.Status == "success")
                    {
                        timer.Stop();
                        loggedIn = true;
                        statusTb.Foreground = CinemaTheme.GreenBrush;
                        statusTb.Text = "✓ 115 登录成功";
                        await Task.Delay(350);
                        if (!disposed) win.Close();
                    }
                    else if (res.Status == "expired" || res.Status == "failed")
                    {
                        timer.Stop();
                        statusTb.Text = res.Message;
                    }
                    else
                    {
                        statusTb.Text = res.Message;
                    }
                }
                catch { }
                finally { polling = false; }
            };

            refreshBtn.Click += delegate { loadQr(); };
            cookieBtn.Click += async delegate
            {
                timer.Stop();
                string ck = ShowCookieDialog(win, "115");
                if (string.IsNullOrWhiteSpace(ck)) { if (!disposed && sess != null) timer.Start(); return; }
                statusTb.Text = "正在校验 115 Cookie…";
                net115.SetCookie(ck, true);
                try
                {
                    await net115.ValidateAndSaveAsync(qrCts.Token);
                    if (disposed) return;
                    loggedIn = true;
                    win.Close();
                }
                catch (Exception ex)
                {
                    net115.ClearAuth();
                    if (!disposed) statusTb.Text = "校验失败：" + ex.Message;
                }
            };

            win.Closed += delegate
            {
                disposed = true;
                timer.Stop();
                try { qrCts.Cancel(); } catch { }
                try { qrCts.Dispose(); } catch { }
            };
            win.Content = stack;
            win.Loaded += delegate { loadQr(); };
            win.ShowDialog();
            return loggedIn;
        }

        public static ScanRoot ShowFolderPicker(Window owner, QuarkClient quark, Netdisk115Client net115 = null, string provider = "quark")
        {
            bool is115 = string.Equals(provider, "115", StringComparison.OrdinalIgnoreCase) && net115 != null;
            string provCode = is115 ? "115" : "quark";
            ScanRoot picked = null;
            var win = CreateBaseDialog(owner, is115 ? "选择 115 网盘影视目录" : "选择夸克网盘影视目录", 600, 520);

            var stack = new List<ScanRoot> { new ScanRoot { Provider = provCode, Fid = "0", Name = is115 ? "115 根目录" : "全部文件", Path = "/" } };

            var root = new Grid { Margin = new Thickness(24) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var title = new TextBlock { Text = "选择要扫描的文件夹", FontSize = 18, FontWeight = FontWeights.Bold, Foreground = CinemaTheme.TextBrush };
            Grid.SetRow(title, 0);
            root.Children.Add(title);

            var desc = new TextBlock { Text = "双击或点击进入子目录，选定后将递归扫描其中所有电影与剧集。", FontSize = 12.5, Foreground = CinemaTheme.MutedBrush, Margin = new Thickness(0, 4, 0, 12) };
            Grid.SetRow(desc, 1);
            root.Children.Add(desc);

            var crumbBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            var crumbBorder = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = CinemaTheme.BgElevBrush,
                BorderBrush = CinemaTheme.LineBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 0, 0, 12),
                Child = crumbBar
            };
            Grid.SetRow(crumbBorder, 2);
            root.Children.Add(crumbBorder);

            var listPanel = new StackPanel();
            var listBorder = new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = CinemaTheme.BgBrush,
                BorderBrush = CinemaTheme.LineBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6),
                Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = listPanel }
            };
            Grid.SetRow(listBorder, 3);
            root.Children.Add(listBorder);

            int dirReqSeq = 0;
            bool pickerClosed = false;
            var pickerCts = new CancellationTokenSource();
            win.Closed += delegate
            {
                pickerClosed = true;
                try { pickerCts.Cancel(); } catch { }
                try { pickerCts.Dispose(); } catch { }
            };

            Action loadDir = null;
            loadDir = async delegate
            {
                int myReq = ++dirReqSeq;
                crumbBar.Children.Clear();
                for (int i = 0; i < stack.Count; i++)
                {
                    int idx = i;
                    if (i > 0)
                    {
                        crumbBar.Children.Add(new TextBlock { Text = " / ", Foreground = CinemaTheme.Muted2Brush, VerticalAlignment = VerticalAlignment.Center });
                    }
                    bool isLast = i == stack.Count - 1;
                    var cb = new Button
                    {
                        Content = new TextBlock
                        {
                            Text = stack[i].Name,
                            FontSize = 13,
                            FontWeight = isLast ? FontWeights.Bold : FontWeights.Normal,
                            Foreground = isLast ? CinemaTheme.Accent2Brush : CinemaTheme.MutedBrush
                        },
                        Background = Brushes.Transparent,
                        BorderThickness = new Thickness(0),
                        Padding = new Thickness(5, 2, 5, 2),
                        Cursor = Cursors.Hand,
                        Template = CinemaTheme.RoundedButtonTemplate(6)
                    };
                    cb.Click += delegate
                    {
                        stack.RemoveRange(idx + 1, stack.Count - idx - 1);
                        loadDir();
                    };
                    crumbBar.Children.Add(cb);
                }

                listPanel.Children.Clear();
                listPanel.Children.Add(new TextBlock
                {
                    Text = "正在读取网盘目录…",
                    FontSize = 13,
                    Foreground = CinemaTheme.MutedBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 48, 0, 0)
                });

                try
                {
                    var cur = stack[stack.Count - 1];
                    var entries = is115 ? await net115.ListDirAsync(cur.Fid, pickerCts.Token) : await quark.ListDirAsync(cur.Fid, pickerCts.Token);
                    if (pickerClosed || myReq != dirReqSeq) return;
                    var dirs = entries.FindAll(delegate(QuarkFileEntry e) { return e.IsDir; });
                    listPanel.Children.Clear();
                    if (dirs.Count == 0)
                    {
                        listPanel.Children.Add(new TextBlock
                        {
                            Text = "当前目录没有子文件夹，可直接点击下方「选择当前目录」",
                            FontSize = 13,
                            Foreground = CinemaTheme.Muted2Brush,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Margin = new Thickness(0, 48, 0, 0)
                        });
                        return;
                    }
                    foreach (var d in dirs)
                    {
                        var ld = d;
                        var rowGrid = new Grid();
                        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                        var ic = CinemaTheme.MakeIcon("folder", 18, CinemaTheme.AccentBrush);
                        ic.Margin = new Thickness(0, 0, 12, 0);
                        Grid.SetColumn(ic, 0);
                        rowGrid.Children.Add(ic);

                        var nm = new TextBlock { Text = ld.Name, FontSize = 13.5, Foreground = CinemaTheme.TextBrush, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                        Grid.SetColumn(nm, 1);
                        rowGrid.Children.Add(nm);

                        var go = CinemaTheme.MakeIcon("chevronRight", 15, CinemaTheme.Muted2Brush);
                        Grid.SetColumn(go, 2);
                        rowGrid.Children.Add(go);

                        var btn = new Button
                        {
                            Content = rowGrid,
                            HorizontalContentAlignment = HorizontalAlignment.Stretch,
                            Background = Brushes.Transparent,
                            BorderThickness = new Thickness(0),
                            Padding = new Thickness(12, 10, 12, 10),
                            Cursor = Cursors.Hand,
                            Template = CinemaTheme.RoundedButtonTemplate(9)
                        };
                        btn.MouseEnter += delegate { btn.Background = CinemaTheme.GlassLightBrush; };
                        btn.MouseLeave += delegate { btn.Background = Brushes.Transparent; };
                        btn.Click += delegate
                        {
                            string basePath = cur.Path == "/" ? "" : cur.Path;
                            stack.Add(new ScanRoot { Provider = provCode, Fid = ld.Fid, Name = ld.Name, Path = basePath + "/" + ld.Name });
                            loadDir();
                        };
                        listPanel.Children.Add(btn);
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    if (pickerClosed || myReq != dirReqSeq) return;
                    listPanel.Children.Clear();
                    listPanel.Children.Add(new TextBlock
                    {
                        Text = "读取失败：" + ex.Message,
                        FontSize = 13,
                        Foreground = CinemaTheme.DangerBrush,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(16, 48, 16, 0),
                        TextWrapping = TextWrapping.Wrap
                    });
                }
            };

            var foot = new Grid { Margin = new Thickness(0, 16, 0, 0) };
            var scanAllBtn = CinemaTheme.CreateGlassButton("扫描整个网盘", "scan", 38, 13);
            scanAllBtn.HorizontalAlignment = HorizontalAlignment.Left;
            scanAllBtn.Click += delegate
            {
                picked = new ScanRoot { Provider = provCode, Fid = "0", Name = is115 ? "115 全部文件" : "全部文件", Path = "/" };
                win.Close();
            };
            foot.Children.Add(scanAllBtn);

            var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancelBtn = CinemaTheme.CreateGlassButton("取消", null, 38, 13);
            cancelBtn.Click += delegate { win.Close(); };
            var chooseBtn = CinemaTheme.CreateIvoryButton("选择当前目录", null, 38, 13);
            chooseBtn.Margin = new Thickness(10, 0, 0, 0);
            chooseBtn.Click += delegate
            {
                picked = stack[stack.Count - 1];
                win.Close();
            };
            rightBtns.Children.Add(cancelBtn);
            rightBtns.Children.Add(chooseBtn);
            foot.Children.Add(rightBtns);
            Grid.SetRow(foot, 4);
            root.Children.Add(foot);

            win.Content = root;
            win.Loaded += delegate { loadDir(); };
            win.ShowDialog();
            return picked;
        }

        public static ManualEditResult ShowManualEditDialog(Window owner, MediaItem item, AppStore store, MetadataService meta)
        {
            ManualEditResult result = null;
            var win = CreateBaseDialog(owner, "编辑片名 / 手动识别海报", 700, 620);

            var root = new Grid { Margin = new Thickness(24) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var titleTb = new TextBlock { Text = "本地手动改名与识别匹配", FontSize = 18, FontWeight = FontWeights.Bold, Foreground = CinemaTheme.TextBrush, Margin = new Thickness(0, 0, 0, 6) };
            Grid.SetRow(titleTb, 0);
            root.Children.Add(titleTb);

            var safeNote = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = CinemaTheme.AccentSoftBrush,
                BorderBrush = CinemaTheme.AccentBorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 14),
                Child = new TextBlock
                {
                    Text = "仅保存在本机片库，绝不修改网盘原文件名（避免触发和谐）；保存后自动锁定，下次同步不会被覆盖。",
                    FontSize = 12,
                    Foreground = CinemaTheme.Accent2Brush,
                    TextWrapping = TextWrapping.Wrap
                }
            };
            Grid.SetRow(safeNote, 1);
            root.Children.Add(safeNote);

            // Row 2: Title + Year + Kind controls
            var formGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            formGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            formGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            formGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
            formGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            formGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var input = new TextBox
            {
                Text = item.Title,
                Height = 38,
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = CinemaTheme.BgBrush,
                Foreground = CinemaTheme.TextBrush,
                CaretBrush = CinemaTheme.AccentBrush,
                BorderBrush = CinemaTheme.LineStrongBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 0, 12, 0),
                FontSize = 14
            };
            Grid.SetColumn(input, 0);
            formGrid.Children.Add(input);

            var yearInput = new TextBox
            {
                Text = item.Year.HasValue ? item.Year.Value.ToString() : "",
                Height = 38,
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = CinemaTheme.BgBrush,
                Foreground = CinemaTheme.TextBrush,
                CaretBrush = CinemaTheme.AccentBrush,
                BorderBrush = CinemaTheme.LineStrongBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 0, 10, 0),
                FontSize = 13.5,
                ToolTip = "年份（可选，如 2024）"
            };
            Grid.SetColumn(yearInput, 2);
            formGrid.Children.Add(yearInput);

            string chosenKind = item.Kind == "tv" ? "tv" : "movie";
            var kindPanel = new StackPanel { Orientation = Orientation.Horizontal };
            var mvBtn = CinemaTheme.CreateGlassButton("电影", null, 38, 13);
            var tvBtn = CinemaTheme.CreateGlassButton("剧集", null, 38, 13);
            tvBtn.Margin = new Thickness(6, 0, 0, 0);
            Action syncKindBtns = delegate
            {
                mvBtn.Background = chosenKind == "movie" ? CinemaTheme.AccentSoftBrush : CinemaTheme.Surface2Brush;
                mvBtn.BorderBrush = chosenKind == "movie" ? CinemaTheme.AccentBrush : CinemaTheme.LineBrush;
                tvBtn.Background = chosenKind == "tv" ? CinemaTheme.AccentSoftBrush : CinemaTheme.Surface2Brush;
                tvBtn.BorderBrush = chosenKind == "tv" ? CinemaTheme.AccentBrush : CinemaTheme.LineBrush;
            };
            mvBtn.Click += delegate { chosenKind = "movie"; syncKindBtns(); };
            tvBtn.Click += delegate { chosenKind = "tv"; syncKindBtns(); };
            mvBtn.MouseLeave += delegate { syncKindBtns(); };
            tvBtn.MouseLeave += delegate { syncKindBtns(); };
            syncKindBtns();
            kindPanel.Children.Add(mvBtn);
            kindPanel.Children.Add(tvBtn);
            Grid.SetColumn(kindPanel, 4);
            formGrid.Children.Add(kindPanel);

            Grid.SetRow(formGrid, 2);
            root.Children.Add(formGrid);

            // Row 3: Action buttons
            var actRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
            var searchBtn = CinemaTheme.CreateIvoryButton("搜索并匹配海报", "search", 38, 13.5);
            var saveOnlyBtn = CinemaTheme.CreateGlassButton("仅保存本地片名", "check", 38, 13.5);
            saveOnlyBtn.Margin = new Thickness(10, 0, 0, 0);
            saveOnlyBtn.Click += delegate
            {
                string t = input.Text.Trim();
                if (t.Length == 0) return;
                int yVal;
                int? parsedYear = int.TryParse(yearInput.Text.Trim(), out yVal) && yVal >= 1900 && yVal <= 2035 ? (int?)yVal : null;
                result = new ManualEditResult { Action = "save_title", Title = t, Year = parsedYear, Kind = chosenKind };
                win.Close();
            };
            actRow.Children.Add(searchBtn);
            actRow.Children.Add(saveOnlyBtn);

            var localPosterBtn = CinemaTheme.CreateGlassButton("自选本地海报", "folder", 38, 13);
            localPosterBtn.Margin = new Thickness(10, 0, 0, 0);
            localPosterBtn.ToolTip = "从电脑选择任意 JPG / PNG / WebP 图片作为自定义海报并锁定";
            localPosterBtn.Click += delegate
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "选择自定义海报图片",
                    Filter = "图片文件 (*.jpg;*.jpeg;*.png;*.webp;*.bmp)|*.jpg;*.jpeg;*.png;*.webp;*.bmp|所有文件 (*.*)|*.*"
                };
                if (dlg.ShowDialog(win) == true && System.IO.File.Exists(dlg.FileName))
                {
                    int yVal;
                    int? parsedYear = int.TryParse(yearInput.Text.Trim(), out yVal) && yVal >= 1900 && yVal <= 2035 ? (int?)yVal : null;
                    string t = input.Text.Trim();
                    result = new ManualEditResult
                    {
                        Action = "set_cover",
                        Title = t.Length > 0 ? t : item.Title,
                        Year = parsedYear,
                        Kind = chosenKind,
                        CustomCoverPath = dlg.FileName
                    };
                    win.Close();
                }
            };
            actRow.Children.Add(localPosterBtn);

            if (item.ManualLocked)
            {
                var unlockBtn = CinemaTheme.CreateGlassButton("解除锁定", "refresh", 38, 13, true);
                unlockBtn.Margin = new Thickness(10, 0, 0, 0);
                unlockBtn.Click += delegate
                {
                    result = new ManualEditResult { Action = "unlock" };
                    win.Close();
                };
                actRow.Children.Add(unlockBtn);
            }
            Grid.SetRow(actRow, 3);
            root.Children.Add(actRow);

            var resultsPanel = new WrapPanel();
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = resultsPanel
            };
            Grid.SetRow(scroll, 4);
            root.Children.Add(scroll);

            int editSearchSeq = 0;
            bool editClosed = false;
            CancellationTokenSource editSearchCts = null;
            win.Closed += delegate
            {
                editClosed = true;
                if (editSearchCts != null) { try { editSearchCts.Cancel(); editSearchCts.Dispose(); } catch { } editSearchCts = null; }
            };

            Action doSearch = async delegate
            {
                string q = input.Text.Trim();
                if (q.Length == 0) return;
                int mySeq = ++editSearchSeq;
                if (editSearchCts != null) { try { editSearchCts.Cancel(); editSearchCts.Dispose(); } catch { } }
                var localCts = new CancellationTokenSource();
                editSearchCts = localCts;
                searchBtn.IsEnabled = false;
                resultsPanel.Children.Clear();
                resultsPanel.Children.Add(new TextBlock { Text = "正在搜索资料库…", Foreground = CinemaTheme.MutedBrush, Margin = new Thickness(8, 24, 0, 0) });

                try
                {
                    var list = await meta.SearchAsync(q, localCts.Token, "", null, true);
                    if (editClosed || mySeq != editSearchSeq) return;
                    resultsPanel.Children.Clear();
                    if (list.Count == 0)
                    {
                        resultsPanel.Children.Add(new TextBlock { Text = "没有找到匹配影片，可直接点「仅保存本地片名」「自选本地海报」或简化关键词再试。", Foreground = CinemaTheme.Muted2Brush, Margin = new Thickness(8, 24, 0, 0) });
                        return;
                    }
                    foreach (var r in list)
                    {
                        var lr = r;
                        var cardGrid = new Grid { Width = 295 };
                        cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });
                        cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                        var imgWrap = new Border
                        {
                            Width = 52,
                            Height = 76,
                            CornerRadius = new CornerRadius(7),
                            Background = CinemaTheme.Surface2Brush,
                            ClipToBounds = true
                        };
                        var im = new Image { Stretch = Stretch.UniformToFill };
                        ImageCache.LoadRemoteUrlInto(im, lr.Img, store, meta, 120);
                        imgWrap.Child = im;
                        Grid.SetColumn(imgWrap, 0);
                        cardGrid.Children.Add(imgWrap);

                        var info = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                        info.Children.Add(new TextBlock { Text = lr.Title, FontSize = 14, FontWeight = FontWeights.Bold, Foreground = CinemaTheme.TextBrush, TextTrimming = TextTrimming.CharacterEllipsis });
                        string srcLabel = lr.Source == "douban" ? "豆瓣" : (lr.Source == "maoyan" ? "猫眼" : (lr.Source == "imdb" ? "IMDb" : lr.Source));
                        string metaLine = (lr.Year.HasValue ? lr.Year.Value.ToString() : "—") + " · " + (lr.IsTv ? "剧集" : "电影")
                            + (!string.IsNullOrEmpty(srcLabel) ? (" · " + srcLabel) : "")
                            + (lr.Rating > 0 ? " · ★ " + lr.Rating.ToString("0.0") : "");
                        info.Children.Add(new TextBlock { Text = metaLine, FontSize = 12, Foreground = CinemaTheme.Accent2Brush, Margin = new Thickness(0, 3, 0, 0) });
                        if (lr.Genres.Count > 0)
                            info.Children.Add(new TextBlock { Text = string.Join(" / ", lr.Genres.ToArray()), FontSize = 11.5, Foreground = CinemaTheme.Muted2Brush, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
                        Grid.SetColumn(info, 1);
                        cardGrid.Children.Add(info);

                        var btn = new Button
                        {
                            Content = cardGrid,
                            Margin = new Thickness(0, 0, 10, 10),
                            Padding = new Thickness(10),
                            Background = CinemaTheme.BgElevBrush,
                            BorderBrush = CinemaTheme.LineBrush,
                            BorderThickness = new Thickness(1),
                            Cursor = Cursors.Hand,
                            Template = CinemaTheme.RoundedButtonTemplate(12)
                        };
                        btn.MouseEnter += delegate { btn.BorderBrush = CinemaTheme.AccentBorderBrush; btn.Background = CinemaTheme.Surface2Brush; };
                        btn.MouseLeave += delegate { btn.BorderBrush = CinemaTheme.LineBrush; btn.Background = CinemaTheme.BgElevBrush; };
                        btn.Click += delegate
                        {
                            int yVal;
                            int? parsedYear = int.TryParse(yearInput.Text.Trim(), out yVal) && yVal >= 1900 && yVal <= 2035 ? (int?)yVal : lr.Year;
                            result = new ManualEditResult { Action = "apply_meta", Title = lr.Title, Year = parsedYear, Kind = chosenKind, PickedMeta = lr };
                            win.Close();
                        };
                        resultsPanel.Children.Add(btn);
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    if (editClosed || mySeq != editSearchSeq) return;
                    resultsPanel.Children.Clear();
                    resultsPanel.Children.Add(new TextBlock { Text = "搜索失败：" + ex.Message, Foreground = CinemaTheme.DangerBrush, Margin = new Thickness(8, 24, 0, 0) });
                }
                finally
                {
                    if (!editClosed && mySeq == editSearchSeq) searchBtn.IsEnabled = true;
                }
            };

            searchBtn.Click += delegate { doSearch(); };
            input.KeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Enter) doSearch(); };

            win.Content = root;
            win.Loaded += delegate { doSearch(); };
            win.ShowDialog();
            return result;
        }

        public static MetaSearchResult ShowRematchDialog(Window owner, MediaItem item, AppStore store, MetadataService meta)
        {
            MetaSearchResult picked = null;
            var win = CreateBaseDialog(owner, "重新匹配海报与简介", 680, 560);

            var root = new Grid { Margin = new Thickness(24) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var title = new TextBlock { Text = "搜索并匹配影片信息", FontSize = 18, FontWeight = FontWeights.Bold, Foreground = CinemaTheme.TextBrush, Margin = new Thickness(0, 0, 0, 12) };
            Grid.SetRow(title, 0);
            root.Children.Add(title);

            var searchRow = new Grid { Margin = new Thickness(0, 0, 0, 14) };
            searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var input = new TextBox
            {
                Text = item.Title,
                Height = 38,
                VerticalContentAlignment = VerticalAlignment.Center,
                Background = CinemaTheme.BgBrush,
                Foreground = CinemaTheme.TextBrush,
                CaretBrush = CinemaTheme.AccentBrush,
                BorderBrush = CinemaTheme.LineStrongBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 0, 12, 0),
                FontSize = 14
            };
            Grid.SetColumn(input, 0);
            searchRow.Children.Add(input);

            var searchBtn = CinemaTheme.CreateIvoryButton("搜索", "search", 38, 13.5);
            searchBtn.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(searchBtn, 1);
            searchRow.Children.Add(searchBtn);
            Grid.SetRow(searchRow, 1);
            root.Children.Add(searchRow);

            var resultsPanel = new WrapPanel();
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = resultsPanel
            };
            Grid.SetRow(scroll, 2);
            root.Children.Add(scroll);

            int rematchSeq = 0;
            bool rematchClosed = false;
            CancellationTokenSource rematchCts = null;
            win.Closed += delegate
            {
                rematchClosed = true;
                if (rematchCts != null) { try { rematchCts.Cancel(); rematchCts.Dispose(); } catch { } rematchCts = null; }
            };

            Action doSearch = async delegate
            {
                string q = input.Text.Trim();
                if (q.Length == 0) return;
                int mySeq = ++rematchSeq;
                if (rematchCts != null) { try { rematchCts.Cancel(); rematchCts.Dispose(); } catch { } }
                var localCts = new CancellationTokenSource();
                rematchCts = localCts;
                searchBtn.IsEnabled = false;
                resultsPanel.Children.Clear();
                resultsPanel.Children.Add(new TextBlock { Text = "正在搜索资料库…", Foreground = CinemaTheme.MutedBrush, Margin = new Thickness(8, 24, 0, 0) });

                try
                {
                    var list = await meta.SearchAsync(q, localCts.Token);
                    if (rematchClosed || mySeq != rematchSeq) return;
                    resultsPanel.Children.Clear();
                    if (list.Count == 0)
                    {
                        resultsPanel.Children.Add(new TextBlock { Text = "没有找到匹配影片，请尝试简化关键词。", Foreground = CinemaTheme.Muted2Brush, Margin = new Thickness(8, 24, 0, 0) });
                        return;
                    }
                    foreach (var r in list)
                    {
                        var lr = r;
                        var cardGrid = new Grid { Width = 285 };
                        cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });
                        cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                        var imgWrap = new Border
                        {
                            Width = 52,
                            Height = 76,
                            CornerRadius = new CornerRadius(7),
                            Background = CinemaTheme.Surface2Brush,
                            ClipToBounds = true
                        };
                        var im = new Image { Stretch = Stretch.UniformToFill };
                        ImageCache.LoadRemoteUrlInto(im, lr.Img, store, meta, 120);
                        imgWrap.Child = im;
                        Grid.SetColumn(imgWrap, 0);
                        cardGrid.Children.Add(imgWrap);

                        var info = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                        info.Children.Add(new TextBlock { Text = lr.Title, FontSize = 14, FontWeight = FontWeights.Bold, Foreground = CinemaTheme.TextBrush, TextTrimming = TextTrimming.CharacterEllipsis });
                        string metaLine = (lr.Year.HasValue ? lr.Year.Value.ToString() : "—") + " · " + (lr.IsTv ? "剧集" : "电影") + (lr.Rating > 0 ? " · ★ " + lr.Rating.ToString("0.0") : "");
                        info.Children.Add(new TextBlock { Text = metaLine, FontSize = 12, Foreground = CinemaTheme.Accent2Brush, Margin = new Thickness(0, 3, 0, 0) });
                        if (lr.Genres.Count > 0)
                            info.Children.Add(new TextBlock { Text = string.Join(" / ", lr.Genres.ToArray()), FontSize = 11.5, Foreground = CinemaTheme.Muted2Brush, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
                        Grid.SetColumn(info, 1);
                        cardGrid.Children.Add(info);

                        var btn = new Button
                        {
                            Content = cardGrid,
                            Margin = new Thickness(0, 0, 10, 10),
                            Padding = new Thickness(10),
                            Background = CinemaTheme.BgElevBrush,
                            BorderBrush = CinemaTheme.LineBrush,
                            BorderThickness = new Thickness(1),
                            Cursor = Cursors.Hand,
                            Template = CinemaTheme.RoundedButtonTemplate(12)
                        };
                        btn.MouseEnter += delegate { btn.BorderBrush = CinemaTheme.AccentBorderBrush; btn.Background = CinemaTheme.Surface2Brush; };
                        btn.MouseLeave += delegate { btn.BorderBrush = CinemaTheme.LineBrush; btn.Background = CinemaTheme.BgElevBrush; };
                        btn.Click += delegate { picked = lr; win.Close(); };
                        resultsPanel.Children.Add(btn);
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    if (rematchClosed || mySeq != rematchSeq) return;
                    resultsPanel.Children.Clear();
                    resultsPanel.Children.Add(new TextBlock { Text = "搜索失败：" + ex.Message, Foreground = CinemaTheme.DangerBrush, Margin = new Thickness(8, 24, 0, 0) });
                }
                finally
                {
                    if (!rematchClosed && mySeq == rematchSeq) searchBtn.IsEnabled = true;
                }
            };

            searchBtn.Click += delegate { doSearch(); };
            input.KeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Enter) doSearch(); };

            win.Content = root;
            win.Loaded += delegate { doSearch(); };
            win.ShowDialog();
            return picked;
        }

        /// <summary>
        /// Shows the GitHub Release update prompt dialog. Returns true if an update was downloaded,
        /// staged, and the updater script has been launched (caller should immediately shutdown app).
        /// </summary>
        public static bool ShowUpdateDialog(Window owner, UpdateInfo info, AppStore store)
        {
            bool updateStarted = false;
            bool dialogClosed = false;
            CancellationTokenSource cts = null;
            bool downloading = false;

            var win = CreateBaseDialog(owner, "发现新版本", 560, 470);

            var root = new Grid { Margin = new Thickness(24) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Header
            var head = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) };
            head.Children.Add(new TextBlock
            {
                Text = "发现新版本，是否更新？",
                FontSize = 19,
                FontWeight = FontWeights.Bold,
                Foreground = CinemaTheme.TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            head.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(999),
                Background = CinemaTheme.AccentSoftBrush,
                BorderBrush = CinemaTheme.AccentBorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 3, 10, 3),
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "v" + info.CurrentVersion + "  →  v" + info.LatestVersion,
                    FontSize = 12,
                    FontWeight = FontWeights.Bold,
                    Foreground = CinemaTheme.Accent2Brush
                }
            });
            Grid.SetRow(head, 0);
            root.Children.Add(head);

            string subText = string.IsNullOrEmpty(info.ReleaseName) ? ("GitHub Release " + info.TagName) : info.ReleaseName;
            if (info.AssetSize > 0) subText += " · 安装包 " + JsonHelper.FormatBytes(info.AssetSize);
            var sub = new TextBlock
            {
                Text = subText,
                FontSize = 12.5,
                Foreground = CinemaTheme.MutedBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 0, 12)
            };
            Grid.SetRow(sub, 1);
            root.Children.Add(sub);

            // Release Notes
            var notesBox = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(info.ReleaseNotes) ? "本次更新包含功能优化与问题修复，建议升级到最新版本。" : info.ReleaseNotes.Trim(),
                FontSize = 13,
                LineHeight = 20,
                Foreground = CinemaTheme.TextBrush,
                TextWrapping = TextWrapping.Wrap
            };
            var notesBorder = new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = CinemaTheme.BgBrush,
                BorderBrush = CinemaTheme.LineBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14),
                Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = notesBox }
            };
            Grid.SetRow(notesBorder, 2);
            root.Children.Add(notesBorder);

            // Download progress area (collapsed until user clicks update)
            var progPanel = new StackPanel { Margin = new Thickness(0, 14, 0, 0), Visibility = Visibility.Collapsed };
            var progRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            var progStage = new TextBlock { Text = "准备下载…", FontSize = 12.5, Foreground = CinemaTheme.TextBrush, TextTrimming = TextTrimming.CharacterEllipsis };
            var progPctText = new TextBlock { Text = "0%", FontSize = 12.5, FontWeight = FontWeights.Bold, Foreground = CinemaTheme.Accent2Brush, HorizontalAlignment = HorizontalAlignment.Right };
            progRow.Children.Add(progStage);
            progRow.Children.Add(progPctText);
            progPanel.Children.Add(progRow);

            var progBg = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)), ClipToBounds = true };
            var progFg = new Border { Height = 6, Width = 0, CornerRadius = new CornerRadius(3), Background = CinemaTheme.AccentBrush, HorizontalAlignment = HorizontalAlignment.Left };
            progBg.Child = progFg;
            progPanel.Children.Add(progBg);

            var errText = new TextBlock { Text = "", FontSize = 12, Foreground = CinemaTheme.DangerBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
            progPanel.Children.Add(errText);

            Grid.SetRow(progPanel, 3);
            root.Children.Add(progPanel);

            Action<string> openSafeHttps = delegate(string url)
            {
                try
                {
                    Uri u;
                    if (!string.IsNullOrEmpty(url) && Uri.TryCreate(url, UriKind.Absolute, out u) &&
                        string.Equals(u.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                    {
                        Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
                    }
                }
                catch { }
            };

            // Footer Buttons
            var foot = new Grid { Margin = new Thickness(0, 16, 0, 0) };
            var webBtn = CinemaTheme.CreateGlassButton("前往发布页", null, 38, 12.5);
            webBtn.HorizontalAlignment = HorizontalAlignment.Left;
            webBtn.Click += delegate { openSafeHttps(info.HtmlUrl); };
            foot.Children.Add(webBtn);

            var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancelBtn = CinemaTheme.CreateGlassButton("暂不更新", null, 38, 13);
            var updateBtn = CinemaTheme.CreateIvoryButton("立即更新", "refresh", 38, 13.5);
            updateBtn.Margin = new Thickness(10, 0, 0, 0);

            cancelBtn.Click += delegate
            {
                if (downloading && cts != null)
                {
                    cts.Cancel();
                    return;
                }
                win.Close();
            };

            updateBtn.Click += async delegate
            {
                if (downloading) return;
                if (string.IsNullOrEmpty(info.AssetUrl))
                {
                    openSafeHttps(info.HtmlUrl);
                    return;
                }

                downloading = true;
                updateBtn.IsEnabled = false;
                webBtn.IsEnabled = false;
                ((TextBlock)((StackPanel)cancelBtn.Content).Children[0]).Text = "取消下载";
                progPanel.Visibility = Visibility.Visible;
                errText.Visibility = Visibility.Collapsed;
                progFg.Width = 0;
                progPctText.Text = "0%";
                progStage.Text = "正在连接 GitHub 下载最新版本…";

                cts = new CancellationTokenSource();
                var progress = new Progress<UpdateProgress>(delegate(UpdateProgress p)
                {
                    if (dialogClosed) return;
                    progStage.Text = p.Stage;
                    if (p.TotalBytes > 0)
                        progStage.Text = p.Stage + " (" + JsonHelper.FormatBytes(p.BytesReceived) + " / " + JsonHelper.FormatBytes(p.TotalBytes) + ")";
                    progPctText.Text = Math.Round(p.Percent).ToString("0") + "%";
                    double w = progBg.ActualWidth;
                    if (w > 0) progFg.Width = Math.Max(4, w * Math.Min(100.0, Math.Max(0.0, p.Percent)) / 100.0);
                });

                try
                {
                    var staged = await UpdateService.DownloadAndStageAsync(info, progress, cts.Token);
                    if (dialogClosed || cts.IsCancellationRequested) return;
                    progStage.Text = "下载与校验完成，正在自动安装并重启 RIALTO…";
                    progPctText.Text = "100%";
                    if (progBg.ActualWidth > 0) progFg.Width = progBg.ActualWidth;
                    UpdateService.ApplyStagedUpdateAndRestart(staged);
                    updateStarted = true;
                    win.Close();
                }
                catch (OperationCanceledException)
                {
                    if (!dialogClosed)
                    {
                        errText.Text = "已取消更新下载。";
                        errText.Visibility = Visibility.Visible;
                    }
                }
                catch (Exception ex)
                {
                    if (store != null) store.Log("AutoUpdate error: " + ex);
                    if (!dialogClosed)
                    {
                        errText.Text = "更新失败：" + ex.Message;
                        errText.Visibility = Visibility.Visible;
                    }
                }
                finally
                {
                    downloading = false;
                    if (!updateStarted && !dialogClosed)
                    {
                        updateBtn.IsEnabled = true;
                        webBtn.IsEnabled = true;
                        ((TextBlock)((StackPanel)cancelBtn.Content).Children[0]).Text = "暂不更新";
                    }
                    if (cts != null) { cts.Dispose(); cts = null; }
                }
            };

            win.Closing += delegate
            {
                dialogClosed = true;
                if (downloading && cts != null)
                {
                    try { cts.Cancel(); } catch { }
                }
            };

            rightBtns.Children.Add(cancelBtn);
            rightBtns.Children.Add(updateBtn);
            foot.Children.Add(rightBtns);
            Grid.SetRow(foot, 4);
            root.Children.Add(foot);

            win.Content = root;
            win.ShowDialog();
            return updateStarted;
        }
    }
}
