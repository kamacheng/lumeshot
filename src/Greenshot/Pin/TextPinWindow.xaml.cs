using System;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Dapplo.Ini;
using Greenshot.Base.Core;
using Greenshot.Base.Wpf;
using Greenshot.Shell;
using log4net;
using Screen = System.Windows.Forms.Screen;

namespace Greenshot.Pin
{
    /// <summary>
    /// Plain Frame signature frosted-glass floating note card for clipboard plain text (F3).
    /// Reuses native Windows 11 Windows.UI.Composition frosted glass (CompositionGlassBackdrop).
    /// </summary>
    public partial class TextPinWindow : Window, IPinWindow
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(TextPinWindow));
        private static readonly ICoreConfiguration CoreConfig = IniConfigRegistry.GetSection<ICoreConfiguration>();

        private const double MinCardWidth = 220.0;
        private const double MaxCardWidth = 620.0;
        private const double MinCardHeight = 64.0;
        private const double MaxCardHeight = 520.0;
        private const double MinFontSize = 10.5;
        private const double MaxFontSize = 32.0;
        private const double DefaultFontSize = 14.0;
        private const int MaxDisplayChars = 2400;
        private const int MaxDisplayLines = 50;
        private const int MaxMeasureChars = 600;
        private const int MaxMeasureLines = 26;
        private const int GwlExStyle = -20;
        private const int WsExToolWindow = 0x00000080;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        private const uint MonitorDefaultToNearest = 2;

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
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out NativeRectWin32 lpRect);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRectWin32
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(NativePt pt, uint dwFlags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        private const int VkShift = 0x10;
        private const int VkControl = 0x11;

        private string _text;
        private string _displayText;
        private string _measureText;
        private readonly Typeface _noteTypeface;
        private double _baseNaturalLineWidth;
        private readonly bool _hasExplicitBounds;
        private readonly double _initialLeft;
        private readonly double _initialTop;
        private readonly double _initialWidth;
        private readonly double _initialHeight;

        private CompositionGlassBackdrop _glassBackdrop;
        private Size _initialComputedSize;
        private double _overflowAtMinFontSize = double.MaxValue;
        private double _noteFontSize = DefaultFontSize;
        private bool _isClickThrough;
        private bool _isEditingNote;
        private bool _suppressArchive;

        public TextPinWindow(string text)
        {
            _text = (text ?? string.Empty).TrimEnd('\r', '\n');
            _displayText = BuildDisplayText(_text);
            _measureText = BuildMeasureText(_displayText);
            InitializeComponent();
            _noteTypeface = new Typeface(NoteTextBlock.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            _baseNaturalLineWidth = ComputeBaseNaturalWidth(_measureText, _noteTypeface);
            InitializeCommon();
        }

        internal TextPinWindow(
            string text,
            double fontSize,
            double left,
            double top,
            double width,
            double height,
            bool topmost)
        {
            _text = (text ?? string.Empty).TrimEnd('\r', '\n');
            _displayText = BuildDisplayText(_text);
            _measureText = BuildMeasureText(_displayText);
            _noteFontSize = Math.Max(MinFontSize, Math.Min(MaxFontSize, fontSize));
            _hasExplicitBounds = true;
            _initialLeft = left;
            _initialTop = top;
            _initialWidth = width;
            _initialHeight = height;

            InitializeComponent();
            _noteTypeface = new Typeface(NoteTextBlock.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            _baseNaturalLineWidth = ComputeBaseNaturalWidth(_measureText, _noteTypeface);
            InitializeCommon();
            Topmost = topmost;
        }

        private static string BuildDisplayText(string fullText)
        {
            if (string.IsNullOrEmpty(fullText)) return string.Empty;
            int len = fullText.Length;
            int lineCount = 0;
            int cutIndex = -1;
            int scanLimit = Math.Min(len, MaxDisplayChars);
            for (int i = 0; i < scanLimit; i++)
            {
                if (fullText[i] == '\n' && ++lineCount >= MaxDisplayLines)
                {
                    cutIndex = i;
                    break;
                }
            }
            if (cutIndex < 0 && len > MaxDisplayChars)
            {
                cutIndex = MaxDisplayChars;
            }
            if (cutIndex < 0)
            {
                return fullText;
            }
            int remaining = len - cutIndex;
            return fullText.Substring(0, cutIndex).TrimEnd('\r', '\n')
                + $"\n\n… 已折叠剩余 {remaining:N0} 字（Ctrl+C 复制完整内容）";
        }

        private static string BuildMeasureText(string displayText)
        {
            if (string.IsNullOrEmpty(displayText)) return string.Empty;
            int limit = Math.Min(displayText.Length, MaxMeasureChars);
            int lines = 0;
            for (int i = 0; i < limit; i++)
            {
                if (displayText[i] == '\n' && ++lines >= MaxMeasureLines)
                {
                    return displayText.Substring(0, i);
                }
            }
            return limit < displayText.Length ? displayText.Substring(0, limit) : displayText;
        }

        private static double GetMonitorDpiScaleAt(int screenX, int screenY)
        {
            try
            {
                var hMon = MonitorFromPoint(new NativePt { X = screenX, Y = screenY }, MonitorDefaultToNearest);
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

        private void InitializeCommon()
        {
            NoteTextBlock.Text = _displayText;
            ApplyFontSizeMetrics();

            // Pre-size window BEFORE Show/OnSourceInitialized so CompositionGlassBackdrop never initializes at 1x1
            _initialComputedSize = ComputeCardSize(_noteFontSize);
            if (_initialComputedSize.Height >= MaxCardHeight - 0.5)
            {
                _overflowAtMinFontSize = _noteFontSize;
            }
            Width = _hasExplicitBounds ? Math.Max(MinCardWidth, _initialWidth) : _initialComputedSize.Width;
            Height = _hasExplicitBounds ? Math.Max(MinCardHeight, _initialHeight) : _initialComputedSize.Height;

            SourceInitialized += OnSourceInitialized;
            Loaded += OnLoaded;
            Closed += OnClosed;
            MouseEnter += (_, _) => FadeHoverActions(1.0);
            MouseLeave += (_, _) => FadeHoverActions(0.0);
            MouseLeftButtonDown += OnNoteMouseLeftButtonDown;
            MouseRightButtonUp += OnNoteMouseRightButtonUp;
            PreviewMouseWheel += OnNotePreviewMouseWheel;
            PreviewKeyDown += OnNotePreviewKeyDown;
            Deactivated += (_, _) => { if (_isEditingNote) CommitInlineEdit(); };

            ThemeManager.Instance.PaletteChanged += OnExternalPaletteChanged;
            if (CoreConfig is INotifyPropertyChanged confNotify)
            {
                confNotify.PropertyChanged += OnThemeOrConfigChanged;
            }

            PinManager.Register(this);
        }

        public bool IsClickThrough => _isClickThrough;

        public void SetClickThrough(bool enabled)
        {
            if (_isClickThrough == enabled) return;
            if (enabled && _isEditingNote)
            {
                CommitInlineEdit();
            }
            _isClickThrough = enabled;
            PinManager.ApplyWindowClickThrough(this, enabled);
            OuterFrame.BorderThickness = new Thickness(enabled ? 0 : 1);
            ClickThroughRim.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            _glassBackdrop?.SyncBoundsAndZOrder(forceShow: Visibility == Visibility.Visible);
        }

        public void SetPinHidden(bool hidden)
        {
            Visibility = hidden ? Visibility.Hidden : Visibility.Visible;
            _glassBackdrop?.SyncBoundsAndZOrder(forceShow: !hidden);
        }

        public void RefreshAppearance()
        {
            if (!Dispatcher.CheckAccess())
            {
                _ = Dispatcher.BeginInvoke(new Action(ApplyThemeChrome));
                return;
            }
            ApplyThemeChrome();
        }

        public void CloseWithoutArchive()
        {
            _suppressArchive = true;
            Close();
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                int exStyle = GetWindowLong(hwnd, GwlExStyle);
                SetWindowLong(hwnd, GwlExStyle, exStyle | WsExToolWindow);
            }

            bool isDark = ThemeManager.Instance.IsDarkTheme;
            _glassBackdrop = new CompositionGlassBackdrop();
            _glassBackdrop.Attach(this, isDark, CoreConfig.FrostStrength, squareCorners: true);
            ApplyThemeChrome();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;

            if (_hasExplicitBounds)
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                double sx = Math.Max(0.5, dpi.DpiScaleX);
                double sy = Math.Max(0.5, dpi.DpiScaleY);
                double targetW = Math.Max(MinCardWidth, _initialWidth);
                double targetH = Math.Max(MinCardHeight, _initialHeight);
                if (hwnd != IntPtr.Zero)
                {
                    int px = (int)Math.Round(_initialLeft * sx);
                    int py = (int)Math.Round(_initialTop * sy);
                    double monScale = GetMonitorDpiScaleAt(px + (int)(targetW * sx * 0.5), py + (int)(targetH * sy * 0.5));
                    int pw = (int)Math.Round(targetW * monScale);
                    int ph = (int)Math.Round(targetH * monScale);
                    SetWindowPos(hwnd, IntPtr.Zero, px, py, pw, ph, SwpNoZOrder | SwpNoActivate);
                    SetWindowPos(hwnd, IntPtr.Zero, px, py, pw, ph, SwpNoZOrder | SwpNoActivate);
                }
                else
                {
                    Width = targetW;
                    Height = targetH;
                    Left = _initialLeft;
                    Top = _initialTop;
                }
            }
            else
            {
                // Mixed-DPI & negative-coordinate safe physical-pixel placement on active cursor monitor
                var cursor = System.Windows.Forms.Cursor.Position;
                var work = Screen.FromPoint(cursor).WorkingArea;
                double monScale = GetMonitorDpiScaleAt(cursor.X, cursor.Y);
                int pw = (int)Math.Round(_initialComputedSize.Width * monScale);
                int ph = (int)Math.Round(_initialComputedSize.Height * monScale);
                int pad = (int)Math.Round(16.0 * monScale);

                int preferredX = cursor.X - (int)Math.Round(pw * 0.25);
                int preferredY = cursor.Y - (int)Math.Round(24.0 * monScale);
                int px = Math.Max(work.Left + pad, Math.Min(work.Right - pw - pad, preferredX));
                int py = Math.Max(work.Top + pad, Math.Min(work.Bottom - ph - pad, preferredY));

                if (hwnd != IntPtr.Zero)
                {
                    SetWindowPos(hwnd, IntPtr.Zero, px, py, pw, ph, SwpNoZOrder | SwpNoActivate);
                    SetWindowPos(hwnd, IntPtr.Zero, px, py, pw, ph, SwpNoZOrder | SwpNoActivate);
                }
                else
                {
                    Width = _initialComputedSize.Width;
                    Height = _initialComputedSize.Height;
                    Left = px / monScale;
                    Top = py / monScale;
                }
            }

            _glassBackdrop?.SyncBoundsAndZOrder(forceShow: true);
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
            NoteScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, 1.0, dur) { EasingFunction = ease });
            NoteScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96, 1.0, dur) { EasingFunction = ease });
            OuterFrame.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, dur) { EasingFunction = ease });
        }

        internal void BeginInlineEdit()
        {
            if (_isEditingNote) return;
            if (_isClickThrough)
            {
                SetClickThrough(false);
            }

            _isEditingNote = true;
            NoteEditorBox.FontSize = _noteFontSize;
            NoteEditorBox.Text = _text;
            TextScroller.Visibility = Visibility.Collapsed;
            NoteEditorBox.Visibility = Visibility.Visible;
            HoverActions.BeginAnimation(OpacityProperty, null);
            HoverActions.Opacity = 0.0;
            HoverActions.Visibility = Visibility.Collapsed;

            _ = Dispatcher.BeginInvoke(new Action(() =>
            {
                NoteEditorBox.Focus();
                NoteEditorBox.CaretIndex = NoteEditorBox.Text.Length;
            }), System.Windows.Threading.DispatcherPriority.Input);
        }

        internal void CommitInlineEdit()
        {
            if (!_isEditingNote) return;
            _isEditingNote = false;

            string updated = (NoteEditorBox.Text ?? string.Empty).TrimEnd('\r', '\n');
            NoteEditorBox.Visibility = Visibility.Collapsed;
            TextScroller.Visibility = Visibility.Visible;
            HoverActions.Visibility = Visibility.Visible;
            HoverActions.Opacity = 0.0;

            if (!string.Equals(updated, _text, StringComparison.Ordinal))
            {
                _text = updated;
                _displayText = BuildDisplayText(_text);
                _measureText = BuildMeasureText(_displayText);
                _baseNaturalLineWidth = ComputeBaseNaturalWidth(_measureText, _noteTypeface);
                _overflowAtMinFontSize = double.MaxValue;
                NoteTextBlock.Text = _displayText;
                FitCardToContent(preserveCenter: true);
                CinemaOsdWindow.ShowMessage("便签内容已更新", 1000);
            }
        }

        private void NoteEditorBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape || (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0))
            {
                CommitInlineEdit();
                e.Handled = true;
            }
        }

        private void NoteEditorBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (_isEditingNote)
            {
                CommitInlineEdit();
            }
        }

        private void OnClosed(object sender, EventArgs e)
        {
            ThemeManager.Instance.PaletteChanged -= OnExternalPaletteChanged;
            if (CoreConfig is INotifyPropertyChanged confNotify)
            {
                confNotify.PropertyChanged -= OnThemeOrConfigChanged;
            }

            _glassBackdrop?.Dispose();
            _glassBackdrop = null;
            PinManager.Unregister(this);

            if (!_suppressArchive)
            {
                PinManager.ArchiveClosed(new ClosedPinRecord
                {
                    IsText = true,
                    Text = _text,
                    FontSize = _noteFontSize,
                    Left = Left,
                    Top = Top,
                    Width = Width,
                    Height = Height,
                    Topmost = Topmost
                });
            }
        }

        private void OnExternalPaletteChanged() => RefreshAppearance();

        private void OnThemeOrConfigChanged(object sender, PropertyChangedEventArgs e) => RefreshAppearance();

        private void ApplyThemeChrome()
        {
            _glassBackdrop?.Update(isDark: true, CoreConfig.FrostStrength);

            bool hasGlass = _glassBackdrop?.IsCompositionActive == true;
            HitLayer.Background = new SolidColorBrush(Color.FromArgb(0x02, 0x00, 0x00, 0x00));
            OuterFrame.Background = hasGlass
                ? Brushes.Transparent
                : new SolidColorBrush(Color.FromArgb(0xEE, 0x16, 0x16, 0x1A));
            OuterFrame.BorderBrush = CreateSpecularBorder(
                Color.FromArgb(0x4E, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF),
                Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF));
            NoteTextBlock.Foreground = new SolidColorBrush(Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF));
            var iconBrush = new SolidColorBrush(Color.FromArgb(0xDC, 0xFF, 0xFF, 0xFF));
            CopyIconPath.Stroke = iconBrush;
            CloseIconPath.Stroke = iconBrush;
            HoverActions.Background = new SolidColorBrush(Color.FromArgb(0x98, 0x12, 0x12, 0x16));
            Resources["NoteMiniBtnHoverBrush"] = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
            Resources["NoteMiniBtnPressedBrush"] = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
            Resources["NoteScrollbarThumbBrush"] = new SolidColorBrush(Color.FromArgb(0x48, 0xFF, 0xFF, 0xFF));
        }

        private static LinearGradientBrush CreateSpecularBorder(Color top, Color mid, Color bottom)
        {
            var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            b.GradientStops.Add(new GradientStop(top, 0.0));
            b.GradientStops.Add(new GradientStop(mid, 0.35));
            b.GradientStops.Add(new GradientStop(bottom, 1.0));
            b.Freeze();
            return b;
        }

        private void ApplyFontSizeMetrics()
        {
            NoteTextBlock.FontSize = _noteFontSize;
            NoteTextBlock.LineHeight = Math.Round(_noteFontSize * 1.55);
        }

        private static double ComputeBaseNaturalWidth(string text, Typeface typeface)
        {
            double maxW = 0;
            int lineCount = 0;
            foreach (var line in text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
            {
                if (++lineCount > 60) break;
                string sample = line.Length > 120 ? line.Substring(0, 120) : line;
                var ft = new FormattedText(sample, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, DefaultFontSize, Brushes.White, 1.0);
                if (ft.WidthIncludingTrailingWhitespace > maxW)
                {
                    maxW = ft.WidthIncludingTrailingWhitespace;
                }
            }
            return maxW;
        }

        private Size ComputeCardSize(double fontSize)
        {
            double scale = fontSize / DefaultFontSize;
            double scaledNaturalW = _baseNaturalLineWidth * scale;
            double targetW = Math.Max(MinCardWidth, Math.Min(MaxCardWidth, Math.Ceiling(scaledNaturalW + 58.0)));
            double innerW = Math.Max(120.0, targetW - 38.0);

            // Fast path: if text already overflows MaxCardHeight at or below this font size (and width is capped), height is guaranteed MaxCardHeight!
            if (fontSize >= _overflowAtMinFontSize && targetW >= MaxCardWidth - 0.5)
            {
                return new Size(Math.Round(targetW), MaxCardHeight);
            }

            var ft = new FormattedText(
                _measureText,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                _noteTypeface,
                fontSize,
                Brushes.White,
                1.0)
            {
                MaxTextWidth = innerW,
                LineHeight = Math.Round(fontSize * 1.55)
            };

            double rawH = Math.Ceiling(ft.Height + 36.0);
            if (rawH >= MaxCardHeight && targetW >= MaxCardWidth - 0.5 && fontSize < _overflowAtMinFontSize)
            {
                _overflowAtMinFontSize = fontSize;
            }
            double targetH = Math.Max(MinCardHeight, Math.Min(MaxCardHeight, rawH));
            return new Size(Math.Round(targetW), Math.Round(targetH));
        }

        private void FitCardToContent(bool preserveCenter)
        {
            var target = ComputeCardSize(_noteFontSize);
            double newW = target.Width;
            double newH = target.Height;

            double newLeft = double.IsNaN(Left) ? 100.0 : Left;
            double newTop = double.IsNaN(Top) ? 100.0 : Top;
            double curW = double.IsNaN(Width) || Width <= 0 ? ActualWidth : Width;
            double curH = double.IsNaN(Height) || Height <= 0 ? ActualHeight : Height;
            if (preserveCenter && curW > 0 && curH > 0)
            {
                double oldCenterX = newLeft + curW * 0.5;
                double oldCenterY = newTop + curH * 0.5;
                newLeft = Math.Round(oldCenterX - newW * 0.5);
                newTop = Math.Round(oldCenterY - newH * 0.5);
            }

            // Clamp strictly inside active monitor work area so scaling never pushes the card off-screen
            var dpi = VisualTreeHelper.GetDpi(this);
            double scaleX = Math.Max(0.5, dpi.DpiScaleX);
            double scaleY = Math.Max(0.5, dpi.DpiScaleY);
            int probeX = (int)Math.Round((newLeft + newW * 0.5) * scaleX);
            int probeY = (int)Math.Round((newTop + newH * 0.5) * scaleY);
            var work = Screen.FromPoint(new System.Drawing.Point(probeX, probeY)).WorkingArea;
            double workLeft = work.Left / scaleX;
            double workTop = work.Top / scaleY;
            double workRight = work.Right / scaleX;
            double workBottom = work.Bottom / scaleY;

            newLeft = Math.Round(Math.Max(workLeft + 8, Math.Min(workRight - newW - 8, newLeft)));
            newTop = Math.Round(Math.Max(workTop + 8, Math.Min(workBottom - newH - 8, newTop)));

            // Single atomic Win32 move+resize avoids 4 separate WPF layered-window redraws & glass resizes per wheel tick!
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero && IsLoaded)
            {
                int px = (int)Math.Round(newLeft * scaleX);
                int py = (int)Math.Round(newTop * scaleY);
                int pw = (int)Math.Round(newW * scaleX);
                int ph = (int)Math.Round(newH * scaleY);
                if (GetWindowRect(hwnd, out var curRect)
                    && curRect.Left == px && curRect.Top == py
                    && (curRect.Right - curRect.Left) == pw && (curRect.Bottom - curRect.Top) == ph)
                {
                    return;
                }
                SetWindowPos(hwnd, IntPtr.Zero, px, py, pw, ph, SwpNoZOrder | SwpNoActivate);
            }
            else
            {
                Width = newW;
                Height = newH;
                Left = newLeft;
                Top = newTop;
            }
        }

        private void FadeHoverActions(double toOpacity)
        {
            if (_isEditingNote && toOpacity > 0)
            {
                return;
            }
            var anim = new DoubleAnimation(toOpacity, TimeSpan.FromMilliseconds(140));
            HoverActions.BeginAnimation(OpacityProperty, anim);
        }

        private void OnNoteMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_isEditingNote)
            {
                return;
            }

            // Never hijack scrollbar thumb dragging or hover action buttons with DragMove()
            if (IsInteractiveChild(e.OriginalSource as DependencyObject))
            {
                return;
            }

            if (e.ClickCount == 2)
            {
                e.Handled = true;
                BeginInlineEdit();
                return;
            }

            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        }

        private static bool IsInteractiveChild(DependencyObject node)
        {
            var cur = node;
            while (cur != null)
            {
                if (cur is System.Windows.Controls.Primitives.ScrollBar
                    || cur is System.Windows.Controls.Primitives.ButtonBase
                    || cur is System.Windows.Controls.Primitives.Thumb)
                {
                    return true;
                }
                cur = VisualTreeHelper.GetParent(cur) ?? LogicalTreeHelper.GetParent(cur);
            }
            return false;
        }

        private void OnNoteMouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_isEditingNote)
            {
                return;
            }
            e.Handled = true;
            ShowContextMenu();
        }

        private void OnNotePreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_isEditingNote)
            {
                return;
            }

            // Shift+Wheel scrolls long notes cleanly; bare Wheel scales font size freely up & down.
            // Text notes keep full frosted-glass legibility synced with Settings FrostStrength (no opacity fade).
            bool ctrlDown = (GetAsyncKeyState(VkControl) & 0x8000) != 0 || (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            bool shiftDown = (GetAsyncKeyState(VkShift) & 0x8000) != 0 || (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

            if (ctrlDown)
            {
                e.Handled = true;
                return;
            }

            if (shiftDown)
            {
                e.Handled = true;
                TextScroller.ScrollToVerticalOffset(TextScroller.VerticalOffset - e.Delta * 0.65);
                return;
            }

            e.Handled = true;
            double step = e.Delta > 0 ? 1.5 : -1.5;
            SetFontSize(_noteFontSize + step);
        }

        private void SetFontSize(double newSize)
        {
            double clamped = Math.Max(MinFontSize, Math.Min(MaxFontSize, Math.Round(newSize, 1)));
            if (Math.Abs(clamped - _noteFontSize) < 0.05) return;
            _noteFontSize = clamped;
            ApplyFontSizeMetrics();
            FitCardToContent(preserveCenter: true);
            CinemaOsdWindow.ShowMessage($"字号 · {_noteFontSize:0.#}px", 900);
        }

        private void OnNotePreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_isEditingNote)
            {
                return;
            }

            var mods = Keyboard.Modifiers;
            if ((mods & ModifierKeys.Control) != 0)
            {
                if (e.Key == Key.C)
                {
                    CopyTextToClipboard();
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.D0 || e.Key == Key.NumPad0)
                {
                    SetFontSize(DefaultFontSize);
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.T && (mods & ModifierKeys.Shift) == 0)
                {
                    SetClickThrough(!_isClickThrough);
                    CinemaOsdWindow.ShowMessage(_isClickThrough ? "已开启鼠标穿透 · Alt+F3 恢复" : "已解除鼠标穿透");
                    e.Handled = true;
                    return;
                }
            }

            if (mods == ModifierKeys.None)
            {
                if (e.Key == Key.Escape)
                {
                    Close();
                    e.Handled = true;
                }
                else if (e.Key == Key.D1 || e.Key == Key.NumPad1)
                {
                    SetFontSize(DefaultFontSize);
                    e.Handled = true;
                }
            }
        }

        private void OnCopyClick(object sender, RoutedEventArgs e) => CopyTextToClipboard();
        private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

        private void CopyTextToClipboard()
        {
            string textToCopy = _text ?? string.Empty;
            var uiDispatcher = Dispatcher;
            _ = CopyTextPinAsync(textToCopy, uiDispatcher);
        }

        private static async System.Threading.Tasks.Task CopyTextPinAsync(string textToCopy, System.Windows.Threading.Dispatcher uiDispatcher)
        {
            try
            {
#pragma warning disable RS0030 // R10: offload native Win32 clipboard write off the UI thread so Ctrl+C on text pins never stalls
                await System.Threading.Tasks.Task.Run(() => Greenshot.Base.Core.ClipboardHelper.SetClipboardDataAsync(textToCopy)).ConfigureAwait(false);
#pragma warning restore RS0030
                void ShowOk() => CinemaOsdWindow.ShowMessage("已复制便签文本");
                if (uiDispatcher != null && !uiDispatcher.HasShutdownStarted)
                {
                    _ = uiDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(ShowOk));
                }
                else
                {
                    ShowOk();
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Failed to copy text pin content", ex);
            }
        }

        internal ContextMenu BuildContextMenu()
        {
            var menu = ThemedMenu.CreateContextMenu();

            // Group 1: Content Actions (2 at rest; +1 dynamic reset when font size != default)
            menu.Items.Add(ThemedMenu.CreateVectorItem("复制",
                "M 5,2.5 H 12 A 1,1 0 0 1 13,3.5 V 11 A 1,1 0 0 1 12,12 H 6 A 1,1 0 0 1 5,11 Z M 3,5.5 V 12.5 A 1,1 0 0 0 4,13.5 H 10",
                "Ctrl+C", CopyTextToClipboard));
            menu.Items.Add(ThemedMenu.CreateVectorItem("编辑",
                "M 11.2,2.8 L 13.2,4.8 L 5.5,12.5 L 2.5,13.5 L 3.5,10.5 Z",
                "双击", BeginInlineEdit));
            if (Math.Abs(_noteFontSize - DefaultFontSize) >= 0.5)
            {
                menu.Items.Add(ThemedMenu.CreateVectorItem("还原字号",
                    "M 3.5,4 V 3 H 12.5 V 4 M 8,3 V 13 M 6,13 H 10",
                    "1", () => SetFontSize(DefaultFontSize)));
            }

            menu.Items.Add(ThemedMenu.CreateSeparator());

            // Group 2: Window State (2)
            menu.Items.Add(ThemedMenu.CreateCheckItem("始终置顶", Topmost, v =>
            {
                Topmost = v;
                _glassBackdrop?.SyncBoundsAndZOrder(forceShow: true);
            }));
            var passItem = ThemedMenu.CreateCheckItem("鼠标穿透", _isClickThrough, v =>
            {
                SetClickThrough(v);
                CinemaOsdWindow.ShowMessage(v ? "已开启鼠标穿透 · Alt+F3 恢复" : "已解除鼠标穿透");
            });
            passItem.Icon = ThemedMenu.CreateVectorGlyph("M 3,2.5 L 7,13 L 8.8,8.8 L 13,7 Z");
            passItem.InputGestureText = "Ctrl+T";
            menu.Items.Add(passItem);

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
    }
}
