/*
 * Greenshot - a free and open source screenshot tool
 * Copyright (C) 2007-2026  Thomas Braun, Jens Klingen, Robin Krom
 *
 * For more information see: https://getgreenshot.org/
 * The Greenshot project is hosted on GitHub https://github.com/greenshot/greenshot
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <https://www.gnu.org/licenses/>.
 */

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using Dapplo.Ini;
using Dapplo.Windows.Common.Structs;
using Dapplo.Windows.Imaging;
using Greenshot.Base.Core.FileFormat;
using Greenshot.Base.Interfaces.Plugin;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Memory;
using SixLabors.ImageSharp.Metadata;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Quantization;
using Image = SixLabors.ImageSharp.Image;
using Rectangle = SixLabors.ImageSharp.Rectangle;

namespace Greenshot.Base.Core;

/// <summary>
/// Writes lossless PNGs, keeping exact palettes and dropping alpha only when all pixels are opaque.
/// Regular exports optimize for file size. Quick saves skip trial encodes and favor the native Windows encoder.
/// </summary>
public static class PngOptimizer
{
    private const int MaxPaletteColors = 256;
    private const byte WicPngFilterPaeth = 5; // WICPngFilterPaeth in wincodec.h

    // Bands of rows compressed to choose the filter
    private const int ProbeBands = 8;
    private const int ProbeBandRows = 16;

    /// <summary>
    /// Write the bitmap as an optimized PNG to the stream
    /// </summary>
    /// <param name="bitmap">Bitmap to write</param>
    /// <param name="destination">Stream to write to</param>
    /// <param name="outputSettings">The compression level, and DisableReduceColors to never write a palette</param>
    /// <param name="metadata">The details to write into the file, null for only the program name</param>
    public static void Save(Bitmap bitmap, Stream destination, SurfaceOutputSettings outputSettings, ExportImageMetadata metadata = null)
    {
        var options = new Options(outputSettings, metadata);
        // 32bpp ARGB and 24bpp RGB without row padding are read in place, everything else is converted to a copy first
        ImageSharpHelper.UsePixels(bitmap, image => Save(image, bitmap, destination, options, metadata));
    }

    private readonly struct Options
    {
        public Options(SurfaceOutputSettings settings, ExportImageMetadata metadata)
        {
            PreferSpeed = settings.PreferFastPng;
            // Windows' PNG encoder cannot write all the EXIF and XMP fields we support.
            UseWic = PreferSpeed && metadata is not { HasDetails: true };
            Software = metadata?.Software ?? "Greenshot " + EnvironmentInfo.GetGreenshotVersion(true);
            CompressionLevel = PreferSpeed ? PngCompressionLevel.Level1 : (PngCompressionLevel)Math.Max(1, Math.Min(9, settings.PngCompressionLevel));
            UsePalette = !settings.DisableReduceColors && (IniConfigRegistry.GetSection<ICoreConfiguration>()?.OutputFilePngPalette ?? true);
        }

        public PngCompressionLevel CompressionLevel { get; }
        public bool UsePalette { get; }
        public bool PreferSpeed { get; }
        public bool UseWic { get; }
        public string Software { get; }
    }

    private static void Save(Image image, Bitmap bitmap, Stream destination, Options options, ExportImageMetadata metadata)
    {
        image.Metadata.ResolutionUnits = PixelResolutionUnit.PixelsPerInch;
        image.Metadata.HorizontalResolution = bitmap.HorizontalResolution;
        image.Metadata.VerticalResolution = bitmap.VerticalResolution;
        image.Metadata.GetPngMetadata().TextData.Add(new PngTextData("Software", options.Software, string.Empty, string.Empty));
        // More than the program name goes into eXIf and XMP chunks: Windows shows the XMP, other programs the EXIF, nobody the other text chunks
        if (metadata is { HasDetails: true })
        {
            metadata.ApplyTo(image.Metadata);
        }
        switch (image)
        {
            case Image<Bgr24> bgr24:
                Save(bgr24, destination, options);
                break;
            case Image<Bgra32> bgra32:
                Save(bgra32, destination, options);
                break;
            default:
                throw new NotSupportedException($"Unexpected pixel type {image.PixelType}");
        }
    }

