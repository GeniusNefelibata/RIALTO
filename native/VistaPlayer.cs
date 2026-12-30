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
        private Border volumePanel, pausePanel;
        private TextBlock volumeLabel, pauseTitle, pauseDetail, cacheLabel;
        private DispatcherTimer volumeDelay;
        private bool showingPause;
        private double previewEnd;

        private static TextBlock PlayerLabel(double size, Brush color)
        {
            return new TextBlock { FontSize=size, Foreground=color, VerticalAlignment=VerticalAlignment.Center,
                TextTrimming=TextTrimming.CharacterEllipsis };
        }

        private static Border GlassPanel(UIElement body)
        {
            return new Border { Background=Liquid.Fade(65,"#EA293447","#CF121B28","#E2202937"),
                BorderBrush=Liquid.Rim, BorderThickness=new Thickness(1), CornerRadius=new CornerRadius(20),
                Padding=new Thickness(18,12,18,12), HorizontalAlignment=HorizontalAlignment.Left,
                VerticalAlignment=VerticalAlignment.Bottom, Child=body };
        }

        private void BuildPlayerPanels(StackPanel bar)
        {
            var row=new DockPanel();
            cacheLabel=PlayerLabel(12,Brushes.LightSteelBlue);
            DockPanel.SetDock(cacheLabel,Dock.Right);
            row.Children.Add(cacheLabel);
            row.Children.Add(_timeText);
            row.Children.Add(_remainText);
            bar.Children.Insert(0,row);

            var info=new StackPanel();
            var state=PlayerLabel(13,new SolidColorBrush(Color.FromRgb(248,211,155)));
            state.Text="Ⅱ   已暂停";
            state.FontWeight=FontWeights.Bold;
            info.Children.Add(state);
            pauseTitle=PlayerLabel(26,Brushes.White);
            pauseTitle.FontWeight=FontWeights.Bold;
            pauseTitle.Margin=new Thickness(0,5,0,6);
            info.Children.Add(pauseTitle);
            pauseDetail=PlayerLabel(13,Brushes.LightSteelBlue);
            info.Children.Add(pauseDetail);
            pausePanel=GlassPanel(info);
            pausePanel.Padding=new Thickness(24,18,24,18);
            pausePanel.IsHitTestVisible=false;
            pausePanel.Opacity=0;
            _root.Children.Insert(0,pausePanel);

            var volume=new StackPanel { Orientation=Orientation.Horizontal };
            _volSlider.Width=132;
            volume.Children.Add(_volSlider);
            volumeLabel=PlayerLabel(13,Brushes.White);
            volumeLabel.Width=42;
            volumeLabel.TextAlignment=TextAlignment.Right;
            volume.Children.Add(volumeLabel);
            volumePanel=GlassPanel(volume);
            volumePanel.Visibility=Visibility.Collapsed;
            _bottomArea.Children.Add(volumePanel);
            volumeDelay=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(450) };
            volumeDelay.Tick+=delegate {
                if (_volSlider.IsMouseCaptureWithin) return;
                volumeDelay.Stop();
                if (!volumePanel.IsMouseOver && !_muteBtn.IsMouseOver) HideVolumePanel();
            };
            _muteBtn.ToolTip=null;
            System.Windows.Automation.AutomationProperties.SetName(_muteBtn,"静音或取消静音 (M)");
            _muteBtn.MouseEnter+=delegate { ShowVolumePanel(); };
            _muteBtn.GotKeyboardFocus+=delegate { ShowVolumePanel(); };
            _muteBtn.MouseLeave+=delegate { volumeDelay.Start(); };
            _muteBtn.LostKeyboardFocus+=delegate { volumeDelay.Start(); };
            volumePanel.MouseEnter+=delegate { volumeDelay.Stop(); };
            volumePanel.MouseLeave+=delegate { volumeDelay.Start(); };
            _root.SizeChanged+=delegate { PositionPanels(); };
            _bottomBar.SizeChanged+=delegate { PositionPanels(); };
            _popupContainer.SizeChanged+=delegate { PositionPanels(); };
        }

        private double Anchor(FrameworkElement button,double width)
        {
            double x=button.TranslatePoint(new Point(button.ActualWidth/2,0),_root).X;
            return Math.Max(12,Math.Min(_root.ActualWidth-width-12,x-width/2));
        }

        private void PositionPanels()
        {
            if (_isMiniMode) return;
            double h=Math.Max(126,_bottomBar.ActualHeight+8);
            pausePanel.MaxWidth=Math.Max(100,_root.ActualWidth*.62);
            pausePanel.Margin=new Thickness(Math.Max(24,(_root.ActualWidth-1280)/2),0,0,h+52);
            if (volumePanel.Visibility==Visibility.Visible)
                volumePanel.Margin=new Thickness(Anchor(_muteBtn,228),0,0,h);
            if (_popupContainer.Visibility!=Visibility.Visible) return;
            var b=_openPopup=="audio"?_audioBtn:_openPopup=="sub"?_subBtn:_openPopup=="speed"?_speedBtn:
                _openPopup=="quality"?_qualityBtn:_settingsBtn;
            _popupContainer.MaxHeight=Math.Max(100,Math.Min(460,_root.ActualHeight-h-20));
            _popupContainer.Margin=new Thickness(Anchor(b,Math.Max(250,_popupContainer.ActualWidth)),0,0,h);
        }

        private void ShowVolumePanel()
        {
            if (_isMiniMode || _episodeDrawerOpen || !string.IsNullOrEmpty(_openPopup)) return;
            volumeDelay.Stop();
            UpdateVolumeLabel();
            _seekTooltip.Visibility=Visibility.Collapsed;
            volumePanel.Visibility=Visibility.Visible;
            PositionPanels();
            SetPausePanel(false);
        }

        private void UpdateVolumeLabel()
        {
            if (volumeLabel!=null) volumeLabel.Text=_muted?"静音":Math.Round(_volume)+"%";
        }

        private void HideVolumePanel()
        {
            volumeDelay.Stop();
            volumePanel.Visibility=Visibility.Collapsed;
        }

        private void SetPausePanel(bool visible)
        {
            if (showingPause==visible) return;
            showingPause=visible;
            pausePanel.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(visible?1:0,TimeSpan.FromMilliseconds(190)));
        }

        private void RefreshPlayerInfo(double pos,double end,bool paused,bool buffering)
        {
            previewEnd=end;
            bool show=!_isMiniMode && pendingEpisode==null && !_eofHandled && _uiVisible && paused && !buffering && !_isLoadingMedia && _lastDuration>0 &&
                _root.ActualHeight>=450 && !_episodeDrawerOpen && string.IsNullOrEmpty(_openPopup) &&
                volumePanel.Visibility!=Visibility.Visible && _statsCard.Visibility!=Visibility.Visible &&
                _errorOverlay.Visibility!=Visibility.Visible && _loadingOverlay.Visibility!=Visibility.Visible;
            SetPausePanel(show);
            if (!_uiVisible) return;
            var label=buffering?"正在缓冲…":"";
            if (cacheLabel.Text!=label) cacheLabel.Text=label;
            if (!show) return;
            pauseTitle.Text=_titleText.Text;
            var ep=string.IsNullOrWhiteSpace(_epText.Text)?"":_epText.Text+"    ·    ";
            pauseDetail.Text=ep+Math.Min(100,Math.Max(0,(int)(100*pos/_lastDuration)))+"%    ·    剩余 "+
                FmtTime(Math.Max(0,_lastDuration-pos)/Math.Max(.1,_speed))+"    ·    "+_speed+"×";
        }

        private void PreviewTime(double x,double w)
        {
            if (!(w>0 && _lastDuration>0)) { _seekTooltip.Visibility=Visibility.Collapsed; return; }
            x=Math.Max(0,Math.Min(x,w));
            _previewMarker.X=Math.Max(0,Math.Min(w-2,x-1));
            double t=x/w*_lastDuration;
            string delta=(t>=_lastTimePos?"+":"−")+FmtTime(Math.Abs(t-_lastTimePos));
            _seekTooltipText.Text=FmtTime(t)+"    "+delta+(t>=_lastTimePos && t<previewEnd?"    已缓冲":"");
            _seekTooltip.Visibility=Visibility.Visible;
            _seekTooltipText.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            double width=_seekTooltipText.DesiredSize.Width+20;
            var origin=_seekHitArea.TranslatePoint(new Point(),_bottomBar);
            var shift=(System.Windows.Media.TranslateTransform)_seekTooltip.RenderTransform;
            shift.X=origin.X+Math.Max(0,Math.Min(w-width,x-width/2));
            shift.Y=origin.Y-58;
        }
    }
}

