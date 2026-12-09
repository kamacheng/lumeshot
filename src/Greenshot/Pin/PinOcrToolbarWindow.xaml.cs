using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Greenshot.Ocr;

namespace Greenshot.Pin
{
    /// <summary>
    /// Lightweight companion topmost window hosting OcrActionToolbar outside ImagePinWindow so it never clips on small pins.
    /// Automatically toggles WS_EX_NOACTIVATE off when the inline text editor drawer opens so keyboard & IME input work natively.
    /// </summary>
    public partial class PinOcrToolbarWindow : Window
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

        public PinOcrToolbarWindow()
        {
            InitializeComponent();
        }

        public OcrActionToolbar ActionToolbar => Toolbar;

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            SetNoActivate(true);
        }

        public void SetNoActivate(bool noActivate)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            int exStyle = GetWindowLong(hwnd, GwlExStyle);
            exStyle |= WsExToolWindow;
            if (noActivate)
            {
                exStyle |= WsExNoActivate;
            }
            else
            {
                exStyle &= ~WsExNoActivate;
            }
            SetWindowLong(hwnd, GwlExStyle, exStyle);
        }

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
                // Fallback to 1.0
            }

            var work = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(centerScreenX, centerScreenY)).WorkingArea;
            int padPx = (int)Math.Round(shadowPad * monScale);
            int contentLeft = pinRect.Left + padPx;
            int contentTop = pinRect.Top + padPx;
            int contentRight = pinRect.Right - padPx;
            int contentBottom = pinRect.Bottom - padPx;

            UpdateLayout();
            var dpi = VisualTreeHelper.GetDpi(this);
            double tbScaleX = Math.Max(0.5, dpi.DpiScaleX);
            double tbScaleY = Math.Max(0.5, dpi.DpiScaleY);
            int marginLeft = (int)Math.Round(18 * tbScaleX);
            int marginTop = (int)Math.Round(12 * tbScaleY);
            int marginBottom = (int)Math.Round(20 * tbScaleY);
            int gap = (int)Math.Round(8 * monScale);
            int mainCapsulePx = (int)Math.Round(40 * tbScaleY);
            int drawerReservePx = (int)Math.Round(135 * tbScaleY);

            bool fitsBelow = contentBottom + gap + mainCapsulePx <= work.Bottom - gap;
            bool fitsAbove = contentTop - gap - mainCapsulePx >= work.Top + gap;

            // Expand editor drawer away from the pin image whenever monitor room allows
            bool expandDown = fitsBelow && (contentBottom + gap + mainCapsulePx + drawerReservePx <= work.Bottom - gap);
            if (Toolbar.ExpandEditorDownward != expandDown)
            {
                Toolbar.ExpandEditorDownward = expandDown;
                UpdateLayout();
            }

            int tbW = Math.Max(1, (int)Math.Round(ActualWidth * tbScaleX));
            int tbH = Math.Max(1, (int)Math.Round(ActualHeight * tbScaleY));
            int visualH = tbH - marginTop - marginBottom;

            int desiredX = (contentLeft + contentRight) / 2 - tbW / 2;
            int minX = work.Left - marginLeft + gap;
            int maxX = work.Right - tbW + marginLeft - gap;
            int targetX = Math.Max(minX, Math.Min(maxX, desiredX));

            int targetY;
            if (fitsBelow && (contentBottom + gap + visualH <= work.Bottom - gap))
            {
                targetY = contentBottom + gap - marginTop;
            }
            else if (fitsAbove && (contentTop - gap - visualH >= work.Top + gap))
            {
                targetY = contentTop - gap - visualH - marginTop;
            }
            else if (fitsBelow)
            {
                targetY = work.Bottom - visualH - marginTop - gap;
            }
            else
            {
                targetY = work.Top + gap - marginTop;
            }

            int minY = work.Top + gap - marginTop;
            int maxY = work.Bottom - visualH - marginTop - gap;
            targetY = Math.Max(minY, Math.Min(maxY, targetY));

            SetWindowPos(tbHwnd, IntPtr.Zero, targetX, targetY, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
        }
    }
}
