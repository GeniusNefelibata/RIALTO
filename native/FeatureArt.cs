using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;

namespace Rialto
{
    // Separate the artwork rectangle from the window. Keep the still's own
    // aspect ratio and dissolve its leading edge into the surrounding palette.
    internal sealed class FeatureArt : Grid
    {
        readonly Border picture=new Border{HorizontalAlignment=HorizontalAlignment.Right};
        readonly BitmapSource source;
        readonly double focal;
        internal readonly BitmapSource Frost;
        static GradientStop Stop(byte a,double t){return new GradientStop(Liquid.Tint(a,CinemaTheme.BgColor),t);}
        internal FeatureArt(BitmapSource src,string pick)
        {
            source=src;
            focal=StudioArt.Focus(src,pick);
            Frost=Liquid.Frost(src);
            ClipToBounds=true; IsHitTestVisible=false;
            Background=Liquid.Base;
            if(Frost!=null)Children.Add(new Border{Background=new ImageBrush(Frost){Stretch=Stretch.UniformToFill},Opacity=.44});
            RenderOptions.SetBitmapScalingMode(picture,BitmapScalingMode.HighQuality);
            Children.Add(picture);
            Children.Add(new Border{Background=new LinearGradientBrush(new GradientStopCollection{
                Stop(193,0),Stop(157,.21),Stop(78,.37),Stop(0,.57),Stop(0,.88),Stop(27,1)},0)});
            Children.Add(new Border{Background=new LinearGradientBrush(new GradientStopCollection{
                Stop(163,0),Stop(40,.16),Stop(0,.29),Stop(0,.53),Stop(71,.72),Stop(183,.87),Stop(242,.96),Stop(255,1)},90)});
            Children.Add(new Border{Background=Ambience.Wash(Frost)});
            SizeChanged+=delegate{Frame();};
        }
        void Frame()
        {
            double h=ActualHeight,w=ActualWidth;
            if(h<5 || w<5 || source==null)return;
            // The image is always 16:9. Only its ambient colour extends beyond
            // this viewport, even when the window is ultrawide.
            const double aspect=16.0/9;
            double width=h*aspect;
            double left=Math.Min(w-width,Math.Max(.20*w,.689*w-width/2));
            bool fadeRight=left+width<w-1;
            picture.HorizontalAlignment=HorizontalAlignment.Left;
            picture.Margin=new Thickness(Math.Max(0,left),0,0,0);
            picture.OpacityMask=new LinearGradientBrush(new GradientStopCollection{
                Stop(0,0),Stop(12,.06),Stop(120,.18),Stop(220,.29),Stop(255,.405),
                Stop(255,.80),Stop(fadeRight?(byte)0:(byte)255,1)},0);
            picture.Width=width;
            picture.Background=StudioArt.Crop(source,aspect,focal);
        }
    }
}
