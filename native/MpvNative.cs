using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Interop;

namespace Rialto
{
    public static class MpvApi
    {
        public const int MPV_FORMAT_STRING = 1;
        public const int MPV_FORMAT_FLAG = 3;
        public const int MPV_FORMAT_INT64 = 4;
        public const int MPV_FORMAT_DOUBLE = 5;

        public const int MPV_EVENT_NONE = 0;
        public const int MPV_EVENT_END_FILE = 7;
        public const int MPV_END_FILE_REASON_ERROR = 4;

        [StructLayout(LayoutKind.Sequential)]
        public struct MpvEvent
        {
            public int event_id;
            public int error;
            public ulong reply_userdata;
            public IntPtr data;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MpvEventEndFile
        {
            public int reason;
            public int error;
        }

        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr mpv_create();

        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_initialize(IntPtr ctx);

        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern void mpv_terminate_destroy(IntPtr ctx);

        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_set_option(IntPtr ctx, byte[] name, int format, ref long data);

        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_set_option_string(IntPtr ctx, byte[] name, byte[] data);

        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_set_property_string(IntPtr ctx, byte[] name, byte[] data);

        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_set_property(IntPtr ctx, byte[] name, int format, ref double data);

        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_set_property(IntPtr ctx, byte[] name, int format, ref long data);

        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_set_property(IntPtr ctx, byte[] name, int format, ref int data);

        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_get_property(IntPtr ctx, byte[] name, int format, out double data);

        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_get_property(IntPtr ctx, byte[] name, int format, out long data);

        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_get_property(IntPtr ctx, byte[] name, int format, out int data);

        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr mpv_get_property_string(IntPtr ctx, byte[] name);

        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern void mpv_free(IntPtr ptr);

        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_command(IntPtr ctx, IntPtr[] args);

        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_command_async(IntPtr ctx, ulong replyUserdata, IntPtr[] args);

        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr mpv_error_string(int error);

        [DllImport("libmpv-2.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr mpv_wait_event(IntPtr ctx, double timeout);

        public static byte[] Utf8Z(string s)
        {
            byte[] raw = Encoding.UTF8.GetBytes(s ?? "");
            byte[] z = new byte[raw.Length + 1];
            Buffer.BlockCopy(raw, 0, z, 0, raw.Length);
            return z;
        }

        public static string PtrToUtf8(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero) return null;
            int len = 0;
            while (Marshal.ReadByte(ptr, len) != 0) len++;
            byte[] buf = new byte[len];
            Marshal.Copy(ptr, buf, 0, len);
            return Encoding.UTF8.GetString(buf);
        }

        public static int Command(IntPtr ctx, bool asyncCall, params string[] args)
        {
            if (ctx == IntPtr.Zero) return -1;
            var ptrs = new IntPtr[args.Length + 1];
            try
            {
                for (int i = 0; i < args.Length; i++)
                {
                    byte[] z = Utf8Z(args[i]);
                    IntPtr p = Marshal.AllocHGlobal(z.Length);
                    Marshal.Copy(z, 0, p, z.Length);
                    ptrs[i] = p;
                }
                ptrs[args.Length] = IntPtr.Zero;
                return asyncCall ? mpv_command_async(ctx, 0, ptrs) : mpv_command(ctx, ptrs);
            }
            finally
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (ptrs[i] != IntPtr.Zero) Marshal.FreeHGlobal(ptrs[i]);
                }
            }
        }
    }

