// Exercise the production window with a substitute worker. Never call Program.Main,
// SetupEngine.Install or SetupEngine.Uninstall, even with a real package.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LumeShot.Packaging;
using LumeShotSetup;

// A copy of this assembly acts as an older installed LumeShot.exe in the upgrade fixture.
[assembly: AssemblyFileVersion("1.3.2.0")]

internal static class SetupSmoke
{
    private static readonly string Work = AppDomain.CurrentDomain.BaseDirectory;
    private static readonly string Temp = Path.Combine(Work, Guid.NewGuid().ToString("N"));
    private static readonly Dictionary<string, Rect> Anchors = new Dictionary<string, Rect>();
    private static readonly Size[] Sizes = { new Size(528, 336), new Size(476, 324), new Size(476, 288), new Size(380, 238) };
    private static readonly double[] Scales = { 1, 1.25, 1.5, 2 };
    private static string _gallery, _language;
    private static int _frames, _states;
    private const string Example = @"D:\Example\LumeShot";

    private static void Check(bool ok, string error)
    {
        if (!ok) throw new InvalidOperationException(error);
    }

    private static T Part<T>(Window w, string name) where T : class
    {
        return (T)((Grid)w.Content).FindName(name);
    }

    private static void Click(Window w, string name)
    {
        Part<Button>(w, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void CheckText(Grid view, string id, string name)
    {
        var item = (FrameworkElement)view.FindName(name);
        Check(item != null, "missing " + name);
        for (FrameworkElement p = item; p != null; p = p.Parent as FrameworkElement)
            if (p.Visibility != Visibility.Visible) return;
        var label = item as TextBlock;
        var control = item as ContentControl;
        var text = label != null ? label.Text : control.Content as string;
        if (String.IsNullOrEmpty(text)) return;
        var probe = new TextBlock
        {
            Text = text, FontFamily = label != null ? label.FontFamily : control.FontFamily,
            FontWeight = label != null ? label.FontWeight : control.FontWeight,
            FontSize = label != null ? label.FontSize : control.FontSize,
            TextWrapping = name == "Error" || name == "ProblemDetail" ? TextWrapping.Wrap : TextWrapping.NoWrap
        };
        double available = item.ActualWidth;
        if (control is CheckBox) available -= 24;
        if (name == "Primary") available -= 22;
        if (name == "Secondary") available -= 16;
        probe.Measure(new Size(probe.TextWrapping == TextWrapping.Wrap ? available : Double.PositiveInfinity, Double.PositiveInfinity));
        var pos = item.TranslatePoint(new Point(), view);
        Check(probe.DesiredSize.Width <= available + 1.5 && probe.DesiredSize.Height <= item.ActualHeight + 1.5 &&
            pos.X >= -1 && pos.Y >= -1 && pos.X + item.ActualWidth <= view.ActualWidth + 1 &&
            pos.Y + item.ActualHeight <= view.ActualHeight + 1 && (name != "Error" || item.ActualHeight <= 37),
            id + " " + name + " clipped: " + text + " " + probe.DesiredSize + " / " + available + "x" + item.ActualHeight);
    }

    private static void Render(SetupWindow w, string state)
    {
        _states++;
        var view = (Grid)w.Content;
        foreach (Size size in Sizes)
        foreach (double dpi in Scales)
        {
            string layout = size + "@" + dpi;
            string id = _language + state + " " + layout;
            w.Fit(size.Width, size.Height);
            VisualTreeHelper.SetRootDpi(view, new DpiScale(dpi, dpi));
            view.Measure(size);
            view.Arrange(new Rect(size));
            view.UpdateLayout();
            var factor = Part<ScaleTransform>(w, "ClientScale").ScaleX;
            Check(view.ActualHeight * factor <= size.Height + 1.5 && view.ActualWidth * factor <= size.Width + 1.5, id + " overflow");
            foreach (var name in new[] { "Header", "CloseButton", "Mark", "Body", "Heading", "Footer", "Progress", "Options", "Problem", "Summary" })
            {
                var item = Part<FrameworkElement>(w, name);
                if (item.Visibility != Visibility.Visible || (name == "Primary" && Part<Grid>(w, "Footer").Visibility != Visibility.Visible)) continue;
                var bounds = new Rect(item.TranslatePoint(new Point(), view), item.RenderSize);
                Rect prior;
                if (Anchors.TryGetValue(layout + name, out prior))
                    Check(prior == bounds, id + " moved " + name + " from " + prior + " to " + bounds);
                else Anchors[layout + name] = bounds;
                Check(bounds.Width > 0 && bounds.Height > 0 && bounds.Bottom <= view.ActualHeight + 1 &&
                    bounds.Right <= view.ActualWidth + 1, id + " bounds " + name);
            }
            foreach (var name in new[] { "Brand", "Heading", "HeadA", "HeadB", "HeadC", "LineA", "LineB", "LineC", "DetailB",
                "Desktop", "Autostart", "RemovePrefs", "Primary", "Secondary", "Error", "Percentage", "Status", "Version",
                "Location", "PathButton", "OpenFolder", "ProblemTitle", "ProblemDetail", "ProgressHint", "RemoveLabel", "RemoveItems", "SavedLabel", "SavedValue" })
                CheckText(view, id, name);
            if (Part<Grid>(w, "Footer").Visibility == Visibility.Visible)
            {
                var primary = Part<Button>(w, "Primary");
                double right = primary.TranslatePoint(new Point(primary.ActualWidth, 0), view).X;
                Check(Math.Abs(right - (view.ActualWidth - 44)) < 1.5, id + " primary lost its right anchor");
                Check(Part<StackPanel>(w, "Buttons").ActualWidth <= 234, id + " actions overlapped warning");
            }
            var target = new RenderTargetBitmap((int)Math.Ceiling(size.Width * dpi), (int)Math.Ceiling(size.Height * dpi),
                96 * dpi, 96 * dpi, PixelFormats.Pbgra32);
            target.Render(view);
            _frames++;
            if (_gallery != null && dpi == 2)
            {
                string suffix = size == Sizes[0] ? "" : "-" + (int)size.Width + "x" + (int)size.Height;
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(target));
                using (var file = File.Create(Path.Combine(_gallery, _language + state + suffix + ".png"))) png.Save(file);
            }
        }
    }

    private static void Layouts(bool zh)
    {
        _language = zh ? "" : "en-";
        var old = Path.Combine(Temp, "Old");
        foreach (bool upgrade in new[] { false, true })
        {
            var setup = new SetupWindow(false, upgrade ? old : Example, zh, null);
            string key = upgrade ? "upgrade" : "install";
            Check(setup.Updating == upgrade, "version detection");
            for (int i = 3; i >= 0; i--)
            {
                setup.SetOptions((i & 1) != 0, (i & 2) != 0);
                Render(setup, i == 3 ? key : key + "-" + i);
            }
            Click(setup, "PathButton");
            Render(setup, key + "-edit");
            setup.Close();
            setup = new SetupWindow(false, upgrade ? old : Example, zh, null);
            setup.SetOptions(true, false);
            setup.ShowFailure(new AppRunningException());
            Render(setup, key + "-exit");
            Click(setup, "Secondary");
            Check(Part<Grid>(setup, "Options").Visibility == Visibility.Visible && Part<CheckBox>(setup, "Autostart").IsChecked == false,
                "return lost the selected options");
            setup.ShowFailure(new UnauthorizedAccessException());
            Render(setup, key + "-permission");
            setup.ShowFailure(new IOException("full", 112));
            Render(setup, key + "-full");
            setup.ShowFailure(new InvalidDataException());
            Render(setup, key + "-error");
            Check(Part<CheckBox>(setup, "Autostart").IsChecked == false, "retry reset options");
            setup.ShowWorking();
            Render(setup, key + "-start");
            foreach (int p in new[] { 5, 64, 91, 96, 100 })
            {
                setup.SetProgress(p, p == 96 ? (zh ? "正在注册应用" : "Registering the app") :
                    p == 91 ? (zh ? "正在创建卸载程序" : "Creating uninstaller") : (zh ? "正在解压程序文件" : "Extracting files"));
                Render(setup, key + "-" + p);
                Check(Part<ProgressBar>(setup, "Track").Value == p, "progress not reflected");
            }
            setup.ShowFinished();
            Render(setup, key + "-done");
            setup.Close();
        }

        foreach (bool purge in new[] { false, true })
        {
            var remove = new SetupWindow(true, Example, zh, null);
            string key = purge ? "purge" : "uninstall";
            Check(!Part<Button>(remove, "Primary").IsDefault && Part<CheckBox>(remove, "RemovePrefs").IsChecked == false,
                "uninstall must be explicit, keep preferences by default");
            Part<CheckBox>(remove, "RemovePrefs").IsChecked = purge;
            Render(remove, key);
            var resources = ((Grid)remove.Content).Resources;
            Check(Part<TextBlock>(remove, "DetailB").Foreground == resources[purge ? "Danger" : "MutedInk"], "warning color");
            remove.ShowFailure(new IOException("locked", 32));
            Render(remove, key + "-locked");
            remove.ShowFailure(new InvalidOperationException());
            Render(remove, key + "-repair");
            remove.ShowFailure(new AppRunningException());
            Render(remove, key + "-exit");
            Click(remove, "Secondary");
            Check(Part<CheckBox>(remove, "RemovePrefs").IsChecked == purge && !Part<Button>(remove, "Primary").IsDefault,
                "return lost the purge choice");
            Render(remove, key + "-back");
            remove.ShowWorking();
            Render(remove, key + "-busy");
            Check(Part<TextBlock>(remove, "DetailB").Foreground == resources["MutedInk"], "stale warning color");
            remove.ShowFinished();
            Render(remove, key + "-done");
            remove.Close();
        }

        var blank = new SetupWindow(false, "", zh, null);
        Render(blank, "empty");
        blank.ShowDamagedPackage();
        Render(blank, "damaged");
        blank.Close();
        var relative = new SetupWindow(false, @"..\Example", zh, null);
        Render(relative, "invalid");
        relative.Close();
        string longPath = Path.Combine(Temp, "Programs", "长路径文件夹", "LumeShot");
        var folder = new SetupWindow(false, longPath, zh, null);
        var path = Part<Button>(folder, "PathButton");
        Check((string)path.ToolTip == longPath && ((string)path.Content).Contains("…"), "long folder");
        Render(folder, "long");
        Click(folder, "PathButton");
        Check(Part<TextBox>(folder, "PathEditor").Text == longPath, "editor lost full path");
        Render(folder, "long-edit");
        folder.Close();
    }


    private static void Until(Func<bool> done)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(5) };
        var frame = new DispatcherFrame();
        var watch = Stopwatch.StartNew();
        timer.Tick += delegate { if (done() || watch.ElapsedMilliseconds > 5000) frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        Check(done(), "timed out waiting for setup worker");
    }

