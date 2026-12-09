using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace Greenshot.Annotation
{
    public enum AnnotationToolKind
    {
        Select,
        Rectangle,
        Ellipse,
        Arrow,
        Line,
        Freehand,
        Obfuscate,
        Text,
        StepNumber
    }

    public enum ObfuscateMode
    {
        Mosaic,
        Blur
    }

    public enum ObfuscateShape
    {
        Brush,
        Rectangle
    }

    public enum TextBadgeStyle
    {
        Plain,
        Outlined,
        Pill
    }

    public enum CaptureConfirmAction
    {
        None,
        Copy,
        Save,
        Pin,
        Ocr
    }

    public enum ColorFormatMode
    {
        Hex,
        Rgb,
        Hsl
    }

    public static class ColorPickerFormatter
    {
        public static ColorFormatMode Next(ColorFormatMode mode) => mode switch
        {
            ColorFormatMode.Hex => ColorFormatMode.Rgb,
            ColorFormatMode.Rgb => ColorFormatMode.Hsl,
            _ => ColorFormatMode.Hex
        };

        public static string Format(Color c, ColorFormatMode mode)
        {
            switch (mode)
            {
                case ColorFormatMode.Rgb:
                    return string.Format(CultureInfo.InvariantCulture, "rgb({0}, {1}, {2})", c.R, c.G, c.B);

                case ColorFormatMode.Hsl:
                    RgbToHsl(c.R, c.G, c.B, out double h, out double s, out double l);
                    return string.Format(CultureInfo.InvariantCulture, "hsl({0:0}, {1:0}%, {2:0}%)", h, s * 100.0, l * 100.0);

                default:
                    return string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B);
            }
        }

        public static string ModeTag(ColorFormatMode mode) => mode switch
        {
            ColorFormatMode.Rgb => "RGB",
            ColorFormatMode.Hsl => "HSL",
            _ => "HEX"
        };

        private static void RgbToHsl(byte r, byte g, byte b, out double h, out double s, out double l)
        {
            double rf = r / 255.0;
            double gf = g / 255.0;
            double bf = b / 255.0;
            double max = Math.Max(rf, Math.Max(gf, bf));
            double min = Math.Min(rf, Math.Min(gf, bf));
            double delta = max - min;
            l = (max + min) / 2.0;

            if (delta < 1e-6)
            {
                h = 0;
                s = 0;
                return;
            }

            s = l > 0.5 ? delta / (2.0 - max - min) : delta / (max + min);

            if (Math.Abs(max - rf) < 1e-6)
            {
                h = (gf - bf) / delta + (gf < bf ? 6.0 : 0.0);
            }
            else if (Math.Abs(max - gf) < 1e-6)
            {
                h = (bf - rf) / delta + 2.0;
            }
            else
            {
                h = (rf - gf) / delta + 4.0;
            }

            h *= 60.0;
        }
    }

    /// <summary>
    /// Shared editable vector annotation model (coordinates in image-local pixels relative to selection/pin top-left).
    /// Carried intact from M3 CaptureWindow to M4 PinWindow for seamless secondary editing.
    /// </summary>
    public sealed class AnnotationItem
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public AnnotationToolKind Kind { get; set; }

        public Point Start { get; set; }
        public Point End { get; set; }
        public List<Point> Points { get; set; } = new List<Point>();

        public Color StrokeColor { get; set; } = Color.FromRgb(0xFF, 0x3B, 0x30);
        public double StrokeThickness { get; set; } = 3.5;

        public ObfuscateMode ObfuscateStyle { get; set; } = ObfuscateMode.Mosaic;
        public ObfuscateShape ObfuscateKind { get; set; } = ObfuscateShape.Brush;
        public int ObfuscateStrength { get; set; } = 13;

        public string Text { get; set; } = string.Empty;
        public double FontSize { get; set; } = 20.0;
        public TextBadgeStyle TextStyle { get; set; } = TextBadgeStyle.Outlined;
        public int StepNumber { get; set; } = 1;

        public double GetStepBadgeRadius()
        {
            if (StrokeThickness <= 2.5) return 11.5;
            if (StrokeThickness <= 5.0) return 14.5;
            return 18.5;
        }

        /// <summary>
        /// Cached measured text bounds (updated by renderer during layout/render).
        /// </summary>
        internal Size MeasuredTextSize { get; set; } = new Size(40, 26);

        public Rect GetBounds()
        {
            switch (Kind)
            {
                case AnnotationToolKind.Freehand:
                case AnnotationToolKind.Obfuscate when ObfuscateKind == ObfuscateShape.Brush:
                    if (Points == null || Points.Count == 0)
                    {
                        return new Rect(Start, Start);
                    }
                    double minX = double.MaxValue, minY = double.MaxValue;
                    double maxX = double.MinValue, maxY = double.MinValue;
                    foreach (var p in Points)
                    {
                        if (p.X < minX) minX = p.X;
                        if (p.Y < minY) minY = p.Y;
                        if (p.X > maxX) maxX = p.X;
                        if (p.Y > maxY) maxY = p.Y;
                    }
                    double pad = Kind == AnnotationToolKind.Obfuscate ? GetObfuscateBrushWidth() * 0.5 : 0;
                    return new Rect(minX - pad, minY - pad, Math.Max(1, maxX - minX) + pad * 2, Math.Max(1, maxY - minY) + pad * 2);

                case AnnotationToolKind.Text:
                    double padX = TextStyle == TextBadgeStyle.Pill ? 16 : 6;
                    double padY = TextStyle == TextBadgeStyle.Pill ? 8 : 4;
                    return new Rect(Start.X, Start.Y, Math.Max(24, MeasuredTextSize.Width + padX), Math.Max(20, MeasuredTextSize.Height + padY));

                case AnnotationToolKind.StepNumber:
                    double r = GetStepBadgeRadius();
                    return new Rect(Start.X - r, Start.Y - r, r * 2.0, r * 2.0);

                default:
                    double x = Math.Min(Start.X, End.X);
                    double y = Math.Min(Start.Y, End.Y);
                    double w = Math.Abs(End.X - Start.X);
                    double h = Math.Abs(End.Y - Start.Y);
                    return new Rect(x, y, w, h);
            }
        }

        public void MoveBy(double dx, double dy)
        {
            Start = new Point(Start.X + dx, Start.Y + dy);
            End = new Point(End.X + dx, End.Y + dy);
            if (Points != null && Points.Count > 0)
            {
                for (int i = 0; i < Points.Count; i++)
                {
                    Points[i] = new Point(Points[i].X + dx, Points[i].Y + dy);
                }
            }
        }

        public AnnotationItem Clone()
        {
            return new AnnotationItem
            {
                Id = Id,
                Kind = Kind,
                Start = Start,
                End = End,
                Points = Points != null ? new List<Point>(Points) : new List<Point>(),
                StrokeColor = StrokeColor,
                StrokeThickness = StrokeThickness,
                ObfuscateStyle = ObfuscateStyle,
                ObfuscateKind = ObfuscateKind,
                ObfuscateStrength = ObfuscateStrength,
                Text = Text,
                FontSize = FontSize,
                TextStyle = TextStyle,
                StepNumber = StepNumber,
                MeasuredTextSize = MeasuredTextSize
            };
        }

        public double GetObfuscateBrushWidth()
        {
            if (ObfuscateStrength <= 10) return 18.0;
            if (ObfuscateStrength <= 16) return 30.0;
            return 48.0;
        }

        public static List<AnnotationItem> CloneList(IEnumerable<AnnotationItem> items)
        {
            return items == null ? new List<AnnotationItem>() : items.Select(i => i.Clone()).ToList();
        }
    }

    /// <summary>
    /// Remembers last-used annotation brush color, size, obfuscate mode/shape, and text style across captures and restarts.
    /// </summary>
    public static class AnnotationPreferences
    {
        private static readonly object SyncLock = new object();
        private static bool _loaded;

        public static Color Color { get; private set; } = Color.FromRgb(0xFF, 0x3B, 0x30);
        public static double Thickness { get; private set; } = 3.5;
        public static double FontSize { get; private set; } = 22.0;
        public static ObfuscateMode ObfuscateMode { get; private set; } = ObfuscateMode.Mosaic;
        public static ObfuscateShape ObfuscateShape { get; private set; } = ObfuscateShape.Brush;
        public static TextBadgeStyle TextStyle { get; private set; } = TextBadgeStyle.Outlined;

        private static string PrefsPath => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LumeShot",
            "annotation_prefs.txt");

        public static void EnsureLoaded()
        {
            lock (SyncLock)
            {
                if (_loaded) return;
                _loaded = true;
                try
                {
                    if (!System.IO.File.Exists(PrefsPath)) return;
                    foreach (string line in System.IO.File.ReadAllLines(PrefsPath))
                    {
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string key = line.Substring(0, eq).Trim();
                        string val = line.Substring(eq + 1).Trim();
                        switch (key)
                        {
                            case "Color":
                                if (ColorConverter.ConvertFromString(val) is Color c) Color = c;
                                break;
                            case "Thickness":
                                if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out double t) && t >= 1.0 && t <= 20.0) Thickness = t;
                                break;
                            case "FontSize":
                                if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out double f) && f >= 10.0 && f <= 72.0) FontSize = f;
                                break;
                            case "ObfuscateMode":
                                if (Enum.TryParse(val, true, out ObfuscateMode om)) ObfuscateMode = om;
                                break;
                            case "ObfuscateShape":
                                if (Enum.TryParse(val, true, out ObfuscateShape os)) ObfuscateShape = os;
                                break;
                            case "TextStyle":
                                if (Enum.TryParse(val, true, out TextBadgeStyle ts)) TextStyle = ts;
                                break;
                        }
                    }
                }
                catch
                {
                    // Ignore unreadable prefs file
                }
            }
        }

        public static void Save(Color color, double thickness, double fontSize, ObfuscateMode obfMode, ObfuscateShape obfShape, TextBadgeStyle textStyle)
        {
            lock (SyncLock)
            {
                _loaded = true;
                Color = color;
                Thickness = thickness;
                FontSize = fontSize;
                ObfuscateMode = obfMode;
                ObfuscateShape = obfShape;
                TextStyle = textStyle;
                try
                {
                    string dir = System.IO.Path.GetDirectoryName(PrefsPath);
                    if (!string.IsNullOrEmpty(dir) && !System.IO.Directory.Exists(dir))
                    {
                        System.IO.Directory.CreateDirectory(dir);
                    }
                    System.IO.File.WriteAllLines(PrefsPath, new[]
                    {
                        string.Format(CultureInfo.InvariantCulture, "Color=#{0:X2}{1:X2}{2:X2}", color.R, color.G, color.B),
                        string.Format(CultureInfo.InvariantCulture, "Thickness={0:0.##}", thickness),
                        string.Format(CultureInfo.InvariantCulture, "FontSize={0:0.##}", fontSize),
                        $"ObfuscateMode={obfMode}",
                        $"ObfuscateShape={obfShape}",
                        $"TextStyle={textStyle}"
                    });
                }
                catch
                {
                    // Best-effort persistence
                }
            }
        }
    }

    /// <summary>
    /// Snapshot-based undo/redo history stack for vector annotations.
    /// </summary>
    public sealed class AnnotationHistory
    {
        private const int MaxEntries = 60;
        private readonly List<List<AnnotationItem>> _undoStack = new List<List<AnnotationItem>>();
        private readonly List<List<AnnotationItem>> _redoStack = new List<List<AnnotationItem>>();

        public bool CanUndo => _undoStack.Count > 0;
        public bool CanRedo => _redoStack.Count > 0;

        public void PushSnapshot(IEnumerable<AnnotationItem> stateBeforeChange)
        {
            _undoStack.Add(AnnotationItem.CloneList(stateBeforeChange));
            if (_undoStack.Count > MaxEntries)
            {
                _undoStack.RemoveAt(0);
            }
            _redoStack.Clear();
        }

        public List<AnnotationItem> Undo(IEnumerable<AnnotationItem> currentState)
        {
            if (_undoStack.Count == 0)
            {
                return null;
            }

            _redoStack.Add(AnnotationItem.CloneList(currentState));
            var previous = _undoStack[_undoStack.Count - 1];
            _undoStack.RemoveAt(_undoStack.Count - 1);
            return previous;
        }

        public List<AnnotationItem> Redo(IEnumerable<AnnotationItem> currentState)
        {
            if (_redoStack.Count == 0)
            {
                return null;
            }

            _undoStack.Add(AnnotationItem.CloneList(currentState));
            var next = _redoStack[_redoStack.Count - 1];
            _redoStack.RemoveAt(_redoStack.Count - 1);
            return next;
        }

        public void Clear()
        {
            _undoStack.Clear();
            _redoStack.Clear();
        }
    }

    /// <summary>
    /// Short-lived handoff payload carrying the clean base bitmap + live editable vector annotations
    /// from M3 CaptureWindow to M4 PinWindow without flattening annotations.
    /// </summary>
    public sealed class PinAnnotationHandoffPayload : IDisposable
    {
        public System.Drawing.Bitmap CleanBaseBitmap { get; set; }
        public List<AnnotationItem> Annotations { get; set; }
        public Dapplo.Windows.Common.Structs.NativeRect ScreenRect { get; set; }

        public void Dispose()
        {
            CleanBaseBitmap?.Dispose();
            CleanBaseBitmap = null;
        }
    }

    public static class AnnotationHandoffStore
    {
        public const string MetaDataKey = "lumeshot.pin_handoff";
        private static readonly object Gate = new object();
        private static readonly Dictionary<string, (PinAnnotationHandoffPayload Payload, DateTime CreatedUtc)> Items =
            new Dictionary<string, (PinAnnotationHandoffPayload, DateTime)>();

        public static string Store(PinAnnotationHandoffPayload payload)
        {
            if (payload == null) return null;
            string token = Guid.NewGuid().ToString("N");
            lock (Gate)
            {
                PruneExpiredLocked();
                Items[token] = (payload, DateTime.UtcNow);
            }
            return token;
        }

        public static PinAnnotationHandoffPayload Take(string token)
        {
            if (string.IsNullOrEmpty(token)) return null;
            lock (Gate)
            {
                PruneExpiredLocked();
                if (Items.TryGetValue(token, out var entry))
                {
                    Items.Remove(token);
                    return entry.Payload;
                }
            }
            return null;
        }

        private static void PruneExpiredLocked()
        {
            var cutoff = DateTime.UtcNow.AddSeconds(-30);
            var expired = Items.Where(kv => kv.Value.CreatedUtc < cutoff).Select(kv => kv.Key).ToList();
            foreach (var key in expired)
            {
                Items[key].Payload?.Dispose();
                Items.Remove(key);
            }
        }
    }
}
