using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Runtime.InteropServices;

namespace Rialto
{
    public partial class MainWindow
    {
        private readonly WindowChrome frame = new WindowChrome {
            CaptionHeight=16, ResizeBorderThickness=new Thickness(5),
            GlassFrameThickness=new Thickness(0), CornerRadius=new CornerRadius(0),
            UseAeroCaptionButtons=false
        };
        private StackPanel frameActions;
        private Border framePill;
        private Button zoomAction;

        private void InstallFrame()
        {
            framePill = new Border {
                Width=114, Height=22, CornerRadius=new CornerRadius(0,0,0,10),
                Background=FloatingPillBrush, Opacity=0, IsHitTestVisible=false,
                VerticalAlignment=VerticalAlignment.Top, HorizontalAlignment=HorizontalAlignment.Right
            };
            Panel.SetZIndex(framePill,999);
            _root.Children.Add(framePill);
            frameActions = new StackPanel { Orientation=Orientation.Horizontal,
                VerticalAlignment=VerticalAlignment.Top, HorizontalAlignment=HorizontalAlignment.Right };
            WindowChrome.SetIsHitTestVisibleInChrome(frameActions,true);
            Panel.SetZIndex(frameActions,1000);
            _root.Children.Add(frameActions);
            FrameButton("最小化","M1,6 H11",delegate { WindowState=WindowState.Minimized; });
            zoomAction=FrameButton("最大化","M1,1 H11 V11 H1 Z",delegate {
                WindowState=WindowState==WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            });
            FrameButton("关闭","M1,1 L11,11 M11,1 L1,11",delegate { Close(); },true);
            WindowChrome.SetWindowChrome(this,frame);
            StateChanged+=delegate { UpdateFrame(); };
            SourceInitialized+=delegate { UpdateFrame(); };
            SizeChanged+=delegate { UpdateFrameInsets(); };
            UpdateFrame();
        }

        private Button FrameButton(string name,string path,Action click,bool close=false)
        {
            var icon=new System.Windows.Shapes.Path {
                Width=12,Height=12,Stroke=Brushes.White,StrokeThickness=1,
                Data=Geometry.Parse(path),IsHitTestVisible=false
            };
            var button=new Button {
                Content=icon,Width=38,Height=22,Padding=new Thickness(0),
                BorderThickness=new Thickness(0),Background=Brushes.Transparent,
                Focusable=false,Template=CinemaTheme.RoundedButtonTemplate(0)
            };
            AutomationProperties.SetName(button,name);
            var hover=close ? new SolidColorBrush(Color.FromRgb(196,43,53))
                            : new SolidColorBrush(Color.FromArgb(44,255,255,255));
            button.MouseEnter+=delegate { button.Background=hover; };
            button.MouseLeave+=delegate { button.Background=Brushes.Transparent; };
            button.Click+=delegate { click(); };
            frameActions.Children.Add(button);
            return button;
        }

        private void UpdateFrame()
        {
            if (_togglingFullscreen || WindowState==WindowState.Minimized) return;
            bool fullPlayer = _playerOpen && !_inMiniMode;
            frameActions.Visibility=_isFullscreen ? Visibility.Collapsed : Visibility.Visible;
            if (framePill!=null) framePill.Visibility=(_isFullscreen || fullPlayer) ? Visibility.Collapsed : Visibility.Visible;
            // The native video HWND sits above WPF controls when playing in a window.
            _playerLayer.Margin=new Thickness(0,fullPlayer && !_isFullscreen ? 22 : 0,0,0);
            bool max=WindowState==WindowState.Maximized;
            ((System.Windows.Shapes.Path)zoomAction.Content).Data=Geometry.Parse(max
                ? "M1,3 H9 V11 H1 Z M3,3 V1 H11 V9 H9" : "M1,1 H11 V11 H1 Z");
            AutomationProperties.SetName(zoomAction,max?"还原":"最大化");
            UpdateFrameInsets();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Bounds { public int left,top,right,bottom; }
        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorBounds { public int size; public Bounds monitor,work; public int flags; }
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd,int flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorBounds info);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd,out Bounds bounds);

        // Maximized chrome can extend past the monitor's work area by the invisible resize frame.
        private void UpdateFrameInsets()
        {
            if (_togglingFullscreen || WindowState==WindowState.Minimized) return;
            var margin=new Thickness(0);
            if (!_isFullscreen && WindowState==WindowState.Maximized)
            {
                var src=PresentationSource.FromVisual(this) as HwndSource;
                if (src==null || src.CompositionTarget==null) return;
                var info=new MonitorBounds{size=Marshal.SizeOf(typeof(MonitorBounds))};
                Bounds rect;
                if (!GetMonitorInfo(MonitorFromWindow(src.Handle,2),ref info) || !GetWindowRect(src.Handle,out rect)) return;
                var scale=src.CompositionTarget.TransformFromDevice;
                margin=new Thickness(Math.Max(0,info.work.left-rect.left)*scale.M11,
                    Math.Max(0,info.work.top-rect.top)*scale.M22,
                    Math.Max(0,rect.right-info.work.right)*scale.M11,
                    Math.Max(0,rect.bottom-info.work.bottom)*scale.M22);
            }
            if (_root.Margin!=margin) _root.Margin=margin;
        }
    }
}
