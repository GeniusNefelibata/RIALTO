using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

[assembly: System.Reflection.AssemblyTitle("RIALTO")]
[assembly: System.Reflection.AssemblyProduct("RIALTO")]
[assembly: System.Reflection.AssemblyDescription("RIALTO · 私人影院")]
[assembly: System.Reflection.AssemblyCompany("Nefelibata")]
[assembly: System.Reflection.AssemblyCopyright("Copyright © 2026 Nefelibata")]
[assembly: System.Reflection.AssemblyVersion("1.2.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.2.0.0")]

namespace Rialto
{
    internal static class RialtoBrand
    {
        private static readonly FontFamily TitleFont = new FontFamily("Felix Titling, Perpetua Titling MT, Palatino Linotype, Georgia");

        internal static Color Hex(string hex)
        {
            return (Color)ColorConverter.ConvertFromString(hex);
        }

        internal static LinearGradientBrush WordmarkBrush()
        {
            var b = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1)
            };
            b.GradientStops.Add(new GradientStop(Hex("#FFFFFF"), 0.0));
            b.GradientStops.Add(new GradientStop(Hex("#EFF3F8"), 0.58));
            b.GradientStops.Add(new GradientStop(Hex("#F4D39D"), 1.0));
            b.Freeze();
            return b;
        }

        /// <summary>
        /// Builds the wide-tracked Felix Titling pure wordmark geometry ("RIALTO") normalized to the requested cap height.
        /// </summary>
        internal static Geometry BuildWordmarkGeometry(double capHeight)
        {
            var typeface = new Typeface(TitleFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            const string letters = "RIALTO";
            double emSize = 100.0;
            double tracking = 36.0; // editorial 0.36em tracking
            var group = new GeometryGroup();
            double cursorX = 0;

            for (int i = 0; i < letters.Length; i++)
            {
                string ch = letters[i].ToString();
                var ft = new FormattedText(
                    ch,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    typeface,
                    emSize,
                    Brushes.White,
                    1.0);
                var g = ft.BuildGeometry(new Point(cursorX, 0));
                if (g != null && !g.IsEmpty())
                {
                    group.Children.Add(g);
                }
                cursorX += ft.WidthIncludingTrailingWhitespace + (i < letters.Length - 1 ? tracking : 0);
            }

            Rect bounds = group.Bounds;
            if (bounds.IsEmpty || bounds.Height <= 0)
            {
                return Geometry.Empty;
            }

            double scale = capHeight / bounds.Height;
            var xf = new TransformGroup();
            xf.Children.Add(new TranslateTransform(-bounds.X, -bounds.Y));
            xf.Children.Add(new ScaleTransform(scale, scale));
            group.Transform = xf;
            group.Freeze();
            return group;
        }

        private static DrawingImage _wordmarkImg;

        /// <summary>
        /// Pure editorial Felix Titling wordmark (no icon beside it) for main navigation bar and login view.
        /// </summary>
        internal static Image Logo(double height)
        {
            if (_wordmarkImg == null)
            {
                var geo = BuildWordmarkGeometry(36.0);
                var dg = new DrawingGroup();
                using (var dc = dg.Open())
                {
                    dc.DrawGeometry(WordmarkBrush(), null, geo);
                }
                dg.Freeze();
                _wordmarkImg = new DrawingImage(dg);
                _wordmarkImg.Freeze();
            }
            var img = new Image
            {
                Source = _wordmarkImg,
                Height = height,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            System.Windows.Automation.AutomationProperties.SetName(img, "RIALTO");
            return img;
        }
    }
}
