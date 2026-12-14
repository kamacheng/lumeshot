using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Dapplo.Ini;
using Dapplo.Windows.Common.Structs;
using Greenshot.Annotation;
using Greenshot.Base.Core;
using Greenshot.Base.Interfaces.Ocr;
using Greenshot.Base.Interfaces.Plugin;
using Greenshot.Base.Threading;
using Greenshot.Base.Wpf;
using Greenshot.Ocr;
using Greenshot.Shell;
using log4net;
using Microsoft.Win32;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Screen = System.Windows.Forms.Screen;

namespace Greenshot.Pin
{
    /// <summary>
    /// Frameless topmost pinned screenshot window with wheel zoom, Ctrl+wheel opacity,
    /// double-click/Esc archive-to-restore-stack, click-through, and live Spacebar secondary vector annotation.
    /// </summary>
    public partial class ImagePinWindow : Window, IPinWindow
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(ImagePinWindow));
        private static readonly ICoreConfiguration CoreConfig = IniConfigRegistry.GetSection<ICoreConfiguration>();

        private const double ShadowPad = 10.0;
        private const double MinZoom = 0.20;
        private const double MaxZoom = 5.00;
        private const double WheelZoomFactor = 1.10;
        private const double WheelZoomTauMs = 52.0;
        private const double MinOpacity = 0.10;
        private const int GwlExStyle = -20;
        private const int WsExToolWindow = 0x00000080;

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        private const int VkControl = 0x11;
        private const uint MonitorDefaultToNearest = 2;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;

        private Bitmap _cleanBaseBitmap;
        private BitmapSource _baseSource;
        private int _pixelWidth;
        private int _pixelHeight;
        private readonly NativeRect _initialScreenRect;
        private readonly bool _hasExplicitBounds;
        private readonly double _initialLeft;
        private readonly double _initialTop;

        private double _zoom = 1.0;
        private readonly PinZoomProxy _zoomProxy = new PinZoomProxy();
        private readonly Stopwatch _zoomFrameClock = new Stopwatch();
        private double _wheelTargetZoom = 1.0;
        private System.Windows.Point _wheelCenterPx;
        private bool _isWheelZooming;
        private bool _isBorderDragging;
        private bool _dragZoomDirty;
        private double _dragStartZoom;
        private double _dragPendingZoom;
        private System.Drawing.Point _dragStartCursor;
        private System.Windows.Point _dragAnchorPx;
        private Vector _dragDirection;
        private bool _zoomHandoffPending;
        private int _zoomHandoffRealFrames;
        private double _zoomHandoffMinMs;
        private double _zoomHandoffLastTickMs;
        private TimeSpan _zoomHandoffLastRt;
        private readonly Stopwatch _zoomHandoffClock = new Stopwatch();
        private DispatcherTimer _zoomTrimTimer;
        private double _pinOpacity = 1.0;
        private bool _isClickThrough;
        private bool _isAnnotating;
        private bool _isSelectingOcr;
        private bool _isDraggingOcrRect;
        private bool _ocrDoubleClickHandled;
        private int _ocrSessionId;
        private Task<List<IOcrLineFeature>> _pendingOcrTask;
        private List<IOcrLineFeature> _cachedOcrLines;
        private readonly OcrSelectionModel _ocrModel = new OcrSelectionModel();
        private IOcrLineFeature _hoveredOcrLine;
        private IOcrLineFeature _ocrDragAnchorLine;
        private System.Windows.Point _ocrDragStart;
        private System.Windows.Rect _ocrSelectionRect = System.Windows.Rect.Empty;
        private bool _showShadow = true;
        private bool _suppressArchive;
        private PinToolbarWindow _toolbarWindow;
        private PinOcrToolbarWindow _ocrToolbarWindow;
        private DispatcherTimer _microHudTimer;

        public ImagePinWindow(Bitmap cleanBaseBitmap, IEnumerable<AnnotationItem> initialAnnotations, NativeRect initialScreenRect)
        {
            _cleanBaseBitmap = cleanBaseBitmap ?? throw new ArgumentNullException(nameof(cleanBaseBitmap));
            _pixelWidth = Math.Max(1, _cleanBaseBitmap.Width);
            _pixelHeight = Math.Max(1, _cleanBaseBitmap.Height);
            _initialScreenRect = initialScreenRect;
            _baseSource = AnnotationRenderer.ConvertBitmapToBitmapSource(_cleanBaseBitmap);

            InitializeCommon(initialAnnotations);
        }

        internal ImagePinWindow(
            Bitmap cleanBaseBitmap,
            IEnumerable<AnnotationItem> initialAnnotations,
            double zoom,
            double opacity,
            double left,
            double top,
            bool topmost)
        {
            _cleanBaseBitmap = cleanBaseBitmap ?? throw new ArgumentNullException(nameof(cleanBaseBitmap));
            _pixelWidth = Math.Max(1, _cleanBaseBitmap.Width);
            _pixelHeight = Math.Max(1, _cleanBaseBitmap.Height);
            _zoom = Math.Max(MinZoom, Math.Min(MaxZoom, zoom));
            _pinOpacity = Math.Max(MinOpacity, Math.Min(1.0, opacity));
            _hasExplicitBounds = true;
            _initialLeft = left;
            _initialTop = top;
            _baseSource = AnnotationRenderer.ConvertBitmapToBitmapSource(_cleanBaseBitmap);

            InitializeCommon(initialAnnotations);
            Topmost = topmost;
            ApplyOpacityVisuals();
        }

        private void InitializeCommon(IEnumerable<AnnotationItem> initialAnnotations)
        {
            InitializeComponent();

            ImageStage.Width = _pixelWidth;
            ImageStage.Height = _pixelHeight;
            BaseImage.Source = _baseSource;
            if (HasAnyTransparentPixel(_cleanBaseBitmap))
            {
                // Avoid dark opaque ShadowLayer sheet bleeding behind transparent PNG cutouts/icons
                _showShadow = false;
                ShadowLayer.Visibility = Visibility.Collapsed;
            }
            AnnotationHost.Width = _pixelWidth;
            AnnotationHost.Height = _pixelHeight;
            AnnotationHost.SourceBitmap = _baseSource;
            if (initialAnnotations != null)
            {
                AnnotationHost.LoadItems(initialAnnotations);
            }

            SourceInitialized += OnSourceInitialized;
            Loaded += OnLoaded;
            Closing += (_, _) => CancelZoomSessionImmediate();
            Closed += OnClosed;
            AnnotationHost.StateChanged += () => _zoomProxy.InvalidateSource();
            LocationChanged += (_, _) => RepositionToolbar();
            SizeChanged += (_, _) => RepositionToolbar();
            MouseEnter += (_, _) => UpdateRimVisual();
            MouseLeave += (_, _) => UpdateRimVisual();
            Activated += (_, _) => UpdateRimVisual();
            Deactivated += (_, _) => UpdateRimVisual();
            PreviewMouseLeftButtonDown += OnPinPreviewMouseLeftButtonDown;
            MouseLeftButtonDown += OnPinMouseLeftButtonDown;
            PreviewMouseRightButtonDown += OnPinPreviewMouseRightButtonDown;
            MouseWheel += OnPinMouseWheel;
            PreviewKeyDown += OnPinPreviewKeyDown;
            PreviewKeyUp += OnPinPreviewKeyUp;
            _ocrModel.SelectionChanged += OnPinOcrSelectionChanged;

            PinManager.Register(this);
        }

        public bool IsClickThrough => _isClickThrough;

        public void SetClickThrough(bool enabled)
        {
            if (_isClickThrough == enabled) return;
            _isClickThrough = enabled;
            if (enabled && _isAnnotating)
            {
                ExitAnnotationMode();
            }
            if (enabled && _isSelectingOcr)
            {
                ExitOcrSelectMode();
            }
            PinManager.ApplyWindowClickThrough(this, enabled);
            UpdateRimVisual();
        }

        public void SetPinHidden(bool hidden)
        {
            if (hidden)
            {
                CancelZoomSessionImmediate();
                if (_toolbarWindow != null) _toolbarWindow.Visibility = Visibility.Hidden;
                if (_ocrToolbarWindow != null) _ocrToolbarWindow.Visibility = Visibility.Hidden;
                Visibility = Visibility.Hidden;
            }
            else
            {
                Visibility = Visibility.Visible;
                if (_isAnnotating && _toolbarWindow != null)
                {
                    _toolbarWindow.Visibility = Visibility.Visible;
                    RepositionToolbar();
                }
                if (_isSelectingOcr && _ocrToolbarWindow != null)
                {
                    _ocrToolbarWindow.Visibility = Visibility.Visible;
                    RepositionToolbar();
                }
            }
        }

        public void RefreshAppearance() => UpdateRimVisual();

        public void CloseWithoutArchive()
        {
            _suppressArchive = true;
            Close();
        }

        private static bool HasAnyTransparentPixel(Bitmap bmp)
        {
            if (bmp == null) return false;
            try
            {
                var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
                var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                try
                {
                    int w = bmp.Width;
                    int h = bmp.Height;
                    int stride = Math.Abs(data.Stride);
                    int stepX = Math.Max(1, w / 32);
                    int stepY = Math.Max(1, h / 32);
                    var row = new byte[stride];
                    for (int y = 0; y < h; y += stepY)
                    {
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * stride), row, 0, stride);
                        for (int x = 0; x < w; x += stepX)
                        {
                            if (row[x * 4 + 3] < 250) return true;
                        }
                        if (row[(w - 1) * 4 + 3] < 250) return true;
                    }
                    // Always check bottom corners too
                    Marshal.Copy(IntPtr.Add(data.Scan0, (h - 1) * stride), row, 0, stride);
                    if (row[3] < 250 || row[(w - 1) * 4 + 3] < 250) return true;
                }
                finally
                {
                    bmp.UnlockBits(data);
                }
            }
            catch
            {
                // Non-critical check
            }
            return false;
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                int exStyle = GetWindowLong(hwnd, GwlExStyle);
                SetWindowLong(hwnd, GwlExStyle, exStyle | WsExToolWindow);
            }
        }

        private static double GetMonitorDpiScaleAt(int screenX, int screenY)
        {
            try
            {
                var hMon = MonitorFromPoint(new POINT { X = screenX, Y = screenY }, MonitorDefaultToNearest);
                if (hMon != IntPtr.Zero && GetDpiForMonitor(hMon, 0, out uint dpiX, out _) == 0 && dpiX >= 96)
                {
                    return dpiX / 96.0;
                }
            }
            catch
            {
                // Fallback to 1.0
            }
            return 1.0;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;

            if (_hasExplicitBounds)
            {
                ApplyZoomLayout(preserveCenter: false);
                Left = _initialLeft;
                Top = _initialTop;
            }
            else if (!_initialScreenRect.IsEmpty)
            {
                // Pin right in-place over the exact captured region in physical screen pixels (mixed-DPI & negative-coord safe!)
                _zoom = 1.0;
                int centerX = _initialScreenRect.X + _initialScreenRect.Width / 2;
                int centerY = _initialScreenRect.Y + _initialScreenRect.Height / 2;
                double monScale = GetMonitorDpiScaleAt(centerX, centerY);
                int padPx = (int)Math.Round(ShadowPad * monScale);
                int px = _initialScreenRect.X - padPx;
                int py = _initialScreenRect.Y - padPx;
                int pw = _pixelWidth + padPx * 2;
                int ph = _pixelHeight + padPx * 2;

                if (hwnd != IntPtr.Zero)
                {
                    // Set twice to handle cross-monitor DPI transitions cleanly
                    SetWindowPos(hwnd, IntPtr.Zero, px, py, pw, ph, SwpNoZOrder | SwpNoActivate);
                    SetWindowPos(hwnd, IntPtr.Zero, px, py, pw, ph, SwpNoZOrder | SwpNoActivate);
                }
                else
                {
                    Left = px / monScale;
                    Top = py / monScale;
                    Width = pw / monScale;
                    Height = ph / monScale;
                }
                RenderOptions.SetBitmapScalingMode(BaseImage, BitmapScalingMode.NearestNeighbor);
                AnnotationHost.DisplayScale = Math.Max(0.25, _zoom / monScale);
            }
            else
            {
                // Pin from clipboard: fit comfortably on active monitor in exact physical pixels (mixed-DPI safe!)
                var cursor = System.Windows.Forms.Cursor.Position;
                var work = Screen.FromPoint(cursor).WorkingArea;
                double monScale = GetMonitorDpiScaleAt(cursor.X, cursor.Y);
                double maxW = work.Width * 0.82;
                double maxH = work.Height * 0.82;
                double fit = Math.Min(1.0, Math.Min(maxW / _pixelWidth, maxH / _pixelHeight));
                _zoom = Math.Max(MinZoom, fit);

                int padPx = (int)Math.Round(ShadowPad * monScale);
                int pw = Math.Max(1, (int)Math.Round(_pixelWidth * _zoom)) + padPx * 2;
                int ph = Math.Max(1, (int)Math.Round(_pixelHeight * _zoom)) + padPx * 2;
                int px = work.Left + (work.Width - pw) / 2;
                int py = work.Top + (work.Height - ph) / 2;

                if (hwnd != IntPtr.Zero)
                {
                    SetWindowPos(hwnd, IntPtr.Zero, px, py, pw, ph, SwpNoZOrder | SwpNoActivate);
                    SetWindowPos(hwnd, IntPtr.Zero, px, py, pw, ph, SwpNoZOrder | SwpNoActivate);
                }
                else
                {
                    Left = px / monScale;
                    Top = py / monScale;
                    Width = pw / monScale;
                    Height = ph / monScale;
                }
                UpdateBitmapSampling();
                AnnotationHost.DisplayScale = Math.Max(0.25, _zoom / monScale);
            }

            UpdateRimVisual();
            PlayEntranceReveal();
            Activate();
        }

        private void PlayEntranceReveal()
        {
            if (!SystemParameters.ClientAreaAnimation)
            {
                return;
            }

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(130);
            PinScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, 1.0, dur) { EasingFunction = ease });
            PinScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96, 1.0, dur) { EasingFunction = ease });
            OuterGrid.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, dur) { EasingFunction = ease });
        }

        private void ShowMicroHud(string text, bool immediate = false)
        {
            if (MicroHudText.Text != text) MicroHudText.Text = text;
            if (immediate)
            {
                MicroHud.BeginAnimation(OpacityProperty, null);
                MicroHud.Opacity = 1.0;
            }
            else if (_microHudTimer?.IsEnabled == true)
            {
                _microHudTimer.Stop();
                _microHudTimer.Start();
                return;
            }
            else if (SystemParameters.ClientAreaAnimation)
            {
                MicroHud.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(90)));
            }
            else
            {
                MicroHud.BeginAnimation(OpacityProperty, null);
                MicroHud.Opacity = 1.0;
            }

            if (_microHudTimer == null)
            {
                _microHudTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(680) };
                _microHudTimer.Tick += (_, _) =>
                {
                    _microHudTimer.Stop();
                    if (SystemParameters.ClientAreaAnimation)
                    {
                        MicroHud.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(180)));
                    }
                    else
                    {
                        MicroHud.Opacity = 0.0;
                    }
                };
            }
            _microHudTimer.Stop();
            _microHudTimer.Start();
        }

        internal void Rotate90Clockwise()
        {
            if (_cleanBaseBitmap == null) return;
            CancelZoomSessionImmediate();
            _zoomProxy.InvalidateSource();
            if (_isSelectingOcr)
            {
                ExitOcrSelectMode();
            }
            _cachedOcrLines = null;
            AnnotationHost.CommitInlineText();

            int oldH = _pixelHeight;
            _cleanBaseBitmap.RotateFlip(RotateFlipType.Rotate90FlipNone);
            _pixelWidth = Math.Max(1, _cleanBaseBitmap.Width);
            _pixelHeight = Math.Max(1, _cleanBaseBitmap.Height);
            _baseSource = AnnotationRenderer.ConvertBitmapToBitmapSource(_cleanBaseBitmap);

            // Transform all live vector annotations 90° CW: (x, y) -> (oldH - y, x)
            var rotatedItems = AnnotationHost.CloneItems();
            foreach (var item in rotatedItems)
            {
                item.Start = RotatePointCw(item.Start, oldH);
                item.End = RotatePointCw(item.End, oldH);
                if (item.Points != null)
                {
                    for (int i = 0; i < item.Points.Count; i++)
                    {
                        item.Points[i] = RotatePointCw(item.Points[i], oldH);
                    }
                }
            }

            ImageStage.Width = _pixelWidth;
            ImageStage.Height = _pixelHeight;
            BaseImage.Source = _baseSource;
            AnnotationHost.Width = _pixelWidth;
            AnnotationHost.Height = _pixelHeight;
            AnnotationHost.SourceBitmap = _baseSource;
            AnnotationHost.LoadItems(rotatedItems);

            ApplyZoomLayout(preserveCenter: true);
            ShowMicroHud("旋转 90°");
        }

        private static System.Windows.Point RotatePointCw(System.Windows.Point pt, int oldHeight)
        {
            return new System.Windows.Point(oldHeight - pt.Y, pt.X);
        }

        private void SetShadowVisible(bool visible)
        {
            _showShadow = visible;
            ShadowLayer.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnClosed(object sender, EventArgs e)
        {
            if (ReferenceEquals(_activeOcrPinInstance, this))
            {
                _activeOcrPinInstance = null;
            }
            _microHudTimer?.Stop();
            _zoomTrimTimer?.Stop();
            CancelZoomSessionImmediate();
            _zoomProxy.Dispose();
            CloseToolbarWindow();
            CloseOcrToolbarWindow();
            PinManager.Unregister(this);

            if (!_suppressArchive && _cleanBaseBitmap != null)
            {
                AnnotationHost.CommitInlineText();
                var archivedBmp = _cleanBaseBitmap;
                _cleanBaseBitmap = null;
                PinManager.ArchiveClosed(new ClosedPinRecord
                {
                    IsText = false,
                    CleanBaseBitmap = archivedBmp,
                    Annotations = AnnotationHost.CloneItems(),
                    Zoom = _zoom,
                    Opacity = _pinOpacity,
                    Left = Left,
                    Top = Top,
                    Width = Width,
                    Height = Height,
                    Topmost = Topmost
                });
            }
            else
            {
                _cleanBaseBitmap?.Dispose();
                _cleanBaseBitmap = null;
            }
        }

        private void ApplyZoomLayout(bool preserveCenter, System.Windows.Point? screenAnchor = null, Vector direction = default)
        {
            PositionZoomWindow(_zoom, preserveCenter, screenAnchor, direction);
            UpdateZoomVisuals();
            RepositionToolbar();
        }

        private System.Windows.Size GetZoomedImageSize(double zoom)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            return new System.Windows.Size(
                Math.Max(1, Math.Round(_pixelWidth * zoom)) / dpi.DpiScaleX,
                Math.Max(1, Math.Round(_pixelHeight * zoom)) / dpi.DpiScaleY);
        }

        private void ComputeZoomPhysicalRect(
            double zoom,
            bool preserveCenter,
            System.Windows.Point? screenAnchorPx,
            Vector direction,
            out int winX,
            out int winY,
            out int imgW,
            out int imgH,
            out int padPx,
            out double scaleX,
            out double scaleY)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            scaleX = Math.Max(0.5, dpi.DpiScaleX);
            scaleY = Math.Max(0.5, dpi.DpiScaleY);
            padPx = (int)Math.Round(ShadowPad * scaleX);
            imgW = Math.Max(1, (int)Math.Round(_pixelWidth * zoom));
            imgH = Math.Max(1, (int)Math.Round(_pixelHeight * zoom));
            int winW = imgW + padPx * 2;
            int winH = imgH + padPx * 2;

            double curL = double.IsNaN(Left) ? 100.0 * scaleX : Left * scaleX;
            double curT = double.IsNaN(Top) ? 100.0 * scaleY : Top * scaleY;
            double curW = (double.IsNaN(Width) || Width <= 0 ? ActualWidth : Width) * scaleX;
            double curH = (double.IsNaN(Height) || Height <= 0 ? ActualHeight : Height) * scaleY;

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero && IsLoaded && GetWindowRect(hwnd, out var rc) && rc.Right > rc.Left && rc.Bottom > rc.Top)
            {
                curL = rc.Left;
                curT = rc.Top;
                curW = rc.Right - rc.Left;
                curH = rc.Bottom - rc.Top;
            }

            double newL = curL;
            double newT = curT;
            if (screenAnchorPx.HasValue)
            {
                newL = screenAnchorPx.Value.X - winW * (1.0 - direction.X) * 0.5;
                newT = screenAnchorPx.Value.Y - winH * (1.0 - direction.Y) * 0.5;
            }
            else if (preserveCenter && curW > 0 && curH > 0)
            {
                newL = curL + curW * 0.5 - winW * 0.5;
                newT = curT + curH * 0.5 - winH * 0.5;
            }

            var desktop = System.Windows.Forms.SystemInformation.VirtualScreen;
            double visibleW = Math.Min(48.0 * scaleX, winW);
            double visibleH = Math.Min(48.0 * scaleY, winH);
            newL = Math.Max(desktop.Left - winW + visibleW, Math.Min(desktop.Right - visibleW, newL));
            newT = Math.Max(desktop.Top - winH + visibleH, Math.Min(desktop.Bottom - visibleH, newT));

            winX = (int)Math.Round(newL);
            winY = (int)Math.Round(newT);
        }

        private void PositionZoomWindow(double zoom, bool preserveCenter, System.Windows.Point? screenAnchor, Vector direction = default)
        {
            ComputeZoomPhysicalRect(zoom, preserveCenter, screenAnchor, direction,
                out int winX, out int winY, out int imgW, out int imgH, out int padPx, out double scaleX, out double scaleY);
            int winW = imgW + padPx * 2;
            int winH = imgH + padPx * 2;

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero && IsLoaded)
            {
                // Single atomic Win32 move+resize prevents 4x WPF layered redraws
                SetWindowPos(hwnd, IntPtr.Zero, winX, winY, winW, winH, SwpNoZOrder | SwpNoActivate);
            }
            else
            {
                Width = winW / scaleX;
                Height = winH / scaleY;
                Left = winX / scaleX;
                Top = winY / scaleY;
            }
        }

        private void UpdateBitmapSampling()
        {
            // At fractional scales nearest-neighbor makes individual text strokes jump between pixels.
            var mode = _zoom < 1 ? BitmapScalingMode.HighQuality : BitmapScalingMode.Linear;
            if (_zoom >= 1 && Math.Abs(_zoom - Math.Round(_zoom)) < 0.000001)
            {
                mode = BitmapScalingMode.NearestNeighbor;
            }
            RenderOptions.SetBitmapScalingMode(BaseImage, mode);
        }

        private void UpdateZoomVisuals()
        {
            UpdateBitmapSampling();
            AnnotationHost.DisplayScale = Math.Max(0.25, _zoom / VisualTreeHelper.GetDpi(this).DpiScaleX);
            if (_isSelectingOcr)
            {
                RedrawPinOcrOverlay();
            }
        }

        private void UpdateRimVisual()
        {
            ResizeHandles.Visibility = _isClickThrough || _isAnnotating || _isSelectingOcr
                ? Visibility.Collapsed : Visibility.Visible;
            if (_isClickThrough)
            {
                RimBorder.Visibility = Visibility.Collapsed;
                ClickThroughRim.Visibility = Visibility.Visible;
                return;
            }

            ClickThroughRim.Visibility = Visibility.Collapsed;
            RimBorder.Visibility = Visibility.Visible;
            if (_isSelectingOcr)
            {
                RimBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0xE0, 0x3C, 0xB3, 0x71));
            }
            else if (_isAnnotating)
            {
                RimBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0xDC, 0xFF, 0xFF, 0xFF));
            }
            else if (IsMouseOver || IsActive)
            {
                RimBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF));
            }
            else
            {
                RimBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(0x3C, 0xFF, 0xFF, 0xFF));
            }
        }

        #region Secondary Vector Annotation Mode

        private void ToggleAnnotationMode()
        {
            if (_isAnnotating)
            {
                ExitAnnotationMode();
            }
            else
            {
                EnterAnnotationMode();
            }
        }

        private void EnterAnnotationMode()
        {
            if (_isAnnotating) return;
            if (_isSelectingOcr)
            {
                ExitOcrSelectMode();
            }
            if (_isClickThrough)
            {
                SetClickThrough(false);
            }

            _isAnnotating = true;
            AnnotationHost.IsHitTestVisible = true;
            AnnotationHost.ActiveTool = AnnotationToolKind.Select;
            UpdateRimVisual();

            _toolbarWindow = new PinToolbarWindow(AnnotationHost)
            {
                Owner = this,
                Topmost = Topmost
            };
            _toolbarWindow.FloatingToolbar.CopyRequested += ExitAnnotationMode;
            _toolbarWindow.FloatingToolbar.SaveRequested += SaveMergedToFile;
            _toolbarWindow.FloatingToolbar.OcrRequested += EnterOcrSelectMode;
            _toolbarWindow.FloatingToolbar.CancelRequested += ExitAnnotationMode;
            _toolbarWindow.FloatingToolbar.LayoutMetricsChanged += () =>
            {
                _ = Dispatcher.BeginInvoke(new Action(RepositionToolbar), System.Windows.Threading.DispatcherPriority.Loaded);
            };
            _toolbarWindow.Show();
            RepositionToolbar();
            CinemaOsdWindow.ShowMessage("已进入贴图标注模式 · 空格完成");
        }

        private void ExitAnnotationMode()
        {
            if (!_isAnnotating) return;
            AnnotationHost.CommitInlineText();
            AnnotationHost.ClearSelection();
            AnnotationHost.ActiveTool = AnnotationToolKind.Select;
            AnnotationHost.IsHitTestVisible = false;
            _isAnnotating = false;
            _cachedOcrLines = null;

            CloseToolbarWindow();
            UpdateRimVisual();
        }

        private void CloseToolbarWindow()
        {
            if (_toolbarWindow != null)
            {
                var w = _toolbarWindow;
                _toolbarWindow = null;
                try { w.Close(); } catch { }
            }
        }

        private void RepositionToolbar()
        {
            if (_toolbarWindow != null && _toolbarWindow.IsVisible)
            {
                _toolbarWindow.RepositionRelativeTo(this, ShadowPad);
            }
            if (_ocrToolbarWindow != null && _ocrToolbarWindow.IsVisible)
            {
                _ocrToolbarWindow.RepositionRelativeTo(this, ShadowPad);
            }
        }

        #endregion

        #region Mouse & Keyboard Interactions

        private void OnBorderDragStarted(object sender, DragStartedEventArgs e)
        {
            CancelZoomSessionImmediate();
            var handle = (Thumb)e.OriginalSource;
            _dragDirection = new Vector(Grid.GetColumn(handle) - 1, Grid.GetRow(handle) - 1);
            _dragStartZoom = _zoom;
            _dragPendingZoom = _zoom;
            _dragStartCursor = System.Windows.Forms.Cursor.Position;

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero && IsLoaded && GetWindowRect(hwnd, out var rc) && rc.Right > rc.Left && rc.Bottom > rc.Top)
            {
                _dragAnchorPx = new System.Windows.Point(
                    rc.Left + (rc.Right - rc.Left) * (1.0 - _dragDirection.X) * 0.5,
                    rc.Top + (rc.Bottom - rc.Top) * (1.0 - _dragDirection.Y) * 0.5);
            }
            else
            {
                _dragAnchorPx = PointToScreen(new System.Windows.Point(
                    ActualWidth * (1.0 - _dragDirection.X) * 0.5,
                    ActualHeight * (1.0 - _dragDirection.Y) * 0.5));
            }

            _isBorderDragging = true;
            _dragZoomDirty = false;
        }

        private void OnBorderDragDelta(object sender, DragDeltaEventArgs e)
        {
            var cursor = System.Windows.Forms.Cursor.Position;
            var movement = new Vector(cursor.X - _dragStartCursor.X, cursor.Y - _dragStartCursor.Y);
            // Project physical cursor travel onto the edge normal or the image diagonal.
            var axis = new Vector(_dragDirection.X * _pixelWidth, _dragDirection.Y * _pixelHeight);
            if (axis.LengthSquared <= 0) return;

            double nextZoom = Math.Max(MinZoom, Math.Min(MaxZoom, _dragStartZoom + (movement * axis) / axis.LengthSquared));
            if (!_zoomProxy.IsVisible)
            {
                if (Math.Abs(nextZoom - _zoom) < 0.0005) return;
                if (TryBeginZoomProxy(nextZoom, preserveCenter: false, screenAnchorPx: _dragAnchorPx, direction: _dragDirection, hudZoom: nextZoom))
                {
                    _zoom = nextZoom;
                    _dragPendingZoom = nextZoom;
                    _dragZoomDirty = false;
                    CompositionTarget.Rendering += OnZoomRenderTick;
                    return;
                }
                SetZoom(nextZoom, _dragAnchorPx);
                return;
            }

            _dragPendingZoom = nextZoom;
            _dragZoomDirty = true;
        }

        private void OnBorderDragCompleted(object sender, DragCompletedEventArgs e)
        {
            if (!_isBorderDragging) return;
            _isBorderDragging = false;
            if (_dragZoomDirty)
            {
                _zoom = _dragPendingZoom;
                _dragZoomDirty = false;
            }
            if (_zoomProxy.IsVisible)
            {
                BeginZoomHandoff(preserveCenter: false, screenAnchorPx: _dragAnchorPx, direction: _dragDirection);
            }
        }

        private void OnPinPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_isWheelZooming || _zoomHandoffPending)
            {
                CancelZoomSessionImmediate();
            }
            if (!_isAnnotating && !_isSelectingOcr && e.ClickCount == 2)
            {
                e.Handled = true;
                Close();
                return;
            }

            if (!_isAnnotating || !AnnotationHost.IsEditingText)
            {
                return;
            }

            // Allow clicks inside the inline TextBox (moving caret / IME selection); commit when clicking anywhere else
            if (IsAncestorOfType<TextBox>(e.OriginalSource as DependencyObject))
            {
                return;
            }

            AnnotationHost.CommitInlineText();
            e.Handled = true;
        }

        private static bool IsAncestorOfType<T>(DependencyObject node) where T : DependencyObject
        {
            var cur = node;
            while (cur != null)
            {
                if (cur is T) return true;
                cur = VisualTreeHelper.GetParent(cur) ?? LogicalTreeHelper.GetParent(cur);
            }
            return false;
        }

        private void OnPinMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_isSelectingOcr)
            {
                return;
            }

            if (_isAnnotating)
            {
                // In annotation mode, AnnotationHost handles shapes; empty-space clicks in Select mode or Alt+drag still move the pin cleanly!
                if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0 || AnnotationHost.ActiveTool == AnnotationToolKind.Select)
                {
                    if (e.ButtonState == MouseButtonState.Pressed)
                    {
                        try { DragMove(); } catch { }
                    }
                }
                return;
            }

            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        }

        private void OnPinPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (ResizeHandles.IsMouseCaptureWithin) return;

            if (_isSelectingOcr)
            {
                HandleOcrProgressiveUndo();
                return;
            }

            if (_isAnnotating)
            {
                if (AnnotationHost.IsEditingText)
                {
                    AnnotationHost.CommitInlineText();
                    return;
                }
                if (AnnotationHost.SelectedItem != null)
                {
                    AnnotationHost.ClearSelection();
                    return;
                }
                if (AnnotationHost.ActiveTool != AnnotationToolKind.Select)
                {
                    AnnotationHost.ActiveTool = AnnotationToolKind.Select;
                    return;
                }
                ExitAnnotationMode();
                return;
            }

            ShowContextMenu();
        }

        private void OnPinMouseWheel(object sender, MouseWheelEventArgs e)
        {
            e.Handled = true;
            if (ResizeHandles.IsMouseCaptureWithin) return;
            bool ctrlDown = (GetAsyncKeyState(VkControl) & 0x8000) != 0 || (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (ctrlDown)
            {
                double delta = e.Delta > 0 ? 0.10 : -0.10;
                SetPinOpacity(_pinOpacity + delta);
                return;
            }

            if (e.Delta != 0)
            {
                StartWheelZoom(e.Delta / (double)Mouse.MouseWheelDeltaForOneLine);
            }
        }

        private uint GetCurrentRimArgb()
        {
            if (_isClickThrough) return 0x92FFFFFFu;
            if (_isSelectingOcr) return 0xE03CB371u;
            if (_isAnnotating) return 0xDCFFFFFFu;
            return (IsMouseOver || IsActive) ? 0x88FFFFFFu : 0x3CFFFFFFu;
        }

        private bool TryBeginZoomProxy(double initialZoom, bool preserveCenter, System.Windows.Point? screenAnchorPx, Vector direction, double hudZoom)
        {
            if (!IsVisible || !IsLoaded) return false;
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return false;

            ComputeZoomPhysicalRect(initialZoom, preserveCenter, screenAnchorPx, direction,
                out int winX, out int winY, out int imgW, out int imgH, out int padPx, out double scaleX, out _);
            if (!PinZoomProxy.CanRenderSize(imgW + padPx * 2, imgH + padPx * 2)) return false;

            _zoomTrimTimer?.Stop();
            CancelZoomHandoffOnly();

            if (!_zoomProxy.HasSource)
            {
                if (AnnotationHost.Items.Count > 0)
                {
                    using var merged = RenderCurrentMergedBitmap();
                    if (merged != null) _zoomProxy.SetSourceBitmap(merged);
                }
                else if (_cleanBaseBitmap != null)
                {
                    _zoomProxy.SetSourceBitmap(_cleanBaseBitmap);
                }
            }
            if (!_zoomProxy.HasSource) return false;

            string hud = $"{Math.Round(hudZoom * 100):0}%";
            bool ok = _zoomProxy.RenderFrame(hwnd, Topmost, winX, winY, imgW, imgH, padPx, _showShadow, _pinOpacity, scaleX, hud, GetCurrentRimArgb());
            if (ok)
            {
                OuterGrid.Visibility = Visibility.Hidden;
            }
            return ok;
        }

        private void StartWheelZoom(double wheelSteps)
        {
            double baseTarget = _isWheelZooming ? _wheelTargetZoom : _zoom;
            double rawTarget = baseTarget * Math.Pow(WheelZoomFactor, wheelSteps);
            // Clean magnetic snap to exact 100% (1:1 pixels) when crossing or landing near 1.0
            if ((baseTarget < 0.995 && rawTarget > 1.005) || (baseTarget > 1.005 && rawTarget < 0.995) || Math.Abs(rawTarget - 1.0) < 0.022)
            {
                rawTarget = 1.0;
            }
            double target = Math.Max(MinZoom, Math.Min(MaxZoom, rawTarget));
            if (Math.Abs(target - baseTarget) < 0.0005 && !_isWheelZooming) return;

            if (!IsVisible || !IsLoaded || !SystemParameters.ClientAreaAnimation)
            {
                SetZoom(target);
                return;
            }

            if (!_isWheelZooming)
            {
                // Anchor to exact physical window center so zooming stays rock-steady
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var rc) && rc.Right > rc.Left && rc.Bottom > rc.Top)
                {
                    _wheelCenterPx = new System.Windows.Point((rc.Left + rc.Right) * 0.5, (rc.Top + rc.Bottom) * 0.5);
                }
                else
                {
                    _wheelCenterPx = PointToScreen(new System.Windows.Point(ActualWidth * 0.5, ActualHeight * 0.5));
                }

                if (!TryBeginZoomProxy(_zoom, preserveCenter: true, screenAnchorPx: _wheelCenterPx, direction: default, hudZoom: target))
                {
                    SetZoom(target);
                    return;
                }

                _isWheelZooming = true;
                _zoomFrameClock.Restart();
                CompositionTarget.Rendering += OnZoomRenderTick;
            }

            _wheelTargetZoom = target;
        }

        private void OnZoomRenderTick(object sender, EventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero || !_zoomProxy.IsVisible)
            {
                CancelZoomSessionImmediate();
                return;
            }

            if (_isBorderDragging)
            {
                if (!_dragZoomDirty) return;
                _dragZoomDirty = false;
                _zoom = _dragPendingZoom;

                ComputeZoomPhysicalRect(_zoom, preserveCenter: false, screenAnchorPx: _dragAnchorPx, direction: _dragDirection,
                    out int dX, out int dY, out int dImgW, out int dImgH, out int dPad, out double dScale, out _);
                if (!PinZoomProxy.CanRenderSize(dImgW + dPad * 2, dImgH + dPad * 2) ||
                    !_zoomProxy.RenderFrame(hwnd, Topmost, dX, dY, dImgW, dImgH, dPad, _showShadow, _pinOpacity, dScale, $"{Math.Round(_zoom * 100):0}%", GetCurrentRimArgb()))
                {
                    CancelZoomSessionImmediate();
                    PositionZoomWindow(_zoom, false, _dragAnchorPx, _dragDirection);
                    UpdateZoomVisuals();
                    ShowMicroHud($"{Math.Round(_zoom * 100):0}%");
                }
                return;
            }

            if (!_isWheelZooming) return;

            double dtMs = Math.Max(1.0, Math.Min(40.0, _zoomFrameClock.Elapsed.TotalMilliseconds));
            _zoomFrameClock.Restart();

            // Log-space exponential spring-damper: C1-smooth velocity continuity across rapid wheel spins & refresh rates (60/120/144/240Hz)
            double k = 1.0 - Math.Exp(-dtMs / WheelZoomTauMs);
            double logCur = Math.Log(Math.Max(MinZoom, _zoom));
            double logTgt = Math.Log(Math.Max(MinZoom, _wheelTargetZoom));
            double nextZoom = Math.Exp(logCur + (logTgt - logCur) * k);

            bool settled = Math.Abs(nextZoom - _wheelTargetZoom) / Math.Max(0.01, _wheelTargetZoom) < 0.0012;
            _zoom = settled ? _wheelTargetZoom : nextZoom;

            ComputeZoomPhysicalRect(_zoom, preserveCenter: true, screenAnchorPx: _wheelCenterPx, direction: default,
                out int winX, out int winY, out int imgW, out int imgH, out int padPx, out double scaleX, out _);
            string hud = $"{Math.Round(_wheelTargetZoom * 100):0}%";

            if (!PinZoomProxy.CanRenderSize(imgW + padPx * 2, imgH + padPx * 2) ||
                !_zoomProxy.RenderFrame(hwnd, Topmost, winX, winY, imgW, imgH, padPx, _showShadow, _pinOpacity, scaleX, hud, GetCurrentRimArgb()))
            {
                _zoom = _wheelTargetZoom;
                CancelZoomSessionImmediate();
                ApplyZoomLayout(preserveCenter: true, screenAnchor: _wheelCenterPx);
                ShowMicroHud(hud);
                return;
            }

            if (settled)
            {
                BeginZoomHandoff(preserveCenter: true, screenAnchorPx: _wheelCenterPx, direction: default);
            }
        }

        private void BeginZoomHandoff(bool preserveCenter, System.Windows.Point? screenAnchorPx, Vector direction)
        {
            _isWheelZooming = false;
            _isBorderDragging = false;
            CompositionTarget.Rendering -= OnZoomRenderTick;
            _zoomFrameClock.Reset();

            ComputeZoomPhysicalRect(_zoom, preserveCenter, screenAnchorPx, direction,
                out _, out _, out int imgW, out int imgH, out _, out _, out _);

            // Make OuterGrid + final visuals ready BEFORE SetWindowPos so WPF's resize-paint pass commits
            // the full image in one shot underneath the still-visible atomic proxy (eliminates blank flash!)
            OuterGrid.Visibility = Visibility.Visible;
            UpdateZoomVisuals();
            ShowMicroHud($"{Math.Round(_zoom * 100):0}%", immediate: true);
            PositionZoomWindow(_zoom, preserveCenter, screenAnchorPx, direction);
            RepositionToolbar();

            // Wait for real wall-clock VSync frames + MIL layered-surface commit time scaled by pixel area
            // (ignores 0ms WPF catch-up burst ticks after SetWindowPos so proxy NEVER hides before DWM presents WPF!)
            _zoomHandoffPending = true;
            _zoomHandoffRealFrames = 0;
            _zoomHandoffLastTickMs = -100.0;
            _zoomHandoffLastRt = TimeSpan.MinValue;
            long pixels = (long)imgW * imgH;
            _zoomHandoffMinMs = Math.Min(120.0, 56.0 + pixels / 55000.0);
            _zoomHandoffClock.Restart();
            CompositionTarget.Rendering += OnZoomHandoffFrame;
        }

        private void OnZoomHandoffFrame(object sender, EventArgs e)
        {
            if (!_zoomHandoffPending)
            {
                CompositionTarget.Rendering -= OnZoomHandoffFrame;
                return;
            }

            double elapsedMs = _zoomHandoffClock.Elapsed.TotalMilliseconds;
            TimeSpan rt = (e as RenderingEventArgs)?.RenderingTime ?? TimeSpan.Zero;
            if (rt != _zoomHandoffLastRt && (elapsedMs - _zoomHandoffLastTickMs) >= 6.0)
            {
                _zoomHandoffLastRt = rt;
                _zoomHandoffLastTickMs = elapsedMs;
                _zoomHandoffRealFrames++;
            }

            if (_zoomHandoffRealFrames < 3 || elapsedMs < _zoomHandoffMinMs)
            {
                return;
            }

            CancelZoomHandoffOnly();
            _zoomProxy.Hide();
            ScheduleZoomMemoryTrim();
        }

        private void CancelZoomHandoffOnly()
        {
            if (!_zoomHandoffPending) return;
            _zoomHandoffPending = false;
            _zoomHandoffClock.Reset();
            CompositionTarget.Rendering -= OnZoomHandoffFrame;
        }

        private void ScheduleZoomMemoryTrim()
        {
            if (_zoomTrimTimer == null)
            {
                _zoomTrimTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                _zoomTrimTimer.Tick += (_, _) =>
                {
                    _zoomTrimTimer.Stop();
                    if (!_isWheelZooming && !_isBorderDragging && !_zoomHandoffPending)
                    {
                        _zoomProxy.TrimMemory();
                    }
                };
            }
            _zoomTrimTimer.Stop();
            _zoomTrimTimer.Start();
        }

        private void CancelZoomSessionImmediate()
        {
            bool wasActive = _isWheelZooming || _isBorderDragging;
            bool wasWheel = _isWheelZooming;
            bool wasDrag = _isBorderDragging;
            _isWheelZooming = false;
            _isBorderDragging = false;
            _dragZoomDirty = false;
            CompositionTarget.Rendering -= OnZoomRenderTick;
            _zoomFrameClock.Reset();
            CancelZoomHandoffOnly();

            if (wasActive && IsLoaded)
            {
                if (wasWheel)
                {
                    PositionZoomWindow(_zoom, preserveCenter: true, screenAnchor: _wheelCenterPx);
                }
                else if (wasDrag)
                {
                    PositionZoomWindow(_zoom, preserveCenter: false, screenAnchor: _dragAnchorPx, direction: _dragDirection);
                }
                OuterGrid.Visibility = Visibility.Visible;
                UpdateZoomVisuals();
                RepositionToolbar();
            }
            else if (OuterGrid.Visibility != Visibility.Visible)
            {
                OuterGrid.Visibility = Visibility.Visible;
            }

            _zoomProxy.Hide();
            if (wasActive)
            {
                ScheduleZoomMemoryTrim();
            }
        }

        private void SetZoom(double newZoom, System.Windows.Point? dragAnchor = null)
        {
            CancelZoomSessionImmediate();
            double clamped = Math.Max(MinZoom, Math.Min(MaxZoom, newZoom));
            if (clamped == _zoom) return;
            _zoom = clamped;
            ApplyZoomLayout(preserveCenter: true, screenAnchor: dragAnchor, direction: _dragDirection);
            ShowMicroHud($"{Math.Round(_zoom * 100):0}%");
        }

        private void SetPinOpacity(double newOpacity)
        {
            double clamped = Math.Max(MinOpacity, Math.Min(1.0, Math.Round(newOpacity, 2)));
            if (Math.Abs(clamped - _pinOpacity) < 0.005) return;
            _pinOpacity = clamped;
            ApplyOpacityVisuals();
            ShowMicroHud($"不透明度 {Math.Round(_pinOpacity * 100):0}%");
        }

        private void ApplyOpacityVisuals()
        {
            // Keep Window.Opacity = 1.0 so ContentHost (#02 hit floor) never passes clicks/wheel through at low opacity
            StageViewbox.Opacity = _pinOpacity;
            RimBorder.Opacity = _pinOpacity;
            ClickThroughRim.Opacity = _pinOpacity;
            ShadowLayer.Opacity = _pinOpacity;
        }

        private void OnPinPreviewKeyUp(object sender, KeyEventArgs e)
        {
            if (_isSelectingOcr && _isDraggingOcrRect && (e.Key == Key.LeftShift || e.Key == Key.RightShift))
            {
                RedrawPinOcrOverlay();
            }
        }

        private void OnPinPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (ResizeHandles.IsMouseCaptureWithin && e.Key != Key.Escape)
            {
                e.Handled = true;
                return;
            }
            if (_isAnnotating && AnnotationHost.IsEditingText)
            {
                return;
            }

            if (_isSelectingOcr && _isDraggingOcrRect && (e.Key == Key.LeftShift || e.Key == Key.RightShift))
            {
                RedrawPinOcrOverlay();
                return;
            }

            var mods = Keyboard.Modifiers;
            bool ctrl = (mods & ModifierKeys.Control) != 0;
            bool shift = (mods & ModifierKeys.Shift) != 0;

            if (ctrl)
            {
                switch (e.Key)
                {
                    case Key.A when _isSelectingOcr:
                        _ocrModel.ToggleSelectAll();
                        e.Handled = true;
                        return;
                    case Key.C:
                        if (_isSelectingOcr)
                        {
                            ConfirmPinOcrCopy(null);
                        }
                        else
                        {
                            CopyMergedToClipboard();
                        }
                        e.Handled = true;
                        return;
                    case Key.S:
                        SaveMergedToFile();
                        e.Handled = true;
                        return;
                    case Key.Z when _isAnnotating:
                        if (shift) AnnotationHost.Redo();
                        else AnnotationHost.Undo();
                        e.Handled = true;
                        return;
                    case Key.Y when _isAnnotating:
                        AnnotationHost.Redo();
                        e.Handled = true;
                        return;
                    case Key.D0:
                    case Key.NumPad0:
                        SetZoom(1.0);
                        e.Handled = true;
                        return;
                    case Key.T when !shift:
                        SetClickThrough(!_isClickThrough);
                        CinemaOsdWindow.ShowMessage(_isClickThrough ? "已开启鼠标穿透 · Alt+F3 恢复" : "已解除鼠标穿透");
                        e.Handled = true;
                        return;
                }
            }

            if (mods == ModifierKeys.None)
            {
                switch (e.Key)
                {
                    case Key.Space:
                        ToggleAnnotationMode();
                        e.Handled = true;
                        return;

                    case Key.Escape:
                        if (_isSelectingOcr)
                        {
                            HandleOcrProgressiveUndo();
                        }
                        else if (_isAnnotating)
                        {
                            if (AnnotationHost.SelectedItem != null)
                            {
                                AnnotationHost.ClearSelection();
                            }
                            else if (AnnotationHost.ActiveTool != AnnotationToolKind.Select)
                            {
                                AnnotationHost.ActiveTool = AnnotationToolKind.Select;
                            }
                            else
                            {
                                ExitAnnotationMode();
                            }
                        }
                        else
                        {
                            Close();
                        }
                        e.Handled = true;
                        return;

                    case Key.Enter when _isSelectingOcr:
                        ConfirmPinOcrCopy(null);
                        e.Handled = true;
                        return;

                    case Key.E when _isSelectingOcr:
                        TogglePinOcrEditor();
                        e.Handled = true;
                        return;

                    case Key.F3 when _isSelectingOcr:
                        ConfirmPinOcrPinText(null);
                        e.Handled = true;
                        return;

                    case Key.Enter when _isAnnotating:
                        ExitAnnotationMode();
                        e.Handled = true;
                        return;

                    case Key.Delete when _isAnnotating:
                    case Key.Back when _isAnnotating:
                        AnnotationHost.DeleteSelected();
                        e.Handled = true;
                        return;

                    case Key.D1 when !_isAnnotating && !_isSelectingOcr:
                    case Key.NumPad1 when !_isAnnotating && !_isSelectingOcr:
                        SetZoom(1.0);
                        e.Handled = true;
                        return;

                    case Key.R when !_isAnnotating && !_isSelectingOcr:
                        Rotate90Clockwise();
                        e.Handled = true;
                        return;

                    case Key.T when _isSelectingOcr:
                        ExitOcrSelectMode();
                        e.Handled = true;
                        return;

                    case Key.T when !_isAnnotating:
                        EnterOcrSelectMode();
                        e.Handled = true;
                        return;

                    // Quick tool keys 1..8 when annotating
                    case Key.D1 when _isAnnotating: ToggleAnnotationTool(AnnotationToolKind.Rectangle); e.Handled = true; return;
                    case Key.D2 when _isAnnotating: ToggleAnnotationTool(AnnotationToolKind.Ellipse); e.Handled = true; return;
                    case Key.D3 when _isAnnotating: ToggleAnnotationTool(AnnotationToolKind.Arrow); e.Handled = true; return;
                    case Key.D4 when _isAnnotating: ToggleAnnotationTool(AnnotationToolKind.Line); e.Handled = true; return;
                    case Key.D5 when _isAnnotating: ToggleAnnotationTool(AnnotationToolKind.Freehand); e.Handled = true; return;
                    case Key.D6 when _isAnnotating: ToggleAnnotationTool(AnnotationToolKind.Obfuscate); e.Handled = true; return;
                    case Key.D7 when _isAnnotating: ToggleAnnotationTool(AnnotationToolKind.Text); e.Handled = true; return;
                    case Key.D8 when _isAnnotating: ToggleAnnotationTool(AnnotationToolKind.StepNumber); e.Handled = true; return;
                }
            }
        }

        private void ToggleAnnotationTool(AnnotationToolKind tool)
        {
            AnnotationHost.ActiveTool = AnnotationHost.ActiveTool == tool ? AnnotationToolKind.Select : tool;
        }

        #endregion

        #region Export & Context Menu

        private Bitmap RenderCurrentMergedBitmap()
        {
            AnnotationHost.CommitInlineText();
            var items = AnnotationHost.CloneItems();
            return AnnotationRenderer.RenderMergedBitmap(_cleanBaseBitmap, items);
        }

        private void CopyMergedToClipboard()
        {
            CopyMergedToClipboardAsync().FireAndLog("Copy pinned image to clipboard", Log);
        }

        private async System.Threading.Tasks.Task CopyMergedToClipboardAsync()
        {
            Bitmap merged = null;
            try
            {
                merged = RenderCurrentMergedBitmap();
                if (merged == null) return;
                int w = merged.Width;
                int h = merged.Height;
                var ownedBitmap = merged;
                merged = null; // Ownership transfers to ClipboardContent

#pragma warning disable RS0030 // R10: offload PNG+DIB clipboard encoding & Win32 write off the UI thread so Ctrl+C on large pins never stalls
                await System.Threading.Tasks.Task.Run(async () =>
                {
                    using var content = ClipboardHelper.CreateContentOwningImage(ownedBitmap);
                    if (content != null && content.HasData)
                    {
                        await ClipboardHelper.SetClipboardDataAsync(content.Contents).ConfigureAwait(false);
                    }
                }).ConfigureAwait(false);
#pragma warning restore RS0030

                CinemaOsdWindow.ShowMessage($"已复制贴图至剪贴板 · {w} × {h}");
            }
            catch (Exception ex)
            {
                merged?.Dispose();
                Log.Error("Failed to copy pinned image", ex);
                CinemaOsdWindow.ShowMessage("复制贴图失败", isError: true);
            }
        }

        private void SaveMergedToFile()
        {
            try
            {
                string initialDir = CoreConfig.GetOutputDirectory(Greenshot.Base.Expressions.VariableScope.Empty, out _);
                if (string.IsNullOrWhiteSpace(initialDir) || !Directory.Exists(initialDir))
                {
                    initialDir = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                }

                bool preferJpg = string.Equals(CoreConfig.OutputFileFormat, "jpg", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(CoreConfig.OutputFileFormat, "jpeg", StringComparison.OrdinalIgnoreCase);

                var dlg = new SaveFileDialog
                {
                    Title = "保存贴图",
                    InitialDirectory = initialDir,
                    FileName = $"LumeShot_{DateTime.Now:yyyyMMdd_HHmmss}.{(preferJpg ? "jpg" : "png")}",
                    Filter = "PNG 图片 (*.png)|*.png|JPEG 图片 (*.jpg;*.jpeg)|*.jpg;*.jpeg|BMP 位图 (*.bmp)|*.bmp",
                    FilterIndex = preferJpg ? 2 : 1,
                    DefaultExt = preferJpg ? ".jpg" : ".png"
                };

                if (dlg.ShowDialog(this) != true)
                {
                    return;
                }

                using var merged = RenderCurrentMergedBitmap();
                if (merged == null) return;

                string ext = Path.GetExtension(dlg.FileName)?.ToLowerInvariant();
                ImageFormat fmt = ext switch
                {
                    ".jpg" or ".jpeg" => ImageFormat.Jpeg,
                    ".bmp" => ImageFormat.Bmp,
                    _ => ImageFormat.Png
                };
                merged.Save(dlg.FileName, fmt);
                CinemaOsdWindow.ShowMessage($"已保存 · {Path.GetFileName(dlg.FileName)}");
            }
            catch (Exception ex)
            {
                Log.Error("Failed to save pinned image", ex);
                CinemaOsdWindow.ShowMessage("保存贴图失败", isError: true);
            }
        }

        private static ImagePinWindow _activeOcrPinInstance;

        internal static bool TryTriggerActiveOcrPinText()
        {
            var inst = _activeOcrPinInstance;
            if (inst == null || !inst._isSelectingOcr)
            {
                return false;
            }
            inst.ConfirmPinOcrPinText(null);
            return true;
        }

        internal OcrSelectionModel OcrModel => _ocrModel;

        internal PinOcrToolbarWindow OcrToolbarWindow => _ocrToolbarWindow;

        internal void EnterOcrSelectMode()
        {
            if (_isSelectingOcr) return;
            if (_isAnnotating)
            {
                ExitAnnotationMode();
            }
            if (_isClickThrough)
            {
                SetClickThrough(false);
            }

            _isSelectingOcr = true;
            _activeOcrPinInstance = this;
            _isDraggingOcrRect = false;
            _ocrDoubleClickHandled = false;
            _hoveredOcrLine = null;
            _ocrDragAnchorLine = null;
            _ocrSelectionRect = System.Windows.Rect.Empty;
            int sessionId = ++_ocrSessionId;

            OcrSelectOverlay.Width = _pixelWidth;
            OcrSelectOverlay.Height = _pixelHeight;
            OcrSelectOverlay.Visibility = Visibility.Visible;
            OcrSelectOverlay.IsHitTestVisible = true;
            OcrSelectOverlay.Cursor = Cursors.Cross;

            UpdateRimVisual();
            ShowOcrToolbarWindow();
            Activate();

            if (_cachedOcrLines != null)
            {
                OnPinOcrLinesReady(_cachedOcrLines, sessionId);
            }
            else
            {
                OcrBoxesLayer.Clear();
                _ocrToolbarWindow?.ActionToolbar.SetRecognizingState();
                RepositionToolbar();
                _pendingOcrTask = RecognizePinLinesCoreAsync(sessionId);
                _pendingOcrTask.FireAndLog("Recognize pinned image OCR lines", Log);
            }
        }

        internal Task<List<IOcrLineFeature>> PendingOcrTask => _pendingOcrTask ?? Task.FromResult(_cachedOcrLines ?? new List<IOcrLineFeature>());

        internal void ExitOcrSelectMode()
        {
            if (!_isSelectingOcr) return;
            _isSelectingOcr = false;
            if (ReferenceEquals(_activeOcrPinInstance, this))
            {
                _activeOcrPinInstance = null;
            }
            _isDraggingOcrRect = false;
            _ocrDoubleClickHandled = false;
            _hoveredOcrLine = null;
            _ocrDragAnchorLine = null;
            _ocrSelectionRect = System.Windows.Rect.Empty;
            _ocrSessionId++;
            _ocrModel.ClearSelection();
            if (OcrSelectOverlay.IsMouseCaptured)
            {
                OcrSelectOverlay.ReleaseMouseCapture();
            }
            OcrSelectOverlay.Visibility = Visibility.Collapsed;
            OcrSelectOverlay.IsHitTestVisible = false;
            OcrBoxesLayer.Clear();
            CloseOcrToolbarWindow();
            UpdateRimVisual();
        }

        private void ShowOcrToolbarWindow()
        {
            CloseOcrToolbarWindow();
            var win = new PinOcrToolbarWindow
            {
                Owner = this,
                Topmost = Topmost
            };
            var tb = win.ActionToolbar;
            tb.SelectAllRequested += () => _ocrModel.ToggleSelectAll();
            tb.EditToggleRequested += TogglePinOcrEditor;
            tb.EditorStateChanged += open =>
            {
                if (_ocrToolbarWindow != win) return;
                win.SetNoActivate(!open);
                if (open)
                {
                    win.Activate();
                }
                else if (_isSelectingOcr)
                {
                    Activate();
                }
            };
            tb.CopyRequested += ConfirmPinOcrCopy;
            tb.PinTextRequested += ConfirmPinOcrPinText;
            tb.CloseRequested += ExitOcrSelectMode;
            tb.LayoutMetricsChanged += () =>
            {
                _ = Dispatcher.BeginInvoke(new Action(RepositionToolbar), DispatcherPriority.Loaded);
            };
            _ocrToolbarWindow = win;
            win.Show();
            RepositionToolbar();
            tb.PlayRevealAnimation();
        }

        private void CloseOcrToolbarWindow()
        {
            if (_ocrToolbarWindow != null)
            {
                var w = _ocrToolbarWindow;
                _ocrToolbarWindow = null;
                try { w.Close(); } catch { }
            }
        }

        private void HandleOcrProgressiveUndo()
        {
            if (_ocrToolbarWindow?.ActionToolbar.IsEditorOpen == true)
            {
                _ocrToolbarWindow.ActionToolbar.CloseEditor();
                return;
            }
            if (_ocrModel.HasSelection)
            {
                _ocrModel.ClearSelection();
                return;
            }
            ExitOcrSelectMode();
        }

        private void TogglePinOcrEditor()
        {
            var tb = _ocrToolbarWindow?.ActionToolbar;
            if (tb == null || _ocrModel.LineCount == 0) return;

            if (tb.IsEditorOpen)
            {
                tb.CloseEditor();
            }
            else
            {
                string initialText = _ocrModel.BuildSelectedText(fallbackToAllIfEmpty: true);
                tb.OpenEditor(initialText);
            }
        }

        private void OnPinOcrSelectionChanged()
        {
            if (!_isSelectingOcr) return;
            var tb = _ocrToolbarWindow?.ActionToolbar;
            if (tb != null)
            {
                tb.UpdateFromModel(_ocrModel);
                if (tb.IsEditorOpen)
                {
                    tb.SyncEditorTextIfOpen(_ocrModel.BuildSelectedText(fallbackToAllIfEmpty: true));
                }
                _ = Dispatcher.BeginInvoke(new Action(RepositionToolbar), DispatcherPriority.Loaded);
            }
            RedrawPinOcrOverlay();
        }

        private async Task<List<IOcrLineFeature>> RecognizePinLinesCoreAsync(int sessionId)
        {
            var ocrProvider = SimpleServiceProvider.Current.GetInstance<IOcrProvider>(isOptional: true);
            if (ocrProvider == null)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_isSelectingOcr && _ocrSessionId == sessionId)
                    {
                        ExitOcrSelectMode();
                        CinemaOsdWindow.ShowMessage("当前系统未检测到 Windows OCR 引擎", 1800, isError: true);
                    }
                });
                return new List<IOcrLineFeature>();
            }

            Bitmap snapshot;
            try
            {
                snapshot = RenderCurrentMergedBitmap();
            }
            catch (Exception ex)
            {
                Log.Error("Failed to render pinned image for OCR", ex);
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_isSelectingOcr && _ocrSessionId == sessionId)
                    {
                        ExitOcrSelectMode();
                        CinemaOsdWindow.ShowMessage("文字识别失败", 1600, isError: true);
                    }
                });
                return new List<IOcrLineFeature>();
            }

            if (snapshot == null)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_isSelectingOcr && _ocrSessionId == sessionId) ExitOcrSelectMode();
                });
                return new List<IOcrLineFeature>();
            }

            List<IOcrLineFeature> lines;
            try
            {
                using (snapshot)
                {
                    lines = await ocrProvider.DoOcrAsync(snapshot).ConfigureAwait(false) ?? new List<IOcrLineFeature>();
                }
            }
            catch (Exception ex)
            {
                Log.Error("Failed to run OCR on pinned image", ex);
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_isSelectingOcr && _ocrSessionId == sessionId)
                    {
                        ExitOcrSelectMode();
                        CinemaOsdWindow.ShowMessage("文字识别失败", 1600, isError: true);
                    }
                });
                return new List<IOcrLineFeature>();
            }

            await Dispatcher.InvokeAsync(() =>
            {
                if (_isSelectingOcr && _ocrSessionId == sessionId)
                {
                    _cachedOcrLines = lines;
                    OnPinOcrLinesReady(lines, sessionId);
                }
            });
            return lines;
        }

        private void OnPinOcrLinesReady(List<IOcrLineFeature> lines, int sessionId)
        {
            if (!_isSelectingOcr || _ocrSessionId != sessionId) return;

            if (lines == null || lines.Count == 0)
            {
                ExitOcrSelectMode();
                CinemaOsdWindow.ShowMessage("未识别到文字", 1600);
                return;
            }

            _ocrModel.SetLines(lines);
            _ocrToolbarWindow?.ActionToolbar.UpdateFromModel(_ocrModel);
            RepositionToolbar();
            RedrawPinOcrOverlay();
        }

        private void OnOcrOverlayMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (!_isSelectingOcr || _ocrModel.LineCount == 0) return;
            e.Handled = true;
            var pt = ClampToImageStage(e.GetPosition(OcrSelectOverlay));

            // Double-click any text line -> instant copy that line & exit OCR mode
            if (e.ClickCount == 2)
            {
                var clickedLine = _ocrModel.FindLineAt(pt);
                if (clickedLine != null)
                {
                    _ocrDoubleClickHandled = true;
                    string singleText = _ocrModel.BuildSingleLineText(clickedLine);
                    if (!string.IsNullOrWhiteSpace(singleText))
                    {
                        ExitOcrSelectMode();
                        CopyOcrTextToClipboardAsync(singleText).FireAndLog("Copy double-clicked OCR line", Log);
                        return;
                    }
                }
            }

            _ocrDoubleClickHandled = false;
            _ocrDragStart = pt;
            _ocrDragAnchorLine = _ocrModel.FindLineAt(pt);
            _ocrSelectionRect = new System.Windows.Rect(pt, pt);
            _isDraggingOcrRect = true;
            OcrSelectOverlay.CaptureMouse();
            RedrawPinOcrOverlay();
        }

        private void OnOcrOverlayMouseMove(object sender, MouseEventArgs e)
        {
            if (!_isSelectingOcr || _ocrModel.LineCount == 0) return;
            e.Handled = true;
            var cur = ClampToImageStage(e.GetPosition(OcrSelectOverlay));

            if (_isDraggingOcrRect)
            {
                double x = Math.Min(_ocrDragStart.X, cur.X);
                double y = Math.Min(_ocrDragStart.Y, cur.Y);
                double w = Math.Abs(cur.X - _ocrDragStart.X);
                double h = Math.Abs(cur.Y - _ocrDragStart.Y);
                _ocrSelectionRect = new System.Windows.Rect(x, y, w, h);
                RedrawPinOcrOverlay();
                return;
            }

            var hovered = _ocrModel.FindLineAt(cur);
            if (!ReferenceEquals(hovered, _hoveredOcrLine))
            {
                _hoveredOcrLine = hovered;
                OcrSelectOverlay.Cursor = hovered != null ? Cursors.Hand : Cursors.Cross;
                RedrawPinOcrOverlay();
            }
        }

        private void OnOcrOverlayMouseLeave(object sender, MouseEventArgs e)
        {
            if (!_isSelectingOcr || _isDraggingOcrRect) return;
            if (_hoveredOcrLine != null)
            {
                _hoveredOcrLine = null;
                OcrSelectOverlay.Cursor = Cursors.Cross;
                RedrawPinOcrOverlay();
            }
        }

        private void OnOcrOverlayMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_ocrDoubleClickHandled)
            {
                _ocrDoubleClickHandled = false;
                e.Handled = true;
                return;
            }
            if (!_isSelectingOcr || !_isDraggingOcrRect) return;
            e.Handled = true;
            _isDraggingOcrRect = false;
            if (OcrSelectOverlay.IsMouseCaptured)
            {
                OcrSelectOverlay.ReleaseMouseCapture();
            }

            var end = ClampToImageStage(e.GetPosition(OcrSelectOverlay));
            double x = Math.Min(_ocrDragStart.X, end.X);
            double y = Math.Min(_ocrDragStart.Y, end.Y);
            double w = Math.Abs(end.X - _ocrDragStart.X);
            double h = Math.Abs(end.Y - _ocrDragStart.Y);
            var dragged = new System.Windows.Rect(x, y, w, h);
            _ocrSelectionRect = System.Windows.Rect.Empty;
            var anchor = _ocrDragAnchorLine;
            _ocrDragAnchorLine = null;

            if (w >= 4 || h >= 4)
            {
                bool shiftHeld = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                if (!_ocrModel.CommitDrag(dragged, anchor, shiftHeld))
                {
                    RedrawPinOcrOverlay();
                }
                return;
            }

            // Single click: toggle whole line (cumulative skip-line selection), or click empty space to clear selection
            var clickedLine = _ocrModel.FindLineAt(end);
            if (clickedLine != null)
            {
                _ocrModel.ToggleLine(clickedLine);
            }
            else
            {
                _ocrModel.ClearSelection();
            }
            RedrawPinOcrOverlay();
        }

        internal string ExtractSelectedOcrText(NativeRect filterBounds)
        {
            if (_cachedOcrLines == null || _cachedOcrLines.Count == 0) return string.Empty;
            return OcrLines.JoinLines(_cachedOcrLines, filterBounds);
        }

        internal string ExtractClickedLineText(System.Windows.Point pt)
        {
            var line = _ocrModel.FindLineAt(pt);
            return line == null ? string.Empty : _ocrModel.BuildSingleLineText(line);
        }

        private void ConfirmPinOcrCopy(string editorTextOverride)
        {
            string text = editorTextOverride
                ?? _ocrToolbarWindow?.ActionToolbar.GetActiveEditorTextOrNull()
                ?? _ocrModel.BuildSelectedText(fallbackToAllIfEmpty: true);

            if (string.IsNullOrWhiteSpace(text))
            {
                ShowMicroHud("暂无可复制的文字");
                return;
            }

            ExitOcrSelectMode();
            CopyOcrTextToClipboardAsync(text).FireAndLog("Copy interactive OCR text", Log);
        }

        private void ConfirmPinOcrPinText(string editorTextOverride)
        {
            string text = editorTextOverride
                ?? _ocrToolbarWindow?.ActionToolbar.GetActiveEditorTextOrNull()
                ?? _ocrModel.BuildSelectedText(fallbackToAllIfEmpty: true);

            if (string.IsNullOrWhiteSpace(text))
            {
                ShowMicroHud("暂无可贴为便签的文字");
                return;
            }

            ExitOcrSelectMode();
            var notePin = new TextPinWindow(text);
            notePin.Show();
            CinemaOsdWindow.ShowMessage("已将识别文字贴为便签", 1800);
        }

        private static async Task CopyOcrTextToClipboardAsync(string text)
        {
            try
            {
                await ClipboardService.Current.SetTextAsync(text).ConfigureAwait(false);
                int charCount = text.Count(c => !char.IsWhiteSpace(c));
                CinemaOsdWindow.ShowMessage($"已识别并复制 {charCount} 字 · F3 可贴便签", 2000);
            }
            catch (Exception ex)
            {
                Log.Error("Failed to copy OCR text from pinned image", ex);
                CinemaOsdWindow.ShowMessage("复制识别文字失败", 1600, isError: true);
            }
        }

        private void RedrawPinOcrOverlay()
        {
            if (!_isSelectingOcr || _ocrModel.LineCount == 0)
            {
                OcrBoxesLayer.Clear();
                return;
            }

            double invScale = 1.0 / Math.Max(0.25, _zoom);
            bool shiftHeld = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            using var dc = OcrBoxesLayer.Open();
            OcrSelectionRenderer.DrawBackgroundLines(dc, _ocrModel, invScale);
            OcrSelectionRenderer.DrawInteractiveState(dc, _ocrModel, _hoveredOcrLine, _isDraggingOcrRect, _ocrSelectionRect, _ocrDragAnchorLine, shiftHeld, invScale);
        }

        private System.Windows.Point ClampToImageStage(System.Windows.Point pt)
        {
            return new System.Windows.Point(
                Math.Max(0.0, Math.Min(_pixelWidth, pt.X)),
                Math.Max(0.0, Math.Min(_pixelHeight, pt.Y)));
        }

        internal ContextMenu BuildContextMenu()
        {
            var menu = ThemedMenu.CreateContextMenu();

            // Group 1: Content Actions (4)
            menu.Items.Add(ThemedMenu.CreateVectorItem("复制",
                "M 5,2.5 H 12 A 1,1 0 0 1 13,3.5 V 11 A 1,1 0 0 1 12,12 H 6 A 1,1 0 0 1 5,11 Z M 3,5.5 V 12.5 A 1,1 0 0 0 4,13.5 H 10",
                "Ctrl+C", CopyMergedToClipboard));
            menu.Items.Add(ThemedMenu.CreateVectorItem("另存为",
                "M 3,3 A 1,1 0 0 1 4,2 H 10.5 L 13,4.5 V 13 A 1,1 0 0 1 12,14 H 4 A 1,1 0 0 1 3,13 Z M 5.5,14 V 9.5 H 10.5 V 14 M 5.5,2 V 5.2 H 9.5",
                "Ctrl+S", SaveMergedToFile));
            menu.Items.Add(ThemedMenu.CreateVectorItem("识别文字",
                "M 2,5 V 2 H 5 M 11,2 H 14 V 5 M 2,11 V 14 H 5 M 11,14 H 14 V 11 M 5,6.5 H 11 M 5,9.5 H 9",
                "T", EnterOcrSelectMode));
            menu.Items.Add(ThemedMenu.CreateVectorItem(_isAnnotating ? "退出标注" : "标注",
                "M 11.2,2.8 L 13.2,4.8 L 5.5,12.5 L 2.5,13.5 L 3.5,10.5 Z",
                "Space", ToggleAnnotationMode));

            menu.Items.Add(ThemedMenu.CreateSeparator());

            // Group 2: Transform & Window (3 at rest; +1 dynamic reset when zoomed != 100%)
            if (Math.Abs(_zoom - 1.0) >= 0.01)
            {
                menu.Items.Add(ThemedMenu.CreateVectorItem($"还原 100% ({Math.Round(_zoom * 100):0}%)",
                    "M 7.5,3 A 4.5,4.5 0 1 0 7.5,12 A 4.5,4.5 0 1 0 7.5,3 M 11,11 L 13.5,13.5",
                    "1", () => SetZoom(1.0)));
            }
            menu.Items.Add(ThemedMenu.CreateVectorItem("旋转 90°",
                "M 12.5,8 A 4.8,4.8 0 1 1 10.5,4 M 12.5,3 V 6.5 H 9",
                "R", Rotate90Clockwise));

            var passItem = ThemedMenu.CreateCheckItem("鼠标穿透", _isClickThrough, v =>
            {
                SetClickThrough(v);
                CinemaOsdWindow.ShowMessage(v ? "已开启鼠标穿透 · Alt+F3 恢复" : "已解除鼠标穿透");
            });
            passItem.Icon = ThemedMenu.CreateVectorGlyph("M 3,2.5 L 7,13 L 8.8,8.8 L 13,7 Z");
            passItem.InputGestureText = "Ctrl+T";
            menu.Items.Add(passItem);

            // Fold infrequent appearance & pin-level window switches into a clean submenu
            var appearanceSub = ThemedMenu.CreateVectorItem("外观与置顶",
                "M 3,4.5 H 13 M 3,8 H 13 M 3,11.5 H 13");
            appearanceSub.Items.Add(ThemedMenu.CreateCheckItem("始终置顶", Topmost, v =>
            {
                Topmost = v;
                if (_toolbarWindow != null) _toolbarWindow.Topmost = v;
                if (_ocrToolbarWindow != null) _ocrToolbarWindow.Topmost = v;
            }));
            appearanceSub.Items.Add(ThemedMenu.CreateCheckItem("窗口阴影", _showShadow, SetShadowVisible));
            appearanceSub.Items.Add(ThemedMenu.CreateSeparator());

            var opacitySub = ThemedMenu.CreateItem($"透明度 ({Math.Round(_pinOpacity * 100):0}%)");
            foreach (int pct in new[] { 100, 80, 60, 40, 20 })
            {
                double val = pct / 100.0;
                opacitySub.Items.Add(ThemedMenu.CreateCheckItem($"{pct}%", Math.Abs(_pinOpacity - val) < 0.05, _ => SetPinOpacity(val)));
            }
            appearanceSub.Items.Add(opacitySub);
            menu.Items.Add(appearanceSub);

            menu.Items.Add(ThemedMenu.CreateSeparator());

            // Group 3: Close (1)
            menu.Items.Add(ThemedMenu.CreateVectorItem("关闭",
                "M 4.5,4.5 L 11.5,11.5 M 11.5,4.5 L 4.5,11.5",
                "Esc", Close));

            return menu;
        }

        private void ShowContextMenu()
        {
            ThemedMenu.ShowAtCursor(BuildContextMenu());
        }

        #endregion
    }
}
