using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using StripWolf.Server.Files.Analysis;
using StripWolf.Server.Application.Imaging;
using StripWolf.Server.Imaging;
using StripWolf.Server.Application.Pdf;
using StripWolf.Server.Files.Pdf;
using StripWolf.Server.Domain;
using StripWolf.Server.Tests.Shared;

namespace StripWolf.Server.Tests.Core;

/// <summary>PDF inspection, classification and page images with PDFium (the native library ships with the tests)</summary>
public class PdfServiceTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Write(TempFolder temp, string name, byte[] content)
    {
        var path = temp.File(name);
        File.WriteAllBytes(path, content);
        return path;
    }

    public static byte[] ComicPdf(int pages = 3, IReadOnlyList<TestOutline>? outline = null) =>
        TestPdf.Images([.. Enumerable.Range(0, pages).Select(i => (CoreTestFiles.Jpeg(600, 900, new Rgba32((byte)(40 * i), 90, 200)), 600, 900))],
            "Comic Title", "Ann Author", outline);

    [Fact]
    public void Pdfium_is_available()
    {
        Assert.True(PdfService.IsAvailable, PdfService.UnavailableReason);
    }

    [Fact]
    public async Task The_self_check_renders_its_page()
    {
        using var pdf = new PdfService(new PdfOptions(), new ImageService());
        Assert.StartsWith("PDFium works", await pdf.SelfCheckAsync(cancellationToken: Token), StringComparison.Ordinal);
        Assert.Equal(0, await StripWolf.Server.SelfCheck.RunAsync());
    }

    [Fact]
    public async Task An_image_pdf_is_a_comic_with_page_sizes_metadata_and_outline()
    {
        using var temp = new TempFolder();
        var path = Write(temp, "comic.pdf", ComicPdf(3, [new TestOutline("Chapter 1", 0, [new TestOutline("Scene", 1)]), new TestOutline("Chapter 2", 2)]));
        using var pdf = new PdfService(new PdfOptions(), new ImageService());

        var info = await pdf.InspectAsync(path, cancellationToken: Token);

        Assert.Equal(3, info.PageCount);
        Assert.Equal(BookContentKind.Comic, info.ContentKind);
        Assert.All(info.PageSizes, size => Assert.Equal((600f, 900f), (size.Width, size.Height)));
        Assert.Equal(("Comic Title", "Ann Author"), (info.Metadata.Title, info.Metadata.Author));
        Assert.Equal([new PdfOutlineEntry("Chapter 1", 0, 0), new PdfOutlineEntry("Scene", 1, 1), new PdfOutlineEntry("Chapter 2", 2, 0)], info.Outline);
    }

    [Fact]
    public async Task A_text_pdf_is_text_and_a_vector_pdf_is_unknown()
    {
        using var temp = new TempFolder();
        using var pdf = new PdfService(new PdfOptions(), new ImageService());

        var text = await pdf.InspectAsync(Write(temp, "text.pdf", TestPdf.Text(12)), cancellationToken: Token);
        var vector = await pdf.InspectAsync(Write(temp, "vector.pdf", TestPdf.Vector(2, 50)), cancellationToken: Token);

        Assert.Equal((12, BookContentKind.Text), (text.PageCount, text.ContentKind));
        Assert.Equal((2, BookContentKind.Unknown), (vector.PageCount, vector.ContentKind));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 4)]
    [InlineData(true, 4)]
    public async Task A_scanned_comic_with_an_ocr_layer_or_in_strips_is_a_comic(bool ocrLayer, int strips)
    {
        // scanner software stores a page as several image strips and puts the recognized text invisibly under it: before, such
        // PDFs were "needs a look" (Robin's Batman PDFs that read fine)
        using var temp = new TempFolder();
        using var pdf = new PdfService(new PdfOptions(), new ImageService());
        var pages = Enumerable.Range(0, 3).Select(i => (CoreTestFiles.Jpeg(600, 900, new Rgba32((byte)(40 * i), 90, 200)), 600, 900)).ToList();

        var info = await pdf.InspectAsync(Write(temp, "scan.pdf", TestPdf.Scans(pages, ocrLayer, strips)), cancellationToken: Token);

        Assert.Equal(BookContentKind.Comic, info.ContentKind);
    }

    [Fact]
    public async Task A_digital_comic_lettered_as_text_over_its_pictures_is_a_comic()
    {
        // Robin's shop-bought comics (Humble Bundle, Fanatical): the cover title and the speech balloons are real text over the
        // full-page art, up to a thousand characters a page in short lines; they were "needs a look"
        using var temp = new TempFolder();
        using var pdf = new PdfService(new PdfOptions(), new ImageService());
        var pages = Enumerable.Range(0, 5).Select(i => (CoreTestFiles.Jpeg(800, 1200, new Rgba32((byte)(40 * i), 90, 200)), 800, 1200)).ToList();

        var info = await pdf.InspectAsync(Write(temp, "lettered.pdf", TestPdf.Scans(pages, ocrLayer: false, lettering: [4, 0, 20, 30, 12])), cancellationToken: Token);

        Assert.Equal(BookContentKind.Comic, info.ContentKind);
        Assert.All(info.Samples!, sample => Assert.Equal(("COMIC", 100, 0), (sample.Kind, sample.Pictures, sample.WideLines)));
        Assert.True(info.Samples![3].Letters >= 400);
    }

    [Fact]
    public async Task The_sampled_pages_say_why_a_pdf_needs_a_look()
    {
        // running text over full-page pictures (an afterword printed on a background picture) is not lettering: such pages
        // are text, and the ignored files list shows these samples so an admin sees why the file was not classified
        using var temp = new TempFolder();
        using var pdf = new PdfService(new PdfOptions(), new ImageService());
        var pages = Enumerable.Range(0, 5).Select(i => (CoreTestFiles.Jpeg(400, 600, new Rgba32((byte)(40 * i), 90, 200)), 400, 600)).ToList();

        var info = await pdf.InspectAsync(Write(temp, "afterword.pdf", TestPdf.Scans(pages, ocrLayer: false, runningText: [3, 0, 0, 4, 0])), cancellationToken: Token);

        Assert.Equal(BookContentKind.Unknown, info.ContentKind);
        Assert.NotNull(info.Samples);
        Assert.Equal([1, 2, 3, 4, 5], info.Samples.Select(sample => sample.Page));
        Assert.Equal(["TEXT", "COMIC", "COMIC", "TEXT", "COMIC"], info.Samples.Select(sample => sample.Kind));
        Assert.All(info.Samples, sample => Assert.Equal(100, sample.Pictures));
        Assert.Equal((3, 4), (info.Samples[0].WideLines, info.Samples[3].WideLines));
    }

    [Fact]
    public async Task One_or_two_wide_captions_over_a_picture_are_still_lettering()
    {
        using var temp = new TempFolder();
        using var pdf = new PdfService(new PdfOptions(), new ImageService());
        var pages = Enumerable.Range(0, 2).Select(_ => (CoreTestFiles.Jpeg(400, 600, new Rgba32(90, 90, 200)), 400, 600)).ToList();

        var info = await pdf.InspectAsync(Write(temp, "captions.pdf", TestPdf.Scans(pages, ocrLayer: false, runningText: [2, 1])), cancellationToken: Token);

        Assert.Equal(BookContentKind.Comic, info.ContentKind);
        Assert.Equal([2, 1], info.Samples!.Select(sample => sample.WideLines));
    }

    [Fact]
    public async Task A_page_with_pictures_over_part_of_it_says_how_much_they_cover()
    {
        using var temp = new TempFolder();
        using var pdf = new PdfService(new PdfOptions(), new ImageService());
        var pages = Enumerable.Range(0, 2).Select(_ => (CoreTestFiles.Jpeg(400, 600, new Rgba32(90, 90, 200)), 400, 600)).ToList();

        // 300x450 on US Letter: 28 % of the page, neither height nor width filled
        var info = await pdf.InspectAsync(Write(temp, "small.pdf", TestPdf.FittedScans(pages, 300, 450)), cancellationToken: Token);

        Assert.Equal(BookContentKind.Unknown, info.ContentKind);
        Assert.All(info.Samples!, sample => Assert.Equal(("UNKNOWN", 27, false, 0), (sample.Kind, sample.Pictures, sample.Fitted, sample.Letters)));
    }

    [Theory]
    [InlineData(491.25, 756, true)]
    [InlineData(560, 500, true)]
    [InlineData(300, 450, false)]
    public async Task A_scan_fitted_to_a_page_of_another_shape_is_a_comic(double drawWidth, double drawHeight, bool comic)
    {
        // Robin's "Batman vs Punisher" PDF: comic pages drawn at 491x756 pt on US Letter (77 % of the page) were "needs a look"
        using var temp = new TempFolder();
        using var pdf = new PdfService(new PdfOptions(), new ImageService());
        var pages = Enumerable.Range(0, 3).Select(i => (CoreTestFiles.Jpeg(400, 600, new Rgba32((byte)(40 * i), 90, 200)), 400, 600)).ToList();

        var info = await pdf.InspectAsync(Write(temp, "fitted.pdf", TestPdf.FittedScans(pages, drawWidth, drawHeight)), cancellationToken: Token);

        Assert.Equal(comic, info.ContentKind == BookContentKind.Comic);
    }

    [Fact]
    public async Task A_page_that_is_one_picture_with_margins_is_cut_to_the_picture_at_its_own_size()
    {
        // Robin's "Batman vs Punisher" PDF: 1000x1541 scans centered on US Letter. Rendered whole, the converted pages had white bars
        // and were enlarged to 2000 pixels; now they are the picture alone, never larger than the scan
        using var temp = new TempFolder();
        using var pdf = new PdfService(new PdfOptions(), new ImageService());
        var pages = Enumerable.Range(0, 2).Select(_ => (CoreTestFiles.Jpeg(400, 600, new Rgba32(200, 30, 30)), 400, 600)).ToList();
        var path = Write(temp, "fitted.pdf", TestPdf.FittedScans(pages, 491.25, 756));

        var info = await pdf.InspectAsync(path, cancellationToken: Token);
        using var image = await pdf.GetPageImageAsync(path, 0, 2000, PdfPriority.Interactive, Token);

        Assert.All(info.PageSizes, size => Assert.Equal((491.25f, 756f), (size.Width, size.Height)));
        Assert.False(image.IsJpeg);
        Assert.Equal((390, 600), (image.Width, image.Height));
        // no white margin left: the corners and the middle of the edges are the picture's red
        var bytesPerPixel = image.Format == PdfPixelFormat.Bgr24 ? 3 : 4;
        var pixels = image.Pixels.ToArray();
        foreach (var (x, y) in new[] { (0, 0), (image.Width - 1, 0), (0, image.Height - 1), (image.Width - 1, image.Height - 1), (0, image.Height / 2), (image.Width - 1, image.Height / 2) })
        {
            var offset = (y * image.Width + x) * bytesPerPixel;
            Assert.True(pixels[offset + 2] > 150 && pixels[offset + 1] < 100, $"pixel {x},{y} is not the picture");
        }
    }

    [Fact]
    public async Task A_full_page_picture_is_not_cut()
    {
        using var temp = new TempFolder();
        using var pdf = new PdfService(new PdfOptions(), new ImageService());
        var path = Write(temp, "small.pdf", TestPdf.FittedScans([(CoreTestFiles.Jpeg(400, 600, new Rgba32(200, 30, 30)), 400, 600)], 300, 450));

        var info = await pdf.InspectAsync(path, cancellationToken: Token);

        // a small picture on a page is a layout, not a scan with margins: the page stays whole
        Assert.Equal((612f, 792f), (info.PageSizes[0].Width, info.PageSizes[0].Height));
    }

    [Fact]
    public async Task Visible_text_over_a_full_page_picture_is_not_a_comic()
    {
        // the same pages with the text drawn visibly (a text book with a background picture) stay out of the comics
        using var temp = new TempFolder();
        using var pdf = new PdfService(new PdfOptions(), new ImageService());
        var pages = Enumerable.Range(0, 3).Select(_ => (CoreTestFiles.Jpeg(600, 900, new Rgba32(250, 250, 240)), 600, 900)).ToList();
        var visible = Encoding.Latin1.GetString(TestPdf.Scans(pages, ocrLayer: true)).Replace("BT 3 Tr", "BT 0 Tr", StringComparison.Ordinal);

        var info = await pdf.InspectAsync(Write(temp, "visible.pdf", Encoding.Latin1.GetBytes(visible)), cancellationToken: Token);

        Assert.NotEqual(BookContentKind.Comic, info.ContentKind);
    }

    [Fact]
    public async Task A_page_that_is_one_jpeg_is_passed_through_byte_for_byte()
    {
        using var temp = new TempFolder();
        var jpeg = CoreTestFiles.Jpeg(600, 900, new Rgba32(200, 30, 30));
        var path = Write(temp, "one.pdf", TestPdf.Images([(jpeg, 600, 900)]));
        using var pdf = new PdfService(new PdfOptions(), new ImageService());
        using var output = new MemoryStream();

        var passed = await pdf.WritePageJpegAsync(path, 0, 2000, 88, PdfPriority.Interactive, output, Token);

        Assert.True(passed);
        Assert.Equal(jpeg, output.ToArray());
    }

    [Fact]
    public async Task Other_pages_are_rendered_with_the_long_edge_asked_for()
    {
        using var temp = new TempFolder();
        var path = Write(temp, "text.pdf", TestPdf.Text(2));
        using var pdf = new PdfService(new PdfOptions(), new ImageService());
        using var output = new MemoryStream();

        var passed = await pdf.WritePageJpegAsync(path, 1, 1000, 80, PdfPriority.Interactive, output, Token);

        Assert.False(passed);
        output.Position = 0;
        using var image = Image.Load<Rgb24>(output);
        Assert.Equal((707, 1000), (image.Width, image.Height)); // 595 × 842 pt scaled to a 1000 px long edge
        Assert.True(image[5, 5].R > 240 && image[5, 5].G > 240, "white background");
    }

    [Fact]
    public void Page_sizes_scale_to_the_long_edge_within_the_pixel_limit()
    {
        Assert.Equal((1333, 2000), new PdfPageSize(600, 900).Scaled(2000, 100_000_000));
        Assert.Equal((2000, 1413), new PdfPageSize(842, 595).Scaled(2000, 100_000_000));
        Assert.Equal((1000, 1000), new PdfPageSize(14400, 14400).Scaled(2000, 1_000_000));
    }

    [Fact]
    public async Task An_encrypted_pdf_is_refused()
    {
        using var temp = new TempFolder();
        using var pdf = new PdfService(new PdfOptions(), new ImageService());
        await Assert.ThrowsAsync<PdfEncryptedException>(() => pdf.InspectAsync(Write(temp, "locked.pdf", TestPdf.Encrypted()), cancellationToken: Token));
    }

    [Fact]
    public async Task Garbage_and_truncated_files_fail_cleanly()
    {
        using var temp = new TempFolder();
        using var pdf = new PdfService(new PdfOptions(), new ImageService());
        var full = ComicPdf(3);

        await Assert.ThrowsAnyAsync<PdfException>(() => pdf.InspectAsync(Write(temp, "garbage.pdf", "%PDF-1.7\nthis is not a pdf"u8.ToArray()), cancellationToken: Token));
        // PDFium repairs what it can of a cut file: it either fails or finds at most the pages that are there; it never crashes
        try
        {
            var info = await pdf.InspectAsync(Write(temp, "cut.pdf", full[..(full.Length / 2)]), cancellationToken: Token);
            Assert.InRange(info.PageCount, 1, 3);
        }
        catch (PdfException)
        {
        }
        await Assert.ThrowsAsync<FileNotFoundException>(() => pdf.InspectAsync(temp.File("missing.pdf"), cancellationToken: Token));
    }

    [Fact]
    public async Task Too_many_pages_are_refused()
    {
        using var temp = new TempFolder();
        using var pdf = new PdfService(new PdfOptions { MaxPages = 100 }, new ImageService());
        var path = Write(temp, "many.pdf", TestPdf.ManyPages(150));

        var exception = await Assert.ThrowsAsync<PdfException>(() => pdf.InspectAsync(path, cancellationToken: Token));
        Assert.Contains("limit", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Thousands_of_pages_inspect_quickly()
    {
        using var temp = new TempFolder();
        using var pdf = new PdfService(new PdfOptions(), new ImageService());
        var path = Write(temp, "many.pdf", TestPdf.ManyPages(3000));
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var info = await pdf.InspectAsync(path, cancellationToken: Token);

        Assert.Equal(3000, info.PageCount);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"took {watch.Elapsed}");
    }

    [Theory]
    [InlineData(false)] // coloured shapes: a YCbCr JPEG
    [InlineData(true)] // black text on white: a grayscale JPEG
    public async Task A_rendered_page_is_encoded_to_a_jpeg_of_the_same_pixels(bool text)
    {
        using var temp = new TempFolder();
        var path = Write(temp, "page.pdf", text ? TestPdf.Text(1) : TestPdf.Vector(1, 60));
        using var images = new ImageService();
        using var pdf = new PdfService(new PdfOptions(), images);
        using var page = await pdf.GetPageImageAsync(path, 0, 1000, PdfPriority.Interactive, Token);
        Assert.False(page.IsJpeg);
        using var output = new MemoryStream();

        var details = await images.EncodeAsJpegAsync(page, 90, output, Token);

        Assert.Equal(new ImageDetails(page.Width, page.Height, "image/jpeg"), details);
        output.Position = 0;
        var info = Image.Identify(output);
        Assert.Equal(text, info.Metadata.GetJpegMetadata().ColorType == SixLabors.ImageSharp.Formats.Jpeg.JpegColorType.Luminance);
        output.Position = 0;
        using var decoded = Image.Load<Rgb24>(output);
        Assert.Equal((page.Width, page.Height), (decoded.Width, decoded.Height));
        // the rendered pixels (blue, green, red) against the decoded JPEG: a small mean difference, as any JPEG of quality 90
        var pixels = page.Pixels.ToArray();
        long difference = 0;
        decoded.ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                var row = rows.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                {
                    var i = ((y * page.Width) + x) * page.BytesPerPixel;
                    difference += Math.Abs(row[x].B - pixels[i]) + Math.Abs(row[x].G - pixels[i + 1]) + Math.Abs(row[x].R - pixels[i + 2]);
                }
            }
        });
        var mean = difference / (3.0 * page.Width * page.Height);
        Assert.True(mean < 3, $"mean difference {mean:0.00}");
    }

    [Fact]
    public void Gray_detection_allows_a_little_noise_and_stops_at_colour()
    {
        Assert.True(ImageService.IsGray([10, 10, 10, 200, 201, 202, 0, 2, 1], 3));
        Assert.False(ImageService.IsGray([10, 10, 10, 200, 201, 210], 3));
        Assert.True(ImageService.IsGray([5, 5, 5, 0, 255, 255, 255, 99], 4)); // the fourth byte (BGRx) is not looked at
        Assert.False(ImageService.IsGray([0, 0, 255, 0], 4));
    }

    [Fact]
    public async Task A_huge_page_is_rendered_at_the_long_edge_and_a_decompression_bomb_image_is_refused()
    {
        using var temp = new TempFolder();
        using var pdf = new PdfService(new PdfOptions(), new ImageService());
        var huge = Write(temp, "huge.pdf", TestPdf.HugePage(CoreTestFiles.Jpeg(1, 1)));
        var bomb = Write(temp, "bomb.pdf", TestPdf.HugeImage());

        using var page = await pdf.GetPageImageAsync(huge, 0, 800, PdfPriority.Interactive, Token);
        Assert.Equal((800, 800), (page.Width, page.Height));
        Assert.Equal(800 * 800 * page.BytesPerPixel, page.Pixels.Length);
        await Assert.ThrowsAsync<PdfRenderLimitException>(() => pdf.GetPageImageAsync(bomb, 0, 800, PdfPriority.Interactive, Token));
    }

    private static byte[] Jpeg(int width, int height, bool progressive)
    {
        using var image = new Image<Rgba32>(width, height, new Rgba32(30, 90, 160));
        using var stream = new MemoryStream();
        image.Save(stream, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 75, Progressive = progressive });
        return stream.ToArray();
    }

    [Fact]
    public void Baseline_and_progressive_jpegs_are_told_apart()
    {
        Assert.True(PdfService.IsSequentialJpeg(Jpeg(40, 30, progressive: false)));
        Assert.False(PdfService.IsSequentialJpeg(Jpeg(40, 30, progressive: true)));
        Assert.False(PdfService.IsSequentialJpeg(CoreTestFiles.Png(4, 4)));
        Assert.False(PdfService.IsSequentialJpeg([0xFF, 0xD8, 0xFF, 0xE0, 0x00]));
        Assert.False(PdfService.IsSequentialJpeg([]));
    }

    [Fact]
    public async Task A_scan_over_the_pixel_limit_is_rendered_when_PDFium_decodes_it_in_parts()
    {
        using var temp = new TempFolder();
        // scaled down: Robin's scans have 140 to 360 megapixels against a limit of 100
        using var pdf = new PdfService(new PdfOptions { MaxImagePixels = 10_000, MaxScanImagePixels = 100_000 }, new ImageService());
        var baseline = Write(temp, "baseline.pdf", TestPdf.Images([(Jpeg(200, 300, progressive: false), 200, 300)]));
        var progressive = Write(temp, "progressive.pdf", TestPdf.Images([(Jpeg(200, 300, progressive: true), 200, 300)]));
        var raw = Write(temp, "raw.pdf", TestPdf.RawGrayImage(200, 300));
        var tooLarge = Write(temp, "too-large.pdf", TestPdf.Images([(Jpeg(300, 400, progressive: false), 300, 400)]));

        // rendered at the long edge, not passed through as a JPEG over the limit
        using (var page = await pdf.GetPageImageAsync(baseline, 0, 90, PdfPriority.Bulk, Token))
        {
            Assert.False(page.IsJpeg);
            Assert.Equal((60, 90), (page.Width, page.Height));
        }
        var refused = await Assert.ThrowsAsync<PdfRenderLimitException>(() => pdf.GetPageImageAsync(progressive, 0, 90, PdfPriority.Bulk, Token));
        Assert.Contains("decoded in full", refused.Message);
        await Assert.ThrowsAsync<PdfRenderLimitException>(() => pdf.GetPageImageAsync(raw, 0, 90, PdfPriority.Bulk, Token));
        refused = await Assert.ThrowsAsync<PdfRenderLimitException>(() => pdf.GetPageImageAsync(tooLarge, 0, 90, PdfPriority.Bulk, Token));
        Assert.Contains("limit of 100000", refused.Message);
    }

    [Fact]
    public async Task Raised_limits_render_what_the_normal_ones_refuse()
    {
        using var temp = new TempFolder();
        using var pdf = new PdfService(new PdfOptions
        {
            MaxImagePixels = 10_000,
            MaxScanImagePixels = 100_000,
            RaisedImagePixels = 80_000,
            RaisedScanImagePixels = 200_000,
            RenderTimeout = TimeSpan.FromMilliseconds(1),
            BulkRenderTimeout = TimeSpan.FromMilliseconds(1),
            RaisedRenderTimeout = TimeSpan.FromMinutes(5),
        }, new ImageService());
        var raw = Write(temp, "raw.pdf", TestPdf.RawGrayImage(200, 300));
        var scan = Write(temp, "scan.pdf", TestPdf.Images([(Jpeg(300, 400, progressive: false), 300, 400)]));
        var huge = Write(temp, "huge.pdf", TestPdf.RawGrayImage(300, 400));
        var heavy = Write(temp, "heavy.pdf", TestPdf.Vector(1, 30_000));

        await Assert.ThrowsAsync<PdfRenderLimitException>(() => pdf.GetPageImageAsync(raw, 0, 90, PdfPriority.Bulk, Token));
        using (var page = await pdf.GetPageImageAsync(raw, 0, 90, PdfPriority.Bulk, Token, PdfLimits.Raised))
        {
            Assert.Equal((60, 90), (page.Width, page.Height));
        }
        using (await pdf.GetPageImageAsync(scan, 0, 90, PdfPriority.Bulk, Token, PdfLimits.Raised))
        {
        }
        // raised limits are still limits
        var refused = await Assert.ThrowsAsync<PdfRenderLimitException>(() => pdf.GetPageImageAsync(huge, 0, 90, PdfPriority.Bulk, Token, PdfLimits.Raised));
        Assert.Contains("limit of 80000", refused.Message);
        // and give the time of the raised limit
        using (await pdf.GetPageImageAsync(heavy, 0, 1000, PdfPriority.Bulk, Token, PdfLimits.Raised))
        {
        }
    }

    [Fact]
    public async Task Conversions_have_their_own_time_limit()
    {
        using var temp = new TempFolder();
        using var pdf = new PdfService(new PdfOptions { RenderTimeout = TimeSpan.FromMilliseconds(1), BulkRenderTimeout = TimeSpan.FromMinutes(5) },
            new ImageService());
        var path = Write(temp, "heavy.pdf", TestPdf.Vector(1, 30_000));

        await Assert.ThrowsAsync<PdfRenderLimitException>(() => pdf.GetPageImageAsync(path, 0, 4000, PdfPriority.Interactive, Token));
        using var page = await pdf.GetPageImageAsync(path, 0, 4000, PdfPriority.Bulk, Token);
        Assert.False(page.IsJpeg);
    }

    [Fact]
    public async Task Rendering_stops_at_the_time_limit()
    {
        using var temp = new TempFolder();
        using var pdf = new PdfService(new PdfOptions { RenderTimeout = TimeSpan.FromMilliseconds(1) }, new ImageService());
        var path = Write(temp, "heavy.pdf", TestPdf.Vector(1, 30_000));

        await Assert.ThrowsAsync<PdfRenderLimitException>(() => pdf.GetPageImageAsync(path, 0, 4000, PdfPriority.Interactive, Token));
        // the worker is still alive afterwards
        var info = await pdf.InspectAsync(path, cancellationToken: Token);
        Assert.Equal(1, info.PageCount);
    }

    [Fact]
    public async Task Too_many_page_objects_are_refused()
    {
        using var temp = new TempFolder();
        using var pdf = new PdfService(new PdfOptions { MaxPageObjects = 100 }, new ImageService());
        var path = Write(temp, "shapes.pdf", TestPdf.Vector(1, 500));

        await Assert.ThrowsAsync<PdfRenderLimitException>(() => pdf.GetPageImageAsync(path, 0, 500, PdfPriority.Interactive, Token));
    }

    [Fact]
    public async Task A_cancelled_request_is_cancelled()
    {
        using var temp = new TempFolder();
        using var pdf = new PdfService(new PdfOptions(), new ImageService());
        var path = Write(temp, "text.pdf", TestPdf.Text(1));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pdf.GetPageImageAsync(path, 0, 500, PdfPriority.Interactive, cancelled.Token));
    }

    [Fact]
    public async Task Many_concurrent_requests_of_mixed_priority_all_complete()
    {
        using var temp = new TempFolder();
        using var pdf = new PdfService(new PdfOptions(), new ImageService());
        var comic = Write(temp, "comic.pdf", ComicPdf(4));
        var text = Write(temp, "text.pdf", TestPdf.Text(4));

        var tasks = Enumerable.Range(0, 24).Select(i => pdf.GetPageImageAsync(i % 2 == 0 ? comic : text, i % 4, 600,
            (PdfPriority)(i % 3), Token)).ToList();
        var pages = await Task.WhenAll(tasks);

        Assert.All(pages, page => Assert.True(page.IsJpeg ? page.Jpeg.Length > 0 : page.Pixels.Length == page.Width * page.Height * page.BytesPerPixel));
        foreach (var page in pages)
        {
            page.Dispose();
        }
    }

    [Fact]
    public async Task While_the_server_runs_warm_bulk_renders_rest_and_readers_do_not_wait_for_it()
    {
        using var temp = new TempFolder();
        // drawn, not passed through (raw pixels), and large enough that a render and the rest after it can be measured
        var path = Write(temp, "large.pdf", TestPdf.RawGrayImage(6000, 8000));
        var pause = new BackgroundPause(new NoSettings(), TimeProvider.System, NullLogger<BackgroundPause>.Instance);
        using var pdf = new PdfService(new PdfOptions(), new ImageService(), pause);
        async Task Render(PdfPriority priority)
        {
            using var page = await pdf.GetPageImageAsync(path, 0, 2000, priority, Token);
        }
        await Render(PdfPriority.Bulk);

        pause.SetHeat(new HeatState(HeatLevels.Slow, 76, "test", 75, 85, 5, null));
        await Render(PdfPriority.Bulk);
        // rests as long as the first took, then renders itself. Measured by the service: the time a render takes from outside changes
        // with what else the machine does, so comparing two of them says nothing about the rest.
        await Render(PdfPriority.Bulk);
        var (due, taken) = pdf.LastBulkRest;
        Assert.True(due > TimeSpan.Zero, "No rest was due after a bulk render");
        Assert.True(taken >= due, $"The bulk render did not rest: {taken} of {due}");
        // a reader's page in the middle of a rest is drawn at once, before the waiting bulk one
        var second = Render(PdfPriority.Bulk);
        await Render(PdfPriority.Interactive);
        Assert.False(second.IsCompleted);
        await second;

        // cooled down: no rest, also not the one that had begun
        var third = Render(PdfPriority.Bulk);
        pause.SetHeat(new HeatState(HeatLevels.Normal, 60, "test", 75, 85, 5, null));
        await third.WaitAsync(TimeSpan.FromSeconds(30), Token);
    }

    [Fact]
    public async Task A_document_is_closed_by_the_size_of_all_images_drawn_from_it()
    {
        using var temp = new TempFolder();
        // small compared with its pixels is only a compressed image: 1000 x 1000 raw pixels are 1 MB the document keeps, not a quarter
        var path = Write(temp, "raw.pdf", TestPdf.RawGrayImage(1000, 1000));
        using var pdf = new PdfService(new PdfOptions { DocumentLoadedBytes = 1_500_000 }, new ImageService());
        for (var i = 0; i < 4; i++)
        {
            (await pdf.GetPageImageAsync(path, 0, 100, PdfPriority.Bulk, Token)).Dispose();
        }
        // closed after every second page
        Assert.Equal(2, pdf.Opened);
    }

    private sealed class NoSettings : IServerSettingRepository
    {
        public Task<string?> GetAsync(string name, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task SetAsync(string name, string? value, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    [Fact]
    public void Text_values_are_cleaned_and_bounded()
    {
        Assert.Equal("Ti tle", PdfService.CleanText("  Ti\u0000tle​ "));
        Assert.Null(PdfService.CleanText(" \u0001 "));
        Assert.Equal(500, PdfService.CleanText(new string('x', 2000))!.Length);
    }

    [Fact]
    public void The_analyzer_reads_pdfs_through_the_service()
    {
        using var temp = new TempFolder();
        using var pdf = new PdfService(new PdfOptions(), new ImageService());
        var comic = Write(temp, "comic.pdf", ComicPdf(2));
        var locked = Write(temp, "locked.pdf", TestPdf.Encrypted());
        var broken = Write(temp, "broken.pdf", "%PDF-1.7\nbroken"u8.ToArray());

        var analysis = BookAnalyzer.Analyze(comic, new BookAnalysisOptions { Pdf = pdf }, Token);
        Assert.Equal((MediaStatus.Ready, BookContentKind.Comic, 2), (analysis.Status, analysis.ContentKind, analysis.Pages.Count));
        // the page box scaled to the render size (the same aspect as a passed-through JPEG)
        Assert.Equal(("image/jpeg", 1333, 2000), (analysis.Pages[0].MediaType, analysis.Pages[0].Width, analysis.Pages[0].Height));
        Assert.Equal(MediaStatus.Unsupported, BookAnalyzer.Analyze(locked, new BookAnalysisOptions { Pdf = pdf }, Token).Status);
        Assert.Equal(MediaStatus.Error, BookAnalyzer.Analyze(broken, new BookAnalysisOptions { Pdf = pdf }, Token).Status);
    }
}
