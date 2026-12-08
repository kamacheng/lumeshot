using System;
using System.Collections.Generic;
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

            HandleStrokePen = new Pen(new SolidColorBrush(Color.FromArgb(0xD8, 0x10, 0x10, 0x14)), 1.4);
            HandleStrokePen.Freeze();
        }

        private readonly Dictionary<Guid, CachedObfuscate> _obfuscateCache = new Dictionary<Guid, CachedObfuscate>();
        private readonly Dictionary<(ObfuscateMode Mode, int Strength), ImageBrush> _fullObfuscateBrushCache =
            new Dictionary<(ObfuscateMode, int), ImageBrush>();
        private BitmapSource _cachedSourceRef;
        private byte[] _cachedSourcePixels;
        private int _cachedSourceW;
        private int _cachedSourceH;
        private int _cachedSourceStride;

        private sealed class CachedObfuscate
        {
            public Int32Rect PixelRect;
            public ObfuscateMode Mode;
            public int Strength;
            public BitmapSource Result;
        }

        public void InvalidateCache()
        {
            _obfuscateCache.Clear();
            _fullObfuscateBrushCache.Clear();
            _cachedSourceRef = null;
            _cachedSourcePixels = null;
        }

        public void Render(
            DrawingContext dc,
            BitmapSource sourceBitmap,
            IReadOnlyList<AnnotationItem> items,
            AnnotationItem activeDraft,
            AnnotationItem selectedItem,
            bool showSelectionChrome,
            double handleScale = 1.0)
        {
            EnsureSourcePixels(sourceBitmap);

            if (items != null)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    DrawItem(dc, items[i]);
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
        {
            if (source == null)
            {
                return null;
            }

            if (items == null || items.Count == 0)
            {
                return (Bitmap)source.Clone();
            }

            int width = source.Width;
            int height = source.Height;
            var sourceWpf = ConvertBitmapToBitmapSource(source);

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawImage(sourceWpf, new Rect(0, 0, width, height));
                var renderer = new AnnotationRenderer();
                renderer.Render(dc, sourceWpf, items, null, null, showSelectionChrome: false);
            }

            var rtb = new RenderTargetBitmap(width, height, 96.0, 96.0, PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();

            return ConvertBitmapSourceToBitmap(rtb);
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
            double fontSize = numText.Length >= 2 ? r * 0.96 : r * 1.18;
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
            var pen = CreateStrokePen(item.StrokeColor, item.StrokeThickness);
            double r = Math.Min(3.0, Math.Min(rect.Width, rect.Height) * 0.2);
            dc.DrawRoundedRectangle(null, pen, rect, r, r);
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

            if (_cachedSourcePixels == null || _cachedSourceW <= 0 || _cachedSourceH <= 0)
            {
                // Fallback neutral frosted patch if source pixels aren't bound
                var fallback = new SolidColorBrush(Color.FromArgb(0xB8, 0x24, 0x24, 0x2A));
                fallback.Freeze();
                dc.DrawRectangle(fallback, null, rect);
                return;
            }

            int x = Math.Max(0, Math.Min(_cachedSourceW - 1, (int)Math.Floor(rect.X)));
            int y = Math.Max(0, Math.Min(_cachedSourceH - 1, (int)Math.Floor(rect.Y)));
            int right = Math.Max(x + 1, Math.Min(_cachedSourceW, (int)Math.Ceiling(rect.Right)));
            int bottom = Math.Max(y + 1, Math.Min(_cachedSourceH, (int)Math.Ceiling(rect.Bottom)));
            int w = right - x;
            int h = bottom - y;
            if (w <= 0 || h <= 0) return;

            var pxRect = new Int32Rect(x, y, w, h);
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
            Brush strokeBrush = GetOrCreateFullObfuscateBrush(item.ObfuscateStyle, Math.Max(4, item.ObfuscateStrength));
            if (strokeBrush == null)
            {
                var fallback = new SolidColorBrush(Color.FromArgb(0xC0, 0x24, 0x24, 0x2A));
                fallback.Freeze();
                strokeBrush = fallback;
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

        private ImageBrush GetOrCreateFullObfuscateBrush(ObfuscateMode mode, int strength)
        {
            if (_cachedSourcePixels == null || _cachedSourceW <= 0 || _cachedSourceH <= 0)
            {
                return null;
            }

            var key = (mode, strength);
            if (_fullObfuscateBrushCache.TryGetValue(key, out var cached))
            {
                return cached;
            }

            var fullRect = new Int32Rect(0, 0, _cachedSourceW, _cachedSourceH);
            var fullBmp = mode == ObfuscateMode.Blur
                ? BuildBlurPatch(fullRect, strength)
                : BuildMosaicPatch(fullRect, strength);

            var imgBrush = new ImageBrush(fullBmp)
            {
                Viewport = new Rect(0, 0, _cachedSourceW, _cachedSourceH),
                ViewportUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(0, 0, 1, 1),
                ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
                TileMode = TileMode.None,
                Stretch = Stretch.Fill
            };
            RenderOptions.SetBitmapScalingMode(imgBrush, mode == ObfuscateMode.Mosaic ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.Linear);
            imgBrush.Freeze();

            _fullObfuscateBrushCache[key] = imgBrush;
            return imgBrush;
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
                dc.DrawRoundedRectangle(bg, null, bounds, 6.0, 6.0);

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
                dc.DrawEllipse(Brushes.White, HandleStrokePen, item.Start, r, r);
                dc.DrawEllipse(Brushes.White, HandleStrokePen, item.End, r, r);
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
                    dc.DrawEllipse(Brushes.White, HandleStrokePen, pt, r, r);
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

        private void EnsureSourcePixels(BitmapSource source)
        {
            if (source == null)
            {
                _cachedSourceRef = null;
                _cachedSourcePixels = null;
                return;
            }

            if (ReferenceEquals(source, _cachedSourceRef) && _cachedSourcePixels != null)
            {
                return;
            }

            BitmapSource bgra = source.Format == PixelFormats.Bgra32 || source.Format == PixelFormats.Pbgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

            int w = bgra.PixelWidth;
            int h = bgra.PixelHeight;
            int stride = w * 4;
            var pixels = new byte[stride * h];
            bgra.CopyPixels(pixels, stride, 0);

            _cachedSourceRef = source;
            _cachedSourcePixels = pixels;
            _cachedSourceW = w;
            _cachedSourceH = h;
            _cachedSourceStride = stride;
            _obfuscateCache.Clear();
            _fullObfuscateBrushCache.Clear();
        }

        private BitmapSource BuildMosaicPatch(Int32Rect rect, int blockSize)
        {
            int w = rect.Width;
            int h = rect.Height;
            int stride = w * 4;
            var dst = new byte[stride * h];
            int bs = Math.Max(4, blockSize);

            for (int by = 0; by < h; by += bs)
            {
                int bh = Math.Min(bs, h - by);
                for (int bx = 0; bx < w; bx += bs)
                {
                    int bw = Math.Min(bs, w - bx);
                    long sumB = 0, sumG = 0, sumR = 0, sumA = 0;
                    int count = bw * bh;

                    for (int dy = 0; dy < bh; dy++)
                    {
                        int srcRow = (rect.Y + by + dy) * _cachedSourceStride + (rect.X + bx) * 4;
                        for (int dx = 0; dx < bw; dx++)
                        {
                            int idx = srcRow + dx * 4;
                            sumB += _cachedSourcePixels[idx];
                            sumG += _cachedSourcePixels[idx + 1];
                            sumR += _cachedSourcePixels[idx + 2];
                            sumA += _cachedSourcePixels[idx + 3];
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

            // Copy patch from source
            for (int y = 0; y < h; y++)
            {
                int srcOff = (rect.Y + y) * _cachedSourceStride + rect.X * 4;
                Buffer.BlockCopy(_cachedSourcePixels, srcOff, bufA, y * stride, stride);
            }

            int radius = Math.Max(3, Math.Min(24, strength));
            // 2-pass separable box blur approximates smooth Gaussian blur rapidly
            for (int pass = 0; pass < 2; pass++)
            {
                BoxBlurHorizontal(bufA, bufB, w, h, stride, radius);
                BoxBlurVertical(bufB, bufA, w, h, stride, radius);
            }

            var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bufA, stride);
            bmp.Freeze();
            return bmp;
        }

        private static void BoxBlurHorizontal(byte[] src, byte[] dst, int w, int h, int stride, int radius)
        {
            int window = radius * 2 + 1;
            for (int y = 0; y < h; y++)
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
                    dst[outIdx] = (byte)(sumB / window);
                    dst[outIdx + 1] = (byte)(sumG / window);
                    dst[outIdx + 2] = (byte)(sumR / window);
                    dst[outIdx + 3] = (byte)(sumA / window);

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
        }

        private static void BoxBlurVertical(byte[] src, byte[] dst, int w, int h, int stride, int radius)
        {
            int window = radius * 2 + 1;
            for (int x = 0; x < w; x++)
            {
                int col = x * 4;
                int sumB = 0, sumG = 0, sumR = 0, sumA = 0;

                for (int i = -radius; i <= radius; i++)
                {
                    int cy = Math.Max(0, Math.Min(h - 1, i));
                    int idx = cy * stride + col;
                    sumB += src[idx];
                    sumG += src[idx + 1];
                    sumR += src[idx + 2];
                    sumA += src[idx + 3];
                }

                for (int y = 0; y < h; y++)
                {
                    int outIdx = y * stride + col;
                    dst[outIdx] = (byte)(sumB / window);
                    dst[outIdx + 1] = (byte)(sumG / window);
                    dst[outIdx + 2] = (byte)(sumR / window);
                    dst[outIdx + 3] = (byte)(sumA / window);

                    int remY = Math.Max(0, y - radius);
                    int addY = Math.Min(h - 1, y + radius + 1);
                    int remIdx = remY * stride + col;
                    int addIdx = addY * stride + col;
                    sumB += src[addIdx] - src[remIdx];
                    sumG += src[addIdx + 1] - src[remIdx + 1];
                    sumR += src[addIdx + 2] - src[remIdx + 2];
                    sumA += src[addIdx + 3] - src[remIdx + 3];
                }
            }
        }

        private static double Luminance(Color c)
        {
            return (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
        }

        public static BitmapSource ConvertBitmapToBitmapSource(Bitmap bitmap)
        {
            var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
            BitmapData data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var src = BitmapSource.Create(
                    bitmap.Width,
                    bitmap.Height,
                    96,
                    96,
                    PixelFormats.Bgra32,
                    null,
                    data.Scan0,
                    Math.Abs(data.Stride) * bitmap.Height,
                    Math.Abs(data.Stride));
                src.Freeze();
                return src;
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
        }

        private static Bitmap ConvertBitmapSourceToBitmap(BitmapSource source)
        {
            // RenderTargetBitmap outputs premultiplied Pbgra32; convert cleanly to straight Bgra32 so transparent PNGs never get dark alpha halos
            BitmapSource straight = source.Format == PixelFormats.Bgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

            int w = straight.PixelWidth;
            int h = straight.PixelHeight;
            var bitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var rect = new Rectangle(0, 0, w, h);
            BitmapData data = bitmap.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                straight.CopyPixels(new Int32Rect(0, 0, w, h), data.Scan0, Math.Abs(data.Stride) * h, Math.Abs(data.Stride));
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
            return bitmap;
        }
    }
}