    /// <summary>
    /// Native Win32 HWND host embedding libmpv GPU hardware-accelerated video inside WPF.
    /// </summary>
    public class MpvVideoHost : HwndHost
    {
        private const int WS_CHILD = 0x40000000;
        private const int WS_VISIBLE = 0x10000000;
        private const int WS_CLIPCHILDREN = 0x02000000;
        private const int WS_CLIPSIBLINGS = 0x04000000;
        private const int BLACK_BRUSH = 4;
        private const uint WM_SIZE = 0x0005;
        private const int SW_SHOWNA = 8;
        private const string HOST_CLASS_NAME = "RialtoMpvBlackHost";

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        private static readonly WndProcDelegate _blackWndProc = BlackHostWndProc;
        private static bool _hostClassRegistered;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEX
        {
            public uint cbSize;
            public uint style;
            public WndProcDelegate lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("gdi32.dll")]
        private static extern IntPtr GetStockObject(int fnObject);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(
            int exStyle, string className, string windowName, int style,
            int x, int y, int width, int height,
            IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyWindow(IntPtr hwnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        private const uint GW_CHILD = 5;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_FRAMECHANGED = 0x0020;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private const uint SWP_ASYNCWINDOWPOS = 0x4000;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibrary(string lpFileName);

        private static IntPtr BlackHostWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            if (msg == WM_SIZE && hWnd != IntPtr.Zero)
            {
                int w = Math.Max(1, (int)(lParam.ToInt64() & 0xFFFF));
                int h = Math.Max(1, (int)((lParam.ToInt64() >> 16) & 0xFFFF));
                IntPtr child = GetWindow(hWnd, GW_CHILD);
                if (child != IntPtr.Zero)
                {
                    SetWindowPos(child, IntPtr.Zero, 0, 0, w, h, SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
                }
            }
            return DefWindowProc(hWnd, msg, wParam, lParam);
        }

        private static string EnsureBlackHostClass()
        {
            if (_hostClassRegistered) return HOST_CLASS_NAME;
            try
            {
                var wc = new WNDCLASSEX
                {
                    cbSize = (uint)Marshal.SizeOf(typeof(WNDCLASSEX)),
                    lpfnWndProc = _blackWndProc,
                    hInstance = GetModuleHandle(null),
                    hbrBackground = GetStockObject(BLACK_BRUSH),
                    lpszClassName = HOST_CLASS_NAME
                };
                ushort atom = RegisterClassEx(ref wc);
                if (atom != 0 || Marshal.GetLastWin32Error() == 1410)
                {
                    _hostClassRegistered = true;
                    return HOST_CLASS_NAME;
                }
            }
            catch { }
            return "static";
        }

        private IntPtr _hwnd = IntPtr.Zero;
        private IntPtr _videoHwnd = IntPtr.Zero;
        private bool _isReparented;
        private IntPtr _mpv = IntPtr.Zero;
        private readonly AppStore _store;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();
        private bool _initialized;

        public event Action Ready;
        public string InitError { get; private set; }
        public IntPtr ChildHwnd { get { return _videoHwnd != IntPtr.Zero ? _videoHwnd : _hwnd; } }
        public bool IsReparented { get { return _isReparented; } }

        public MpvVideoHost(AppStore store)
        {
            _store = store;
            InitError = "";
        }

        public bool IsReady { get { return _initialized && _mpv != IntPtr.Zero; } }

        protected override HandleRef BuildWindowCore(HandleRef hwndParent)
        {
            string cls = EnsureBlackHostClass();
            int initW = Math.Max(1, (int)ActualWidth);
            int initH = Math.Max(1, (int)ActualHeight);
            _hwnd = CreateWindowEx(
                0, cls, "",
                WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS,
                0, 0, initW, initH,
                hwndParent.Handle, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);

            // Dedicated unsubclassed Win32 child passed to libmpv as wid.
            // Because WPF HwndHost only subclasses _hwnd, reparenting _videoHwnd to
            // MiniPlayerWindow avoids HwndHost fighting SetWindowPos or calling SW_HIDE.
            _videoHwnd = CreateWindowEx(
                0, cls, "",
                WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS,
                0, 0, initW, initH,
                _hwnd, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);

            InitMpv();
            return new HandleRef(this, _hwnd);
        }

        protected override void OnWindowPositionChanged(Rect rcBoundingBox)
        {
            base.OnWindowPositionChanged(rcBoundingBox);
            if (!_isReparented && _hwnd != IntPtr.Zero && _videoHwnd != IntPtr.Zero)
            {
                RECT rc;
                if (GetClientRect(_hwnd, out rc))
                {
                    int w = Math.Max(1, rc.Right - rc.Left);
                    int h = Math.Max(1, rc.Bottom - rc.Top);
                    SetWindowPos(_videoHwnd, IntPtr.Zero, 0, 0, w, h, SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
                }
            }
        }

        public bool AttachToParent(IntPtr newParent, int widthPx, int heightPx)
        {
            if (_videoHwnd == IntPtr.Zero || newParent == IntPtr.Zero) return false;
            _isReparented = true;
            SetParent(_videoHwnd, newParent);
            ShowWindow(_videoHwnd, SW_SHOWNA);
            SetWindowPos(
                _videoHwnd, IntPtr.Zero, 0, 0,
                Math.Max(1, widthPx), Math.Max(1, heightPx),
                SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_SHOWWINDOW);
            InvalidateRect(_videoHwnd, IntPtr.Zero, false);
            return true;
        }

        public void SyncReparentedSize(int widthPx, int heightPx)
        {
            if (!_isReparented || _videoHwnd == IntPtr.Zero) return;
            if (!IsWindowVisible(_videoHwnd)) ShowWindow(_videoHwnd, SW_SHOWNA);
            SetWindowPos(
                _videoHwnd, IntPtr.Zero, 0, 0,
                Math.Max(1, widthPx), Math.Max(1, heightPx),
                SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }

        public void RestoreOriginalParent(int widthPx = 0, int heightPx = 0)
        {
            if (!_isReparented) return;
            _isReparented = false;
            if (_videoHwnd != IntPtr.Zero && _hwnd != IntPtr.Zero)
            {
                SetParent(_videoHwnd, _hwnd);
                ShowWindow(_videoHwnd, SW_SHOWNA);
                int w = widthPx;
                int h = heightPx;
                if (w <= 0 || h <= 0)
                {
                    RECT rc;
                    if (GetClientRect(_hwnd, out rc))
                    {
                        w = rc.Right - rc.Left;
                        h = rc.Bottom - rc.Top;
                    }
                }
                if (w > 0 && h > 0)
                {
                    SetWindowPos(
                        _videoHwnd, IntPtr.Zero, 0, 0,
                        w, h,
                        SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_SHOWWINDOW);
                }
            }
            try { UpdateWindowPos(); } catch { }
        }

        public double GetVideoAspectRatio()
        {
            double aspect = GetDouble("video-params/aspect", 0);
            if (aspect <= 0.1 || double.IsNaN(aspect) || double.IsInfinity(aspect))
            {
                double dw = GetDouble("dwidth", 0);
                double dh = GetDouble("dheight", 0);
                if (dw > 0 && dh > 0) aspect = dw / dh;
            }
            if (aspect <= 0.1 || double.IsNaN(aspect) || double.IsInfinity(aspect))
            {
                long vw = GetInt64("video-params/w", 0);
                long vh = GetInt64("video-params/h", 0);
                if (vw > 0 && vh > 0) aspect = (double)vw / vh;
            }
            if (aspect <= 0.1 || double.IsNaN(aspect) || double.IsInfinity(aspect))
                aspect = 16.0 / 9.0;
            return Math.Max(1.25, Math.Min(2.55, aspect));
        }

        private void InitMpv()
        {
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string dllPath = Path.Combine(baseDir, "libmpv-2.dll");
                if (File.Exists(dllPath)) LoadLibrary(dllPath);

                _mpv = MpvApi.mpv_create();
                if (_mpv == IntPtr.Zero)
                {
                    InitError = "无法初始化 libmpv 视频引擎";
                    return;
                }

                long wid = (_videoHwnd != IntPtr.Zero ? _videoHwnd : _hwnd).ToInt64();
                // Try gpu-next (libplacebo: Dolby Vision P5/P8/P7-RPU tone mapping & HDR) first,
                // cleanly falling back to standard gpu if an older graphics driver rejects gpu-next.
                bool initOk = ConfigureAndInitializeMpv(wid, true);
                if (!initOk)
                {
                    _mpv = MpvApi.mpv_create();
                    if (_mpv != IntPtr.Zero)
                        initOk = ConfigureAndInitializeMpv(wid, false);
                    else
                        InitError = "无法初始化 libmpv 视频引擎（降级渲染创建失败）";
                }
                if (!initOk)
                {
                    if (string.IsNullOrEmpty(InitError)) InitError = "libmpv 启动失败";
                    return;
                }

                _initialized = true;
                var r = Ready;
                if (r != null) r();
            }
            catch (Exception ex)
            {
                InitError = "加载视频引擎异常：" + ex.Message;
                _store.Log(InitError);
            }
        }

        private bool ConfigureAndInitializeMpv(long wid, bool tryGpuNext)
        {
            MpvApi.mpv_set_option(_mpv, MpvApi.Utf8Z("wid"), MpvApi.MPV_FORMAT_INT64, ref wid);
            SetOpt("vo", tryGpuNext ? "gpu-next" : "gpu");
            SetOpt("hwdec", "auto-safe");
            SetOpt("gpu-shader-cache", "yes");
            if (_store != null && !string.IsNullOrEmpty(_store.DataDir))
            {
                string shaderDir = Path.Combine(_store.DataDir, "shaders");
                try { Directory.CreateDirectory(shaderDir); SetOpt("gpu-shader-cache-dir", shaderDir); } catch { }
            }
            SetOpt("tone-mapping", "auto");
            SetOpt("hdr-compute-peak", "yes");
            if (tryGpuNext) SetOpt("target-colorspace-hint", "yes");
            SetOpt("keep-open", "yes");
            SetOpt("idle", "yes");
            SetOpt("osc", "no");
            SetOpt("osd-level", "0");
            SetOpt("input-default-bindings", "no");
            SetOpt("input-vo-keyboard", "no");
            SetOpt("cursor-autohide", "no");
            SetOpt("force-window", "no");

            // Network & fast-start streaming optimization for 4K Quark / 115 CDN (<3s first frame!)
            SetOpt("user-agent", QuarkClient.WEB_UA);
            SetOpt("referrer", "https://pan.quark.cn/");
            SetOpt("cache", "yes");
            SetOpt("cache-pause-initial", "no");
            SetOpt("cache-pause-wait", "1.5");
            SetOpt("demuxer-readahead-secs", "240");
            SetOpt("demuxer-max-bytes", "256MiB");
            SetOpt("demuxer-max-back-bytes", "32MiB");
            SetOpt("stream-buffer-size", "64KiB");
            SetOpt("demuxer-mkv-probe-start-time", "no");
            SetOpt("network-timeout", "20");
            SetOpt("stream-lavf-o", "reconnect=1,reconnect_streamed=1,reconnect_on_network_error=1,reconnect_on_http_error=5xx,reconnect_delay_max=5");
            SetOpt("tls-verify", "no");

            // Native libass + PGS embedded & external Chinese subtitle rendering
            SetOpt("sub-auto", "no");
            SetOpt("sub-visibility", "yes");
            SetOpt("secondary-sid", "no");
            SetOpt("embeddedfonts", "yes");
            SetOpt("sub-fix-timing", "yes");
            SetOpt("sub-ass-override", "no");
            SetOpt("sub-font", "Noto Sans SC");
            SetOpt("sub-font-size", "46");
            SetOpt("sub-bold", "yes");
            SetOpt("sub-border-size", "2.4");
            SetOpt("sub-border-color", "#CC000000");
            SetOpt("sub-shadow-offset", "1.4");
            SetOpt("sub-shadow-color", "#88000000");
            SetOpt("sub-margin-y", "48");
            SetOpt("sub-codepage", "gb18030");
            SetOpt("slang", "zh,chi,chs,cht,sc,tc,zho,cmn,en,eng");
            SetOpt("alang", "zh,chi,cmn,en,eng");

            int err = MpvApi.mpv_initialize(_mpv);
            if (err < 0)
            {
                string errStr = MpvApi.PtrToUtf8(MpvApi.mpv_error_string(err));
                _store.Log("libmpv init (" + (tryGpuNext ? "gpu-next" : "gpu") + ") failed: " + errStr);
                if (!tryGpuNext) InitError = "libmpv 启动失败：" + errStr;
                MpvApi.mpv_terminate_destroy(_mpv);
                _mpv = IntPtr.Zero;
                return false;
            }
            return true;
        }

        private void SetOpt(string name, string val)
        {
            if (_mpv == IntPtr.Zero) return;
            MpvApi.mpv_set_option_string(_mpv, MpvApi.Utf8Z(name), MpvApi.Utf8Z(val));
        }

        public void SetCookieHeaders(string cookie, string referer = "https://pan.quark.cn/", string origin = "https://pan.quark.cn", string userAgent = null)
        {
            if (!IsReady) return;
            MpvApi.Command(_mpv, false, "change-list", "http-header-fields", "clr", "");
            if (!string.IsNullOrEmpty(cookie))
                MpvApi.Command(_mpv, false, "change-list", "http-header-fields", "append", "Cookie: " + cookie);
            if (!string.IsNullOrEmpty(origin))
                MpvApi.Command(_mpv, false, "change-list", "http-header-fields", "append", "Origin: " + origin);
            MpvApi.mpv_set_property_string(_mpv, MpvApi.Utf8Z("referrer"), MpvApi.Utf8Z(referer ?? ""));
            MpvApi.mpv_set_property_string(_mpv, MpvApi.Utf8Z("user-agent"), MpvApi.Utf8Z(string.IsNullOrEmpty(userAgent) ? QuarkClient.WEB_UA : userAgent));
        }

        private PlayStreamInfo _prepared;
        private double _preparedAt;
        private int _prepareId;

        public bool IsPrepared(PlayStreamInfo info, double position)
        {
            return info != null && info == _prepared && Math.Abs(position - _preparedAt) < 0.01;
        }

        public bool HasPreparedFile(string fid)
        {
            return _prepared != null && _prepared.Fid == fid;
        }

        public void CancelPreparation()
        {
            if (_prepared == null) return;
            _prepared = null;
            _prepareId++;
            StopPlayback();
            LocalStreamProxy.Instance.ClearStreams();
            SetReadAhead(false);
        }

        private int _readBudget = 256;
        public void TuneBuffer(double rate, double ahead)
        {
            if (!IsReady || rate <= 0) return;
            LocalStreamProxy.Instance.AdjustWindow(rate, ahead);
            // Target up to 4 minutes (240s) of readahead cushion, bounded safely at 768 MiB for giant 4K Remuxes.
            int budget = Math.Max(256, (int)Math.Min(768, Math.Ceiling(rate * 240 * 1.15 / 1048576)));
            if (Math.Abs(budget - _readBudget) < 16) return;
            _readBudget = budget;
            MpvApi.mpv_set_property_string(_mpv, MpvApi.Utf8Z("demuxer-max-bytes"), MpvApi.Utf8Z(budget + "MiB"));
        }

        public void SetSteadyPauseWait(bool steady)
        {
            if (!IsReady) return;
            MpvApi.mpv_set_property_string(_mpv, MpvApi.Utf8Z("cache-pause-wait"), MpvApi.Utf8Z(steady ? "6.0" : "1.5"));
        }

        private void SetReadAhead(bool preparing)
        {
            if (!IsReady) return;
            _readBudget = 256;
            MpvApi.mpv_set_property_string(_mpv, MpvApi.Utf8Z("demuxer-max-bytes"), MpvApi.Utf8Z(preparing ? "10MiB" : "256MiB"));
            MpvApi.mpv_set_property_string(_mpv, MpvApi.Utf8Z("demuxer-readahead-secs"), MpvApi.Utf8Z(preparing ? "2" : "240"));
            MpvApi.mpv_set_property_string(_mpv, MpvApi.Utf8Z("cache-pause-wait"), MpvApi.Utf8Z("1.5"));
        }

        // Warm only the chosen original stream. No playback timer or progress writes run here.
        public async void PrepareRaw(
            PlayStreamInfo stream,
            MediaFile file,
            string cookie,
            double position,
            string origin = "https://pan.quark.cn",
            Func<System.Threading.CancellationToken, System.Threading.Tasks.Task<LocalStreamProxy.StreamRefreshResult>> refreshUrl = null)
        {
            if (!IsReady || IsPrepared(stream, position)) return;
            CancelPreparation();
            int id = ++_prepareId;
            _prepared = stream;
            _preparedAt = position;
            try
            {
                var v = stream.Selected;
                string url = LocalStreamProxy.Instance.RegisterStream(
                    v.Url, cookie, v.UserAgent, v.Referer,
                    origin ?? "https://pan.quark.cn", file.Size, file.Ext,
                    refreshUrl, position > 2);
                SetCookieHeaders("", "", "", QuarkClient.WEB_UA);
                SetReadAhead(true);
                SetHwdec(_store.GetPrefDouble("hwdecEnabled", 1) != 0);
                SetMute(true);
                SetPaused(true);
                PollEndFileError();
                LoadMedia(url, position, true);
                await System.Threading.Tasks.Task.Delay(120000);
                if (id == _prepareId) CancelPreparation();
            }
            catch { if (id == _prepareId) CancelPreparation(); }
        }

        public bool AdoptPreparation(PlayStreamInfo stream, double position)
        {
            if (!IsPrepared(stream, position) || PollEndFileError() != null || GetFlag("idle-active", false))
            {
                CancelPreparation();
                return false;
            }
            _prepared = null;
            _prepareId++;
            SetReadAhead(false);
            SetPaused(false);
            return true;
        }

        public void LoadMedia(string url, double startSeconds = 0, bool paused = false)
        {
            if (!IsReady || string.IsNullOrEmpty(url)) return;
            if (startSeconds > 2)
            {
                string opt = "start=" + startSeconds.ToString("0.00", CultureInfo.InvariantCulture);
                // libmpv v2 loadfile: loadfile <url> <flags> <index> <options>
                // Synchronous dispatch validates argument syntax immediately so 3-arg fallback works if needed.
                int res = MpvApi.Command(_mpv, false, "loadfile", url, "replace", "-1", opt);
                if (res < 0)
                {
                    // Fallback for older 3-arg syntax
                    MpvApi.Command(_mpv, false, "loadfile", url, "replace", opt);
                }
            }
            else
            {
                MpvApi.Command(_mpv, false, "loadfile", url, "replace");
            }
            SetPaused(paused);
        }

        public void StopPlayback()
        {
            if (!IsReady) return;
            MpvApi.Command(_mpv, false, "stop");
        }

        public bool AddSubtitle(string localFilePath, bool select = true, string title = null)
        {
            if (!IsReady || string.IsNullOrEmpty(localFilePath) || !File.Exists(localFilePath)) return false;
            // Avoid stacking duplicate external subtitle tracks if already attached to current stream
            var existing = GetTracks().Find(delegate(MpvTrackInfo t)
            {
                return t.Type == "sub" && t.External &&
                       string.Equals(t.ExternalFilename, localFilePath, StringComparison.OrdinalIgnoreCase);
            });
            if (existing != null)
            {
                if (select)
                {
                    SetSubTrack(existing.Id);
                    SetSubVisible(true);
                }
                return true;
            }
            int res = string.IsNullOrEmpty(title)
                ? MpvApi.Command(_mpv, false, "sub-add", localFilePath, select ? "select" : "auto")
                : MpvApi.Command(_mpv, false, "sub-add", localFilePath, select ? "select" : "auto", title);
            if (res >= 0 && select) SetSubVisible(true);
            return res >= 0;
        }

        public void RemoveSubtitle(int id)
        {
            if (!IsReady || id <= 0) return;
            MpvApi.Command(_mpv, false, "sub-remove", id.ToString(CultureInfo.InvariantCulture));
        }

        public void SetSubTrack(int id)
        {
            if (!IsReady) return;
            if (id <= 0)
            {
                MpvApi.mpv_set_property_string(_mpv, MpvApi.Utf8Z("sid"), MpvApi.Utf8Z("no"));
            }
            else
            {
                MpvApi.mpv_set_property_string(_mpv, MpvApi.Utf8Z("sid"), MpvApi.Utf8Z(id.ToString(CultureInfo.InvariantCulture)));
                SetSubVisible(true);
            }
        }

        public void SetSubVisible(bool visible)
        {
            if (!IsReady) return;
            int flag = visible ? 1 : 0;
            MpvApi.mpv_set_property(_mpv, MpvApi.Utf8Z("sub-visibility"), MpvApi.MPV_FORMAT_FLAG, ref flag);
        }

        public void SetAudioTrack(int id)
        {
            if (!IsReady || id <= 0) return;
            MpvApi.mpv_set_property_string(_mpv, MpvApi.Utf8Z("aid"), MpvApi.Utf8Z(id.ToString(CultureInfo.InvariantCulture)));
        }

        public void SetSubScale(double scale)
        {
            if (!IsReady) return;
            double clamped = Math.Max(0.5, Math.Min(2.5, scale));
            MpvApi.mpv_set_property(_mpv, MpvApi.Utf8Z("sub-scale"), MpvApi.MPV_FORMAT_DOUBLE, ref clamped);
        }

        public void SetSubDelay(double delaySec)
        {
            if (!IsReady) return;
            MpvApi.mpv_set_property(_mpv, MpvApi.Utf8Z("sub-delay"), MpvApi.MPV_FORMAT_DOUBLE, ref delaySec);
        }

        public void SetPaused(bool paused)
        {
            if (!IsReady) return;
            int flag = paused ? 1 : 0;
            MpvApi.mpv_set_property(_mpv, MpvApi.Utf8Z("pause"), MpvApi.MPV_FORMAT_FLAG, ref flag);
        }

        public void TogglePause()
        {
            if (!IsReady) return;
            SetPaused(!GetPaused());
        }

        public void SeekAbsolute(double seconds)
        {
            if (!IsReady) return;
            if (seconds < 0) seconds = 0;
            MpvApi.Command(_mpv, true, "seek", seconds.ToString("0.00", CultureInfo.InvariantCulture), "absolute");
        }

        public void SeekRelative(double deltaSeconds)
        {
            if (!IsReady) return;
            MpvApi.Command(_mpv, true, "seek", deltaSeconds.ToString("0.00", CultureInfo.InvariantCulture), "relative");
        }

        public void SetVolume(double vol0To100)
        {
            if (!IsReady) return;
            double v = Math.Max(0, Math.Min(130, vol0To100));
            MpvApi.mpv_set_property(_mpv, MpvApi.Utf8Z("volume"), MpvApi.MPV_FORMAT_DOUBLE, ref v);
        }

        public void SetMute(bool muted)
        {
            if (!IsReady) return;
            int flag = muted ? 1 : 0;
            MpvApi.mpv_set_property(_mpv, MpvApi.Utf8Z("mute"), MpvApi.MPV_FORMAT_FLAG, ref flag);
        }

        public void SetSpeed(double speed)
        {
            if (!IsReady) return;
            double s = Math.Max(0.25, Math.Min(3.0, speed));
            MpvApi.mpv_set_property(_mpv, MpvApi.Utf8Z("speed"), MpvApi.MPV_FORMAT_DOUBLE, ref s);
        }

        public void SetBrightness(double val) { SetDouble("brightness", Math.Max(-100, Math.Min(100, val))); }
        public void SetContrast(double val) { SetDouble("contrast", Math.Max(-100, Math.Min(100, val))); }
        public void SetSaturation(double val) { SetDouble("saturation", Math.Max(-100, Math.Min(100, val))); }
        public void SetGamma(double val) { SetDouble("gamma", Math.Max(-100, Math.Min(100, val))); }

        public void SetAspectMode(string mode)
        {
            if (!IsReady) return;
            string m = (mode ?? "auto").ToLowerInvariant();
            if (m == "fill")
            {
                MpvApi.mpv_set_property_string(_mpv, MpvApi.Utf8Z("video-aspect-override"), MpvApi.Utf8Z("-1"));
                SetDouble("panscan", 1.0);
            }
            else if (m == "16:9" || m == "4:3" || m == "21:9")
            {
                MpvApi.mpv_set_property_string(_mpv, MpvApi.Utf8Z("video-aspect-override"), MpvApi.Utf8Z(m));
                SetDouble("panscan", 0.0);
            }
            else
            {
                MpvApi.mpv_set_property_string(_mpv, MpvApi.Utf8Z("video-aspect-override"), MpvApi.Utf8Z("-1"));
                SetDouble("panscan", 0.0);
            }
        }

        public void SetHwdec(bool enabled)
        {
            if (!IsReady) return;
            MpvApi.mpv_set_property_string(_mpv, MpvApi.Utf8Z("hwdec"), MpvApi.Utf8Z(enabled ? "auto-safe" : "no"));
        }

        public void SetDouble(string prop, double val)
        {
            if (!IsReady) return;
            double v = val;
            MpvApi.mpv_set_property(_mpv, MpvApi.Utf8Z(prop), MpvApi.MPV_FORMAT_DOUBLE, ref v);
        }

        public double GetDouble(string prop, double fallback = 0)
        {
            if (!IsReady) return fallback;
            double v;
            if (MpvApi.mpv_get_property(_mpv, MpvApi.Utf8Z(prop), MpvApi.MPV_FORMAT_DOUBLE, out v) >= 0 && !double.IsNaN(v))
                return v;
            return fallback;
        }

        public long GetInt64(string prop, long fallback = 0)
        {
            if (!IsReady) return fallback;
            long v;
            if (MpvApi.mpv_get_property(_mpv, MpvApi.Utf8Z(prop), MpvApi.MPV_FORMAT_INT64, out v) >= 0)
                return v;
            return fallback;
        }

        public bool GetFlag(string prop, bool fallback = false)
        {
            if (!IsReady) return fallback;
            int v;
            if (MpvApi.mpv_get_property(_mpv, MpvApi.Utf8Z(prop), MpvApi.MPV_FORMAT_FLAG, out v) >= 0)
                return v != 0;
            return fallback;
        }

        public string GetString(string prop)
        {
            if (!IsReady) return null;
            IntPtr ptr = MpvApi.mpv_get_property_string(_mpv, MpvApi.Utf8Z(prop));
            if (ptr == IntPtr.Zero) return null;
            try { return MpvApi.PtrToUtf8(ptr); }
            finally { MpvApi.mpv_free(ptr); }
        }

        public bool GetPaused() { return GetFlag("pause", false); }
        public double GetTimePos() { return GetDouble("time-pos", 0); }
        public double GetDuration() { return GetDouble("duration", 0); }
        public double GetCacheEnd() { return GetDouble("demuxer-cache-time", 0); }
        public bool IsBuffering() { return GetFlag("paused-for-cache", false) || (GetFlag("core-idle", false) && !GetFlag("idle-active", false) && !GetPaused() && GetDuration() <= 0); }
        public bool IsEofReached() { return GetFlag("eof-reached", false); }

        /// <summary>
        /// Drains pending libmpv events and returns a localized error message if MPV_EVENT_END_FILE ended with an error.
        /// </summary>
        public string PollEndFileError()
        {
            if (!IsReady) return null;
            string errMsg = null;
            for (int i = 0; i < 64; i++)
            {
                IntPtr evPtr = MpvApi.mpv_wait_event(_mpv, 0);
                if (evPtr == IntPtr.Zero) break;
                var ev = (MpvApi.MpvEvent)Marshal.PtrToStructure(evPtr, typeof(MpvApi.MpvEvent));
                if (ev.event_id == MpvApi.MPV_EVENT_NONE) break;
                if (ev.event_id == MpvApi.MPV_EVENT_END_FILE && ev.data != IntPtr.Zero)
                {
                    var ef = (MpvApi.MpvEventEndFile)Marshal.PtrToStructure(ev.data, typeof(MpvApi.MpvEventEndFile));
                    if (ef.reason == MpvApi.MPV_END_FILE_REASON_ERROR)
                    {
                        string detail = ef.error < 0 ? MpvApi.PtrToUtf8(MpvApi.mpv_error_string(ef.error)) : "playback error";
                        errMsg = "视频流打开失败或解码中断（" + (detail ?? "未知错误") + "）";
                    }
                }
            }
            return errMsg;
        }

        public List<MpvTrackInfo> GetTracks()
        {
            var result = new List<MpvTrackInfo>();
            string raw = GetString("track-list");
            if (string.IsNullOrWhiteSpace(raw)) return result;
            try
            {
                var arr = _json.DeserializeObject(raw) as object[];
                if (arr == null) return result;
                foreach (var obj in arr)
                {
                    var d = obj as Dictionary<string, object>;
                    if (d == null) continue;
                    result.Add(new MpvTrackInfo
                    {
                        Id = JsonHelper.Int(d, "id"),
                        DemuxId = JsonHelper.Int(d, "demux-id"),
                        Type = JsonHelper.Str(d, "type"),
                        Title = JsonHelper.Str(d, "title"),
                        Lang = JsonHelper.Str(d, "lang"),
                        Codec = JsonHelper.Str(d, "codec"),
                        Selected = JsonHelper.Bool(d, "selected"),
                        Original = JsonHelper.Bool(d, "original"),
                        IsDefault = JsonHelper.Bool(d, "default"),
                        Commentary = JsonHelper.Bool(d, "commentary"),
                        Descriptive = JsonHelper.Bool(d, "visual-impaired"),
                        Forced = JsonHelper.Bool(d, "forced"),
                        External = JsonHelper.Bool(d, "external"),
                        ExternalFilename = JsonHelper.Str(d, "external-filename")
                    });
                }
            }
            catch { }
            return result;
        }

        public void Shutdown()
        {
            _prepared = null;
            _prepareId++;
            if (_mpv != IntPtr.Zero)
            {
                try { MpvApi.mpv_terminate_destroy(_mpv); } catch { }
                _mpv = IntPtr.Zero;
                _initialized = false;
            }
        }

        protected override void DestroyWindowCore(HandleRef hwnd)
        {
            RestoreOriginalParent();
            Shutdown();
            if (_videoHwnd != IntPtr.Zero)
            {
                DestroyWindow(_videoHwnd);
                _videoHwnd = IntPtr.Zero;
            }
            if (_hwnd != IntPtr.Zero)
            {
                DestroyWindow(_hwnd);
                _hwnd = IntPtr.Zero;
            }
        }
    }
}
