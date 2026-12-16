using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Data;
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

        private PinToolbarWindow _options;
        public FloatingToolbar FloatingToolbar { get; }

        internal PinToolbarWindow(FrameworkElement panel, Window owner)
        {
            InitializeComponent();
            PanelHost.Content = panel;
            Owner = owner;
            SetBinding(TopmostProperty, new Binding(nameof(Topmost)) { Source = owner });
        }

        public PinToolbarWindow(AnnotationCanvas canvas)
        {
            InitializeComponent();
            FloatingToolbar = new FloatingToolbar();
            FloatingToolbar.DetachForPin();
            FloatingToolbar.AttachCanvas(canvas);
            PanelHost.Content = FloatingToolbar.CommandBar;
            IsVisibleChanged += (_, _) =>
            {
                if (IsVisible) return;
                if (_options?.IsVisible == true) _options.Hide();
            };
        }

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
        /// Arranges each panel relative to the pin on its current monitor.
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
            var selection = new Rect(
                (pinRect.Left - work.Left) / monScale + shadowPad,
                (pinRect.Top - work.Top) / monScale + shadowPad,
                Math.Max(1, (pinRect.Right - pinRect.Left) / monScale - shadowPad * 2),
                Math.Max(1, (pinRect.Bottom - pinRect.Top) / monScale - shadowPad * 2));
            void MovePanel(PinToolbarWindow window, Rect rect)
            {
                if (!window.IsVisible) window.Show();
                var hwnd = new WindowInteropHelper(window).Handle;
                int x = work.Left + (int)Math.Round((rect.Left - window.PanelHost.Margin.Left) * monScale);
                int y = work.Top + (int)Math.Round((rect.Top - window.PanelHost.Margin.Top) * monScale);
                SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
            }

            var monitor = new Size(work.Width / monScale, work.Height / monScale);
            if (PanelHost.Content is PinActionBar actions)
            {
                MovePanel(this, actions.Place(selection, monitor));
                return;
            }
            if (FloatingToolbar == null) return;
            bool showOptions = FloatingToolbar.PropertyCapsule.Visibility == Visibility.Visible;
            var layout = FloatingToolbar.GetLayout(selection, monitor);
            MovePanel(this, layout.Bar);
            if (showOptions)
            {
                _options ??= new PinToolbarWindow(FloatingToolbar.PropertyCapsule, this);
                MovePanel(_options, layout.Options);
            }
            else if (_options?.IsVisible == true)
            {
                _options.Hide();
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            FloatingToolbar?.DetachCanvas();
            base.OnClosed(e);
        }
    }
}
