using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Brushes = System.Windows.Media.Brushes;
using Brush = System.Windows.Media.Brush;
using PixelFormat = System.Drawing.Imaging.PixelFormat;

namespace Greenshot.Annotation
{
    /// <summary>
    /// Shared vector renderer for both live 120fps WPF preview and 1:1 high-DPI bitmap export.
    /// Supports real-time Mosaic / Gaussian Blur pixel sampling, tapered modern arrows, smooth freehand strokes,
    /// and Plain / Outlined / Pill typography with full Chinese glyph fidelity.
    /// </summary>
    public sealed class AnnotationRenderer
    {
        private static readonly Typeface TextTypeface = new Typeface(
            new System.Windows.Media.FontFamily("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI"),
            FontStyles.Normal,
            FontWeights.SemiBold,
            FontStretches.Normal);

        private static readonly Typeface StepBadgeTypeface = new Typeface(
            new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontStyles.Normal,
            FontWeights.Bold,
            FontStretches.Normal);

        private static readonly Pen SelectionDashPen;
        private static readonly Pen HandleStrokePen;

        static AnnotationRenderer()
        {
            SelectionDashPen = new Pen(new SolidColorBrush(Color.FromArgb(0xDC, 0xFF, 0xFF, 0xFF)), 1.2)
            {
                DashStyle = new DashStyle(new[] { 4.0, 3.0 }, 0)
            };
            SelectionDashPen.Freeze();

            HandleStrokePen = new Pen(new SolidColorBrush(Color.FromArgb(0xBB, 0x26, 0x29, 0x27)), 1.0);
            HandleStrokePen.Freeze();
        }

        private readonly Dictionary<Guid, CachedObfuscate> _obfuscateCache = new Dictionary<Guid, CachedObfuscate>();
        private BitmapSource _source;
        private BitmapSource _bgraSource;

        private sealed class CachedObfuscate
        {
            public Int32Rect PixelRect;
            public ObfuscateMode Mode;
            public int Strength;
            public BitmapSource Result;
            public ImageBrush Stroke;
        }

        public void InvalidateCache()
        {
            _obfuscateCache.Clear();
            _source = null;
            _bgraSource = null;
        }

        public void Render(
            DrawingContext dc,
            BitmapSource sourceBitmap,
            IReadOnlyList<AnnotationItem> items,
            AnnotationItem activeDraft,
            AnnotationItem selectedItem,
            bool showSelectionChrome,
            double handleScale = 1.0,
            AnnotationItem appearing = null,
            Transform entrance = null)
        {
            // Bind only a reference. Normal selections and vector tools never need a pixel buffer.
            if (!ReferenceEquals(_source, sourceBitmap))
            {
                InvalidateCache();
                _source = sourceBitmap;
            }

            if (items != null)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    bool animate = showSelectionChrome && entrance != null && ReferenceEquals(items[i], appearing);
                    if (animate) dc.PushTransform(entrance);
                    DrawItem(dc, items[i]);
                    if (animate) dc.Pop();
                }
            }

            if (activeDraft != null)
            {
                DrawItem(dc, activeDraft);
            }

