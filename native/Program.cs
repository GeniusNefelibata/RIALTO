using System;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Windows;

namespace Rialto
{
    public static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [STAThread]
        public static int Main(string[] args)
        {
            try { SetProcessDPIAware(); } catch { }
            // Prevent .NET Framework 4.8 from popping up ghost tooltips on controls that retain keyboard focus.
            try { AppContext.SetSwitch("Switch.UseLegacyToolTipDisplay", true); } catch { }

            // Multicore JIT: parallelizes startup method compilation across CPU cores from run 2 onward.
            try
            {
                string jitDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "userdata", "data");
                if (Directory.Exists(jitDir))
                {
                    System.Runtime.ProfileOptimization.SetProfileRoot(jitDir);
                    System.Runtime.ProfileOptimization.StartProfile("rialto.jit");
                }
            }
            catch { }

            // Enable modern TLS 1.2 + optional TLS 1.3 separately so older Windows builds never fail atomically
            try { ServicePointManager.DefaultConnectionLimit = 64; } catch { }
            try { ServicePointManager.UseNagleAlgorithm = false; } catch { }
            try { ServicePointManager.MaxServicePointIdleTime = 30000; } catch { }
            try { ServicePointManager.EnableDnsRoundRobin = true; } catch { }
            try { ServicePointManager.DnsRefreshTimeout = 30000; } catch { }
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)12288; } catch { }

            bool isSelfTest = Array.IndexOf(args, "--selftest") >= 0;
            var store = new AppStore(!isSelfTest);

            // Prevent multiple concurrent instances from racing on the same userdata/data directory
            System.Threading.Mutex singleMutex = null;
            if (!isSelfTest)
            {
                bool createdNew;
                string mutexName = "Local\\RIALTO_" + AppStore.Sha1Short((store.DataDir ?? "").ToLowerInvariant(), 12);
                singleMutex = new System.Threading.Mutex(true, mutexName, out createdNew);
                if (!createdNew)
                {
                    try
                    {
                        IntPtr existing = FindWindow(null, "RIALTO");
                        if (existing != IntPtr.Zero)
                        {
                            ShowWindow(existing, 9); // SW_RESTORE
                            SetForegroundWindow(existing);
                        }
                    }
                    catch { }
                    try { singleMutex.Dispose(); } catch { }
                    return 0;
                }
                store.StartBackgroundLibraryLoad();
            }

            // Optional CLI self-test mode: RIALTO.exe --selftest
            if (isSelfTest)
            {
                string mpvDll = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "libmpv-2.dll");
                Console.WriteLine("RIALTO Native SelfTest OK");
                Console.WriteLine("DataDir: " + store.DataDir);
                Console.WriteLine("LibraryItems: " + store.Library.Count);
                Console.WriteLine("HasCookie: " + (!string.IsNullOrEmpty(store.Config.Cookies)));
                Console.WriteLine("libmpv-2.dll: " + File.Exists(mpvDll));
                // Test QR encoding
                var mat = QrCodeEncoder.EncodeMatrix("https://su.quark.cn/4_eMHBJ?token=test-1234-5678&client_id=532&ssb=weblogin&uc_param_str=&uc_biz_str=S%3Acustom%7COPT%3ASAREA%400");
                Console.WriteLine("QrMatrix: " + mat.GetLength(0) + "x" + mat.GetLength(1));
                return 0;
            }

            var app = new Application();
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs ex)
            {
                try { store.Log("Domain UnhandledException: " + ex.ExceptionObject); } catch { }
            };
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += delegate(object s, System.Threading.Tasks.UnobservedTaskExceptionEventArgs ex)
            {
                try { store.Log("UnobservedTaskException: " + ex.Exception); } catch { }
                ex.SetObserved();
            };
            long lastUiErrMs = 0;
            int uiErrBurst = 0;
            app.DispatcherUnhandledException += delegate(object s, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs ex)
            {
                long now = JsonHelper.NowMs();
                if (now - lastUiErrMs > 5000) { uiErrBurst = 0; lastUiErrMs = now; }
                uiErrBurst++;
                if (uiErrBurst <= 5) store.Log("UI UnhandledException: " + ex.Exception);
                ex.Handled = true;
            };

            try
            {
                var win = new MainWindow(store);
                app.MainWindow = win;
                win.Show();
                return app.Run();
            }
            catch (Exception ex)
            {
                store.Log("FATAL: " + ex);
                MessageBox.Show("RIALTO 启动异常：\n\n" + ex.Message, "RIALTO", MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
            finally
            {
                if (singleMutex != null)
                {
                    try { singleMutex.ReleaseMutex(); } catch { }
                    try { singleMutex.Dispose(); } catch { }
                }
            }
        }
    }
}
