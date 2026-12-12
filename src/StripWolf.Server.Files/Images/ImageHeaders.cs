using System.Buffers.Binary;

namespace StripWolf.Server.Files.Images;

/// <summary>The outcome of <see cref="ImageHeaders.Read"/></summary>
public enum ImageHeaderStatus
{
    /// <summary>Width, height and media type are known</summary>
    Found,

    /// <summary>
    /// The bytes end before the dimensions: read more and call again. For JPEG, <see cref="ImageHeader.Resume"/> says where:
    /// continue with <see cref="ImageHeaders.ContinueJpeg"/> on the bytes from that offset on (skipping, without keeping, everything
    /// before it, even when it lies beyond the bytes given); for the other formats call <see cref="ImageHeaders.Read"/> again with a
    /// longer prefix.
    /// </summary>
    NeedMoreData,

    /// <summary>Not a format this parser reads (TIFF, TGA, ...), or not an image: ask ImageSharp</summary>
    Unsupported,

    /// <summary>A format this parser reads, but the header is malformed (no SOF before the scan, zero sizes, ...)</summary>
    Invalid,
}

/// <summary>Dimensions from an image header, or what is missing to find them</summary>
/// <param name="Status">The outcome</param>
/// <param name="MediaType">The format's media type once it is recognized (also with <see cref="ImageHeaderStatus.NeedMoreData"/>)</param>
/// <param name="Width">The stored width in pixels (EXIF orientation not applied, as ImageSharp's <c>Identify</c>)</param>
/// <param name="Height">The stored height in pixels</param>
/// <param name="Resume">With <see cref="ImageHeaderStatus.NeedMoreData"/>: the offset, relative to the bytes given, where parsing continues</param>
public readonly record struct ImageHeader(ImageHeaderStatus Status, string? MediaType, int Width, int Height, long Resume)
{
    internal static ImageHeader Found(string mediaType, int width, int height) => new(ImageHeaderStatus.Found, mediaType, width, height, 0);

    internal static ImageHeader More(string mediaType, long resume) => new(ImageHeaderStatus.NeedMoreData, mediaType, 0, 0, resume);

    internal static ImageHeader Invalid(string? mediaType) => new(ImageHeaderStatus.Invalid, mediaType, 0, 0, 0);

    internal static readonly ImageHeader Unsupported = new(ImageHeaderStatus.Unsupported, null, 0, 0, 0);
}

/// <summary>
/// Reads the dimensions of JPEG, PNG, GIF, WebP, BMP and QOI images from their first bytes, without ImageSharp: no exception, no
/// allocation, and an exact answer to "how many more bytes", so a prefix that ends too early costs another read instead of a
/// failed parse. JPEG markers are walked up to the first frame header (SOF0 to SOF15 except DHT, JPG and DAC), skipping fill
/// bytes, restart markers and every other segment by its length; a large EXIF, ICC or Photoshop segment before the frame header
/// is skipped in the stream (<see cref="ImageHeader.Resume"/>), never buffered. Other formats are <see cref="ImageHeaderStatus.Unsupported"/>.
/// The sizes are those ImageSharp's <c>Identify</c> reports (stored, not turned by the EXIF orientation).
/// </summary>
public static class ImageHeaders
{
    private const string Jpeg = "image/jpeg";
    private const string Png = "image/png";
    private const string Gif = "image/gif";
    private const string Webp = "image/webp";
    private const string Bmp = "image/bmp";
    private const string Qoi = "image/qoi";

    /// <summary>Reads the dimensions from the start of an image file</summary>
    public static ImageHeader Read(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
        {
            return WalkJpeg(data, 2);
        }
        if (data.Length >= 8 && data[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return ReadPng(data);
        }
        if (data.Length >= 6 && (data[..6].SequenceEqual("GIF87a"u8) || data[..6].SequenceEqual("GIF89a"u8)))
        {
            return ReadGif(data);
        }
        if (data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) && data.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            return ReadWebp(data);
        }
        if (data.Length >= 2 && data[0] == (byte)'B' && data[1] == (byte)'M')
        {
            return ReadBmp(data);
        }
        if (data.Length >= 4 && data[..4].SequenceEqual("qoif"u8))
        {
            return ReadQoi(data);
        }
        return ImageHeader.Unsupported;
    }