            if (showSelectionChrome && selectedItem != null)
            {
                DrawSelectionChrome(dc, selectedItem, handleScale);
            }
        }

        /// <summary>
        /// Renders the base GDI bitmap merged with all vector annotations at exact 1:1 physical pixels.
        /// </summary>
        public static Bitmap RenderMergedBitmap(Bitmap source, IReadOnlyList<AnnotationItem> items)
            => new AnnotationRenderer().MergeCopy(source, items, null);

        internal Bitmap MergeCopy(Bitmap source, IReadOnlyList<AnnotationItem> items, BitmapSource snapshot)
        {
            if (source == null) return null;
            if (items == null || items.Count == 0) return (Bitmap)source.Clone();

            // GDI+ clones are copy-on-write. The original remains editable on a pinned image.
            var result = source.PixelFormat == PixelFormat.Format32bppArgb
                ? (Bitmap)source.Clone()
                : new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
            try
            {
                if (source.PixelFormat != PixelFormat.Format32bppArgb)
                {
                    using var g = Graphics.FromImage(result);
                    g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                    g.DrawImageUnscaled(source, 0, 0);
                }
                MergeInto(result, items, snapshot);
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }

        /// <summary>
        /// The caller owns a private 32bppArgb crop. Only rasterize the ink bounds, plus an
        /// antialiasing margin. Unpainted pixels outside this rectangle never round-trip through WPF.
        /// </summary>
        internal void MergeInto(Bitmap target, IReadOnlyList<AnnotationItem> items, BitmapSource snapshot)
        {
            int width = target.Width, height = target.Height;
            if (snapshot == null || snapshot.PixelWidth != width || snapshot.PixelHeight != height)
            {
                snapshot = null;
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i].Kind != AnnotationToolKind.Obfuscate) continue;
                    snapshot = ConvertBitmapToBitmapSource(target);
                    break;
                }
            }

            var marks = new DrawingGroup();
            using (var dc = marks.Open())
                Render(dc, snapshot, items, null, null, showSelectionChrome: false);

            var bounds = new Rectangle(0, 0, width, height);
            foreach (var region in GetPaintRegions(marks, bounds))
                CompositeRegion(target, marks, region);
        }

        private static IEnumerable<Rectangle> GetPaintRegions(DrawingGroup marks, Rectangle bounds)
        {
            // WPF includes pen width, caps and glyph outlines in drawing bounds.
            Rectangle Cover(Rect ink)
            {
                if (ink.IsEmpty) return Rectangle.Empty;
                ink.Inflate(3, 3);
                ink.Intersect(new Rect(0, 0, bounds.Width, bounds.Height));
                if (ink.IsEmpty || ink.Width <= 0 || ink.Height <= 0) return Rectangle.Empty;
                return Rectangle.FromLTRB((int)Math.Floor(ink.Left), (int)Math.Floor(ink.Top),
                    (int)Math.Ceiling(ink.Right), (int)Math.Ceiling(ink.Bottom));
            }

            var all = Cover(marks.Bounds);
            if (all.IsEmpty) yield break;
            if ((long)all.Width * all.Height < 512 * 512 || marks.Children.Count > 24)
            {
                yield return all;
                yield break;
            }

            // Overlapping layers must be composited exactly once, in their original paint order.
            var regions = new List<Rectangle>();
            void Add(Rectangle part)
            {
                if (part.IsEmpty) return;
                for (int i = regions.Count - 1; i >= 0; i--)
                {
                    if (!regions[i].IntersectsWith(part)) continue;
                    part = Rectangle.Union(part, regions[i]);
                    regions.RemoveAt(i);
                    i = regions.Count;
                }
                regions.Add(part);
            }

            foreach (var drawing in marks.Children)
            {
                var part = Cover(drawing.Bounds);
                // A screen-sized outline normally has just a few pixels of ink at each edge.
                // For partially clipped shapes using the bounding box overdraws, but never misses ink.
                if (drawing is GeometryDrawing { Brush: null, Pen: { } pen, Geometry: RectangleGeometry rect }
                    && rect.Transform.Value.IsIdentity && part.Width > 256 && part.Height > 256)
                {
                    int band = (int)Math.Ceiling(8 + pen.Thickness + Math.Max(rect.RadiusX, rect.RadiusY));
                    if (band * 2 < Math.Min(part.Width, part.Height))
                    {
                        Add(new Rectangle(part.Left, part.Top, part.Width, band));
                        Add(new Rectangle(part.Left, part.Bottom - band, part.Width, band));
                        Add(new Rectangle(part.Left, part.Top + band, band, part.Height - band * 2));
                        Add(new Rectangle(part.Right - band, part.Top + band, band, part.Height - band * 2));
                        continue;
                    }
                }
                Add(part);
            }
            if (regions.Count > 12) yield return all;
            else foreach (var part in regions) yield return part;
        }

        private static void CompositeRegion(Bitmap target, DrawingGroup marks, Rectangle region)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                var background = ConvertBitmapToBitmapSource(target, region);
                dc.DrawImage(background, new Rect(0, 0, region.Width, region.Height));
                dc.PushTransform(new TranslateTransform(-region.X, -region.Y));
                dc.DrawDrawing(marks);
                dc.Pop();
            }
            var surface = new RenderTargetBitmap(region.Width, region.Height, 96, 96, PixelFormats.Pbgra32);
            surface.Render(visual);
            var straight = new FormatConvertedBitmap(surface, PixelFormats.Bgra32, null, 0);
            var data = target.LockBits(region, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                if (data.Stride <= 0) throw new InvalidOperationException("Invalid destination stride.");
                straight.CopyPixels(Int32Rect.Empty, data.Scan0, BufferLength(data), data.Stride);
            }
            finally
            {
                target.UnlockBits(data);
            }
        }

        private void DrawItem(DrawingContext dc, AnnotationItem item)
        {
            switch (item.Kind)
            {
                case AnnotationToolKind.Rectangle:
                    DrawRectangle(dc, item);
                    break;
                case AnnotationToolKind.Ellipse:
                    DrawEllipse(dc, item);
                    break;
                case AnnotationToolKind.Line:
                    DrawLine(dc, item);
                    break;
                case AnnotationToolKind.Arrow:
                    DrawArrow(dc, item);
                    break;
                case AnnotationToolKind.Freehand:
                    DrawFreehand(dc, item);
                    break;
                case AnnotationToolKind.Obfuscate:
                    DrawObfuscate(dc, item);
                    break;
                case AnnotationToolKind.Text:
                    DrawText(dc, item);
                    break;
                case AnnotationToolKind.StepNumber:
                    DrawStepNumber(dc, item);
                    break;
            }
        }

        private static void DrawStepNumber(DrawingContext dc, AnnotationItem item)
        {
            double r = item.GetStepBadgeRadius();
            Point center = item.Start;

            // Soft elevation shadow
            var shadowBrush = new SolidColorBrush(Color.FromArgb(0x46, 0x00, 0x00, 0x00));
            shadowBrush.Freeze();
            dc.DrawEllipse(shadowBrush, null, new Point(center.X, center.Y + 1.5), r + 0.8, r + 0.8);

            // Crisp filled circle with optical contrast halo
            var fill = new SolidColorBrush(item.StrokeColor);
            fill.Freeze();
            bool isLightFill = Luminance(item.StrokeColor) > 0.62;
            var rimBrush = new SolidColorBrush(isLightFill ? Color.FromArgb(0xCC, 0x16, 0x18, 0x1E) : Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF));
            rimBrush.Freeze();
            var rimPen = new Pen(rimBrush, 1.8);
            rimPen.Freeze();
            dc.DrawEllipse(fill, rimPen, center, r, r);

            string numText = Math.Max(1, item.StepNumber).ToString(CultureInfo.InvariantCulture);
            double fontSize = r * Math.Min(1.18, 2.02 / numText.Length);
            var fg = new SolidColorBrush(isLightFill ? Color.FromRgb(0x14, 0x14, 0x18) : Colors.White);
            fg.Freeze();
            var ft = new FormattedText(numText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, StepBadgeTypeface, fontSize, fg, 1.0);
            dc.DrawText(ft, new Point(center.X - ft.Width / 2.0, center.Y - ft.Height / 2.0));
        }

        private static Pen CreateStrokePen(Color color, double thickness)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            var pen = new Pen(brush, thickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            pen.Freeze();
            return pen;
        }

        private static void DrawRectangle(DrawingContext dc, AnnotationItem item)
        {
            var rect = item.GetBounds();
            if (rect.Width < 1 && rect.Height < 1) return;
            var pen = new Pen(new SolidColorBrush(item.StrokeColor), item.StrokeThickness) { LineJoin = PenLineJoin.Miter };
            pen.Freeze();
            dc.DrawRectangle(null, pen, rect);
        }

        private static void DrawEllipse(DrawingContext dc, AnnotationItem item)
        {
            var rect = item.GetBounds();
            if (rect.Width < 1 && rect.Height < 1) return;
            var pen = CreateStrokePen(item.StrokeColor, item.StrokeThickness);
            dc.DrawEllipse(null, pen, new Point(rect.X + rect.Width / 2.0, rect.Y + rect.Height / 2.0), rect.Width / 2.0, rect.Height / 2.0);
        }

        private static void DrawLine(DrawingContext dc, AnnotationItem item)
        {
            if ((item.End - item.Start).Length < 1) return;
            var pen = CreateStrokePen(item.StrokeColor, item.StrokeThickness);
            dc.DrawLine(pen, item.Start, item.End);
        }

        private static void DrawArrow(DrawingContext dc, AnnotationItem item)
        {
            Vector delta = item.End - item.Start;
            double len = delta.Length;
            if (len < 2.0) return;

            Vector dir = delta / len;
            Vector normal = new Vector(-dir.Y, dir.X);

            double t = Math.Max(1.5, item.StrokeThickness);
            double headLen = Math.Min(len * 0.65, Math.Max(13.0 + t * 2.2, Math.Min(30.0 + t * 2.8, len * 0.28)));
            double headHalfW = headLen * 0.44;
            double neckHalfW = Math.Max(1.8, t * 0.72);
            double tailHalfW = Math.Max(0.85, t * 0.30);

            // Snipaste-style sleek tapered filled arrow
            Point neckCenter = item.End - dir * (headLen * 0.78);
            Point barbBase = item.End - dir * headLen;

            Point pTailL = item.Start + normal * tailHalfW;
            Point pTailR = item.Start - normal * tailHalfW;
            Point pNeckL = neckCenter + normal * neckHalfW;
            Point pNeckR = neckCenter - normal * neckHalfW;
            Point pWingL = barbBase + normal * headHalfW;
            Point pWingR = barbBase - normal * headHalfW;

            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(pTailL, isFilled: true, isClosed: true);
                ctx.LineTo(pNeckL, isStroked: false, isSmoothJoin: false);
                ctx.LineTo(pWingL, isStroked: false, isSmoothJoin: false);
                ctx.LineTo(item.End, isStroked: false, isSmoothJoin: false);
                ctx.LineTo(pWingR, isStroked: false, isSmoothJoin: false);
                ctx.LineTo(pNeckR, isStroked: false, isSmoothJoin: false);
                ctx.LineTo(pTailR, isStroked: false, isSmoothJoin: false);
            }
            geo.Freeze();

            var fill = new SolidColorBrush(item.StrokeColor);
            fill.Freeze();
            dc.DrawGeometry(fill, null, geo);
        }

        private static void DrawFreehand(DrawingContext dc, AnnotationItem item)
        {
            if (item.Points == null || item.Points.Count < 2) return;
            var pen = CreateStrokePen(item.StrokeColor, item.StrokeThickness);

            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(item.Points[0], isFilled: false, isClosed: false);
                if (item.Points.Count == 2)
                {
                    ctx.LineTo(item.Points[1], isStroked: true, isSmoothJoin: true);
                }
                else
                {
                    for (int i = 1; i < item.Points.Count - 1; i++)
                    {
                        var mid = new Point(
                            (item.Points[i].X + item.Points[i + 1].X) * 0.5,
                            (item.Points[i].Y + item.Points[i + 1].Y) * 0.5);
                        ctx.QuadraticBezierTo(item.Points[i], mid, isStroked: true, isSmoothJoin: true);
                    }
                    ctx.LineTo(item.Points[item.Points.Count - 1], isStroked: true, isSmoothJoin: true);
                }
            }
            geo.Freeze();
            dc.DrawGeometry(null, pen, geo);
        }

        private void DrawObfuscate(DrawingContext dc, AnnotationItem item)
        {
            if (item.ObfuscateKind == ObfuscateShape.Brush)
            {
                DrawObfuscateBrush(dc, item);
                return;
            }

            var rect = item.GetBounds();
            if (rect.Width < 2 || rect.Height < 2) return;

            if (_source == null)
            {
                dc.DrawRectangle(Brushes.Black, null, rect);
                return;
            }

            var pxRect = ClipToImage(rect);
            if (pxRect.IsEmpty) return;
            int strength = Math.Max(4, item.ObfuscateStrength);

            if (!_obfuscateCache.TryGetValue(item.Id, out var cached)
                || cached.PixelRect != pxRect
                || cached.Mode != item.ObfuscateStyle
                || cached.Strength != strength)
            {
                var processed = item.ObfuscateStyle == ObfuscateMode.Blur
                    ? BuildBlurPatch(pxRect, strength)
                    : BuildMosaicPatch(pxRect, strength);
                cached = new CachedObfuscate
                {
                    PixelRect = pxRect,
                    Mode = item.ObfuscateStyle,
                    Strength = strength,
                    Result = processed
                };
                _obfuscateCache[item.Id] = cached;
            }

            if (cached.Result != null)
            {
                dc.DrawImage(cached.Result, new Rect(pxRect.X, pxRect.Y, pxRect.Width, pxRect.Height));
            }
        }

        private void DrawObfuscateBrush(DrawingContext dc, AnnotationItem item)
        {
            if (item.Points == null || item.Points.Count == 0)
            {
                return;
            }

            double brushW = item.GetObfuscateBrushWidth();
            Brush strokeBrush = GetBrushPatch(item);
            if (strokeBrush == null)
            {
                strokeBrush = Brushes.Black;
            }

            if (item.Points.Count == 1)
            {
                dc.DrawEllipse(strokeBrush, null, item.Points[0], brushW * 0.5, brushW * 0.5);
                return;
            }

            var pen = new Pen(strokeBrush, brushW)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            pen.Freeze();

            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(item.Points[0], isFilled: false, isClosed: false);
                if (item.Points.Count == 2)
                {
                    ctx.LineTo(item.Points[1], isStroked: true, isSmoothJoin: true);
                }
                else
                {
                    for (int i = 1; i < item.Points.Count - 1; i++)
                    {
                        var mid = new Point(
                            (item.Points[i].X + item.Points[i + 1].X) * 0.5,
                            (item.Points[i].Y + item.Points[i + 1].Y) * 0.5);
                        ctx.QuadraticBezierTo(item.Points[i], mid, isStroked: true, isSmoothJoin: true);
                    }
                    ctx.LineTo(item.Points[item.Points.Count - 1], isStroked: true, isSmoothJoin: true);
                }
            }
            geo.Freeze();
            dc.DrawGeometry(null, pen, geo);
        }

        private Int32Rect ClipToImage(Rect rect)
        {
            rect.Intersect(new Rect(0, 0, _source.PixelWidth, _source.PixelHeight));
            if (rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0) return Int32Rect.Empty;
            int x = (int)Math.Floor(rect.Left), y = (int)Math.Floor(rect.Top);
            return new Int32Rect(x, y, (int)Math.Ceiling(rect.Right) - x, (int)Math.Ceiling(rect.Bottom) - y);
        }

        private ImageBrush GetBrushPatch(AnnotationItem item)
        {
            if (_source == null) return null;
            var area = item.GetBounds();
            int strength = Math.Max(4, item.ObfuscateStrength);
            bool blur = item.ObfuscateStyle == ObfuscateMode.Blur;
            // Two box passes sample two radii beyond the painted area. Align mosaic cells to
            // the original image so growing a stroke never changes already painted pixels.
            double margin = blur ? 2 * Math.Min(24, strength) + 2 : 2;
            area.Inflate(margin, margin);
            area.Intersect(new Rect(0, 0, _source.PixelWidth, _source.PixelHeight));
            if (area.IsEmpty || area.Width <= 0 || area.Height <= 0) return null;
            if (_obfuscateCache.TryGetValue(item.Id, out var cached)
                && cached.Stroke != null && cached.Stroke.Viewport.Contains(area)
                && cached.Mode == item.ObfuscateStyle && cached.Strength == strength)
            {
                return cached.Stroke;
            }

            // Grow in chunks to keep a moving pen on the fast path between cache boundaries.
            int step = blur ? 128 : strength * Math.Max(1, 128 / strength);
            var patch = ClipToImage(new Rect(
                new Point(Math.Floor(area.Left / step) * step, Math.Floor(area.Top / step) * step),
                new Point(Math.Ceiling(area.Right / step) * step, Math.Ceiling(area.Bottom / step) * step)));
            var bmp = blur ? BuildBlurPatch(patch, strength) : BuildMosaicPatch(patch, strength);
            var result = new ImageBrush(bmp)
            {
                Viewport = new Rect(patch.X, patch.Y, patch.Width, patch.Height),
                ViewportUnits = BrushMappingMode.Absolute,
                TileMode = TileMode.None,
                Stretch = Stretch.Fill
            };
            RenderOptions.SetBitmapScalingMode(result, blur ? BitmapScalingMode.Linear : BitmapScalingMode.NearestNeighbor);
            result.Freeze();
            _obfuscateCache[item.Id] = new CachedObfuscate { Mode = item.ObfuscateStyle, Strength = strength, Stroke = result };
            return result;
        }

        public static System.Windows.Size MeasureTextSize(string text, double fontSize)
        {
            if (string.IsNullOrEmpty(text))
            {
                return new System.Windows.Size(40, 26);
            }
            var ft = new FormattedText(
                text,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                TextTypeface,
                Math.Max(11.0, fontSize),
                Brushes.White,
                1.0);
            return new System.Windows.Size(ft.WidthIncludingTrailingWhitespace, ft.Height);
        }

        private static void DrawText(DrawingContext dc, AnnotationItem item)
        {
            if (string.IsNullOrEmpty(item.Text)) return;

            var textBrush = new SolidColorBrush(item.StrokeColor);
            textBrush.Freeze();

            double fontSize = Math.Max(11.0, item.FontSize);
            var ft = new FormattedText(
                item.Text,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                TextTypeface,
                fontSize,
                textBrush,
                1.0);

            item.MeasuredTextSize = new System.Windows.Size(ft.WidthIncludingTrailingWhitespace, ft.Height);

            if (item.TextStyle == TextBadgeStyle.Pill)
            {
                var bounds = item.GetBounds();
                var bg = new SolidColorBrush(item.StrokeColor);
                bg.Freeze();
                dc.DrawRectangle(bg, null, bounds);

                Color readable = Luminance(item.StrokeColor) > 0.45
                    ? Color.FromRgb(0x12, 0x12, 0x16)
                    : Colors.White;
                var fg = new SolidColorBrush(readable);
                fg.Freeze();
                ft.SetForegroundBrush(fg);
                dc.DrawText(ft, new Point(bounds.X + 8.0, bounds.Y + 4.0));
                return;
            }

            var origin = new Point(item.Start.X + 3.0, item.Start.Y + 2.0);
            if (item.TextStyle == TextBadgeStyle.Outlined)
            {
                var geo = ft.BuildGeometry(origin);
                Color outlineColor = Luminance(item.StrokeColor) > 0.35
                    ? Color.FromArgb(0xE8, 0x10, 0x10, 0x14)
                    : Color.FromArgb(0xEC, 0xFF, 0xFF, 0xFF);
                var outlineBrush = new SolidColorBrush(outlineColor);
                outlineBrush.Freeze();
                var outlinePen = new Pen(outlineBrush, Math.Max(2.4, fontSize * 0.14))
                {
                    LineJoin = PenLineJoin.Round
                };
                outlinePen.Freeze();
                dc.DrawGeometry(null, outlinePen, geo);
                dc.DrawGeometry(textBrush, null, geo);
            }
            else
            {
                // Plain style with subtle readability drop shadow
                var shadowFt = new FormattedText(
                    item.Text,
                    CultureInfo.CurrentUICulture,
                    FlowDirection.LeftToRight,
                    TextTypeface,
                    fontSize,
                    new SolidColorBrush(Color.FromArgb(0x90, 0x00, 0x00, 0x00)),
                    1.0);
                dc.DrawText(shadowFt, new Point(origin.X + 1.0, origin.Y + 1.4));
                dc.DrawText(ft, origin);
            }
        }

        private static void DrawSelectionChrome(DrawingContext dc, AnnotationItem item, double handleScale)
        {
            double r = 4.6 / Math.Max(0.25, handleScale);

            if (item.Kind == AnnotationToolKind.Arrow || item.Kind == AnnotationToolKind.Line)
            {
                dc.DrawRectangle(Brushes.White, HandleStrokePen, new Rect(item.Start.X - r, item.Start.Y - r, r * 2, r * 2));
                dc.DrawRectangle(Brushes.White, HandleStrokePen, new Rect(item.End.X - r, item.End.Y - r, r * 2, r * 2));
                return;
            }

            if (item.Kind == AnnotationToolKind.StepNumber)
            {
                double sr = item.GetStepBadgeRadius() + 4.0;
                dc.DrawEllipse(null, SelectionDashPen, item.Start, sr, sr);
                return;
            }

            var b = item.GetBounds();
            var frame = new Rect(b.X - 3, b.Y - 3, b.Width + 6, b.Height + 6);
            dc.DrawRectangle(null, SelectionDashPen, frame);

            if (item.Kind == AnnotationToolKind.Rectangle
                || item.Kind == AnnotationToolKind.Ellipse
                || (item.Kind == AnnotationToolKind.Obfuscate && item.ObfuscateKind == ObfuscateShape.Rectangle))
            {
                foreach (var pt in GetEightHandles(b))
                {
                    dc.DrawRectangle(Brushes.White, HandleStrokePen, new Rect(pt.X - r, pt.Y - r, r * 2, r * 2));
                }
            }
        }

        public static Point[] GetEightHandles(Rect b)
        {
            double cx = b.X + b.Width / 2.0;
            double cy = b.Y + b.Height / 2.0;
            return new[]
            {
                new Point(b.Left, b.Top),
                new Point(cx, b.Top),
                new Point(b.Right, b.Top),
                new Point(b.Right, cy),
                new Point(b.Right, b.Bottom),
                new Point(cx, b.Bottom),
                new Point(b.Left, b.Bottom),
                new Point(b.Left, cy)
            };
        }

        private void ReadPatch(Int32Rect rect, byte[] pixels, int stride)
        {
            _bgraSource ??= _source.Format == PixelFormats.Bgra32
                ? _source
                : new FormatConvertedBitmap(_source, PixelFormats.Bgra32, null, 0);
            _bgraSource.CopyPixels(rect, pixels, stride, 0);
        }

        private static readonly ParallelOptions PixelWorkers = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, Math.Min(8, Environment.ProcessorCount - 1)),
            TaskScheduler = TaskScheduler.Default
        };

        // PARALLEL: shard independent rows or columns of raw pixels only. Keep small patches on this
        // thread and finish every band before exposing the bitmap to WPF or the next filter pass.
        private static void ProcessBands(int count, int pixels, Action<int, int> process)
        {
            if (pixels < 128 * 1024 || count < 4 || PixelWorkers.MaxDegreeOfParallelism == 1)
            {
                process(0, count);
                return;
            }

            int groups = Math.Min(count, PixelWorkers.MaxDegreeOfParallelism * 2);
            Parallel.For(0, groups, PixelWorkers, i => process(count * i / groups, count * (i + 1) / groups));
        }

        private BitmapSource BuildMosaicPatch(Int32Rect rect, int blockSize)
        {
            int w = rect.Width;
            int h = rect.Height;
            int stride = w * 4;
            var dst = new byte[stride * h];
            // Blocks do not overlap. Average in place after reading each entire block.
            ReadPatch(rect, dst, stride);
            int bs = Math.Max(4, blockSize);

            ProcessBands((h - 1) / bs + 1, w * h, (first, end) =>
            {
                for (int row = first; row < end; row++)
                {
                    int by = row * bs;
                    int bh = Math.Min(bs, h - by);
                    for (int bx = 0; bx < w; bx += bs)
                    {
                        int bw = Math.Min(bs, w - bx);
                        long sumB = 0, sumG = 0, sumR = 0, sumA = 0;
                        int count = bw * bh;

                        for (int dy = 0; dy < bh; dy++)
                        {
                            int srcRow = (by + dy) * stride + bx * 4;
                            for (int dx = 0; dx < bw; dx++)
                            {
                                int idx = srcRow + dx * 4;
                                sumB += dst[idx];
                                sumG += dst[idx + 1];
                                sumR += dst[idx + 2];
                                sumA += dst[idx + 3];
                            }
                        }

                        byte avgB = (byte)(sumB / count);
                        byte avgG = (byte)(sumG / count);
                        byte avgR = (byte)(sumR / count);
                        byte avgA = (byte)(sumA / count);

                        for (int dy = 0; dy < bh; dy++)
                        {
                            int dstRow = (by + dy) * stride + bx * 4;
                            for (int dx = 0; dx < bw; dx++)
                            {
                                int idx = dstRow + dx * 4;
                                dst[idx] = avgB;
                                dst[idx + 1] = avgG;
                                dst[idx + 2] = avgR;
                                dst[idx + 3] = avgA;
                            }
                        }
                    }
                }
            });

            var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, dst, stride);
            bmp.Freeze();
            return bmp;
        }

        private BitmapSource BuildBlurPatch(Int32Rect rect, int strength)
        {
            int w = rect.Width;
            int h = rect.Height;
            int stride = w * 4;
            var bufA = new byte[stride * h];
            var bufB = new byte[stride * h];

            ReadPatch(rect, bufA, stride);
            int radius = Math.Max(3, Math.Min(24, strength));
            // The finite set of window lengths lets us compute exact integer averages without
            // a division per channel per pass. The lookup includes the fully white/opaque case.
            byte[] average = BlurAverages.GetOrAdd(radius * 2 + 1, static window =>
            {
                var values = new byte[window * 255 + 1];
                for (int i = 0; i < values.Length; i++) values[i] = (byte)(i / window);
                return values;
            });
            for (int pass = 0; pass < 2; pass++)
            {
                BoxBlurHorizontal(bufA, bufB, w, h, stride, radius, average);
                BoxBlurVertical(bufB, bufA, w, h, stride, radius, average);
            }

            var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bufA, stride);
            bmp.Freeze();
            return bmp;
        }

        private static readonly ConcurrentDictionary<int, byte[]> BlurAverages = new ConcurrentDictionary<int, byte[]>();

        private static void BoxBlurHorizontal(byte[] src, byte[] dst, int w, int h, int stride, int radius, byte[] average)
        {
            ProcessBands(h, w * h, (first, end) =>
            {
                for (int y = first; y < end; y++)
                {
                    int row = y * stride;
                    int sumB = 0, sumG = 0, sumR = 0, sumA = 0;

                    for (int i = -radius; i <= radius; i++)
                    {
                        int cx = Math.Max(0, Math.Min(w - 1, i));
                        int idx = row + cx * 4;
                        sumB += src[idx];
                        sumG += src[idx + 1];
                        sumR += src[idx + 2];
                        sumA += src[idx + 3];
                    }

                    for (int x = 0; x < w; x++)
                    {
                        int outIdx = row + x * 4;
                        dst[outIdx] = average[sumB];
                        dst[outIdx + 1] = average[sumG];
                        dst[outIdx + 2] = average[sumR];
                        dst[outIdx + 3] = average[sumA];

                        int remX = Math.Max(0, x - radius);
                        int addX = Math.Min(w - 1, x + radius + 1);
                        int remIdx = row + remX * 4;
                        int addIdx = row + addX * 4;
                        sumB += src[addIdx] - src[remIdx];
                        sumG += src[addIdx + 1] - src[remIdx + 1];
                        sumR += src[addIdx + 2] - src[remIdx + 2];
                        sumA += src[addIdx + 3] - src[remIdx + 3];
                    }
                }
            });
        }

        private static void BoxBlurVertical(byte[] src, byte[] dst, int w, int h, int stride, int radius, byte[] average)
        {
            // Traverse consecutive bytes of each row. Walking an entire 4K column before advancing
            // to its neighbour repeatedly evicts the same cache lines on large screenshots.
            ProcessBands(w, w * h, (first, end) =>
            {
                int offset = first * 4;
                int length = (end - first) * 4;
                var sums = new int[length];
                for (int i = -radius; i <= radius; i++)
                {
                    int source = Math.Max(0, Math.Min(h - 1, i)) * stride + offset;
                    for (int j = 0; j < length; j++) sums[j] += src[source + j];
                }
                for (int y = 0; y < h; y++)
                {
                    int output = y * stride + offset;
                    int remove = Math.Max(0, y - radius) * stride + offset;
                    int add = Math.Min(h - 1, y + radius + 1) * stride + offset;
                    for (int j = 0; j < length; j++)
                    {
                        int sum = sums[j];
                        dst[output + j] = average[sum];
                        sums[j] = sum + src[add + j] - src[remove + j];
                    }
                }
            });
        }

        private static double Luminance(Color c)
        {
            return (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
        }

        public static BitmapSource ConvertBitmapToBitmapSource(Bitmap bitmap) =>
            ConvertBitmapToBitmapSource(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));

        // For a subrectangle the final scanline only has Width pixels, not a full Stride.
        private static int BufferLength(BitmapData data) => checked((data.Height - 1) * data.Stride + data.Width * 4);

        private static BitmapSource ConvertBitmapToBitmapSource(Bitmap bitmap, Rectangle rect)
        {
            var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                BitmapSource src;
                if (data.Stride > 0)
                {
                    src = BitmapSource.Create(rect.Width, rect.Height, 96, 96, PixelFormats.Bgra32, null,
                        data.Scan0, BufferLength(data), data.Stride);
                }
                else
                {
                    int stride = checked(rect.Width * 4);
                    var pixels = new byte[checked(stride * rect.Height)];
                    for (int y = 0; y < rect.Height; y++)
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * stride, stride);
                    src = BitmapSource.Create(rect.Width, rect.Height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
                }
                src.Freeze();
                return src;
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
        }
    }
}
