/*
 * Greenshot - a free and open source screenshot tool
 * Copyright (C) 2007-2026 Thomas Braun, Jens Klingen, Robin Krom
 *
 * For more information see: https://getgreenshot.org/
 * The Greenshot project is hosted on GitHub https://github.com/greenshot/greenshot
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <https://www.gnu.org/licenses/>.
 */

using System.Windows.Media;

namespace Greenshot.Base.Wpf
{
    /// <summary>
    /// Provides the color roles for a light, dark or high contrast WPF theme.
    /// The brushes are created once and frozen, so they can be shared between threads and windows.
    /// </summary>
    public sealed class ThemePalette
    {
        /// <summary>
        /// Plain Frame monochrome light accent: pure obsidian ink (zero Windows accent color bleed).
        /// </summary>
        public static readonly Color DefaultLightAccent = Color.FromRgb(20, 20, 24);

        /// <summary>
        /// Plain Frame monochrome dark accent: pure luminous white (zero Windows accent color bleed).
        /// </summary>
        public static readonly Color DefaultDarkAccent = Color.FromRgb(242, 242, 244);

        public static ThemePalette Light { get; } = Create(false, DefaultLightAccent);
        public static ThemePalette Dark { get; } = Create(true, DefaultDarkAccent);

        private ThemePalette()
        {
        }

        /// <summary>
        /// The Plain Frame monochrome light or dark palette (strict obsidian/snow neutrals, zero color bleed).
        /// </summary>
        public static ThemePalette Create(bool isDarkTheme, Color accent)
        {
            return new ThemePalette
            {
                IsDark = isDarkTheme,
                AccentBrush = Brush(accent),
                AccentForegroundBrush = Brush(ReadableForeground(accent)),
                BackgroundBrush = Brush(isDarkTheme, 18, 18, 21, 246, 246, 248),
                BadgeBackground = Brush(isDarkTheme, 38, 38, 44, 232, 232, 237),
                BorderBrush = Brush(isDarkTheme, 48, 48, 55, 214, 214, 222),
                ButtonBackgroundBrush = Brush(isDarkTheme, 36, 36, 42, 234, 234, 239),
                ButtonHoverBrush = Brush(isDarkTheme, 52, 52, 60, 222, 222, 229),
                ButtonPressedBrush = Brush(isDarkTheme, 30, 30, 36, 208, 208, 216),
                CardBackground = Brush(isDarkTheme, 26, 26, 31, 255, 255, 255),
                CardBorder = Brush(isDarkTheme, 54, 54, 62, 224, 224, 231),
                ControlBackgroundBrush = Brush(isDarkTheme, 28, 28, 33, 250, 250, 252),
                ControlBorderBrush = Brush(isDarkTheme, 64, 64, 72, 198, 198, 207),
                ScrollBarTrackBrush = Brush(isDarkTheme, 22, 22, 26, 238, 238, 242),
                ScrollBarThumbBrush = Brush(isDarkTheme, 64, 64, 72, 190, 190, 198),
                ScrollBarThumbHoverBrush = Brush(isDarkTheme, 92, 92, 102, 158, 158, 168),
                ScrollBarThumbPressedBrush = Brush(isDarkTheme, 126, 126, 138, 130, 130, 140),
                ErrorBackground = Brush(isDarkTheme, 52, 24, 24, 253, 237, 237),
                ErrorBorder = Brush(isDarkTheme, 127, 42, 42, 245, 194, 199),
                ErrorBrush = Brush(isDarkTheme, 248, 113, 113, 153, 27, 27),
                ForegroundBrush = Brush(isDarkTheme, 242, 242, 245, 20, 20, 24),
                GroupBoxBrush = Brush(isDarkTheme, 24, 24, 29, 252, 252, 254),
                MutedBrush = Brush(isDarkTheme, 146, 146, 156, 112, 112, 122),
                TabItemBackgroundBrush = Brush(isDarkTheme, 34, 34, 40, 228, 228, 234),
                TextBoxBackgroundBrush = Brush(isDarkTheme, 16, 16, 20, 255, 255, 255),
                TitleBarBrush = Brush(isDarkTheme, 16, 16, 19, 242, 242, 245),
                WarningBackground = Brush(isDarkTheme, 50, 36, 12, 255, 244, 214),
                WarningBorder = Brush(isDarkTheme, 102, 70, 16, 242, 214, 140),
                WarningBrush = Brush(isDarkTheme, 245, 184, 76, 120, 82, 10),
                SuccessBrush = Brush(isDarkTheme, 140, 210, 150, 28, 116, 52),
                InfoBrush = Brush(isDarkTheme, 212, 212, 220, 52, 52, 60),
                DangerBrush = Brush(Color.FromRgb(196, 43, 28)),
                DangerHoverBrush = Brush(Color.FromRgb(216, 43, 28)),
                DangerPressedBrush = Brush(Color.FromRgb(168, 28, 18)),
                DangerForegroundBrush = Brush(Colors.White)
            }.WithDerivedRoles(null);
        }

