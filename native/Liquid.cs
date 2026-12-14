using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Rialto
{
    internal static class Liquid
    {
        public static bool Effects { get { return !SystemParameters.HighContrast && RenderCapability.Tier >= 0x10000; } }
        public static bool Motion { get { return SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast; } }
        public static Color Tint(byte alpha, Color c) { return Color.FromArgb(alpha,c.R,c.G,c.B); }
        static Color Hex(string code) { return (Color)ColorConverter.ConvertFromString(code); }
        public static Brush Fade(double angle, params string[] colors)
        {
            var g = new LinearGradientBrush { StartPoint = new Point(0,0), EndPoint = new Point(angle==90?0:1,angle==0?0:1) };
            for(int k=0;k<colors.Length;k++) g.GradientStops.Add(new GradientStop(Hex(colors[k]),k/(double)(colors.Length-1)));
            g.Freeze(); return g;
        }
        public static readonly Brush Rim=Fade(45,"#80FFFFFF","#29E3F2FF","#18CDDCFF","#54FFFFFF");
        public static readonly Brush Glass=Fade(45,"#A047515D","#9C293342","#9C1B2330","#AD35404E");
        public static readonly Brush Light=Fade(45,"#72FFFFFF","#39CADEEF","#2C9EB1D0","#4BCDF1FF");
        public static readonly Brush Panel=Fade(45,"#F2273141","#F118202D","#F3121720","#F5222B37");
        public static readonly Brush Veil=Fade(45,"#583D4A5D","#3A283444","#27374252");
        public static readonly Brush Gold=Fade(45,"#FFF6E8","#F1D6A4","#D6A974");
        public static readonly Brush Top=Fade(90,"#A0060A10","#54060A10","#00060A10");
        public static readonly Brush Base=Fade(45,"#FF16212E","#FF0E141F","#FF090D14");
        public const int EnterMs=180, ExitMs=140;
        public static TimeSpan Duration(double ms) { return TimeSpan.FromMilliseconds(Motion?ms:0); }
        public static DoubleAnimation To(double end,double ms)
        {
            return new DoubleAnimation(end,Duration(ms)){ EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut} };
        }
        public static DoubleAnimation Between(double a,double b,double ms)
        {
            var anim=To(b,ms); anim.From=a; return anim;
        }
        public static void ScrollStyle(FrameworkElement host)
        {
            if(SystemParameters.HighContrast)return;
            const string xaml=@"<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollBar'>
                <Style.Triggers><Trigger Property='Orientation' Value='Vertical'>
                <Setter Property='Width' Value='10'/><Setter Property='MinWidth' Value='0'/>
                <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'>
                <Grid Background='Transparent' Margin='0,5'>
                <Grid.Resources><Style TargetType='RepeatButton'>
                <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RepeatButton'>
                <Border Background='Transparent'/></ControlTemplate></Setter.Value></Setter></Style></Grid.Resources>
                <Track x:Name='PART_Track' IsDirectionReversed='True' Orientation='Vertical'>
                <Track.DecreaseRepeatButton><RepeatButton Command='ScrollBar.PageUpCommand'/></Track.DecreaseRepeatButton>
                <Track.Thumb><Thumb MinHeight='28'><Thumb.Template><ControlTemplate TargetType='Thumb'>
                <Border x:Name='bar' Width='4' Background='#40C2D1E7' CornerRadius='3'/>
                <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bar' Property='Background' Value='#AAD9E3F1'/>
                <Setter TargetName='bar' Property='Width' Value='8'/></Trigger></ControlTemplate.Triggers>
                </ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
                <Track.IncreaseRepeatButton><RepeatButton Command='ScrollBar.PageDownCommand'/></Track.IncreaseRepeatButton>
                </Track></Grid></ControlTemplate></Setter.Value></Setter></Trigger></Style.Triggers></Style>";
            host.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)]=System.Windows.Markup.XamlReader.Parse(xaml);
            var page=host as ScrollViewer;
            if(page!=null){
                const string overlay=@"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                 xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollViewer'>
                 <Grid Background='Transparent'>
                  <ScrollContentPresenter x:Name='PART_ScrollContentPresenter' Content='{TemplateBinding Content}'
                      ContentTemplate='{TemplateBinding ContentTemplate}' CanContentScroll='{TemplateBinding CanContentScroll}'/>
                  <ScrollBar x:Name='PART_VerticalScrollBar' Width='10' Orientation='Vertical' HorizontalAlignment='Right'
                      Maximum='{TemplateBinding ScrollableHeight}' ViewportSize='{TemplateBinding ViewportHeight}'
                      Value='{Binding VerticalOffset, Mode=OneWay, RelativeSource={RelativeSource TemplatedParent}}'
                      Visibility='{TemplateBinding ComputedVerticalScrollBarVisibility}'/>
                 </Grid></ControlTemplate>";
                page.Template=(ControlTemplate)System.Windows.Markup.XamlReader.Parse(overlay);
            }
        }
        public static void Press(Button b)
        {
            var s=new ScaleTransform(); b.RenderTransformOrigin=new Point(.5,.5);b.RenderTransform=s;
            bool pressed=false;
            Action<double> settle=delegate(double scale){
                if(pressed==(scale!=1))return;
                pressed=scale!=1;
                s.BeginAnimation(ScaleTransform.ScaleXProperty,To(scale,scale==1?EnterMs:90));
                s.BeginAnimation(ScaleTransform.ScaleYProperty,To(scale,scale==1?210:95));
            };
            b.PreviewMouseLeftButtonDown+=delegate{settle(.955);};
            b.PreviewMouseLeftButtonUp+=delegate{settle(1);};
            b.LostMouseCapture+=delegate{settle(1);};
            b.MouseLeave+=delegate{settle(1);};
        }
        public static Border Capsule(UIElement inner,double radius=28)
        {
            return new Border {CornerRadius=new CornerRadius(radius),Background=Glass,BorderBrush=Rim,BorderThickness=new Thickness(1),Child=inner};
        }
        // A reverse wheel event starts from the visible position, not the old destination.
        internal static double WheelTarget(double current, double target, double delta, double limit)
        {
            if ((target-current)*delta < 0) target=current;
            return Math.Max(0, Math.Min(limit,target+delta));
        }

        internal static double ScrollFrame(double remaining, ref long previous)
        {
            double step = remaining * Step(ref previous);
            // Do not spin forever if layout rounding swallows a fractional step.
            return Math.Abs(step)<1 ? Math.Sign(remaining)*Math.Min(1, Math.Abs(remaining)) : step;
        }

        public static double Step(ref long previous)
        {
            long now=System.Diagnostics.Stopwatch.GetTimestamp();
            double dt=previous==0?1.0/60:(now-previous)/(double)System.Diagnostics.Stopwatch.Frequency;
            previous=now;
            return Motion ? 1-Math.Exp(-Math.Min(.09,dt)*15) : 1;
        }
        // Low-resolution preview of the actual still, softened once. No per-frame screen capture.
        public static BitmapSource Frost(ImageSource source)
        {
            if(!Effects || source==null || source.Width<=0)return null;
            try
            {
                int w=100,h=Math.Max(22,Math.Min(180,(int)Math.Round(w*source.Height/source.Width)));
                var visual=new DrawingVisual();
                using(var dc=visual.RenderOpen())dc.DrawImage(source,new Rect(0,0,w,h));
                var bmp=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
                bmp.Render(visual);
                var px=new byte[w*h*4];var other=new byte[px.Length];bmp.CopyPixels(px,w*4,0);
                for(int pass=0;pass<4;pass++){
                    for(int y=0;y<h;y++)for(int x=0;x<w;x++)for(int k=0;k<4;k++){
                        int sum=0;
                        for(int d=-2;d<=2;d++){
                            int ix=(pass%2==0)?Math.Max(0,Math.Min(w-1,x+d)):x;
                            int iy=(pass%2==0)?y:Math.Max(0,Math.Min(h-1,y+d));
                            sum+=px[(iy*w+ix)*4+k];
                        }
                        other[(y*w+x)*4+k]=(byte)(sum/5);
                    }
                    var swap=px;px=other;other=swap;
                }
                var output=BitmapSource.Create(w,h,96,96,PixelFormats.Pbgra32,null,px,w*4);output.Freeze();return output;
            }catch{return null;}
        }
        public static Brush Material(BitmapSource frost,Rect region,byte shade)
        {
            if(frost==null || !Effects) return Panel;
            var group=new DrawingGroup();
            using(var dc=group.Open()){
                var r=new Rect(0,0,1,1);
                var under=new ImageBrush(frost){ViewboxUnits=BrushMappingMode.RelativeToBoundingBox,Viewbox=region,Stretch=Stretch.Fill};
                dc.DrawRectangle(under,null,r);
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(shade,8,15,26)),null,r);
                dc.DrawRectangle(Fade(45,"#31FFFFFF","#10DAEFFF","#05DFFFFF","#19FFFFFF"),null,r);
            }
            var brush=new DrawingBrush(group);brush.Freeze();return brush;
        }
        public static void Shine(Border border)
        {
            Brush normal=border.BorderBrush;
            var light=new RadialGradientBrush(Color.FromArgb(225,255,250,230),Color.FromArgb(45,224,235,255)){RadiusX=.47,RadiusY=2.2};
            border.MouseEnter+=delegate{if(Effects)border.BorderBrush=light;};
            border.MouseMove+=delegate(object o,MouseEventArgs e){
                if(!Effects)return;
                Point pt=e.GetPosition(border);
                light.Center=light.GradientOrigin=new Point(pt.X/Math.Max(1,border.ActualWidth),pt.Y/Math.Max(1,border.ActualHeight));
            };
            border.MouseLeave+=delegate{border.BorderBrush=normal;};
        }
        public static TextBlock Text(string value,double size,Brush ink,FontWeight weight)
        {
            return new TextBlock{Text=value,FontSize=size,Foreground=ink,FontWeight=weight,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis};
        }
        public static void Arrive(FrameworkElement e,int delay,double lift=12)
        {
            if(!Motion)return;
            var move=new TranslateTransform();
            e.RenderTransform=move;
            var a=Between(lift,0,230);var fade=Between(0,1,EnterMs);
            a.BeginTime=fade.BeginTime=TimeSpan.FromMilliseconds(delay);
            e.Opacity=0;
            fade.Completed+=delegate{e.Opacity=1;};
            move.BeginAnimation(TranslateTransform.YProperty,a);e.BeginAnimation(UIElement.OpacityProperty,fade);
        }
    }
}
