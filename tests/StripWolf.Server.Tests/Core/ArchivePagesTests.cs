using StripWolf.Archives;
using StripWolf.Server.Files.Analysis;

namespace StripWolf.Server.Tests.Core;

/// <summary>The pages of a server's book read from its archive by a program without a page reader of its own (<see cref="ArchivePages"/>, the app)</summary>
public class ArchivePagesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Tools : ISearchTools
    {
        public List<string> Details { get; } = [];

        public int BarcodeVersion => 1;

        public int BarcodeLongEdge => 1000;

        public BarcodeResult? FindBarcode(LuminanceImage page) => null;

        public BarcodeResult? FindBarcode(ReadOnlySpan<byte> pixels, int width, int height, int bytesPerPixel) => null;

        public Task<T> ReadGreyAsync<T>(Stream encoded, int minLongEdge, Func<LuminanceImage, T> work, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<T> RunAsync<T>(Func<T> work, CancellationToken cancellationToken) => Task.Run(work, cancellationToken);

        public Task<T> RecognizeAsync<T>(Func<T> work, CancellationToken cancellationToken) => Task.Run(work, cancellationToken);

        public void LogDetail(string message) => Details.Add(message);
    }

    /// <summary>The book as the server lends it: its pages without the names, as the server knows most of them only by checksum</summary>
    private static HelperBook Book(string path, bool named) => new("book", "library", true, true, new HelperFile(path, 0, default), null, "", false,
        [.. BookAnalyzer.Analyze(path, cancellationToken: Ct).Pages.Select(page => new HelperBookPage(page.Number, named ? page.FileName : "", page.MediaType, page.Width, page.Height, page.Size, Crc32: page.Crc32))],
        null, null, false);

    [Theory]
    [InlineData("comic.cbr", false)]
    [InlineData("comic.cb7", false)]
    [InlineData("comic_solid.cbr", false)]
    [InlineData("comic_solid.cb7", false)]
    [InlineData("comic_solid.cbr", true)]
    public async Task Every_page_is_the_one_of_the_server(string fixture, bool named)
    {
        var path = CoreTestFiles.Fixture(fixture);
        var tools = new Tools();
        var opened = 0;
        // page 3 is asked for without having been announced
        await using var pages = new ArchivePages(() =>
        {
            opened++;
            return ComicArchive.Open(path);
        }, Book(path, named), false, [4, 1, 2], () => new MemoryStream(), tools);
        using var archive = ComicArchive.Open(path);

        foreach (var (number, name) in new[] { (4, "page10.jpg"), (1, "page1.jpg"), (3, "page3-4.jpg"), (2, "page2.png") })
        {
            using var page = await pages.ReadAsync(number, 1000, Ct);
            using var expected = new MemoryStream();
            using (var entry = archive.OpenEntry(archive.FindEntry(name)!))
            {
                await entry.CopyToAsync(expected, Ct);
            }
            using var read = new MemoryStream();
            await page.Encoded!.CopyToAsync(read, Ct);
            Assert.Equal(expected.ToArray(), read.ToArray());
        }
        Assert.Equal(1, opened);
        Assert.Empty(tools.Details);
    }

    [Fact]
    public async Task A_page_that_is_not_in_the_file_fails()
    {
        var path = CoreTestFiles.Fixture("comic_solid.cbr");
        var book = Book(path, named: true);
        book.Pages[1] = book.Pages[1] with { FileName = "other.png" };
        await using var pages = new ArchivePages(() => ComicArchive.Open(path), book, false, [1, 2], () => new MemoryStream(), new Tools());

        await Assert.ThrowsAsync<InvalidDataException>(() => pages.ReadAsync(2, 1000, Ct));
        using var first = await pages.ReadAsync(1, 1000, Ct);
        Assert.True(first.Encoded!.Length > 0);
    }

    [Fact]
    public async Task The_pages_of_a_cbz_the_server_made_are_named_by_their_number()
    {
        using var temp = new TempFolder();
        var path = temp.File("converted.cbz");
        var names = new[] { ConversionService.PageEntryName(1, "image/jpeg"), PdfPages.PdfEntryName(2), ConversionService.PageEntryName(3, "image/png") };
        CoreTestFiles.WriteZip(path, [(names[2], [3]), (names[0], [1]), ("ComicInfo.xml", [9]), (names[1], [2])]);
        var book = new HelperBook("book", "library", true, true, new HelperFile("/comics/a.pdf", 0, default), null, "application/pdf", false,
            [new(1, "", "", null, null, null), new(2, "", "", null, null, null), new(3, "", "", null, null, null)], null, null, false);
        await using var pages = new ArchivePages(() => ComicArchive.Open(path), book, true, [1], () => new MemoryStream(), new Tools());

        for (var number = 1; number <= 3; number++)
        {
            using var page = await pages.ReadAsync(number, 1000, Ct);
            Assert.Equal(number, page.Encoded!.ReadByte());
        }
    }
}
