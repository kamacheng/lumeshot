using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Greenshot.Annotation;

namespace Greenshot.Pin
{
    /// <summary>
    /// Lightweight companion topmost window hosting the shared FloatingToolbar during secondary annotation on an ImagePinWindow.
    /// Keeps the toolbar unclipped even when the pinned screenshot is small.
    /// </summary>
    public partial class PinToolbarWindow : Window
    {
        private const int GwlExStyle = -20;
        private const int WsExToolWindow = 0x00000080;
        private const int WsExNoActivate = 0x08000000;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        private const uint MonitorDefaultToNearest = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRectWin32
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePt
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out NativeRectWin32 lpRect);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(NativePt pt, uint dwFlags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        public PinToolbarWindow(AnnotationCanvas canvas)
        {
            InitializeComponent();
            Toolbar.ShowPinButton = false;
            Toolbar.ConfirmLabel = "完成";
            Toolbar.AttachCanvas(canvas);
        }

        public FloatingToolbar FloatingToolbar => Toolbar;

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                int exStyle = GetWindowLong(hwnd, GwlExStyle);
                SetWindowLong(hwnd, GwlExStyle, exStyle | WsExToolWindow | WsExNoActivate);
            }
        }

        /// <summary>
        /// Positions the toolbar neatly below (or above if near screen bottom) the pinned window in exact physical screen pixels (mixed-DPI safe).
        /// </summary>
        public void RepositionRelativeTo(Window pinWindow, double shadowPad)
        {
            if (pinWindow == null || !IsVisible) return;

            var pinHwnd = new WindowInteropHelper(pinWindow).Handle;
            var tbHwnd = new WindowInteropHelper(this).Handle;
            if (pinHwnd == IntPtr.Zero || tbHwnd == IntPtr.Zero || !GetWindowRect(pinHwnd, out var pinRect))
            {
                return;
            }

            int centerScreenX = (pinRect.Left + pinRect.Right) / 2;
            int centerScreenY = (pinRect.Top + pinRect.Bottom) / 2;
            double monScale = 1.0;
            try
            {
                var hMon = MonitorFromPoint(new NativePt { X = centerScreenX, Y = centerScreenY }, MonitorDefaultToNearest);
                if (hMon != IntPtr.Zero && GetDpiForMonitor(hMon, 0, out uint dpiX, out _) == 0 && dpiX >= 96)
                {
                    monScale = dpiX / 96.0;
                }
            }
            catch
            {
                // Fallback 1.0
            }

            var work = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(centerScreenX, centerScreenY)).WorkingArea;
            int padPx = (int)Math.Round(shadowPad * monScale);
            int contentTop = pinRect.Top + padPx;
            int contentRight = pinRect.Right - padPx;
            int contentBottom = pinRect.Bottom - padPx;

            int outerPadX = (int)Math.Round(14.0 * monScale);
            int outerPadTop = (int)Math.Round(10.0 * monScale);
            int outerPadBottom = (int)Math.Round(18.0 * monScale);
            int gap = (int)Math.Round(8.0 * monScale);
            int edge = (int)Math.Round(6.0 * monScale);

            bool fitsBelow = contentBottom + gap + (int)Math.Round(88.0 * monScale) <= work.Bottom;
            Toolbar.ExpandUpward = !fitsBelow;
            UpdateLayout();

            double tbDipW = ActualWidth > 0 ? ActualWidth : DesiredSize.Width;
            double tbDipH = ActualHeight > 0 ? ActualHeight : DesiredSize.Height;
            int tbW = (int)Math.Round(tbDipW * monScale);
            int tbH = (int)Math.Round(tbDipH * monScale);

            int targetX = contentRight - (tbW - outerPadX);
            if (targetX + outerPadX < work.Left + edge)
            {
                targetX = work.Left + edge - outerPadX;
            }
            if (targetX + tbW - outerPadX > work.Right - edge)
            {
                targetX = work.Right - edge - tbW + outerPadX;
            }

            int targetY;
            if (fitsBelow)
            {
                targetY = contentBottom + gap - outerPadTop;
            }
            else if (contentTop - gap - (tbH - outerPadTop - outerPadBottom) >= work.Top + edge)
            {
                targetY = contentTop - gap - (tbH - outerPadBottom);
            }
            else
            {
                targetY = work.Bottom - tbH + outerPadBottom - gap;
            }

            SetWindowPos(tbHwnd, IntPtr.Zero, targetX, targetY, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
        }

        protected override void OnClosed(EventArgs e)
        {
            Toolbar.DetachCanvas();
            base.OnClosed(e);
        }
    }
}
