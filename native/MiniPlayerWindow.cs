using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Rialto
{
    /// <summary>
    /// Standalone always-on-top Picture-in-Picture host window that reparents the active
    /// libmpv Win32 HWND without interrupting playback, buffering, or subtitles.
    /// Locks resize aspect ratio via WM_SIZING and keeps both the video HWND and
    /// PlayerOverlayWindow locked to exact physical pixels via WM_WINDOWPOSCHANGED.
    /// </summary>
    public class MiniPlayerWindow : Window
    {
        private const int WM_SIZE = 0x0005;
        private const int WM_GETMINMAXINFO = 0x0024;
        private const int WM_WINDOWPOSCHANGED = 0x0047;
        private const int WM_NCCALCSIZE = 0x0083;
        private const int WM_NCHITTEST = 0x0084;
        private const int WM_NCLBUTTONDOWN = 0x00A1;
        private const int WM_SIZING = 0x0214;
        private const int WM_EXITSIZEMOVE = 0x0232;

        public const int HTCLIENT = 1;
        public const int HTCAPTION = 2;
        public const int HTLEFT = 10;
        public const int HTRIGHT = 11;
        public const int HTTOP = 12;
        public const int HTTOPLEFT = 13;
        public const int HTTOPRIGHT = 14;
        public const int HTBOTTOM = 15;
        public const int HTBOTTOMLEFT = 16;
        public const int HTBOTTOMRIGHT = 17;

        private const int WMSZ_LEFT = 1;
        private const int WMSZ_RIGHT = 2;
        private const int WMSZ_TOP = 3;
        private const int WMSZ_TOPLEFT = 4;
        private const int WMSZ_TOPRIGHT = 5;
        private const int WMSZ_BOTTOM = 6;
        private const int WMSZ_BOTTOMLEFT = 7;
        private const int WMSZ_BOTTOMRIGHT = 8;

        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_FRAMECHANGED = 0x0020;
        private const int GWL_STYLE = -16;
        private const int WS_CLIPCHILDREN = 0x02000000;
        private const int MONITOR_DEFAULTTONULL = 0;
        private const int MONITOR_DEFAULTTONEAREST = 2;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_ROUND = 2;

        private const double MinDipWidth = 340.0;
        private const double MaxDipWidth = 1280.0;
        private const double DefaultDipWidth = 480.0;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO
        {
            public POINT ptReserved;
            public POINT ptMaxSize;
            public POINT ptMaxPosition;
            public POINT ptMinTrackSize;
            public POINT ptMaxTrackSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public int dwFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MARGINS
        {
            public int Left;
            public int Right;
            public int Top;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int dwFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromRect(ref RECT lprc, int dwFlags);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS pMarInset);

        private readonly Action _onCloseRequested;
        private readonly Action<double, double, double> _onBoundsCommitted;
        private MpvVideoHost _mpvHost;
        private Window _overlayWindow;
        private IntPtr _hwnd = IntPtr.Zero;
        private HwndSource _hwndSource;
        private double _aspectRatio = 16.0 / 9.0;
        private bool _isPinned = true;
        private bool _allowTrueClose;

        public IntPtr Hwnd { get { return _hwnd; } }
        public bool IsPinned { get { return _isPinned; } }
        public double AspectRatio { get { return _aspectRatio; } }

        public MiniPlayerWindow(Action onCloseRequested, Action<double, double, double> onBoundsCommitted)
        {
            _onCloseRequested = onCloseRequested;
            _onBoundsCommitted = onBoundsCommitted;

            Title = "RIALTO 小窗播放";
            Owner = null;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.CanResize;
            ShowInTaskbar = false;
            Topmost = true;
            Background = Brushes.Black;
            WindowStartupLocation = WindowStartupLocation.Manual;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;

            SourceInitialized += OnSourceInitialized;
        }

        public void AllowTrueClose()
        {
            _allowTrueClose = true;
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (!_allowTrueClose)
            {
                e.Cancel = true;
                if (_onCloseRequested != null) _onCloseRequested();
                return;
            }
            if (_hwndSource != null)
            {
                _hwndSource.RemoveHook(WndProc);
                _hwndSource = null;
            }
            base.OnClosing(e);
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            _hwndSource = HwndSource.FromHwnd(_hwnd);
            if (_hwndSource != null) _hwndSource.AddHook(WndProc);

            try
            {
                long style = GetWindowLongPtr64(_hwnd, GWL_STYLE).ToInt64();
                if ((style & WS_CLIPCHILDREN) == 0)
                {
                    SetWindowLongPtr64(_hwnd, GWL_STYLE, new IntPtr(style | WS_CLIPCHILDREN));
                    SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
                }
            }
            catch { }

            try
            {
                int pref = DWMWCP_ROUND;
                DwmSetWindowAttribute(_hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
            }
            catch { }
            try
            {
                var shadow = new MARGINS { Left = 0, Right = 0, Top = 0, Bottom = 1 };
                DwmExtendFrameIntoClientArea(_hwnd, ref shadow);
            }
            catch { }
        }

        public void BindAttachedWindows(MpvVideoHost mpvHost, Window overlayWindow)
        {
            _mpvHost = mpvHost;
            _overlayWindow = overlayWindow;
        }

        public void UnbindAttachedWindows()
        {
            _mpvHost = null;
            _overlayWindow = null;
        }

        public void SetPinned(bool pinned)
        {
            _isPinned = pinned;
            if (pinned)
            {
                Topmost = true;
                if (_overlayWindow != null) _overlayWindow.Topmost = true;
            }
            else
            {
                if (_overlayWindow != null) _overlayWindow.Topmost = false;
                Topmost = false;
            }
            ApplyTopmostWin32(pinned);
        }

        public void ApplyTopmostWin32(bool pinned)
        {
            IntPtr insertAfter = pinned ? HWND_TOPMOST : HWND_NOTOPMOST;
            uint flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE;
            IntPtr ovHwnd = _overlayWindow != null ? new WindowInteropHelper(_overlayWindow).Handle : IntPtr.Zero;
            if (pinned)
            {
                if (_hwnd != IntPtr.Zero) SetWindowPos(_hwnd, insertAfter, 0, 0, 0, 0, flags);
                if (ovHwnd != IntPtr.Zero) SetWindowPos(ovHwnd, insertAfter, 0, 0, 0, 0, flags);
            }
            else
            {
                if (ovHwnd != IntPtr.Zero) SetWindowPos(ovHwnd, insertAfter, 0, 0, 0, 0, flags);
                if (_hwnd != IntPtr.Zero) SetWindowPos(_hwnd, insertAfter, 0, 0, 0, 0, flags);
            }
        }

        public void PlaceInitialBounds(AppStore store, double aspectRatio)
        {
            _aspectRatio = ClampAspect(aspectRatio);
            double w = store != null ? store.GetPrefDouble("miniWidth", DefaultDipWidth) : DefaultDipWidth;
            if (double.IsNaN(w) || double.IsInfinity(w) || w < MinDipWidth) w = DefaultDipWidth;
            w = Math.Max(MinDipWidth, Math.Min(MaxDipWidth, w));
            double h = Math.Round(w / _aspectRatio);

            double savedLeft = store != null ? store.GetPrefDouble("miniLeft", double.NaN) : double.NaN;
            double savedTop = store != null ? store.GetPrefDouble("miniTop", double.NaN) : double.NaN;

            var work = SystemParameters.WorkArea;
            double left = work.Right - w - 28;
            double top = work.Bottom - h - 28;

            if (!double.IsNaN(savedLeft) && !double.IsNaN(savedTop) &&
                !double.IsInfinity(savedLeft) && !double.IsInfinity(savedTop))
            {
                double dpiX = 1.0, dpiY = 1.0;
                GetDpiScale(out dpiX, out dpiY);
                var testRect = new RECT
                {
                    Left = (int)Math.Round(savedLeft * dpiX),
                    Top = (int)Math.Round(savedTop * dpiY),
                    Right = (int)Math.Round((savedLeft + w) * dpiX),
                    Bottom = (int)Math.Round((savedTop + h) * dpiY)
                };
                IntPtr mon = MonitorFromRect(ref testRect, MONITOR_DEFAULTTONULL);
                if (mon != IntPtr.Zero)
                {
                    var mi = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
                    if (GetMonitorInfo(mon, ref mi))
                    {
                        double mLeft = mi.rcWork.Left / dpiX;
                        double mTop = mi.rcWork.Top / dpiY;
                        double mRight = mi.rcWork.Right / dpiX;
                        double mBottom = mi.rcWork.Bottom / dpiY;
                        double maxW = Math.Max(MinDipWidth, (mRight - mLeft) * 0.78);
                        if (w > maxW)
                        {
                            w = Math.Round(maxW);
                            h = Math.Round(w / _aspectRatio);
                        }
                        left = Math.Max(mLeft, Math.Min(mRight - w, savedLeft));
                        top = Math.Max(mTop, Math.Min(mBottom - h, savedTop));
                    }
                }
            }

            Width = w;
            Height = h;
            Left = left;
            Top = top;
        }

        public void UpdateAspectRatio(double aspectRatio, bool adjustHeightNow)
        {
            double clamped = ClampAspect(aspectRatio);
            if (Math.Abs(clamped - _aspectRatio) < 0.015) return;
            _aspectRatio = clamped;
            if (!adjustHeightNow || !IsVisible) return;

            double curW = ActualWidth > 0 ? ActualWidth : Width;
            if (curW < MinDipWidth) curW = DefaultDipWidth;
            double newH = Math.Round(curW / _aspectRatio);
            double curBottom = Top + (ActualHeight > 0 ? ActualHeight : Height);
            double newTop = curBottom - newH;

            double dpiX, dpiY;
            GetDpiScale(out dpiX, out dpiY);
            RECT workPx;
            if (TryGetCurrentMonitorWorkPx(out workPx))
            {
                double mTop = workPx.Top / dpiY;
                double mBottom = workPx.Bottom / dpiY;
                if (newTop < mTop) newTop = mTop;
                if (newTop + newH > mBottom) newTop = Math.Max(mTop, mBottom - newH);
            }

            Top = newTop;
            Height = newH;
            SyncAttachedWindows();
        }

        public void BeginNativeMove()
        {
            if (_hwnd == IntPtr.Zero) return;
            ReleaseCapture();
            SendMessage(_hwnd, WM_NCLBUTTONDOWN, new IntPtr(HTCAPTION), IntPtr.Zero);
        }

        public void BeginNativeResize(int hitTest)
        {
            if (_hwnd == IntPtr.Zero) return;
            ReleaseCapture();
            SendMessage(_hwnd, WM_NCLBUTTONDOWN, new IntPtr(hitTest), IntPtr.Zero);
        }

        public void GetClientSizePx(out int widthPx, out int heightPx)
        {
            widthPx = 1;
            heightPx = 1;
            if (_hwnd == IntPtr.Zero) return;
            RECT rc;
            if (GetClientRect(_hwnd, out rc))
            {
                widthPx = Math.Max(1, rc.Right - rc.Left);
                heightPx = Math.Max(1, rc.Bottom - rc.Top);
            }
        }

        public void SyncAttachedWindows()
        {
            if (_hwnd == IntPtr.Zero || !IsVisible) return;
            RECT rc;
            if (!GetClientRect(_hwnd, out rc)) return;
            int w = Math.Max(1, rc.Right - rc.Left);
            int h = Math.Max(1, rc.Bottom - rc.Top);
            var pt = new POINT { X = 0, Y = 0 };
            ClientToScreen(_hwnd, ref pt);

            if (_mpvHost != null && _mpvHost.IsReparented)
            {
                _mpvHost.SyncReparentedSize(w, h);
            }
            if (_overlayWindow != null && _overlayWindow.IsVisible)
            {
                IntPtr overlayHwnd = new WindowInteropHelper(_overlayWindow).Handle;
                if (overlayHwnd != IntPtr.Zero)
                {
                    SetWindowPos(overlayHwnd, IntPtr.Zero, pt.X, pt.Y, w, h, SWP_NOZORDER | SWP_NOACTIVATE);
                }
            }
        }

        private static double ClampAspect(double aspect)
        {
            if (double.IsNaN(aspect) || double.IsInfinity(aspect) || aspect <= 0.1)
                return 16.0 / 9.0;
            // Match native ratio for 4:3 ~ 2:1 (zero black bars), gently cap ultra-wide 2.35:1+ films at 2.0:1
            // so the floating window stays well-proportioned and hover HUD bars do not crowd the center frame.
            return Math.Max(1.25, Math.Min(2.0, aspect));
        }

        private void GetDpiScale(out double dpiX, out double dpiY)
        {
            dpiX = 1.0;
            dpiY = 1.0;
            try
            {
                var src = PresentationSource.FromVisual(this);
                if (src != null && src.CompositionTarget != null)
                {
                    dpiX = src.CompositionTarget.TransformToDevice.M11;
                    dpiY = src.CompositionTarget.TransformToDevice.M22;
                }
            }
            catch { }
        }

        private bool TryGetCurrentMonitorWorkPx(out RECT workPx)
        {
            workPx = new RECT();
            if (_hwnd == IntPtr.Zero) return false;
            IntPtr mon = MonitorFromWindow(_hwnd, MONITOR_DEFAULTTONEAREST);
            if (mon == IntPtr.Zero) return false;
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
            if (!GetMonitorInfo(mon, ref mi)) return false;
            workPx = mi.rcWork;
            return true;
        }

        private void GetTrackLimitsPx(out int minW, out int maxW, out int minH, out int maxH)
        {
            double dpiX, dpiY;
            GetDpiScale(out dpiX, out dpiY);
            minW = (int)Math.Round(MinDipWidth * dpiX);
            maxW = (int)Math.Round(MaxDipWidth * dpiX);
            RECT work;
            if (TryGetCurrentMonitorWorkPx(out work))
            {
                int workW = Math.Max(minW, work.Right - work.Left);
                int workH = Math.Max(200, work.Bottom - work.Top);
                maxW = Math.Min(maxW, (int)Math.Round(workW * 0.78));
                int maxWByH = (int)Math.Round(workH * 0.78 * _aspectRatio);
                maxW = Math.Max(minW, Math.Min(maxW, maxWByH));
            }
            minH = Math.Max(140, (int)Math.Round(minW / _aspectRatio));
            maxH = Math.Max(minH, (int)Math.Round(maxW / _aspectRatio));
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_NCCALCSIZE && wParam != IntPtr.Zero)
            {
                handled = true;
                return IntPtr.Zero;
            }

            if (msg == WM_GETMINMAXINFO)
            {
                int minW, maxW, minH, maxH;
                GetTrackLimitsPx(out minW, out maxW, out minH, out maxH);
                var mmi = (MINMAXINFO)Marshal.PtrToStructure(lParam, typeof(MINMAXINFO));
                mmi.ptMinTrackSize.X = minW;
                mmi.ptMinTrackSize.Y = minH;
                mmi.ptMaxTrackSize.X = maxW;
                mmi.ptMaxTrackSize.Y = maxH;
                Marshal.StructureToPtr(mmi, lParam, true);
                handled = true;
                return IntPtr.Zero;
            }

            if (msg == WM_SIZING)
            {
                int edge = wParam.ToInt32();
                var r = (RECT)Marshal.PtrToStructure(lParam, typeof(RECT));
                int minW, maxW, minH, maxH;
                GetTrackLimitsPx(out minW, out maxW, out minH, out maxH);

                int w = Math.Max(minW, Math.Min(maxW, r.Right - r.Left));
                int h = Math.Max(minH, Math.Min(maxH, r.Bottom - r.Top));

                switch (edge)
                {
                    case WMSZ_LEFT:
                        r.Left = r.Right - w;
                        r.Bottom = r.Top + Math.Max(minH, Math.Min(maxH, (int)Math.Round(w / _aspectRatio)));
                        break;
                    case WMSZ_RIGHT:
                        r.Right = r.Left + w;
                        r.Bottom = r.Top + Math.Max(minH, Math.Min(maxH, (int)Math.Round(w / _aspectRatio)));
                        break;
                    case WMSZ_TOP:
                        r.Top = r.Bottom - h;
                        r.Right = r.Left + Math.Max(minW, Math.Min(maxW, (int)Math.Round(h * _aspectRatio)));
                        break;
                    case WMSZ_BOTTOM:
                        r.Bottom = r.Top + h;
                        r.Right = r.Left + Math.Max(minW, Math.Min(maxW, (int)Math.Round(h * _aspectRatio)));
                        break;
                    case WMSZ_TOPLEFT:
                        h = Math.Max(minH, Math.Min(maxH, (int)Math.Round(w / _aspectRatio)));
                        w = Math.Max(minW, Math.Min(maxW, (int)Math.Round(h * _aspectRatio)));
                        r.Left = r.Right - w;
                        r.Top = r.Bottom - h;
                        break;
                    case WMSZ_TOPRIGHT:
                        h = Math.Max(minH, Math.Min(maxH, (int)Math.Round(w / _aspectRatio)));
                        w = Math.Max(minW, Math.Min(maxW, (int)Math.Round(h * _aspectRatio)));
                        r.Right = r.Left + w;
                        r.Top = r.Bottom - h;
                        break;
                    case WMSZ_BOTTOMLEFT:
                        h = Math.Max(minH, Math.Min(maxH, (int)Math.Round(w / _aspectRatio)));
                        w = Math.Max(minW, Math.Min(maxW, (int)Math.Round(h * _aspectRatio)));
                        r.Left = r.Right - w;
                        r.Bottom = r.Top + h;
                        break;
                    case WMSZ_BOTTOMRIGHT:
                        h = Math.Max(minH, Math.Min(maxH, (int)Math.Round(w / _aspectRatio)));
                        w = Math.Max(minW, Math.Min(maxW, (int)Math.Round(h * _aspectRatio)));
                        r.Right = r.Left + w;
                        r.Bottom = r.Top + h;
                        break;
                }

                Marshal.StructureToPtr(r, lParam, true);
                handled = true;
                return new IntPtr(1);
            }

            if (msg == WM_WINDOWPOSCHANGED || msg == WM_SIZE)
            {
                SyncAttachedWindows();
            }
            else if (msg == WM_EXITSIZEMOVE)
            {
                SyncAttachedWindows();
                if (_onBoundsCommitted != null && ActualWidth >= MinDipWidth - 2)
                {
                    _onBoundsCommitted(Left, Top, ActualWidth);
                }
            }
            else if (msg == WM_NCHITTEST)
            {
                int sx = (short)(lParam.ToInt64() & 0xFFFF);
                int sy = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                RECT rc;
                if (GetClientRect(hwnd, out rc))
                {
                    var origin = new POINT { X = 0, Y = 0 };
                    ClientToScreen(hwnd, ref origin);
                    int x = sx - origin.X;
                    int y = sy - origin.Y;
                    int cw = rc.Right - rc.Left;
                    int ch = rc.Bottom - rc.Top;
                    double dpiX, dpiY;
                    GetDpiScale(out dpiX, out dpiY);
                    int border = Math.Max(6, (int)Math.Round(7 * dpiX));
                    int ht = HitTestBorder(x, y, cw, ch, border);
                    handled = true;
                    return new IntPtr(ht != HTCLIENT ? ht : HTCAPTION);
                }
            }

            return IntPtr.Zero;
        }

        public static int HitTestBorder(double x, double y, double w, double h, double border)
        {
            bool left = x <= border;
            bool right = x >= w - border;
            bool top = y <= border;
            bool bottom = y >= h - border;
            if (top && left) return HTTOPLEFT;
            if (top && right) return HTTOPRIGHT;
            if (bottom && left) return HTBOTTOMLEFT;
            if (bottom && right) return HTBOTTOMRIGHT;
            if (left) return HTLEFT;
            if (right) return HTRIGHT;
            if (top) return HTTOP;
            if (bottom) return HTBOTTOM;
            return HTCLIENT;
        }
    }
}
