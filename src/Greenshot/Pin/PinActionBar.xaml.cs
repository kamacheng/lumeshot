using System;
using System.Windows;
using System.Windows.Controls;

namespace Greenshot.Pin
{
    public partial class PinActionBar : UserControl
    {
        public PinActionBar() => InitializeComponent();

        // Use the working area of the pin's monitor in local DIPs. A full-screen pin
        // gets a floating strip at its lower edge without changing its image viewport.
        internal Rect Place(Rect pin, Size monitor)
        {
            const double edge = 10, gap = 8;
            double scale = Math.Min(1, Math.Min(Math.Max(1, monitor.Width - 2 * edge) / 242,
                Math.Max(1, monitor.Height - 2 * edge) / 40));
            Width = Math.Round(242 * scale);
            Height = Math.Round(40 * scale);
            double x = pin.Left + (pin.Width - Width) / 2;
            double y = pin.Bottom + gap;
            if (y + Height > monitor.Height - edge && pin.Top - gap - Height >= edge)
                y = pin.Top - gap - Height;
            return new Rect(Math.Max(edge, Math.Min(Math.Round(x), monitor.Width - edge - Width)),
                Math.Max(edge, Math.Min(Math.Round(y), monitor.Height - edge - Height)), Width, Height);
        }
    }
}
