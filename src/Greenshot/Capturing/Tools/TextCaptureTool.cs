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

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Dapplo.Windows.Common.Extensions;
using Dapplo.Windows.Common.Structs;
using Dapplo.Windows.User32;
using Greenshot.Base.Core;
using Greenshot.Base.Interfaces.Capture;
using Greenshot.Base.Interfaces.Ocr;
using Greenshot.Base.Interfaces.Plugin;
using Greenshot.Base.Languages;
using Greenshot.Base.Threading;
using Greenshot.Ocr;
using CaptureMode = Greenshot.Base.Interfaces.CaptureMode;

namespace Greenshot.Capturing.Tools
{
    /// <summary>
    /// Interactive cumulative OCR text selector for CaptureWindow (T mode).
    /// Shares the exact same selection state machine and 3-state vector renderer as ImagePinWindow:
    /// - Single-click text box: toggle whole line (effortless skip-line multi-select, no Ctrl needed)
    /// - Double-click text box: instant copy that line &amp; exit
    /// - Drag across lines / from blank space: whole-line marquee batch add (Shift+drag for multi-line word level)
    /// - Horizontal drag inside a single text box: intra-line word/character sweeping
    /// - Click empty space: clear selection
    /// </summary>
    public class TextCaptureTool : CaptureTool
    {
        private static readonly TimeSpan OcrHintDelay = TimeSpan.FromMilliseconds(300);

        private readonly OcrSelectionModel _model = new OcrSelectionModel();
        private IOcrLineFeature _hoveredLine;
        private IOcrLineFeature _dragAnchorLine;
        private bool _isDragging;
        private bool _doubleClickHandled;
        private Point _dragStart;
        private Rect _dragRect = Rect.Empty;

        private Task _pendingOcr;
        private bool _isRecognizing;
        private bool _showOcrHint;
        private readonly System.Diagnostics.Stopwatch _ocrHintTime = new();
        private DispatcherTimer _ocrHintTimer;
        private NativePoint _ocrHintOffset = new(ZoomerPlacement.Distance, ZoomerPlacement.Distance);
        // The screens the OCR reads one after the other, and how many are read: the hint says which one it reads
        private int _ocrParts;
        private int _ocrPartsRead;

        public TextCaptureTool()
        {
            _model.SelectionChanged += () =>
            {
                if (Host?.ActiveTool == this)
                {
                    Host.RedrawForeground();
                    StateChanged?.Invoke();
                }
            };
        }

        public override CaptureMode Mode => CaptureMode.Text;

        /// <summary>
        /// Keep T mode uncluttered: no circular magnifier chasing the cursor over text lines.
        /// </summary>
        public override bool ShowsZoomer => false;

        /// <summary>
        /// Keep T mode clean: text boxes themselves act as direct targets.
        /// </summary>
        public override bool ShowsCrosshair => false;

        public OcrSelectionModel Model => _model;

        public IOcrLineFeature HoveredLine => _hoveredLine;

        public bool IsDragging => _isDragging;

        public bool IsRecognizing => _isRecognizing;

        public event Action StateChanged;

        public event Action<string> QuickCopyLineRequested;

        /// <summary>
        /// T switches to this tool from every other tool.
        /// </summary>
        public override void Attach(ICaptureToolHost host)
        {
            base.Attach(host);
            host.RegisterKey(this, Key.T, ModifierKeys.None, () => Texts.Core.CaptureKeyText, () => host.ActivateTool(this));
        }

        public override void Activate(ICaptureToolHost host)
        {
            base.Activate(host);
            host.HideSelection();
            host.ClearLabels();
            _hoveredLine = null;
            _dragAnchorLine = null;
            _isDragging = false;
            _doubleClickHandled = false;
            _dragRect = Rect.Empty;
            _model.SyncLines(GetOcrLines());
            _isRecognizing = _model.LineCount == 0;
            StateChanged?.Invoke();

            // After the window is shown, the OCR can take a moment
            _ = Dispatcher.CurrentDispatcher.BeginInvoke(new Action(EnsureOcr), DispatcherPriority.ContextIdle);
        }

