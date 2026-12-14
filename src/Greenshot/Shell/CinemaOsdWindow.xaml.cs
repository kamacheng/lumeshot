using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Dapplo.Ini;
using Dapplo.Windows.User32;
using Dapplo.Windows.User32.Enums;
using Greenshot.Base.Core;
using Greenshot.Base.Threading;
using log4net;

namespace Greenshot.Shell
{
    /// <summary>
    /// Plain Frame pure-text boxless Cinema OSD: click-through, non-activating topmost notification at the top-left of the active monitor.
    /// </summary>
    public partial class CinemaOsdWindow : Window
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(CinemaOsdWindow));
        private static CinemaOsdWindow _active;

        private readonly DispatcherTimer _holdTimer;
        private bool _isClosing;

        private const int GwlExStyle = -20;
        private const int WsExTransparent = 0x00000020;
        private const int WsExToolWindow = 0x00000080;
        private const int WsExNoActivate = 0x08000000;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoActivate = 0x0010;
        private const uint MonitorDefaultToNearest = 2;
        private static readonly IntPtr HwndTopMost = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(NativePoint pt, uint dwFlags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        private CinemaOsdWindow()
        {
            InitializeComponent();
            _holdTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
            _holdTimer.Tick += OnHoldTimerTick;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                int exStyle = GetWindowLong(hwnd, GwlExStyle);
                SetWindowLong(hwnd, GwlExStyle, exStyle | WsExTransparent | WsExToolWindow | WsExNoActivate);
                try
                {
                    User32Api.SetWindowDisplayAffinity(hwnd, WindowDisplayAffinity.ExcludeFromCapture);
                }
                catch
                {
                    // Older Windows builds without WDA_EXCLUDEFROMCAPTURE
                }
                PositionOnActiveMonitor(hwnd);
            }
        }

        /// <summary>
        /// Displays an always-on smoked-obsidian micro-pill OSD at the top-left of the active monitor. Safe to call from any thread.
        /// </summary>
        public static void ShowMessage(string message, int durationMs = 1600, bool isError = false, bool force = false)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return;
            }

            void ShowOnUi()
            {
                try
                {
                    string cleanText = message.Replace('\r', ' ').Replace('\n', ' ').Trim();
                    if (cleanText.Length > 72)
                    {
                        cleanText = cleanText.Substring(0, 71) + "…";
                    }

                    if (_active != null && !_active._isClosing && _active.IsLoaded)
                    {
                        _active.UpdateAndRestart(cleanText, durationMs, isError);
                        return;
                    }

                    if (_active != null)
                    {
                        try { _active.Close(); } catch { }
                        _active = null;
                    }

                    var osd = new CinemaOsdWindow();
                    _active = osd;
                    osd.Closed += (s, args) =>
                    {
                        if (ReferenceEquals(_active, osd))
                        {
                            _active = null;
                        }
                    };
                    osd.ApplyContent(cleanText, isError);
                    osd.Show();
                    osd.AnimateIn(durationMs);
                }
                catch (Exception ex)
                {
                    Log.Debug("Couldn't show Cinema OSD", ex);
                }
            }

            var dispatcher = UiDispatcher.Current;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.InvokeAsync(ShowOnUi).FireAndLog("Show Cinema OSD", Log);
            }
            else if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
            {
                _ = Application.Current.Dispatcher.BeginInvoke(new Action(ShowOnUi));
            }
            else
            {
                ShowOnUi();
            }
        }

        /// <summary>
        /// Immediately closes any visible OSD (called during app shutdown).
        /// </summary>
        public static void CloseActive()
        {
            try
            {
                var osd = _active;
                _active = null;
                if (osd != null)
                {
                    osd._holdTimer.Stop();
                    osd.Close();
                }
            }
            catch
            {
                // Ignore during shutdown
            }
        }

        private void ApplyContent(string text, bool isError)
        {
            PrimaryText.Text = text;
            PrimaryText.Foreground = isError
                ? new SolidColorBrush(Color.FromArgb(0xFA, 0xFF, 0xB8, 0xB2))
                : new SolidColorBrush(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF));
            StatusDot.Fill = isError
                ? new SolidColorBrush(Color.FromArgb(0xF0, 0xFF, 0x6B, 0x63))
                : new SolidColorBrush(Color.FromArgb(0xD8, 0xFF, 0xFF, 0xFF));
        }

        private void UpdateAndRestart(string text, int durationMs, bool isError)
        {
            _holdTimer.Stop();
            ApplyContent(text, isError);
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                PositionOnActiveMonitor(hwnd);
            }

            RootPanel.BeginAnimation(OpacityProperty, null);
            RootPanel.Opacity = 1.0;
            RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            RootSlide.BeginAnimation(TranslateTransform.YProperty, null);
            RootScale.ScaleX = 1.0;
            RootScale.ScaleY = 1.0;
            RootSlide.Y = 0.0;

            _holdTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(500, durationMs));
            _holdTimer.Start();
        }

        private void AnimateIn(int durationMs)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(160);
            var fadeIn = new DoubleAnimation(0.0, 1.0, dur) { EasingFunction = ease };
            var scaleIn = new DoubleAnimation(0.97, 1.0, dur) { EasingFunction = ease };
            var slideIn = new DoubleAnimation(-4.0, 0.0, dur) { EasingFunction = ease };

            RootPanel.BeginAnimation(OpacityProperty, fadeIn);
            RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleIn);
            RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleIn);
            RootSlide.BeginAnimation(TranslateTransform.YProperty, slideIn);

            _holdTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(500, durationMs));
            _holdTimer.Start();
        }

        private void OnHoldTimerTick(object sender, EventArgs e)
        {
            _holdTimer.Stop();
            if (_isClosing)
            {
                return;
            }

            _isClosing = true;
            var fadeOut = new DoubleAnimation(RootPanel.Opacity, 0.0, TimeSpan.FromMilliseconds(190))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            fadeOut.Completed += (s, args) =>
            {
                try { Close(); } catch { }
            };
            RootPanel.BeginAnimation(OpacityProperty, fadeOut);
        }

        private static void PositionOnActiveMonitor(IntPtr hwnd)
        {
            try
            {
                var cursor = System.Windows.Forms.Cursor.Position;
                var screen = System.Windows.Forms.Screen.FromPoint(cursor);
                var area = screen.WorkingArea;

                double scale = 1.0;
                var hMonitor = MonitorFromPoint(new NativePoint { X = cursor.X, Y = cursor.Y }, MonitorDefaultToNearest);
                if (hMonitor != IntPtr.Zero && GetDpiForMonitor(hMonitor, 0, out uint dpiX, out _) == 0 && dpiX >= 96)
                {
                    scale = dpiX / 96.0;
                }

                int x = area.Left + (int)Math.Round(10.0 * scale);
                int y = area.Top + (int)Math.Round(10.0 * scale);
                SetWindowPos(hwnd, HwndTopMost, x, y, 0, 0, SwpNoSize | SwpNoActivate);
            }
            catch (Exception ex)
            {
                Log.Debug("Couldn't position Cinema OSD on active monitor", ex);
            }
        }
    }
}
