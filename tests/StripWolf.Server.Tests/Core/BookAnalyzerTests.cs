using System.Text;
using StripWolf.Server.Application.ComicFiles;
using StripWolf.Server.Files.Analysis;
using StripWolf.Server.Domain.Formats;

namespace StripWolf.Server.Tests.Core;

public class BookAnalyzerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void Analyzes_a_cbz_with_comicinfo_and_junk()
    {
        using var temp = new TempFolder();
        var path = temp.File("book.cbz");
        CoreTestFiles.WriteSampleCbz(path);

        var analysis = BookAnalyzer.Analyze(path, cancellationToken: Token);

        Assert.Equal(MediaStatus.Ready, analysis.Status);
        Assert.Equal("READY", analysis.Status.ToKomgaName());
        Assert.Null(analysis.Comment);
        Assert.Equal(BookFormat.Cbz, analysis.Format);
        Assert.Equal("application/zip", analysis.MediaType);
        Assert.Equal(["page1.jpg", "page2.png", "page3-4.jpg", "page10.jpg"], analysis.Pages.Select(p => p.FileName));
        Assert.Equal([1, 2, 3, 4], analysis.Pages.Select(p => p.Number));
        Assert.Equal(["image/jpeg", "image/png", "image/jpeg", "image/jpeg"], analysis.Pages.Select(p => p.MediaType));
        Assert.Equal([30, 30, 60, 30], analysis.Pages.Select(p => p.Width));
        Assert.Equal([45, 45, 45, 45], analysis.Pages.Select(p => p.Height));
        Assert.All(analysis.Pages, p => Assert.True(p.Size > 0));

        Assert.Equal("meta/ComicInfo.xml", analysis.ComicInfoEntryName);
        Assert.Equal("The Wolf Strip", analysis.ComicInfo?.Title);
        Assert.Equal(["meta/ComicInfo.xml", "notes.txt", "Thumbs.db"], analysis.Files.Select(f => f.FileName));
    }

    [Fact]
    public void Dimensions_are_optional()
    {
        using var temp = new TempFolder();
        var path = temp.File("book.cbz");
        CoreTestFiles.WriteSampleCbz(path);

        var analysis = BookAnalyzer.Analyze(path, new BookAnalysisOptions { AnalyzeDimensions = false }, Token);

        Assert.Equal(4, analysis.Pages.Count);
        Assert.All(analysis.Pages, p => Assert.Null(p.Width));
        Assert.Equal("image/png", analysis.Pages[1].MediaType);
    }

    [Theory]
    [InlineData(100)] // header in the first 16 KiB
    [InlineData(30_000)] // header in the first 64 KiB
    [InlineData(100_000)] // header beyond 64 KiB: the whole entry is read
    public void Dimensions_are_found_behind_large_metadata_segments(int commentBytes)
    {
        using var temp = new TempFolder();
        var path = temp.File("book.cbz");
        var jpeg = CoreTestFiles.Jpeg(120, 180);
        // JPEG comment segments (at most 65 533 bytes each) right after SOI push the frame header back
        var padded = new MemoryStream();
        padded.Write(jpeg, 0, 2);
        for (var left = commentBytes; left > 0; left -= 60_000)
        {
            var size = Math.Min(left, 60_000);
            padded.Write([0xFF, 0xFE, (byte)((size + 2) >> 8), (byte)((size + 2) & 0xFF)]);
            padded.Write(new byte[size]);
        }
        padded.Write(jpeg, 2, jpeg.Length - 2);
        CoreTestFiles.WriteZip(path, [("p1.jpg", padded.ToArray())]);

        var analysis = BookAnalyzer.Analyze(path, cancellationToken: Token);

        var page = Assert.Single(analysis.Pages);
        Assert.Equal(("image/jpeg", 120, 180), (page.MediaType, page.Width, page.Height));
    }

    [Theory]
    [InlineData("comic.cbr", "application/x-rar-compressed; version=5")]
    [InlineData("comic_solid.cbr", "application/x-rar-compressed; version=5")]
    [InlineData("comic.cb7", "application/x-7z-compressed")]
    [InlineData("comic_solid.cb7", "application/x-7z-compressed")]
    public void Analyzes_rar_and_7z(string fixture, string mediaType)
    {
        var analysis = BookAnalyzer.Analyze(CoreTestFiles.Fixture(fixture), cancellationToken: Token);

        Assert.Equal(MediaStatus.Ready, analysis.Status);
        Assert.Equal(mediaType, analysis.MediaType);
        Assert.Equal(["page1.jpg", "page2.png", "page3-4.jpg", "page10.jpg"], analysis.Pages.Select(p => p.FileName));
        Assert.Equal([300, 300, 600, 300], analysis.Pages.Select(p => p.Width));
        Assert.Equal([450, 450, 450, 450], analysis.Pages.Select(p => p.Height));
        Assert.Equal("StripWolf Test Series", analysis.ComicInfo?.Series);
    }

    [Fact]
    public void Analyzes_a_tar()
    {
        using var temp = new TempFolder();
        var path = temp.File("book.cbt");
        CoreTestFiles.WriteTar(path, [("p2.jpg", CoreTestFiles.Jpeg(8, 9)), ("ComicInfo.xml", Encoding.UTF8.GetBytes("<ComicInfo><Title>Tar</Title></ComicInfo>")), ("p1.png", CoreTestFiles.Png(4, 5))]);

        var analysis = BookAnalyzer.Analyze(path, cancellationToken: Token);

        Assert.Equal(MediaStatus.Ready, analysis.Status);
        Assert.Equal("application/x-tar", analysis.MediaType);
        Assert.Equal(["p1.png", "p2.jpg"], analysis.Pages.Select(p => p.FileName));
        Assert.Equal("Tar", analysis.ComicInfo?.Title);
    }

    [Fact]
    public void Encrypted_archives_are_unsupported()
    {
        var analysis = BookAnalyzer.Analyze(CoreTestFiles.Fixture("rar4-encrypted.rar"), cancellationToken: Token);

        Assert.Equal(MediaStatus.Unsupported, analysis.Status);
        Assert.Equal(MediaComments.Encrypted, analysis.Comment);
        Assert.Equal("application/x-rar-compressed; version=4", analysis.MediaType);
    }

    [Fact]
    public void Without_pdfium_a_pdf_is_unsupported_and_an_epub_without_package_is_an_error()
    {
        using var temp = new TempFolder();
        var pdf = temp.File("book.pdf");
        File.WriteAllText(pdf, "%PDF-1.4\n%%EOF\n");
        var epub = temp.File("book.epub");
        CoreTestFiles.WriteZip(epub, [("mimetype", Encoding.ASCII.GetBytes("application/epub+zip")), ("META-INF/container.xml", [])],
            System.IO.Compression.CompressionLevel.NoCompression);

        var pdfAnalysis = BookAnalyzer.Analyze(pdf, cancellationToken: Token);
        var epubAnalysis = BookAnalyzer.Analyze(epub, cancellationToken: Token);

        Assert.Equal((MediaStatus.Unsupported, "application/pdf", BookFormat.Pdf), (pdfAnalysis.Status, pdfAnalysis.MediaType, pdfAnalysis.Format));
        Assert.Equal((MediaStatus.Error, "application/epub+zip", BookFormat.Epub), (epubAnalysis.Status, epubAnalysis.MediaType, epubAnalysis.Format));
        Assert.Empty(pdfAnalysis.Pages);
        Assert.Equal(MediaComments.UnsupportedMediaType, pdfAnalysis.Comment);
    }

    [Fact]
    public void An_epub_with_the_mimetype_not_first_is_still_an_epub_but_a_plain_zip_named_epub_is_an_error()
    {
        using var temp = new TempFolder();
        var sloppy = temp.File("sloppy.epub");
        CoreTestFiles.WriteZip(sloppy, [("META-INF/container.xml", []), ("mimetype", Encoding.ASCII.GetBytes("application/epub+zip"))]);
        var fake = temp.File("fake.epub");
        CoreTestFiles.WriteZip(fake, [("page.jpg", CoreTestFiles.Jpeg(2, 2))]);

        Assert.Equal(BookFormat.Epub, BookAnalyzer.Analyze(sloppy, cancellationToken: Token).Format);
        var fakeAnalysis = BookAnalyzer.Analyze(fake, cancellationToken: Token);
        Assert.Equal(MediaStatus.Error, fakeAnalysis.Status);
        Assert.Equal(MediaComments.EpubWrongMediaType, fakeAnalysis.Comment);
    }

    [Fact]
    public void Unknown_missing_and_empty_files()
    {
        using var temp = new TempFolder();
        var text = temp.File("notes.cbz");
        File.WriteAllText(text, "just text");
        var empty = temp.File("empty.cbz");
        CoreTestFiles.WriteZip(empty, [("readme.txt", "x"u8.ToArray())]);

        var unknown = BookAnalyzer.Analyze(text, cancellationToken: Token);
        Assert.Equal((MediaStatus.Unsupported, MediaComments.UnsupportedMediaType, BookFormats.UnknownMediaType), (unknown.Status, unknown.Comment, unknown.MediaType));

        var missing = BookAnalyzer.Analyze(temp.File("missing.cbz"), cancellationToken: Token);
        Assert.Equal((MediaStatus.Error, MediaComments.FileNotFound), (missing.Status, missing.Comment));

        var noPages = BookAnalyzer.Analyze(empty, cancellationToken: Token);
        Assert.Equal((MediaStatus.Error, MediaComments.NoPages), (noPages.Status, noPages.Comment));
    }

    [Fact]
    public void Damaged_archive_is_an_error()
    {
        using var temp = new TempFolder();
        var path = temp.File("broken.cbz");
        File.WriteAllBytes(path, [.. "PK\x03\x04"u8, .. new byte[100]]);

        var analysis = BookAnalyzer.Analyze(path, cancellationToken: Token);

        Assert.Equal(MediaStatus.Error, analysis.Status);
        Assert.Equal(MediaComments.EntriesError, analysis.Comment);
    }

    [Fact]
    public void Bomb_guards_are_reported()
    {
        using var temp = new TempFolder();
        var many = temp.File("many.cbz");
        CoreTestFiles.WriteZip(many, Enumerable.Range(0, 50).Select(i => ($"{i}.jpg", CoreTestFiles.Jpeg(2, 2))));
        var big = temp.File("big.cbz");
        CoreTestFiles.WriteZip(big, [("1.jpg", CoreTestFiles.Jpeg(2, 2)), ("2.png", new byte[5000])]);

        var tooMany = BookAnalyzer.Analyze(many, new BookAnalysisOptions { Limits = new ArchiveLimits { MaxEntries = 10 } }, Token);
        Assert.Equal((MediaStatus.Error, MediaComments.EntriesError), (tooMany.Status, tooMany.Comment));

        var tooBig = BookAnalyzer.Analyze(big, new BookAnalysisOptions { Limits = new ArchiveLimits { MaxEntrySize = 2000 } }, Token);
        Assert.Equal(MediaStatus.Ready, tooBig.Status);
        Assert.Equal(["1.jpg"], tooBig.Pages.Select(p => p.FileName));
        Assert.Equal("ERR_1007 [2.png]", tooBig.Comment);
        Assert.Equal("Pages that could not be read: 2.png (5,000 bytes, over the page limit of 2,000)", tooBig.Detail);
    }

    [Fact]
    public void Images_without_extension_are_sniffed_and_fake_images_reported()
    {
        using var temp = new TempFolder();
        var path = temp.File("odd.cbz");
        CoreTestFiles.WriteZip(path, [("001", CoreTestFiles.Png(3, 3)), ("002.jpg", "not really"u8.ToArray()), ("LICENSE", "text"u8.ToArray())]);

        var analysis = BookAnalyzer.Analyze(path, cancellationToken: Token);

        Assert.Equal(["001"], analysis.Pages.Select(p => p.FileName));
        Assert.Equal("image/png", analysis.Pages[0].MediaType);
        Assert.Equal("ERR_1007 [002.jpg]", analysis.Comment);
        Assert.Equal("Pages that could not be read: 002.jpg (not an image)", analysis.Detail);
        Assert.Contains(analysis.Files, f => f.FileName == "LICENSE");
    }

    [Fact]
    public void A_book_without_readable_pages_says_which_pages_failed_and_why()
    {
        using var temp = new TempFolder();
        var path = temp.File("fake.cbz");
        CoreTestFiles.WriteZip(path, [("002.jpg", "not really"u8.ToArray()), ("001.png", "nope"u8.ToArray())]);

        var analysis = BookAnalyzer.Analyze(path, cancellationToken: Token);

        Assert.Equal((MediaStatus.Error, MediaComments.NoPages), (analysis.Status, analysis.Comment));
        Assert.Equal("Pages that could not be read: 001.png (not an image); 002.jpg (not an image)", analysis.Detail);
    }

    [Fact]
    public void An_entry_that_cannot_be_decompressed_costs_that_page_not_the_book()
    {
        using var temp = new TempFolder();
        var path = temp.File("method.cbz");
        CoreTestFiles.WriteZip(path, [("001.png", CoreTestFiles.Png(3, 3)), ("002.png", CoreTestFiles.Png(4, 4)), ("003.png", CoreTestFiles.Png(5, 5))],
            System.IO.Compression.CompressionLevel.NoCompression);
        // 002.png claims LZMA (method 14), which System.IO.Compression cannot decompress: opening that entry throws
        var bytes = File.ReadAllBytes(path);
        var name = "002.png"u8.ToArray();
        for (var i = 0; i + 46 < bytes.Length; i++)
        {
            if (bytes[i] == 0x50 && bytes[i + 1] == 0x4B && bytes[i + 2] == 0x03 && bytes[i + 3] == 0x04 && bytes.AsSpan(i + 30, name.Length).SequenceEqual(name))
            {
                bytes[i + 8] = 14;
            }
            if (bytes[i] == 0x50 && bytes[i + 1] == 0x4B && bytes[i + 2] == 0x01 && bytes[i + 3] == 0x02 && bytes.AsSpan(i + 46, name.Length).SequenceEqual(name))
            {
                bytes[i + 10] = 14;
            }
        }
        File.WriteAllBytes(path, bytes);

        var analysis = BookAnalyzer.Analyze(path, cancellationToken: Token);

        Assert.Equal(MediaStatus.Ready, analysis.Status);
        Assert.Equal(["001.png", "003.png"], analysis.Pages.Select(p => p.FileName));
        Assert.Equal("ERR_1007 [002.png]", analysis.Comment);
        Assert.StartsWith("Pages that could not be read: 002.png (InvalidDataException: ", analysis.Detail);
    }

    [Fact]
    public void Explanations_name_the_exception_and_its_root_cause()
    {
        Assert.Equal("IOException: disk gone", BookAnalyzer.Explain(new IOException("disk gone")));
        Assert.Equal("ArchiveException: Reading the archive failed (InvalidDataException: CRC mismatch)",
            BookAnalyzer.Explain(new ArchiveException("Reading the archive failed", new InvalidOperationException("wrapper", new InvalidDataException("CRC mismatch")))));
        // a cause already in the message is not repeated
        Assert.Equal("ArchiveException: bad: CRC", BookAnalyzer.Explain(new ArchiveException("bad: CRC", new InvalidDataException("CRC"))));
        Assert.EndsWith("…", BookAnalyzer.Explain(new IOException(new string('x', 2000))));
    }

    [Fact]
    public void Cancellation_is_honored()
    {
        using var temp = new TempFolder();
        var path = temp.File("book.cbz");
        CoreTestFiles.WriteSampleCbz(path);

        Assert.ThrowsAny<OperationCanceledException>(() => BookAnalyzer.Analyze(path, cancellationToken: new CancellationToken(true)));
    }

    [Theory]
    [InlineData("__MACOSX/._a.jpg", true)]
    [InlineData("sub/.DS_Store", true)]
    [InlineData(".git/x.png", true)]
    [InlineData("a/b.jpg", false)]
    public void Junk_entries(string name, bool junk) => Assert.Equal(junk, BookAnalyzer.IsJunkEntry(name));
}