    /// <summary>
    /// Continues a JPEG at a marker boundary: <paramref name="data"/> starts at the <see cref="ImageHeader.Resume"/> offset of an
    /// earlier <see cref="ImageHeaderStatus.NeedMoreData"/> answer (relative offsets again)
    /// </summary>
    public static ImageHeader ContinueJpeg(ReadOnlySpan<byte> data) => WalkJpeg(data, 0);

    private static ImageHeader WalkJpeg(ReadOnlySpan<byte> data, int position)
    {
        while (true)
        {
            // Bytes between segments that are not a marker: libjpeg skips them ("extraneous bytes before marker"), so do we
            var start = data[position..].IndexOf((byte)0xFF);
            if (start < 0)
            {
                return ImageHeader.More(Jpeg, data.Length);
            }
            start += position;
            // fill bytes: any number of FF before the marker code
            var code = start + 1;
            while (code < data.Length && data[code] == 0xFF)
            {
                code++;
            }
            if (code >= data.Length)
            {
                // keep one FF: the marker code follows in the next bytes
                return ImageHeader.More(Jpeg, code - 1);
            }
            var marker = data[code];
            var markerStart = code - 1;
            position = code + 1;
            switch (marker)
            {
                case 0x00:
                    // a stuffed zero belongs to entropy-coded data, not between segments: skip it like other stray bytes
                    continue;
                case 0x01 or (>= 0xD0 and <= 0xD8):
                    // TEM, RST0-7, SOI: no length
                    continue;
                case 0xD9 or 0xDA:
                    // EOI or the start of the scan before any frame header
                    return ImageHeader.Invalid(Jpeg);
            }
            if (position + 2 > data.Length)
            {
                return ImageHeader.More(Jpeg, markerStart);
            }
            int length = BinaryPrimitives.ReadUInt16BigEndian(data[position..]);
            if (length < 2)
            {
                return ImageHeader.Invalid(Jpeg);
            }
            if (IsFrameHeader(marker))
            {
                // length (2), precision (1), height (2), width (2), components (1)
                if (length < 8)
                {
                    return ImageHeader.Invalid(Jpeg);
                }
                if (position + 7 > data.Length)
                {
                    return ImageHeader.More(Jpeg, markerStart);
                }
                int height = BinaryPrimitives.ReadUInt16BigEndian(data[(position + 3)..]);
                int width = BinaryPrimitives.ReadUInt16BigEndian(data[(position + 5)..]);
                // a height of 0 is defined by a DNL marker after the first scan: rare, left to ImageSharp
                return width == 0 || height == 0 ? ImageHeader.Invalid(Jpeg) : ImageHeader.Found(Jpeg, width, height);
            }
            var next = (long)position + length;
            if (next > data.Length)
            {
                return ImageHeader.More(Jpeg, next);
            }
            position = (int)next;
        }
    }

