// Optional release illustrations. Render the compiled controls with a local Windows wallpaper,
// without opening a capture session, sampling the desktop or sending any input to Windows.
using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Dapplo.Windows.Common.Structs;
using Greenshot.Annotation;
using Greenshot.Capturing.Views;
using Greenshot.Settings.Views;
using Greenshot.Pin;

internal static partial class PorcelainSmoke
{
    static RenderTargetBitmap Frame(Size size, double scale)
    {
        return new RenderTargetBitmap((int)(size.Width * scale), (int)(size.Height * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
    }

    static void PinGallery(string path)
    {
        const int width = 480;
        using (var wallpaper = new System.Drawing.Bitmap(path))
        {
            int height = (int)Math.Round((double)width * wallpaper.Height / wallpaper.Width);
            var bitmap = new System.Drawing.Bitmap(wallpaper, width, height);
            var pin = new ImagePinWindow(bitmap, null, new NativeRect(0, 0, width, height));
            try
            {
                var area = new Size(width + 20, height + 20);
                var image = Frame(area, 1);
                Invoke(pin, "UpdateRimVisual");
                Render(pin.PinSurface, area, image);
                var size = new Size(width + 80, height + 114);
                var target = Frame(size, 1);
                var bar = new PinActionBar();
                var position = bar.Place(new Rect(40, 32, width, height), size);
                var tools = Frame(position.Size, 1);
                Render(bar, position.Size, tools);
                var scene = new DrawingVisual();
                using (var dc = scene.RenderOpen())
                {
                    dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(235, 234, 230)), null, new Rect(size));
                    dc.DrawImage(image, new Rect(new Point(30, 22), area));
                    dc.DrawImage(tools, position);
                }
                target.Render(scene);
                Snapshot("app-pin", target, size);
            }
            finally { pin.CloseWithoutArchive(); }
        }
    }

    static void CaptureGallery()
    {
        var settings = new LumeShotSettingsWindow();
        var content = (FrameworkElement)settings.Content;
        var cardSize = new Size(settings.Width, settings.Height);
        var card = Frame(cardSize, 2);
        settings.AutostartSwitch.IsChecked = true;
        settings.SaveFolderText.Text = "图片 / LumeShot";
        Render(content, cardSize, card);
        Snapshot("app-general", card, cardSize);
        settings.SelectTab("about");
        Invoke(settings, "ShowUpdate", "正在下载 v1.3.5", "64%　共 5.2 MB", "取消下载", 64);
        Render(content, cardSize, card);
        Snapshot("app-update", card, cardSize);
        settings.SelectTab("hotkeys");
        Invoke(settings, "OpenMenu", false);
        for (int i = 0; i < 5; ++i) Pump();
        Render(content, cardSize, card);
        Snapshot("app-settings", card, cardSize);
        Invoke(settings, "HideMenu", false);
        Render(content, cardSize, card);
        card.Freeze();

        const int width = 1100, height = 560;
        var size = new Size(width, height);
        var target = Frame(size, 1);
        var w = new CaptureWindow(new NativeRect(0, 0, width, height));
        var frame = (FrameworkElement)w.Content;
        RenderOptions.SetEdgeMode(frame, RenderOptions.GetEdgeMode(w));
        var bg = new DrawingVisual();
        var source = Frame(size, 1);
        double x = (width - cardSize.Width) / 2;
        using (var dc = bg.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(235, 234, 230)), null, new Rect(size));
            dc.DrawImage(card, new Rect(new Point(x, 72), cardSize));
        }
        source.Render(bg);
        source.Freeze();
        w.ScreenImage.Source = source;
        Set(w, "_screenImage", source);
        Set(w, "_isEditingSelection", true);
        foreach (var n in new[] { "DimmingPath", "EditChromeLayer", "EditSizePill", "AnnotationHost", "ToolbarHost" })
            ((FrameworkElement)w.FindName(n)).Visibility = Visibility.Visible;
        Set(w, "_editSelectionRect", new NativeRect((int)x, 72, (int)cardSize.Width, (int)cardSize.Height));
        Set(w, "_dpiScale", 1.0);
        Invoke(w, "ApplyLumeShotDpiScale");
        Invoke(w, "UpdateEditSelectionVisuals", true);
        w.ToolbarHost.ChooseTool(AnnotationToolKind.Arrow, true);
        Render(frame, size, target);
        Snapshot("app-self", target, size);

        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            @"Web\Wallpaper\ThemeC\img30.jpg");
        if (!File.Exists(path)) return;
        PinGallery(path);
        using (var dc = bg.RenderOpen())
        {
            var wallpaper = new BitmapImage(new Uri(path));
            dc.DrawRectangle(new ImageBrush(wallpaper) { Stretch = Stretch.UniformToFill }, null, new Rect(size));
        }
        source = Frame(size, 1);
        source.Render(bg);
        source.Freeze();
        var preview = new CaptureWindow(new NativeRect(0, 0, width, height));
        preview.ScreenImage.Source = source;
        Set(preview, "_screenImage", source);
        Set(preview, "_isRemoteSession", false);
        Set(preview, "_cursorPos", new NativePoint(369, 247));
        Invoke(preview, "ApplyDpiScale", new DpiScale(1, 1));
        Invoke(preview, "UpdateCrosshair", true);
        Invoke(preview, "UpdateColorHint", new NativeRect(0, 0, width, height));
        preview.ColorHint.BeginAnimation(UIElement.OpacityProperty, null);
        Set(preview, "_zoomerShown", true);
        preview.ZoomerScale.ScaleX = preview.ZoomerScale.ScaleY = 1;
        preview.ZoomerPosition.X = 397;
        preview.ZoomerPosition.Y = 275;
        preview.ZoomBrush.ImageSource = source;
        preview.ZoomBrush.Viewbox = new Rect(362, 240, 15, 15);
        Invoke(preview, "ResizeZoomer", 120);
        Invoke(preview, "GetZoomerWithColorPickerSize", 120);
        Render((FrameworkElement)preview.Content, size, target);
        Snapshot("app-guides", target, size);

        w.ScreenImage.Source = source;
        Set(w, "_screenImage", source);
        Set(w, "_editSelectionRect", new NativeRect(223, 78, 654, 328));
        Invoke(w, "UpdateEditSelectionVisuals", true);
        w.AnnotationHost.LoadItems(new[] {
            new AnnotationItem { Kind = AnnotationToolKind.Arrow, Start = new Point(526, 74), End = new Point(368, 167) }
        });
        var history = (AnnotationHistory)typeof(AnnotationCanvas).GetField("_history", Private).GetValue(w.AnnotationHost);
        history.PushSnapshot(new AnnotationItem[0]);
        w.ToolbarHost.ChooseTool(AnnotationToolKind.Arrow, true);
        Render(frame, size, target);
        Snapshot("app-capture", target, size);

        w.AnnotationHost.LoadItems(new[] {
            new AnnotationItem { Kind = AnnotationToolKind.StepNumber, StepNumber = 1, Start = new Point(99, 177) },
            new AnnotationItem { Kind = AnnotationToolKind.Text, Start = new Point(123, 161), Text = "山脊", StrokeColor = Colors.Black },
            new AnnotationItem { Kind = AnnotationToolKind.StepNumber, StepNumber = 2, Start = new Point(450, 282) },
            new AnnotationItem { Kind = AnnotationToolKind.Text, Start = new Point(474, 266), Text = "湖岸", StrokeColor = Colors.Black }
        });
        w.ToolbarHost.ChooseTool(AnnotationToolKind.StepNumber);
        Render(frame, size, target);
        Snapshot("app-tags", target, size);
    }
}
