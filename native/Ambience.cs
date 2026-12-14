using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Runtime.CompilerServices;

namespace Rialto {
 internal static class Ambience {
    sealed class Swatch { internal Color Value; }
    static readonly ConditionalWeakTable<BitmapSource,Swatch> colors=new ConditionalWeakTable<BitmapSource,Swatch>();
    // Only decoded artwork is sampled. The hover path reads 16 x 16 pixels.
    static Swatch Read(BitmapSource source){
        var fallback=new Swatch{Value=Color.FromRgb(141,166,199)};
        try{
            BitmapSource b=source;
            if(b.PixelWidth>120||b.PixelHeight>180)
                b=new TransformedBitmap(b,new ScaleTransform(16.0/b.PixelWidth,16.0/b.PixelHeight));
            if(b.Format!=PixelFormats.Pbgra32&&b.Format!=PixelFormats.Bgra32)
                b=new FormatConvertedBitmap(b,PixelFormats.Bgra32,null,0);
            var pixels=new byte[b.PixelWidth*b.PixelHeight*4];b.CopyPixels(pixels,4*b.PixelWidth,0);
            double[] weights=new double[12],rr=new double[12],gg=new double[12],bb=new double[12];
            int best=0;
            for(int i=0;i<pixels.Length;i+=4){
                int r=pixels[i+2],g=pixels[i+1],blue=pixels[i];
                int hi=Math.Max(r,Math.Max(g,blue)),lo=Math.Min(r,Math.Min(g,blue)),chroma=hi-lo;
                if(hi<34||chroma<12||pixels[i+3]<180)continue;
                double hue=hi==r?(g-blue)/(double)chroma:hi==g?2+(blue-r)/(double)chroma:4+(r-g)/(double)chroma;
                int slot=(int)(hue*2+12.5)%12;
                double w=chroma*Math.Min(hi,180);
                weights[slot]+=w;rr[slot]+=w*r;gg[slot]+=w*g;bb[slot]+=w*blue;
                if(weights[slot]>weights[best])best=slot;
            }
            double peak=Math.Max(rr[best],Math.Max(gg[best],bb[best]));
            if(peak==0)return fallback;
            return new Swatch{Value=Color.FromRgb((byte)(22+224*rr[best]/peak),(byte)(22+224*gg[best]/peak),(byte)(22+224*bb[best]/peak))};
        }catch{return fallback;}
    }
    internal static Color Tone(BitmapSource source){
        return source==null||!Liquid.Effects?Color.FromRgb(141,166,199):colors.GetValue(source,Read).Value;
    }
    internal static Brush Wash(BitmapSource source){
        if(!Liquid.Effects||source==null)return Brushes.Transparent;
        var c=Tone(source);
        var glow=new RadialGradientBrush{Center=new Point(.14,.52),GradientOrigin=new Point(.14,.52),RadiusX=.46,RadiusY=.49};
        glow.GradientStops.Add(new GradientStop(Liquid.Tint(60,c),0));
        glow.GradientStops.Add(new GradientStop(Liquid.Tint(30,c),.54));
        glow.GradientStops.Add(new GradientStop(Liquid.Tint(0,c),1));
        glow.Freeze();return glow;
    }
 }
 public partial class MainWindow {
    double _navTarget=double.NaN;
    readonly RotateTransform _spin=new RotateTransform();
    bool _syncMoving;
    void SyncMotion(bool active){
        active=active&&Liquid.Motion;
        if(active==_syncMoving)return;
        _syncMoving=active;
        _spin.BeginAnimation(RotateTransform.AngleProperty,active?new DoubleAnimation(0,360,TimeSpan.FromMilliseconds(1080)){RepeatBehavior=RepeatBehavior.Forever}:null);
    }
    void SlideTo(double x){
        // A refresh should not interrupt a slide already headed to this tab.
        if (double.IsNaN(x)){
            _navTarget=x;
            _navTx.BeginAnimation(TranslateTransform.XProperty,null);
            return;
        }
        if (_navTarget==x) return;
        var from=_navTx.X;
        double distance=Math.Abs(x-from);
        bool animate=Liquid.Motion && !double.IsNaN(_navTarget) && distance>0.5;
        _navTarget=x;
        if(!animate){
            _navTx.BeginAnimation(TranslateTransform.XProperty,null);
            _navTx.X=x;
            return;
        }
        var slide=Liquid.Between(from,x,190+Math.Min(2,distance/NavTabWidth)*40);
        slide.EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseInOut};
        _navTx.BeginAnimation(TranslateTransform.XProperty,slide);
    }
    void SearchMotion(Border box,Grid container){
        Action constrain=delegate{box.MaxWidth=Math.Max(154,Math.Min(242,(container.ActualWidth-_navGlass.ActualWidth)/2-168));};
        Action<bool> expand=delegate(bool focus){
            box.BorderBrush=focus?CinemaTheme.AccentBorderBrush:Liquid.Rim;
            box.Background=focus?Liquid.Panel:FloatingPillBrush;
            constrain();
            box.BeginAnimation(FrameworkElement.WidthProperty,Liquid.To(focus?242:154,245));
        };
        _searchBox.GotFocus+=delegate{expand(true);};
        _searchBox.LostFocus+=delegate{expand(false);};
        container.SizeChanged+=delegate{constrain();};
    }
 }
}
