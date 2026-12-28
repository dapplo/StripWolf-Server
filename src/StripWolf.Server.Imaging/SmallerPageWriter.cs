using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Metadata;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using StripWolf.Server.Domain;

namespace StripWolf.Server.Imaging;

/// <summary>
/// Writes the pages of a smaller copy (<see cref="IImageProcessor.WriteSmaller"/>; the limits were measured on real books, see
/// docs/architecture.md, "Smaller copies")
/// </summary>
internal sealed class SmallerPageWriter(Configuration configuration, long maxImagePixels, PrintPictures printPictures, ReducedImages reducedImages)
{
    /// <summary>At normal and at twice the size a page looks like its original (measured on scans of quality 98)</summary>
    private const int JpegQuality = 90;

    /// <summary>A page written again at its own size must have at most this share of its bytes: another generation of loss for nothing otherwise</summary>
    private const double WorthwhileShare = 0.8;

    /// <summary>A pixel whose channels differ by more than this has a colour (less is the noise of a JPEG's colour planes) …</summary>
    private const int ColourDifference = 24;

    /// <summary>… and a page with more than this share of them is a colour page</summary>
    private const double ColourShare = 0.0002;

    /// <summary>
    /// Soft shading is looked for in tiles of this size: one shaded panel on a page of line art would show steps in 16 greys, although
    /// it is little of the whole page
    /// </summary>
    private const int TileSize = 256;

    /// <summary>The share of a tile that must be soft: without hard edges, neither black nor white (screentones stay below) …</summary>
    private const double SoftShare = 0.35;

    /// <summary>
    /// … and in how many greys: a flat tone has a few, also with the noise of a JPEG, a shade runs through many (measured on 7 manga: up
    /// to 11 on their black and white pages, 38 and more on covers)
    /// </summary>
    private const int ShadeGreys = 20;

    /// <summary>A grey counts with this share of the tile</summary>
    private const double GreyShare = 0.004;

    /// <summary>Neighbours in a soft shade differ by at most this; the dots of a screentone differ by far more</summary>
    private const int ShadeStep = 8;

    /// <summary>A 16-grey PNG above this many bytes per pixel is noisy: a JPEG may be smaller</summary>
    private const double NoisyPngBytesPerPixel = 0.28;

    /// <summary>
    /// Writes the page into <paramref name="destination"/> and says what it is; null, with nothing written, when it should stay
    /// as it is. Throws ImageSharp's exceptions for damaged images.
    /// </summary>
    public SmallerImage? Write(Stream source, Stream destination, SmallerPages pages)
    {
        var start = source.Position;
        var length = source.Length - start;
        var options = new DecoderOptions { Configuration = configuration, MaxFrames = 1 };
        var info = Image.Identify(options, source);
        source.Position = start;
        if (info.Metadata.DecodedImageFormat is not (JpegFormat or PngFormat))
        {
            return null;
        }
        var inks = IsInks(info.Metadata);
        var gray = IsGray(info.Metadata);
        var alpha = HasAlpha(info.Metadata);
        var turned = info.Metadata.ExifProfile?.TryGetValue(ExifTag.Orientation, out var orientation) == true ? orientation.Value : (ushort)1;
        var size = Reduced(info.Width, info.Height, turned, pages);
        var divisor = size is { } smaller ? DecodeDivisor(info.Size, smaller) : 1;
        // decoded whole a page of one channel may have more pixels than a colour page: the limit is about the memory it takes
        var fitsWhole = (long)info.Width * info.Height * (gray ? 1 : alpha ? 4 : 3) <= maxImagePixels * 3;
        if (!fitsWhole && !reducedImages.Fits(info.Width, info.Height, divisor))
        {
            return null;
        }

        using var written = new PooledBufferStream();
        string mediaType;
        if (gray)
        {
            using var image = Decode<L8>();
            if (image is null)
            {
                return null;
            }
            Resize(image, size);
            mediaType = WriteGray(image, written, turned);
        }
        else if (alpha)
        {
            // a palette may or may not have transparent colours: only a picture without any is read scaled down
            using var opaque = Decode<Rgb24>(whole: false) ?? Opaque();
            if (opaque is null)
            {
                return null;
            }
            Resize(opaque, size);
            mediaType = WriteColour(opaque, written, turned);
        }
        else
        {
            using var image = inks && info.Metadata.IccProfile is { } profile
                ? FromInks(source, length, profile.ToByteArray(), info.Size / divisor)
                : Decode<Rgb24>();
            if (image is null)
            {
                return null;
            }
            if (inks)
            {
                // it describes the inks
                image.Metadata.IccProfile = null;
                if (turned > 1)
                {
                    image.Metadata.ExifProfile = info.Metadata.ExifProfile?.DeepClone();
                }
            }
            Resize(image, size);
            mediaType = WriteColour(image, written, turned);
        }
        if (written.Length > length * (size is null ? WorthwhileShare : 1))
        {
            return null;
        }
        written.Position = 0;
        written.CopyTo(destination);
        return new SmallerImage(mediaType, inks);

        // scaled down while it is decoded when it can be, else whole when it fits; null: neither
        Image<TPixel>? Decode<TPixel>(bool whole = true)
            where TPixel : unmanaged, IPixel<TPixel>
        {
            if (reducedImages.Decode<TPixel>(source, info.Width, info.Height, divisor) is { } reduced)
            {
                if (reduced.Metadata.IccProfile is null && !gray)
                {
                    reduced.Metadata.IccProfile = info.Metadata.IccProfile?.DeepClone();
                }
                return reduced;
            }
            return whole && fitsWhole ? Image.Load<TPixel>(options, source) : null;
        }

        Image<Rgb24>? Opaque()
        {
            if (!fitsWhole)
            {
                return null;
            }
            using var image = Image.Load<Rgba32>(options, source);
            return IsOpaque(image) ? image.CloneAs<Rgb24>() : null;
        }
    }