    private static void Worker(bool uninstall)
    {
        int uiThread = Thread.CurrentThread.ManagedThreadId, starts = 0;
        bool closed = false;
        var release = new ManualResetEventSlim();
        var w = new SetupWindow(uninstall, Example, true, (job, report) =>
        {
            Check(Thread.CurrentThread.ManagedThreadId != uiThread, "blocking UI thread");
            Check(job.Directory == Example && job.Chinese && job.Uninstall == uninstall && job.RemovePreferences == uninstall &&
                job.Desktop && !job.Autostart, "lost request options");
            int attempt = Interlocked.Increment(ref starts);
            if (attempt == 1) throw new AppRunningException();
            report(0.64, "正在解压程序文件");
            report(0.12, "stale event");
            Check(release.Wait(5000), "release timeout");
            report(1, "完成");
        });
        w.Closed += delegate { closed = true; };
        w.SetOptions(true, false);
        Part<CheckBox>(w, "RemovePrefs").IsChecked = uninstall;
        Click(w, "Primary");
        Until(() => Part<Grid>(w, "Footer").Visibility == Visibility.Visible);
        Check(Part<TextBlock>(w, "Heading").Text == "请先退出", "retry path");
        Click(w, "Primary");
        Click(w, "Primary");
        Until(() => starts == 2 && (uninstall || Part<ProgressBar>(w, "Track").Value == 64));
        Check(!Part<Button>(w, "CloseButton").IsEnabled, "window can be closed during operation");
        w.Close();
        Check(!closed, "closed during operation");
        release.Set();
        Until(() => Part<Grid>(w, "Footer").Visibility == Visibility.Visible);
        Check(starts == 2 && Part<TextBlock>(w, "Heading").Text == (uninstall ? "卸载完成" : "安装完成"), "worker completion");
        Click(w, uninstall ? "Primary" : "Secondary");
        Check(closed, "unable to close completed operation");
        release.Dispose();
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr handle, int attribute, out uint value, int size);

