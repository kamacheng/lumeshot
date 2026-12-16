// Time the built-in F12 action, including the export, atomic file move and notification.
// The only replacements are the screen (a fixed picture) and the notification sink.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Dapplo.Ini;
using Dapplo.Windows.Common.Structs;
using Dapplo.Windows.Desktop;
using Greenshot.Base.Capturing;
using Greenshot.Base.Core;
using Greenshot.Base.Core.Enums;
using Greenshot.Base.Core.FileFormat;
using Greenshot.Base.Interfaces;
using Greenshot.Base.Interfaces.Drawing;
using Greenshot.Base.Interfaces.Plugin;
using Greenshot.Base.Recipes;
using Greenshot.Base.Recipes.Pipeline;
using Greenshot.Base.Threading;
using Greenshot.Capturing;
using Greenshot.Destinations;
using Greenshot.Editor;
using Greenshot.Editor.Configuration;
using Greenshot.Editor.Drawing;
using Greenshot.Editor.Drawing.Fields;
using Greenshot.Recipes;
using Greenshot.Recipes.Pipeline;

internal sealed class QuickSaveSmoke : IScreenCaptureBackend, IUserInteraction, IDestinationDispatcher
{
    private readonly Stopwatch _elapsed = new Stopwatch();
    private readonly string _output = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, Guid.NewGuid().ToString("N"));
    private Bitmap _frame;
    private DestinationDispatcher _dispatcher;
    private double _savedMs;
    private double _noticeMs;
    private string _notifiedFile;
    private CaptureRecipe _recipe;
    private CaptureFlowRunner _runner;
    private bool _burst;
    private int _frameNumber;
    private int _notifications;

    public string Name { get { return "Fixed frame"; } }
    public bool IsAvailable { get { return true; } }
    public bool CapturesWindowContentOnly { get { return false; } }

    public Task<Bitmap> CaptureRectangleAsync(NativeRect bounds, CancellationToken token)
    {
        lock (_frame)
        {
            var copy = (Bitmap)_frame.Clone();
            if (_burst) copy.SetPixel(0, 0, Color.FromArgb(0, ++_frameNumber, 0));
            return Task.FromResult(copy);
        }
    }

    public Task<Bitmap> CaptureWindowAsync(IInteropWindow window, CancellationToken token) { throw new NotSupportedException(); }
    public bool IsInteractive { get { return false; } }
    public Task<string> PickSaveFileAsync(SaveFileRequest request, CancellationToken token) { throw new NotSupportedException(); }
    public Task<string> PickOpenFileAsync(CancellationToken token) { throw new NotSupportedException(); }
    public Task<SurfaceOutputSettings> PromptOutputSettingsAsync(SurfaceOutputSettings settings, CancellationToken token) { throw new NotSupportedException(); }
    public Task<IDestination> PickDestinationAsync(IReadOnlyList<IDestination> choices, ICaptureDetails info, CancellationToken token) { throw new NotSupportedException(); }
    public Task<T> ShowDialogAsync<T>(IDialogViewModel<T> view, CancellationToken token) { throw new NotSupportedException(); }
    public Task<T> RunWithProgressAsync<T>(string title, Func<IProgress<ProgressInfo>, CancellationToken, Task<T>> work, CancellationToken token) { throw new NotSupportedException(); }
    public Task<bool?> ConfirmAsync(string title, string message, bool error, CancellationToken token) { throw new NotSupportedException(); }

    public async Task DispatchAsync(CaptureFlowContext context, IEnumerable<IDestination> destinations, CancellationToken token)
    {
        if (_burst)
        {
            // Fast export may skip rendering only for a bare screen, never a redaction.
            var surface = context.Payload.EnsureSurface();
            var mask = new RectangleContainer(surface) { Left = 10, Top = 10, Width = 30, Height = 20 };
            mask.SetFieldValue(FieldType.FILL_COLOR, Color.Black);
            mask.SetFieldValue(FieldType.SHADOW, false);
            surface.AddElement(mask, false, false);
        }
        await _dispatcher.DispatchAsync(context, destinations, token).ConfigureAwait(false);
        if (!_burst) _savedMs = _elapsed.Elapsed.TotalMilliseconds;
    }

    public Task NotifyAsync(Notification notification)
    {
        if (_burst)
        {
            Interlocked.Increment(ref _notifications);
            return Task.CompletedTask;
        }

        _noticeMs = _elapsed.Elapsed.TotalMilliseconds;
        var path = Directory.GetFiles(_output).SingleOrDefault(f => notification.Message.Contains(Path.GetFileName(f)));
        if (path != null)
        {
            using (var file = File.OpenRead(path))
                if (file.Length > 0) _notifiedFile = path;
        }
        return Task.CompletedTask;
    }

    private void Setup()
    {
        IniConfigHelper.EnsureInitialized();
        IniConfigHelper.EnsureSection<IEditorConfiguration>(() => new EditorConfigurationImpl());
        var config = IniConfigRegistry.GetSection<ICoreConfiguration>();
        config.OutputDirectory = Directory.CreateDirectory(_output).FullName;
        config.OutputFileNameTemplate = "frame";
        config.CaptureMousepointer = false;
        var services = SimpleServiceProvider.Current;
        var registry = new FileFormatRegistry();
        services.AddService<IFileFormatRegistry>(registry);
        CoreFileFormats.RegisterCoreFileFormats(registry);
        EditorInitialize.Initialize();
        services.AddService<IDestination>(new FileDestination());
        services.AddService<IUserInteraction>(this);
        ScreenCapture.Backends = new IScreenCaptureBackend[] { this };
        _dispatcher = new DestinationDispatcher();
        _runner = new CaptureFlowRunner(new CapturePipeline(dispatcher: this), InlineUiDispatcher.Instance);
        _recipe = RecipeManager.Instance.GetBuiltInRecipe(RecipeManager.RecipeIdQuickSaveFullScreen);
        if (config.PrewarmCapture) CapturePrewarm.PrewarmAsync(TimeSpan.Zero).GetAwaiter().GetResult();
        Console.WriteLine("LumeShot {0}", FileVersionInfo.GetVersionInfo(typeof(CapturePipeline).Assembly.Location).ProductVersion);
    }

    private void CheckPixels(Bitmap decoded)
    {
        var rect = new Rectangle(Point.Empty, _frame.Size);
        var a = _frame.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var b = decoded.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var expected = new int[rect.Width];
            var actual = new int[rect.Width];
            for (int y = 0; y < rect.Height; y++)
            {
                Marshal.Copy(a.Scan0 + y * a.Stride, expected, 0, rect.Width);
                Marshal.Copy(b.Scan0 + y * b.Stride, actual, 0, rect.Width);
                for (int x = 0; x < rect.Width; x++)
                    if (expected[x] != actual[x]) throw new Exception("Pixel mismatch at " + x + ", " + y);
            }
        }
        finally
        {
            decoded.UnlockBits(b);
            _frame.UnlockBits(a);
        }
    }

    private double Save(out long bytes, bool checkPixels = false, bool jpeg = false, string author = null)
    {
        _notifiedFile = null;
        _savedMs = _noticeMs = 0;
        _elapsed.Restart();
        var result = _runner.Start(_recipe, FlowTriggerContext.Empty()).Completion.GetAwaiter().GetResult();
        _elapsed.Stop();
        if (!result.IsSuccess) throw new Exception(result.Reason, result.Error);
        var file = new FileInfo(result.Context.GetExportLog().ToList().Single().Result.FilePath);
        if (_savedMs <= 0 || _noticeMs < _savedMs || file.DirectoryName != _output || !file.Exists || file.FullName != _notifiedFile)
            throw new Exception("Expected a completed file in the test directory at notification time.");
        bytes = file.Length;
        using (var decoded = new Bitmap(file.FullName))
        {
            if (decoded.Size != _frame.Size || decoded.RawFormat.Guid != (jpeg ? ImageFormat.Jpeg : ImageFormat.Png).Guid)
                throw new Exception("Wrong quick-save dimensions or format.");
            if (checkPixels) CheckPixels(decoded);
        }
        if (author != null && !System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(file.FullName)).Contains(author))
            throw new Exception("PNG metadata was lost during quick save.");
        file.Delete();
        return _savedMs;
    }

    private void CheckBurst()
    {
        // All requests share one filename template. Each must commit a distinct, complete frame.
        const int count = 8;
        _burst = true;
        var saves = Enumerable.Range(0, count).Select(i => _runner.Start(_recipe, FlowTriggerContext.Empty()).Completion);
        var results = Task.WhenAll(saves).GetAwaiter().GetResult();
        _burst = false;
        var markers = new HashSet<int>();
        foreach (var result in results)
        {
            if (!result.IsSuccess) throw new Exception(result.Reason, result.Error);
            var file = new FileInfo(result.Context.GetExportLog().ToList().Single().Result.FilePath);
            if (file.DirectoryName != _output || !file.Exists) throw new Exception("Missing burst output.");
            using (var decoded = new Bitmap(file.FullName))
            {
                markers.Add(decoded.GetPixel(0, 0).G);
                if (decoded.GetPixel(25, 20).ToArgb() != Color.Black.ToArgb() ||
                    decoded.GetPixel(60, 20).ToArgb() != Color.White.ToArgb())
                    throw new Exception("Quick save failed to preserve the redaction or its surroundings.");
            }
            file.Delete();
        }
        if (_notifications != count || markers.Count != count || Directory.GetFiles(_output).Length != 0)
            throw new Exception("Duplicate or incomplete burst output.");
    }

    private void CheckOptions()
    {
        var config = IniConfigRegistry.GetSection<ICoreConfiguration>();
        if (config.OutputFilePngCompressionLevel != 9 || new SurfaceOutputSettings().PngCompressionLevel != 9)
            throw new Exception("Quick save changed the default PNG settings.");
        using (_frame = new Bitmap(75, 41))
        {
            using (var g = Graphics.FromImage(_frame)) g.Clear(Color.White);
            _frame.SetPixel(74, 40, Color.Crimson);
            var existing = Path.Combine(_output, "frame.png");
            File.WriteAllText(existing, "original");
            long bytes;
            Save(out bytes, checkPixels: true);
            if (File.ReadAllText(existing) != "original") throw new Exception("Quick save overwrote an existing file.");
            File.Delete(existing);

            // More than 256 colors and a translucent pixel exercise the truecolor path.
            for (int i = 0; i < 300; i++) _frame.SetPixel(i % 75, i / 75, Color.FromArgb(255, i % 256, i / 256, 65));
            _frame.SetPixel(74, 40, Color.FromArgb(130, 32, 77, 96));
            Save(out bytes, checkPixels: true);
            CheckBurst();
            config.ExportMetadata = new List<ExportMetadataField> { ExportMetadataField.Author };
            config.ExportMetadataAuthor = "QuickSaveTest";
            Save(out bytes, checkPixels: true, author: config.ExportMetadataAuthor);
            config.OutputFileFormat = WellKnownFileFormats.Jpg;
            Save(out bytes, jpeg: true);
        }
        Console.WriteLine("OK: pixels and alpha, readable before notification, name collision, 8 overlapping saves, redaction, metadata, normal PNG settings and JPEG.");
    }

    private static double Median(double[] values)
    {
        Array.Sort(values);
        return (values[(values.Length - 1) / 2] + values[values.Length / 2]) / 2;
    }

    private void Run(Bitmap source, int width, int samples, int budget)
    {
        var config = IniConfigRegistry.GetSection<ICoreConfiguration>();
        config.ScreenCaptureMode = width == 6400 ? ScreenCaptureMode.FullScreen : ScreenCaptureMode.Auto;
        using (_frame = new Bitmap(width, width == 2560 ? 1440 : 2160, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(_frame))
            {
                g.Clear(Color.Black);
                g.DrawImage(source, 0, 0, Math.Min(3840, width), _frame.Height);
                if (width == 6400) g.DrawImage(source, 3840, 0, 2560, 1440);
            }
            long bytes;
            double first = Save(out bytes, checkPixels: true);
            var times = new double[samples];
            var notices = new double[samples];
            for (int i = 0; i < samples; i++)
            {
                times[i] = Save(out bytes);
                notices[i] = _noticeMs;
            }
            double median = Median(times);
            Console.WriteLine("{0}x{1}  first={2:F1} ms  median={3:F1} ms  max={4:F1} ms  notify median={5:F1} ms  {6} bytes",
                width, _frame.Height, first, median, times.Last(), Median(notices), bytes);
            if (median > budget) throw new Exception("F12 exceeded the " + budget + " ms warm budget.");
        }
    }

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            var test = new QuickSaveSmoke();
            test.Setup();
            using (var source = new Bitmap(args[0]))
                foreach (var width in args[1].Split(',')) test.Run(source, Int32.Parse(width), Int32.Parse(args[2]), Int32.Parse(args[3]));
            test.CheckOptions();
            Directory.Delete(test._output, false);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            // An older build may leave the export thread running after a failed assertion.
            Environment.Exit(1);
            return 1;
        }
    }
}
