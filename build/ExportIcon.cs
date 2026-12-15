// Rasterize the application's actual WPF templates at their native sizes. No external graphics tools.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class ExportIcon
{
    private static readonly int[] Sizes = { 16, 20, 24, 32, 48, 64, 128, 256 };

    [STAThread]
    public static int Main(string[] args)
    {
        try { Generate(args); return 0; }
        catch (Exception ex)
        {
            for (var err = ex; err != null; err = err.InnerException)
                Console.Error.WriteLine(err.GetType().Name + " " + err.Message);
            return 1;
        }
    }

    private static void Generate(string[] args)
    {
        var root = Path.GetFullPath(args[0]);
        ResourceDictionary resources;
        using (var xaml = File.OpenRead(Path.Combine(root, @"assets\VermilionIcon.xaml")))
            resources = (ResourceDictionary)XamlReader.Load(xaml);
        var frames = new List<byte[]>();
        foreach (int n in Sizes)
        {
            var glyph = new Control { Template = (ControlTemplate)resources["VermilionIcon" + n] };
            glyph.Measure(new Size(n, n));
            glyph.Arrange(new Rect(0, 0, n, n));
            glyph.UpdateLayout();
            if (glyph.DesiredSize != new Size(n, n)) throw new InvalidDataException("Incorrect icon bounds at " + n);
            var target = new RenderTargetBitmap(n, n, 96, 96, PixelFormats.Pbgra32);
            target.Render(glyph);
            if (n == 256)
            {
                using (var stream = new MemoryStream())
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(target));
                    encoder.Save(stream);
                    frames.Add(stream.ToArray());
                }
            }
            else frames.Add(Dib(target, n));
        }
        var icon = Pack(frames);
        using (var input = new MemoryStream(icon))
        {
            var decoded = new IconBitmapDecoder(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var dimensions = decoded.Frames.Select(f => f.PixelWidth).OrderBy(n => n).ToArray();
            if (!Sizes.SequenceEqual(dimensions) || decoded.Frames.Any(f => f.PixelWidth != f.PixelHeight))
                throw new InvalidDataException("Invalid ICO " + String.Join(",", dimensions));
        }
        File.WriteAllBytes(Path.Combine(root, @"assets\icon.png"), frames.Last());
        foreach (var file in new[] { @"assets\icon.ico", @"src\Greenshot\icons\applicationIcon\icon.ico",
                                     @"src\Greenshot.Base\Resources\GreenshotResources\Greenshot.Icon.ico" })
            File.WriteAllBytes(Path.Combine(root, file), icon);
        Console.WriteLine("Vermilion viewfinder  " + String.Join(", ", Sizes) + " px");
    }

    private static byte[] Dib(BitmapSource source, int n)
    {
        // Windows icons use a bottom-up BGRA bitmap and a DWORD-aligned, 1-bit transparency mask.
        int stride = n * 4;
        var pixels = new byte[stride * n];
        var straight = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        straight.CopyPixels(pixels, stride, 0);
        int row = (n + 31) / 32 * 4;
        var mask = new byte[row * n];
        using (var writer = new BinaryWriter(new MemoryStream()))
        {
            writer.Write(40);
            writer.Write(n);
            writer.Write(2 * n);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(0);
            writer.Write(pixels.Length);
            writer.Write(new byte[16]);
            for (int y = n - 1; y >= 0; y--)
            {
                writer.Write(pixels, y * stride, stride);
                for (int x = 0; x < n; x++)
                    if (pixels[y * stride + x * 4 + 3] == 0) mask[(n - 1 - y) * row + x / 8] |= (byte)(128 >> (x % 8));
            }
            writer.Write(mask);
            return ((MemoryStream)writer.BaseStream).ToArray();
        }
    }

    private static byte[] Pack(List<byte[]> frames)
    {
        using (var w = new BinaryWriter(new MemoryStream()))
        {
            w.Write((ushort)0);
            w.Write((ushort)1);
            w.Write((ushort)frames.Count);
            int offset = 6 + frames.Count * 16;
            for (int i = 0; i < frames.Count; ++i)
            {
                int size = Sizes[i] == 256 ? 0 : Sizes[i];
                w.Write((byte)size);
                w.Write((byte)size);
                w.Write((ushort)0);
                w.Write((ushort)1);
                w.Write((ushort)32);
                w.Write(frames[i].Length);
                w.Write(offset);
                offset += frames[i].Length;
            }
            foreach (byte[] frame in frames) w.Write(frame);
            return ((MemoryStream)w.BaseStream).ToArray();
        }
    }
}