        public override void Deactivate()
        {
            HideOcrHint();
            _isRecognizing = false;
            _isDragging = false;
            _doubleClickHandled = false;
            _hoveredLine = null;
            _dragAnchorLine = null;
            _dragRect = Rect.Empty;
            _model.ClearSelection();
            base.Deactivate();
        }

        public void SyncModelFromFeatures()
        {
            if (Host == null) return;
            _model.SyncLines(GetOcrLines());
            if (Host.ActiveTool == this)
            {
                if (!_isDragging)
                {
                    _hoveredLine = _model.FindLineAt(ToPoint(Host.CursorPosition));
                }
                if (_model.LineCount > 0 && (_pendingOcr == null || _pendingOcr.IsCompleted))
                {
                    _isRecognizing = false;
                }
                StateChanged?.Invoke();
            }
        }

        public NativeRect GetSelectionBoundsOrFallback()
        {
            double minX = double.PositiveInfinity;
            double minY = double.PositiveInfinity;
            double maxX = double.NegativeInfinity;
            double maxY = double.NegativeInfinity;

            bool anySelected = _model.HasSelection;
            var lines = _model.Lines;
            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                if (anySelected && !_model.IsLineSelected(line)) continue;
                var b = line.Bounds;
                if (b.Width <= 0 || b.Height <= 0) continue;
                minX = Math.Min(minX, b.X);
                minY = Math.Min(minY, b.Y);
                maxX = Math.Max(maxX, b.Right);
                maxY = Math.Max(maxY, b.Bottom);
            }

            if (double.IsInfinity(minX) || maxX <= minX || maxY <= minY)
            {
                return new NativeRect(0, 0, 1, 1);
            }

            int maxW = Math.Max(1, Host?.ScreenBounds.Width ?? (int)Math.Ceiling(maxX));
            int maxH = Math.Max(1, Host?.ScreenBounds.Height ?? (int)Math.Ceiling(maxY));
            int x = Math.Max(0, Math.Min(maxW - 1, (int)Math.Floor(minX)));
            int y = Math.Max(0, Math.Min(maxH - 1, (int)Math.Floor(minY)));
            int w = Math.Max(1, Math.Min(maxW - x, (int)Math.Ceiling(maxX) - x));
            int h = Math.Max(1, Math.Min(maxH - y, (int)Math.Ceiling(maxY) - y));
            return new NativeRect(x, y, w, h);
        }

        public bool HandleMouseDown(int clickCount)
        {
            if (_model.LineCount == 0)
            {
                return false;
            }

            var pt = ToPoint(Host.CursorPosition);

            // Double-click any text box -> instant copy that single line & exit
            if (clickCount == 2)
            {
                var clickedLine = _model.FindLineAt(pt);
                if (clickedLine != null)
                {
                    _doubleClickHandled = true;
                    string singleText = _model.BuildSingleLineText(clickedLine);
                    if (!string.IsNullOrWhiteSpace(singleText))
                    {
                        QuickCopyLineRequested?.Invoke(singleText);
                        return true;
                    }
                }
            }

            _doubleClickHandled = false;
            _dragStart = pt;
            _dragAnchorLine = _model.FindLineAt(pt);
            _dragRect = new Rect(pt, pt);
            _isDragging = true;
            Host.RedrawForeground();
            return false;
        }

        public override void OnMouseDown()
        {
            HandleMouseDown(1);
        }

        public override void OnMouseMove()
        {
            var cur = ToPoint(Host.CursorPosition);
            if (_isDragging)
            {
                _dragRect = new Rect(
                    Math.Min(_dragStart.X, cur.X),
                    Math.Min(_dragStart.Y, cur.Y),
                    Math.Abs(cur.X - _dragStart.X),
                    Math.Abs(cur.Y - _dragStart.Y));
                Host.RedrawForeground();
                return;
            }

            var hoveredLine = _model.FindLineAt(cur);
            bool redraw = _showOcrHint || !ReferenceEquals(hoveredLine, _hoveredLine);
            _hoveredLine = hoveredLine;
            if (redraw)
            {
                Host.RedrawForeground();
            }
        }