    /// <summary>
    /// How far a page is scaled down while it is decoded: to at least twice its new size, so the last step is a good filter's; to at
    /// least its new size when it would not fit otherwise
    /// </summary>
    private int DecodeDivisor(Size page, Size smaller)
    {
        var divisor = ReducedImages.Divisor(page.Width, page.Height, smaller.Width * 2, smaller.Height * 2);
        return reducedImages.Fits(page.Width, page.Height, divisor) ? divisor : ReducedImages.Divisor(page.Width, page.Height, smaller.Width, smaller.Height);
    }

    private static bool IsInks(ImageMetadata metadata) =>
        metadata.DecodedImageFormat is JpegFormat && metadata.GetJpegMetadata().ColorType is JpegColorType.Cmyk or JpegColorType.Ycck;

    /// <summary>
    /// The screen colours of a page of printing inks by its colour profile; null when the profile or the JPEG is of an unusual kind. Without
    /// a profile there is nothing to go by but what browsers do, and ImageSharp decodes it like they do.
    /// </summary>
    private Image<Rgb24>? FromInks(Stream source, long length, byte[] profile, Size atLeast)
    {
        using var jpeg = new NativeBuffer((int)length);
        source.ReadExactly(jpeg.GetSpan()[..(int)length]);
        // JPEG files of inks, unlike some in a PDF, store no ink as 255
        using var picture = printPictures.Draw(jpeg.GetSpan()[..(int)length], profile, inverted: true, atLeast.Width, atLeast.Height);
        if (picture is null)
        {
            return null;
        }
        using var bgr = Image.WrapMemory<Bgr24>(configuration, picture.Pixels, picture.Width, picture.Height);
        return bgr.CloneAs<Rgb24>();
    }

    private static bool IsGray(ImageMetadata metadata)
    {
        if (metadata.DecodedImageFormat is JpegFormat)
        {
            return metadata.GetJpegMetadata().ColorType == JpegColorType.Luminance;
        }
        var png = metadata.GetPngMetadata();
        return png.TransparentColor is null && png.ColorType switch
        {
            PngColorType.Grayscale => true,
            PngColorType.Palette => png.ColorTable is { Length: > 0 } palette && IsGray(palette.Span),
            _ => false,
        };
    }

    private static bool IsGray(ReadOnlySpan<Color> palette)
    {
        foreach (var color in palette)
        {
            if (color.ToPixel<Rgba32>() is not { A: 255 } pixel || pixel.R != pixel.G || pixel.G != pixel.B)
            {
                return false;
            }
        }
        return true;
    }

    private static bool HasAlpha(ImageMetadata metadata) => metadata.DecodedImageFormat is PngFormat
        && metadata.GetPngMetadata() is var png && (png.TransparentColor is not null || png.ColorType is not (PngColorType.Grayscale or PngColorType.Rgb));

