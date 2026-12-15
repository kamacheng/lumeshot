using System.Windows.Media;

namespace Greenshot.Base.Wpf
{
    /// <summary>Shared, immutable brushes for hand-drawn overlays and menu resources.</summary>
    internal static class PorcelainPalette
    {
        internal static readonly SolidColorBrush Surface = Create(0xFC, 0xFB, 0xF7);
        internal static readonly SolidColorBrush Ink = Create(0x12, 0x13, 0x15);
        internal static readonly SolidColorBrush MutedInk = Create(0x64, 0x63, 0x5D);
        internal static readonly SolidColorBrush Accent = Create(0xBC, 0x2A, 0x12);
        internal static readonly SolidColorBrush Wash = Create(0xFC, 0xE8, 0xE2);
        internal static readonly SolidColorBrush Border = Create(0x12, 0x13, 0x15, 0x30);
        internal static readonly SolidColorBrush Divider = Create(0x12, 0x13, 0x15, 0x1C);

        private static SolidColorBrush Create(byte red, byte green, byte blue, byte alpha = 255)
        {
            var brush = new SolidColorBrush(Color.FromArgb(alpha, red, green, blue));
            brush.Freeze();
            return brush;
        }
    }
}