        public override void OnMouseUp()
        {
            if (_doubleClickHandled)
            {
                _doubleClickHandled = false;
                return;
            }
            if (!_isDragging)
            {
                return;
            }

            _isDragging = false;
            var end = ToPoint(Host.CursorPosition);
            var dragged = new Rect(
                Math.Min(_dragStart.X, end.X),
                Math.Min(_dragStart.Y, end.Y),
                Math.Abs(end.X - _dragStart.X),
                Math.Abs(end.Y - _dragStart.Y));
            _dragRect = Rect.Empty;
            var anchor = _dragAnchorLine;
            _dragAnchorLine = null;

            if (dragged.Width >= 4 || dragged.Height >= 4)
            {
                bool shiftHeld = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                if (!_model.CommitDrag(dragged, anchor, shiftHeld))
                {
                    Host.RedrawForeground();
                }
                return;
            }

            // Single click: toggle whole line (cumulative skip-line selection), or click empty space to clear selection
            var clickedLine = _model.FindLineAt(end);
            if (clickedLine != null)
            {
                _model.ToggleLine(clickedLine);
            }
            else
            {
                _model.ClearSelection();
            }
            Host.RedrawForeground();
        }

        /// <summary>
        /// The outlines of all text lines: they only change when text was found, the mouse doesn't redraw them
        /// </summary>
        public override void DrawBackground(DrawingContext drawingContext)
        {
            OcrSelectionRenderer.DrawBackgroundLines(drawingContext, _model, 1.0);
        }

        /// <summary>
        /// The committed amber selections, hovered line or live drag preview, and the OCR busy hint
        /// </summary>
        public override void Draw(DrawingContext drawingContext)
        {
            if (_showOcrHint)
            {
                DrawOcrHint(drawingContext);
            }
            bool shiftHeld = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            OcrSelectionRenderer.DrawInteractiveState(drawingContext, _model, _hoveredLine, _isDragging, _dragRect, _dragAnchorLine, shiftHeld, 1.0);
        }

        private List<IOcrLineFeature> GetOcrLines()
        {
            if (Host?.Capture?.CaptureDetails == null)
            {
                return new List<IOcrLineFeature>();
            }
            var features = Host.Capture.CaptureDetails.Features;
            lock (features)
            {
                return features.OfType<IOcrLineFeature>().ToList();
            }
        }

        private static Point ToPoint(NativePoint location) => new Point(location.X + 0.5, location.Y + 0.5);

        /// <summary>
        /// Start the OCR when it didn't run yet: the text read from the applications (UI Automation) leaves parts of the capture
        /// without text, the OCR adds those
        /// </summary>
        private void EnsureOcr()
        {
            if (Host?.ActiveTool != this)
            {
                return;
            }
            var captureDetails = Host.Capture.CaptureDetails;
            var processingTask = captureDetails.ProcessingTask;
            var ocrProvider = SimpleServiceProvider.Current.GetInstance<IOcrProvider>(isOptional: true);
            if (ocrProvider == null || !OcrLines.TryStartOcr(captureDetails))
            {
                if (processingTask != null && !processingTask.IsCompleted)
                {
                    _isRecognizing = true;
                    StateChanged?.Invoke();
                    ShowOcrHintAsync(processingTask).FireAndLog("Showing the OCR hint");
                }
                else
                {
                    _isRecognizing = false;
                    _model.SyncLines(GetOcrLines());
                    Host.Redraw();
                    StateChanged?.Invoke();
                }
                return;
            }
            // Started on the UI thread: the lines of each screen are merged and the window redrawn there
            _isRecognizing = true;
            StateChanged?.Invoke();
            var ocrTask = RunOcrAsync(ocrProvider);
            captureDetails.ProcessingTask = processingTask != null ? Task.WhenAll(processingTask, ocrTask) : ocrTask;
            ShowOcrHintAsync(ocrTask).FireAndLog("Showing the OCR hint");
        }

