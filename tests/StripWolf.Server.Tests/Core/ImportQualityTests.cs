using StripWolf.Archives;
using StripWolf.Formats.Quality;
using StripWolf.Server.Domain;

namespace StripWolf.Server.Tests.Core;

/// <summary>Comparing an imported file with the library's copy (docs/imports.md, "Better copies")</summary>
public sealed class ImportQualityTests
{
    private static BookQuality Book(int pages, int width, int height, long bytesPerPage = 500_000, string mediaType = "image/jpeg") =>
        ImportQuality.Measure([.. Enumerable.Range(0, pages).Select(_ => ((int?)width, (int?)height, bytesPerPage, (string?)mediaType))], pages * bytesPerPage);

    [Fact]
    public void The_median_page_counts_not_a_large_cover_or_a_tiny_credit_page()
    {
        var quality = ImportQuality.Measure(
        [
            (4000, 6000, 3_000_000, "image/jpeg"),
            (1600, 2400, 800_000, "image/jpeg"),
            (1600, 2400, 800_000, "image/jpeg"),
            (1600, 2400, 800_000, "image/jpeg"),
            (200, 100, 10_000, "image/png"),
        ], 6_000_000);

        Assert.Equal((1600, 2400), (quality.Width, quality.Height));
        Assert.Equal(5, quality.Pages);
        Assert.Equal("image/jpeg", quality.MediaType);
        Assert.Equal((3_000_000 + (3 * 800_000) + 10_000) / 5, quality.BytesPerPage);
    }

    [Fact]
    public void Page_sizes_of_fewer_than_half_the_pages_are_not_enough()
    {
        var quality = ImportQuality.Measure([(1600, 2400, 1, "image/jpeg"), (null, null, 1, "image/jpeg"), (null, null, 1, "image/jpeg")], 3);

        Assert.Equal(0, quality.Pixels);
        Assert.Equal(ImportQualityReasons.NoSizes, ImportQuality.Compare(quality, Book(3, 800, 1200), pdf: false).Reason);
    }

    [Theory]
    [InlineData(48, 1988, 2900, 48, 1280, 1868, "BETTER", "HIGHER_RESOLUTION")]
    // a scanner credit page less is fine, three pages less is not
    [InlineData(47, 1988, 2900, 48, 1280, 1868, "BETTER", "HIGHER_RESOLUTION")]
    [InlineData(45, 1988, 2900, 48, 1280, 1868, "WORSE", "FEWER_PAGES")]
    [InlineData(48, 1280, 1868, 48, 1988, 2900, "WORSE", "LOWER_RESOLUTION")]
    // 10 % wider and taller is not enough to count
    [InlineData(48, 1400, 2040, 48, 1280, 1868, "SAME", "SAME_QUALITY")]
    public void Resolution_decides_first(int importPages, int importWidth, int importHeight, int libraryPages, int libraryWidth, int libraryHeight, string verdict,
        string reason)
    {
        var result = ImportQuality.Compare(Book(importPages, importWidth, importHeight), Book(libraryPages, libraryWidth, libraryHeight), pdf: false);

        Assert.Equal((verdict, reason), (result.Verdict, result.Reason));
    }

    [Fact]
    public void At_the_same_resolution_less_compression_of_the_same_image_type_is_better()
    {
        Assert.Equal(ImportQualityReasons.LessCompressed,
            ImportQuality.Compare(Book(40, 1600, 2400, 900_000), Book(40, 1600, 2400, 400_000), pdf: false).Reason);
        Assert.Equal(ImportQualityReasons.MoreCompressed,
            ImportQuality.Compare(Book(40, 1600, 2400, 400_000), Book(40, 1600, 2400, 900_000), pdf: false).Reason);
        // a PNG is larger than a JPEG without being better
        Assert.Equal(ImportQualityVerdicts.Same,
            ImportQuality.Compare(Book(40, 1600, 2400, 3_000_000, "image/png"), Book(40, 1600, 2400, 400_000), pdf: false).Verdict);
    }

    [Fact]
    public void A_pdf_or_an_unmeasured_book_is_not_compared()
    {
        Assert.Equal(ImportQualityReasons.Pdf, ImportQuality.Compare(Book(40, 3000, 4000), Book(40, 800, 1200), pdf: true).Reason);
        Assert.Equal(ImportQualityVerdicts.Unknown, ImportQuality.Compare(Book(40, 3000, 4000), null, pdf: false).Verdict);
    }

    [Fact]
    public void An_archive_is_measured_from_its_page_headers_and_compared_with_the_package_rules()
    {
        using var temp = new TempFolder();
        CoreTestFiles.WriteZip(temp.File("small.cbz"), [("1.jpg", CoreTestFiles.Jpeg(300, 450)), ("2.jpg", CoreTestFiles.Jpeg(300, 450)),
            ("3.jpg", CoreTestFiles.Jpeg(300, 450)), ("ComicInfo.xml", "<ComicInfo/>"u8.ToArray()), ("__MACOSX/._1.jpg", [1, 2, 3])]);
        CoreTestFiles.WriteZip(temp.File("large.cbz"), [("1.jpg", CoreTestFiles.Jpeg(600, 900)), ("2.jpg", CoreTestFiles.Jpeg(600, 900)),
            ("3.jpg", CoreTestFiles.Jpeg(600, 900))]);

        var small = ArchiveQuality.Measure(temp.File("small.cbz"), cancellationToken: TestContext.Current.CancellationToken);
        var large = ArchiveQuality.Measure(temp.File("large.cbz"), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal((3, 300, 450, "image/jpeg"), (small.Pages, small.Width, small.Height, small.MediaType));
        Assert.Equal(new FileInfo(temp.File("small.cbz")).Length, small.FileSize);
        var result = CopyQuality.Compare(large, small, pdf: false);
        Assert.Equal((CopyQualityVerdicts.Better, CopyQualityReasons.HigherResolution), (result.Verdict, result.Reason));
        // the server's import rules are the package's
        Assert.Equal(result.Verdict, ImportQuality.Compare(large, small, pdf: false).Verdict);
        File.WriteAllBytes(temp.File("book.pdf"), "%PDF-1.7\n%%EOF\n"u8.ToArray());
        Assert.Throws<NotSupportedException>(() => ArchiveQuality.Measure(temp.File("book.pdf"), cancellationToken: TestContext.Current.CancellationToken));
    }
}
