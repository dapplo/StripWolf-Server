using System.Runtime.InteropServices;
using System.Security.Cryptography;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;

namespace StripWolf.Server.Imaging;

/// <summary>
/// Draws the pictures of print PDFs (JPEGs of the four printing inks with a colour profile) at about the size they are shown: scaled
/// down while decoding, and only then converted to colours. PDFium converts every pixel of the full picture through the profile first,
/// which takes most of the time of such a page.
/// </summary>
internal sealed class PrintPictures(Configuration configuration, long maxPixels)
{
    /// <summary>Books use one or two profiles; each one kept takes 1.3 MB</summary>
    private const int KeptProfiles = 3;

    private readonly List<(byte[] Hash, InkColours? Colours)> _profiles = [];

    /// <summary>See <see cref="IImageProcessor.DrawPrintPicture"/></summary>
    public PdfPageImage? Draw(ReadOnlySpan<byte> jpeg, ReadOnlySpan<byte> profile, bool inverted, int minWidth, int minHeight)
    {
        if (Colours(profile) is not { } colours)
        {
            return null;
        }
        using var colourJpeg = new NativeBuffer(jpeg.Length + 1024);
        using var blackJpeg = new NativeBuffer(jpeg.Length + 1024);
        if (!JpegInks.TrySplit(jpeg, colourJpeg.GetSpan(), blackJpeg.GetSpan(), out var parts))
        {
            return null;
        }
        var divisor = 1;
        while (divisor < 8 && parts.Width / (divisor * 2) >= minWidth && parts.Height / (divisor * 2) >= minHeight)
        {
            divisor *= 2;
        }
        if ((long)(parts.Width / divisor) * (parts.Height / divisor) > maxPixels)
        {
            return null;
        }
        try
        {
            using var colour = Decode<Rgb24>(colourJpeg.OpenRead(parts.ColourLength), parts, divisor);
            using var black = Decode<L8>(blackJpeg.OpenRead(parts.BlackLength), parts, divisor);
            return colour.Size == black.Size ? Mix(colour, black, colours, parts.Ycc != inverted, inverted) : null;
        }
        catch (Exception exception) when (exception is ImageFormatException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Drops the kept profiles</summary>
    public void Clear()
    {
        lock (_profiles)
        {
            _profiles.Clear();
        }
    }

    private Image<TPixel> Decode<TPixel>(Stream jpeg, JpegInks.Parts parts, int divisor)
        where TPixel : unmanaged, IPixel<TPixel>
    {
        using (jpeg)
        {
            return JpegDecoder.Instance.Decode<TPixel>(new JpegDecoderOptions
            {
                GeneralOptions = new DecoderOptions
                {
                    Configuration = configuration,
                    MaxFrames = 1,
                    TargetSize = divisor == 1 ? null : new Size(parts.Width / divisor, parts.Height / divisor),
                },
                ResizeMode = JpegDecoderResizeMode.IdctOnly,
            }, jpeg);
        }
    }

    private static PdfPageImage Mix(Image<Rgb24> colour, Image<L8> black, InkColours colours, bool colourInverted, bool blackInverted)
    {
        int width = colour.Width, height = colour.Height, stride = width * 3;
        var pixels = new NativeBuffer(checked(stride * height));
        colour.ProcessPixelRows(black, (colourRows, blackRows) =>
        {
            for (var y = 0; y < height; y++)
            {
                colours.ToBgr(MemoryMarshal.AsBytes(colourRows.GetRowSpan(y)), colourInverted,
                    MemoryMarshal.AsBytes(blackRows.GetRowSpan(y)), blackInverted, pixels.GetSpan().Slice(y * stride, stride));
            }
        });
        return new PdfPageImage(pixels, pixels.Length, isJpeg: false, width, height, PdfPixelFormat.Bgr24);
    }

    /// <summary>The colours of a profile: of the last ones used, else made now (also remembered when it is not usable)</summary>
    private InkColours? Colours(ReadOnlySpan<byte> profile)
    {
        var hash = SHA256.HashData(profile);
        lock (_profiles)
        {
            for (var i = 0; i < _profiles.Count; i++)
            {
                if (_profiles[i].Hash.AsSpan().SequenceEqual(hash))
                {
                    return _profiles[i].Colours;
                }
            }
            var made = InkColours.Create(profile);
            if (_profiles.Count == KeptProfiles)
            {
                _profiles.RemoveAt(0);
            }
            _profiles.Add((hash, made));
            return made;
        }
    }
}
