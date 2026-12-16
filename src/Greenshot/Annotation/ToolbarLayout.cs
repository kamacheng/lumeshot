using System;
using System.Windows;

namespace Greenshot.Annotation
{
    /// <summary>One command strip and an optional property row, in monitor-local DIPs.</summary>
    internal readonly struct ToolbarLayout
    {
        internal const double BarWidth = 532;
        internal const double CompactWidth = 468;
        internal const double OptionHeight = 40;
        private const double Edge = 10;
        private const double Gap = 12;
        private const double Spacing = 8;

        internal readonly Rect Bar;
        internal readonly Rect Options;
        internal readonly bool Compact;
        private readonly Rect _reservedOptions;

        private ToolbarLayout(Rect bar, Rect options, bool compact, Rect reserved)
        {
            Bar = bar;
            Options = options;
            Compact = compact;
            _reservedOptions = reserved;
        }

        private static double Fit(double position, double extent, double length) =>
            Math.Max(Edge, Math.Min(Math.Round(position), Math.Floor(extent - Edge - length)));

        internal static ToolbarLayout Place(Rect selection, Size monitor, AnnotationToolKind kind)
        {
            // Neither the active tool nor the open/closed state changes the anchor or the badge.
            double available = Math.Max(1, Math.Floor(monitor.Width - Edge * 2));
            bool compact = available < BarWidth;
            double width = Math.Min(available, compact ? CompactWidth : BarWidth);
            double height = compact ? 39 : 42;
            double bottom = monitor.Height - Edge;
            double below = bottom - selection.Bottom;
            double above = selection.Top - Edge;
            double fullHeight = Gap + height + Spacing + OptionHeight;
            bool up = below < fullHeight && (above >= fullHeight || below < Gap + height && above >= Gap + height);
            double x = Fit(selection.Left + (selection.Width - width) / 2, monitor.Width, width);
            double y = up ? selection.Top - Gap - height
                : below >= Gap + height ? selection.Bottom + Gap : bottom - height;
            var bar = new Rect(x, Fit(y, monitor.Height, height), width, height);

            double optionWidth = Math.Min(available, kind switch
            {
                AnnotationToolKind.Text => 414,
                AnnotationToolKind.Obfuscate => 282,
                _ => 288
            });
            int index = Math.Max(0, (int)kind - 1);
            double center = x + width / (compact ? CompactWidth : BarWidth)
                * (6 + (index + 0.5) * (compact ? 27.2 : 31));
            double optionX = Fit(center - optionWidth / 2, monitor.Width, optionWidth);
            bool optionsAbove = up && bar.Top - Edge >= OptionHeight + Spacing
                || bar.Bottom + Spacing + OptionHeight > bottom;
            double optionY = optionsAbove ? bar.Top - Spacing - OptionHeight : bar.Bottom + Spacing;
            var options = new Rect(optionX, Fit(optionY, monitor.Height, OptionHeight), optionWidth, OptionHeight);
            // Keep the entire potential row clear, including when the palette is still closed.
            return new ToolbarLayout(bar, options, compact, new Rect(Edge, options.Top, available, OptionHeight));
        }

        private bool Free(Rect rect) => !rect.IntersectsWith(Bar) && !rect.IntersectsWith(_reservedOptions);

        internal Rect PlaceBadge(Rect selection, Size monitor, Size size)
        {
            Rect At(double x, double y) => new Rect(Fit(x, monitor.Width, size.Width),
                Fit(y, monitor.Height, size.Height), size.Width, size.Height);
            var badge = At(selection.Left, selection.Top - size.Height - Spacing);
            if (badge.Bottom <= selection.Top - 4 && Free(badge)) return badge;
            badge = At(selection.Left + Edge, selection.Top + Edge);
            if (Free(badge)) return badge;
            badge = At(selection.Right - size.Width - Edge, selection.Top + Edge);
            if (Free(badge)) return badge;
            badge = At(selection.Left, Edge);
            return Free(badge) ? badge : At(selection.Left, monitor.Height);
        }
    }
}