        /// <summary>
        /// When the OCR takes longer than a moment, a panel says that the text is being read, until it is done
        /// </summary>
        private async Task ShowOcrHintAsync(Task ocr)
        {
            var uiDispatcher = Dispatcher.CurrentDispatcher;
            _pendingOcr = ocr;
            var delay = Task.Delay(OcrHintDelay);
            var first = await Task.WhenAny(ocr, delay).ConfigureAwait(false);
            if (first == delay)
            {
                await uiDispatcher.InvokeAsync(() =>
                {
                    if (_pendingOcr == ocr && Host?.ActiveTool == this)
                    {
                        _showOcrHint = true;
                        StartOcrHintAnimation();
                    }
                });
            }
            // Failures are handled where the OCR runs, here only its end counts
            await Task.WhenAny(ocr).ConfigureAwait(false);
            await uiDispatcher.InvokeAsync(() =>
            {
                if (_pendingOcr == ocr)
                {
                    _isRecognizing = false;
                    HideOcrHint();
                    if (Host?.ActiveTool == this)
                    {
                        _model.SyncLines(GetOcrLines());
                        Host.Redraw();
                        StateChanged?.Invoke();
                    }
                }
            });
        }

        private void HideOcrHint()
        {
            _pendingOcr = null;
            if (!_showOcrHint)
            {
                return;
            }
            _showOcrHint = false;
            _ocrHintTimer?.Stop();
            Host?.RedrawForeground();
        }

        /// <summary>
        /// The mark in the hint turns, like the busy mark of the window tool, so it is clear that something happens
        /// </summary>
        private void StartOcrHintAnimation()
        {
            _ocrHintTime.Restart();
            if (_ocrHintTimer == null)
            {
                _ocrHintTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
                _ocrHintTimer.Tick += (_, _) =>
                {
                    if (!_showOcrHint || Host?.ActiveTool != this)
                    {
                        _ocrHintTimer.Stop();
                        return;
                    }
                    Host.RedrawForeground();
                };
            }
            _ocrHintTimer.Start();
            Host.RedrawForeground();
        }

        /// <summary>
        /// The hint next to the cursor, where the user looks: in a corner of the cursor which is on the monitor and not under the zoomer
        /// </summary>
        private void DrawOcrHint(DrawingContext drawingContext)
        {
            var style = Host.ToolStyle;
            // With several screens: which one is read now
            string hint = _ocrParts > 1 ? $"{Texts.Core.OcrRunning} ({Math.Min(_ocrPartsRead + 1, _ocrParts)}/{_ocrParts})" : Texts.Core.OcrRunning;
            var text = style.CreateText(hint, 10, bold: true);
            double padding = style.Scale(8);
            double radius = style.Scale(7);
            double markWidth = 2 * radius + padding;
            var size = new NativeSize((int)Math.Ceiling(markWidth + text.Width + 2 * padding), (int)Math.Ceiling(Math.Max(text.Height, 2 * radius) + 2 * padding));
            var cursor = Host.CursorPosition;
            _ocrHintOffset = ZoomerPlacement.GetOffset(cursor, _ocrHintOffset, size, Host.GetMonitorBounds(), new[] { Host.ZoomerBounds });
            var bounds = new Rect(cursor.X + _ocrHintOffset.X, cursor.Y + _ocrHintOffset.Y, size.Width, size.Height);
            style.DrawPanel(drawingContext, bounds);
            // An accent border: the hint has to be noticed
            double border = style.Scale(2);
            var accentRect = new Rect(bounds.X + border / 2, bounds.Y + border / 2, bounds.Width - border, bounds.Height - border);
            drawingContext.DrawRoundedRectangle(null, new Pen(style.Accent, border), accentRect, style.PanelCornerRadius, style.PanelCornerRadius);

            // The turning arc, once a second
            var center = new Point(bounds.X + padding + radius, bounds.Y + bounds.Height / 2);
            var angle = _ocrHintTime.ElapsedMilliseconds % 1000 * 2 * Math.PI / 1000;
            Point OnCircle(double a) => new(center.X + radius * Math.Cos(a), center.Y + radius * Math.Sin(a));
            var arc = new StreamGeometry();
            using (var context = arc.Open())
            {
                context.BeginFigure(OnCircle(angle), false, false);
                context.ArcTo(OnCircle(angle + 1.5 * Math.PI), new Size(radius, radius), 0, true, SweepDirection.Clockwise, true, false);
            }
            arc.Freeze();
            drawingContext.DrawGeometry(null, new Pen(style.Accent, style.Scale(2.5)), arc);

            drawingContext.DrawText(text, new Point(bounds.X + padding + markWidth, bounds.Y + (bounds.Height - text.Height) / 2));
        }

