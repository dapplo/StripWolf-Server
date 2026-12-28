using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;
using StripWolf.Server.Application.Pdf;
using StripWolf.Server.Files.Pdf;
using StripWolf.Server.Imaging;
using StripWolf.Server.Tests.Shared;

namespace StripWolf.Server.Tests.Core;

/// <summary>
/// The pictures of print PDFs (JPEGs of four inks with a colour profile), which the server shrinks before it converts their colours.
/// PDFium's own rendering of the same file is the reference: the server leaves the pictures to it when they are larger than
/// <see cref="PdfOptions.MaxPassthroughBytes"/>.
/// </summary>
public sealed class PrintPictureTests
{
    private const int Width = 1200;
    private const int Height = 1600;
    private const string Plain = "";
    private const string Inverted = "/Decode [1 0 1 0 1 0 1 0]";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static PdfService Reference() => new(new PdfOptions { MaxPassthroughBytes = 1 }, new ImageService());

    [Theory]
    [InlineData(JpegColorType.Cmyk, Plain, 400)]
    [InlineData(JpegColorType.Cmyk, Inverted, 400)]
    [InlineData(JpegColorType.Ycck, Plain, 400)]
    [InlineData(JpegColorType.Ycck, Inverted, 400)]
    // drawn larger than half its size: not reduced
    [InlineData(JpegColorType.Ycck, Inverted, 1100)]
    public async Task A_picture_of_inks_has_the_colours_PDFium_gives_it(JpegColorType type, string decode, int longEdge)
    {
        using var temp = new TempFolder();
        var path = Write(temp, PrintPdf(Picture(type), CmykProfile(), decode));
        using var images = new ImageService();
        using var pdf = new PdfService(new PdfOptions(), images);
        using var reference = Reference();

        using var page = await pdf.GetPageImageAsync(path, 0, longEdge, PdfPriority.Interactive, Token);
        using var expected = await reference.GetPageImageAsync(path, 0, longEdge, PdfPriority.Interactive, Token);

        AssertSimilar(expected, page);
        // it was not PDFium that converted the colours
        Assert.False(page.Pixels.Span.SequenceEqual(expected.Pixels.Span));
        // the red bar drawn over the picture is still there
        var bar = page.Pixels.Span.Slice(((page.Height / 2 * page.Width) + (page.Width / 2)) * page.BytesPerPixel, 3);
        Assert.True(bar[2] > 200 && bar[0] < 60 && bar[1] < 60, $"No red bar but {bar[2]},{bar[1]},{bar[0]}");
    }

    [Fact]
    public async Task A_small_drawing_does_not_spoil_a_larger_one_of_the_same_page()
    {
        using var temp = new TempFolder();
        var path = Write(temp, PrintPdf(Picture(JpegColorType.Cmyk), CmykProfile(), Inverted));
        using var images = new ImageService();
        using var pdf = new PdfService(new PdfOptions(), images);
        using var fresh = new PdfService(new PdfOptions(), images);

        (await pdf.GetPageImageAsync(path, 0, 100, PdfPriority.Interactive, Token)).Dispose();
        using var page = await pdf.GetPageImageAsync(path, 0, 1600, PdfPriority.Interactive, Token);
        using var expected = await fresh.GetPageImageAsync(path, 0, 1600, PdfPriority.Interactive, Token);

        Assert.True(page.Pixels.Span.SequenceEqual(expected.Pixels.Span));
    }

    [Fact]
    public async Task A_picture_drawn_small_and_large_on_one_page_stays_sharp()
    {
        using var temp = new TempFolder();
        var path = Write(temp, PrintPdf(Picture(JpegColorType.Cmyk), CmykProfile(), Inverted, "q 60 0 0 80 0 0 cm /Im0 Do Q q 540 0 0 720 60 80 cm /Im0 Do Q 1 0 0 rg 200 350 200 100 re f"));
        using var images = new ImageService();
        using var pdf = new PdfService(new PdfOptions(), images);
        using var reference = Reference();

        using var page = await pdf.GetPageImageAsync(path, 0, 800, PdfPriority.Interactive, Token);
        using var expected = await reference.GetPageImageAsync(path, 0, 800, PdfPriority.Interactive, Token);

        AssertSimilar(expected, page);
        // the picture's fine lines would be gone in one reduced for the small drawing
        long difference = 0;
        for (var i = 0; i < page.Pixels.Length; i++)
        {
            difference += Math.Abs(page.Pixels.Span[i] - expected.Pixels.Span[i]);
        }
        Assert.True(difference < 1.5 * page.Pixels.Length, $"mean difference {difference / (double)page.Pixels.Length:0.00}");
    }

