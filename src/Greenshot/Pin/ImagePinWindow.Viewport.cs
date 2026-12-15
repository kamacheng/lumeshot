using System;
using System.Windows;
using SystemInformation = System.Windows.Forms.SystemInformation;
using System.Windows.Input;
using System.Windows.Interop;

namespace Greenshot.Pin
{
    public partial class ImagePinWindow
    {
        // The system clamps a top-level window to its maximum track size without moving its
        // origin. Keep the full image in layout coordinates and allocate only a desktop-sized
        // layered surface when it would overflow. Values here are physical pixels.
        private RECT _crop;
        private Point? _panCenter;
        private System.Drawing.Point _panStart;
        private bool IsCropped => (_crop.Left | _crop.Top | _crop.Right | _crop.Bottom) != 0;

        private static int CropAxis(int origin, int length, int desktopStart, int desktopLength, int trackLimit, out int end)
        {
            int limit = Math.Max(desktopLength, trackLimit);
            int extra = Math.Max(0, length - limit);
            int start = Math.Min(extra, Math.Max(0, desktopStart - (limit - desktopLength) / 2 - origin));
            end = extra - start;
            return start;
        }

        private void PlacePinWindow(IntPtr hwnd, int x, int y, int width, int height, int pad, double scaleX, double scaleY)
        {
            var desktop = SystemInformation.VirtualScreen;
            var limit = SystemInformation.MaxWindowTrackSize;
            _crop.Left = CropAxis(x, width, desktop.Left, desktop.Width, limit.Width, out _crop.Right);
            _crop.Top = CropAxis(y, height, desktop.Top, desktop.Height, limit.Height, out _crop.Bottom);
            PinSurface.Margin = new Thickness((pad - _crop.Left) / scaleX, (pad - _crop.Top) / scaleY,
                (pad - _crop.Right) / scaleX, (pad - _crop.Bottom) / scaleY);
            var offset = PinZoomProxy.GetHudOffset(x, y, width, height, pad);
            HudOffset.X = offset.X / scaleX;
            HudOffset.Y = offset.Y / scaleY;
            // A software shadow on the entire off-screen image can cost much more than the visible bitmap.
            ShadowLayer.Visibility = _showShadow && !IsCropped ? Visibility.Visible : Visibility.Collapsed;
            SetWindowPos(hwnd, IntPtr.Zero, x + _crop.Left, y + _crop.Top, width - _crop.Left - _crop.Right,
                height - _crop.Top - _crop.Bottom, SwpNoZOrder | SwpNoActivate);
        }

        private bool TryGetPinBounds(IntPtr hwnd, out RECT bounds)
        {
            if (!GetWindowRect(hwnd, out bounds) || bounds.Right <= bounds.Left || bounds.Bottom <= bounds.Top)
                return false;
            bounds.Left -= _crop.Left;
            bounds.Top -= _crop.Top;
            bounds.Right += _crop.Right;
            bounds.Bottom += _crop.Bottom;
            return true;
        }

        // DragMove only moves the native viewport. Pan the image itself while either axis is cropped.
        private void MovePin()
        {
            if (IsCropped && TryGetPinBounds(new WindowInteropHelper(this).Handle, out var bounds))
            {
                _panStart = System.Windows.Forms.Cursor.Position;
                if (CaptureMouse())
                    _panCenter = new Point((bounds.Left + bounds.Right) * 0.5, (bounds.Top + bounds.Bottom) * 0.5);
                return;
            }
            try { DragMove(); } catch (InvalidOperationException) { }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_panCenter.HasValue || !IsMouseCaptured) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                ReleaseMouseCapture();
                return;
            }
            var cursor = System.Windows.Forms.Cursor.Position;
            var anchor = _panCenter.Value + new Vector(cursor.X - _panStart.X, cursor.Y - _panStart.Y);
            PositionZoomWindow(_zoom, true, anchor);
            e.Handled = true;
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (_panCenter.HasValue && IsMouseCaptured) ReleaseMouseCapture();
            base.OnMouseLeftButtonUp(e);
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            _panCenter = null;
            base.OnLostMouseCapture(e);
        }
    }
}
