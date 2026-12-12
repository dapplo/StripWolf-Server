using System.Buffers.Binary;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.PixelFormats;
using StripWolf.Server.Application.ComicFiles;
using StripWolf.Server.Files.Analysis;
using StripWolf.Server.Application.Imaging;
using StripWolf.Server.Files.Images;
using StripWolf.Server.Imaging;

namespace StripWolf.Server.Tests.Core;

/// <summary>
/// The header parser that reads page dimensions without ImageSharp: every format it reads, JPEGs as real files look (large EXIF, ICC,
/// Photoshop segments before the frame header, progressive, 12-bit, CMYK), truncation at every byte, garbage, and no exception
/// anywhere on the way.
/// </summary>
public class ImageHeadersTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A JPEG with segments inserted right after SOI, like a camera or Photoshop writes them</summary>
    private static byte[] WithSegments(byte[] jpeg, params (byte Marker, int Size)[] segments)
    {
        var output = new MemoryStream();
        output.Write(jpeg, 0, 2);
        var fill = (byte)0;
        foreach (var (marker, size) in segments)
        {
            output.Write([0xFF, marker, (byte)((size + 2) >> 8), (byte)((size + 2) & 0xFF)]);
            var body = new byte[size];
            // the bodies of real segments are full of FF bytes (EXIF thumbnails, ICC data): the parser must skip them by length
            for (var i = 0; i < body.Length; i++)
            {
                body[i] = (byte)(i % 7 == 0 ? 0xFF : fill++);
            }
            output.Write(body);
        }
        output.Write(jpeg, 2, jpeg.Length - 2);
        return output.ToArray();
    }

    /// <summary>The same JPEG with another frame marker (SOF2 progressive, SOF1 extended, ...) and optionally another precision</summary>
    private static byte[] WithFrame(byte[] jpeg, byte marker, byte? precision = null)
    {
        var copy = (byte[])jpeg.Clone();
        var at = IndexOfFrame(copy);
        copy[at + 1] = marker;
        if (precision is { } bits)
        {
            copy[at + 4] = bits;
        }
        return copy;
    }

    /// <summary>The offset of the frame header, found by walking the segments (their bodies may contain anything)</summary>
    private static int IndexOfFrame(byte[] jpeg)
    {
        var at = 2;
        while (jpeg[at + 1] is not (0xC0 or 0xC1 or 0xC2))
        {
            at += 2 + BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(at + 2));
        }
        return at;
    }

    private static byte[] Encode(Image image, SixLabors.ImageSharp.Formats.IImageEncoder encoder)
    {
        using var stream = new MemoryStream();
        image.Save(stream, encoder);
        return stream.ToArray();
    }

    /// <summary>Reads like the analyzer does: a prefix, then refills of <paramref name="chunk"/> bytes, skipping what the parser skips</summary>
    private static ImageHeader ReadStreamed(byte[] data, int prefix, int chunk)
    {
        var header = ImageHeaders.Read(data.AsSpan(0, Math.Min(prefix, data.Length)));
        long offset = 0;
        var length = Math.Min(prefix, data.Length);
        var guard = 0;
        while (header.Status == ImageHeaderStatus.NeedMoreData && header.MediaType == "image/jpeg")
        {
            Assert.True(guard++ < 100_000);
            offset += header.Resume;
            if (offset >= data.Length)
            {
                break;
            }
            length = (int)Math.Min(chunk, data.Length - offset);
            header = ImageHeaders.ContinueJpeg(data.AsSpan((int)offset, length));
            if (header.Status == ImageHeaderStatus.NeedMoreData && header.Resume == 0)
            {
                // the next segment header does not fit into one chunk: give twice as much
                chunk *= 2;
            }
        }
        return header;
    }

    private static readonly string[] Variants = ["baseline", "progressive", "extended12bit", "exif60k", "icc-chunks", "photoshop", "all-big", "cmyk"];

    public static TheoryData<string> JpegVariants() => new(Variants);

    private static byte[] Variant(string name)
    {
        var baseline = CoreTestFiles.Jpeg(1988, 3056 / 8);
        return name switch
        {
            "baseline" => baseline,
            "progressive" => WithFrame(baseline, 0xC2),
            "extended12bit" => WithFrame(baseline, 0xC1, precision: 12),
            // EXIF with an embedded thumbnail
            "exif60k" => WithSegments(baseline, (0xE1, 60_000)),
            // an ICC profile split over APP2 segments of 65 519 bytes each
            "icc-chunks" => WithSegments(baseline, (0xE2, 65_519), (0xE2, 65_519), (0xE2, 12_000)),
            // Photoshop's IRB (APP13, "ED" marker) and Adobe's APP14
            "photoshop" => WithSegments(baseline, (0xED, 48_000), (0xEE, 12)),
            "all-big" => WithSegments(WithFrame(baseline, 0xC2), (0xE0, 14), (0xE1, 65_000), (0xE1, 30_000), (0xE2, 65_519), (0xED, 40_000), (0xEE, 12), (0xFE, 2_000)),
            "cmyk" => Encode(new Image<Rgba32>(300, 450, new Rgba32(10, 200, 30)), new JpegEncoder { ColorType = JpegColorType.Cmyk }),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
    }

    [Theory]
    [MemberData(nameof(JpegVariants))]
    public void Jpeg_dimensions_match_imagesharp(string variant)
    {
        var jpeg = Variant(variant);
        var expected = ImageService.Identify(jpeg);

        var header = ImageHeaders.Read(jpeg);

        Assert.NotNull(expected);
        Assert.Equal(ImageHeaderStatus.Found, header.Status);
        Assert.Equal((expected.Value.MediaType, expected.Value.Width, expected.Value.Height), (header.MediaType, header.Width, header.Height));
    }

    [Theory]
    [MemberData(nameof(JpegVariants))]
    public void Every_truncation_needs_more_bytes_and_streaming_finds_the_size(string variant)
    {
        var jpeg = Variant(variant);
        var frame = IndexOfFrame(jpeg);
        var expected = ImageHeaders.Read(jpeg);
        // every prefix up to the end of the frame header's size fields (all of them for small headers, every 97th byte for large ones)
        var step = frame > 20_000 ? 97 : 1;
        for (var length = 0; length <= frame + 12; length += length < frame - 64 && length > 64 ? step : 1)
        {
            var header = ImageHeaders.Read(jpeg.AsSpan(0, length));
            if (length < 3)
            {
                Assert.Equal(ImageHeaderStatus.Unsupported, header.Status);
                continue;
            }
            if (length >= frame + 9)
            {
                Assert.Equal(expected, header);
                continue;
            }
            Assert.Equal(ImageHeaderStatus.NeedMoreData, header.Status);
            Assert.InRange(header.Resume, 2, jpeg.Length);
        }
        foreach (var (prefix, chunk) in new[] { (16 * 1024, 16 * 1024), (3, 5), (100, 1), (64 * 1024, 4096) })
        {
            Assert.Equal(expected, ReadStreamed(jpeg, prefix, chunk));
        }
    }

    [Fact]
    public void Fill_bytes_restart_markers_and_stray_bytes_before_a_marker_are_skipped()
    {
        var baseline = CoreTestFiles.Jpeg(64, 48);
        var frame = IndexOfFrame(baseline);
        var weird = new List<byte>(baseline[..frame]);
        weird.AddRange([0xFF, 0xFF, 0xFF, 0xD3, 0x00, 0x17, 0xFF, 0x01]); // fill bytes, RST3, stray bytes, TEM
        weird.AddRange(baseline[frame..]);

        var header = ImageHeaders.Read(weird.ToArray());

        Assert.Equal((ImageHeaderStatus.Found, 64, 48), (header.Status, header.Width, header.Height));
    }

    [Theory]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xDA, 0x00, 0x08 })] // a scan before any frame header
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 })] // EOI
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x01 })] // a segment length below 2
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x11, 0x08, 0x00, 0x00, 0x00, 0x10, 0x03 })] // height 0 (DNL)
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'D', (byte)'A', (byte)'T', 0, 0, 0, 1, 0, 0, 0, 1 })]
    public void Malformed_headers_are_invalid(byte[] data)
    {
        Assert.Equal(ImageHeaderStatus.Invalid, ImageHeaders.Read(data).Status);
    }

    [Fact]
    public void Other_formats_match_imagesharp()
    {
        using var image = new Image<Rgba32>(321, 123, new Rgba32(1, 2, 3, 200));
        var samples = new Dictionary<string, byte[]>
        {
            ["png"] = CoreTestFiles.Png(321, 123),
            ["gif"] = Encode(image, new GifEncoder()),
            ["webp-lossy"] = Encode(image, new WebpEncoder { FileFormat = WebpFileFormatType.Lossy }),
            ["webp-lossless"] = Encode(image, new WebpEncoder { FileFormat = WebpFileFormatType.Lossless }),
            ["bmp"] = Encode(image, new BmpEncoder()),
            ["qoi"] = Encode(image, new SixLabors.ImageSharp.Formats.Qoi.QoiEncoder()),
        };
        // VP8X: the extended header ImageSharp writes for images with metadata; built by hand here (canvas 321 x 123)
        var vp8x = new byte[30];
        "RIFF"u8.CopyTo(vp8x);
        "WEBPVP8X"u8.CopyTo(vp8x.AsSpan(8));
        vp8x[16] = 10;
        vp8x[24] = 320 & 0xFF;
        vp8x[25] = 320 >> 8;
        vp8x[27] = 122;

        foreach (var (name, data) in samples)
        {
            var expected = ImageService.Identify(data);
            var header = ImageHeaders.Read(data);
            Assert.True(expected is not null, name);
            Assert.True(header.Status == ImageHeaderStatus.Found, name);
            Assert.Equal((expected.Value.MediaType, expected.Value.Width, expected.Value.Height), (header.MediaType!, header.Width, header.Height));
            // every shorter prefix of the header: more bytes, never an exception
            for (var length = 0; length < 30 && length < data.Length; length++)
            {
                Assert.NotEqual(ImageHeaderStatus.Invalid, ImageHeaders.Read(data.AsSpan(0, length)).Status);
            }
        }
        Assert.Equal((ImageHeaderStatus.Found, 321, 123), (ImageHeaders.Read(vp8x).Status, ImageHeaders.Read(vp8x).Width, ImageHeaders.Read(vp8x).Height));
    }

    [Fact]
    public void Bmp_with_the_old_os2_header_and_top_down_rows()
    {
        var os2 = new byte[26];
        "BM"u8.CopyTo(os2);
        BinaryPrimitives.WriteUInt32LittleEndian(os2.AsSpan(14), 12);
        BinaryPrimitives.WriteUInt16LittleEndian(os2.AsSpan(18), 640);
        BinaryPrimitives.WriteUInt16LittleEndian(os2.AsSpan(20), 480);
        var topDown = new byte[26];
        "BM"u8.CopyTo(topDown);
        BinaryPrimitives.WriteUInt32LittleEndian(topDown.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(topDown.AsSpan(18), 100);
        BinaryPrimitives.WriteInt32LittleEndian(topDown.AsSpan(22), -200);

        Assert.Equal((640, 480), (ImageHeaders.Read(os2).Width, ImageHeaders.Read(os2).Height));
        Assert.Equal((100, 200), (ImageHeaders.Read(topDown).Width, ImageHeaders.Read(topDown).Height));
    }

    [Fact]
    public void Garbage_never_throws()
    {
        var random = new Random(42);
        var jpeg = Variant("all-big");
        var buffer = new byte[4096];
        for (var round = 0; round < 20_000; round++)
        {
            int length;
            if (round % 2 == 0)
            {
                // random bytes, sometimes behind a valid signature
                length = random.Next(0, buffer.Length);
                random.NextBytes(buffer.AsSpan(0, length));
                if (round % 4 == 0 && length >= 3)
                {
                    buffer[0] = 0xFF;
                    buffer[1] = 0xD8;
                    buffer[2] = 0xFF;
                }
            }
            else
            {
                // a real header with a few bytes changed
                length = Math.Min(buffer.Length, jpeg.Length);
                jpeg.AsSpan(0, length).CopyTo(buffer);
                for (var i = 0; i < 4; i++)
                {
                    buffer[random.Next(length)] = (byte)random.Next(256);
                }
            }
            var header = ImageHeaders.Read(buffer.AsSpan(0, length));
            if (header.Status == ImageHeaderStatus.NeedMoreData && header.MediaType == "image/jpeg" && header.Resume < length)
            {
                ImageHeaders.ContinueJpeg(buffer.AsSpan((int)header.Resume, length - (int)header.Resume));
            }
            if (header.Status == ImageHeaderStatus.Found)
            {
                Assert.True(header.Width > 0 && header.Height > 0);
            }
        }
    }

    [Fact]
    public void Analyzing_real_world_like_pages_throws_no_exception()
    {
        using var temp = new TempFolder();
        var path = temp.File("book.cbz");
        var pages = Variants.Select((variant, i) => ($"p{i:00}.jpg", Variant(variant))).ToList();
        pages.Add(("p90.png", CoreTestFiles.Png(30, 40)));
        CoreTestFiles.WriteZip(path, pages);
        var stored = temp.File("stored.cbz");
        CoreTestFiles.WriteZip(stored, pages, System.IO.Compression.CompressionLevel.NoCompression);

        var thread = Environment.CurrentManagedThreadId;
        var exceptions = new List<string>();
        void Count(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e)
        {
            if (Environment.CurrentManagedThreadId == thread)
            {
                lock (exceptions)
                {
                    exceptions.Add(e.Exception.GetType().Name + ": " + e.Exception.Message);
                }
            }
        }
        AppDomain.CurrentDomain.FirstChanceException += Count;
        BookAnalysis deflated, plain;
        try
        {
            deflated = BookAnalyzer.Analyze(path, cancellationToken: Token);
            plain = BookAnalyzer.Analyze(stored, cancellationToken: Token);
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= Count;
        }

        Assert.Empty(exceptions);
        foreach (var analysis in new[] { deflated, plain })
        {
            Assert.Equal(pages.Count, analysis.Pages.Count);
            Assert.All(analysis.Pages.Take(analysis.Pages.Count - 2), page => Assert.Equal((1988, 3056 / 8), (page.Width, page.Height)));
            Assert.Equal((300, 450), (analysis.Pages[^2].Width, analysis.Pages[^2].Height));
            Assert.Equal((30, 40), (analysis.Pages[^1].Width, analysis.Pages[^1].Height));
        }
    }

    [Fact]
    public void A_page_cut_off_inside_a_large_segment_gets_no_size_and_no_exception()
    {
        using var temp = new TempFolder();
        var path = temp.File("book.cbz");
        var jpeg = Variant("all-big");
        CoreTestFiles.WriteZip(path, [("p1.jpg", jpeg[..100_000]), ("p2.jpg", jpeg)]);

        var analysis = BookAnalyzer.Analyze(path, cancellationToken: Token);

        Assert.Equal([null, 1988], analysis.Pages.Select(page => page.Width));
    }
}