    [Theory]
    [InlineData("/SMask {0} 0 R", true)]
    [InlineData("/Mask {0} 0 R", true)]
    [InlineData("/Decode [0 0.5 0 1 0 1 0 1]", true)]
    [InlineData("", false)]
    public async Task A_picture_that_asks_for_more_or_has_no_usable_profile_is_left_to_PDFium(string extra, bool profile)
    {
        using var temp = new TempFolder();
        var damaged = CmykProfile();
        damaged.AsSpan(132).Clear();
        var path = Write(temp, PrintPdf(Picture(JpegColorType.Ycck), profile ? CmykProfile() : damaged, extra));
        using var images = new ImageService();
        using var pdf = new PdfService(new PdfOptions(), images);
        using var reference = Reference();

        using var page = await pdf.GetPageImageAsync(path, 0, 400, PdfPriority.Interactive, Token);
        using var expected = await reference.GetPageImageAsync(path, 0, 400, PdfPriority.Interactive, Token);

        Assert.True(page.Pixels.Span.SequenceEqual(expected.Pixels.Span));
    }

    [Theory]
    [InlineData("<</Subtype/Image/Width 5>>", InkSamples.Plain)]
    [InlineData("<</Subtype/Image/DecodeParms<</Colors 4>>/Width 5>>", InkSamples.Plain)]
    [InlineData("<</Decode[0 1 0 1 0 1 0 1]/Subtype/Image>>", InkSamples.Plain)]
    [InlineData("<</Decode[ 1 0 1.0 0.0 1 0 1 0 ]/DecodeParms<<>>/Subtype/Image>>", InkSamples.Inverted)]
    [InlineData("<</Decode[1 0 1 0 1 0 0 1]/Subtype/Image>>", InkSamples.Unknown)]
    [InlineData("<</Decode[1 0]/Subtype/Image>>", InkSamples.Unknown)]
    [InlineData("<</Decode 7 0 R/Subtype/Image>>", InkSamples.Unknown)]
    [InlineData("<</DecodeParms<</ColorTransform 0>>/Subtype/Image>>", InkSamples.Unknown)]
    [InlineData("<</SMask 7 0 R/Subtype/Image>>", InkSamples.Unknown)]
    [InlineData("<</Length 5>>", InkSamples.Unknown)]
    internal void The_image_dictionary_says_how_the_samples_are_meant(string dictionary, InkSamples expected) =>
        Assert.Equal(expected, PdfImageDictionary.Samples(dictionary));

    [Theory]
    [InlineData(JpegColorType.Cmyk)]
    [InlineData(JpegColorType.Ycck)]
    public void The_parts_of_a_split_JPEG_hold_the_inks(JpegColorType type)
    {
        var jpeg = Picture(type);
        byte[] colour = new byte[jpeg.Length + 1024], black = new byte[jpeg.Length + 1024];
        Assert.True(JpegInks.TrySplit(jpeg, colour, black, out var parts));
        Assert.Equal((Width, Height, type == JpegColorType.Ycck), (parts.Width, parts.Height, parts.Ycc));

        using var inks = Image.Load<Rgb24>(colour.AsSpan(0, parts.ColourLength));
        using var dark = Image.Load<L8>(black.AsSpan(0, parts.BlackLength));
        using var whole = Image.Load<Rgb24>(jpeg);
        for (var y = 7; y < Height; y += 97)
        {
            for (var x = 5; x < Width; x += 89)
            {
                // ImageSharp reads the whole as inverted ink and mixes it: colour times black
                var (ink, k, mixed) = (inks[x, y], dark[x, y].PackedValue, whole[x, y]);
                var red = parts.Ycc ? 255 - ink.R : ink.R;
                Assert.InRange(Math.Abs((red * k / 255) - mixed.R), 0, 3);
            }
        }
    }

