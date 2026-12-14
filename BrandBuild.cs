using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Rialto;

class BrandBuild
{
    static Color Hex(string s)
    {
        return (Color)ColorConverter.ConvertFromString(s);
    }

    static RenderTargetBitmap RenderMasterIcon(int masterSize)
    {
        double k = masterSize / 100.0;
        var root = new DrawingVisual();

        // 1. Clipped Apple Space-Black satin obsidian squircle tile
        var bgVisual = new DrawingVisual();
        using (var dc = bgVisual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(k, k));
            var clipGeo = new RectangleGeometry(new Rect(2, 2, 96, 96), 22.5, 22.5);
            dc.PushClip(clipGeo);

            var tileGrad = new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1) };
            tileGrad.GradientStops.Add(new GradientStop(Hex("#313540"), 0.00));
            tileGrad.GradientStops.Add(new GradientStop(Hex("#222630"), 0.18));
            tileGrad.GradientStops.Add(new GradientStop(Hex("#12141B"), 0.72));
            tileGrad.GradientStops.Add(new GradientStop(Hex("#0B0D12"), 1.00));
            dc.DrawRoundedRectangle(tileGrad, null, new Rect(2, 2, 96, 96), 22.5, 22.5);

            var warmPool = new RadialGradientBrush
            {
                Center = new Point(0.5, 0.88),
                GradientOrigin = new Point(0.5, 0.88),
                RadiusX = 0.60,
                RadiusY = 0.60
            };
            warmPool.GradientStops.Add(new GradientStop(Color.FromArgb(66, 244, 201, 134), 0.00));
            warmPool.GradientStops.Add(new GradientStop(Color.FromArgb(10, 244, 201, 134), 0.65));
            warmPool.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1.00));
            dc.DrawRoundedRectangle(warmPool, null, new Rect(2, 2, 96, 96), 22.5, 22.5);

            dc.Pop();
            dc.Pop();
        }
        root.Children.Add(bgVisual);

        // 2. Foreground Apple Liquid Glass layered cinema screen with real studio drop shadow
        var fgVisual = new DrawingVisual();
        fgVisual.Effect = new DropShadowEffect
        {
            Color = Colors.Black,
            Direction = 270,
            ShadowDepth = 4.2 * k,
            BlurRadius = 9.0 * k,
            Opacity = 0.68
        };
        using (var dc = fgVisual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(k, k));
            var clipGeo = new RectangleGeometry(new Rect(2, 2, 96, 96), 22.5, 22.5);
            dc.PushClip(clipGeo);

            // Back layer: warm champagne glass cinema frame rotated -7 deg around (50, 44)
            dc.PushTransform(new RotateTransform(-7.0, 50.0, 44.0));
            var goldGrad = new LinearGradientBrush { StartPoint = new Point(0.15, 0), EndPoint = new Point(0.85, 1) };
            goldGrad.GradientStops.Add(new GradientStop(Color.FromArgb(236, 255, 242, 214), 0.00));
            goldGrad.GradientStops.Add(new GradientStop(Color.FromArgb(236, 242, 201, 135), 0.48));
            goldGrad.GradientStops.Add(new GradientStop(Color.FromArgb(236, 190, 139, 67), 1.00));
            dc.DrawRoundedRectangle(goldGrad, null, new Rect(20, 22, 60, 44), 12, 12);
            dc.Pop();

            // Front layer: frosted translucent platinum liquid-glass widescreen card
            var frostGrad = new LinearGradientBrush { StartPoint = new Point(0.15, 0), EndPoint = new Point(0.85, 1) };
            frostGrad.GradientStops.Add(new GradientStop(Color.FromArgb(245, 255, 255, 255), 0.00));
            frostGrad.GradientStops.Add(new GradientStop(Color.FromArgb(212, 229, 236, 245), 0.55));
            frostGrad.GradientStops.Add(new GradientStop(Color.FromArgb(186, 191, 203, 224), 1.00));
            var frostBorder = new Pen(new SolidColorBrush(Color.FromArgb(210, 255, 255, 255)), 1.3);
            dc.DrawRoundedRectangle(frostGrad, frostBorder, new Rect(17, 30, 66, 46), 13, 13);

            // Top liquid-glass overhead specular highlight band
            var specGeo = Geometry.Parse("M 28,31 H 72 A 11,11 0 0 1 82,41 V 45 Q 50,52 18,45 V 41 A 11,11 0 0 1 28,31 Z");
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(88, 255, 255, 255)), null, specGeo);

            // Tactile dark-obsidian play prism cut into the frosted glass
            var playGeo = Geometry.Parse("M 44,44.8 C 44,43.2 45.7,42.2 47.1,43.0 L 60.4,50.8 C 61.8,51.6 61.8,53.6 60.4,54.4 L 47.1,62.2 C 45.7,63.0 44,62.0 44,60.4 Z");
            var playFill = new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1) };
            playFill.GradientStops.Add(new GradientStop(Hex("#1B2230"), 0.0));
            playFill.GradientStops.Add(new GradientStop(Hex("#0F131D"), 1.0));
            dc.DrawGeometry(playFill, null, playGeo);

            dc.Pop();
            dc.Pop();
        }
        root.Children.Add(fgVisual);

        // 3. Outer Apple overhead specular squircle rim
        var rimVisual = new DrawingVisual();
        using (var dc = rimVisual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(k, k));
            var rimGrad = new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1) };
            rimGrad.GradientStops.Add(new GradientStop(Color.FromArgb(108, 255, 255, 255), 0.00));
            rimGrad.GradientStops.Add(new GradientStop(Color.FromArgb(26, 255, 255, 255), 0.28));
            rimGrad.GradientStops.Add(new GradientStop(Color.FromArgb(10, 255, 255, 255), 0.75));
            rimGrad.GradientStops.Add(new GradientStop(Color.FromArgb(56, 245, 211, 156), 1.00));
            dc.DrawRoundedRectangle(null, new Pen(rimGrad, 1.4), new Rect(2.5, 2.5, 95, 95), 22, 22);
            dc.Pop();
        }
        root.Children.Add(rimVisual);

        var bmp = new RenderTargetBitmap(masterSize, masterSize, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        bmp.Freeze();
        return bmp;
    }

    static byte[] EncodeSized(RenderTargetBitmap master, int n)
    {
        BitmapSource src = master;
        if (n != master.PixelWidth)
        {
            var dv = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.Fant);
            using (var dc = dv.RenderOpen())
            {
                dc.DrawImage(master, new Rect(0, 0, n, n));
            }
            var resized = new RenderTargetBitmap(n, n, 96, 96, PixelFormats.Pbgra32);
            resized.Render(dv);
            src = resized;
        }
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(src));
        using (var buf = new MemoryStream())
        {
            enc.Save(buf);
            return buf.ToArray();
        }
    }

    [STAThread]
    static void Main()
    {
        var master = RenderMasterIcon(512);
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 };
        using (var file = new BinaryWriter(File.Create("icon.ico")))
        {
            file.Write((short)0);
            file.Write((short)1);
            file.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            foreach (int n in sizes)
            {
                byte[] bytes = EncodeSized(master, n);
                if (n == 256) File.WriteAllBytes("icon.png", bytes);
                if (n == 24) File.WriteAllBytes("icon24.png", bytes);
                file.Write((byte)(n == 256 ? 0 : n));
                file.Write((byte)(n == 256 ? 0 : n));
                file.Write((short)0);
                file.Write((short)1);
                file.Write((short)32);
                file.Write(bytes.Length);
                file.Write(offset);
                long pos = file.BaseStream.Position;
                file.BaseStream.Position = offset;
                file.Write(bytes);
                offset += bytes.Length;
                file.BaseStream.Position = pos;
            }
        }
    }
}
