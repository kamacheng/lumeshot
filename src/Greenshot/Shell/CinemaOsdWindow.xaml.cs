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
    /// Click-through confirmation at the lower right of the active work area.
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
        /// Show a transient notification without taking focus. Safe to call from any thread.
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
            ErrorEdge.Visibility = isError ? Visibility.Visible : Visibility.Hidden;
            StatusIcon.Data = (Geometry)Resources[isError ? "ErrorMark" : "SuccessMark"];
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

            _holdTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(500, durationMs));
            _holdTimer.Start();
        }

        private void AnimateIn(int durationMs)
        {
            Styles.PorcelainMotion.Reveal(RootPanel, 90);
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
            if (!SystemParameters.ClientAreaAnimation)
            {
                Close();
                return;
            }
            var fadeOut = new DoubleAnimation(RootPanel.Opacity, 0.0, TimeSpan.FromMilliseconds(115))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            fadeOut.Completed += (s, args) =>
            {
                try { Close(); } catch { }
            };
            RootPanel.BeginAnimation(OpacityProperty, fadeOut);
        }

        private void PositionOnActiveMonitor(IntPtr hwnd)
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

                PrimaryText.MaxWidth = Math.Max(80, Math.Min(380, area.Width / scale - 104));
                RootPanel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                var size = RootPanel.DesiredSize;
                int x = area.Right - (int)Math.Round((size.Width - RootPanel.Margin.Right + 24) * scale);
                int y = area.Bottom - (int)Math.Round((size.Height - RootPanel.Margin.Bottom + 20) * scale);
                SetWindowPos(hwnd, HwndTopMost, x, y, 0, 0, SwpNoSize | SwpNoActivate);
            }
            catch (Exception ex)
            {
                Log.Debug("Couldn't position Cinema OSD on active monitor", ex);
            }
        }
    }
}