    [Fact]
    public void A_damaged_or_other_JPEG_is_refused_without_an_error()
    {
        var jpeg = Picture(JpegColorType.Ycck, 200, 300);
        byte[] colour = new byte[jpeg.Length + 1024], black = new byte[jpeg.Length + 1024];
        Assert.True(JpegInks.TrySplit(jpeg, colour, black, out _));
        for (var length = 0; length < jpeg.Length - 64; length += 37)
        {
            Assert.False(JpegInks.TrySplit(jpeg.AsSpan(0, length), colour, black, out _));
        }
        // no room
        Assert.False(JpegInks.TrySplit(jpeg, new byte[700], black, out _));
        Assert.False(JpegInks.TrySplit(jpeg, colour, new byte[700], out _));
        var random = new Random(5);
        using var images = new ImageService();
        var profile = CmykProfile();
        for (var i = 0; i < 400; i++)
        {
            // any outcome but an exception (or a crash)
            var broken = jpeg.ToArray();
            for (var k = 0; k < 4; k++)
            {
                broken[random.Next(i % 2 == 0 ? 700 : broken.Length)] = (byte)random.Next(256);
            }
            images.DrawPrintPicture(broken, profile, false, 100, 150)?.Dispose();
        }
        using var rgb = new Image<Rgb24>(64, 64);
        using var stream = new MemoryStream();
        rgb.SaveAsJpeg(stream);
        Assert.False(JpegInks.TrySplit(stream.ToArray(), colour, black, out _));
    }

    [Fact]
    public void A_picture_costs_hardly_any_managed_memory()
    {
        var jpeg = Picture(JpegColorType.Ycck);
        var profile = CmykProfile();
        using var images = new ImageService();
        // the first one reads the profile and fills ImageSharp's pools
        images.DrawPrintPicture(jpeg, profile, false, 600, 800)?.Dispose();
        var before = GC.GetAllocatedBytesForCurrentThread();
        using var picture = images.DrawPrintPicture(jpeg, profile, false, 600, 800);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.NotNull(picture);
        // the picture itself is 1.4 MB, the split JPEG some 100 KB: neither is on the managed heap
        Assert.True(allocated < 85_000, $"{allocated} bytes allocated");

        // dropping the kept colours does no harm
        images.ReleaseRetainedResources();
        using var again = images.DrawPrintPicture(jpeg, profile, false, 600, 800);
        Assert.True(again!.Pixels.Span.SequenceEqual(picture.Pixels.Span));
    }

    private static string Write(TempFolder temp, byte[] pdf)
    {
        var path = Path.Join(temp.Path, "print.pdf");
        File.WriteAllBytes(path, pdf);
        return path;
    }

    /// <summary>Every 16 × 16 pixel tile has nearly the same mean colour. Inks taken the wrong way round, or a wrong
    /// black, are ten levels or more off</summary>
    private static void AssertSimilar(PdfPageImage expected, PdfPageImage actual)
    {
        Assert.Equal((expected.Width, expected.Height, expected.Format), (actual.Width, actual.Height, actual.Format));
        const int tile = 16;
        for (var top = 0; top + tile <= expected.Height; top += tile)
        {
            for (var left = 0; left + tile <= expected.Width; left += tile)
            {
                for (var channel = 0; channel < 3; channel++)
                {
                    int a = 0, b = 0;
                    for (var y = top; y < top + tile; y++)
                    {
                        for (var x = left; x < left + tile; x++)
                        {
                            var at = (((y * expected.Width) + x) * expected.BytesPerPixel) + channel;
                            a += expected.Pixels.Span[at];
                            b += actual.Pixels.Span[at];
                        }
                    }
                    Assert.True(Math.Abs(a - b) <= 5 * tile * tile, $"Channel {channel} at {left},{top}: {a / (tile * tile)} in PDFium, {b / (tile * tile)} here");
                }
            }
        }
    }

