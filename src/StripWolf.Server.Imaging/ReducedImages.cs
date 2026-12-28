using System.Buffers.Binary;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;

namespace StripWolf.Server.Imaging;

/// <summary>
/// Decodes a page at a half, a quarter or an eighth of its size without ever holding it whole. So a page with more pixels than
/// <see cref="ImageServiceOptions.MaxImagePixels"/>, a limit about memory, still gets a cover and a smaller copy.
/// </summary>
internal sealed class ReducedImages(Configuration configuration, long maxImagePixels)
{
    /// <summary>A page may have this many times the pixels of the limit: reading them takes time, if hardly any memory</summary>
    private const int MostTimesLimit = 4;

    /// <summary>
    /// The largest divisor (1, 2, 4, 8) that leaves a picture at least <paramref name="minWidth"/> × <paramref name="minHeight"/>
    /// </summary>
    public static int Divisor(int width, int height, int minWidth, int minHeight)
    {
        var divisor = 1;
        while (divisor < 8 && width / (divisor * 2) >= minWidth && height / (divisor * 2) >= minHeight)
        {
            divisor *= 2;
        }
        return divisor;
    }

    /// <summary>Whether a picture of this size fits the limit once it is reduced</summary>
    public bool Fits(int width, int height, int divisor) =>
        (long)width * height <= maxImagePixels * MostTimesLimit && (long)(width / divisor) * (height / divisor) <= maxImagePixels;

    /// <summary>
    /// The picture reduced by <paramref name="divisor"/>, not turned by its EXIF orientation; null when it does not fit, or for a kind that
    /// can only be decoded whole (the source is back at its start then): neither JPEG nor PNG, a progressive JPEG, a PNG that is interlaced
    /// or has transparency
    /// </summary>
    /// <exception cref="InvalidDataException">The image is damaged (also ImageSharp's exceptions).</exception>
    public Image<TPixel>? Decode<TPixel>(Stream source, int width, int height, int divisor)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        if (divisor < 2 || !Fits(width, height, divisor))
        {
            return null;
        }
        var start = source.Position;
        var jpeg = IsSequentialJpeg(source);
        source.Position = start;
        if (jpeg)
        {
            return JpegDecoder.Instance.Decode<TPixel>(new JpegDecoderOptions
            {
                GeneralOptions = new DecoderOptions { Configuration = configuration, MaxFrames = 1, TargetSize = new Size(width / divisor, height / divisor) },
                ResizeMode = JpegDecoderResizeMode.IdctOnly,
            }, source);
        }
        if (source.ReadByte() != 0x89)
        {
            source.Position = start;
            return null;
        }
        source.Position = start;
        var png = ReducedPng.Decode(source, divisor, configuration);
        if (png is null)
        {
            source.Position = start;
        }
        if (png is null or Image<TPixel>)
        {
            return (Image<TPixel>?)png;
        }
        using (png)
        {
            return png.CloneAs<TPixel>();
        }
    }

    /// <summary>
    /// A JPEG whose one scan holds all components: decoded block row by block row. Of any other the decoder keeps the whole picture's
    /// coefficients, twice the memory of its pixels, however small the result.
    /// </summary>
    private static bool IsSequentialJpeg(Stream source)
    {
        Span<byte> bytes = stackalloc byte[6];
        if (source.ReadAtLeast(bytes[..2], 2, throwOnEndOfStream: false) < 2 || bytes[0] != 0xFF || bytes[1] != 0xD8)
        {
            return false;
        }
        var components = 0;
        while (source.ReadAtLeast(bytes[..4], 4, throwOnEndOfStream: false) == 4 && bytes[0] == 0xFF)
        {
            if (bytes[1] == 0xFF)
            {
                // a fill byte
                source.Position -= 3;
                continue;
            }
            var (marker, end) = (bytes[1], source.Position - 2 + BinaryPrimitives.ReadUInt16BigEndian(bytes[2..]));
            switch (marker)
            {
                case 0xC0 or 0xC1:
                    if (source.ReadAtLeast(bytes, 6, throwOnEndOfStream: false) < 6)
                    {
                        return false;
                    }
                    components = bytes[5];
                    break;
                case 0xC2 or 0xC3 or (>= 0xC5 and <= 0xC7) or (>= 0xC9 and <= 0xCB) or (>= 0xCD and <= 0xCF):
                    return false;
                case 0xDA:
                    return components > 0 && source.ReadByte() == components;
            }
            source.Position = end;
        }
        return false;
    }
}