    private static void KeyPress(Window w, Key key)
    {
        w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, HwndSource.FromHwnd(new WindowInteropHelper(w).Handle),
            Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
    }

    private static void NativeFrame(bool uninstall)
    {
        var w = new SetupWindow(uninstall, Example, true, null);
        w.ShowInTaskbar = false;
        var handle = new WindowInteropHelper(w).EnsureHandle();
        uint corners;
        Check(DwmGetWindowAttribute(handle, 33, out corners, sizeof(uint)) == 0 && corners == 1, "system window corners");
        KeyPress(w, Key.F2);
        var editor = Part<TextBox>(w, "PathEditor");
        Check((editor.Visibility == Visibility.Visible) != uninstall, "edit access");
        if (!uninstall)
        {
            editor.Text = "";
            KeyPress(w, Key.Escape);
            KeyPress(w, Key.F2);
            Check(editor.Text == Example, "Escape must discard edits");
            editor.Text = Path.Combine(Temp, "Old");
            KeyPress(w, Key.Enter);
            Check(w.Updating && editor.Visibility == Visibility.Collapsed, "Enter must commit edit only");
        }
        KeyPress(w, Key.Escape);
        Check(!w.IsVisible && new WindowInteropHelper(w).Handle == IntPtr.Zero, "Escape must close window");
    }