    // A photograph usually exceeds 256 colors in the first few rows. Stop looking up colors then
    // and leave the remainder to the much simpler opacity check.
    private static Dictionary<TPixel, byte> FindExactPalette<TPixel>(Image<TPixel> image) where TPixel : unmanaged, IPixel<TPixel>
    {
        var palette = new Dictionary<TPixel, byte>(MaxPaletteColors);
        image.ProcessPixelRows(accessor =>
        {
            TPixel previous = default;
            bool hasPrevious = false;
            for (int y = 0; y < accessor.Height; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (int x = 0; x < row.Length; x++)
                {
                    TPixel pixel = row[x];
                    // Screenshots have long runs of one color, only a new color needs the dictionary
                    if (hasPrevious && pixel.Equals(previous))
                    {
                        continue;
                    }
                    previous = pixel;
                    hasPrevious = true;
                    if (palette.ContainsKey(pixel))
                    {
                        continue;
                    }
                    if (palette.Count == MaxPaletteColors)
                    {
                        palette = null;
                        return;
                    }
                    palette.Add(pixel, (byte)palette.Count);
                }
            }
        });
        return palette;
    }

    private static bool HasTransparency(Image<Bgra32> image)
    {
        bool hasAlpha = false;
        image.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < accessor.Height; y++)
            {
                foreach (var pixel in accessor.GetRowSpan(y))
                {
                    if (pixel.A == byte.MaxValue) continue;
                    hasAlpha = true;
                    return;
                }
            }
        });
        return hasAlpha;
    }

    private static void Save<TPixel>(Image<TPixel> image, Stream destination, Options options) where TPixel : unmanaged, IPixel<TPixel>
    {
        if (options.UsePalette && FindExactPalette(image) is { } palette)
        {
            var paletteEncoder = new PngEncoder
            {
                CompressionLevel = options.CompressionLevel,
                ColorType = PngColorType.Palette,
                BitDepth = palette.Count switch
                {
                    <= 2 => PngBitDepth.Bit1,
                    <= 4 => PngBitDepth.Bit2,
                    <= 16 => PngBitDepth.Bit4,
                    _ => PngBitDepth.Bit8
                },
                // With a palette the adaptive filter gives the same size as no filter
                FilterMethod = PngFilterMethod.None,
                Quantizer = new ExactPaletteQuantizer<TPixel>(palette)
            };
            image.SaveAsPng(destination, paletteEncoder);
            return;
        }

        bool hasAlpha = image is Image<Bgra32> bgra && HasTransparency(bgra);
        if (options.UseWic && TrySaveWithWic(image, destination, hasAlpha, options.Software))
        {
            return;
        }

        var colorType = hasAlpha ? PngColorType.RgbWithAlpha : PngColorType.Rgb;
        image.SaveAsPng(destination, new PngEncoder
        {
            CompressionLevel = options.CompressionLevel,
            BitDepth = PngBitDepth.Bit8,
            ColorType = colorType,
            // Adjacent screen rows often match. Avoid 16 trial encodes on the quick-save path.
            FilterMethod = options.PreferSpeed ? PngFilterMethod.Up : ChooseFilter(image, colorType)
        });
    }

    // Quick save supplies an empty, rewindable buffer. Encode straight into it so a large PNG
    // never needs a second buffer just to support fallback. Other streams stay with ImageSharp.
    private static unsafe bool TrySaveWithWic<TPixel>(Image<TPixel> image, Stream destination, bool hasAlpha, string software)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (destination is not MemoryStream { Position: 0, Length: 0 } || !image.DangerousTryGetSinglePixelMemory(out var pixels))
        {
            return false;
        }

        var format = typeof(TPixel) == typeof(Bgr24) ? WicPixelFormats.Format24bppBgr
            : hasAlpha ? WicPixelFormats.Format32bppBgra : WicPixelFormats.Format32bppBgr;
        var options = new WicEncodeOptions
        {
            ContainerFormat = WicContainerFormats.Png,
            DpiX = image.Metadata.HorizontalResolution,
            DpiY = image.Metadata.VerticalResolution,
            Metadata = writer => writer.Set(WicMetadataPaths.Software(WicContainerFormats.Png), WicMetadataValue.AnsiString(software))
        };
        // A single predictor avoids the per-row filter search on detailed desktop images.
        options.EncoderOptions["FilterOption"] = WicPngFilterPaeth;
        try
        {
            using var handle = pixels.Pin();
            WicImage.Encode(destination, options, (IntPtr)handle.Pointer, image.Width, image.Height, checked(image.Width * sizeof(TPixel)), format);
            return true;
        }
        catch (COMException)
        {
            destination.SetLength(0);
            destination.Position = 0;
            return false;
        }
    }

    /// <summary>
    /// No filter wins on screenshots, as with optipng, the adaptive filter wins on photos.
    /// Bands spread over the image are compressed quickly with both, so the full image is compressed only once.
    /// One band from the middle isn't enough, it picked the wrong filter for a web page with a picture in the middle.
    /// </summary>
    private static PngFilterMethod ChooseFilter<TPixel>(Image<TPixel> image, PngColorType colorType) where TPixel : unmanaged, IPixel<TPixel>
    {
        int bandHeight = Math.Min(ProbeBandRows, image.Height);
        long unfilteredSize = 0, filteredSize = 0;
        for (int band = 1; band <= ProbeBands; band++)
        {
            int top = Math.Max(0, Math.Min(image.Height - bandHeight, image.Height * band / (ProbeBands + 1) - bandHeight / 2));
            using var bandImage = image.Clone(context => context.Crop(new Rectangle(0, top, image.Width, bandHeight)));
            unfilteredSize += ProbeSize(bandImage, colorType, PngFilterMethod.None);
            filteredSize += ProbeSize(bandImage, colorType, PngFilterMethod.Adaptive);
        }
        return filteredSize < unfilteredSize ? PngFilterMethod.Adaptive : PngFilterMethod.None;
    }

    private static long ProbeSize(Image image, PngColorType colorType, PngFilterMethod filterMethod)
    {
        using var probe = RecyclableMemoryStreamFactory.GetStream("PngOptimizer.Probe");
        image.SaveAsPng(probe, new PngEncoder { CompressionLevel = PngCompressionLevel.Level6, BitDepth = PngBitDepth.Bit8, ColorType = colorType, FilterMethod = filterMethod });
        return probe.Length;
    }

    /// <summary>
    /// The quantizers of ImageSharp 2.x map colors through a cache with 5 bits per channel, so nearly equal colors can swap.
    /// This maps every color to its own palette entry, it only works for images with all their colors in the palette.
    /// </summary>
    private sealed class ExactPaletteQuantizer<TColor> : IQuantizer where TColor : unmanaged, IPixel<TColor>
    {
        private readonly Dictionary<TColor, byte> _palette;

        public ExactPaletteQuantizer(Dictionary<TColor, byte> palette) => _palette = palette;

        public QuantizerOptions Options { get; } = new() { Dither = null, MaxColors = MaxPaletteColors };

        public IQuantizer<TPixel> CreatePixelSpecificQuantizer<TPixel>(Configuration configuration) where TPixel : unmanaged, IPixel<TPixel>
            => CreatePixelSpecificQuantizer<TPixel>(configuration, Options);

        // The encoder asks for the pixel type of the image, which is the type of the palette
        public IQuantizer<TPixel> CreatePixelSpecificQuantizer<TPixel>(Configuration configuration, QuantizerOptions options) where TPixel : unmanaged, IPixel<TPixel>
            => new PixelQuantizer<TPixel>(configuration, Options, (Dictionary<TPixel, byte>)(object)_palette);

        private readonly struct PixelQuantizer<TPixel> : IQuantizer<TPixel> where TPixel : unmanaged, IPixel<TPixel>
        {
            private readonly Dictionary<TPixel, byte> _indexes;
            private readonly TPixel[] _colors;

            public PixelQuantizer(Configuration configuration, QuantizerOptions options, Dictionary<TPixel, byte> indexes)
            {
                Configuration = configuration;
                Options = options;
                _indexes = indexes;
                _colors = new TPixel[indexes.Count];
                foreach (var entry in indexes)
                {
                    _colors[entry.Value] = entry.Key;
                }
            }

            public Configuration Configuration { get; }

            public QuantizerOptions Options { get; }

            public ReadOnlyMemory<TPixel> Palette => _colors;

            public void AddPaletteColors(Buffer2DRegion<TPixel> pixelRegion)
            {
                // The palette is complete from the start
            }

            public IndexedImageFrame<TPixel> QuantizeFrame(ImageFrame<TPixel> source, Rectangle bounds)
            {
                var quantizer = this;
                return QuantizerUtilities.QuantizeFrame(ref quantizer, source, bounds);
            }

            public byte GetQuantizedColor(TPixel color, out TPixel match)
            {
                byte index = _indexes[color];
                match = _colors[index];
                return index;
            }

            public void Dispose()
            {
                // Nothing to dispose
            }
        }
    }
}
