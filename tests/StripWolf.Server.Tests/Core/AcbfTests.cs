using StripWolf.Archives;
using StripWolf.Formats.Panels;
using System.IO.Compression;
using System.Text;
using StripWolf.Server.Files.Analysis;
using StripWolf.Server.Files.Archives;
using StripWolf.Server.Domain.Formats;
using StripWolf.Server.Files.Formats;
using StripWolf.Formats.Metadata;

namespace StripWolf.Server.Tests.Core;

/// <summary>ACBF (docs/acbf.md): metadata mapping, standalone .acbf with embedded images, .acbf inside a CBZ, CBZ conversion keeping frames.</summary>
public class AcbfTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public const string MetaData = """
          <meta-data>
            <book-info>
              <author activity="Writer" lang="en"><first-name>Alice</first-name><last-name>Writer</last-name></author>
              <author activity="Artist"><nickname>Bobby</nickname></author>
              <author activity="Colorist"><first-name>Carl</first-name><middle-name>C.</middle-name><last-name>Color</last-name></author>
              <author activity="Photographer"><first-name>Pete</first-name></author>
              <author><first-name>No</first-name><last-name>Activity</last-name></author>
              <book-title lang="en">The Wolf Strip</book-title>
              <book-title lang="de">Der Wolfsstreifen</book-title>
              <genre match="80">science_fiction</genre>
              <genre>humor</genre>
              <characters><name>Wolf</name><name>Fox</name></characters>
              <annotation lang="en"><p>First paragraph.</p><p>Second <strong>bold</strong> one.</p></annotation>
              <annotation lang="de"><p>Erster Absatz.</p></annotation>
              <keywords lang="de">wolf, fuchs</keywords>
              <coverpage><image href="#cover.jpg"/><frame points="0,0 10,0 10,10 0,10"/></coverpage>
              <languages><text-layer lang="de" show="False"/><text-layer lang="en" show="True"/></languages>
              <sequence title="Wolf Tales" volume="2">7</sequence>
              <sequence title="Best of">3</sequence>
              <databaseref dbname="Site" type="URL">https://example.org/wolf</databaseref>
              <databaseref dbname="Other" type="id">12345</databaseref>
              <content-rating type="Age">12+</content-rating>
            </book-info>
            <publish-info>
              <publisher>Dapplo Test Press</publisher>
              <publish-date value="2024-05-17">May 2024</publish-date>
              <isbn>9781234567897</isbn>
            </publish-info>
            <document-info><author><nickname>Someone</nickname></author></document-info>
          </meta-data>
        """;

    /// <summary>A standalone ACBF document: cover and two pages, embedded in scrambled order, plus a font that is no page</summary>
    public static string Standalone(byte[] cover, byte[] page1, byte[] page2, string metaData = MetaData) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <?xml-stylesheet type="text/css" href="default.css"?>
        <!-- a comment before the root -->
        <ACBF xmlns="http://www.acbf.info/xml/acbf/1.1">
        {metaData}
          <body>
            <page><title lang="de">Kapitel 1</title><title lang="en">Chapter 1</title><image href="#p1.jpg"/>
              <frame points="1,1 20,1 20,20 1,20"/><frame points="20,20 40,20 40,40"/></page>
            <page><image href="#p2.png"/></page>
          </body>
          <data>
            <binary id="p2.png" content-type="image/png">{Base64Lines(page2)}</binary>
            <binary id="font.ttf" content-type="application/font-sfnt">AAEAAA==</binary>
            <binary id="cover.jpg" content-type="image/jpeg">{Convert.ToBase64String(cover)}</binary>
            <binary id="p1.jpg" content-type="image/jpeg">{Base64Lines(page1)}</binary>
          </data>
        </ACBF>
        """;

    /// <summary>Base64 broken into lines, as ACBF writers do</summary>
    private static string Base64Lines(byte[] data) => string.Join("\n", Convert.ToBase64String(data).Chunk(76).Select(chunk => new string(chunk)));

    private static (byte[] Cover, byte[] Page1, byte[] Page2) Images() => (CoreTestFiles.Jpeg(30, 45), CoreTestFiles.Jpeg(60, 45), CoreTestFiles.Png(30, 40));

    [Fact]
    public void The_metadata_is_mapped_to_comicinfo_in_the_language_of_the_book()
    {
        var document = AcbfParser.Parse(Encoding.UTF8.GetBytes(Standalone([1], [2], [3])));

        Assert.NotNull(document);
        Assert.Equal("de", document.Language);
        Assert.Equal(3, document.Pages.Count);
        Assert.True(document.Pages[0].IsCover);
        Assert.Equal("#cover.jpg", document.Pages[0].ImageHref);
        Assert.Equal(2, document.Pages[1].FrameCount);
        Assert.True(document.HasFrames);

        var info = document.ToComicInfo(document.Pages);
        Assert.Equal("Der Wolfsstreifen", info.Title);
        Assert.Equal("Erster Absatz.", info.Summary);
        Assert.Equal("wolf, fuchs", info.Tags);
        Assert.Equal("Wolf Tales", info.Series);
        Assert.Equal("7", info.Number);
        Assert.Equal(2, info.Volume);
        Assert.Equal("Best of", info.AlternateSeries);
        Assert.Equal("3", info.AlternateNumber);
        Assert.Equal("Alice Writer, No Activity", info.Writer);
        Assert.Equal("Bobby", info.Penciller);
        Assert.Equal("Bobby", info.Inker);
        Assert.Equal("Carl C. Color", info.Colorist);
        Assert.Null(info.Letterer);
        Assert.Equal("science fiction, humor", info.Genre);
        Assert.Equal("Wolf, Fox", info.Characters);
        Assert.Equal("de", info.LanguageISO);
        Assert.Equal("12+", info.AgeRating);
        Assert.Equal("Dapplo Test Press", info.Publisher);
        Assert.Equal(new DateOnly(2024, 5, 17), info.GetReleaseDate());
        Assert.Equal("9781234567897", info.GTIN);
        Assert.Equal("https://example.org/wolf", info.Web);
        Assert.Null(info.Manga);
        Assert.Equal(3, info.PageCount);
        Assert.Equal(2, info.Pages.Count);
        Assert.Equal((0, "FrontCover"), (info.Pages[0].Image!.Value, info.Pages[0].Type));
        Assert.Equal((1, "Kapitel 1"), (info.Pages[1].Image!.Value, info.Pages[1].Bookmark));
    }

    [Theory]
    [InlineData("<reading-direction>RTL</reading-direction>", "", Manga.YesAndRightToLeft)]
    [InlineData("", "<genre>manga</genre>", Manga.Yes)]
    [InlineData("<reading-direction>LTR</reading-direction>", "", Manga.No)]
    public void Reading_direction_and_the_manga_genre_set_manga(string direction, string genre, Manga expected)
    {
        var xml = $"<ACBF xmlns=\"http://www.acbf.info/xml/acbf/1.2\"><meta-data><book-info>{genre}{direction}</book-info></meta-data></ACBF>";

        Assert.Equal(expected, AcbfParser.Parse(Encoding.UTF8.GetBytes(xml))!.ToComicInfo().Manga);
    }

    [Theory]
    [InlineData("2012", 2012, null, null)]
    [InlineData("Spring 2012", 2012, null, null)]
    [InlineData("2012-03", 2012, 3, null)]
    [InlineData("2012-03-04", 2012, 3, 4)]
    [InlineData("12345", null, null, null)]
    public void Publish_dates_keep_what_they_say(string text, int? year, int? month, int? day)
    {
        var xml = $"<ACBF><meta-data><publish-info><publish-date>{text}</publish-date></publish-info></meta-data></ACBF>";

        var info = AcbfParser.Parse(Encoding.UTF8.GetBytes(xml))!.ToComicInfo();

        Assert.Equal((year, month, day), (info.Year, info.Month, info.Day));
    }

    [Theory]
    [InlineData("<!DOCTYPE ACBF [<!ENTITY x \"boom\">]><ACBF><meta-data><book-info><book-title>&x;</book-title></book-info></meta-data></ACBF>")]
    [InlineData("<ComicInfo><Title>x</Title></ComicInfo>")]
    [InlineData("<ACBF><meta-data>")]
    public void Dtds_other_documents_and_broken_xml_are_refused(string xml)
    {
        Assert.Null(AcbfParser.Parse(Encoding.UTF8.GetBytes(xml)));
    }

    [Theory]
    [InlineData("<?xml version=\"1.0\"?>\n<ACBF xmlns=\"http://www.acbf.info/xml/acbf/1.1\">", true)]
    [InlineData("﻿<!-- c --><?xml-stylesheet href=\"x\"?><ACBF>", true)]
    [InlineData("<acbf:ACBF xmlns:acbf=\"http://www.acbf.info/xml/acbf/1.1\">", true)]
    [InlineData("<?xml version=\"1.0\"?><ComicInfo>", false)]
    [InlineData("<?xml version=\"1.0\"?><ACBFX>", false)]
    [InlineData("hello <ACBF>", false)]
    public void Standalone_acbf_is_recognized_by_content(string start, bool expected)
    {
        var detected = BookFormatDetector.Detect(Encoding.UTF8.GetBytes(start + new string(' ', 100)));

        Assert.Equal(expected, detected?.Format == BookFormat.Acbf);
        if (expected)
        {
            Assert.Equal(BookFormats.AcbfMediaType, detected!.Value.MediaType);
        }
    }

    [Fact]
    public void A_standalone_acbf_is_a_book_of_its_embedded_images_in_acbf_order()
    {
        using var temp = new TempFolder();
        var (cover, page1, page2) = Images();
        File.WriteAllText(temp.File("wolf.acbf"), Standalone(cover, page1, page2));

        var analysis = BookAnalyzer.Analyze(temp.File("wolf.acbf"), cancellationToken: Ct);

        Assert.Equal(MediaStatus.Ready, analysis.Status);
        Assert.Equal(BookFormat.Acbf, analysis.Format);
        Assert.Equal("application/x-acbf+xml", analysis.MediaType);
        Assert.True(analysis.IsSolid);
        Assert.Null(analysis.Comment);
        Assert.Equal(["cover.jpg", "p1.jpg", "p2.png"], analysis.Pages.Select(page => page.FileName));
        Assert.Equal(["image/jpeg", "image/jpeg", "image/png"], analysis.Pages.Select(page => page.MediaType));
        Assert.Equal([(30, 45), (60, 45), (30, 40)], analysis.Pages.Select(page => (page.Width!.Value, page.Height!.Value)));
        Assert.Equal([cover.Length, page1.Length, page2.Length], analysis.Pages.Select(page => (int)page.Size));
        Assert.Equal("Der Wolfsstreifen", analysis.ComicInfo!.Title);
        Assert.Equal("Kapitel 1", analysis.ComicInfo.Pages.Single(page => page.Image == 1).Bookmark);
        Assert.NotNull(analysis.Acbf);
        Assert.Null(analysis.ComicInfoEntryName);

        // the entries are the embedded files, read one by one or in one pass
        using var archive = BookArchive.Open(temp.File("wolf.acbf"));
        Assert.Equal(StripWolf.Formats.Containers.ComicContainer.Acbf, archive.Container);
        Assert.True(archive.IsSolid);
        Assert.Equal(["p2.png", "font.ttf", "cover.jpg", "p1.jpg"], archive.Entries.Select(entry => entry.Name));
        Assert.Equal(page1, Read(archive, "p1.jpg"));
        Assert.Equal(cover, Read(archive, "cover.jpg"));
        Assert.Equal([0, 1, 0, 0], Read(archive, "font.ttf"));
        var all = new Dictionary<string, byte[]>();
        archive.ReadEntries(entry => entry.Name != "font.ttf", (entry, stream) =>
        {
            // the visitor need not read to the end
            var buffer = new MemoryStream();
            if (entry.Name == "p2.png")
            {
                stream.CopyTo(buffer);
            }
            all[entry.Name] = buffer.ToArray();
        }, Ct);
        Assert.Equal(["p2.png", "cover.jpg", "p1.jpg"], all.Keys);
        Assert.Equal(page2, all["p2.png"]);

        Assert.Equal("Der Wolfsstreifen", BookAnalyzer.ReadMetadata(archive)!.Title);
    }

    private static byte[] Read(IComicArchive archive, string name)
    {
        using var stream = archive.OpenEntry(archive.FindEntry(name)!);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    [Fact]
    public void A_standalone_acbf_without_embedded_images_is_download_only()
    {
        using var temp = new TempFolder();
        File.WriteAllText(temp.File("loose.acbf"), "<ACBF><body><page><image href=\"images/p1.jpg\"/></page></body></ACBF>");

        var analysis = BookAnalyzer.Analyze(temp.File("loose.acbf"), cancellationToken: Ct);

        Assert.Equal(MediaStatus.Unsupported, analysis.Status);
        Assert.Equal(BookFormat.Acbf, analysis.Format);
    }

    [Fact]
    public void A_broken_standalone_acbf_is_an_error()
    {
        using var temp = new TempFolder();
        File.WriteAllText(temp.File("broken.acbf"), "<?xml version=\"1.0\"?>\n<ACBF><data><binary id=\"a\">AAA");

        Assert.Equal(MediaStatus.Error, BookAnalyzer.Analyze(temp.File("broken.acbf"), cancellationToken: Ct).Status);
    }

    [Fact]
    public void An_oversized_embedded_image_is_refused()
    {
        using var temp = new TempFolder();
        var (cover, page1, page2) = Images();
        File.WriteAllText(temp.File("wolf.acbf"), Standalone(cover, page1, page2));
        var limits = new ArchiveLimits { MaxEntrySize = page1.Length - 1 };
        Assert.True(cover.Length < page1.Length && page2.Length < page1.Length);

        var analysis = BookAnalyzer.Analyze(temp.File("wolf.acbf"), new BookAnalysisOptions { Limits = limits }, Ct);
        using var archive = BookArchive.Open(temp.File("wolf.acbf"), limits);

        Assert.Equal(["cover.jpg", "p2.png"], analysis.Pages.Select(page => page.FileName));
        Assert.Contains("p1.jpg", analysis.Comment, StringComparison.Ordinal);
        Assert.Throws<ArchiveLimitExceededException>(() => archive.OpenEntry(archive.FindEntry("p1.jpg")!));
    }

    /// <summary>A CBZ whose pages are in a folder and named so that natural order differs from the ACBF order</summary>
    private static void WriteCbzWithAcbf(string path, bool withComicInfo)
    {
        var acbf = """
            <ACBF xmlns="http://www.acbf.info/xml/acbf/1.1">
              <meta-data><book-info><book-title>Ordered by ACBF</book-title>
                <coverpage><image href="images/z-cover.jpg"/></coverpage></book-info></meta-data>
              <body>
                <page><title>Start</title><image href="./images/b%20page.jpg"/><frame points="0,0 5,0 5,5"/></page>
                <page><image href="images/../images/a-page.jpg"/></page>
              </body>
            </ACBF>
            """;
        var entries = new List<(string Name, byte[] Data)>
        {
            ("book/images/a-page.jpg", CoreTestFiles.Jpeg(10, 10)),
            ("book/images/b page.jpg", CoreTestFiles.Jpeg(11, 10)),
            ("book/images/z-cover.jpg", CoreTestFiles.Jpeg(12, 10)),
            ("book/images/unlisted.jpg", CoreTestFiles.Jpeg(13, 10)),
            ("book/wolf.acbf", Encoding.UTF8.GetBytes(acbf)),
        };
        if (withComicInfo)
        {
            entries.Add(("ComicInfo.xml", "<ComicInfo><Title>From ComicInfo</Title></ComicInfo>"u8.ToArray()));
        }
        CoreTestFiles.WriteZip(path, entries);
    }

    [Fact]
    public void An_acbf_in_a_cbz_gives_metadata_and_page_order_when_there_is_no_comicinfo()
    {
        using var temp = new TempFolder();
        WriteCbzWithAcbf(temp.File("a.cbz"), withComicInfo: false);

        var analysis = BookAnalyzer.Analyze(temp.File("a.cbz"), cancellationToken: Ct);

        Assert.Equal(MediaStatus.Ready, analysis.Status);
        Assert.False(analysis.IsSolid);
        Assert.Equal(["book/images/z-cover.jpg", "book/images/b page.jpg", "book/images/a-page.jpg", "book/images/unlisted.jpg"],
            analysis.Pages.Select(page => page.FileName));
        Assert.Equal("Ordered by ACBF", analysis.ComicInfo!.Title);
        Assert.Equal("book/wolf.acbf", analysis.AcbfEntryName);
        Assert.Null(analysis.ComicInfoEntryName);
        Assert.Equal("FrontCover", analysis.ComicInfo.Pages.Single(page => page.Image == 0).Type);
        Assert.Equal("Start", analysis.ComicInfo.Pages.Single(page => page.Image == 1).Bookmark);
        Assert.Contains(analysis.Files, file => file.FileName == "book/wolf.acbf");

        using var archive = BookArchive.Open(temp.File("a.cbz"));
        var metadata = BookAnalyzer.ReadMetadata(archive)!;
        Assert.Equal("Ordered by ACBF", metadata.Title);
        Assert.Equal("Start", metadata.Pages.Single(page => page.Image == 1).Bookmark);
    }

    [Fact]
    public void Comicinfo_wins_over_acbf_and_keeps_the_natural_order()
    {
        using var temp = new TempFolder();
        WriteCbzWithAcbf(temp.File("a.cbz"), withComicInfo: true);

        var analysis = BookAnalyzer.Analyze(temp.File("a.cbz"), cancellationToken: Ct);

        Assert.Equal("From ComicInfo", analysis.ComicInfo!.Title);
        Assert.Null(analysis.Acbf);
        Assert.Equal(["book/images/a-page.jpg", "book/images/b page.jpg", "book/images/unlisted.jpg", "book/images/z-cover.jpg"],
            analysis.Pages.Select(page => page.FileName));
        using var archive = BookArchive.Open(temp.File("a.cbz"));
        Assert.Equal("From ComicInfo", BookAnalyzer.ReadMetadata(archive)!.Title);
    }

    [Fact]
    public void Hrefs_match_by_path_relative_to_the_document_then_by_a_unique_file_name()
    {
        var resolve = AcbfPages.Resolver("comic/doc.acbf", ["comic/img/1.jpg", "other/2.jpg", "x/3.jpg", "y/3.jpg"]);

        Assert.Equal(0, resolve("img/1.jpg"));
        Assert.Equal(0, resolve("IMG/1.JPG"));
        Assert.Equal(1, resolve("../other/2.jpg"));
        Assert.Equal(1, resolve("2.jpg"));
        Assert.Null(resolve("3.jpg"));
        Assert.Null(resolve("#1.jpg"));
        Assert.Null(resolve("zip:other.cbz!/1.jpg"));
        Assert.Null(resolve("https://example.org/1.jpg"));
        Assert.Null(resolve(""));
    }

    [Fact]
    public void A_cbz_made_from_a_standalone_acbf_keeps_the_frames_in_book_acbf()
    {
        using var temp = new TempFolder();
        var (cover, page1, page2) = Images();
        File.WriteAllText(temp.File("wolf.acbf"), Standalone(cover, page1, page2));
        var analysis = BookAnalyzer.Analyze(temp.File("wolf.acbf"), cancellationToken: Ct);
        var pages = analysis.Pages.Select(page => new RepackPage(page.FileName, $"{page.Number:D4}{(page.MediaType == "image/png" ? ".png" : ".jpg")}")).ToList();

        using (var archive = BookArchive.Open(temp.File("wolf.acbf")))
        using (var output = File.Create(temp.File("wolf.cbz")))
        {
            var result = CbzRepacker.Repack(archive, pages, output, new RepackOptions
            {
                MaxTotalBytes = 10_000_000,
                SpillDirectory = temp.Path,
                FallbackComicInfo = "<ComicInfo><Title>x</Title></ComicInfo>"u8.ToArray(),
            }, cancellationToken: Ct);
            Assert.Equal(3, result.Pages);
            Assert.Equal(["ComicInfo.xml", CbzRepacker.StandaloneAcbfName], result.MetadataFiles);
        }

        using var zip = ZipFile.OpenRead(temp.File("wolf.cbz"));
        Assert.Equal(["0001.jpg", "0002.jpg", "0003.png", "ComicInfo.xml", "book.acbf"], zip.Entries.Select(entry => entry.FullName));
        Assert.Equal(page1, ReadZip(zip, "0002.jpg"));
        var document = Encoding.UTF8.GetString(ReadZip(zip, "book.acbf"));
        Assert.DoesNotContain("<binary", document, StringComparison.Ordinal);
        Assert.Contains("href=\"0001.jpg\"", document, StringComparison.Ordinal);
        Assert.Contains("href=\"0002.jpg\"", document, StringComparison.Ordinal);
        Assert.Contains("href=\"0003.png\"", document, StringComparison.Ordinal);
        Assert.Contains("points=\"1,1 20,1 20,20 1,20\"", document, StringComparison.Ordinal);

        // the CBZ reads back as an ACBF in a CBZ (what the StripWolf app's guided reading uses), with its metadata and frames
        var reread = AcbfParser.Parse(Encoding.UTF8.GetBytes(document))!;
        Assert.Equal("Der Wolfsstreifen", reread.ToComicInfo().Title);
        Assert.Equal([0, 1, 2], AcbfPages.Order(reread, "book.acbf", ["0001.jpg", "0002.jpg", "0003.png"])!.Select(page => page.Source));
        Assert.Equal(2, reread.Pages[1].FrameCount);
    }

    [Fact]
    public void The_rewriter_renames_hrefs_of_an_acbf_inside_an_archive()
    {
        var source = """
            <?xml version="1.0"?>
            <ACBF xmlns="http://www.acbf.info/xml/acbf/1.1"><body>
              <page><image href="pages/b.jpg"/><frame points="0,0 1,1"/></page>
              <page><image href="missing.jpg"/></page>
            </body></ACBF>
            """;
        var resolve = AcbfPages.Resolver("doc/x.acbf", ["doc/pages/b.jpg"]);

        var result = AcbfRewriter.Rewrite(new MemoryStream(Encoding.UTF8.GetBytes(source)), href => resolve(href) is { } i ? $"{i + 1:D4}.jpg" : null, dropData: false, 1_000_000);

        var text = Encoding.UTF8.GetString(result!);
        Assert.Contains("href=\"0001.jpg\"", text, StringComparison.Ordinal);
        Assert.Contains("href=\"missing.jpg\"", text, StringComparison.Ordinal);
        Assert.Contains("xmlns=\"http://www.acbf.info/xml/acbf/1.1\"", text, StringComparison.Ordinal);
        Assert.Null(AcbfRewriter.Rewrite(new MemoryStream(Encoding.UTF8.GetBytes(source)), _ => null, dropData: false, 10));
    }

    [Fact]
    public void Frames_are_read_with_their_points_in_reading_order()
    {
        var document = AcbfParser.Parse(Encoding.UTF8.GetBytes(Standalone([1], [2], [3])));

        var frames = document!.Pages[1].Frames;
        Assert.Equal(2, frames.Count);
        Assert.Equal([new AcbfPoint(1, 1), new AcbfPoint(20, 1), new AcbfPoint(20, 20), new AcbfPoint(1, 20)], frames[0].Points);
        Assert.Equal((20, 20, 40, 40), (frames[1].MinX, frames[1].MinY, frames[1].MaxX, frames[1].MaxY));
        Assert.Single(document.Pages[0].Frames);
        Assert.Empty(document.Pages[2].Frames);
    }

    [Fact]
    public void Frames_without_a_usable_shape_are_counted_but_not_kept()
    {
        var source = """
            <ACBF xmlns="http://www.acbf.info/xml/acbf/1.0"><body><page><image href="a.jpg"/>
              <frame points="5,5"/><frame/><frame points="x,1 2,y 3"/><frame points=" 1.5,2.5   3,4&#10;5,6 "/>
            </page></body></ACBF>
            """;

        var page = AcbfParser.Parse(Encoding.UTF8.GetBytes(source))!.Pages[0];

        Assert.Equal(4, page.FrameCount);
        var frame = Assert.Single(page.Frames);
        Assert.Equal([new AcbfPoint(1.5, 2.5), new AcbfPoint(3, 4), new AcbfPoint(5, 6)], frame.Points);
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("", 0)]
    [InlineData("1,2 3,4", 2)]
    [InlineData("1,2,3 4,5", 1)]
    [InlineData("NaN,1 Infinity,2 1e400,3 4,5", 1)]
    [InlineData("1;2 3,4", 1)]
    public void Points_are_parsed_leniently(string? points, int expected)
    {
        Assert.Equal(expected, AcbfFrames.ParsePoints(points).Count);
    }

    [Fact]
    public void Points_per_frame_are_bounded()
    {
        var points = string.Join(' ', Enumerable.Range(0, AcbfFrames.MaxPointsPerFrame + 50).Select(i => $"{i},{i}"));

        Assert.Equal(AcbfFrames.MaxPointsPerFrame, AcbfFrames.ParsePoints(points).Count);
    }

    [Fact]
    public void The_writer_writes_pages_and_frames_that_read_back()
    {
        AcbfPage[] pages =
        [
            new("cover.jpg", [AcbfFrame.Rectangle(0, 0, 100, 50)], isCover: true),
            new("pages/2.jpg", [AcbfFrame.Rectangle(10.4, 20.6, 30, 40), new AcbfFrame([new(1, 1), new(9, 1), new(5, 9)])]),
            new("pages/3.jpg", []),
        ];
        using var stream = new MemoryStream();

        AcbfWriter.Write(stream, pages, "A <title> & more");

        Assert.True(stream.CanWrite);
        var document = AcbfParser.Parse(stream.ToArray())!;
        Assert.Equal(["cover.jpg", "pages/2.jpg", "pages/3.jpg"], document.Pages.Select(page => page.ImageHref));
        Assert.True(document.Pages[0].IsCover);
        Assert.Equal("A <title> & more", document.ToComicInfo().Title);
        Assert.Equal([new AcbfPoint(10, 21), new AcbfPoint(30, 21), new AcbfPoint(30, 40), new AcbfPoint(10, 40)], document.Pages[1].Frames[0].Points);
        Assert.Equal(3, document.Pages[1].Frames[1].Points.Count);
        Assert.Empty(document.Pages[2].Frames);
        Assert.Throws<ArgumentException>(() => AcbfWriter.Write(new MemoryStream(), []));
    }

    [Fact]
    public void Replacing_frames_keeps_metadata_text_layers_and_jumps()
    {
        var source = """
            <?xml version="1.0"?>
            <ACBF xmlns="http://www.acbf.info/xml/acbf/1.1">
              <meta-data><book-info><author><nickname>Alice</nickname></author><book-title>Kept</book-title>
                <coverpage><image href="a.jpg"/><frame points="1,1 2,2"/></coverpage></book-info></meta-data>
              <body>
                <page><title>Start</title><image href="b.jpg"/><text-layer lang="en"><text-area points="0,0 5,5"><p>Hi</p></text-area></text-layer>
                  <frame points="0,0 10,0 10,10"/><frame points="0,0 3,3"/><jump page="1" points="0,0 1,1"/></page>
                <page><image href="c.jpg"/><frame points="7,7 8,8"/></page>
              </body>
            </ACBF>
            """;
        var resolve = AcbfPages.Resolver("book.acbf", ["a.jpg", "b.jpg", "c.jpg", "d.jpg"]);
        IReadOnlyList<AcbfFrame>?[] frames = [[], [AcbfFrame.Rectangle(0, 0, 50, 60)], null, null];

        var result = AcbfRewriter.ReplaceFrames(new MemoryStream(Encoding.UTF8.GetBytes(source)), href => resolve(href) is { } i ? frames[i] : null,
            [new AcbfPage("d.jpg", [AcbfFrame.Rectangle(1, 2, 3, 4)])], 1_000_000);

        var text = Encoding.UTF8.GetString(result!);
        var document = AcbfParser.Parse(result!)!;
        Assert.Equal("Kept", document.ToComicInfo().Title);
        Assert.Equal("Start", document.Pages[1].Titles.Single().Text);
        Assert.Equal(["a.jpg", "b.jpg", "c.jpg", "d.jpg"], document.Pages.Select(page => page.ImageHref));
        Assert.Equal([0, 1, 1, 1], document.Pages.Select(page => page.FrameCount));
        Assert.Equal([new AcbfPoint(0, 0), new AcbfPoint(50, 0), new AcbfPoint(50, 60), new AcbfPoint(0, 60)], document.Pages[1].Frames[0].Points);
        Assert.Equal(new AcbfPoint(7, 7), document.Pages[2].Frames[0].Points[0]);
        Assert.Contains("<p>Hi</p>", text, StringComparison.Ordinal);
        // the new frame takes the place of the old ones: after the text layer, before the jump
        Assert.Matches("</text-layer><frame points=\"0,0 50,0 50,60 0,60\" /><jump", text);
        Assert.Null(AcbfRewriter.ReplaceFrames(new MemoryStream("<nope/>"u8.ToArray()), _ => null, [], 1_000));
    }

    [Fact]
    public void A_document_of_only_panels_gives_no_metadata_and_keeps_the_natural_order()
    {
        using var stream = new MemoryStream();
        AcbfWriter.Write(stream, [new AcbfPage("b.jpg", [], isCover: true), new AcbfPage("a.jpg", [AcbfFrame.Rectangle(0, 0, 10, 10)])]);
        Assert.True(AcbfParser.Parse(stream.ToArray())!.IsPanelDocument);
        Assert.False(AcbfParser.Parse(Encoding.UTF8.GetBytes($"<ACBF xmlns=\"http://www.acbf.info/xml/acbf/1.1\">{MetaData}</ACBF>"))!.IsPanelDocument);

        using var temp = new TempFolder();
        CoreTestFiles.WriteZip(temp.File("a.cbz"), [("a.jpg", CoreTestFiles.Jpeg(20, 20)), ("b.jpg", CoreTestFiles.Jpeg(20, 20)), ("book.acbf", stream.ToArray())]);
        var analysis = BookAnalyzer.Analyze(temp.File("a.cbz"), cancellationToken: Ct);

        Assert.Equal(["a.jpg", "b.jpg"], analysis.Pages.Select(page => page.FileName));
        Assert.Null(analysis.ComicInfo);
        Assert.Null(analysis.Acbf);
        Assert.NotNull(analysis.PageFrames);
        Assert.Single(analysis.PageFrames![0]);
        using var archive = BookArchive.Open(temp.File("a.cbz"));
        Assert.Null(BookAnalyzer.ReadMetadata(archive));
    }

    [Fact]
    public void Panels_are_written_into_a_new_or_the_existing_acbf_of_a_cbz()
    {
        using var temp = new TempFolder();
        var cover = CoreTestFiles.Jpeg(20, 20);
        CoreTestFiles.WriteZip(temp.File("plain.cbz"), [("p/1.jpg", cover), ("p/2 #.jpg", CoreTestFiles.Jpeg(20, 20)), ("notes.txt", "keep me"u8.ToArray())],
            System.IO.Compression.CompressionLevel.NoCompression);
        PanelFilePage[] pages = [new("p/1.jpg", null), new("p/2 #.jpg", [new StripWolf.Formats.Panels.Panel(0, 0, 1, 0.5)])];

        PanelFileResult result;
        using (var output = File.Create(temp.File("plain-new.cbz")))
        {
            result = CbzPanelWriter.Write(temp.File("plain.cbz"), pages, output, cancellationToken: Ct);
        }

        Assert.Equal(new PanelFileResult("book.acbf", true, 1), result);
        using (var zip = ZipFile.OpenRead(temp.File("plain-new.cbz")))
        {
            Assert.Equal(["p/1.jpg", "p/2 #.jpg", "notes.txt", "book.acbf"], zip.Entries.Select(entry => entry.FullName));
            Assert.Equal(cover, ReadZip(zip, "p/1.jpg"));
            Assert.Equal(zip.GetEntry("p/1.jpg")!.Length, zip.GetEntry("p/1.jpg")!.CompressedLength);
            Assert.Equal("keep me", Encoding.UTF8.GetString(ReadZip(zip, "notes.txt")));
        }
        var analysis = BookAnalyzer.Analyze(temp.File("plain-new.cbz"), cancellationToken: Ct);
        Assert.Equal(["p/1.jpg", "p/2 #.jpg"], analysis.Pages.Select(page => page.FileName));
        Assert.Empty(analysis.PageFrames![0]);
        Assert.Single(analysis.PageFrames[1]);
        Assert.Null(analysis.ComicInfo);

        // the existing document in a folder: frames replaced, its metadata kept, the page it does not list added
        WriteCbzWithAcbf(temp.File("acbf.cbz"), withComicInfo: false);
        var before = BookAnalyzer.Analyze(temp.File("acbf.cbz"), cancellationToken: Ct);
        var replaced = before.Pages.Select(page => new PanelFilePage(page.FileName, [new StripWolf.Formats.Panels.Panel(0.1, 0.1, 0.4, 0.4)])).ToList();
        using (var output = File.Create(temp.File("acbf-new.cbz")))
        {
            result = CbzPanelWriter.Write(temp.File("acbf.cbz"), replaced, output, cancellationToken: Ct);
        }
        Assert.Equal(new PanelFileResult("book/wolf.acbf", false, 4), result);
        var after = BookAnalyzer.Analyze(temp.File("acbf-new.cbz"), cancellationToken: Ct);
        Assert.Equal(before.Pages.Select(page => page.FileName), after.Pages.Select(page => page.FileName));
        Assert.Equal("Ordered by ACBF", after.ComicInfo!.Title);
        Assert.All(after.PageFrames!, frames => Assert.Equal(1, Assert.Single(frames).Points[0].Y));
    }

    [Fact]
    public void Page_types_go_into_the_comicinfo_and_keep_the_rest()
    {
        var source = """
            <?xml version="1.0" encoding="iso-8859-1"?>
            <ComicInfo xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"><Title>Wölfe</Title><Pages>
              <Page Image="0" Type="FrontCover" Key="k0" ImageWidth="20"/><Page Image="1" Bookmark="Start" DoublePage="true"/></Pages><Notes>n</Notes></ComicInfo>
            """;
        var result = ComicInfoRewriter.SetPageTypes(Encoding.Latin1.GetBytes(source),
            new Dictionary<int, ComicInfoPageType> { [1] = new("Story", false), [3] = new("BackCover", true) })!;

        var info = ComicInfoParser.Parse(result)!;
        Assert.Equal("Wölfe", info.Title);
        Assert.Equal("n", info.Notes);
        Assert.Equal([0, 1, 3], info.Pages.Select(page => page.Image!.Value));
        Assert.Equal(("FrontCover", "k0"), (info.Pages[0].Type, info.Pages[0].Key));
        Assert.Equal(("Story", false, "Start"), (info.Pages[1].Type, info.Pages[1].DoublePage, info.Pages[1].Bookmark));
        Assert.Equal(("BackCover", true), (info.Pages[2].Type, info.Pages[2].DoublePage));

        // no Pages element yet: one is added
        var added = ComicInfoParser.Parse(ComicInfoRewriter.SetPageTypes("<ComicInfo><Title>T</Title></ComicInfo>"u8, new Dictionary<int, ComicInfoPageType> { [0] = new("FrontCover", false) })!)!;
        Assert.Equal("FrontCover", Assert.Single(added.Pages).Type);
        Assert.Null(ComicInfoRewriter.SetPageTypes("<Other/>"u8, new Dictionary<int, ComicInfoPageType>()));
    }

    [Fact]
    public void Page_types_are_written_into_the_comicinfo_of_a_cbz_without_touching_the_acbf()
    {
        using var temp = new TempFolder();
        var acbf = Encoding.UTF8.GetBytes("<ACBF xmlns=\"http://www.acbf.info/xml/acbf/1.1\"><body><page><image href=\"a.jpg\"/></page></body></ACBF>");
        CoreTestFiles.WriteZip(temp.File("a.cbz"), [("a.jpg", CoreTestFiles.Jpeg(20, 20)), ("b.jpg", CoreTestFiles.Jpeg(20, 20)),
            ("ComicInfo.xml", "<ComicInfo><Title>T</Title></ComicInfo>"u8.ToArray()), ("x.acbf", acbf)]);
        PanelFilePage[] pages = [new("a.jpg", null), new("b.jpg", null, Type: new ComicInfoPageType("BackCover", false))];

        PanelFileResult result;
        using (var output = File.Create(temp.File("b.cbz")))
        {
            result = CbzPanelWriter.Write(temp.File("a.cbz"), pages, output, cancellationToken: Ct);
        }

        Assert.Equal(new PanelFileResult(null, false, 0, 1), result);
        using var zip = ZipFile.OpenRead(temp.File("b.cbz"));
        Assert.Equal(acbf, ReadZip(zip, "x.acbf"));
        var info = ComicInfoParser.Parse(ReadZip(zip, "ComicInfo.xml"))!;
        Assert.Equal(("T", 1, "BackCover"), (info.Title, info.Pages.Single().Image!.Value, info.Pages.Single().Type));

        // without a ComicInfo.xml and without panels there is nothing to write
        CoreTestFiles.WriteZip(temp.File("c.cbz"), [("a.jpg", CoreTestFiles.Jpeg(20, 20))]);
        Assert.Throws<NothingToWriteException>(() => CbzPanelWriter.Write(temp.File("c.cbz"), [new("a.jpg", null, Type: new ComicInfoPageType("Story", false))], new MemoryStream(), cancellationToken: Ct));
    }

    [Fact]
    public void Writing_panels_refuses_what_is_no_zip()
    {
        using var temp = new TempFolder();
        File.WriteAllText(temp.File("x.cbz"), "not a zip");
        Assert.Throws<ArchiveException>(() => CbzPanelWriter.Write(temp.File("x.cbz"), [new("a.jpg", [])], new MemoryStream(), cancellationToken: Ct));
    }

    private static byte[] ReadZip(ZipArchive zip, string name)
    {
        using var stream = zip.GetEntry(name)!.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