    private static void WithLockedFile(string root, Action operation)
    {
        bool blocked = false;
        using (File.Open(Path.Combine(root, @"app\Greenshot.Editor.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try { operation(); }
            catch (IOException) { blocked = true; }
            catch (UnauthorizedAccessException) { blocked = true; }
        }
        Check(blocked, "file lock ignored");
        PackageFiles.ValidateRoot(root, false);
        Check(PackageFiles.ReadManifest(root).All(f => File.Exists(Path.Combine(root, f))), "incomplete rollback");
        Check(!Directory.EnumerateDirectories(root, PackageFiles.StagePrefix + "*").Any(), "stale rollback folder");
    }

    private static void Package(string setup)
    {
        string root = Path.Combine(Temp, "测试 LumeShot");
        string roaming = Path.Combine(Temp, "Roaming");
        string backup = Path.Combine(roaming, "lumeshot.ini");
        string local = Path.Combine(Temp, "Local");
        string log = Path.Combine(local, "LumeShot.log");
        string other = Path.Combine(local, "unrelated.txt");
        string capture = Path.Combine(root, "saved.png");
        string prefs = Path.Combine(root, PackageFiles.Preferences);
        string stub = Path.Combine(root, "Uninstall.exe");
        long offset, length;
        Check(SetupEngine.TryFindPayload(setup, out offset, out length), "missing setup payload");
        Action install = () =>
        {
            long total;
            double last = 0;
            int calls = 0;
            SetupEngine.InstallFiles(setup, root, backup, (percent, status) =>
            {
                Check(percent >= last && percent <= 1 && !String.IsNullOrEmpty(status), "invalid progress");
                last = percent;
                calls++;
            }, true, out total);
            Check(calls > 3 && last >= 0.91 && total > 0, "missing progress");
            Check(SetupEngine.InstalledVersion(root) == SetupEngine.GetAppVersion(), "wrong version");
        };
        install();
        Check(File.ReadAllBytes(stub).SequenceEqual(File.ReadAllBytes(setup).Take(checked((int)offset))), "uninstall stub mismatch");
        Check(!SetupEngine.TryFindPayload(stub, out offset, out length), "uninstaller contains a payload");
        string shortcut = Path.Combine(Temp, "test.lnk");
        Native.CreateShortcut(shortcut, Path.Combine(root, PackageFiles.Launcher), root, null, "Test");
        Check(Native.ShortcutTargets(shortcut, root) && !Native.ShortcutTargets(shortcut, Temp), "shortcut ownership");
        File.Delete(shortcut);
        Directory.CreateDirectory(local);
        File.WriteAllText(prefs, "my preferences");
        File.WriteAllText(capture, "my capture");
        File.WriteAllText(log, "log");
        File.WriteAllText(other, "unrelated");
        WithLockedFile(root, install);
        install();
        Check(File.ReadAllText(prefs) == "my preferences" && File.ReadAllText(capture) == "my capture", "upgrade lost data");
        WithLockedFile(root, () => SetupEngine.RemoveFiles(root, true, roaming, local));
        Check(File.ReadAllText(prefs) == "my preferences" && File.Exists(log), "early purge");
        SetupEngine.RemoveFiles(root, false, roaming, local);
        Check(File.ReadAllText(backup) == "my preferences" && File.Exists(log) && !File.Exists(prefs), "keep data");
        Check(File.Exists(capture) && File.Exists(stub) && !File.Exists(Path.Combine(root, PackageFiles.Core)), "owned files only");
        // Match the final TrimEmpty in Uninstall, leaving the simulated locked stub in place.
        PackageFiles.TrimEmpty(root);
        File.Delete(capture);
        install();
        Check(File.ReadAllText(prefs) == "my preferences", "settings not restored");
        File.WriteAllText(capture, "my capture");
        SetupEngine.RemoveFiles(root, true, roaming, local);
        Check(!File.Exists(backup) && !File.Exists(log) && !File.Exists(prefs), "purge incomplete");
        Check(File.ReadAllText(capture) == "my capture" && File.ReadAllText(other) == "unrelated", "purge affected other data");
        PackageFiles.CleanFiles(root, new[] { "Uninstall.exe", "saved.png" });
        PackageFiles.TrimEmpty(root);
        PackageFiles.CleanFiles(local, new[] { "unrelated.txt" });
        PackageFiles.TrimEmpty(roaming, false);
        Check(!Directory.Exists(root) && !Directory.Exists(local) && !Directory.Exists(roaming), "unexpected leftovers");
    }

    [STAThread]
    public static int Main(string[] args)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        string older = Path.Combine(Temp, "Old", PackageFiles.Core);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(older));
            File.Copy(Assembly.GetExecutingAssembly().Location, older);
            if (args.Contains("--gallery")) _gallery = Directory.CreateDirectory(Path.Combine(Work, "Frames")).FullName;
            Layouts(true);
            Layouts(false);
            Console.WriteLine("PASS  {0} states, {1} WPF frames, 100/125/150/200% DPI", _states, _frames);
            Worker(false);
            Worker(true);
            Console.WriteLine("PASS  background work, duplicate click, close guard, retry and completion");
            if (args.Contains("--native"))
            {
                NativeFrame(false);
                NativeFrame(true);
                Console.WriteLine("PASS  hidden native windows, square DWM corners, F2, Escape and Enter");
            }
            foreach (string path in args.Where(s => !s.StartsWith("--", StringComparison.Ordinal)))
            {
                Package(path);
                Console.WriteLine("PASS  package, stub, upgrade, locked-file rollback, restore, purge and capture retention");
            }
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return 1;
        }
        finally
        {
            File.Delete(older);
            PackageFiles.TrimEmpty(Path.Combine(Temp, "Old"));
            PackageFiles.TrimEmpty(Temp, false);
        }
    }
}
