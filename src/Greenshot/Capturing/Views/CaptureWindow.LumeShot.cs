using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Dapplo.Windows.Common.Extensions;
using Dapplo.Windows.Common.Structs;
using Dapplo.Windows.Desktop;
using Dapplo.Windows.User32;
using Greenshot.Annotation;
using Greenshot.Base.Core;
using Greenshot.Base.Interfaces;
using Greenshot.Base.Threading;
using Greenshot.Capturing.Tools;
using Greenshot.Pin;
using Greenshot.Shell;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using CaptureMode = Greenshot.Base.Interfaces.CaptureMode;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace Greenshot.Capturing.Views
{
    public partial class CaptureWindow
    {
        private enum EditDragMode
        {
            None,
            MovingSelection,
            ResizingHandle
        }

        private const int MinSelectionSize = 8;

        private static readonly Pen EditBorderOuterPen;
        private static readonly Pen EditBorderInnerPen;
        private static readonly Pen EditHandleStrokePen;

        static CaptureWindow()
        {
            EditBorderOuterPen = new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0x00, 0x00, 0x00)), 1.0);
            EditBorderOuterPen.Freeze();
            EditBorderInnerPen = new Pen(new SolidColorBrush(Color.FromArgb(0xEC, 0xFF, 0xFF, 0xFF)), 1.2);
            EditBorderInnerPen.Freeze();
            EditHandleStrokePen = new Pen(new SolidColorBrush(Color.FromArgb(0xD8, 0x10, 0x10, 0x14)), 1.4);
            EditHandleStrokePen.Freeze();
        }

        // Color picker state
        private readonly byte[] _pixelReadBuffer = new byte[4];
        private ColorFormatMode _colorFormatMode = ColorFormatMode.Hex;
        private Color _currentPickedColor = Colors.Black;
        private bool _shiftPressedIdle;
        private int _regionHistoryCursor = -1;

        // In-place selection editing & annotation state
        private bool _isEditingSelection;
        private NativeRect _editSelectionRect = NativeRect.Empty;
        private EditDragMode _editDragMode = EditDragMode.None;
        private int _editHandleIndex = -1;
        private Point _editDragStart;
        private NativeRect _editDragStartRect = NativeRect.Empty;
        private bool _lumeShotInitialized;
        private TextCaptureTool _wiredTextTool;

        /// <summary>
        /// True while any CaptureWindow overlay is currently open on screen.
        /// </summary>
        public static bool IsAnyOpen => _openCaptureCount > 0;

        private static int _openCaptureCount;

        /// <summary>
        /// Tracks the capture window currently open (for global F3 dispatch in edit mode or interactive OCR mode).
        /// </summary>
        public static CaptureWindow ActiveOpenInstance { get; private set; }

        /// <summary>
        /// Tracks the capture window currently in edit mode so the global Pin hotkey (e.g. F3) can pin the active selection.
        /// </summary>
        public static CaptureWindow ActiveEditingInstance { get; private set; }

        /// <summary>
        /// Invoked by global Pin hotkey (e.g. F3) when a capture selection is actively being edited or when T-mode OCR is active.
        /// </summary>
        public bool TryTriggerPinFromHotkey()
        {
            if (_closed || _finishing)
            {
                return false;
            }
            if (_isEditingSelection)
            {
                AnnotationHost.CommitInlineText();
                ConfirmEdit(CaptureConfirmAction.Pin);
                return true;
            }
            if (_activeTool is TextCaptureTool)
            {
                ConfirmCaptureOcrPinText(null);
                return true;
            }
            return false;
        }

        /// <summary>
        /// Explicit action chosen by the user on the floating toolbar / shortcut (Copy, Save, Pin, Ocr).
        /// </summary>
        public CaptureConfirmAction ConfirmAction { get; private set; } = CaptureConfirmAction.None;

        /// <summary>
        /// Pre-extracted/edited OCR text chosen interactively in CaptureWindow T mode.
        /// </summary>
        public string PreExtractedOcrText { get; private set; }

        /// <summary>
        /// Pre-rendered merged bitmap (base crop + all vector annotations) produced on the UI thread when annotations exist.
        /// Null when there are no annotations (preserves full HDR / raw crop fidelity).
        /// </summary>
        public Bitmap AnnotatedBitmap { get; private set; }

        /// <summary>
        /// Editable vector annotations in selection-local pixel coordinates (carried over to M4 PinWindow).
        /// </summary>
        public List<AnnotationItem> Annotations { get; private set; }

        /// <summary>
        /// Background task pre-encoding PNG+DIB clipboard formats in parallel while CaptureWindow tears down on Copy.
        /// </summary>
        public Task<ClipboardHelper.ClipboardContent> PreEncodedClipboardTask { get; private set; }

        private void InitializeLumeShotOverlays()
        {
            if (_lumeShotInitialized) return;
            _lumeShotInitialized = true;
            System.Threading.Interlocked.Increment(ref _openCaptureCount);
            ActiveOpenInstance = this;

            ToolbarHost.AttachCanvas(AnnotationHost);
            AnnotationHost.InlineTextStateChanged += SetCaptureImeEnabled;
            ToolbarHost.CopyRequested += () => ConfirmEdit(CaptureConfirmAction.Copy);
            ToolbarHost.SaveRequested += () => ConfirmEdit(CaptureConfirmAction.Save);
            ToolbarHost.PinRequested += () => ConfirmEdit(CaptureConfirmAction.Pin);
            ToolbarHost.OcrRequested += () => ConfirmEdit(CaptureConfirmAction.Ocr);
            ToolbarHost.CancelRequested += Cancel;
            ToolbarHost.LayoutMetricsChanged += () =>
            {
                if (_isEditingSelection)
                {
                    PositionEditToolbar();
                }
            };

            OcrToolbarHost.SelectAllRequested += () => (_activeTool as TextCaptureTool)?.Model.ToggleSelectAll();
            OcrToolbarHost.EditToggleRequested += ToggleCaptureOcrEditor;
            OcrToolbarHost.EditorStateChanged += open =>
            {
                SetCaptureImeEnabled(open);
                if (!open && _activeTool is TextCaptureTool && !_closed)
                {
                    Focus();
                }
            };
            OcrToolbarHost.CopyRequested += ConfirmCaptureOcrCopy;
            OcrToolbarHost.PinTextRequested += ConfirmCaptureOcrPinText;
            OcrToolbarHost.CloseRequested += Cancel;
            OcrToolbarHost.LayoutMetricsChanged += () =>
            {
                if (_activeTool is TextCaptureTool)
                {
                    PositionCaptureOcrToolbar();
                }
            };

            PreviewMouseLeftButtonDown += OnLumeShotPreviewMouseLeftButtonDown;
            PreviewMouseMove += OnLumeShotPreviewMouseMove;
            PreviewMouseLeftButtonUp += OnLumeShotPreviewMouseLeftButtonUp;
            PreviewMouseRightButtonDown += OnLumeShotPreviewMouseRightButtonDown;
        }

        private void ApplyLumeShotDpiScale()
        {
            double s = Math.Max(0.5, _dpiScale);
            var scaleTransform = new ScaleTransform(s, s);
            scaleTransform.Freeze();

            ColorPickerBadge.LayoutTransform = scaleTransform;
            EditSizePill.LayoutTransform = scaleTransform;
            ToolbarHost.LayoutTransform = scaleTransform;
            OcrToolbarHost.LayoutTransform = scaleTransform;
            AnnotationHost.DisplayScale = 1.0 / s;

            if (_zoomSize > 0)
            {
                UpdateColorPickerBadgeLayout(_zoomSize);
            }
            if (_isEditingSelection)
            {
                UpdateEditSelectionVisuals(refreshObfuscateSource: false);
            }
            else if (_activeTool is TextCaptureTool)
            {
                PositionCaptureOcrToolbar();
            }
        }

        private void CleanupLumeShotOverlays()
        {
            if (_lumeShotInitialized)
            {
                _lumeShotInitialized = false;
                System.Threading.Interlocked.Decrement(ref _openCaptureCount);
            }
            if (ReferenceEquals(ActiveOpenInstance, this))
            {
                ActiveOpenInstance = null;
            }
            if (ReferenceEquals(ActiveEditingInstance, this))
            {
                ActiveEditingInstance = null;
            }
            UnwireTextCaptureTool();
            OcrToolbarHost.CloseEditor();
            OcrToolbarHost.Visibility = Visibility.Collapsed;
            AnnotationHost.InlineTextStateChanged -= SetCaptureImeEnabled;
            ToolbarHost.DetachCanvas();
            AnnotationHost.SourceBitmap = null;
            if (_modelessResult != true && DialogResult != true)
            {
                if (AnnotatedBitmap != null)
                {
                    AnnotatedBitmap.Dispose();
                    AnnotatedBitmap = null;
                }
                if (PreEncodedClipboardTask != null)
                {
                    ClipboardHelper.ClipboardHandoffStore.DisposeTaskSafely(PreEncodedClipboardTask);
                    PreEncodedClipboardTask = null;
                }
            }
        }

        #region Zoomer Color Picker

        private void UpdateColorPicker()
        {
            if (_isEditingSelection || !_zoomerShown)
            {
                return;
            }

            Color c = ReadCursorPixelColorFast();
            _currentPickedColor = c;

            ColorSwatchBorder.Background = new SolidColorBrush(c);
            ColorValueText.Text = ColorPickerFormatter.Format(c, _colorFormatMode);
            ColorModeText.Text = ColorPickerFormatter.ModeTag(_colorFormatMode);
        }

        private Color ReadCursorPixelColorFast()
        {
            if (_live)
            {
                if (_livePixelsCopy != null)
                {
                    try
                    {
                        var dc = _livePixelsCopy.GetPixel(ZoomSourceSize / 2, ZoomSourceSize / 2);
                        return Color.FromRgb(dc.R, dc.G, dc.B);
                    }
                    catch
                    {
                        // Fall through to GetLivePixelColor
                    }
                }
                return GetLivePixelColor(_cursorPos);
            }

            if (_screenImage == null || _cursorPos.X < 0 || _cursorPos.Y < 0 || _cursorPos.X >= _screenImage.PixelWidth || _cursorPos.Y >= _screenImage.PixelHeight)
            {
                return Colors.Black;
            }

            try
            {
                _screenImage.CopyPixels(new Int32Rect(_cursorPos.X, _cursorPos.Y, 1, 1), _pixelReadBuffer, 4, 0);
                return Color.FromRgb(_pixelReadBuffer[2], _pixelReadBuffer[1], _pixelReadBuffer[0]);
            }
            catch
            {
                return Colors.Black;
            }
        }

        private NativeSize GetZoomerWithColorPickerSize(int zoomSize)
        {
            ColorPickerBadge.Visibility = Visibility.Visible;
            UpdateColorPicker();
            UpdateColorPickerBadgeLayout(zoomSize);

            double gap = Math.Round(6.0 * _dpiScale);
            int badgeW = (int)Math.Ceiling(ColorPickerBadge.DesiredSize.Width);
            int badgeH = (int)Math.Ceiling(ColorPickerBadge.DesiredSize.Height);
            return new NativeSize(Math.Max(zoomSize, badgeW), zoomSize + (int)gap + badgeH);
        }

        private void UpdateColorPickerBadgeLayout(int zoomSize)
        {
            ColorPickerBadge.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            double gap = Math.Round(6.0 * _dpiScale);
            double badgeW = ColorPickerBadge.DesiredSize.Width;
            double offsetX = Math.Max(0, (zoomSize - badgeW) / 2.0);
            Canvas.SetLeft(ColorPickerBadge, offsetX);
            Canvas.SetTop(ColorPickerBadge, zoomSize + gap);
        }

        private void CopyCurrentColorAndClose()
        {
            if (_isEditingSelection || _closed || _finishing)
            {
                return;
            }

            Color c = ReadCursorPixelColorFast();
            string formatted = ColorPickerFormatter.Format(c, _colorFormatMode);
            var uiDispatcher = Dispatcher;

            // Close CaptureWindow immediately on KeyDown (zero KeyUp wait, zero synchronous OLE clipboard stall, zero pre-close OSD jank)
            FinishNow(false);

            // Write CF_UNICODETEXT asynchronously on a background thread via native Win32 clipboard, then show OSD after the overlay has vanished
            _ = CopyColorTextAsync(formatted, uiDispatcher);
        }

        private static async Task CopyColorTextAsync(string formatted, Dispatcher uiDispatcher)
        {
            try
            {
#pragma warning disable RS0030 // R10: offload native Win32 clipboard write off the UI thread so CaptureWindow exits in 0ms
                await Task.Run(() => ClipboardHelper.SetClipboardDataAsync(formatted)).ConfigureAwait(false);
#pragma warning restore RS0030
                void ShowOk() => CinemaOsdWindow.ShowMessage($"已复制色值 · {formatted}");
                if (uiDispatcher != null && !uiDispatcher.HasShutdownStarted)
                {
                    _ = uiDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ShowOk));
                }
                else
                {
                    ShowOk();
                }
            }
            catch (Exception ex)
            {
                Log.Error("Failed to copy color value to clipboard", ex);
                void ShowErr() => CinemaOsdWindow.ShowMessage("复制色值失败", isError: true);
                if (uiDispatcher != null && !uiDispatcher.HasShutdownStarted)
                {
                    _ = uiDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ShowErr));
                }
                else
                {
                    ShowErr();
                }
            }
        }

        private void OnLumeShotShiftKeyDown()
        {
            if (!_isEditingSelection && !_toolMouseDown)
            {
                _shiftPressedIdle = true;
            }
        }

        private void OnLumeShotShiftKeyUp()
        {
            if (_shiftPressedIdle && !_isEditingSelection && !_toolMouseDown)
            {
                _colorFormatMode = ColorPickerFormatter.Next(_colorFormatMode);
                UpdateColorPicker();
                if (_zoomSize > 0)
                {
                    UpdateColorPickerBadgeLayout(_zoomSize);
                }
            }
            _shiftPressedIdle = false;
        }

        #endregion

        #region In-Place Selection Editing & Annotation

        private bool TryEnterEditMode(NativeRect rect, IInteropWindow window)
        {
            if (_isEditingSelection || rect.Width <= 0 || rect.Height <= 0 || _activeTool?.Mode == CaptureMode.Text)
            {
                return false;
            }

            if (_live)
            {
                FreezeAndEnterEditModeAsync(rect, window).FireAndLog("Freeze live screen for in-place edit mode", Log);
                return true;
            }

            EnterEditModeCore(rect, window);
            return true;
        }

        private async Task FreezeAndEnterEditModeAsync(NativeRect rect, IInteropWindow window)
        {
            await FreezeAsync(null).ConfigureAwait(true);
            if (_closed || _finishing)
            {
                return;
            }
            EnterEditModeCore(rect, window);
        }

        private void EnterEditModeCore(NativeRect rect, IInteropWindow window)
        {
            _isEditingSelection = true;
            ActiveEditingInstance = this;
            _editSelectionRect = ClampSelectionRect(rect);
            _acceptedWindow = window;
            _usedCaptureMode = _activeTool.Mode;
            if (IsMouseCaptured)
            {
                ReleaseMouseCapture();
            }
            _editDragMode = EditDragMode.None;
            _editHandleIndex = -1;

            // Hide Greenshot hover/selection HUD
            SelectionPath.Visibility = Visibility.Collapsed;
            LabelLayer.Clear();
            UpdateCrosshair(false);
            Zoomer.Visibility = Visibility.Collapsed;
            PanelHost.Visibility = Visibility.Collapsed;
            FeatureLayer.Visibility = Visibility.Collapsed;
            ToolLayer.Visibility = Visibility.Collapsed;
            ToolBackgroundLayer.Visibility = Visibility.Collapsed;
            NumberedHotspotLayer.Visibility = Visibility.Collapsed;
            ToolTip = null;
            Cursor = Cursors.Arrow;

            // Show LumeShot editing layers
            DimmingPath.Visibility = Visibility.Visible;
            EditChromeLayer.Visibility = Visibility.Visible;
            EditSizePill.Visibility = Visibility.Visible;
            AnnotationHost.Visibility = Visibility.Visible;
            ToolbarHost.Visibility = Visibility.Visible;
            OcrToolbarHost.CloseEditor();
            OcrToolbarHost.Visibility = Visibility.Collapsed;

            AnnotationHost.ClearAll();
            AnnotationHost.ActiveTool = AnnotationToolKind.Select;
            AnnotationHost.DisplayScale = 1.0 / Math.Max(0.5, _dpiScale);
            ToolbarHost.RefreshUiState();

            UpdateEditSelectionVisuals(refreshObfuscateSource: true);
            ToolbarHost.PlayRevealAnimation();

            if (!IsActive && !_live)
            {
                Activate();
                WindowHelper.ToForeground(new WindowInteropHelper(this).Handle);
            }
        }

        private void ExitEditMode()
        {
            if (!_isEditingSelection) return;

            AnnotationHost.CancelInlineText();
            AnnotationHost.ClearAll();
            AnnotationHost.SourceBitmap = null;
            AnnotationHost.ActiveTool = AnnotationToolKind.Select;

            _isEditingSelection = false;
            if (ReferenceEquals(ActiveEditingInstance, this))
            {
                ActiveEditingInstance = null;
            }
            if (IsMouseCaptured)
            {
                ReleaseMouseCapture();
            }
            _editDragMode = EditDragMode.None;
            _editHandleIndex = -1;
            _editSelectionRect = NativeRect.Empty;
            _regionHistoryCursor = -1;

            DimmingPath.Visibility = Visibility.Collapsed;
            EditChromeLayer.Visibility = Visibility.Collapsed;
            EditSizePill.Visibility = Visibility.Collapsed;
            AnnotationHost.Visibility = Visibility.Collapsed;
            ToolbarHost.Visibility = Visibility.Collapsed;

            PanelHost.Visibility = Visibility.Visible;
            FeatureLayer.Visibility = Visibility.Visible;
            ToolLayer.Visibility = Visibility.Visible;
            ToolBackgroundLayer.Visibility = Visibility.Visible;
            NumberedHotspotLayer.Visibility = Visibility.Visible;
            Zoomer.Visibility = Visibility.Visible;

            _activeTool?.Deactivate();
            _activeTool?.Activate(this);
            OnActiveToolChangedForLumeShot();
            UpdateZoomerVisibility();
            UpdateSelection();
            Redraw();
        }

        private void ConfirmEdit(CaptureConfirmAction action)
        {
            if (_closed || _finishing || !_isEditingSelection)
            {
                return;
            }

            AnnotationHost.CommitInlineText();

            _captureRect = _editSelectionRect;
            CaptureRegionHistory.Record(new NativeRect(
                _screenBounds.X + _editSelectionRect.X,
                _screenBounds.Y + _editSelectionRect.Y,
                _editSelectionRect.Width,
                _editSelectionRect.Height));
            ConfirmAction = action;
            var items = AnnotationHost.CloneItems();
            Annotations = items;

            if (items.Count > 0 && _capture?.Image is Bitmap fullBmp)
            {
                try
                {
                    using var cropped = CropBitmapSafe(fullBmp, _editSelectionRect);
                    if (cropped != null)
                    {
                        AnnotatedBitmap?.Dispose();
                        AnnotatedBitmap = AnnotationRenderer.RenderMergedBitmap(cropped, items);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("Failed to render merged annotated bitmap", ex);
                }
            }
            else
            {
                AnnotatedBitmap?.Dispose();
                AnnotatedBitmap = null;
            }

            // Kick off PNG+DIB clipboard encoding on the ThreadPool right now so it runs in parallel with WPF HWND teardown
            if (PreEncodedClipboardTask != null)
            {
                ClipboardHelper.ClipboardHandoffStore.DisposeTaskSafely(PreEncodedClipboardTask);
                PreEncodedClipboardTask = null;
            }
            if (action == CaptureConfirmAction.Copy)
            {
                Bitmap copyBmp = null;
                try
                {
                    if (AnnotatedBitmap != null)
                    {
                        copyBmp = (Bitmap)ImageHelper.Clone(AnnotatedBitmap);
                    }
                    else if (_capture?.Image is Bitmap fullSrc)
                    {
                        copyBmp = CropBitmapSafe(fullSrc, _editSelectionRect);
                    }
                }
                catch (Exception ex)
                {
                    Log.Debug("Failed to prepare pre-encoded clipboard bitmap; will fall back to normal export path", ex);
                    copyBmp?.Dispose();
                    copyBmp = null;
                }

                if (copyBmp != null)
                {
                    // PARALLEL: encode PNG+DIB clipboard formats on the thread pool while WPF tears down the full-screen overlay HWND.
                    // Ownership of copyBmp transfers to ClipboardContent so BitmapData locks remain valid until clipboard write finishes.
#pragma warning disable RS0030 // R10: documented parallel branch
                    PreEncodedClipboardTask = Task.Run(() => ClipboardHelper.CreateContentOwningImage(copyBmp));
#pragma warning restore RS0030
                }
            }

            Finish(true);
        }

        private void UpdateEditSelectionVisuals(bool refreshObfuscateSource)
        {
            var r = _editSelectionRect;
            if (r.Width <= 0 || r.Height <= 0) return;

            // 1. Dimming mask excluding exact selection rectangle
            var fullGeo = new RectangleGeometry(new Rect(0, 0, _screenBounds.Width, _screenBounds.Height));
            var holeGeo = new RectangleGeometry(new Rect(r.X, r.Y, r.Width, r.Height));
            var maskGeo = new CombinedGeometry(GeometryCombineMode.Exclude, fullGeo, holeGeo);
            maskGeo.Freeze();
            DimmingPath.Data = maskGeo;

            // 2. Crisp selection border (1px outside selection) + 8 resize handles
            double handleR = 4.6 * _dpiScale;
            var selRect = new Rect(r.X, r.Y, r.Width, r.Height);
            using (var dc = EditChromeLayer.Open())
            {
                dc.DrawRectangle(null, EditBorderOuterPen, new Rect(r.X - 1.5, r.Y - 1.5, r.Width + 3.0, r.Height + 3.0));
                dc.DrawRectangle(null, EditBorderInnerPen, new Rect(r.X - 0.5, r.Y - 0.5, r.Width + 1.0, r.Height + 1.0));

                foreach (var pt in AnnotationRenderer.GetEightHandles(selRect))
                {
                    dc.DrawEllipse(Brushes.White, EditHandleStrokePen, pt, handleR, handleR);
                }
            }

            // 3. Dimension badge anchored above selection top-left
            EditSizeText.Text = string.Format(CultureInfo.InvariantCulture, "{0} × {1}", r.Width, r.Height);
            EditSizePill.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            var mon = GetMonitorBoundsForRect(r);
            double pillW = EditSizePill.DesiredSize.Width;
            double pillH = EditSizePill.DesiredSize.Height;
            double pillGap = Math.Round(6.0 * _dpiScale);
            double pillX = Math.Max(mon.Left + pillGap, Math.Min(mon.Right - pillW - pillGap, r.X));
            double pillY = r.Y - pillH - pillGap;
            if (pillY < mon.Top + pillGap)
            {
                pillY = r.Y + pillGap;
            }
            Canvas.SetLeft(EditSizePill, pillX);
            Canvas.SetTop(EditSizePill, pillY);

            // 4. Position & size AnnotationCanvas exactly 1:1 over selection
            Canvas.SetLeft(AnnotationHost, r.X);
            Canvas.SetTop(AnnotationHost, r.Y);
            AnnotationHost.Width = r.Width;
            AnnotationHost.Height = r.Height;

            if (refreshObfuscateSource)
            {
                AnnotationHost.SourceBitmap = CreateCroppedSource(r);
            }

            // 5. Smart-position floating toolbar
            PositionEditToolbar();
        }

        private void PositionEditToolbar()
        {
            var r = _editSelectionRect;
            if (r.Width <= 0 || r.Height <= 0) return;

            var mon = GetMonitorBoundsForRect(r);
            double gap = Math.Round(10.0 * _dpiScale);
            double edgeMargin = Math.Round(8.0 * _dpiScale);

            // Reserve vertical room for expanded property sub-bar so toolbar doesn't jump vertically when clicking tools
            double mainH = Math.Round(40.0 * _dpiScale);
            double propReserveH = Math.Round(42.0 * _dpiScale);
            double fullMaxH = mainH + propReserveH;

            bool fitsBelow = r.Bottom + gap + fullMaxH <= mon.Bottom - edgeMargin;
            bool fitsAbove = r.Top - gap - fullMaxH >= mon.Top + edgeMargin;

            ToolbarHost.ExpandUpward = !fitsBelow;
            ToolbarHost.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            double tbW = ToolbarHost.DesiredSize.Width;
            double tbH = ToolbarHost.DesiredSize.Height;

            double x = r.Right - tbW;
            x = Math.Max(mon.Left + edgeMargin, Math.Min(mon.Right - edgeMargin - tbW, x));

            double y;
            if (fitsBelow)
            {
                y = r.Bottom + gap;
            }
            else if (fitsAbove)
            {
                y = r.Top - gap - tbH;
            }
            else
            {
                // Fullscreen / large selection: dock cleanly inside bottom-right
                y = Math.Min(r.Bottom, mon.Bottom) - gap - tbH;
            }

            y = Math.Max(mon.Top + edgeMargin, Math.Min(mon.Bottom - edgeMargin - tbH, y));
            double finalX = Math.Round(x);
            double finalY = Math.Round(y);
            Canvas.SetLeft(ToolbarHost, finalX);
            Canvas.SetTop(ToolbarHost, finalY);
            ToolbarHost.UpdateGlassBackdrop(_screenImage, finalX, finalY, _dpiScale, Conf.FrostStrength);
        }

        private NativeRect GetMonitorBoundsForRect(NativeRect rect)
        {
            var centerScreen = new NativePoint(
                _screenBounds.X + rect.X + rect.Width / 2,
                _screenBounds.Y + rect.Y + rect.Height / 2);
            return DisplayInfo.GetBounds(centerScreen).Offset(-_screenBounds.X, -_screenBounds.Y);
        }

        private BitmapSource CreateCroppedSource(NativeRect rect)
        {
            if (_screenImage == null) return null;
            int x = Math.Max(0, Math.Min(_screenImage.PixelWidth - 1, rect.X));
            int y = Math.Max(0, Math.Min(_screenImage.PixelHeight - 1, rect.Y));
            int w = Math.Max(0, Math.Min(_screenImage.PixelWidth - x, rect.Width));
            int h = Math.Max(0, Math.Min(_screenImage.PixelHeight - y, rect.Height));
            if (w <= 0 || h <= 0) return null;
            try
            {
                var crop = new CroppedBitmap(_screenImage, new Int32Rect(x, y, w, h));
                crop.Freeze();
                return crop;
            }
            catch
            {
                return null;
            }
        }

        private static Bitmap CropBitmapSafe(Bitmap source, NativeRect rect)
        {
            int x = Math.Max(0, Math.Min(source.Width - 1, rect.X));
            int y = Math.Max(0, Math.Min(source.Height - 1, rect.Y));
            int w = Math.Max(0, Math.Min(source.Width - x, rect.Width));
            int h = Math.Max(0, Math.Min(source.Height - y, rect.Height));
            if (w <= 0 || h <= 0) return null;

            var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            bmp.SetResolution(source.HorizontalResolution, source.VerticalResolution);
            using (var g = Graphics.FromImage(bmp))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.None;
                g.DrawImage(source, new Rectangle(0, 0, w, h), new Rectangle(x, y, w, h), GraphicsUnit.Pixel);
            }
            return bmp;
        }

        private NativeRect ClampSelectionRect(NativeRect rect)
        {
            int maxW = Math.Max(MinSelectionSize, _screenBounds.Width);
            int maxH = Math.Max(MinSelectionSize, _screenBounds.Height);
            int x = Math.Max(0, Math.Min(maxW - MinSelectionSize, rect.X));
            int y = Math.Max(0, Math.Min(maxH - MinSelectionSize, rect.Y));
            int w = Math.Max(MinSelectionSize, Math.Min(_screenBounds.Width - x, rect.Width));
            int h = Math.Max(MinSelectionSize, Math.Min(_screenBounds.Height - y, rect.Height));
            return new NativeRect(x, y, w, h);
        }

        private void ApplySelectionRectChange(NativeRect newRect, bool refreshObfuscateSource)
        {
            newRect = ClampSelectionRect(newRect);
            if (newRect.Equals(_editSelectionRect)) return;

            int dx = _editSelectionRect.X - newRect.X;
            int dy = _editSelectionRect.Y - newRect.Y;
            _editSelectionRect = newRect;

            // Keep existing annotations pinned to exact screen pixels when top-left shifts
            if (dx != 0 || dy != 0)
            {
                AnnotationHost.OffsetAll(dx, dy);
            }

            bool hasObfuscate = AnnotationHost.Items.Any(i => i.Kind == AnnotationToolKind.Obfuscate);
            UpdateEditSelectionVisuals(refreshObfuscateSource || hasObfuscate);
        }

        private int HitTestSelectionHandle(Point rootPt)
        {
            double r = 9.0 * _dpiScale;
            var handles = AnnotationRenderer.GetEightHandles(new Rect(_editSelectionRect.X, _editSelectionRect.Y, _editSelectionRect.Width, _editSelectionRect.Height));
            for (int i = 0; i < handles.Length; i++)
            {
                if ((rootPt - handles[i]).Length <= r)
                {
                    return i;
                }
            }
            return -1;
        }

        private bool IsWithinElement(DependencyObject source, DependencyObject ancestor)
        {
            var cur = source;
            while (cur != null)
            {
                if (ReferenceEquals(cur, ancestor)) return true;
                cur = VisualTreeHelper.GetParent(cur) ?? LogicalTreeHelper.GetParent(cur);
            }
            return false;
        }

        #endregion

        #region Edit Mode Mouse & Keyboard Input

        private void OnLumeShotPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!_isEditingSelection) return;

            var src = e.OriginalSource as DependencyObject;
            if (IsWithinElement(src, ToolbarHost))
            {
                return;
            }

            if (AnnotationHost.IsEditingText)
            {
                // Keep clicks inside the inline TextBox (moving caret / IME selection)
                if (src is TextBox || IsAncestorOfType<TextBox>(src))
                {
                    return;
                }
                AnnotationHost.CommitInlineText();
                e.Handled = true;
                return;
            }

            Point rootPt = e.GetPosition(Root);

            // Check 8 outer selection resize handles first (unless user clicked an already-selected annotation handle)
            Point localPt = new Point(rootPt.X - _editSelectionRect.X, rootPt.Y - _editSelectionRect.Y);
            bool hittingSelectedAnnotation = AnnotationHost.SelectedItem != null && AnnotationHost.HitTestAny(localPt);
            if (!hittingSelectedAnnotation)
            {
                int handleIdx = HitTestSelectionHandle(rootPt);
                if (handleIdx >= 0)
                {
                    _editDragMode = EditDragMode.ResizingHandle;
                    _editHandleIndex = handleIdx;
                    _editDragStart = rootPt;
                    _editDragStartRect = _editSelectionRect;
                    CaptureMouse();
                    e.Handled = true;
                    return;
                }
            }
        }

        private void HandleEditModeBubbledLeftDown(MouseButtonEventArgs e)
        {
            if (!_isEditingSelection) return;
            if (IsWithinElement(e.OriginalSource as DependencyObject, ToolbarHost)) return;

            Point rootPt = e.GetPosition(Root);
            var selRect = new Rect(_editSelectionRect.X, _editSelectionRect.Y, _editSelectionRect.Width, _editSelectionRect.Height);

            if (selRect.Contains(rootPt) && AnnotationHost.ActiveTool == AnnotationToolKind.Select)
            {
                if (e.ClickCount == 2)
                {
                    ConfirmEdit(CaptureConfirmAction.Copy);
                    e.Handled = true;
                    return;
                }

                _editDragMode = EditDragMode.MovingSelection;
                _editDragStart = rootPt;
                _editDragStartRect = _editSelectionRect;
                CaptureMouse();
                Cursor = Cursors.SizeAll;
                e.Handled = true;
            }
        }

        private void OnLumeShotPreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (!_isEditingSelection) return;

            Point rootPt = e.GetPosition(Root);

            if (_editDragMode == EditDragMode.MovingSelection)
            {
                int dx = (int)Math.Round(rootPt.X - _editDragStart.X);
                int dy = (int)Math.Round(rootPt.Y - _editDragStart.Y);
                int nx = Math.Max(0, Math.Min(_screenBounds.Width - _editDragStartRect.Width, _editDragStartRect.X + dx));
                int ny = Math.Max(0, Math.Min(_screenBounds.Height - _editDragStartRect.Height, _editDragStartRect.Y + dy));
                ApplySelectionRectChange(new NativeRect(nx, ny, _editDragStartRect.Width, _editDragStartRect.Height), refreshObfuscateSource: false);
                e.Handled = true;
                return;
            }

            if (_editDragMode == EditDragMode.ResizingHandle)
            {
                int px = Math.Max(0, Math.Min(_screenBounds.Width, (int)Math.Round(rootPt.X)));
                int py = Math.Max(0, Math.Min(_screenBounds.Height, (int)Math.Round(rootPt.Y)));

                int left = _editDragStartRect.Left;
                int top = _editDragStartRect.Top;
                int right = _editDragStartRect.Right;
                int bottom = _editDragStartRect.Bottom;

                switch (_editHandleIndex)
                {
                    case 0: left = px; top = py; break;
                    case 1: top = py; break;
                    case 2: right = px; top = py; break;
                    case 3: right = px; break;
                    case 4: right = px; bottom = py; break;
                    case 5: bottom = py; break;
                    case 6: left = px; bottom = py; break;
                    case 7: left = px; break;
                }

                // Hold Shift while dragging any corner handle (0, 2, 4, 6) to preserve original aspect ratio
                bool isCorner = _editHandleIndex == 0 || _editHandleIndex == 2 || _editHandleIndex == 4 || _editHandleIndex == 6;
                if (isCorner && (Keyboard.Modifiers & ModifierKeys.Shift) != 0 && _editDragStartRect.Width > 0 && _editDragStartRect.Height > 0)
                {
                    double aspect = (double)_editDragStartRect.Width / _editDragStartRect.Height;
                    int rawW = Math.Max(MinSelectionSize, Math.Abs(right - left));
                    int rawH = Math.Max(MinSelectionSize, Math.Abs(bottom - top));
                    if (rawW / aspect >= rawH)
                    {
                        rawH = Math.Max(MinSelectionSize, (int)Math.Round(rawW / aspect));
                    }
                    else
                    {
                        rawW = Math.Max(MinSelectionSize, (int)Math.Round(rawH * aspect));
                    }

                    switch (_editHandleIndex)
                    {
                        case 0: left = right - rawW; top = bottom - rawH; break;
                        case 2: right = left + rawW; top = bottom - rawH; break;
                        case 4: right = left + rawW; bottom = top + rawH; break;
                        case 6: left = right - rawW; bottom = top + rawH; break;
                    }
                    left = Math.Max(0, Math.Min(_screenBounds.Width - MinSelectionSize, left));
                    top = Math.Max(0, Math.Min(_screenBounds.Height - MinSelectionSize, top));
                    right = Math.Max(left + MinSelectionSize, Math.Min(_screenBounds.Width, right));
                    bottom = Math.Max(top + MinSelectionSize, Math.Min(_screenBounds.Height, bottom));
                }

                int normL = Math.Min(left, right);
                int normR = Math.Max(left, right);
                int normT = Math.Min(top, bottom);
                int normB = Math.Max(top, bottom);

                int w = Math.Max(MinSelectionSize, normR - normL);
                int h = Math.Max(MinSelectionSize, normB - normT);
                ApplySelectionRectChange(new NativeRect(normL, normT, w, h), refreshObfuscateSource: false);
                e.Handled = true;
                return;
            }

            // Update cursor when hovering over outer selection handles
            if (!IsWithinElement(e.OriginalSource as DependencyObject, ToolbarHost) && !AnnotationHost.IsEditingText)
            {
                int h = HitTestSelectionHandle(rootPt);
                if (h >= 0)
                {
                    Cursor = h switch
                    {
                        0 or 4 => Cursors.SizeNWSE,
                        2 or 6 => Cursors.SizeNESW,
                        1 or 5 => Cursors.SizeNS,
                        _ => Cursors.SizeWE
                    };
                }
                else
                {
                    var selRect = new Rect(_editSelectionRect.X, _editSelectionRect.Y, _editSelectionRect.Width, _editSelectionRect.Height);
                    Cursor = selRect.Contains(rootPt) && AnnotationHost.ActiveTool == AnnotationToolKind.Select
                        ? Cursors.SizeAll
                        : Cursors.Arrow;
                }
            }
        }

        private void OnLumeShotPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isEditingSelection || _editDragMode == EditDragMode.None) return;

            if (IsMouseCaptured)
            {
                ReleaseMouseCapture();
            }
            _editDragMode = EditDragMode.None;
            _editHandleIndex = -1;
            // Ensure Obfuscate source crop is always fresh after move/resize finishes
            AnnotationHost.SourceBitmap = CreateCroppedSource(_editSelectionRect);
            Cursor = Cursors.Arrow;
            e.Handled = true;
        }

        private void OnLumeShotPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (IsWithinElement(e.OriginalSource as DependencyObject, ToolbarHost)
                || IsWithinElement(e.OriginalSource as DependencyObject, OcrToolbarHost))
            {
                return;
            }

            e.Handled = true;

            if (!_isEditingSelection)
            {
                if (_activeTool is TextCaptureTool)
                {
                    HandleCaptureOcrProgressiveUndo();
                    return;
                }
                // Snipaste habit: right-click before selecting immediately cancels capture
                Cancel();
                return;
            }

            // Progressive right-click undo: text edit -> deselect item -> reset tool -> re-select region
            if (AnnotationHost.IsEditingText)
            {
                AnnotationHost.CommitInlineText();
            }
            else if (AnnotationHost.SelectedItem != null)
            {
                AnnotationHost.ClearSelection();
            }
            else if (AnnotationHost.ActiveTool != AnnotationToolKind.Select)
            {
                AnnotationHost.ActiveTool = AnnotationToolKind.Select;
            }
            else
            {
                ExitEditMode();
            }
        }

        private bool HandleEditModeKeyDown(Key key, ModifierKeys modifiers)
        {
            if (AnnotationHost.IsEditingText)
            {
                // Let the inline TextBox and Chinese IME receive every keystroke unhindered
                return false;
            }

            bool ctrl = (modifiers & ModifierKeys.Control) != 0;
            bool shift = (modifiers & ModifierKeys.Shift) != 0;
            bool alt = (modifiers & ModifierKeys.Alt) != 0;

            if (ctrl && !alt)
            {
                switch (key)
                {
                    case Key.C:
                        ConfirmEdit(CaptureConfirmAction.Copy);
                        return true;
                    case Key.S:
                        ConfirmEdit(CaptureConfirmAction.Save);
                        return true;
                    case Key.Z:
                        if (shift) AnnotationHost.Redo();
                        else AnnotationHost.Undo();
                        return true;
                    case Key.Y:
                        AnnotationHost.Redo();
                        return true;
                }
            }

            if (!ctrl && !alt)
            {
                switch (key)
                {
                    case Key.R:
                        CycleRecentCaptureRegion();
                        return true;
                    case Key.T:
                        ConfirmEdit(CaptureConfirmAction.Ocr);
                        return true;
                    case Key.Enter:
                        ConfirmEdit(CaptureConfirmAction.Copy);
                        return true;
                    case Key.F3:
                        ConfirmEdit(CaptureConfirmAction.Pin);
                        return true;
                    case Key.Delete:
                    case Key.Back:
                        AnnotationHost.DeleteSelected();
                        return true;
                    case Key.Escape:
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
                            Cancel();
                        }
                        return true;

                    // Quick tool switching 1..8
                    case Key.D1: ToggleTool(AnnotationToolKind.Rectangle); return true;
                    case Key.D2: ToggleTool(AnnotationToolKind.Ellipse); return true;
                    case Key.D3: ToggleTool(AnnotationToolKind.Arrow); return true;
                    case Key.D4: ToggleTool(AnnotationToolKind.Line); return true;
                    case Key.D5: ToggleTool(AnnotationToolKind.Freehand); return true;
                    case Key.D6: ToggleTool(AnnotationToolKind.Obfuscate); return true;
                    case Key.D7: ToggleTool(AnnotationToolKind.Text); return true;
                    case Key.D8: ToggleTool(AnnotationToolKind.StepNumber); return true;

                    // 1px selection nudging (Arrows / WASD), Shift+Arrows/WASD for 1px resize
                    case Key.Left:
                    case Key.A:
                        NudgeEditSelection(-1, 0, shift);
                        return true;
                    case Key.Right:
                    case Key.D:
                        NudgeEditSelection(1, 0, shift);
                        return true;
                    case Key.Up:
                    case Key.W:
                        NudgeEditSelection(0, -1, shift);
                        return true;
                    case Key.Down:
                    case Key.S:
                        NudgeEditSelection(0, 1, shift);
                        return true;
                }
            }

            return true;
        }

        internal bool CycleRecentCaptureRegion()
        {
            if (_closed || _finishing)
            {
                return false;
            }

            var history = CaptureRegionHistory.GetSnapshot();
            if (history.Count == 0)
            {
                CinemaOsdWindow.ShowMessage("暂无历史截取范围", 1400);
                return true;
            }

            if (_isEditingSelection && AnnotationHost.HasAnnotations)
            {
                CinemaOsdWindow.ShowMessage("当前已有标注 · 撤销或右键重选后再按 R 切换", 1600);
                return true;
            }

            _regionHistoryCursor = (_regionHistoryCursor + 1) % history.Count;
            var screenRect = history[_regionHistoryCursor];
            var localRect = ClampSelectionRect(new NativeRect(
                screenRect.X - _screenBounds.X,
                screenRect.Y - _screenBounds.Y,
                screenRect.Width,
                screenRect.Height));

            if (!_isEditingSelection)
            {
                TryEnterEditMode(localRect, null);
            }
            else
            {
                ApplySelectionRectChange(localRect, refreshObfuscateSource: true);
            }

            CinemaOsdWindow.ShowMessage($"历史选区 ({_regionHistoryCursor + 1}/{history.Count}) · {localRect.Width} × {localRect.Height}", 1400);
            return true;
        }

        private void ToggleTool(AnnotationToolKind tool)
        {
            AnnotationHost.ActiveTool = AnnotationHost.ActiveTool == tool ? AnnotationToolKind.Select : tool;
        }

        private void NudgeEditSelection(int dx, int dy, bool resizeEdge)
        {
            var r = _editSelectionRect;
            if (resizeEdge)
            {
                int w = Math.Max(MinSelectionSize, Math.Min(_screenBounds.Width - r.X, r.Width + dx));
                int h = Math.Max(MinSelectionSize, Math.Min(_screenBounds.Height - r.Y, r.Height + dy));
                ApplySelectionRectChange(new NativeRect(r.X, r.Y, w, h), refreshObfuscateSource: true);
            }
            else
            {
                int nx = Math.Max(0, Math.Min(_screenBounds.Width - r.Width, r.X + dx));
                int ny = Math.Max(0, Math.Min(_screenBounds.Height - r.Height, r.Y + dy));
                ApplySelectionRectChange(new NativeRect(nx, ny, r.Width, r.Height), refreshObfuscateSource: true);
            }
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

        #endregion

        #region Interactive OCR Mode (T)

        private void WireTextCaptureTool(TextCaptureTool textTool)
        {
            if (ReferenceEquals(_wiredTextTool, textTool)) return;
            UnwireTextCaptureTool();
            _wiredTextTool = textTool;
            if (_wiredTextTool != null)
            {
                _wiredTextTool.StateChanged += OnCaptureOcrStateChanged;
                _wiredTextTool.QuickCopyLineRequested += ConfirmCaptureOcrCopy;
            }
        }

        private void UnwireTextCaptureTool()
        {
            if (_wiredTextTool != null)
            {
                _wiredTextTool.StateChanged -= OnCaptureOcrStateChanged;
                _wiredTextTool.QuickCopyLineRequested -= ConfirmCaptureOcrCopy;
                _wiredTextTool = null;
            }
        }

        private void OnActiveToolChangedForLumeShot()
        {
            if (!_isEditingSelection && _activeTool is TextCaptureTool textTool)
            {
                WireTextCaptureTool(textTool);
                OcrToolbarHost.ExpandEditorDownward = false;
                OcrToolbarHost.Visibility = Visibility.Visible;
                SyncCaptureOcrToolbarFromTool(textTool);
                PositionCaptureOcrToolbar();
                OcrToolbarHost.PlayRevealAnimation();
            }
            else
            {
                if (OcrToolbarHost.IsEditorOpen)
                {
                    OcrToolbarHost.CloseEditor();
                }
                OcrToolbarHost.Visibility = Visibility.Collapsed;
            }
        }

        private void OnCaptureOcrStateChanged()
        {
            if (_closed || _isEditingSelection || _activeTool is not TextCaptureTool textTool)
            {
                return;
            }
            SyncCaptureOcrToolbarFromTool(textTool);
            PositionCaptureOcrToolbar();
        }

        private void SyncCaptureOcrToolbarFromTool(TextCaptureTool textTool)
        {
            if (textTool.IsRecognizing && textTool.Model.LineCount == 0)
            {
                OcrToolbarHost.SetRecognizingState();
            }
            else
            {
                OcrToolbarHost.UpdateFromModel(textTool.Model);
                if (OcrToolbarHost.IsEditorOpen)
                {
                    OcrToolbarHost.SyncEditorTextIfOpen(textTool.Model.BuildSelectedText(fallbackToAllIfEmpty: true));
                }
            }
        }

        private void PositionCaptureOcrToolbar()
        {
            if (OcrToolbarHost.Visibility != Visibility.Visible) return;
            OcrToolbarHost.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            var mon = GetMonitorBounds();
            double margin = Math.Round(24.0 * _dpiScale);
            double edge = Math.Round(10.0 * _dpiScale);
            double tbW = OcrToolbarHost.DesiredSize.Width;
            double tbH = OcrToolbarHost.DesiredSize.Height;
            double x = mon.Left + (mon.Width - tbW) / 2.0;
            double y = mon.Bottom - tbH - margin;
            x = Math.Max(mon.Left + edge, Math.Min(mon.Right - edge - tbW, x));
            y = Math.Max(mon.Top + edge, Math.Min(mon.Bottom - edge - tbH, y));
            Canvas.SetLeft(OcrToolbarHost, Math.Round(x));
            Canvas.SetTop(OcrToolbarHost, Math.Round(y));
        }

        private void ToggleCaptureOcrEditor()
        {
            if (_activeTool is not TextCaptureTool textTool || textTool.Model.LineCount == 0) return;
            if (OcrToolbarHost.IsEditorOpen)
            {
                OcrToolbarHost.CloseEditor();
            }
            else
            {
                OcrToolbarHost.OpenEditor(textTool.Model.BuildSelectedText(fallbackToAllIfEmpty: true));
            }
        }

        private void HandleCaptureOcrProgressiveUndo()
        {
            if (OcrToolbarHost.IsEditorOpen)
            {
                OcrToolbarHost.CloseEditor();
                return;
            }
            if (_activeTool is TextCaptureTool textTool && textTool.Model.HasSelection)
            {
                textTool.Model.ClearSelection();
                return;
            }
            Cancel();
        }

        internal void ConfirmCaptureOcrCopy(string editorTextOverride)
        {
            if (_closed || _finishing || _activeTool is not TextCaptureTool textTool)
            {
                return;
            }

            string text = editorTextOverride
                ?? OcrToolbarHost.GetActiveEditorTextOrNull()
                ?? textTool.Model.BuildSelectedText(fallbackToAllIfEmpty: true);

            if (string.IsNullOrWhiteSpace(text))
            {
                CinemaOsdWindow.ShowMessage("暂无可复制的文字", 1400);
                return;
            }

            OcrToolbarHost.CloseEditor();
            PreExtractedOcrText = text;
            ConfirmAction = CaptureConfirmAction.Ocr;
            _captureRect = textTool.GetSelectionBoundsOrFallback();
            _usedCaptureMode = CaptureMode.Text;
            Finish(true);
        }

        internal void ConfirmCaptureOcrPinText(string editorTextOverride)
        {
            if (_closed || _finishing || _activeTool is not TextCaptureTool textTool)
            {
                return;
            }

            string text = editorTextOverride
                ?? OcrToolbarHost.GetActiveEditorTextOrNull()
                ?? textTool.Model.BuildSelectedText(fallbackToAllIfEmpty: true);

            if (string.IsNullOrWhiteSpace(text))
            {
                CinemaOsdWindow.ShowMessage("暂无可贴为便签的文字", 1400);
                return;
            }

            OcrToolbarHost.CloseEditor();
            var ui = SimpleServiceProvider.Current.GetInstance<IUiDispatcher>(isOptional: true);
            Cancel();
            if (ui != null)
            {
                ui.InvokeAsync(() =>
                {
                    var notePin = new TextPinWindow(text);
                    notePin.Show();
                    CinemaOsdWindow.ShowMessage("已将识别文字贴为便签", 1800);
                }).FireAndLog("Pin interactive OCR text as TextPinWindow", Log);
            }
            else
            {
                _ = Dispatcher.BeginInvoke(new Action(() =>
                {
                    var notePin = new TextPinWindow(text);
                    notePin.Show();
                    CinemaOsdWindow.ShowMessage("已将识别文字贴为便签", 1800);
                }), System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }

        /// <summary>
        /// Handles keyboard input in CaptureWindow T mode:
        /// returns true when consumed, false to pass straight through to the inline TextBox editor, or null to let standard tool bindings run.
        /// </summary>
        private bool? HandleOcrModeKeyDown(Key key, ModifierKeys modifiers)
        {
            if (OcrToolbarHost.IsEditorOpen)
            {
                return false;
            }

            if (_activeTool is not TextCaptureTool textTool)
            {
                return null;
            }

            if (key is Key.LeftShift or Key.RightShift)
            {
                if (textTool.IsDragging)
                {
                    RedrawForeground();
                }
                return true;
            }

            bool ctrl = (modifiers & ModifierKeys.Control) != 0;
            bool alt = (modifiers & ModifierKeys.Alt) != 0;

            if (ctrl && !alt)
            {
                switch (key)
                {
                    case Key.A:
                        textTool.Model.ToggleSelectAll();
                        return true;
                    case Key.C:
                        ConfirmCaptureOcrCopy(null);
                        return true;
                }
            }

            if (!ctrl && !alt && (modifiers & ModifierKeys.Shift) == 0)
            {
                switch (key)
                {
                    case Key.Enter:
                        ConfirmCaptureOcrCopy(null);
                        return true;
                    case Key.E:
                        ToggleCaptureOcrEditor();
                        return true;
                    case Key.F3:
                        ConfirmCaptureOcrPinText(null);
                        return true;
                    case Key.Escape:
                        HandleCaptureOcrProgressiveUndo();
                        return true;
                    case Key.T:
                        SwitchTool(_regionTool);
                        return true;
                }
            }

            return null;
        }

        #endregion
    }
}