        /// <summary>
        /// The palette of a Windows high contrast theme: every role uses the system colors the user picked,
        /// so text and borders keep the contrast the user needs. Hover and selection use the highlight colors.
        /// </summary>
        public static ThemePalette CreateHighContrast()
        {
            // The GDI system colors are read from Windows right now, WPF's SystemColors may still have the old ones while the theme changes
            var windowColor = SystemColor(System.Drawing.SystemColors.Window);
            var window = Brush(windowColor);
            var windowText = Brush(SystemColor(System.Drawing.SystemColors.WindowText));
            var buttonFace = Brush(SystemColor(System.Drawing.SystemColors.Control));
            var highlight = Brush(SystemColor(System.Drawing.SystemColors.Highlight));
            var highlightText = Brush(SystemColor(System.Drawing.SystemColors.HighlightText));
            return new ThemePalette
            {
                IsDark = Luminance(windowColor) < 0.5,
                IsHighContrast = true,
                AccentBrush = highlight,
                AccentForegroundBrush = highlightText,
                BackgroundBrush = window,
                BadgeBackground = buttonFace,
                BorderBrush = windowText,
                ButtonBackgroundBrush = buttonFace,
                ButtonHoverBrush = highlight,
                ButtonPressedBrush = highlight,
                CardBackground = window,
                CardBorder = windowText,
                ControlBackgroundBrush = window,
                ControlBorderBrush = windowText,
                ScrollBarTrackBrush = buttonFace,
                ScrollBarThumbBrush = windowText,
                ScrollBarThumbHoverBrush = highlight,
                ScrollBarThumbPressedBrush = highlight,
                // Colors can't carry meaning in high contrast, warnings and errors are shown in the normal text colors
                ErrorBackground = window,
                ErrorBorder = windowText,
                ErrorBrush = windowText,
                ForegroundBrush = windowText,
                GroupBoxBrush = window,
                MutedBrush = Brush(SystemColor(System.Drawing.SystemColors.GrayText)),
                TabItemBackgroundBrush = buttonFace,
                TextBoxBackgroundBrush = window,
                TitleBarBrush = window,
                WarningBackground = window,
                WarningBorder = windowText,
                WarningBrush = windowText,
                SuccessBrush = windowText,
                InfoBrush = windowText,
                // A destructive button looks like every other selected thing
                DangerBrush = highlight,
                DangerHoverBrush = highlight,
                DangerPressedBrush = highlight,
                DangerForegroundBrush = highlightText
            }.WithDerivedRoles(highlightText);
        }

        private ThemePalette WithDerivedRoles(SolidColorBrush highlightForeground)
        {
            HighlightForegroundBrush = highlightForeground ?? ForegroundBrush;
            // Text on a warning filled background: in high contrast the warning is the text color, the background color is on top of it
            WarningForegroundBrush = IsHighContrast ? BackgroundBrush : Brush(ReadableForeground(WarningBrush.Color));
            return this;
        }

        /// <summary>
        /// True for a dark palette (also a dark high contrast theme)
        /// </summary>
        public bool IsDark { get; private set; }

        /// <summary>
        /// True when this palette uses the colors of a Windows high contrast theme
        /// </summary>
        public bool IsHighContrast { get; private set; }

        public SolidColorBrush Accent => AccentBrush;

        public SolidColorBrush AccentBrush { get; private set; }

        /// <summary>
        /// The text color on an accent background (e.g. the default button): black or white, whichever reads better
        /// </summary>
        public SolidColorBrush AccentForegroundBrush { get; private set; }

        public SolidColorBrush BackgroundBrush { get; private set; }

        public SolidColorBrush BadgeBackground { get; private set; }

        public SolidColorBrush BorderBrush { get; private set; }

        public SolidColorBrush ButtonBackgroundBrush { get; private set; }

        public SolidColorBrush ButtonHoverBrush { get; private set; }

        public SolidColorBrush ButtonPressedBrush { get; private set; }

        public SolidColorBrush CardBackground { get; private set; }

        public SolidColorBrush CardBorder { get; private set; }

        public SolidColorBrush ControlBackgroundBrush { get; private set; }

        public SolidColorBrush ControlBorderBrush { get; private set; }

        public SolidColorBrush ScrollBarTrackBrush { get; private set; }

        public SolidColorBrush ScrollBarThumbBrush { get; private set; }