        /// <summary>
        /// The OCR screen by screen, the one under the cursor first: the lines of each screen are shown when it is read, the user doesn't
        /// wait for all screens. Text read from the application which comes later replaces the OCR lines under it (OcrLines.AddApplicationText).
        /// </summary>
        private async Task RunOcrAsync(IOcrProvider ocrProvider)
        {
            var uiDispatcher = Dispatcher.CurrentDispatcher;
            var capture = Host.Capture;
            var captureDetails = capture.CaptureDetails;
            var cropAreaWhenFound = captureDetails.CropArea;
            var parts = ScreensToRead(capture.Image.Width, capture.Image.Height);
            _ocrParts = parts.Count;
            _ocrPartsRead = 0;
            // Always marshal UI updates explicitly to uiDispatcher (safe even without SynchronizationContext)
#pragma warning disable RS0030 // R9: UI code, marshaled explicitly onto uiDispatcher
            var partRead = new Progress<IReadOnlyList<IOcrLineFeature>>(lines =>
            {
                _ = uiDispatcher.InvokeAsync(() =>
                {
                    _ocrPartsRead++;
                    if (lines.Count > 0)
                    {
                        // Cropped to the selection in the meantime: the lines are moved with it
                        OcrLines.AddRecognized(captureDetails, lines, cropAreaWhenFound);
                        if (captureDetails is CaptureDetails concreteDetails)
                        {
                            concreteDetails.NotifyFeaturesChanged();
                        }
                    }
                    if (Host?.ActiveTool != this)
                    {
                        return;
                    }
                    _model.SyncLines(GetOcrLines());
                    // The line under the cursor can be there now, without a move of the mouse
                    if (!_isDragging)
                    {
                        _hoveredLine = _model.FindLineAt(ToPoint(Host.CursorPosition));
                    }
                    Host.Redraw();
                    StateChanged?.Invoke();
                });
            });
#pragma warning restore RS0030
            try
            {
                await ocrProvider.DoOcrAsync(capture.Image, parts, partRead, () => ApplicationTextAreas(captureDetails, cropAreaWhenFound)).ConfigureAwait(false);
            }
            finally
            {
                _ocrParts = 0;
                _isRecognizing = false;
            }
            await uiDispatcher.InvokeAsync(() =>
            {
                if (Host?.ActiveTool == this)
                {
                    _model.SyncLines(GetOcrLines());
                    Host.Redraw();
                    StateChanged?.Invoke();
                }
            });
        }

        /// <summary>
        /// Where the text read from the applications is, in pixels of the image the OCR reads: the OCR doesn't need to read it again. Asked
        /// from the OCR thread.
        /// </summary>
        private static IReadOnlyList<NativeRect> ApplicationTextAreas(Greenshot.Base.Interfaces.ICaptureDetails captureDetails, NativeRect cropAreaWhenFound)
        {
            // Cropped in the meantime: back to the pixels of the image the OCR reads (as OcrLines.AddRecognized)
            int dx = captureDetails.CropArea.X - cropAreaWhenFound.X, dy = captureDetails.CropArea.Y - cropAreaWhenFound.Y;
            return OcrLines.Find(captureDetails)
                .Where(line => line.Source == TextSource.UiAutomation)
                .Select(line => line.Bounds.Offset(dx, dy))
                .ToList();
        }

        /// <summary>
        /// The screens in the capture of the whole screen, the one under the cursor first; any other capture is read as one
        /// </summary>
        private List<NativeRect> ScreensToRead(int width, int height)
        {
            var screenBounds = Host.ScreenBounds;
            if (screenBounds.Width != width || screenBounds.Height != height)
            {
                return OcrParts.Within(null, width, height);
            }
            var screens = DisplayInfo.AllDisplayInfos.Select(display => display.Bounds.Offset(-screenBounds.X, -screenBounds.Y));
            return OcrParts.CursorScreenFirst(screens, Host.CursorPosition, width, height);
        }
    }
}