    /// <summary>Gradients of all colours and some black, with darker lines 6 pixels wide</summary>
    private static byte[] Picture(JpegColorType type, int width = Width, int height = Height)
    {
        using var image = new Image<Rgb24>(width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var light = (x / 6 % 8 == 0 ? 0.6 : 1) * (0.55 + (0.45 * Math.Sin(y * 9.0 / height)));
                image[x, y] = new Rgb24((byte)(255 * light * x / width), (byte)(255 * light * y / height), (byte)(255 * light * (1 - (x / (double)width))));
            }
        }
        using var stream = new MemoryStream();
        image.Save(stream, new JpegEncoder { ColorType = type, Quality = 95 });
        return stream.ToArray();
    }

    /// <summary>A page covered by the picture, with a red bar over it; <c>{0}</c> in <paramref name="extra"/> is the number of a grey mask image</summary>
    private static byte[] PrintPdf(byte[] jpeg, byte[] profile, string extra,
        string draw = "q 600 0 0 800 0 0 cm /Im0 Do Q 1 0 0 rg 200 350 200 100 re f")
    {
        var pdf = new TestPdfWriter();
        var catalog = pdf.Reserve();
        var pages = pdf.Reserve();
        var mask = pdf.Add("<< /Type /XObject /Subtype /Image /Width 2 /Height 2 /ColorSpace /DeviceGray /BitsPerComponent 8 >>", [0, 255, 128, 255]);
        var icc = pdf.Add("<< /N 4 >>", profile);
        var entries = string.Format(CultureInfo.InvariantCulture, extra, mask);
        var image = pdf.Add($"<< /Type /XObject /Subtype /Image /Width {Width} /Height {Height} /ColorSpace [/ICCBased {icc} 0 R] /BitsPerComponent 8 /Filter /DCTDecode {entries} >>", jpeg);
        var content = pdf.Add("<< >>", Encoding.ASCII.GetBytes(draw));
        var page = pdf.Add($"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 600 800] /Resources << /XObject << /Im0 {image} 0 R >> >> /Contents {content} 0 R >>");
        pdf.Set(catalog, $"<< /Type /Catalog /Pages {pages} 0 R >>");
        pdf.Set(pages, $"<< /Type /Pages /Kids [{page} 0 R] /Count 1 >>");
        return pdf.Build(catalog);
    }

    /// <summary>A small printer's profile (ICC version 2): a table of the Lab colours of steps of a quarter of each ink</summary>
    internal static byte[] CmykProfile()
    {
        const int steps = 5, colours = steps * steps * steps * steps;
        var table = new byte[48 + (4 * 256) + (colours * 3) + (3 * 256)];
        "mft1"u8.CopyTo(table);
        (table[8], table[9], table[10]) = (4, 3, steps);
        for (var i = 0; i < 9; i += 4)
        {
            BinaryPrimitives.WriteInt32BigEndian(table.AsSpan(12 + (4 * i)), 0x10000);
        }
        for (var i = 0; i < 7 * 256; i++)
        {
            table[i < 4 * 256 ? 48 + i : 48 + (colours * 3) + i] = (byte)i;
        }
        for (var i = 0; i < colours; i++)
        {
            double c = i / 125 / 4.0, m = i / 25 % 5 / 4.0, y = i / 5 % 5 / 4.0, k = i % 5 / 4.0;
            var light = (100 - (38 * c) - (45 * m) - (8 * y)) * (1 - (0.85 * k));
            var entry = table.AsSpan(48 + (4 * 256) + (3 * i));
            entry[0] = (byte)Math.Round(Math.Max(light, 5) * 2.55);
            entry[1] = (byte)(128 + ((1 - k) * ((-14 * c) + (30 * m) - (2 * y))));
            entry[2] = (byte)(128 + ((1 - k) * ((-20 * c) - (2 * m) + (36 * y))));
        }
        var white = new byte[20];
        "XYZ "u8.CopyTo(white);
        BinaryPrimitives.WriteInt32BigEndian(white.AsSpan(8), 0xF6D6);
        BinaryPrimitives.WriteInt32BigEndian(white.AsSpan(12), 0x10000);
        BinaryPrimitives.WriteInt32BigEndian(white.AsSpan(16), 0xD32D);

        const int dataStart = 128 + 4 + (2 * 12);
        var profile = new byte[dataStart + white.Length + table.Length];
        BinaryPrimitives.WriteInt32BigEndian(profile, profile.Length);
        BinaryPrimitives.WriteInt32BigEndian(profile.AsSpan(8), 0x02100000);
        Encoding.ASCII.GetBytes("prtrCMYKLab ").CopyTo(profile, 12);
        // 2026-01-01
        new byte[] { 7, 234, 0, 1, 0, 1 }.CopyTo(profile, 24);
        "acsp"u8.CopyTo(profile.AsSpan(36));
        white.AsSpan(8).CopyTo(profile.AsSpan(68));
        BinaryPrimitives.WriteInt32BigEndian(profile.AsSpan(128), 2);
        Tag("wtpt"u8, 0, dataStart, white);
        Tag("A2B0"u8, 1, dataStart + white.Length, table);
        return profile;

        void Tag(ReadOnlySpan<byte> name, int index, int offset, byte[] data)
        {
            var entry = profile.AsSpan(132 + (12 * index));
            name.CopyTo(entry);
            BinaryPrimitives.WriteInt32BigEndian(entry[4..], offset);
            BinaryPrimitives.WriteInt32BigEndian(entry[8..], data.Length);
            data.CopyTo(profile, offset);
        }
    }
}
