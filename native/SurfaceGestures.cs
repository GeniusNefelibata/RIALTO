using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Rialto
{
    public partial class PlayerOverlayWindow
    {
        private enum ClickZone { Left, Center, Right }

        private const double DoubleClickSeekStepSec = 5.0;
        private const int SingleClickDelayMs = 240;
        private const int SeekComboWindowMs = 750;
        private const double DoubleClickMaxDistancePx = 18.0;

        private DispatcherTimer _singleClickTimer;
        private DispatcherTimer _seekComboTimer;
        private bool _hasPendingClick;
        private bool _secondClickHeld;
        private ClickZone _pendingClickZone;
        private Point _pendingClickPos;

        private bool _seekComboActive;
        private int _seekComboDir; // -1 = left/rewind, +1 = right/forward
        private int _seekComboAccumSec;

        private Border _leftSeekHud;
        private TextBlock _leftSeekText;
        private ScaleTransform _leftSeekScale;
        private Border _rightSeekHud;
        private TextBlock _rightSeekText;
        private ScaleTransform _rightSeekScale;

        private void BuildSurfaceGestures()
        {
            _leftSeekScale = new ScaleTransform(1.0, 1.0);
            _leftSeekHud = MakeSideSeekHud(HorizontalAlignment.Left, _leftSeekScale, out _leftSeekText);
            _root.Children.Add(_leftSeekHud);

            _rightSeekScale = new ScaleTransform(1.0, 1.0);
            _rightSeekHud = MakeSideSeekHud(HorizontalAlignment.Right, _rightSeekScale, out _rightSeekText);
            _root.Children.Add(_rightSeekHud);

            UpdateSideSeekHudLayout(false);

            _singleClickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(SingleClickDelayMs) };
            _singleClickTimer.Tick += delegate
            {
                _singleClickTimer.Stop();
                if (!_hasPendingClick || _secondClickHeld) return;
                _hasPendingClick = false;
                TogglePlayPauseWithFeedback();
            };

            _seekComboTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(SeekComboWindowMs) };
            _seekComboTimer.Tick += delegate
            {
                _seekComboTimer.Stop();
                _seekComboActive = false;
                _seekComboDir = 0;
                _seekComboAccumSec = 0;
                HideSideSeekHuds();
            };
        }

        private static Border MakeSideSeekHud(HorizontalAlignment align, ScaleTransform scale, out TextBlock text)
        {
            text = new TextBlock
            {
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                Foreground = CinemaTheme.TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            return new Border
            {
                HorizontalAlignment = align,
                VerticalAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(22),
                Background = new SolidColorBrush(Color.FromArgb(214, 13, 19, 29)),
                BorderBrush = Liquid.Rim,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(18, 10, 18, 10),
                Opacity = 0,
                IsHitTestVisible = false,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = scale,
                Child = text
            };
        }

        private void UpdateSideSeekHudLayout(bool mini)
        {
            if (_leftSeekHud == null || _rightSeekHud == null) return;
            if (mini)
            {
                _leftSeekHud.Margin = new Thickness(14, 0, 0, 0);
                _rightSeekHud.Margin = new Thickness(0, 0, 14, 0);
                _leftSeekHud.Padding = _rightSeekHud.Padding = new Thickness(10, 5, 10, 5);
                _leftSeekHud.CornerRadius = _rightSeekHud.CornerRadius = new CornerRadius(14);
                _leftSeekText.FontSize = _rightSeekText.FontSize = 13;
            }
            else
            {
                _leftSeekHud.Margin = new Thickness(76, 0, 0, 0);
                _rightSeekHud.Margin = new Thickness(0, 0, 76, 0);
                _leftSeekHud.Padding = _rightSeekHud.Padding = new Thickness(18, 10, 18, 10);
                _leftSeekHud.CornerRadius = _rightSeekHud.CornerRadius = new CornerRadius(22);
                _leftSeekText.FontSize = _rightSeekText.FontSize = 18;
            }
        }

        private void HideSideSeekHuds()
        {
            if (_leftSeekHud != null)
                _leftSeekHud.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(200)) { EasingFunction = _easeIn });
            if (_rightSeekHud != null)
                _rightSeekHud.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(200)) { EasingFunction = _easeIn });
        }

        internal static int ClassifyClickZoneIndex(double x, double totalWidth)
        {
            if (totalWidth <= 0) return 1;
            double ratio = x / totalWidth;
            if (ratio < 0.28) return 0;
            if (ratio > 0.72) return 2;
            return 1;
        }

        private ClickZone GetClickZone(Point p)
        {
            int idx = ClassifyClickZoneIndex(p.X, _root.ActualWidth);
            if (idx == 0) return ClickZone.Left;
            if (idx == 2) return ClickZone.Right;
            return ClickZone.Center;
        }

        private void CancelPendingSurfaceGestures()
        {
            _hasPendingClick = false;
            _secondClickHeld = false;
            if (_singleClickTimer != null) _singleClickTimer.Stop();
            _seekComboActive = false;
            _seekComboDir = 0;
            _seekComboAccumSec = 0;
            if (_seekComboTimer != null) _seekComboTimer.Stop();
            if (_leftSeekHud != null)
            {
                _leftSeekHud.BeginAnimation(UIElement.OpacityProperty, null);
                _leftSeekHud.Opacity = 0;
            }
            if (_rightSeekHud != null)
            {
                _rightSeekHud.BeginAnimation(UIElement.OpacityProperty, null);
                _rightSeekHud.Opacity = 0;
            }
        }

        /// <summary>
        /// Called on Mini-mode MouseDown to prevent the single-click timer from firing while
        /// the user is holding the second click of a double-click (before MouseUp resolves drag vs click).
        /// </summary>
        private void NotifySurfacePointerDown(Point p)
        {
            if (!_hasPendingClick) return;
            ClickZone z = GetClickZone(p);
            double dx = p.X - _pendingClickPos.X;
            double dy = p.Y - _pendingClickPos.Y;
            if (z == _pendingClickZone && dx * dx + dy * dy <= DoubleClickMaxDistancePx * DoubleClickMaxDistancePx)
            {
                _secondClickHeld = true;
                _singleClickTimer.Stop();
            }
        }

        private void HandleSurfaceClick(Point p)
        {
            ClickZone zone = GetClickZone(p);

            // 1. Active seek-combo window: instant 0ms +5s / -5s continuation on same side!
            if (_seekComboActive && ((zone == ClickZone.Left && _seekComboDir < 0) || (zone == ClickZone.Right && _seekComboDir > 0)))
            {
                _hasPendingClick = false;
                _secondClickHeld = false;
                _singleClickTimer.Stop();
                TriggerZoneSeek(_seekComboDir);
                return;
            }

            // Clicking a different zone ends any active combo cleanly
            if (_seekComboActive)
            {
                _seekComboActive = false;
                _seekComboDir = 0;
                _seekComboAccumSec = 0;
                _seekComboTimer.Stop();
                HideSideSeekHuds();
            }

            // 2. Check if this completes a double-click in the same zone
            if (_hasPendingClick)
            {
                double dx = p.X - _pendingClickPos.X;
                double dy = p.Y - _pendingClickPos.Y;
                bool sameZone = zone == _pendingClickZone && (dx * dx + dy * dy <= DoubleClickMaxDistancePx * DoubleClickMaxDistancePx);
                _hasPendingClick = false;
                _secondClickHeld = false;
                _singleClickTimer.Stop();

                if (sameZone)
                {
                    if (zone == ClickZone.Left)
                    {
                        _seekComboActive = true;
                        _seekComboDir = -1;
                        _seekComboAccumSec = 0;
                        TriggerZoneSeek(-1);
                    }
                    else if (zone == ClickZone.Right)
                    {
                        _seekComboActive = true;
                        _seekComboDir = 1;
                        _seekComboAccumSec = 0;
                        TriggerZoneSeek(1);
                    }
                    else
                    {
                        if (_onCenterDoubleClick != null) _onCenterDoubleClick();
                        else if (_onToggleMiniMode != null) _onToggleMiniMode();
                    }
                    return;
                }
            }

            // 3. First click: defer play/pause toggle briefly so double-click never stutters audio
            _hasPendingClick = true;
            _secondClickHeld = false;
            _pendingClickZone = zone;
            _pendingClickPos = p;
            _singleClickTimer.Stop();
            _singleClickTimer.Start();
        }

        private void TriggerZoneSeek(int dir)
        {
            CancelNext();
            double delta = dir * DoubleClickSeekStepSec;
            metrics.Seek(NowMs());
            _mpv.SeekRelative(delta);
            _seekComboAccumSec += (int)DoubleClickSeekStepSec;
            ShowSideSeekHud(dir, _seekComboAccumSec);
            _seekComboTimer.Stop();
            _seekComboTimer.Start();
        }

        private void ShowSideSeekHud(int dir, int totalSec)
        {
            bool isLeft = dir < 0;
            Border active = isLeft ? _leftSeekHud : _rightSeekHud;
            Border other = isLeft ? _rightSeekHud : _leftSeekHud;
            TextBlock text = isLeft ? _leftSeekText : _rightSeekText;
            ScaleTransform scale = isLeft ? _leftSeekScale : _rightSeekScale;

            other.BeginAnimation(UIElement.OpacityProperty, null);
            other.Opacity = 0;

            text.Text = isLeft
                ? (_isMiniMode ? ("« -" + totalSec + "s") : ("«  -" + totalSec + "s"))
                : (_isMiniMode ? ("+" + totalSec + "s »") : ("+" + totalSec + "s  »"));

            active.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.98, TimeSpan.FromMilliseconds(95)) { EasingFunction = _easeOut });

            var pop = new DoubleAnimationUsingKeyFrames();
            pop.KeyFrames.Add(new EasingDoubleKeyFrame(0.88, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.05, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(85)), _easeOut));
            pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(150)), _easeOut));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop.Clone());
        }
    }
}
