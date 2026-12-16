using System;
using System.Windows;
using System.Windows.Media;

namespace Greenshot.Styles
{
    // The capture overlay works in screen pixels, while the pin is laid out in DIPs.
    // Use the same dimensions outside the selection and inside the pin.
    internal sealed class ViewfinderCorner : FrameworkElement
    {
        private static readonly SolidColorBrush Accent = new(Color.FromRgb(255, 80, 49));

        static ViewfinderCorner() => Accent.Freeze();

        internal static (int Arm, int Stroke) MeasurePixels(double width, double height, double scale)
        {
            int side = (int)Math.Round(Math.Min(width, height));
            if (side < 2) return (0, 0);
            int arm = (int)Math.Round(Math.Min(12 * scale, side * 0.5));
            int stroke = Math.Min(Math.Max(2, (int)Math.Round(2 * scale)), Math.Max(1, side / 3));
            return (arm, stroke);
        }

        private static void DrawTopLeft(DrawingContext dc, double x, double y, double arm, double stroke)
        {
            dc.DrawRectangle(Accent, null, new Rect(x, y, arm + stroke, stroke));
            dc.DrawRectangle(Accent, null, new Rect(x, y + stroke, stroke, arm));
        }

        internal static void DrawSelection(DrawingContext dc, Rect bounds, double scale)
        {
            var (arm, stroke) = MeasurePixels(bounds.Width, bounds.Height, scale);
            DrawTopLeft(dc, bounds.Left - stroke, bounds.Top - stroke, arm, stroke);
            dc.DrawRectangle(Accent, null, new Rect(bounds.Right - arm, bounds.Bottom, arm + stroke, stroke));
            dc.DrawRectangle(Accent, null, new Rect(bounds.Right, bounds.Bottom - arm, stroke, arm));
        }

        protected override void OnRender(DrawingContext dc)
        {
            double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            var (arm, stroke) = MeasurePixels(RenderSize.Width * scale, RenderSize.Height * scale, scale);
            DrawTopLeft(dc, 0, 0, arm / scale, stroke / scale);
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi) => InvalidateVisual();
    }
}
