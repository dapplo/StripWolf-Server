using System.IO.Compression;
using System.Text;
using StripWolf.Server.Files.Analysis;
using StripWolf.Formats.Epub;
using StripWolf.Server.Domain.Metadata;
using StripWolf.Formats.Metadata;
using StripWolf.Server.Application.Pdf;
using StripWolf.Server.Tests.Shared;

namespace StripWolf.Server.Tests.Core;

/// <summary>The EPUB reader: classification, pages in spine order, metadata, and hostile packages</summary>
public class EpubReaderTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static EpubPackage Read(byte[] epub)
    {
        using var zip = new ZipArchive(new MemoryStream(epub), ZipArchiveMode.Read);
        return EpubReader.Read(zip, cancellationToken: Token);
    }

    private static byte[][] Images(int count) => [.. Enumerable.Range(0, count).Select(i => CoreTestFiles.Jpeg(60, 90))];

    private static string Opf(string metadata, string manifest, string spine) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="id">
          <metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:identifier id="id">x</dc:identifier><dc:title>T</dc:title>{metadata}</metadata>
          <manifest>{manifest}</manifest>
          <spine>{spine}</spine>
        </package>
        """;

    private static byte[] Package(string opf, params (string Name, byte[] Data)[] files) =>
        TestEpub.Zip([("META-INF/container.xml", Encoding.UTF8.GetBytes(TestEpub.Container)), ("OEBPS/content.opf", Encoding.UTF8.GetBytes(opf)), .. files]);

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void Image_documents_make_a_comic_with_pages_in_spine_order(bool fixedLayout, bool svg)
    {
        var package = Read(TestEpub.Comic(Images(4), fixedLayout, svg: svg));

        Assert.True(package.IsComic);
        Assert.Equal(fixedLayout, package.FixedLayout);
        Assert.Equal(["OEBPS/images/p1.jpg", "OEBPS/images/p2.jpg", "OEBPS/images/p3.jpg", "OEBPS/images/p4.jpg"], package.PageEntries);
        Assert.Equal("OEBPS/images/p1.jpg", package.CoverEntry);
    }

    [Fact]
    public void Reflowable_text_is_a_text_book_with_its_cover_and_metadata()
    {
        var package = Read(TestEpub.Novel(3, CoreTestFiles.Jpeg(40, 60)));

        Assert.False(package.IsComic);
        Assert.Empty(package.PageEntries);
        Assert.Equal("OEBPS/cover.jpg", package.CoverEntry);
        Assert.Equal("A Text Novel", package.Metadata.Title);
        Assert.Equal([new EpubCreator("Nora Novelist", "aut")], package.Metadata.Creators);
        Assert.Equal("de", package.Metadata.Language);
        Assert.Equal(3, package.SpineDocuments);
    }

    [Fact]
    public void Metadata_maps_to_comicinfo_with_series_and_roles()
    {
        var package = Read(TestEpub.Comic(Images(2), fixedLayout: true, title: "Volume Two", series: "Epub Saga", seriesIndex: "2"));
        var info = EpubReader.ToComicInfo(package.Metadata);

        Assert.Equal(("Volume Two", "Epub Saga", "2"), (info.Title, info.Series, info.Number));
        Assert.Equal(("Wes Writer", "Ada Artist"), (info.Writer, info.Penciller));
        Assert.Equal(("Epub Press", "en", "An image comic in an EPUB."), (info.Publisher, info.LanguageISO, info.Summary));
        Assert.Equal((2021, 5, 4), (info.Year, info.Month, info.Day));
    }

    [Fact]
    public void Epub3_collections_name_the_series()
    {
        var opf = Opf("""
            <meta property="belongs-to-collection" id="c">Collected</meta>
            <meta refines="#c" property="collection-type">series</meta>
            <meta refines="#c" property="group-position">7</meta>
            """, """<item id="p" href="p.jpg" media-type="image/jpeg"/>""", """<itemref idref="p"/>""");
        var package = Read(Package(opf, ("OEBPS/p.jpg", CoreTestFiles.Jpeg(10, 10))));

        Assert.Equal(("Collected", "7"), (package.Metadata.Series, package.Metadata.SeriesIndex));
        Assert.True(package.IsComic); // the spine item is an image itself
    }

    [Fact]
    public void Metadata_written_without_whitespace_keeps_every_element()
    {
        // Minified package documents put each element right after the previous end tag; none of them may be skipped
        var opf = "<?xml version=\"1.0\"?><package xmlns=\"http://www.idpf.org/2007/opf\" version=\"3.0\" unique-identifier=\"id\">"
            + "<metadata xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><dc:identifier id=\"id\">x</dc:identifier><dc:title>Packed</dc:title>"
            + "<dc:language>nl</dc:language><dc:publisher>Tight Press</dc:publisher>"
            + "<meta property=\"belongs-to-collection\" id=\"c\">Packed Saga</meta><meta refines=\"#c\" property=\"group-position\">3</meta>"
            + "<dc:date>2020-01-02</dc:date></metadata>"
            + "<manifest><item id=\"p\" href=\"p.jpg\" media-type=\"image/jpeg\"/></manifest><spine><itemref idref=\"p\"/></spine></package>";
        var metadata = Read(Package(opf, ("OEBPS/p.jpg", CoreTestFiles.Jpeg(10, 10)))).Metadata;

        Assert.Equal(("Packed", "nl", "Tight Press", "2020-01-02"), (metadata.Title, metadata.Language, metadata.Publisher, metadata.Date));
        Assert.Equal(("Packed Saga", "3"), (metadata.Series, metadata.SeriesIndex));
    }

    [Theory]
    [InlineData("<dc:identifier>9783751727860</dc:identifier>", "9783751727860")]
    [InlineData("<dc:identifier>978-3-7517-2786-0</dc:identifier>", "978-3-7517-2786-0")]
    [InlineData("<dc:identifier opf:scheme=\"ISBN\" xmlns:opf=\"http://www.idpf.org/2007/opf\">9780000000002</dc:identifier><dc:identifier>9783751727860</dc:identifier>", "9780000000002")]
    [InlineData("<dc:identifier>9783751727861</dc:identifier>", null)] // wrong check digit
    [InlineData("<dc:identifier>4006381333931</dc:identifier>", null)] // an EAN-13, not a book
    [InlineData("<dc:identifier opf:scheme=\"ASIN\" xmlns:opf=\"http://www.idpf.org/2007/opf\">9783751727860</dc:identifier>", null)]
    public void A_plain_identifier_that_is_an_isbn13_is_the_isbn_unless_one_is_marked(string identifiers, string? expected)
    {
        var opf = Opf(identifiers, """<item id="p" href="p.jpg" media-type="image/jpeg"/>""", """<itemref idref="p"/>""");

        Assert.Equal(expected, Read(Package(opf, ("OEBPS/p.jpg", CoreTestFiles.Jpeg(10, 10)))).Metadata.Isbn);
    }

    [Fact]
    public void A_broken_container_is_an_epub_error()
    {
        Assert.Throws<EpubException>(() => Read(TestEpub.Zip([("OEBPS/content.opf", "<package/>"u8.ToArray())])));
        Assert.Throws<EpubException>(() => Read(TestEpub.Zip([("META-INF/container.xml", "<container/>"u8.ToArray())])));
        Assert.ThrowsAny<Exception>(() => Read(TestEpub.Zip([("META-INF/container.xml", "<container><unclosed"u8.ToArray())])));
        Assert.Throws<EpubException>(() => Read(Package(Opf("", "", ""))));
    }

    [Fact]
    public void A_dtd_in_the_package_is_refused_so_entity_bombs_never_expand()
    {
        var bomb = """
            <?xml version="1.0"?>
            <!DOCTYPE package [
              <!ENTITY a "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa">
              <!ENTITY b "&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;">
              <!ENTITY c "&b;&b;&b;&b;&b;&b;&b;&b;&b;&b;&b;&b;&b;&b;&b;&b;">
              <!ENTITY d "&c;&c;&c;&c;&c;&c;&c;&c;&c;&c;&c;&c;&c;&c;&c;&c;">
              <!ENTITY e "&d;&d;&d;&d;&d;&d;&d;&d;&d;&d;&d;&d;&d;&d;&d;&d;">
              <!ENTITY x SYSTEM "file:///etc/passwd">
            ]>
            <package xmlns="http://www.idpf.org/2007/opf" version="3.0">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>&e;&x;</dc:title></metadata>
              <manifest><item id="p" href="p.jpg" media-type="image/jpeg"/></manifest><spine><itemref idref="p"/></spine>
            </package>
            """;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.ThrowsAny<Exception>(() => Read(Package(bomb, ("OEBPS/p.jpg", CoreTestFiles.Jpeg(10, 10)))));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void A_dtd_in_a_page_document_is_ignored_and_its_entities_count_as_text()
    {
        var page = """
            <?xml version="1.0"?>
            <!DOCTYPE html [<!ENTITY a "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"><!ENTITY b "&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;">]>
            <html xmlns="http://www.w3.org/1999/xhtml"><body><img src="p.jpg"/>&b;</body></html>
            """;
        var opf = Opf("", """<item id="d" href="d.xhtml" media-type="application/xhtml+xml"/><item id="i" href="p.jpg" media-type="image/jpeg"/>""",
            """<itemref idref="d"/>""");

        var package = Read(Package(opf, ("OEBPS/d.xhtml", Encoding.UTF8.GetBytes(page)), ("OEBPS/p.jpg", CoreTestFiles.Jpeg(10, 10))));

        // the entity is not expanded: the page is not an image page, so the book is text
        Assert.False(package.IsComic);
    }

    [Fact]
    public void Hrefs_never_leave_the_package_and_zip_slip_names_are_only_names()
    {
        Assert.Equal("OEBPS/images/a.jpg", EpubReader.Resolve("OEBPS/pages/p.xhtml", "../images/a.jpg#frag"));
        Assert.Equal("OEBPS/a b.jpg", EpubReader.Resolve("OEBPS/p.xhtml", "a%20b.jpg"));
        Assert.Null(EpubReader.Resolve("OEBPS/p.xhtml", "../../../etc/passwd"));
        Assert.Null(EpubReader.Resolve("OEBPS/p.xhtml", "/etc/passwd"));
        Assert.Null(EpubReader.Resolve("OEBPS/p.xhtml", "file:///etc/passwd"));
        Assert.Null(EpubReader.Resolve("OEBPS/p.xhtml", "..\\..\\x.jpg"));

        // an entry named like a path outside the archive is matched only as a ZIP name, and a page pointing above the root finds nothing
        var opf = Opf("", """
            <item id="d1" href="d1.xhtml" media-type="application/xhtml+xml"/>
            <item id="d2" href="d2.xhtml" media-type="application/xhtml+xml"/>
            """, """<itemref idref="d1"/><itemref idref="d2"/>""");
        var package = Read(Package(opf,
            ("OEBPS/d1.xhtml", """<html xmlns="http://www.w3.org/1999/xhtml"><body><img src="../../evil.jpg"/></body></html>"""u8.ToArray()),
            ("OEBPS/d2.xhtml", """<html xmlns="http://www.w3.org/1999/xhtml"><body><img src="ok.jpg"/></body></html>"""u8.ToArray()),
            ("../evil.jpg", CoreTestFiles.Jpeg(10, 10)),
            ("OEBPS/ok.jpg", CoreTestFiles.Jpeg(10, 10))));
        Assert.DoesNotContain(package.PageEntries, entry => entry.Contains("..", StringComparison.Ordinal));
    }

    [Fact]
    public void Too_many_entries_are_refused()
    {
        var epub = TestEpub.Zip(Enumerable.Range(0, 50).Select(i => ($"f{i}.txt", new byte[1])));
        using var zip = new ZipArchive(new MemoryStream(epub), ZipArchiveMode.Read);
        Assert.Throws<EpubException>(() => EpubReader.Read(zip, maxEntries: 10, cancellationToken: Token));
    }

    [Fact]
    public void A_stream_is_read_and_left_open()
    {
        var epub = TestEpub.Zip(Enumerable.Range(0, 50).Select(i => ($"f{i}.txt", new byte[1])));
        using var stream = new MemoryStream(epub);
        Assert.Throws<EpubException>(() => EpubReader.Read(stream, maxEntries: 10, cancellationToken: Token));
        Assert.True(stream.CanRead);
    }

    [Fact]
    public void The_analyzer_makes_comic_epubs_ready_and_text_epubs_download_only()
    {
        using var temp = new TempFolder();
        var comic = temp.File("comic.epub");
        File.WriteAllBytes(comic, TestEpub.Comic(Images(3), fixedLayout: true));
        var novel = temp.File("novel.epub");
        File.WriteAllBytes(novel, TestEpub.Novel(2, CoreTestFiles.Jpeg(40, 60)));

        var comicAnalysis = BookAnalyzer.Analyze(comic, cancellationToken: Token);
        var novelAnalysis = BookAnalyzer.Analyze(novel, cancellationToken: Token);

        Assert.Equal((MediaStatus.Ready, BookContentKind.Comic, 3), (comicAnalysis.Status, comicAnalysis.ContentKind, comicAnalysis.Pages.Count));
        Assert.Equal(("OEBPS/images/p1.jpg", "image/jpeg", 60, 90),
            (comicAnalysis.Pages[0].FileName, comicAnalysis.Pages[0].MediaType, comicAnalysis.Pages[0].Width, comicAnalysis.Pages[0].Height));
        Assert.Equal((MediaStatus.Unsupported, BookContentKind.Text), (novelAnalysis.Status, novelAnalysis.ContentKind));
        Assert.Equal("OEBPS/cover.jpg", novelAnalysis.CoverEntryName);
    }

    [Fact]
    public void Generated_comicinfo_round_trips()
    {
        var info = new ComicInfo
        {
            Title = "T & <x>",
            Series = "S",
            Number = "3",
            Writer = "W",
            Pages = [new ComicInfoPage { Image = 0, Type = "FrontCover", ImageWidth = 10, ImageHeight = 20 }, new ComicInfoPage { Image = 1, Bookmark = "Chapter 1" }],
        };

        var parsed = ComicInfoParser.Parse(new MemoryStream(ComicInfoWriter.Write(info)));

        Assert.Equal(("T & <x>", "S", "3", "W"), (parsed!.Title, parsed.Series, parsed.Number, parsed.Writer));
        Assert.Equal(2, parsed.Pages.Count);
        Assert.Equal(("FrontCover", 10, 20), (parsed.Pages[0].Type, parsed.Pages[0].ImageWidth, parsed.Pages[0].ImageHeight));
        Assert.Equal("Chapter 1", parsed.Pages[1].Bookmark);
    }
}
