using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Greenshot.Base.Core;
using Greenshot.Base.Interfaces.Ocr;
using Greenshot.Base.Interfaces.Plugin;
using Bitmap = System.Drawing.Bitmap;

namespace Greenshot.Ocr
{
    /// <summary>Text selection in the original image's pixel coordinates, shared by region captures and pins.</summary>
    public sealed class OcrImageOverlay : FrameworkElement
    {
        private CancellationTokenSource _read;
        private IOcrLineFeature _hover;
        private IOcrLineFeature _anchor;
        private Point _start;
        private Rect _drag = Rect.Empty;

        internal OcrSelectionModel Model { get; } = new OcrSelectionModel();
        internal event Action<string> QuickCopy;
        internal bool Dragging => !_drag.IsEmpty;
        internal double InverseScale { get; set; } = 1;

        public OcrImageOverlay()
        {
            Model.SelectionChanged += InvalidateVisual;
        }

        internal async Task<List<IOcrLineFeature>> RecognizeAsync(Func<Bitmap> render, OcrActionToolbar actions,
            Action<List<IOcrLineFeature>> cache = null)
        {
            CancelRead();
            using var session = new CancellationTokenSource();
            _read = session;
            try
            {
                // Give the recognizing state a frame, then capture the merged image on its owning dispatcher.
                await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
                session.Token.ThrowIfCancellationRequested();
                var provider = SimpleServiceProvider.Current.GetInstance<IOcrProvider>(isOptional: true);
                if (provider == null)
                {
                    actions.SetUnavailable("文字识别不可用");
                    return new List<IOcrLineFeature>();
                }
                using var snapshot = render() ?? throw new InvalidOperationException("No image available for OCR");
#pragma warning disable RS0030 // The private snapshot outlives the window and can be converted off the UI thread.
                var lines = await Task.Run(() => provider.DoOcrAsync(snapshot, null, null, null,
                    cancellationToken: session.Token), session.Token) ?? new List<IOcrLineFeature>();
#pragma warning restore RS0030
                // Even providers without cancellation support cannot publish to a new or closed selection.
                if (_read == session)
                {
                    cache?.Invoke(lines);
                    Model.SetLines(lines);
                    return lines;
                }
            }
            catch (OperationCanceledException) when (session.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (_read == session)
                {
                    log4net.LogManager.GetLogger(typeof(OcrImageOverlay)).Warn("Could not read the edited image", ex);
                    actions.SetUnavailable("文字识别失败");
                }
            }
            finally
            {
                if (_read == session) _read = null;
            }
            return new List<IOcrLineFeature>();
        }

        internal void CancelRead()
        {
            var active = _read;
            _read = null;
            active?.Cancel();
        }

        internal void Reset()
        {
            CancelRead();
            _anchor = _hover = null;
            _drag = Rect.Empty;
            if (IsMouseCaptured) ReleaseMouseCapture();
            Cursor = Cursors.Cross;
            Model.SetLines(null);
        }

        private Point Position(MouseEventArgs e)
        {
            var p = e.GetPosition(this);
            return new Point(Math.Max(0, Math.Min(ActualWidth, p.X)), Math.Max(0, Math.Min(ActualHeight, p.Y)));
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (Model.LineCount == 0) return;
            _start = Position(e);
            _anchor = Model.FindLineAt(_start);
            if (e.ClickCount == 2 && _anchor != null)
            {
                string text = Model.BuildSingleLineText(_anchor);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    QuickCopy?.Invoke(text);
                    return;
                }
            }
            if (CaptureMouse()) _drag = new Rect(_start, _start);
            InvalidateVisual();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (Model.LineCount == 0) return;
            var p = Position(e);
            if (Dragging) _drag = new Rect(_start, p);
            else
            {
                var line = Model.FindLineAt(p);
                if (ReferenceEquals(_hover, line)) return;
                _hover = line;
                Cursor = line == null ? Cursors.Cross : Cursors.Hand;
            }
            InvalidateVisual();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            if (Dragging || _hover == null) return;
            _hover = null;
            Cursor = Cursors.Cross;
            InvalidateVisual();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            _anchor = null;
            _drag = Rect.Empty;
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (!Dragging) return;
            e.Handled = true;
            var end = Position(e);
            var area = new Rect(_start, end);
            var anchor = _anchor;
            ReleaseMouseCapture();
            if (area.Width >= 4 || area.Height >= 4)
                Model.CommitDrag(area, anchor, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
            else if (Model.FindLineAt(end) is IOcrLineFeature line)
                Model.ToggleLine(line);
            else
                Model.ClearSelection();
        }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            if (Model.LineCount == 0) return;
            OcrSelectionRenderer.DrawBackgroundLines(dc, Model, InverseScale);
            OcrSelectionRenderer.DrawInteractiveState(dc, Model, _hover, Dragging, _drag, _anchor,
                (Keyboard.Modifiers & ModifierKeys.Shift) != 0, InverseScale);
        }
    }
}
