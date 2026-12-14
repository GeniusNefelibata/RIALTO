using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Rialto
{
    internal sealed class BrowsePage : StackPanel
    {
        internal Panorama Hero;
        internal FrameworkElement Heading, Filters, Posters;
    }

    public partial class MainWindow
    {
        // A single outgoing viewport, below the navigation and never interactive.
        readonly Border _dissolve = new Border {
            Background=CinemaTheme.BgBrush, IsHitTestVisible=false,
            Visibility=Visibility.Collapsed, ClipToBounds=true
        };
        readonly List<FrameworkElement> _arrivals=new List<FrameworkElement>();
        readonly List<FrameworkElement> _launchTargets=new List<FrameworkElement>();
        bool _launchRevealPlayed;
        int _launchRevealId;
        string _shownRoute;
        int _motionId;

        void EndLaunchReveal()
        {
            ++_launchRevealId;
            if(_launchTargets.Count==0)return;
            foreach(var el in _launchTargets){
                el.BeginAnimation(OpacityProperty,null);
                el.Opacity=1;
                el.RenderTransform=Transform.Identity;
            }
            _launchTargets.Clear();
        }

        void PlayLaunchReveal()
        {
            if(_launchRevealPlayed || !Liquid.Motion)return;
            _launchRevealPlayed=true;
            EndLaunchReveal();
            int id=++_launchRevealId;
            _appLayer.Opacity=0;
            _launchTargets.Add(_appLayer);
            // Wait until first layout + 4K hero upload settles so frame 0 starts truly from 0% opacity at 60fps.
            Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(delegate{
                if(id!=_launchRevealId || _playerOpen || _appLayer.Visibility!=Visibility.Visible){
                    EndLaunchReveal();
                    return;
                }
                var softFade=new SineEase{EasingMode=EasingMode.EaseInOut};
                var lead=TimeSpan.FromMilliseconds(20);

                // 1. Unified silky emergence on _appLayer (70ms -> 850ms)
                var rootScale=new ScaleTransform(0.982,0.982);
                _appLayer.RenderTransformOrigin=new Point(0.5,0.25);
                _appLayer.RenderTransform=rootScale;
                var sx=Liquid.Between(0.982,1.0,780); sx.BeginTime=lead;
                var sy=Liquid.Between(0.982,1.0,780); sy.BeginTime=lead;
                var rf=new DoubleAnimation(0.0,1.0,Liquid.Duration(720)){BeginTime=lead,EasingFunction=softFade};
                rootScale.BeginAnimation(ScaleTransform.ScaleXProperty,sx);
                rootScale.BeginAnimation(ScaleTransform.ScaleYProperty,sy);
                _appLayer.BeginAnimation(OpacityProperty,rf);

                // 2. Top floating bar gentle drop (180ms -> 700ms)
                var barTx=new TranslateTransform(0,-8);
                _topBar.RenderTransform=barTx;
                _topBar.Opacity=0;
                _launchTargets.Add(_topBar);
                var barMove=Liquid.Between(-8,0,520);
                var barFade=new DoubleAnimation(0.0,1.0,Liquid.Duration(480)){EasingFunction=softFade};
                barMove.BeginTime=barFade.BeginTime=TimeSpan.FromMilliseconds(180);
                barTx.BeginAnimation(TranslateTransform.YProperty,barMove);
                _topBar.BeginAnimation(OpacityProperty,barFade);

                // 3. Staggered cinema planes inside the home page
                var page=_pageHost.Content as BrowsePage;
                DoubleAnimation tailAnim=sx;
                if(page!=null){
                    if(page.Hero!=null && page.Hero.Artwork!=null){
                        var art=page.Hero.Artwork;
                        var artScale=new ScaleTransform(1.036,1.036);
                        art.RenderTransformOrigin=new Point(0.5,0.5);
                        art.RenderTransform=artScale;
                        _launchTargets.Add(art);
                        var ax=new DoubleAnimation(1.036,1.0,Liquid.Duration(960)){BeginTime=lead,EasingFunction=_quintOut};
                        var ay=new DoubleAnimation(1.036,1.0,Liquid.Duration(960)){BeginTime=lead,EasingFunction=_quintOut};
                        artScale.BeginAnimation(ScaleTransform.ScaleXProperty,ax);
                        artScale.BeginAnimation(ScaleTransform.ScaleYProperty,ay);
                        tailAnim=ax;
                    }
                    FrameworkElement[] lifts=new FrameworkElement[]{
                        page.Hero!=null ? page.Hero.Caption : null,
                        page.Posters
                    };
                    foreach(var part in lifts){
                        if(part==null)continue;
                        var tx=new TranslateTransform(0,14);
                        part.RenderTransform=tx;
                        part.Opacity=0;
                        _launchTargets.Add(part);
                        var mv=Liquid.Between(14,0,580);
                        var fd=new DoubleAnimation(0.0,1.0,Liquid.Duration(540)){EasingFunction=softFade};
                        mv.BeginTime=fd.BeginTime=TimeSpan.FromMilliseconds(240);
                        tx.BeginAnimation(TranslateTransform.YProperty,mv);
                        part.BeginAnimation(OpacityProperty,fd);
                        if(tailAnim==sx) tailAnim=mv;
                    }
                }
                // Release transforms cleanly once the longest animation finishes.
                tailAnim.Completed+=delegate{if(id==_launchRevealId)EndLaunchReveal();};
            }));
        }

        static int TabIndexFor(string route)
        {
            return route=="home"?0:route=="movies"?1:route=="tv"?2:-1;
        }

        void EndDissolve()
        {
            EndLaunchReveal();
            ++_motionId;
            _dissolve.Visibility=Visibility.Collapsed;
            _dissolve.Child=null;
            _dissolve.BeginAnimation(OpacityProperty,null);

            foreach(var part in _arrivals){
                part.BeginAnimation(OpacityProperty,null);
                part.Opacity=1;
                part.RenderTransform=Transform.Identity;
            }
            _arrivals.Clear();
        }

        void RevealPart(FrameworkElement part,double x,double y,int delay,int duration,double start=.36)
        {
            if(part==null)return;
            var offset=new TranslateTransform(x,y);
            part.RenderTransform=offset;
            _arrivals.Add(part);
            // Hold the starting position during the short stagger, without delaying input.
            var move=Liquid.To(0,duration);
            move.BeginTime=TimeSpan.FromMilliseconds(delay);
            offset.BeginAnimation(x==0?TranslateTransform.YProperty:TranslateTransform.XProperty,move);
            var fade=Liquid.Between(start,1,duration);
            fade.BeginTime=move.BeginTime;
            part.Opacity=start;

            part.BeginAnimation(OpacityProperty,fade);
        }

        bool PrepareDissolve(bool animate)
        {
            var old=_pageHost.Content as BrowsePage;
            int a=TabIndexFor(_shownRoute), b=TabIndexFor(_route);
            _shownRoute=_route;
            bool enabled=animate && !_playerOpen && a>=0 && b>=0 && a!=b && Liquid.Motion &&
                old!=null && old.IsLoaded && old.ActualWidth>0 && _appLayer.ActualHeight>0;
            // On rapid reversal keep the dominant layer, never a chain of old pages.
            var carry=enabled && _dissolve.Opacity>.5 ? _dissolve.Child : null;
            double strength=carry==null?1:_dissolve.Opacity;
            EndDissolve();
            _pageHost.BeginAnimation(OpacityProperty,null);
            _pageTx.BeginAnimation(TranslateTransform.YProperty,null);
            if(!enabled)return false;
            if(carry==null){
                // The brush already includes the page margin and layout offset.
                var origin=_pageHost.TranslatePoint(new Point(),_appLayer);
                // Reuse the arranged visual. No screenshot, bitmap allocation or second image load.
                var view=new VisualBrush{
                    AutoLayoutContent=false, Visual=old, ViewboxUnits=BrushMappingMode.Absolute,
                    Viewbox=new Rect(-origin.X,-origin.Y,_appLayer.ActualWidth,_appLayer.ActualHeight),
                    Stretch=Stretch.Fill
                };
                carry=new Border{Background=view};
            }
            _dissolve.Child=carry;
            _dissolve.Opacity=strength;
            _dissolve.Visibility=Visibility.Visible;
            return true;
        }

        void StartDissolve(string previous)
        {
            var page=_pageHost.Content as BrowsePage;
            bool lateral=previous!="home" && _route!="home";
            int dx=lateral?(_route=="tv"?18:-18):0;
            const int duration=350;
            if(page!=null){
                RevealPart(page.Heading,0,0,lateral?105:20,lateral?150:205,lateral?0:.36);
                RevealPart(page.Filters,0,0,40,210);
                RevealPart(page.Posters,dx,lateral?0:10,lateral?45:75,duration-(lateral?55:85));
                if(page.Hero!=null)RevealPart(page.Hero.Caption,0,7,55,255);
            }
            if(lateral){
                var shift=new TranslateTransform();
                var brush=(VisualBrush)((Border)_dissolve.Child).Background;
                var outgoing=(BrowsePage)brush.Visual;
                if(outgoing.Heading!=null && outgoing.Heading.Opacity>0)
                    outgoing.Heading.BeginAnimation(OpacityProperty,Liquid.To(0,105));
                if(outgoing.Posters!=null){
                    var prior=outgoing.Posters.RenderTransform as TranslateTransform;
                    if(prior!=null)shift.X=prior.X;
                    outgoing.Posters.RenderTransform=shift;
                }
                shift.BeginAnimation(TranslateTransform.XProperty,Liquid.To(-dx,duration));
            }
            int id=_motionId;
            var fade=new DoubleAnimation(_dissolve.Opacity,0,TimeSpan.FromMilliseconds(duration)){
                EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseInOut}
            };
            fade.Completed+=delegate {if(id==_motionId)EndDissolve();};
            _dissolve.BeginAnimation(OpacityProperty,fade);
        }
    }
}