    /// <summary>SOF0-SOF3, SOF5-SOF7, SOF9-SOF11, SOF13-SOF15 (C4 is DHT, C8 JPG, CC DAC)</summary>
    private static bool IsFrameHeader(byte marker) => marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC);

    private static ImageHeader ReadPng(ReadOnlySpan<byte> data)
    {
        // signature (8), then the IHDR chunk: length (4), type (4), width (4), height (4)
        if (data.Length < 24)
        {
            return ImageHeader.More(Png, 0);
        }
        if (!data.Slice(12, 4).SequenceEqual("IHDR"u8))
        {
            return ImageHeader.Invalid(Png);
        }
        var width = BinaryPrimitives.ReadUInt32BigEndian(data[16..]);
        var height = BinaryPrimitives.ReadUInt32BigEndian(data[20..]);
        return width is 0 or > int.MaxValue || height is 0 or > int.MaxValue ? ImageHeader.Invalid(Png) : ImageHeader.Found(Png, (int)width, (int)height);
    }

    private static ImageHeader ReadGif(ReadOnlySpan<byte> data)
    {
        // the logical screen descriptor: width and height, 16 bits little endian
        if (data.Length < 10)
        {
            return ImageHeader.More(Gif, 0);
        }
        int width = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
        return width == 0 || height == 0 ? ImageHeader.Invalid(Gif) : ImageHeader.Found(Gif, width, height);
    }

    private static ImageHeader ReadWebp(ReadOnlySpan<byte> data)
    {
        if (data.Length < 16)
        {
            return ImageHeader.More(Webp, 0);
        }
        var chunk = data.Slice(12, 4);
        if (chunk.SequenceEqual("VP8X"u8))
        {
            // flags (4), canvas width - 1 (24 bits), canvas height - 1 (24 bits)
            if (data.Length < 30)
            {
                return ImageHeader.More(Webp, 0);
            }
            var width = 1 + (data[24] | (data[25] << 8) | (data[26] << 16));
            var height = 1 + (data[27] | (data[28] << 8) | (data[29] << 16));
            return ImageHeader.Found(Webp, width, height);
        }
        if (chunk.SequenceEqual("VP8 "u8))
        {
            // chunk size (4), frame tag (3), start code 9D 01 2A, width and height (14 bits each, 2 bits of scaling)
            if (data.Length < 30)
            {
                return ImageHeader.More(Webp, 0);
            }
            if (data[23] != 0x9D || data[24] != 0x01 || data[25] != 0x2A)
            {
                return ImageHeader.Invalid(Webp);
            }
            var width = BinaryPrimitives.ReadUInt16LittleEndian(data[26..]) & 0x3FFF;
            var height = BinaryPrimitives.ReadUInt16LittleEndian(data[28..]) & 0x3FFF;
            return width == 0 || height == 0 ? ImageHeader.Invalid(Webp) : ImageHeader.Found(Webp, width, height);
        }
        if (chunk.SequenceEqual("VP8L"u8))
        {
            // chunk size (4), signature 2F, then width - 1 and height - 1 in 14 bits each
            if (data.Length < 25)
            {
                return ImageHeader.More(Webp, 0);
            }
            if (data[20] != 0x2F)
            {
                return ImageHeader.Invalid(Webp);
            }
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(data[21..]);
            return ImageHeader.Found(Webp, (int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
        }
        return ImageHeader.Invalid(Webp);
    }

    private static ImageHeader ReadBmp(ReadOnlySpan<byte> data)
    {
        // file header (14), then the info header: its size (4) and, in the old OS/2 header of 12 bytes, 16-bit sizes, else 32-bit ones
        if (data.Length < 26)
        {
            return ImageHeader.More(Bmp, 0);
        }
        var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(data[14..]);
        long width, height;
        if (headerSize == 12)
        {
            width = BinaryPrimitives.ReadUInt16LittleEndian(data[18..]);
            height = BinaryPrimitives.ReadUInt16LittleEndian(data[20..]);
        }
        else if (headerSize is >= 16 and <= 1024)
        {
            width = BinaryPrimitives.ReadInt32LittleEndian(data[18..]);
            // negative: stored top-down
            height = Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(data[22..]));
        }
        else
        {
            return ImageHeader.Invalid(Bmp);
        }
        return width is <= 0 or > int.MaxValue || height is 0 or > int.MaxValue ? ImageHeader.Invalid(Bmp) : ImageHeader.Found(Bmp, (int)width, (int)height);
    }

    private static ImageHeader ReadQoi(ReadOnlySpan<byte> data)
    {
        // "qoif", width and height (32 bits big endian)
        if (data.Length < 12)
        {
            return ImageHeader.More(Qoi, 0);
        }
        var width = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
        var height = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
        return width is 0 or > int.MaxValue || height is 0 or > int.MaxValue ? ImageHeader.Invalid(Qoi) : ImageHeader.Found(Qoi, (int)width, (int)height);
    }
}
