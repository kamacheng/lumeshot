using System.Windows.Media;

namespace Greenshot.Base.Wpf
{
    /// <summary>Shared, immutable brushes for hand-drawn overlays and menu resources.</summary>
    internal static class PorcelainPalette
    {
        internal static readonly SolidColorBrush Surface = Create(0x1A, 0x1B, 0x1D);
        internal static readonly SolidColorBrush Ink = Create(0xF7, 0xF6, 0xF1);
        internal static readonly SolidColorBrush MutedInk = Create(0xAF, 0xAF, 0xAC);
        internal static readonly SolidColorBrush Accent = Create(0xFF, 0x79, 0x5F);
        internal static readonly SolidColorBrush Wash = Create(0x43, 0x2B, 0x28);
        internal static readonly SolidColorBrush Border = Create(0x30, 0x31, 0x33);
        internal static readonly SolidColorBrush Divider = Create(0x45, 0x46, 0x48);

        private static SolidColorBrush Create(byte red, byte green, byte blue, byte alpha = 255)
        {
            var brush = new SolidColorBrush(Color.FromArgb(alpha, red, green, blue));
            brush.Freeze();
            return brush;
        }
    }
}