        public SolidColorBrush ScrollBarThumbHoverBrush { get; private set; }

        public SolidColorBrush ScrollBarThumbPressedBrush { get; private set; }

        public SolidColorBrush ErrorBackground { get; private set; }

        public SolidColorBrush ErrorBorder { get; private set; }

        public SolidColorBrush ErrorBrush { get; private set; }

        public SolidColorBrush ErrorText => ErrorBrush;

        public SolidColorBrush ForegroundBrush { get; private set; }

        public SolidColorBrush GroupBoxBrush { get; private set; }

        /// <summary>
        /// The text color on a hover or pressed background (<see cref="ButtonHoverBrush"/>, <see cref="ButtonPressedBrush"/>):
        /// the normal text color, in high contrast the highlight text color
        /// </summary>
        public SolidColorBrush HighlightForegroundBrush { get; private set; }

        public SolidColorBrush MutedBrush { get; private set; }

        public SolidColorBrush TabItemBackgroundBrush { get; private set; }

        public SolidColorBrush TabItemSelectedBrush => GroupBoxBrush;

        public SolidColorBrush TextBoxBackgroundBrush { get; private set; }

        public SolidColorBrush TextPrimary => ForegroundBrush;

        public SolidColorBrush TextSecondary => MutedBrush;

        public SolidColorBrush TitleBarBrush { get; private set; }

        public SolidColorBrush WarningBackground { get; private set; }

        public SolidColorBrush WarningBorder { get; private set; }

        public SolidColorBrush WarningBrush { get; private set; }

        public SolidColorBrush WarningText => WarningBrush;

        /// <summary>
        /// Text on a <see cref="WarningBrush"/> background, e.g. the warning buttons and badges
        /// </summary>
        public SolidColorBrush WarningForegroundBrush { get; private set; }

        /// <summary>
        /// Text and marks for something which went well, e.g. a matching checksum
        /// </summary>
        public SolidColorBrush SuccessBrush { get; private set; }

        /// <summary>
        /// Text and marks which inform without warning
        /// </summary>
        public SolidColorBrush InfoBrush { get; private set; }

        /// <summary>
        /// The background of a destructive action (delete, close), with <see cref="DangerForegroundBrush"/> on it
        /// </summary>
        public SolidColorBrush DangerBrush { get; private set; }

        public SolidColorBrush DangerHoverBrush { get; private set; }

        public SolidColorBrush DangerPressedBrush { get; private set; }

        public SolidColorBrush DangerForegroundBrush { get; private set; }

        public SolidColorBrush WindowBackground => BackgroundBrush;

        /// <summary>
        /// True when the other palette looks the same: switching to it changes nothing
        /// </summary>
        public bool HasSameColors(ThemePalette other)
        {
            if (other == null || other.IsDark != IsDark || other.IsHighContrast != IsHighContrast)
            {
                return false;
            }

            // The light and dark palettes only differ in the accent, high contrast palettes in the system colors behind these roles
            return other.AccentBrush.Color == AccentBrush.Color
                   && other.AccentForegroundBrush.Color == AccentForegroundBrush.Color
                   && other.BackgroundBrush.Color == BackgroundBrush.Color
                   && other.ForegroundBrush.Color == ForegroundBrush.Color
                   && other.MutedBrush.Color == MutedBrush.Color
                   && other.ButtonBackgroundBrush.Color == ButtonBackgroundBrush.Color
                   && other.HighlightForegroundBrush.Color == HighlightForegroundBrush.Color;
        }

        /// <summary>
        /// Black or white, whichever has more contrast on the background
        /// </summary>
        public static Color ReadableForeground(Color background)
        {
            // Above this luminance black text has the higher contrast ratio, below it white text
            return Luminance(background) > 0.179 ? Colors.Black : Colors.White;
        }

        /// <summary>
        /// The relative luminance (0 black .. 1 white) of a color, as defined by WCAG
        /// </summary>
        public static double Luminance(Color color)
        {
            static double Channel(byte value)
            {
                double c = value / 255.0;
                return c <= 0.03928 ? c / 12.92 : System.Math.Pow((c + 0.055) / 1.055, 2.4);
            }

            return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
        }

        private static SolidColorBrush Brush(bool isDarkTheme, byte darkR, byte darkG, byte darkB, byte lightR, byte lightG, byte lightB)
        {
            return isDarkTheme ? Brush(Color.FromRgb(darkR, darkG, darkB)) : Brush(Color.FromRgb(lightR, lightG, lightB));
        }

        private static Color SystemColor(System.Drawing.Color color)
        {
            return Color.FromRgb(color.R, color.G, color.B);
        }

        private static SolidColorBrush Brush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }
}