    private static bool IsOpaque(Image<Rgba32> image)
    {
        var opaque = true;
        image.ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height && opaque; y++)
            {
                foreach (var pixel in rows.GetRowSpan(y))
                {
                    if (pixel.A != 255)
                    {
                        opaque = false;
                        break;
                    }
                }
            }
        });
        return opaque;
    }

    /// <summary>The new size of the stored pixels, which the EXIF orientation may turn by a quarter for the reader</summary>
    private static Size? Reduced(int width, int height, ushort orientation, SmallerPages pages)
    {
        if (orientation is < 5 or > 8)
        {
            return SmallerPageSize.Of(width, height, pages) is var (w, h) ? new Size(w, h) : null;
        }
        return SmallerPageSize.Of(height, width, pages) is var (turnedWidth, turnedHeight) ? new Size(turnedHeight, turnedWidth) : null;
    }

    private static void Resize(Image image, Size? size)
    {
        if (size is { } smaller)
        {
            image.Mutate(context => context.Resize(smaller, KnownResamplers.Lanczos3, compand: false));
        }
    }

    private string WriteColour(Image<Rgb24> image, Stream destination, ushort orientation)
    {
        if (HasColour(image))
        {
            SaveJpeg(image, destination, JpegColorType.YCbCrRatio420);
            return "image/jpeg";
        }
        using var gray = image.CloneAs<L8>();
        // the profile describes three channels
        gray.Metadata.IccProfile = null;
        return WriteGray(gray, destination, orientation);
    }

    private static string WriteGray(Image<L8> image, Stream destination, ushort orientation)
    {
        // a turned page stays a JPEG, whose orientation every viewer follows
        if (orientation > 1 || IsShaded(image))
        {
            SaveJpeg(image, destination, JpegColorType.Luminance);
            return "image/jpeg";
        }
        using var png = new PooledBufferStream();
        SavePng(image, png);
        if (png.Length > (long)image.Width * image.Height * NoisyPngBytesPerPixel)
        {
            using var jpeg = new PooledBufferStream();
            SaveJpeg(image, jpeg, JpegColorType.Luminance);
            if (jpeg.Length < png.Length)
            {
                jpeg.Position = 0;
                jpeg.CopyTo(destination);
                return "image/jpeg";
            }
        }
        png.Position = 0;
        png.CopyTo(destination);
        return "image/png";
    }

    private static bool HasColour(Image<Rgb24> image)
    {
        var coloured = 0L;
        image.ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                foreach (var pixel in rows.GetRowSpan(y))
                {
                    if (Math.Max(pixel.R, Math.Max(pixel.G, pixel.B)) - Math.Min(pixel.R, Math.Min(pixel.G, pixel.B)) > ColourDifference)
                    {
                        coloured++;
                    }
                }
            }
        });
        return coloured > (long)image.Width * image.Height * ColourShare;
    }

    /// <summary>
    /// True when a part of the page is softly shaded: greys that change little by little from pixel to pixel, which would become steps.
    /// A flat grey is not (it stays flat in 16 greys), nor are the dots of a screentone (hard edges).
    /// </summary>
    private static bool IsShaded(Image<L8> image)
    {
        var shaded = false;
        image.ProcessPixelRows(rows =>
        {
            // whole tiles only; the edge of a page shades like the rest
            var tileWidth = Math.Min(TileSize, rows.Width);
            var tileHeight = Math.Min(TileSize, rows.Height);
            var tiles = rows.Width / tileWidth;
            // how often each grey is in the soft parts of each tile of this row of tiles
            var greys = new int[tiles * 256];
            for (var y = 0; y + 1 < rows.Height && !shaded; y++)
            {
                var row = rows.GetRowSpan(y);
                var below = rows.GetRowSpan(y + 1);
                for (var x = 0; x + 1 < tiles * tileWidth; x++)
                {
                    int value = row[x].PackedValue;
                    if (value is > 24 and < 232 && Math.Abs(value - row[x + 1].PackedValue) <= ShadeStep && Math.Abs(value - below[x].PackedValue) <= ShadeStep)
                    {
                        greys[((x / tileWidth) * 256) + value]++;
                    }
                }
                if ((y + 1) % tileHeight == 0 || y + 2 == rows.Height)
                {
                    for (var tile = 0; tile < tiles && !shaded; tile++)
                    {
                        shaded = IsShaded(greys.AsSpan(tile * 256, 256), tileWidth * tileHeight);
                    }
                    Array.Clear(greys);
                }
            }
        });
        return shaded;
    }

    private static bool IsShaded(ReadOnlySpan<int> greys, int pixels)
    {
        var soft = 0;
        var many = 0;
        foreach (var count in greys)
        {
            soft += count;
            many += count > pixels * GreyShare ? 1 : 0;
        }
        return soft > pixels * SoftShare && many >= ShadeGreys;
    }

    private static void SaveJpeg(Image image, Stream destination, JpegColorType colorType) =>
        image.Save(destination, new JpegEncoder { Quality = JpegQuality, ColorType = colorType });

    private static void SavePng(Image<L8> image, Stream destination)
    {
        using var greys = image.Clone();
        greys.ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                foreach (ref var pixel in rows.GetRowSpan(y))
                {
                    pixel.PackedValue = (byte)((pixel.PackedValue + 8) / 17 * 17);
                }
            }
        });
        greys.Metadata.ExifProfile = null;
        greys.Metadata.XmpProfile = null;
        greys.Metadata.IptcProfile = null;
        greys.Save(destination, new PngEncoder
        {
            ColorType = PngColorType.Grayscale,
            BitDepth = PngBitDepth.Bit4,
            // two pixels per byte: the filters for photos only get in the way of the compression
            FilterMethod = PngFilterMethod.None,
            // the best one takes five times as long on screentones for 2 per cent
            CompressionLevel = PngCompressionLevel.DefaultCompression,
            TransparentColorMode = TransparentColorMode.Preserve,
            InterlaceMethod = PngInterlaceMode.None,
        });
    }
}
