using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using StripWolf.Server.Imaging;
using StripWolf.Server.Persistence.Sql;
using StripWolf.Server.Tests.Shared;

namespace StripWolf.Server.Tests.Core;

/// <summary>The back cover barcode reader on synthetic pages (tests/Shared/TestBarcodes.cs), and the ISBN rules</summary>
public class BarcodeTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly string Isbn13 = TestBarcodes.WithCheckDigit("978355171234");

    private static async Task<BarcodeResult?> FindAsync(byte[] page)
    {
        using var images = new ImageService();
        return await images.ReadLuminanceAsync(new MemoryStream(page), ComicBarcodes.MinLongEdge, ComicBarcodes.Find, Token);
    }

    [Theory]
    [InlineData(TestBarcodes.Position.BottomRight, 0f)]
    [InlineData(TestBarcodes.Position.BottomLeft, 2.5f)]
    [InlineData(TestBarcodes.Position.TopLeft, -2f)]
    [InlineData(TestBarcodes.Position.Middle, 180f)]
    [InlineData(TestBarcodes.Position.BottomCenter, 90f)]
    [InlineData(TestBarcodes.Position.TopLeft, -90f)]
    public async Task Finds_an_isbn_barcode_anywhere_on_the_page(TestBarcodes.Position position, float degrees)
    {
        var result = await FindAsync(TestBarcodes.BackCover(Isbn13, 1600, 2400, moduleWidth: 4, position, degrees));

        Assert.NotNull(result);
        Assert.Equal(Isbn13, result.Code);
        Assert.Equal(Isbn13, result.Isbn);
    }

    [Fact]
    public async Task Finds_a_barcode_on_a_noisy_jpeg_at_300_and_600_dpi()
    {
        // 2480 × 3508 (A4 at 300 dpi) is searched at full size: halving would leave 2 px modules, too few once their edges fall
        // between pixels; 4960 × 7016 (600 dpi) is halved and keeps 4 px
        Assert.Equal(Isbn13, (await FindAsync(TestBarcodes.BackCover(Isbn13, 2480, 3508, moduleWidth: 4, quality: 60, noise: 20, seed: 7)))?.Isbn);
        Assert.Equal(Isbn13, (await FindAsync(TestBarcodes.BackCover(Isbn13, 4960, 7016, moduleWidth: 8, quality: 70, noise: 10, seed: 3)))?.Isbn);
    }

    [Fact]
    public async Task Finds_the_barcode_of_a_digital_album_of_2560_by_3600()
    {
        // Fixtures/large-page-barcode.jpg: the back cover of a real digital album (2560 x 3600, everything but its barcode label
        // blanked): about 3 px per module, searched at full size. Halved to 1800 (as reader versions up to 3 did) it takes the
        // decoder of version 6 to read it.
        using var images = new ImageService();
        var page = await File.ReadAllBytesAsync(CoreTestFiles.Fixture("large-page-barcode.jpg"), Token);
        var size = await images.ReadLuminanceAsync(new MemoryStream(page), ComicBarcodes.MinLongEdge, image => (image.Width, image.Height), Token);
        Assert.Equal((2560, 3600), size);
        Assert.Equal("9783868695021", (await images.ReadLuminanceAsync(new MemoryStream(page), ComicBarcodes.MinLongEdge, ComicBarcodes.Find, Token))?.Isbn);
        Assert.Equal("9783868695021", (await images.ReadLuminanceAsync(new MemoryStream(page), BarcodePages.MinLongEdgeBefore, ComicBarcodes.Find, Token))?.Isbn);
    }

    [Fact]
    public void Finds_a_small_barcode_on_a_low_resolution_scan()
    {
        // Fixtures/small-barcode.png: the barcode label of a real album's back cover, scanned at 1517 × 1600: 1.6 to 1.7 px per
        // module, the thin bars come out grey. Searched alone, and on a page of that size with a light picture-like background.
        using var label = Image.Load<L8>(CoreTestFiles.Fixture("small-barcode.png"));
        const string code = "9789069693453";

        Assert.Equal(code, ComicBarcodes.Find(Luminance(label))?.Isbn);

        using var page = new Image<L8>(1517, 1600);
        page.ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                var row = rows.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                {
                    row[x] = new L8((byte)(150 + 60 * Math.Sin(x / 180.0) * Math.Cos(y / 230.0) + 40.0 * x / row.Length));
                }
            }
        });
        page.Mutate(context => context.DrawImage(label, new Point(124, 1436), 1f));
        Assert.Equal(code, ComicBarcodes.Find(Luminance(page))?.Isbn);
    }

    [Theory]
    // Fixtures/front-cover-upc.png: the UPC box of a US comic's front cover (lower left corner, printed sideways, the add-on is the
    // issue); Fixtures/indicia-upc.png: the UPC on the indicia page (page 3) of another one. Both cut from 1024 px wide screenshots.
    [InlineData("front-cover-upc.png", "0759606042029", "00111", 1024, 1573, 10, 1268)]
    [InlineData("indicia-upc.png", "0709853074021", "00421", 977, 1525, 30, 1380)]
    public void Reads_a_us_comics_upc_with_its_issue_add_on(string fixture, string code, string addOn, int width, int height, int left, int top)
    {
        using var label = Image.Load<L8>(CoreTestFiles.Fixture(fixture));

        var alone = ComicBarcodes.Find(Luminance(label));
        Assert.NotNull(alone);
        Assert.Equal(code, alone.Code);
        Assert.Null(alone.Isbn);
        Assert.Equal(addOn, alone.AddOn);
        Assert.Equal(code + " " + addOn, alone.Stored);
        // stored with the add-on, the UPC names one issue: a duplicate key (a UPC alone is the whole series)
        Assert.Equal(code + "+" + addOn, Gtin.DuplicateKey(alone.Stored));
        Assert.Null(Gtin.DuplicateKey(alone.Code));

        // where it was on its page, with a picture-like background around it
        using var page = new Image<L8>(width, height);
        page.ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                var row = rows.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                {
                    row[x] = new L8((byte)(140 + 60 * Math.Sin(x / 70.0) * Math.Cos(y / 90.0) + 40.0 * x / row.Length));
                }
            }
        });
        page.Mutate(context => context.DrawImage(label, new Point(left, top), 1f));
        var found = ComicBarcodes.Find(Luminance(page));
        Assert.Equal(code, found?.Code);
        Assert.Equal(addOn, found?.AddOn);
    }

    [Fact]
    public void Reads_bars_the_scan_made_thinner()
    {
        // Fixtures/thin-bars-upc.png: the UPC of Echo 11's back cover, sideways at the page's edge: the bars are about 1.8 px wide, the
        // gaps between them 2.9 (reader versions up to 5 missed it)
        using var label = Image.Load<L8>(CoreTestFiles.Fixture("thin-bars-upc.png"));
        Assert.Equal("0893171002122", ComicBarcodes.Find(Luminance(label))?.Stored);
        Assert.Equal("0893171002122", ComicBarcodes.Find(OcrTests.OnPage("thin-bars-upc.png", 1280, 1935, 1168, 1626))?.Stored);
    }

    [Fact]
    public void A_page_of_any_width_is_read_to_its_last_pixel()
    {
        // rows are read 16 pixels at a time: the barcode at the right edge, on pages of 16 widths in a row
        using var label = Image.Load<L8>(CoreTestFiles.Fixture("small-barcode.png"));
        for (var width = 1000; width < 1016; width++)
        {
            using var page = new Image<L8>(width, 400, new L8(230));
            page.Mutate(context => context.DrawImage(label, new Point(width - label.Width, 100), 1f));
            Assert.Equal("9789069693453", ComicBarcodes.Find(Luminance(page))?.Isbn);
        }
    }

    [Fact]
    public void A_barcode_with_broken_bars_is_seen_but_not_read()
    {
        // Fixtures/broken-upc.png: the UPC of Echo 03's front cover, sideways: two of its 59 bars and gaps are missing in the scan
        var page = OcrTests.OnPage("broken-upc.png", 1280, 2006, 8, 1524);
        Assert.Null(ComicBarcodes.Find(page));
        var box = BarcodeBox.Find(page);
        Assert.True(box is { Sideways: true, Length: > 220 and < 330, Left: < 60, Top: > 1500 }, box.ToString());
        // pictures, panels and text are none
        Assert.Null(BarcodeBox.Find(OcrTests.Panels(800, 1120)));
        Assert.Null(BarcodeBox.Find(OcrTests.Load(OcrTests.ImprintFixture(), 1600)));
    }

    [Fact]
    public async Task An_isbn_barcode_without_add_on_has_none()
    {
        var result = await FindAsync(TestBarcodes.BackCover(Isbn13));

        Assert.Null(result?.AddOn);
        Assert.Equal(Isbn13, result?.Stored);
    }

    private static LuminanceImage Luminance(Image<L8> image)
    {
        var pixels = new byte[image.Width * image.Height];
        image.CopyPixelDataTo(pixels);
        return new LuminanceImage(pixels, image.Width, image.Height);
    }

    [Fact]
    public async Task Another_gtin_is_read_but_is_not_an_isbn()
    {
        var ean = TestBarcodes.WithCheckDigit("400638133393");

        var result = await FindAsync(TestBarcodes.BackCover(ean));

        Assert.NotNull(result);
        Assert.Equal(ean, result.Code);
        Assert.Null(result.Isbn);
    }

    [Fact]
    public async Task A_barcode_with_a_wrong_check_digit_is_rejected()
    {
        var wrong = Isbn13[..12] + (char)('0' + (Isbn13[12] - '0' + 1) % 10);

        Assert.Null(await FindAsync(TestBarcodes.BackCover(wrong)));
    }

    [Fact]
    public async Task A_page_without_a_barcode_has_none()
    {
        Assert.Null(await FindAsync(TestBarcodes.BackCover(null, noise: 24)));
        Assert.Null(await FindAsync(CoreTestFiles.Png(800, 1200)));
    }

    [Fact]
    public void Searching_a_page_does_not_copy_it()
    {
        // a page without a barcode takes every pass, the turned one included; the page is 6 MB, so a copy (on the large object
        // heap, once per book) would show
        const int width = 1988, height = 3056;
        var page = new byte[width * height];
        for (var i = 0; i < page.Length; i++)
        {
            page[i] = (byte)(i % width * 255 / width);
        }
        ComicBarcodes.Find(new LuminanceImage(page, width, height));

        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Null(ComicBarcodes.Find(new LuminanceImage(page, width, height)));
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 128 * 1024, $"{allocated} bytes allocated for a page of {page.Length}");
    }

    [Fact]
    public void Rendered_bgr_pixels_are_searched_too()
    {
        using var page = Image.Load<Bgr24>(TestBarcodes.BackCover(Isbn13, 1000, 1500, moduleWidth: 3));
        var pixels = new byte[page.Width * page.Height * 3];
        page.CopyPixelDataTo(pixels);

        Assert.Equal(Isbn13, ComicBarcodes.FindInPixels(pixels, page.Width, page.Height, 3)?.Isbn);
        Assert.Null(ComicBarcodes.FindInPixels(pixels.AsSpan(0, 100), page.Width, page.Height, 3));
    }

    [Fact]
    public async Task Luminance_is_reduced_by_halves_while_the_long_edge_stays_long_enough()
    {
        using var images = new ImageService();
        var size = await images.ReadLuminanceAsync(new MemoryStream(CoreTestFiles.Jpeg(1600, 3200)), 1400, image => (image.Width, image.Height), Token);
        // the JPEG with the scaled IDCT
        Assert.Equal((800, 1600), size);
        size = await images.ReadLuminanceAsync(new MemoryStream(CoreTestFiles.Png(1000, 2000)), 1400, image => (image.Width, image.Height), Token);
        Assert.Equal((1000, 2000), size);
        size = await images.ReadLuminanceAsync(new MemoryStream(CoreTestFiles.Png(3000, 6000)), 1400, image => (image.Width, image.Height), Token);
        Assert.Equal((750, 1500), size);

        Assert.Equal(1, ImageService.HalvingDivisor(3508, ComicBarcodes.MinLongEdge));
        Assert.Equal(2, ImageService.HalvingDivisor(7016, ComicBarcodes.MinLongEdge));
        Assert.Equal(8, ImageService.HalvingDivisor(100_000, ComicBarcodes.MinLongEdge));
        // a digital album of 2560 x 3600 keeps its size (reader version 4; halved to 1800 its small barcode was lost)
        Assert.Equal(1, ImageService.HalvingDivisor(3600, ComicBarcodes.MinLongEdge));
        // the pages the larger limit reads at another size are exactly those a book is searched again for
        for (var longEdge = 1; longEdge < 30_000; longEdge++)
        {
            var changed = ImageService.HalvingDivisor(longEdge, BarcodePages.MinLongEdgeBefore) != ImageService.HalvingDivisor(longEdge, BarcodePages.MinLongEdge);
            Assert.True(changed == BarcodePages.IsReadLarger(longEdge), $"long edge {longEdge}");
        }
        Assert.True(BarcodePages.BackCoverDone(BarcodePages.BackCoverOnlyVersion, BarcodePages.AddedPagesVersion, 1600));
        Assert.False(BarcodePages.BackCoverDone(BarcodePages.BackCoverOnlyVersion, BarcodePages.AddedPagesVersion, 3600));
        Assert.False(BarcodePages.BackCoverDone(BarcodePages.LargePagesVersion, BarcodePages.AddedPagesVersion, 1600));
    }

    [Theory]
    [InlineData("0-306-40615-2", "9780306406157")]
    [InlineData("0306406152", "9780306406157")]
    [InlineData("0-306-40615-3", null)]
    [InlineData("9780306406157", "9780306406157")]
    [InlineData("4006381333931", null)] // a GTIN, not an ISBN
    [InlineData("", null)]
    public void Isbns_are_normalized_to_isbn_13(string input, string? expected)
    {
        Assert.Equal(expected, Isbn.Normalize(input));
    }

    [Fact]
    public void Ean_13_check_digits()
    {
        Assert.True(Isbn.IsValidEan13("4006381333931"));
        Assert.False(Isbn.IsValidEan13("4006381333932"));
        Assert.True(Isbn.IsIsbn13("9780306406157"));
        Assert.False(Isbn.IsIsbn13("4006381333931"));
        Assert.Equal(Isbn.Ean13CheckDigit("978030640615"), TestBarcodes.CheckDigit("978030640615"));
    }

    [Theory]
    [InlineData("978-0-306-40615-7", "9780306406157")]
    [InlineData("0-306-40615-2", "9780306406157")]
    [InlineData("0 306 40615 2", "9780306406157")]
    [InlineData("9780306406157", null)] // one term already
    [InlineData("0-306-40615-3", null)]
    [InlineData("spider-man 2", null)]
    public void A_typed_isbn_becomes_one_search_term(string text, string? term)
    {
        Assert.Equal(term, FullText.IsbnTerm(text));
        if (term is not null)
        {
            Assert.Equal($"\"{term}\"*", FullText.ToMatchQuery(text));
        }
    }
}
