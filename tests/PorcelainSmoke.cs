// C# 5 so a stock Windows .NET Framework installation can run scripts/test-porcelain.ps1.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Greenshot.Base.Interfaces.Ocr;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Dapplo.Windows.Common.Structs;
using Greenshot.Annotation;
using Greenshot.Base.Core;
using Greenshot.Base.Interfaces.Plugin;
using Greenshot.Ocr;
using Greenshot.Pin;
using Greenshot.Settings.Views;
using Bitmap = System.Drawing.Bitmap;
using GdiColor = System.Drawing.Color;

internal static partial class PorcelainSmoke
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    const BindingFlags Shared = BindingFlags.Static | BindingFlags.NonPublic;
    static int rendered;
    static int checkedLayouts;
    static bool quick;
    static bool gallery;

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            quick = args.Length > 0 && args[0] == "quick";
            gallery = Array.IndexOf(args, "gallery") >= 0;
            HotkeyManager.UseKeyboardHook = false;
            typeof(AnnotationPreferences).GetField("_loaded", Shared).SetValue(null, true);
            IniConfigHelper.EnsureInitialized();
            if (Array.IndexOf(args, "native") >= 0)
            {
                NativeToolbars();
                NativeSettings();
                NativeZoom();
            }
            Editing();
            OcrFormatting();
            OcrLifecycle();
            if (Array.IndexOf(args, "ocr") >= 0) WindowsOcr();
            FilterPixels();
            ClipboardFormats();
            Conflicts();
            Geometry();
            RenderAt(1280, 720, 1);
            if (!quick)
            {
                RenderAt(1366, 768, 1.25);
                RenderAt(1920, 1080, 1);
                RenderAt(2560, 1440, 1.5);
                RenderAt(3840, 2160, 2);
                RenderAt(1080, 1920, 1.5);
                CheckGuides(new RenderTargetBitmap(6400, 2160, 96, 96, PixelFormats.Pbgra32), 1, -2560);
            }
            if (gallery) CaptureGallery();
            Console.WriteLine("PASS {0} placements, {1} off-screen WPF frames", checkedLayouts, rendered);
            return 0;
        }
        catch (Exception error)
        {
            for (var e = error; e != null; e = e.InnerException)
                Console.Error.WriteLine("{0}: {1}\n{2}", e.GetType().Name, e.Message, e.StackTrace);
            return 1;
        }
    }

    static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    static object Invoke(object instance, string method, params object[] args)
    {
        return instance.GetType().GetMethod(method, Private).Invoke(instance, args);
    }

    static void Set(object instance, string field, object value)
    {
        instance.GetType().GetField(field, Private).SetValue(instance, value);
    }

    // Rendering the toolbar in isolation misses inherited EdgeMode on the real capture window.
    static void CaptureEdges(double scale)
    {
        int width = (int)Math.Round(806 * scale), height = (int)Math.Round(635 * scale);
        var w = new Greenshot.Capturing.Views.CaptureWindow(new NativeRect(0, 0, width, height));
        var frame = (FrameworkElement)w.Content;
        RenderOptions.SetEdgeMode(frame, RenderOptions.GetEdgeMode(w));
        var image = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
        image.WritePixels(new Int32Rect(23, 24, 1, 1), new byte[] { 28, 53, 239, 255 }, 4, 0);
        image.Freeze();
        w.ScreenImage.Source = image;
        Set(w, "_screenImage", image);
        var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var size = new Size(width, height);
        w.SelectionPath.Visibility = Visibility.Visible;
        foreach (int offset in new[] { 40, 170 })
        {
            w.SelectionGeometry.Rect = new Rect(offset, 92, 116, 130);
            Render(frame, size, target);
            Require(PixelAlpha(target, offset + 62, 140) < 5 && PixelAlpha(target, offset + 120, 140) >= 80 &&
                PixelAlpha(target, offset - 5, 140) >= 80, "selection shade obscures captured pixels");
        }
        w.SelectionPath.Visibility = Visibility.Collapsed;
        Set(w, "_dpiScale", scale);
        Invoke(w, "ApplyLumeShotDpiScale");
        Set(w, "_zoomerShown", true);
        Set(w, "_cursorPos", new NativePoint(23, 24));
        w.ZoomerScale.ScaleX = w.ZoomerScale.ScaleY = 1;
        w.ZoomerPosition.X = w.ZoomerPosition.Y = Math.Round(30 * scale);
        w.ZoomBrush.ImageSource = image;
        w.ZoomBrush.Viewbox = new Rect(16, 17, 15, 15);
        Brush last = null;
        foreach (ColorFormatMode mode in new[] { ColorFormatMode.Hex, ColorFormatMode.Rgb, ColorFormatMode.Hsl })
        {
            int pixels = (int)Math.Round((mode == ColorFormatMode.Hex ? 120 : 174) * scale);
            Set(w, "_colorFormatMode", mode);
            Invoke(w, "ResizeZoomer", pixels);
            Invoke(w, "GetZoomerWithColorPickerSize", pixels);
            var label = w.ColorValueText.Text;
            Invoke(w, "UpdateColorPicker");
            Require(label == ColorPickerFormatter.Format(Color.FromRgb(239, 53, 28), mode) &&
                Object.ReferenceEquals(label, w.ColorValueText.Text), "picker sample or format changed");
            Require(last == null || last == w.ColorSwatchBorder.Background, "picker reallocated an unchanged brush");
            last = w.ColorSwatchBorder.Background;
            Render(frame, size, target);
            Require(w.ColorValueText.ActualWidth + 20 <= w.ColorPickerBadge.ActualWidth &&
                Math.Abs(w.ZoomerRing.Width - w.ColorPickerBadge.ActualWidth * scale) < 1.5, "picker clipped at " + scale);
            Snapshot("color-" + mode, target, new Size(pixels + Math.Round(60 * scale), pixels + Math.Round(90 * scale)));
        }
        Invoke(w, "UpdateColorHint", new NativeRect(0, 0, width, height));
        Require(w.ColorHint.Visibility == Visibility.Visible, "missing color hint");
        Invoke(w, "UpdateCrosshair", true);
        Render(frame, size, target);
        if (w.Aim.Visibility == Visibility.Visible)
        {
            var p = w.Aim.TranslatePoint(new Point(10.5, 10.5), frame);
            Require(Math.Abs(p.X - 23.5) < .1 && Math.Abs(p.Y - 24.5) < .1, "crosshair missed target pixel");
        }
        Invoke(w, "UpdateCrosshair", false);
        Require(w.Cursor != System.Windows.Input.Cursors.None, "hidden cursor after crosshair");
        Require(Painted(w.ColorHint, frame).Right < width, "guide clipped");
        Set(w, "_cursorPos", new NativePoint(width / 2, height - 10));
        Invoke(w, "UpdateColorHint", new NativeRect(0, 0, width, height));
        Require(w.ColorHint.Visibility == Visibility.Collapsed, "hint blocks the target pixel");
        w.Zoomer.Visibility = Visibility.Collapsed;
        Set(w, "_zoomerShown", false);
        Set(w, "_isEditingSelection", true);
        foreach (string name in new[] { "DimmingPath", "EditChromeLayer", "EditSizePill", "AnnotationHost", "ToolbarHost" })
            ((FrameworkElement)w.FindName(name)).Visibility = Visibility.Visible;
        Set(w, "_editSelectionRect", new NativeRect((int)(123 * scale), (int)(78 * scale), (int)(584 * scale), (int)(422 * scale)));
        Set(w, "_dpiScale", scale);
        Invoke(w, "ApplyLumeShotDpiScale");
        Invoke(w, "UpdateEditSelectionVisuals", true);
        Render(frame, size, target);
        Require(PixelAlpha(target, width / 2, height / 2) < 5 && PixelAlpha(target, 12, 12) >= 80,
            "edit shade leaked into the selection");
        Require(RenderOptions.GetBitmapScalingMode(w.ScreenImage) == BitmapScalingMode.NearestNeighbor, "screen sampling changed");
        Snapshot("capture", target, new Size(width, height));
        var bar = w.ToolbarHost;
        foreach (var button in new[] { bar.BtnEllipse, bar.BtnLine, bar.BtnPin, bar.BtnSave })
        {
            var center = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), frame);
            int r = (int)Math.Ceiling(11 * scale);
            var pixels = new byte[16 * r * r];
            target.CopyPixels(new Int32Rect((int)center.X - r, (int)center.Y - r, 2 * r, 2 * r), pixels, 8 * r, 0);
            int soft = 0, solid = 0;
            for (int i = 2; i < pixels.Length; i += 4)
            {
                if (pixels[i] > 64 && pixels[i] < 218) soft++;
                if (pixels[i] >= 218 && pixels[i+1] >= 240) solid++;
            }
            Require(soft >= 8 && solid >= 4, button.Name + " lost smooth edges or contrast at " + scale);
        }

        var original = w.AnnotationHost.TranslatePoint(new Point(), frame);
        Invoke(w, "ShowRegionReview");
        Render(frame, size, target);
        Require(!w.OcrToolbarHost.BtnCopy.IsEnabled && !w.AnnotationHost.IsHitTestVisible &&
            original == w.RegionWords.TranslatePoint(new Point(), frame), "OCR overlay displaced");
        var line = new DetectedOcrLine(new NativeRect(5, 8, 104, 22), "框选文字", null);
        w.RegionWords.Model.SetLines(new[] { line });
        w.RegionWords.Model.ToggleLine(line);
        Require(w.OcrToolbarHost.BtnCopy.IsEnabled && w.OcrToolbarHost.StatusText.Text.Contains("1"), "OCR region binding");
        Invoke(w, "ToggleCaptureOcrEditor");
        Render(frame, size, target);
        Require(w.OcrToolbarHost.GetActiveEditorTextOrNull() == "框选文字", "missing OCR text");
        Invoke(w, "HandleCaptureOcrProgressiveUndo");
        Require(!w.OcrToolbarHost.IsEditorOpen && w.RegionWords.Model.HasSelection, "OCR draft exit");
        Invoke(w, "HandleCaptureOcrProgressiveUndo");
        Require(!w.RegionWords.Model.HasSelection && w.RegionWords.Visibility == Visibility.Visible, "OCR deselection");
        Invoke(w, "HandleCaptureOcrProgressiveUndo");
        Render(frame, size, target);
        Require(w.RegionWords.Visibility == Visibility.Collapsed && w.ToolbarHost.Visibility == Visibility.Visible &&
            w.AnnotationHost.IsHitTestVisible && original == w.AnnotationHost.TranslatePoint(new Point(), frame),
            "failed to return to the original region");
        w.ToolbarHost.Visibility = Visibility.Hidden;
        Invoke(w, "StartRegionReview");
        Invoke(w, "LeaveOcr");
        Require(w.ToolbarHost.Visibility == Visibility.Hidden, "OCR forgot the Tab state");
        Invoke(w, "CleanupLumeShotOverlays");
    }

    static int PixelAlpha(RenderTargetBitmap target, int x, int y)
    {
        var pixel = new byte[4];
        target.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return pixel[3];
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct WindowRect { public int Left, Top, Right, Bottom; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hwnd, out WindowRect rect);

    static void Pump()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
        timer.Tick += (s, e) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    // Pure layout calculations pass even when Windows later clamps the real layered HWND.
    // Only run on request. No activation, screen capture, user pins or global hotkeys.
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    static void NativeSettings()
    {
        var settings = new LumeShotSettingsWindow("hotkeys") { ShowInTaskbar = false, ShowActivated = false };
        var hwnd = new System.Windows.Interop.WindowInteropHelper(settings).EnsureHandle();
        if (Greenshot.Base.Wpf.WindowFrameTheme.HasRoundedCorners)
        {
            int preference;
            Require(DwmGetWindowAttribute(hwnd, 33, out preference, 4) == 0 && preference == 1,
                "DWM did not accept square corners");
            Console.WriteLine("PASS native settings frame (DWMWCP_DONOTROUND)");
        }
        // Do not close settings via OnClosed, which would persist preferences.
        System.Windows.Interop.HwndSource.FromHwnd(hwnd).Dispose();
    }

    static Point ImageCenter(ImagePinWindow pin)
    {
        var image = pin.ContentHost;
        return image.PointToScreen(new Point(image.ActualWidth / 2, image.ActualHeight / 2));
    }

    static void AssertImage(ImagePinWindow pin, Point center, double width, double height, string scenario)
    {
        var actual = ImageCenter(pin);
        var dpi = VisualTreeHelper.GetDpi(pin);
        Require(Math.Abs(actual.X - center.X) <= 0.51 && Math.Abs(actual.Y - center.Y) <= 0.51,
            string.Format("{0} moved image center from {1} to {2}", scenario, center, actual));
        Require(Math.Abs(pin.ContentHost.ActualWidth * dpi.DpiScaleX - width) <= 1.1 &&
            Math.Abs(pin.ContentHost.ActualHeight * dpi.DpiScaleY - height) <= 1.1,
            string.Format("{0} image size {1}, expected {2} x {3}", scenario, pin.ContentHost.RenderSize, width, height));
    }

    static void NativeToolbars()
    {
        EventManager.RegisterClassHandler(typeof(PinToolbarWindow), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(delegate(object sender, RoutedEventArgs args) { ((Window)sender).Opacity = 0; }));
        var host = new Window { Width = 540, Height = 345, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None,
            IsHitTestVisible = false, AllowsTransparency = true, Opacity = 0 };
        try
        {
            host.Show();
            var bar = new PinToolbarWindow(new AnnotationCanvas()) { Owner = host, Topmost = false, Opacity = 0 };
            var ui = bar.FloatingToolbar;
            bar.Show();
            bar.RepositionRelativeTo(host, 10);
            Pump();
            var origin = ui.CommandBar.PointToScreen(new Point());
            Require(ui.CommandBar.ActualWidth >= 455 && ui.BtnPin.Visibility == Visibility.Collapsed &&
                ui.BtnPinCopy.Visibility == Visibility.Visible && ui.ConfirmLabel == "完成", "wrong pin actions");
            foreach (var kind in new[] { AnnotationToolKind.Arrow, AnnotationToolKind.Text, AnnotationToolKind.Obfuscate })
            {
                ui.ChooseTool(kind, true);
                bar.RepositionRelativeTo(host, 10);
                Pump();
                Require(origin == ui.CommandBar.PointToScreen(new Point()) && bar.OwnedWindows.Count == 1 &&
                    bar.OwnedWindows[0].IsVisible && ui.PropertyCapsule.ActualWidth > 270, "native tool anchor " + kind);
                bar.Hide();
                Require(!bar.OwnedWindows[0].IsVisible, "orphan tool options");
                bar.Show();
                bar.RepositionRelativeTo(host, 10);
                Pump();
                Require(bar.OwnedWindows[0].IsVisible && origin == ui.CommandBar.PointToScreen(new Point()), "missing reopened options");
                ui.CloseOptions();
                bar.RepositionRelativeTo(host, 10);
                Require(!bar.OwnedWindows[0].IsVisible, "closed options still visible");
            }
            bar.Close();
            Require(host.OwnedWindows.Count == 0, "orphan annotation toolbar on close");
            var win = new PinOcrToolbarWindow { Owner = host, Topmost = false, Opacity = 0 };
            var ocr = win.ActionToolbar;
            ocr.EditorTextBox.Focusable = false;
            win.Show();
            win.RepositionRelativeTo(host, 10);
            Pump();
            var button = ocr.BtnCopy.PointToScreen(new Point());
            ocr.OpenEditor("校对内容");
            win.RepositionRelativeTo(host, 10);
            Pump();
            Require((ocr.BtnCopy.PointToScreen(new Point()) - button).Length <= 1.5, "native OCR copy jumped");
            ocr.CloseEditor();
            win.RepositionRelativeTo(host, 10);
            Pump();
            Require((ocr.BtnCopy.PointToScreen(new Point()) - button).Length <= 1.5, "native OCR close jumped");
            win.Close();
            Require(host.OwnedWindows.Count == 0, "orphan OCR toolbar");
            Console.WriteLine("PASS native pin tools and OCR placement, toggle, hide and release");
        }
        finally { host.Close(); }
    }

    static void NativeZoom()
    {
        var p = new ImagePinWindow(new Bitmap(960, 540), null, new NativeRect(0, 0, 960, 540));
        p.Loaded -= (RoutedEventHandler)Delegate.CreateDelegate(typeof(RoutedEventHandler), p,
            typeof(ImagePinWindow).GetMethod("OnLoaded", Private | BindingFlags.DeclaredOnly));
        p.Topmost = p.ShowActivated = p.ShowInTaskbar = p.IsHitTestVisible = p.Focusable = false;
        p.Opacity = 0;
        p.Width = 980;
        p.Height = 560;
        try
        {
            p.Show();
            var hwnd = new System.Windows.Interop.WindowInteropHelper(p).Handle;
            Pump();
            var initial = ImageCenter(p);
            Invoke(p, "ShowActions");
            Pump();
            var strip = (PinToolbarWindow)p.OwnedWindows[0];
            var buttons = (PinActionBar)strip.PanelHost.Content;
            Require(strip.IsVisible && !strip.ShowActivated && buttons.Zoom.Text == "100%", "native pin hover failed");
            AssertImage(p, initial, 960 * VisualTreeHelper.GetDpi(p).DpiScaleX, 540 * VisualTreeHelper.GetDpi(p).DpiScaleY, "hover");
            buttons.Rotate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            AssertImage(p, initial, 540, 960, "quick rotate");
            for (int i = 0; i < 3; ++i) { p.Rotate90Clockwise(); Pump(); }
            Invoke(p, "SetZoom", 1.5, null);
            Pump();
            Require(buttons.Zoom.Text == "150%", "stale pin readout");
            buttons.Reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            AssertImage(p, initial, 960, 540, "quick reset");
            p.SetPinHidden(true);
            Require(!strip.IsVisible, "hidden pin leaked controls");
            p.SetPinHidden(false);
            Invoke(p, "ShowActions");
            p.SetClickThrough(true);
            Require(!strip.IsVisible, "pin buttons leaked in click through");
            Pump();
            var limit = System.Windows.Forms.SystemInformation.MaxWindowTrackSize;
            foreach (var display in System.Windows.Forms.Screen.AllScreens)
            {
                var b = display.Bounds;
                foreach (var anchor in new[] {
                    new Point(b.Left + b.Width / 2, b.Top + b.Height / 2),
                    new Point(b.Left + b.Width / 3, b.Top + b.Height / 4) })
                {
                    Invoke(p, "PositionZoomWindow", 1.0, true, anchor, new Vector());
                    Pump();
                    var wheel = anchor;
                    foreach (double zoom in new[] { 1.9, 2, 2.1, 2.2, 2.4, 3, 5, 3, 2.4, 2.1, 2, 1.9, 1 })
                    {
                        Set(p, "_zoom", zoom);
                        Invoke(p, "BeginZoomHandoff", true, wheel, new Vector());
                        Pump();
                        WindowRect r;
                        Require(GetWindowRect(hwnd, out r) && r.Right - r.Left <= limit.Width && r.Bottom - r.Top <= limit.Height,
                            "oversized native viewport");
                        AssertImage(p, anchor, 960 * zoom, 540 * zoom, "zoom " + zoom);
                        var badge = p.MicroHud.PointToScreen(new Point());
                        Require(display.WorkingArea.Contains((int)badge.X, (int)badge.Y),
                            "zoom badge outside the active display at " + badge);
                        wheel = ImageCenter(p);
                    }
                    Invoke(p, "SetZoom", 5.0, null);
                    Pump();
                    p.Rotate90Clockwise();
                    Pump();
                    AssertImage(p, anchor, 2700, 4800, "rotate at 500%");
                    p.Rotate90Clockwise();
                    Pump();
                    Invoke(p, "SetZoom", 1.0, null);
                    Pump();
                    AssertImage(p, anchor, 960, 540, "return to 100%");
                    Console.WriteLine("PASS native zoom, rotation and restore at " + anchor);
                }
            }
        }
        finally { p.CloseWithoutArchive(); }
    }

    static void Editing()
    {
        var mask = new AnnotationItem { Kind = AnnotationToolKind.Obfuscate, ObfuscateKind = ObfuscateShape.Rectangle,
            Start = new Point(100, 30), End = new Point(160, 60) };
        var arrow = new AnnotationItem { Kind = AnnotationToolKind.Arrow, Start = new Point(20, 40), End = new Point(50, 40) };
        var c = new AnnotationCanvas();
        c.LoadItems(new[] { mask, arrow });
        var history = (AnnotationHistory)typeof(AnnotationCanvas).GetField("_history", Private).GetValue(c);
        history.PushSnapshot(new[] { mask });
        c.OffsetAll(20, 25);
        c.Undo();
        Require(c.Items.Count == 1 && c.Items[0].Start == new Point(120, 55), "mask moved on undo");
        c.OffsetAll(-7, 0);
        c.Redo();
        Require(c.Items.Count == 2 && c.Items[0].Start == new Point(113, 55), "mask moved on redo");

        using (var original = new Bitmap(1024, 768))
        {
            using (var g = System.Drawing.Graphics.FromImage(original))
            {
                g.Clear(GdiColor.White);
                g.FillRectangle(System.Drawing.Brushes.Black, 105, 36, 1, 1);
            }
            var border = new AnnotationItem { Kind = AnnotationToolKind.Rectangle,
                Start = new Point(4, 4), End = new Point(1000, 740) };
            using (var merged = AnnotationRenderer.RenderMergedBitmap(original, new[] { mask, border, arrow }))
            {
                Require(original.GetPixel(105, 36).R == 0 && merged.GetPixel(105, 36).R > 128, "mask or source pixels");
                Require(merged.GetPixel(1000, 400).G < 150 && merged.GetPixel(201, 740).G < 150, "outline edges missing");
                Require(merged.GetPixel(512, 382).ToArgb() == GdiColor.White.ToArgb(), "unpainted pixel changed");
            }
        }

        var pin = new ImagePinWindow(new Bitmap(300, 200), new[] { mask }, new NativeRect(0, 0, 300, 200));
        var zoom = pin.GetType().GetField("_zoom", Private);
        for (int i = 0; i < 6; i++) Invoke(pin, "StartWheelZoom", 1.0 / 6);
        Require(Math.Abs((double)zoom.GetValue(pin) - 1.10) < 0.00001, "high resolution wheel ignored");
        var t = pin.GetType();
        var model = pin.OcrModel;
        var line = new DetectedOcrLine(new NativeRect(1, 1, 35, 15), "old", null);
        model.SetLines(new[] { line });
        t.GetField("_isSelectingOcr", Private).SetValue(pin, true);
        pin.ExitOcrSelectMode();
        Require(model.LineCount == 0 && string.IsNullOrEmpty(model.BuildSelectedText(true)), "previous OCR session leaked");
        pin.CloseWithoutArchive();
    }

    // Deliberately ignore cancellation until after the next request has already returned.
    sealed class DelayedOcr : IOcrProvider
    {
        public volatile bool Started;
        public bool Masked;
        public CancellationToken Cancellation;
        public TaskCompletionSource<List<IOcrLineFeature>> Old = new TaskCompletionSource<List<IOcrLineFeature>>();
        public readonly int UiThread = Thread.CurrentThread.ManagedThreadId;
        public IList<OcrLanguage> GetAvailableLanguages() { return new OcrLanguage[0]; }
        public Task<List<IOcrLineFeature>> DoOcrAsync(Greenshot.Base.Interfaces.ISurface surface, string language) { throw new NotSupportedException(); }
        public Task<List<IOcrLineFeature>> DoOcrAsync(System.Drawing.Image image, string language) { throw new NotSupportedException(); }
        public Task<List<IOcrLineFeature>> DoOcrAsync(System.Drawing.Image image, IReadOnlyList<NativeRect> parts,
            IProgress<IReadOnlyList<IOcrLineFeature>> progress, Func<IReadOnlyList<NativeRect>> text,
            string language, CancellationToken cancellation)
        {
            if (Thread.CurrentThread.ManagedThreadId == UiThread) throw new Exception("OCR used UI thread");
            if (Started) return Task.FromResult(Lines("新结果"));
            Masked = image.Width == 300 && image.Height == 180 && ((Bitmap)image).GetPixel(105, 36).R > 128;
            Cancellation = cancellation;
            Started = true;
            return Old.Task;
        }

        public static List<IOcrLineFeature> Lines(string text)
        {
            return new List<IOcrLineFeature> { new DetectedOcrLine(new NativeRect(2, 4, 90, 20), text, null) };
        }
    }

    static Bitmap SampleText()
    {
        var image = new Bitmap(680, 210);
        using (var g = System.Drawing.Graphics.FromImage(image))
        using (var font = new System.Drawing.Font("Microsoft YaHei UI", 32, System.Drawing.GraphicsUnit.Pixel))
        {
            g.Clear(GdiColor.White);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.DrawString("LumeShot 2026", font, System.Drawing.Brushes.Black, 20, 18);
            g.DrawString("清晨六点，山谷里还有薄雾。", font, System.Drawing.Brushes.Black, 20, 78);
            g.DrawString("沿着湖岸向西，能看见第一束光。", font, System.Drawing.Brushes.Black, 20, 138);
        }
        return image;
    }

    static void WindowsOcr()
    {
        IniConfigHelper.EnsureSection<Greenshot.Configuration.IWin10Configuration>(() => new Greenshot.Configuration.Win10ConfigurationImpl());
        var engine = new Greenshot.Plugin.Win10.Win10OcrProvider();
        var selector = new Greenshot.Plugin.Win10.OcrEngineSelector();
        var tags = new List<string>();
        foreach (var language in engine.GetAvailableLanguages()) tags.Add(language.LanguageTag);
        Console.WriteLine("Windows OCR languages: " + string.Join(", ", tags));
        var layer = new OcrImageOverlay();
        var actions = new OcrActionToolbar();
        SimpleServiceProvider.Current.AddService<IOcrEngine>(engine);
        SimpleServiceProvider.Current.AddService<IOcrProvider>(selector);
        try
        {
            var pending = layer.RecognizeAsync(SampleText, actions);
            for (int i = 0; i < 300 && !pending.IsCompleted; i++) Pump();
            Require(pending.IsCompleted && layer.Model.LineCount > 0, "Real Windows OCR: " + actions.StatusText.Text);
            string text = layer.Model.BuildSelectedText(true);
            Console.WriteLine("Windows OCR: " + text.Replace("\n", " ").Replace("\r", ""));
            Require(text.Contains("2026") || text.Contains("山谷"), "Windows OCR did not recognize the test card");
            var line = layer.Model.Lines[0];
            layer.Model.ToggleLine(line);
            Require(layer.Model.SelectedLineCount == 1 && !string.IsNullOrEmpty(layer.Model.BuildSelectedText(false)),
                "Windows OCR selection");
            Console.WriteLine("PASS native offline recognition and line selection");
        }
        finally
        {
            layer.Reset();
            SimpleServiceProvider.Current.RemoveService<IOcrProvider>(selector);
            SimpleServiceProvider.Current.RemoveService<IOcrEngine>(engine);
        }
    }

    static DetectedOcrLine Cell(string text, int x, int y, int width)
    {
        return new DetectedOcrLine(new NativeRect(x, y, width, 14), text, null);
    }

    static OcrWordInfo Word(string text, int x, int width)
    {
        return new OcrWordInfo(text, new NativeRect(x, 8, width, 14));
    }

    static void OcrFormatting()
    {
        // Deliberately shuffled, with baseline jitter, a missing cell and a separate paragraph.
        var rows = new[] {
            Cell("合计", 192, 3, 28), Cell("1,280.00", 192, 25, 65), Cell("月卡", 6, 24, 28),
            Cell("名称", 6, 2, 28), Cell("数量", 94, 1, 28), Cell("12", 94, 23, 16),
            Cell("积分", 6, 45, 28), Cell("92.40", 192, 46, 44), Cell("单位为元", 192, 94, 56)
        };
        const string table = "名称\t数量\t合计\r\n月卡\t12\t1,280.00\r\n积分\t\t92.40";
        string full = table + "\r\n\r\n单位为元";
        var model = new OcrSelectionModel();
        model.SetLines(rows);
        Require(OcrLines.JoinLines(rows) == full && model.BuildAllText() == full && model.BuildSelectedText(true) == full,
            "row order, empty table cell or paragraph: " + model.BuildAllText());
        model.ToggleSelectAll();
        Require(model.LineCount == 4 && model.SelectedLineCount == 4, "OCR counted fragments instead of rows");
        Require(model.BuildSelectedText() == full, "select all changed line breaks");
        model.ClearSelection();
        foreach (int i in new[] { 0, 1, 7 }) model.ToggleLine(rows[i]);
        string column = "合计\r\n1,280.00\r\n92.40";
        Require(model.BuildSelectedText() == column &&
            OcrLines.JoinLines(rows, new NativeRect(188, 0, 75, 65)) == column,
            "single column retained unselected cells");
        var mixed = new DetectedOcrLine(default(OcrBox), "unformatted", new List<OcrWordInfo> {
            Word("总", 0, 14), Word("额", 14, 14), Word("：", 28, 10), Word("￥", 39, 9),
            Word("1", 49, 6), Word("2", 59, 6), Word(".", 66, 2), Word("50", 69, 14),
            Word("元", 84, 14), Word("，", 99, 7), Word("Hello", 109, 32), Word("world", 146, 36),
            Word("!", 183, 4), Word("2026", 225, 32), Word("-", 258, 5), Word("12", 264, 15)
        });
        Require(model.BuildSingleLineText(mixed) == "总额：￥12.50元，Hello world!\t2026-12",
            "mixed script or numeric spacing: " + model.BuildSingleLineText(mixed));
        Require(OcrLines.JoinLines(new[] { mixed }, new NativeRect(108, 7, 80, 17)) == "Hello world!",
            "filtered tokens inherited a leading tab");
        var date = new DetectedOcrLine(default(OcrBox), null, new List<OcrWordInfo> {
            Word("2026-12-16", 0, 80), Word("09", 84, 14), Word(":", 98, 3), Word("30", 102, 14) });
        Require(model.BuildSingleLineText(date) == "2026-12-16 09:30", "date and time ran together");
        var sparse = new[] { Cell("项目", 0, 0, 28), Cell("编号", 90, 0, 28), Cell("金额", 180, 0, 28),
            Cell("12", 90, 22, 16), Cell("3.50", 180, 22, 32), Cell("月卡", 0, 44, 28), Cell("A8", 90, 44, 16) };
        Require(OcrLines.JoinLines(sparse) == "项目\t编号\t金额\r\n\t12\t3.50\r\n月卡\tA8\t", "missing outside table cells");
        Require(OcrLines.JoinLines(new[] { Cell("Line", 0, 0, 40), Cell("one", 69, 0, 26), Cell("Line two", 0, 24, 100) })
            == "Line one\r\nLine two", "an isolated gap turned prose into a table");
        var list = new[] { Cell("截图", 0, 0, 28), Cell("F1", 208, 0, 14),
            Cell("快存", 0, 50, 28), Cell("F12", 201, 50, 21),
            Cell("贴图", 0, 100, 28), Cell("F3", 208, 100, 14) };
        Require(OcrLines.JoinLines(list) == "截图\tF1\r\n快存\tF12\r\n贴图\tF3",
            "evenly spaced rows gained blank paragraphs");
        var price = new DetectedOcrLine(default(OcrBox), "Price 2 per item", new List<OcrWordInfo> {
            Word("Price", 0, 34), Word("2", 40, 8), Word("per", 54, 22), Word("item", 82, 29) });
        var lostDigit = new DetectedOcrLine(default(OcrBox), "Price per item", new List<OcrWordInfo> {
            Word("Price", 0, 34), Word("per", 54, 22), Word("item", 82, 29) });
        var protectedPrice = Greenshot.Plugin.Win10.WindowsOcrRefinement.Refine(
            new List<IOcrLineFeature> { price }, new List<IOcrLineFeature> { lostDigit }, CancellationToken.None);
        Require(OcrLines.JoinLines(protectedPrice) == "Price 2 per item", "second OCR pass dropped a number");
        var exact = new DetectedOcrLine(default(OcrBox), "one  two", new List<OcrWordInfo> {
            Word("one", 0, 22), Word("two", 30, 22) }) { Source = TextSource.UiAutomation };
        Require(model.BuildSingleLineText(exact) == "one  two", "native text spacing discarded");
        var rotated = new List<IOcrLineFeature>();
        foreach (var line in rows)
            rotated.Add(new DetectedOcrLine(OcrBox.FromRect(line.Box.Unrotated, 7, new Point(130, 50)), line.Text, null));
        Require(OcrLines.JoinLines(rotated) == full, "tilted table sorted by raw coordinates");
        Require(string.IsNullOrEmpty(OcrLines.JoinLines(null)) && string.IsNullOrEmpty(OcrLines.JoinLines(new IOcrLineFeature[0])),
            "empty OCR result");
        Console.WriteLine("PASS OCR paragraphs, spaces, dates, amounts, partial selection and skewed table with empty cells");
    }

    static void OcrLifecycle()
    {
        var fake = new DelayedOcr();
        var window = new Greenshot.Capturing.Views.CaptureWindow(new NativeRect(0, 0, 800, 630));
        var original = new Bitmap(800, 630);
        using (var g = System.Drawing.Graphics.FromImage(original))
        {
            g.Clear(GdiColor.White);
            g.FillRectangle(System.Drawing.Brushes.Black, 125, 66, 1, 1);
        }
        using (var capture = new Capture(original))
        {
            Set(window, "_capture", capture);
            Set(window, "_isEditingSelection", true);
            Set(window, "_editSelectionRect", new NativeRect(20, 30, 300, 180));
            window.AnnotationHost.LoadItems(new[] { new AnnotationItem {
                Kind = AnnotationToolKind.Obfuscate, ObfuscateKind = ObfuscateShape.Rectangle,
                Start = new Point(100, 30), End = new Point(160, 60) } });
            Invoke(window, "UpdateEditSelectionVisuals", true);
            SimpleServiceProvider.Current.AddService<IOcrProvider>(fake);
            try
            {
                Invoke(window, "StartRegionReview");
                for (int i = 0; i < 40 && !fake.Started; i++) Pump();
                Require(fake.Started && fake.Masked, "worker did not receive the redacted region");
                Invoke(window, "LeaveOcr");
                Require(fake.Cancellation.IsCancellationRequested && window.AnnotationHost.Items.Count == 1,
                    "returning from OCR did not cancel or keep annotations");
                Invoke(window, "StartRegionReview");
                var model = window.RegionWords.Model;
                for (int i = 0; i < 40 && model.LineCount == 0; i++) Pump();
                Require(model.BuildSelectedText(true) == "新结果", "missing second recognition");
                Invoke(window, "ToggleCaptureOcrEditor");
                window.OcrToolbarHost.EditorTextBox.Text = "校对稿";
                fake.Old.SetResult(DelayedOcr.Lines("过期结果"));
                Pump();
                Require(model.BuildSelectedText(true) == "新结果" &&
                    window.OcrToolbarHost.GetActiveEditorTextOrNull() == "校对稿", "stale result replaced the new selection");
                Require(original.GetPixel(125, 66).R == 0, "recognition modified the original");
                Invoke(window, "LeaveOcr");
            }
            finally
            {
                SimpleServiceProvider.Current.RemoveService<IOcrProvider>(fake);
                Invoke(window, "CleanupLumeShotOverlays");
            }
        }
        Console.WriteLine("PASS OCR redaction, cancellation, delayed completion and draft protection");
    }

    static void FilterPixels()
    {
        // Verify edge clamping, alpha, partial blocks, and the transition to independent workers.
        foreach (var size in new[] { new Size(3, 7), new Size(63, 49), new Size(513, 260) })
        {
            int w = (int)size.Width, h = (int)size.Height, stride = w * 4;
            var pixels = new byte[stride * h];
            new Random(307).NextBytes(pixels);
            var image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            var renderer = new AnnotationRenderer();
            using (var dc = new DrawingVisual().RenderOpen()) renderer.Render(dc, image, null, null, null, false);
            var rectangle = new Int32Rect(0, 0, w, h);
            int r = w == 3 ? 24 : 7;
            var output = (BitmapSource)Invoke(renderer, "BuildBlurPatch", rectangle, r);
            var actual = new byte[pixels.Length];
            output.CopyPixels(actual, stride, 0);
            var original = (byte[])pixels.Clone();
            for (int pass = 0; pass < 4; pass++)
            {
                var next = new byte[pixels.Length];
                bool horizontal = pass % 2 == 0;
                for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                for (int c = 0; c < 4; c++)
                {
                    int sum = 0;
                    for (int k = -r; k <= r; k++)
                    {
                        int u = horizontal ? Math.Max(0, Math.Min(w - 1, x + k)) : x;
                        int v = horizontal ? y : Math.Max(0, Math.Min(h - 1, y + k));
                        sum += original[v * stride + 4 * u + c];
                    }
                    next[y * stride + 4 * x + c] = (byte)(sum / (r * 2 + 1));
                }
                original = next;
            }
            for (int i = 0; i < actual.Length; i++) Require(actual[i] == original[i], "blur channel mismatch");

            var mosaic = (BitmapSource)Invoke(renderer, "BuildMosaicPatch", rectangle, r);
            mosaic.CopyPixels(actual, stride, 0);
            for (int y = 0; y < h; y += r)
            for (int x = 0; x < w; x += r)
            for (int c = 0; c < 4; c++)
            {
                int sum = 0, count = 0;
                for (int j = y; j < Math.Min(y + r, h); j++)
                for (int i = x; i < Math.Min(x + r, w); i++)
                {
                    sum += pixels[j * stride + i * 4 + c];
                    count++;
                }
                for (int j = y; j < Math.Min(y + r, h); j++)
                for (int i = x; i < Math.Min(x + r, w); i++)
                    Require(actual[j * stride + i * 4 + c] == sum / count, "mosaic channel mismatch");
            }
        }
    }

    static int encodeThread;

    // With no formats there is no clipboard write. Observe the thread creating the payload.
    static IEnumerable<Greenshot.Base.Core.Enums.ClipboardFormat> NoFormats()
    {
        encodeThread = Thread.CurrentThread.ManagedThreadId;
        yield break;
    }

    static void ClipboardFormats()
    {
        var encode = typeof(ClipboardHelper).GetMethod("CreatePngStream", Shared);
        using (var bmp = new Bitmap(301, 271))
        {
            using (var g = System.Drawing.Graphics.FromImage(bmp)) g.Clear(GdiColor.FromArgb(255, 12, 87, 168));
            foreach (int alpha in new[] { 255, 254, 81, 0 })
            {
                bmp.SetPixel(300, 270, GdiColor.FromArgb(alpha, 22, 50, 90));
                var opaque = ClipboardBitmapConverter.IsOpaque(bmp);
                Require(opaque == (alpha == 255), "a single transparent pixel was missed");
                using (var stream = (Stream)encode.Invoke(null, new object[] { bmp, null, opaque }))
                using (var decoded = new Bitmap(stream))
                {
                    Require(decoded.GetPixel(300, 270).A == alpha, "PNG alpha changed");
                    Require(decoded.GetPixel(0, 0).ToArgb() == bmp.GetPixel(0, 0).ToArgb(), "PNG color changed");
                }
            }
            using (var data = ClipboardHelper.CreateContent(bmp, new Greenshot.Base.Core.Enums.ClipboardFormat[0]))
                Require(!data.HasData, "empty clipboard formats");
            var service = ClipboardService.Current;
            encodeThread = 0;
            try { service.SetImageAsync(bmp, NoFormats(), cancellationToken: new CancellationToken(true)).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
            Require(encodeThread == 0, "cancelled image was encoded");
            try { service.SetImageAsync(bmp, NoFormats()).GetAwaiter().GetResult(); }
            catch (InvalidOperationException) { }
            Require(encodeThread != 0 && encodeThread != Thread.CurrentThread.ManagedThreadId, "clipboard encoding ran on dispatcher");
        }
    }

    static void Conflicts()
    {
        var key = HotkeySequence.Parse(PinManager.ClickThroughShortcut);
        int first = HotkeyManager.RegisterHotKey(key, delegate { });
        int second = HotkeyManager.RegisterHotKey(HotkeySequence.Parse("Alt + F3"), delegate { });
        Require(first > 0 && second < 0 && HotkeyManager.IsRegistered(key), "hotkey ownership changed");
        HotkeyManager.UnregisterHotKey(first);
        var window = new LumeShotSettingsWindow();
        foreach (var chord in new[] { "Shift + F3", "Ctrl + Shift + F3", "Alt + F3", "F3", "F12" })
            Require(Invoke(window, "FindConflict", "Region", chord) != null, "undetected conflict " + chord);
        Require(Invoke(window, "FindConflict", "Region", "F1") == null, "own shortcut rejected");
    }

    static void Geometry()
    {
        foreach (var size in new[] { new Size(360, 280), new Size(472, 300), new Size(512, 384), new Size(528, 384), new Size(640, 480), new Size(853.33, 480),
            new Size(1092.8, 614.4), new Size(1280, 720), new Size(1920, 1080), new Size(720, 1280) })
        foreach (var width in new[] { 8, 132, 332, 640, size.Width })
        foreach (var height in new[] { 8, 240, 252, 340, size.Height })
        foreach (var x in new[] { -36, 0, 10, (size.Width - width) / 2, size.Width - width, size.Width - width + 38 })
        foreach (var y in new[] { -21, 0, 80, (size.Height - height) / 2, size.Height - height, size.Height - height + 38 })
        {
            var selection = new Rect(x, y, width, height);
            var plain = ToolbarLayout.Place(selection, size, AnnotationToolKind.Select);
            var label = plain.PlaceBadge(selection, size, new Size(114, 28));
            for (int i = 0; i < 8; i++)
            {
                var l = ToolbarLayout.Place(selection, size, (AnnotationToolKind)(i + 1));
                Require(l.Bar == plain.Bar && label == l.PlaceBadge(selection, size, label.Size),
                    "tool selection moved adjacent controls");
                var screen = new Rect(size);
                if (!screen.Contains(l.Bar) || !screen.Contains(l.Options) || !screen.Contains(label) ||
                    l.Bar.IntersectsWith(l.Options) || label.IntersectsWith(l.Bar) || label.IntersectsWith(l.Options))
                    throw new Exception(string.Format("Layout {0} sel {1}, bar {2} props {3} badge {4}",
                        size, selection, l.Bar, l.Options, label));
                checkedLayouts++;
            }
        }
    }

    static void Layout(FrameworkElement view, Size size)
    {
        view.Measure(size);
        view.Arrange(new Rect(size));
        view.UpdateLayout();
    }

    static void Render(FrameworkElement view, Size size, RenderTargetBitmap target)
    {
        Layout(view, size);
        target.Clear();
        target.Render(view);
        rendered++;
    }

    static void Snapshot(string name, RenderTargetBitmap target, Size area)
    {
        if (!gallery) return;
        int x = (int)Math.Round(area.Width * target.DpiX / 96);
        int y = (int)Math.Round(area.Height * target.DpiY / 96);
        var image = new CroppedBitmap(target, new Int32Rect(0, 0, Math.Min(x, target.PixelWidth), Math.Min(y, target.PixelHeight)));
        Directory.CreateDirectory("Frames");
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using (var file = File.Create(Path.Combine("Frames", name + ".png"))) encoder.Save(file);
    }

    static Rect Bounds(FrameworkElement element, FrameworkElement parent)
    {
        return new Rect(element.TranslatePoint(new Point(), parent), element.RenderSize);
    }

    static void CheckRow(FrameworkElement panel, FrameworkElement root, params Button[] items)
    {
        var box = Bounds(panel, root);
        box.Inflate(1, 1);
        var previous = Rect.Empty;
        foreach (var item in items)
        {
            var rect = Bounds(item, root);
            Require(box.Contains(rect) && rect.Width >= 26 && rect.Height >= 26, "button outside panel " + item.Name);
            if (!previous.IsEmpty)
                Require(previous.Right <= rect.Left + 0.01 || previous.Bottom <= rect.Top + 0.01, "overlap " + item.Name);
            previous = rect;
        }
    }

    static Rect Painted(FrameworkElement element, FrameworkElement frame)
    {
        return element.TransformToAncestor(frame).TransformBounds(new Rect(element.RenderSize));
    }

    static void NarrowLayouts(FloatingToolbar tools, RenderTargetBitmap target)
    {
        var settings = new LumeShotSettingsWindow();
        var frame = (FrameworkElement)settings.Content;
        var ocr = new OcrActionToolbar();
        foreach (var size in new[] { new Size(360, 252), new Size(420, 262), new Size(472, 300), new Size(528, 384) })
        {
            var bounds = new Rect(size);
            foreach (string page in new[] { "hotkeys", "general", "about" })
            {
                settings.SelectTab(page);
                Render(frame, size, target);
                CheckSettingsCorners(frame, target);
                Require(bounds.Contains(Painted(settings.ContentHost, frame)) &&
                    Painted(settings.TitleButton, frame).Contains(Painted(settings.Emblem, frame)),
                    "client area overflow: " + size + page);
                if (page == "hotkeys")
                {
                    Require(bounds.Contains(Painted(settings.HotkeyPinBtn, frame)) &&
                        Painted(settings.HotkeyPinBtn, frame).Bottom < Painted(settings.ResetKeysBtn, frame).Top,
                        "narrow binding row clipped");
                    Snapshot("narrow-" + size.Width, target, size);
                }
            }

            foreach (bool pin in new[] { true, false })
            {
                tools.ShowPinButton = !pin;
                tools.ConfirmLabel = pin ? "完成" : "复制";
                foreach (var kind in new[] { AnnotationToolKind.Arrow, AnnotationToolKind.Text, AnnotationToolKind.Obfuscate })
                {
                    tools.ChooseTool(kind, true);
                    var l = tools.ArrangeForCapture(bounds, size);
                    Render(tools, size, target);
                    var strip = Painted(tools.CommandBar, tools);
                    var opts = Painted(tools.PropertyCapsule, tools);
                    Require(bounds.Contains(strip) && bounds.Contains(opts) && !strip.IntersectsWith(opts),
                        "narrow toolbar bounds at " + size);
                    var check = strip;
                    check.Inflate(1, 1);
                    foreach (var item in new[] { tools.BtnRect, tools.BtnText, tools.BtnStep, tools.BtnRedo, tools.BtnOcr, tools.BtnCopy })
                        Require(check.Contains(Painted(item, tools)), "clipped command " + item.Name + " at " + size);
                    Require(l.Compact == (size.Width < ToolbarLayout.BarWidth + 20), "wrong strip variant");
                    if (!pin && kind == AnnotationToolKind.Text) Snapshot("compact-" + size.Width, target, size);
                }
            }
            OcrPlacement(ocr, size, target);
        }
    }

    static void OcrPlacement(OcrActionToolbar ocr, Size size, RenderTargetBitmap target)
    {
        foreach (var region in new[] { new Rect(size), new Rect(16, 10, 170, 37),
            new Rect(size.Width - 90, size.Height - 85, 58, 67), new Rect(50, size.Height / 2, 70, 56) })
        {
            ocr.ResetEditor();
            var anchor = ocr.PlaceBeside(region, size);
            var scale = ocr.MaxWidth / 500.0;
            Render(ocr, new Size(ocr.MaxWidth, 46 * scale), target);
            var button = Painted(ocr.BtnCopy, ocr);
            ocr.OpenEditor("天光");
            var expanded = ocr.PlaceBeside(region, size);
            var box = new Size(ocr.MaxWidth, 222 * scale);
            Render(ocr, box, target);
            var after = Painted(ocr.BtnCopy, ocr);
            Require(new Rect(size).Contains(new Rect(expanded, box)) &&
                Math.Abs(anchor.Y + button.Top - expanded.Y - after.Top) < 1.6 &&
                Math.Abs(anchor.X + button.Left - expanded.X - after.Left) < 1.6, "OCR changed button position at " + size);
            ocr.ResetEditor();
        }
    }

    static void CheckGuides(RenderTargetBitmap target, double scale, int originX = 0)
    {
        int width = target.PixelWidth, height = target.PixelHeight;
        var w = new Greenshot.Capturing.Views.CaptureWindow(new NativeRect(originX, 0, width, height));
        var frame = (FrameworkElement)w.Content;
        var size = new Size(width / scale, height / scale);
        Invoke(w, "ApplyDpiScale", new DpiScale(scale, scale));
        Set(w, "_isRemoteSession", false);
        int x = width / 3, y = height / 3;
        Set(w, "_cursorPos", new NativePoint(x, y));
        Invoke(w, "UpdateCrosshair", true);
        Render(frame, size, target);
        Require(PixelAlpha(target, 0, y) == 255 && PixelAlpha(target, width - 1, y) == 255 &&
            PixelAlpha(target, x, 0) == 255 && PixelAlpha(target, x, height - 1) == 255,
            "guides do not reach all four screen edges at " + size);
        Require(PixelAlpha(target, x, y) == 0 && PixelAlpha(target, x + 1, 0) == 0x42 &&
            PixelAlpha(target, 0, y + 1) == 0x42 && PixelAlpha(target, x + 2, 0) == 0,
            "guide width or open sampling point at " + scale);
        Require(!w.VerticalLine.IsHitTestVisible && !w.HorizontalLine.IsHitTestVisible, "guides intercept mouse input");

        Set(w, "_cursorPos", new NativePoint(width - 1, height - 1));
        Invoke(w, "UpdateCrosshair", true);
        Render(frame, size, target);
        Require(PixelAlpha(target, 0, height - 1) == 255 && PixelAlpha(target, width - 1, 0) == 255 &&
            PixelAlpha(target, x, 0) == 0 && PixelAlpha(target, 0, y) == 0, "moving guides left trails");
        Invoke(w, "UpdateCrosshair", false);
        Render(frame, size, target);
        Require(PixelAlpha(target, 0, height - 1) == 0 && PixelAlpha(target, width - 1, 0) == 0 &&
            w.Aim.Visibility == Visibility.Collapsed, "guides still visible in the editor");
        Set(w, "_isRemoteSession", true);
        Invoke(w, "UpdateCrosshair", true);
        Require(w.VerticalLine.Visibility == Visibility.Collapsed && w.HorizontalLine.Visibility == Visibility.Collapsed,
            "remote optimization lost");
    }

    static void RenderAt(int width, int height, double scale)
    {
        Console.WriteLine("Rendering {0}x{1} @ {2}%", width, height, scale * 100);
        CaptureEdges(scale);
        var size = new Size(width / scale, height / scale);
        var target = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        CheckGuides(target, scale);
        var c = new AnnotationCanvas();
        var b = new FloatingToolbar();
        b.AttachCanvas(c);
        var layouts = new[] {
            new Rect(size.Width - 418, 62, 360, 277),
            new Rect(5, 65, 396, 306),
            new Rect(55, 64, 128, 57),
            new Rect(size.Width - 133, size.Height - 120, 72, 44),
            new Rect(size)
        };
        foreach (var selection in layouts)
        foreach (var pin in new[] { false, true })
        {
            b.ShowPinButton = !pin;
            b.ConfirmLabel = pin ? "完成" : "复制";
            var baseLayout = b.ArrangeForCapture(selection, size);
            for (int i = 0; i <= 8; i++)
            {
                b.CloseOptions();
                c.ActiveTool = (AnnotationToolKind)i;
                for (int expanded = 0; expanded <= 1; expanded++)
                {
                    if (expanded == 1)
                    {
                        if (i == 0) break;
                        b.ChooseTool((AnnotationToolKind)i);
                    }
                    var l = b.ArrangeForCapture(selection, size);
                    Render(b, size, target);
                    AssertSquare(b);
                    Require(l.Bar == baseLayout.Bar && Bounds(b.CommandBar, b) == l.Bar, "command strip moved");
                    Require((expanded == 1) == (b.PropertyCapsule.Visibility == Visibility.Visible), "unexpected options");
                    if (expanded == 1)
                    {
                        Require(Bounds(b.PropertyCapsule, b) == l.Options, "measured options " + i);
                        foreach (var child in new[] {b.BtnSizeLarge, b.BtnShapeRect, b.BtnModeMosaic, b.BtnTextPill, b.SwatchRed, b.SwatchDark})
                            if (child.RenderSize.Width > 0 && child.TranslatePoint(new Point(), b).Y > 0 &&
                                (child == b.BtnSizeLarge || (child == b.BtnShapeRect || child == b.BtnModeMosaic ? i == 6 :
                                  child == b.BtnTextPill ? i == 7 : i != 6)))
                                Require(l.Options.Contains(Bounds(child, b)), "property outside row " + child.Name);
                    }
                    CheckRow(b.CommandBar, b, b.BtnRect, b.BtnEllipse, b.BtnArrow, b.BtnLine, b.BtnFreehand,
                        b.BtnObfuscate, b.BtnText, b.BtnStep, b.BtnUndo, b.BtnRedo, b.BtnOcr,
                        pin ? b.BtnPinCopy : b.BtnPin, b.BtnSave, b.BtnCancel, b.BtnCopy);
                    if (selection == layouts[1] && (i == 3 || i == 6 || i == 7) && expanded == 1)
                        Snapshot((pin ? "pin-strip-" : "strip-") + i, target, size);
                    Require(b.InputHitTest(new Point(1, 1)) == null, "empty space intercepts pointer");
                }
            }
        }
        NarrowLayouts(b, target);
        OcrPlacement(new OcrActionToolbar(), size, target);
        b.DetachCanvas();
        var actions = new PinActionBar();
        foreach (var region in layouts)
        {
            var bounds = actions.Place(region, size);
            Require(new Rect(size).Contains(bounds), "pin bar off screen");
            Render(actions, bounds.Size, target);
            CheckRow(actions, actions, actions.Reset, actions.Rotate, actions.Edit, actions.Read, actions.Copy, actions.Dismiss);
            var close = Painted(actions.Dismiss, actions);
            actions.Zoom.Text = "500%";
            Render(actions, bounds.Size, target);
            Require(close == Painted(actions.Dismiss, actions), "pin zoom readout moved buttons");
        }
        Snapshot("pin-actions", target, actions.RenderSize);
        SettingsAndOcr(target);
        PinsAndFeedback(target);
        MenuVariants(target);
    }

    static void MenuVariants(RenderTargetBitmap target)
    {
        var tray = new Greenshot.Shell.TrayMenu(null);
        var plain = (ContextMenu)Invoke(tray, "Build");
        CheckMenu(plain, "tray", 7, target);
        var note = new TextPinWindow("清晨六点");
        var pin = new ImagePinWindow(new Bitmap(320, 200), null, new NativeRect(0, 0, 320, 200));
        CheckMenu((ContextMenu)Invoke(tray, "Build"), "tray-active", 10, target);
        CheckMenu(note.BuildContextMenu(), "note-menu", 7, target);
        Set(note, "_noteFontSize", 20.0);
        CheckMenu(note.BuildContextMenu(), "note-reset", 8, target);
        CheckMenu(pin.BuildContextMenu(), "image-menu", 10, target);
        Set(pin, "_zoom", 1.5);
        var zoomed = pin.BuildContextMenu();
        CheckMenu(zoomed, "image-zoom", 11, target);
        var options = (MenuItem)zoomed.Items[8];
        var opacity = (MenuItem)options.Items[3];
        CheckMenu(MoveSubmenu(options), "image-appearance", 4, target);
        CheckMenu(MoveSubmenu(opacity), "image-opacity", 10, target);
        note.SetClickThrough(true);
        var through = (ContextMenu)Invoke(tray, "Build");
        CheckMenu(through, "tray-through", 11, target);
        Require(((MenuItem)through.Items[6]).InputGestureText == PinManager.ClickThroughShortcut, "tray click-through shortcut");
        PinManager.ArchiveClosed(new ClosedPinRecord { IsText = true, Text = "草稿" });
        var restore = (ContextMenu)Invoke(tray, "Build");
        CheckMenu(restore, "tray-restore", 12, target);
        Require(((MenuItem)restore.Items[8]).InputGestureText == PinManager.RestoreShortcut, "tray restore shortcut");
        typeof(PinManager).GetField("_allHidden", Shared).SetValue(null, true);
        CheckMenu((ContextMenu)Invoke(tray, "Build"), "tray-hidden", 12, target);
        note.CloseWithoutArchive();
        pin.CloseWithoutArchive();
        CheckMenu((ContextMenu)Invoke(tray, "Build"), "tray-empty-restore", 9, target);
        PinManager.Shutdown();
    }

    // A separate host renders submenu children without opening a real input-grabbing Popup.
    static ContextMenu MoveSubmenu(MenuItem parent)
    {
        var host = Greenshot.Base.Wpf.ThemedMenu.CreateContextMenu();
        host.MinWidth = 204;
        while (parent.Items.Count > 0)
        {
            var item = parent.Items[0];
            parent.Items.RemoveAt(0);
            host.Items.Add(item);
        }
        return host;
    }

    static void CheckMenu(ContextMenu menu, string name, int count, RenderTargetBitmap target)
    {
        Require(menu.Items.Count == count, name + " row count " + menu.Items.Count);
        menu.Visibility = Visibility.Visible;
        menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = menu.DesiredSize;
        Require(size.Width > 120 && size.Height > 20, name + " bad size " + size);
        Render(menu, size, target);
        AssertSquare(menu);
        Snapshot(name, target, size);
        foreach (var entry in menu.Items)
        {
            var item = entry as MenuItem;
            if (item == null) continue;
            var shortcut = (TextBlock)item.Template.FindName("ShortcutText", item);
            var icon = (FrameworkElement)item.Template.FindName("IconPresenter", item);
            Require(item.ActualHeight >= 31 && Bounds(shortcut, menu).Right < size.Width &&
                Bounds(icon, menu).Right <= Bounds(shortcut, menu).Left, name + " clipped " + item.Header);
        }
    }

    static void CheckPinMark(ImagePinWindow pin, RenderTargetBitmap target)
    {
        Require(!pin.PinMark.IsHitTestVisible && Bounds(pin.PinMark, pin.ContentHost) == new Rect(pin.ContentHost.RenderSize),
            "pin corner changed image alignment or pointer input");
        double scale = target.DpiX / 96;
        int pad = (int)Math.Round(10 * scale);
        int width = (int)Math.Round(pin.ContentHost.ActualWidth * scale);
        int height = (int)Math.Round(pin.ContentHost.ActualHeight * scale);
        int shortest = Math.Min(width, height);
        int arm = shortest < 2 ? 0 : (int)Math.Round(Math.Min(12 * scale, shortest * 0.5));
        int stroke = shortest < 2 ? 0 : Math.Min((int)Math.Round(2 * scale), Math.Max(1, shortest / 3));
        int side = pad + (int)Math.Ceiling(14 * scale) + 2;
        var zoom = new int[side * side];
        var buffer = System.Runtime.InteropServices.GCHandle.Alloc(zoom, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            typeof(PinZoomProxy).GetMethod("DrawPinMark", Shared).Invoke(null,
                new object[] { buffer.AddrOfPinnedObject(), side, pad, width, height, scale });
        }
        finally { buffer.Free(); }

        var screen = new int[zoom.Length];
        target.CopyPixels(new Int32Rect(0, 0, side, side), screen, side * 4, 0);
        const int red = unchecked((int)0xFFFF5031);
        for (int y = 0; y < side; y++)
        for (int x = 0; x < side; x++)
        {
            int i = y * side + x;
            bool expected = x >= pad && y >= pad && x < pad + arm + stroke && y < pad + arm + stroke &&
                (x < pad + stroke || y < pad + stroke);
            Require(zoom[i] == (expected ? red : 0), "zoom corner or margin mismatch");
            // The alpha=1 resize handle over the corner can reduce red by one level.
            if ((screen[i] == red || screen[i] == unchecked((int)0xFFFE5031)) != expected)
                throw new InvalidOperationException(string.Format("corner at {0},{1} ({2}%, image {3}x{4}) expected {5} got {6:X8}",
                    x, y, scale * 100, width, height, expected, screen[i]));
        }
    }

    static void PinsAndFeedback(RenderTargetBitmap target)
    {
        foreach (var text in new[] { "一个短句", "清晨六点，山谷里还有薄雾。\n沿着湖岸向西，能看见第一束光。", "名称\t数量\t价格\r\n积分\t\t92.40",
            "名称\t数量\t价格\r\n" + new string('画', 130) + "\t\t92.40", new String('测', 2500) })
        {
            var note = new TextPinWindow(text);
            var frame = (FrameworkElement)note.Content;
            var size = new Size(note.Width, note.Height);
            Render(frame, size, target);
            AssertSquare(frame);
            var body = Bounds(note.TextScroller, frame);
            Require(new Rect(size).Contains(body), "note exceeds the window");
            Invoke(note, "FadeHoverActions", 1.0);
            note.HoverActions.BeginAnimation(UIElement.OpacityProperty, null);
            Render(frame, size, target);
            Require(Bounds(note.HoverActions, frame).Bottom <= body.Top && body == Bounds(note.TextScroller, frame),
                "note buttons overlap or shift text");
            if (text.StartsWith("清晨")) Snapshot("note", target, size);
            if (text.Length > 1000) Snapshot("note-overflow", target, size);
            if (text.Contains("\t") && text.Length > 100)
            {
                Require(note.TextScroller.ScrollableWidth > 0 && note.TextScroller.ScrollableHeight == 0 &&
                    size.Height < 180, "one wide table row generated extra note height");
                Snapshot("note-table", target, size);
            }
            note.BtnEditNote.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Render(frame, size, target);
            Require(note.NoteEditorBox.Text == text && note.HoverActions.Visibility == Visibility.Collapsed, "note edit state");
            if (text.StartsWith("清晨")) Snapshot("note-edit", target, size);
            note.CommitInlineEdit();
            Render(frame, size, target);
            Require(!note.HoverActions.IsHitTestVisible && body == Bounds(note.TextScroller, frame), "invisible note actions");
            note.SetClickThrough(true);
            Render(frame, size, target);
            Require(note.ClickThroughRim.Visibility == Visibility.Visible && body == Bounds(note.TextScroller, frame),
                "click-through moved note text");
            if (text.StartsWith("清晨")) Snapshot("note-pass", target, size);
            note.CloseWithoutArchive();
        }

        // Check every supported column count and the plain-text fallback. Varying a
        // label in the middle must not shift the toolbar or the baseline of the last cell.
        for (int columns = 2; columns <= 25; columns++)
        {
            var headings = new string[columns];
            var values = new string[columns];
            for (int i = 0; i < columns; i++) { headings[i] = "列" + i; values[i] = "12"; }
            values[0] = "文档截图与标注";
            values[columns - 1] = "92.40";
            string data = string.Join("\t", headings) + "\r\n" + string.Join("\t", values);
            if (columns == 3)
                data = "项目\t数量\t合计\r\n会员月卡\t12\t1,280.00\r\n积分\t\t92.40\r\n截图与标注工具\t1\t18.00";
            var note = new TextPinWindow(data);
            var frame = (FrameworkElement)note.Content;
            var size = new Size(note.Width, note.Height);
            Render(frame, size, target);
            var body = Bounds(note.TextScroller, frame);
            Require(note.NoteColumns.Items.Count == (columns > 24 ? 0 : columns) &&
                Bounds(note.HoverActions, frame).Bottom <= body.Top, "pin table columns or actions");
            if (columns <= 24)
            {
                var first = (FrameworkElement)note.NoteColumns.ItemContainerGenerator.ContainerFromIndex(0);
                var last = (FrameworkElement)note.NoteColumns.ItemContainerGenerator.ContainerFromIndex(columns - 1);
                var left = Bounds(first, frame);
                var right = Bounds(last, frame);
                Require(left.Right <= right.Left + .01 && Math.Abs(left.Top - right.Top) < .1 &&
                    Math.Abs(left.Height - right.Height) < 1, "table column overlap at " + columns);
            }
            else Require(note.NoteTextBlock.Text == data, "fallback dropped cells");
            if (columns == 3)
            {
                Snapshot("note-data", target, size);
                Require((string)note.NoteColumns.Items[1] == "数量\r\n12\r\n\r\n1", "empty middle cell collapsed");
                note.BeginInlineEdit();
                Render(frame, size, target);
                Require(note.NoteEditorBox.Text == data, "display alignment changed the underlying text");
            }
            note.CloseWithoutArchive();
        }

        foreach (var size in new[] { new Size(1, 40), new Size(6, 42), new Size(41, 13),
            new Size(80, 56), new Size(380, 260), new Size(226, 402) })
        {
            var bmp = new Bitmap((int)size.Width, (int)size.Height);
            bool transparent = size.Width == 41;
            if (!transparent)
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.Clear(GdiColor.SteelBlue);
            var image = new ImagePinWindow(bmp, null, new NativeRect(0, 0, bmp.Width, bmp.Height));
            double dpi = target.DpiX / 96;
            VisualTreeHelper.SetRootDpi(image.PinSurface, new DpiScale(dpi, dpi));
            double pad = Math.Round(10 * dpi) / dpi;
            image.PinSurface.Margin = new Thickness(pad);
            // At 100% zoom each image pixel is one device pixel, even at fractional desktop DPI.
            var bounds = new Size(size.Width / dpi + pad * 2, size.Height / dpi + pad * 2);
            Render(image.PinSurface, bounds, target);
            var body = Bounds(image.ContentHost, image.PinSurface);
            Require(Math.Abs(body.Width * dpi - size.Width) < 0.01 && Math.Abs(body.Height * dpi - size.Height) < 0.01,
                "image pin size changed at " + dpi + " from " + size + "px to " + body.Size + " DIPs");
            CheckPinMark(image, target);
            using (var exported = (Bitmap)Invoke(image, "RenderCurrentMergedBitmap"))
            {
                Require(exported.Size == bmp.Size, "corner changed exported image size");
                for (int y = 0; y < Math.Min(30, exported.Height); y++)
                for (int x = 0; x < Math.Min(30, exported.Width); x++)
                    Require(exported.GetPixel(x, y).ToArgb() == (transparent ? 0 : GdiColor.SteelBlue.ToArgb()),
                        "corner leaked into copied, saved or OCR pixels");
            }
            image.MicroHudText.Text = "100%";
            image.MicroHud.Opacity = 1;
            Render(image.PinSurface, bounds, target);
            Require(body == Bounds(image.ContentHost, image.PinSurface), "zoom feedback shifted image");
            image.SetClickThrough(true);
            Render(image.PinSurface, bounds, target);
            Require(body == Bounds(image.ContentHost, image.PinSurface), "click-through shifted image");
            CheckPinMark(image, target);
            image.SetClickThrough(false);
            image.Rotate90Clockwise();
            Render(image.PinSurface, new Size(bounds.Height, bounds.Width), target);
            Require(image.ImageStage.Width == size.Height && image.ImageStage.Height == size.Width, "rotation dimensions");
            CheckPinMark(image, target);
            Invoke(image, "SetPinOpacity", 0.5);
            Require(image.PinMark.Opacity == 0.5, "pin mark ignored opacity");
            image.CloseWithoutArchive();
        }

        var osd = (Greenshot.Shell.CinemaOsdWindow)Activator.CreateInstance(typeof(Greenshot.Shell.CinemaOsdWindow), true);
        var panel = (FrameworkElement)osd.Content;
        foreach (var text in new[] { "已复制", "当前网络无法连接更新服务，请稍后重试。", new string('文', 60) })
        foreach (bool error in new[] { false, true })
        {
            Invoke(osd, "ApplyContent", text, error);
            panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Render(panel, panel.DesiredSize, target);
            if (text.Length < 30) Snapshot("osd-" + error + "-" + text.Length, target, panel.DesiredSize);
            AssertSquare(panel);
            Require(!Bounds(osd.StatusIcon, panel).IntersectsWith(Bounds(osd.PrimaryText, panel)), "status icon overlaps text");
            Require(osd.PrimaryText.ActualWidth <= 381, "feedback not wrapped");
        }
        osd.Close();
        Require(PinManager.ActiveCount == 0, "test pin not released");
    }

    static void AssertSquare(DependencyObject node)
    {
        var border = node as Border;
        if (border != null)
            Require(border.CornerRadius == new CornerRadius(), "rounded panel " + border.Name);
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            AssertSquare(VisualTreeHelper.GetChild(node, i));
    }

    static void CheckSettingsCorners(FrameworkElement frame, RenderTargetBitmap target)
    {
        var pixel = new byte[4];
        // Snapped outer edges at a half physical pixel round outward. The adjacent pixel
        // may combine partial coverage of the one-DIP border and the panel fill.
        int lastX = (int)Math.Floor(frame.ActualWidth * target.DpiX / 96 + 0.5) - 1;
        int lastY = (int)Math.Floor(frame.ActualHeight * target.DpiY / 96 + 0.5) - 1;
        foreach (int x in new[] { 0, lastX })
        foreach (int y in new[] { 0, lastY })
        {
            target.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
            Require(pixel[3] == 255, "transparent corner at " + x + "," + y);
        }
        AssertSquare(frame);
    }

    static void SettingsVariants(LumeShotSettingsWindow w, RenderTargetBitmap target)
    {
        var frame = (FrameworkElement)w.Content;
        Require(w.FindName("FrostSlider") == null && !w.AllowsTransparency, "settings must be opaque");
        foreach (var size in new[] { new Size(462, 288), new Size(476, 300), new Size(476, 312),
            new Size(476, 313), new Size(w.Width, w.Height) })
        {
            Rect close = Rect.Empty, emblem = Rect.Empty;
            foreach (string page in new[] { "general", "hotkeys", "about" })
            {
                w.SelectTab(page);
                Render(frame, size, target);
                Snapshot(page + "-" + size.Height, target, size);
                if (close.IsEmpty)
                {
                    close = Painted(w.CloseButton, frame);
                    emblem = Painted(w.Emblem, frame);
                }
                Require(close == Painted(w.CloseButton, frame) && emblem == Painted(w.Emblem, frame), "corner controls shifted");
                Require(new Rect(size).Contains(Painted(w.ContentHost, frame)) &&
                    Painted(w.TitleButton, frame).Contains(emblem), page + " clipped at " + size);
                CheckSettingsCorners(frame, target);
                var anchor = Painted(w.ContentHost, frame);
                var active = page == "hotkeys" ? (FrameworkElement)w.HotkeyPinBtn :
                    page == "general" ? (FrameworkElement)w.FormatJpgRadio : w.CheckUpdateBtn;
                double right = Painted(active, frame).Right;
                w.TitleButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                w.PageMenu.BeginAnimation(UIElement.OpacityProperty, null);
                Render(frame, size, target);
                Require(w.PageMenu.Visibility == Visibility.Visible && new Rect(size).Contains(Painted(w.TabBtnAbout, frame)) &&
                    Painted(w.PageMenu, frame).Right <= Painted(w.ContentHost, frame).Left + .1 &&
                    Math.Abs(right - Painted(active, frame).Right) < 1.5, "orbit covered or moved controls " + page + " " + size + " menu=" + Painted(w.PageMenu, frame) + " last=" + Painted(w.TabBtnAbout, frame) + " content=" + Painted(w.ContentHost, frame) + " right=" + right + "/" + Painted(active, frame).Right);
                Snapshot("orbit-" + page + "-" + size.Height, target, size);
                Invoke(w, "HideMenu", false);
                Render(frame, size, target);
                if (page != "hotkeys") continue;
                Require(w.FindName("TogglePinsKey") == null && w.FindName("RestorePinKey") == null &&
                    w.FindName("PassThroughKey") == null, "fixed shortcuts in editable list");
                double previous = anchor.Top;
                foreach (var key in new[] { w.HotkeyRegionBtn, w.HotkeyFullscreenBtn, w.HotkeyQuickSaveFullscreenBtn, w.HotkeyPinBtn })
                {
                    var rect = Painted(key, frame);
                    Require(rect.Top >= previous - .1 && rect.Bottom < Painted(w.ResetKeysBtn, frame).Top &&
                        rect.Right <= size.Width && rect.Height > 34, "key row clipped at " + size);
                    previous = rect.Bottom;
                }
                w.HotkeyRegionBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Render(frame, size, target);
                Require(anchor == Painted(w.ContentHost, frame) && close == Painted(w.CloseButton, frame), "recording changed layout");
                Snapshot("record-" + size.Height, target, size);
                Invoke(w, "StopHotkeyRecording");
            }
        }
    }

    static void SettingsAndOcr(RenderTargetBitmap target)
    {
        var w = new LumeShotSettingsWindow();
        var frame = (FrameworkElement)w.Content;
        var size = new Size(w.Width, w.Height);
        SettingsVariants(w, target);
        Require(LumeShotSettingsWindow.OrbitSector(new Point(143, 38)) == 0 &&
            LumeShotSettingsWindow.OrbitSector(new Point(103, 103)) == 1 &&
            LumeShotSettingsWindow.OrbitSector(new Point(38, 145)) == 2 &&
            LumeShotSettingsWindow.OrbitSector(new Point(24, 19)) == -1, "invalid wheel sector");
        Invoke(w, "OpenMenu", false);
        Invoke(w, "FollowOrbit", new Point(101, 100));
        for (int i = 0; i < 16; i++) Pump();
        Require(w.PageHotkeys.Visibility == Visibility.Visible, "hover must preview before press");
        Invoke(w, "FollowOrbit", new Point(21, 19));
        Require(w.PageAbout.Visibility == Visibility.Visible, "center must restore original");
        Invoke(w, "FollowOrbit", new Point(100, 102));
        Pump();
        Require(w.PageHotkeys.Visibility == Visibility.Visible, "preview did not follow direction reversal");
        Invoke(w, "FollowOrbit", new Point(159, 50));
        Invoke(w, "FollowOrbit", new Point(276, 53));
        for (int i = 0; i < 5; i++) Pump();
        Require(w.PageMenu.Visibility == Visibility.Collapsed && w.PageHotkeys.Visibility == Visibility.Visible,
            "exiting across another sector changed the right-hand action");
        w.SelectTab("about");
        Render(frame, size, target);
        var anchor = Bounds(w.OpenConfigFolderBtn, frame);
        var action = Bounds(w.CheckUpdateBtn, frame);
        foreach (var state in new[]
        {
            new[] { "版本更新", "正在检查最新版本…", "取消检查" },
            new[] { "发现新版 v1.3.1", "5.2 MB  ·  下载后可稍后重启", "下载更新" },
            new[] { "正在下载 v1.3.1", "1%  ·  共 5.2 MB", "取消下载" },
            new[] { "正在下载 v1.3.1", "64%  ·  共 5.2 MB", "取消下载" },
            new[] { "正在下载 v1.3.1", "正在校验更新包…", "取消下载" },
            new[] { "v1.3.1 已就绪", "校验通过，重启后保留个人设置", "重启更新" },
            new[] { "v1.3.1 已就绪", "请先结束截图，保存并关闭贴图", "重启更新" },
            new[] { "更新包校验失败", "未安装，请重新检查版本", "重新检查" },
            new[] { "下载未完成", "请检查磁盘空间和目录权限", "重新下载" },
            new[] { "检查未完成", "发布信息不一致，请稍后重试", "重试" },
            new[] { "版本更新", "已是最新版本 v1.3.0", "检查更新" },
            new[] { "正在更新", "即将重新启动 LumeShot…", "重启中…" }
        })
        {
            int percent = state[0].Contains("正在下载") ? (state[1].StartsWith("1%") ? 1 : state[1].StartsWith("64%") ? 64 : 100) : -1;
            Invoke(w, "ShowUpdate", state[0], state[1], state[2], percent);
            Render(frame, size, target);
            Require(Bounds(w.CheckUpdateBtn, frame) == action && Bounds(w.OpenConfigFolderBtn, frame) == anchor,
                "update state moved adjacent controls");
            Require(Bounds(w.UpdateStatusText, frame).Top >= action.Bottom &&
                Bounds(w.UpdateStatusText, frame).Bottom < anchor.Top, "status overlap");
            Require((w.UpdateProgress.Visibility == Visibility.Visible) == (percent >= 0), "progress visibility");
            if (percent >= 0)
            {
                Snapshot("update-" + percent, target, size);
                var bar = (FrameworkElement)w.UpdateProgress.Template.FindName("PART_Indicator", w.UpdateProgress);
                Require(Math.Abs(bar.ActualWidth - w.UpdateProgress.ActualWidth * percent / 100.0) < 1.1, "progress width");
            }
        }
        var ocr = new OcrActionToolbar();
        var unread = new Size(500, 46);
        var expanded = new Size(500, 222);
        var model = new OcrSelectionModel();
        var tableModel = new OcrSelectionModel();
        tableModel.SetLines(new[] { Cell("名称", 1, 1, 28), Cell("数量", 90, 1, 28), Cell("金额", 184, 1, 28),
            Cell("积分", 1, 23, 28), Cell("92.40", 184, 23, 40) });
        ocr.UpdateFromModel(tableModel);
        ocr.OpenEditor(tableModel.BuildAllText());
        Render(ocr, expanded, target);
        Require(ocr.EditorTextBox.TextWrapping == TextWrapping.NoWrap && ocr.EditorTextBox.AcceptsTab &&
            ocr.GetActiveEditorTextOrNull().Contains("\t\t") && (ocr.EditorTextBox.Background as SolidColorBrush).Color.R < 50 &&
            (ocr.EditorTextBox.Foreground as SolidColorBrush).Color.R > 230, "OCR table visibility or spacing");
        Snapshot("ocr-table", target, expanded);
        var copy = Bounds(ocr.BtnCopy, ocr.MainBarContainer);
        string wide = new string('账', 38) + "\t12\t1,280.00";
        string wideTable = string.Join("\r\n", new[] { wide, wide, wide, wide, wide, wide });
        ocr.SyncEditorTextIfOpen(wideTable);
        Render(ocr, expanded, target);
        Require(ocr.EditorTextBox.ExtentWidth > ocr.EditorTextBox.ViewportWidth &&
            ocr.EditorTextBox.ExtentHeight > ocr.EditorTextBox.ViewportHeight &&
            copy == Bounds(ocr.BtnCopy, ocr.MainBarContainer), "wide table is clipped or shifted the toolbar");
        Snapshot("ocr-scroll", target, expanded);
        Pump(); // complete the initial focus before simulating a user scroll
        ocr.EditorTextBox.ScrollToVerticalOffset(80);
        Render(ocr, expanded, target);
        ocr.EditorTextBox.ScrollToHorizontalOffset(220);
        Pump();
        Render(ocr, expanded, target);
        Require(ocr.EditorTextBox.HorizontalOffset > 0 && ocr.EditorTextBox.VerticalOffset > 0 &&
            ocr.GetActiveEditorTextOrNull() == wideTable, "scroll test at " + ocr.EditorTextBox.HorizontalOffset + ", " +
                ocr.EditorTextBox.VerticalOffset + ", matching text " + (ocr.GetActiveEditorTextOrNull() == wideTable));
        Snapshot("ocr-scrolled", target, expanded);
        ocr.ResetEditor();
        var line = new DetectedOcrLine(new NativeRect(5, 3, 69, 12), "清晨六点，山谷里还有薄雾。", null);
        var more = new DetectedOcrLine(new NativeRect(5, 50, 67, 12), "沿着湖岸向西，能看见第一束光。", null);
        ocr.SetRecognizingState();
        Render(ocr, unread, target);
        Require(!ocr.BtnCopy.IsEnabled && !ocr.BtnPinText.IsEnabled, "OCR actions enabled too early");
        ocr.UpdateFromModel(model);
        Render(ocr, unread, target);
        model.SetLines(new[] { line, more });
        foreach (var select in new[] { 0, 1, 2 })
        {
            if (select == 1) model.ToggleLine(line);
            if (select == 2) model.ToggleSelectAll();
            ocr.UpdateFromModel(model);
            Render(ocr, unread, target);
            var initial = Bounds(ocr.BtnCopy, ocr.MainBarContainer);
            ocr.OpenEditor(model.BuildSelectedText(true));
            foreach (bool down in new[] { true, false })
            {
                ocr.ExpandEditorDownward = down;
                Render(ocr, expanded, target);
                Snapshot("ocr-" + select + "-" + down, target, expanded);
                Require(Bounds(ocr.BtnCopy, ocr.MainBarContainer) == initial, "OCR copy moved");
            }
            ocr.EditorTextBox.Text = "corrected";
            ocr.SyncEditorTextIfOpen("new selection");
            Render(ocr, expanded, target);
            Require(ocr.GetActiveEditorTextOrNull() == "corrected" && ocr.UseSelection.Visibility == Visibility.Visible,
                "late results overwrote corrections");
            ocr.UseSelection.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(ocr.GetActiveEditorTextOrNull() == "new selection", "cannot replace draft");
            ocr.ResetEditor();
        }
    }
}
