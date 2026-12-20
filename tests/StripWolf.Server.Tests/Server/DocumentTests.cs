using System.IO.Compression;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using StripWolf.Server.Tests.Core;
using StripWolf.Server.Tests.Shared;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// PDFs and EPUBs: library "Docs" (read-only) with <c>Comic Pdf/comic.pdf</c> (3 image pages, outline), <c>Text Pdf/text.pdf</c>,
/// <c>Epubs/manga.epub</c> (fixed layout, 3 pages) and <c>Epubs/novel.epub</c>; library "Other" with one CBZ; a reader who sees only
/// "Other"; a user who sees everything but has no FILE_DOWNLOAD.
/// </summary>
public sealed class DocumentServer : TestServer, IAsyncLifetime
{
    public static readonly byte[] FirstJpeg = CoreTestFiles.Jpeg(600, 900, new Rgba32(220, 40, 40));

    public string AdminKey { get; private set; } = "";
    public string ReaderKey { get; private set; } = "";
    public string NoDownloadKey { get; private set; } = "";
    public string DocsId { get; private set; } = "";
    public Dictionary<string, string> Books { get; } = new(StringComparer.Ordinal);

    public static byte[] ComicPdf() => TestPdf.Images(
        [(FirstJpeg, 600, 900), (CoreTestFiles.Jpeg(600, 900, new Rgba32(40, 220, 40)), 600, 900), (CoreTestFiles.Jpeg(600, 900, new Rgba32(40, 40, 220)), 600, 900)],
        "The PDF Title", "Pat Painter", [new TestOutline("Opening", 0), new TestOutline("Finale", 2)], "An album about colours", "western, colours");

    public static byte[] ComicEpub() => TestEpub.Comic([CoreTestFiles.Jpeg(60, 90), CoreTestFiles.Jpeg(60, 90), CoreTestFiles.Jpeg(60, 90)], fixedLayout: true,
        title: "Epub Volume", series: "Epub Saga", seriesIndex: "4");

    public async ValueTask InitializeAsync()
    {
        Settings["StripWolf:PdfRenderLongEdge"] = "1000";
        Directory.CreateDirectory(Path.Combine(LibraryPath, "Comic Pdf"));
        Directory.CreateDirectory(Path.Combine(LibraryPath, "Text Pdf"));
        Directory.CreateDirectory(Path.Combine(LibraryPath, "Epubs"));
        File.WriteAllBytes(Path.Combine(LibraryPath, "Comic Pdf", "comic.pdf"), ComicPdf());
        File.WriteAllBytes(Path.Combine(LibraryPath, "Text Pdf", "text.pdf"), TestPdf.Text(3, title: "Plain Text"));
        File.WriteAllBytes(Path.Combine(LibraryPath, "Epubs", "manga.epub"), ComicEpub());
        File.WriteAllBytes(Path.Combine(LibraryPath, "Epubs", "novel.epub"), TestEpub.Novel(2, CoreTestFiles.Jpeg(40, 60)));
        TestComics.WriteOtherLibrary(OtherLibraryPath);

        AdminKey = await UploadServer.ClaimAndKeyAsync(this);
        using var admin = WithApiKey(AdminKey);
        // text books listed as before (includeTextBooks); IgnoredFileTests cover the default
        DocsId = (await JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Docs", root = LibraryPath, includeTextBooks = true })))["id"]!.GetValue<string>();
        var otherId = (await JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Other", root = OtherLibraryPath })))["id"]!.GetValue<string>();
        ReaderKey = await DocumentTests.UserAsync(this, admin, "reader@example.com", ["PAGE_STREAMING", "FILE_DOWNLOAD"], [otherId]);
        NoDownloadKey = await DocumentTests.UserAsync(this, admin, "nodownload@example.com", ["PAGE_STREAMING"], null);
        await DocumentTests.SettleAsync(this);
        var books = (await JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books?library_id={DocsId}&size=50")))["content"]!.AsArray();
        foreach (var book in books)
        {
            Books[book!["name"]!.GetValue<string>()] = book["id"]!.GetValue<string>();
        }
    }

    public HttpClient Admin() => WithApiKey(AdminKey);
}

/// <summary>Reading PDFs and EPUBs, CBZ conversion and library conversions (docs/stripwolf-api.md, "CBZ from PDF and EPUB")</summary>
public class DocumentTests(DocumentServer server) : IClassFixture<DocumentServer>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static async Task<string> UserAsync(TestServer server, HttpClient admin, string email, string[] roles, string[]? libraries)
    {
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/users", new
        {
            email,
            password = "user-password-1",
            roles,
            sharedLibraries = new { all = libraries is null, libraryIds = libraries ?? [] },
        })).EnsureSuccessStatusCode();
        using var basic = server.WithBasic(email, "user-password-1");
        return (await TestServer.JsonAsync(await basic.PostAsJsonAsync("/api/stripwolf/v1/users/me/api-keys", new { comment = "key" })))["key"]!.GetValue<string>();
    }

    /// <summary>Waits until scans, analyses and conversions are all done (each can start the other)</summary>
    internal static async Task SettleAsync(TestServer server)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var conversions = server.Services.GetRequiredService<ConversionService>();
        for (var round = 0; round < 4; round++)
        {
            await server.WaitForIdleAsync();
            await conversions.WaitForIdleAsync(timeout.Token);
        }
    }

    private async Task<JsonNode> BookAsync(HttpClient client, string name) =>
        await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/books/{server.Books[name]}", Ct));

    [Fact]
    public async Task Pdfs_and_epubs_are_classified_at_scan_time()
    {
        using var admin = server.Admin();

        var comic = (await BookAsync(admin, "comic"))["media"]!;
        var text = (await BookAsync(admin, "text"))["media"]!;
        var novel = (await BookAsync(admin, "novel"))["media"]!;

        Assert.Equal(("READY", "application/pdf", 3, "PDF", "COMIC"), (comic["status"]!.GetValue<string>(), comic["mediaType"]!.GetValue<string>(),
            comic["pagesCount"]!.GetValue<int>(), comic["mediaProfile"]!.GetValue<string>(), comic["contentKind"]!.GetValue<string>()));
        Assert.Equal(("READY", 3, "TEXT"), (text["status"]!.GetValue<string>(), text["pagesCount"]!.GetValue<int>(), text["contentKind"]!.GetValue<string>()));
        Assert.Equal(("UNSUPPORTED", "EPUB", "TEXT"), (novel["status"]!.GetValue<string>(), novel["mediaProfile"]!.GetValue<string>(), novel["contentKind"]!.GetValue<string>()));
    }

    [Fact]
    public async Task A_comic_epub_is_ready_with_pages_and_its_metadata()
    {
        using var admin = server.Admin();
        var epub = await BookAsync(admin, "manga");

        Assert.Equal(("READY", "EPUB", "COMIC", 3, true), (epub["media"]!["status"]!.GetValue<string>(), epub["media"]!["mediaProfile"]!.GetValue<string>(),
            epub["media"]!["contentKind"]!.GetValue<string>(), epub["media"]!["pagesCount"]!.GetValue<int>(), epub["media"]!["epubDivinaCompatible"]!.GetValue<bool>()));
        Assert.Equal("4", epub["metadata"]!["number"]!.GetValue<string>());
        var series = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series/{epub["seriesId"]!.GetValue<string>()}", Ct));
        Assert.Equal("Epub Saga", series["metadata"]!["title"]!.GetValue<string>());

        var pages = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{epub["id"]!.GetValue<string>()}/pages", Ct))).AsArray();
        Assert.Equal(3, pages.Count);
        Assert.Equal((60, 90), (pages[0]!["width"]!.GetValue<int>(), pages[0]!["height"]!.GetValue<int>()));
        using var page = await admin.GetAsync($"/api/stripwolf/v1/books/{epub["id"]!.GetValue<string>()}/pages/2", Ct);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("image/jpeg", page.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task A_pdf_fills_its_book_details_from_its_document_information()
    {
        using var admin = server.Admin();
        var comic = await BookAsync(admin, "comic");
        var metadata = comic["metadata"]!;
        Assert.Equal(("The PDF Title", "An album about colours"), (metadata["title"]!.GetValue<string>(), metadata["summary"]!.GetValue<string>()));
        Assert.Equal(("Pat Painter", "writer"), (metadata["authors"]![0]!["name"]!.GetValue<string>(), metadata["authors"]![0]!["role"]!.GetValue<string>()));
        Assert.Equal(["colours", "western"], metadata["tags"]!.AsArray().Select(tag => tag!.GetValue<string>()).Order(StringComparer.Ordinal));
        // the name stays the file's
        Assert.Equal("comic", comic["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task Pdf_pages_pass_jpegs_through_and_render_the_rest()
    {
        using var admin = server.Admin();
        var comicId = server.Books["comic"];

        var pages = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{comicId}/pages", Ct))).AsArray();
        Assert.Equal(3, pages.Count);
        Assert.Equal(("image/jpeg", 667, 1000), (pages[0]!["mediaType"]!.GetValue<string>(), pages[0]!["width"]!.GetValue<int>(), pages[0]!["height"]!.GetValue<int>()));

        using (var first = await admin.GetAsync($"/api/stripwolf/v1/books/{comicId}/pages/1", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            Assert.Equal(DocumentServer.FirstJpeg, await first.Content.ReadAsByteArrayAsync(Ct));
            Assert.NotNull(first.Headers.ETag);
        }

        using var text = await admin.GetAsync($"/api/stripwolf/v1/books/{server.Books["text"]}/pages/2", Ct);
        Assert.Equal(HttpStatusCode.OK, text.StatusCode);
        Assert.Equal("image/jpeg", text.Content.Headers.ContentType!.MediaType);
        using var image = Image.Load<Rgb24>(await text.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal((707, 1000), (image.Width, image.Height));

        using var missing = await admin.GetAsync($"/api/stripwolf/v1/books/{comicId}/pages/9", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        using var thumbnail = await admin.GetAsync($"/api/stripwolf/v1/books/{comicId}/thumbnail", Ct);
        Assert.Equal(HttpStatusCode.OK, thumbnail.StatusCode);
    }

    [Fact]
    public async Task Rendered_pages_are_cached_on_disk()
    {
        using var admin = server.Admin();
        var paths = server.Services.GetRequiredService<ServerPaths>();
        var textId = server.Books["text"];

        (await admin.GetAsync($"/api/stripwolf/v1/books/{textId}/pages/3", Ct)).EnsureSuccessStatusCode();

        var cached = Directory.GetFiles(paths.PageCachePath, textId + "-*").Concat(Directory.GetFiles(paths.ConvertedPath, textId + "-*")).ToList();
        Assert.NotEmpty(cached);
        Assert.All(cached, file => Assert.DoesNotContain("..", Path.GetFileName(file), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reading_a_text_pdf_does_not_convert_it_but_asking_for_its_cbz_does()
    {
        using var admin = server.Admin();
        var textId = server.Books["text"];

        (await admin.GetAsync($"/api/stripwolf/v1/books/{textId}/pages/1", Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);

        var status = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{textId}/conversion", Ct));
        Assert.Equal("none", status["state"]!.GetValue<string>());
        using (var start = await admin.PostAsync($"/api/stripwolf/v1/books/{textId}/conversion", null, Ct))
        {
            Assert.True(start.IsSuccessStatusCode, start.StatusCode.ToString());
        }
        await DocumentTests.SettleAsync(server);
        status = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{textId}/conversion", Ct));
        Assert.Equal("ready", status["state"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_komga_file_endpoint_sends_the_original_bytes()
    {
        using var admin = server.Admin();
        using var file = await admin.GetAsync($"/api/stripwolf/v1/books/{server.Books["comic"]}/file", Ct);

        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(server.LibraryPath, "Comic Pdf", "comic.pdf"), Ct), await file.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task Renditions_list_the_original_as_default_while_the_cbz_is_only_in_the_cache()
    {
        using var admin = server.Admin();
        var comicId = server.Books["comic"];
        var body = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{comicId}/renditions", Ct));
        Assert.Equal(comicId, body["bookId"]!.GetValue<string>());
        var renditions = body["renditions"]!.AsArray();
        Assert.Equal(["original", "cbz"], renditions.Select(r => r!["rendition"]!.GetValue<string>()));
        Assert.True(renditions[0]!["default"]!.GetValue<bool>());
        Assert.Equal(("application/pdf", "comic.pdf", new FileInfo(Path.Combine(server.LibraryPath, "Comic Pdf", "comic.pdf")).Length),
            (renditions[0]!["mediaType"]!.GetValue<string>(), renditions[0]!["fileName"]!.GetValue<string>(), renditions[0]!["sizeBytes"]!.GetValue<long>()));
        Assert.False(renditions[1]!["default"]!.GetValue<bool>());
        Assert.Contains(renditions[1]!["state"]!.GetValue<string>(), new[] { "none", "queued", "running", "ready" });
        Assert.Equal($"api/stripwolf/v1/books/{comicId}/file?rendition=cbz", renditions[1]!["url"]!.GetValue<string>());
        // a cached CBZ does not change the book: it stays a PDF
        var book = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{comicId}", Ct));
        Assert.Equal("application/pdf", book["media"]!["mediaType"]!.GetValue<string>());
        Assert.Null(book["original"]);

        // a text EPUB has only its own file; hidden books are 404
        var novel = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{server.Books["novel"]}/renditions", Ct)))["renditions"]!.AsArray();
        Assert.Equal(["original"], novel.Select(r => r!["rendition"]!.GetValue<string>()));
        using var reader = server.WithApiKey(server.ReaderKey);
        using var hidden = await reader.GetAsync($"/api/stripwolf/v1/books/{comicId}/renditions", Ct);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
    }

    [Fact]
    public async Task Cbz_download_answers_202_then_the_cbz_with_comicinfo()
    {
        using var admin = server.Admin();
        var comicId = server.Books["comic"];
        var url = $"/api/stripwolf/v1/books/{comicId}/file?format=cbz";
        var conversions = server.Services.GetRequiredService<ConversionService>();

        using var first = await admin.GetAsync(url, Ct);
        if (first.StatusCode == HttpStatusCode.Accepted)
        {
            Assert.NotNull(first.Headers.RetryAfter);
            Assert.Equal($"/api/stripwolf/v1/books/{comicId}/conversion", first.Headers.Location!.OriginalString);
            var state = await TestServer.JsonAsync(first);
            Assert.Contains(state["state"]!.GetValue<string>(), new[] { "queued", "running", "ready" });
            Assert.Equal(3, state["pagesTotal"]!.GetValue<int>());
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await conversions.WaitForIdleAsync(timeout.Token);
        }
        else
        {
            // a reader opened the PDF before (another test) and the conversion finished already
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        var status = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{comicId}/conversion", Ct));
        Assert.Equal(("ready", 3, 3), (status["state"]!.GetValue<string>(), status["pagesDone"]!.GetValue<int>(), status["pagesTotal"]!.GetValue<int>()));

        using var cbz = await admin.GetAsync(url, Ct);
        Assert.Equal(HttpStatusCode.OK, cbz.StatusCode);
        Assert.Equal("application/zip", cbz.Content.Headers.ContentType!.MediaType);
        Assert.Equal("comic.cbz", cbz.Content.Headers.ContentDisposition!.FileNameStar ?? cbz.Content.Headers.ContentDisposition.FileName?.Trim('"'));
        var bytes = await cbz.Content.ReadAsByteArrayAsync(Ct);
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        Assert.Equal(["0001.jpg", "0002.jpg", "0003.jpg", "ComicInfo.xml"], zip.Entries.Select(entry => entry.FullName));
        Assert.All(zip.Entries.Where(entry => entry.Name.EndsWith(".jpg", StringComparison.Ordinal)), entry => Assert.Equal(entry.Length, entry.CompressedLength));
        using (var page = zip.GetEntry("0001.jpg")!.Open())
        using (var copy = new MemoryStream())
        {
            await page.CopyToAsync(copy, Ct);
            Assert.Equal(DocumentServer.FirstJpeg, copy.ToArray());
        }
        using var xml = zip.GetEntry("ComicInfo.xml")!.Open();
        var info = ComicInfoParser.Parse(xml)!;
        Assert.Equal("The PDF Title", info.Title);
        Assert.Equal("Pat Painter", info.Writer);
        Assert.Equal(3, info.PageCount);
        Assert.Equal("Opening", info.Pages.Single(page => page.Image == 0).Bookmark);
        Assert.Equal("FrontCover", info.Pages.Single(page => page.Image == 0).Type);
        Assert.Equal("Finale", info.Pages.Single(page => page.Image == 2).Bookmark);

        // ranges work
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 3);
        using var range = await admin.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.PartialContent, range.StatusCode);
        Assert.Equal("PK\u0003\u0004"u8.ToArray(), await range.Content.ReadAsByteArrayAsync(Ct));

        // and the pages now come from the CBZ, still byte-identical
        using var again = await admin.GetAsync($"/api/stripwolf/v1/books/{comicId}/pages/1", Ct);
        Assert.Equal(DocumentServer.FirstJpeg, await again.Content.ReadAsByteArrayAsync(Ct));
    }

    [Fact]
    public async Task An_epub_converts_and_a_text_epub_does_not()
    {
        using var admin = server.Admin();
        var epubId = server.Books["manga"];

        using (var start = await admin.PostAsync($"/api/stripwolf/v1/books/{epubId}/conversion", null, Ct))
        {
            Assert.True(start.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.OK, start.StatusCode.ToString());
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await server.Services.GetRequiredService<ConversionService>().WaitForIdleAsync(timeout.Token);
        using var cbz = await admin.GetAsync($"/api/stripwolf/v1/books/{epubId}/file?format=cbz", Ct);
        Assert.Equal(HttpStatusCode.OK, cbz.StatusCode);
        using var zip = new ZipArchive(new MemoryStream(await cbz.Content.ReadAsByteArrayAsync(Ct)), ZipArchiveMode.Read);
        Assert.Equal(["0001.jpg", "0002.jpg", "0003.jpg", "ComicInfo.xml"], zip.Entries.Select(entry => entry.FullName));

        using var novel = await admin.GetAsync($"/api/stripwolf/v1/books/{server.Books["novel"]}/file?format=cbz", Ct);
        Assert.Equal(HttpStatusCode.Conflict, novel.StatusCode);
        var status = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{server.Books["novel"]}/conversion", Ct));
        Assert.Equal("unsupported", status["state"]!.GetValue<string>());
        using var unknown = await admin.GetAsync($"/api/stripwolf/v1/books/{server.Books["comic"]}/file?format=pdf", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task Converted_files_and_pages_respect_library_access_and_download_rights()
    {
        using var reader = server.WithApiKey(server.ReaderKey);
        var comicId = server.Books["comic"];
        foreach (var url in new[]
        {
            $"/api/stripwolf/v1/books/{comicId}/pages/1",
            $"/api/stripwolf/v1/books/{comicId}/file",
            $"/api/stripwolf/v1/books/{comicId}/file?format=cbz",
            $"/api/stripwolf/v1/books/{comicId}/conversion",
        })
        {
            using var response = await reader.GetAsync(url, Ct);
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{url}: {response.StatusCode}");
        }
        using (var start = await reader.PostAsync($"/api/stripwolf/v1/books/{comicId}/conversion", null, Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, start.StatusCode);
        }

        using var noDownload = server.WithApiKey(server.NoDownloadKey);
        using (var cbz = await noDownload.GetAsync($"/api/stripwolf/v1/books/{comicId}/file?format=cbz", Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, cbz.StatusCode);
        }
        using (var start = await noDownload.PostAsync($"/api/stripwolf/v1/books/{comicId}/conversion", null, Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, start.StatusCode);
        }
        using var anonymous = server.Anonymous();
        using var none = await anonymous.GetAsync($"/api/stripwolf/v1/books/{comicId}/conversion", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, none.StatusCode);
    }

    [Fact]
    public async Task Capabilities_list_pdf_pages_and_cbz_conversion()
    {
        using var admin = server.Admin();
        var features = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/capabilities", Ct)))["features"]!.AsArray().Select(f => f!.GetValue<string>());
        Assert.Contains("pdfPages", features);
        Assert.Contains("cbzConversion", features);
    }
}

/// <summary>Library conversions (<c>convertToCbz</c>) on servers of their own</summary>
public class LibraryConversionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> LibraryAsync(HttpClient admin, object body) =>
        (await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", body, Ct)))["id"]!.GetValue<string>();

    private static async Task<JsonArray> BooksAsync(HttpClient client, string libraryId) =>
        (await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/books?library_id={libraryId}&size=50", Ct)))["content"]!.AsArray();

    [Fact]
    public async Task Convert_to_cbz_needs_a_write_folder_or_a_writable_root()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var readOnly = await LibraryAsync(admin, new { name = "Read only", root = server.LibraryPath });

        using (var noPlace = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "X", root = server.OtherLibraryPath, convertToCbz = true }, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, noPlace.StatusCode);
        }
        using (var patch = await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{readOnly}", new { convertToCbz = true }, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, patch.StatusCode);
            Assert.Contains("writePath", JsonNode.Parse(await patch.Content.ReadAsStringAsync(Ct))!["message"]!.GetValue<string>(), StringComparison.Ordinal);
        }
        // the write folder must not overlap the library's own root, another library or the data folder, and must be absolute
        foreach (var bad in new[] { Path.Combine(server.LibraryPath, "extra"), server.OtherLibraryPath, Path.Combine(server.Root, "data", "x"), "relative/path" })
        {
            var other = await LibraryAsync(admin, new { name = "Other", root = server.OtherLibraryPath });
            using var refused = await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{readOnly}", new { convertToCbz = true, writePath = bad }, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            (await admin.DeleteAsync($"/api/stripwolf/v1/admin/libraries/{other}", Ct)).EnsureSuccessStatusCode();
        }
        // a root may not move into another library's write folder either
        var extra = Path.Combine(server.Root, "extra");
        using (var ok = await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{readOnly}", new { convertToCbz = true, writePath = extra }, Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
        }
        Assert.True(Directory.Exists(extra)); // created, its parent exists
        // a write folder that goes away is named on the Conversions page, as a code the browser translates
        Directory.Delete(extra);
        var problem = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/conversions", Ct)))["targetProblems"]!.AsArray().Single()!;
        Assert.Equal((readOnly, "WRITE_FOLDER_MISSING", extra), (problem["libraryId"]!.GetValue<string>(), problem["code"]!.GetValue<string>(), problem["folder"]!.GetValue<string>()));
        Assert.Contains("does not exist", problem["reason"]!.GetValue<string>(), StringComparison.Ordinal);
        Directory.CreateDirectory(extra);
        Assert.Empty((await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/conversions", Ct)))["targetProblems"]!.AsArray());
        using (var inside = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Inside", root = extra }, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, inside.StatusCode);
        }
        var library = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/libraries/{readOnly}", Ct));
        Assert.Equal((true, extra, false), (library["convertToCbz"]!.GetValue<bool>(), library["writePath"]!.GetValue<string>(), library["convertTextBooks"]!.GetValue<bool>()));
        // making a library read-only while it converts into its root needs a write folder
        var selfConverting = await LibraryAsync(admin, new { name = "Self", root = Path.Combine(server.Root, "self"), writable = true, convertToCbz = true });
        using (var unwritable = await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{selfConverting}", new { writable = false }, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, unwritable.StatusCode);
        }
        // "" clears the write folder (refused here: the library converts and is read-only)
        using (var cleared = await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{readOnly}", new { writePath = "" }, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, cleared.StatusCode);
        }
        using (var cleared = await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{readOnly}", new { writePath = "", convertToCbz = false }, Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, cleared.StatusCode);
        }
        Assert.Null((await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/libraries/{readOnly}", Ct)))["writePath"]);
        // the client API says only that new books can go into it (acceptsUploads), not where; the settings are the admin API's
        Assert.False((await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/libraries/{readOnly}", Ct)))["acceptsUploads"]!.GetValue<bool>());
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{readOnly}", new { writePath = extra }, Ct)).EnsureSuccessStatusCode();
        var readerKey = await DocumentTests.UserAsync(server, admin, "reader@example.com", ["PAGE_STREAMING"], null);
        using var reader = server.WithApiKey(readerKey);
        var seen = await TestServer.JsonAsync(await reader.GetAsync($"/api/stripwolf/v1/libraries/{readOnly}", Ct));
        Assert.True(seen["acceptsUploads"]!.GetValue<bool>());
        Assert.Null(seen["writePath"]);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync($"/api/stripwolf/v1/admin/libraries/{readOnly}", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_read_only_library_converts_into_its_write_folder_once_and_again_when_the_source_changes()
    {
        using var server = new TestServer();
        var key = await UploadServer.ClaimAndKeyAsync(server);
        using var admin = server.WithApiKey(key);
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Saga"));
        var pdfPath = Path.Combine(server.LibraryPath, "Saga", "Saga 1.pdf");
        File.WriteAllBytes(pdfPath, DocumentServer.ComicPdf());
        File.WriteAllBytes(Path.Combine(server.LibraryPath, "Saga", "Saga 2.epub"), DocumentServer.ComicEpub());
        File.WriteAllBytes(Path.Combine(server.LibraryPath, "Saga", "Notes.pdf"), TestPdf.Text(2));
        File.WriteAllBytes(Path.Combine(server.LibraryPath, "Saga", "Novel.epub"), TestEpub.Novel(2));
        var writePath = Path.Combine(server.Root, "extra");
        var source = await LibraryAsync(admin, new { name = "Source", root = server.LibraryPath, convertToCbz = true, writePath });
        await DocumentTests.SettleAsync(server);

        var stored = Path.Combine(writePath, ".stripwolf-converted", "Saga");
        var converted = Directory.GetFiles(writePath, "*.cbz", SearchOption.AllDirectories).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(["Saga 1.pdf.cbz", "Saga 2.epub.cbz"], converted); // text books are not converted (convertTextBooks is off)
        // the books stay where they are: same library, same series, listed, now presented as their CBZ with the original described;
        // the text books are ignored files
        var books = await BooksAsync(admin, source);
        Assert.Equal([("Saga 1", "application/zip", "application/pdf"), ("Saga 2", "application/zip", "application/epub+zip")],
            books.Select(book => (book!["name"]!.GetValue<string>(), book["media"]!["mediaType"]!.GetValue<string>(),
                book["original"]!["mediaType"]!.GetValue<string>())).Order());
        var ignored = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/ignored?library_id={source}", Ct)))["content"]!.AsArray();
        Assert.Equal(["Saga/Notes.pdf", "Saga/Novel.epub"], ignored.Select(file => file!["path"]!.GetValue<string>()).Order());
        Assert.True(File.Exists(pdfPath));
        var bookId = books.Single(book => book!["name"]!.GetValue<string>() == "Saga 1")!["id"]!.GetValue<string>();
        var state = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{bookId}/file-state", Ct));
        Assert.True(state["converted"]!.GetValue<bool>());
        Assert.Null(state["supersedes"]);

        // a rescan converts nothing twice
        var before = File.GetLastWriteTimeUtc(Path.Combine(stored, "Saga 1.pdf.cbz"));
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{source}/scan?deep=true", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        Assert.Equal(before, File.GetLastWriteTimeUtc(Path.Combine(stored, "Saga 1.pdf.cbz")));
        Assert.Equal(2, (await BooksAsync(admin, source)).Count);

        // the stored CBZ is the default download (both APIs) and what ?format=cbz and ?rendition=cbz send; ?rendition=original the PDF
        var cbzBytes = await File.ReadAllBytesAsync(Path.Combine(stored, "Saga 1.pdf.cbz"), Ct);
        var saga1Before = books.Single(book => book!["name"]!.GetValue<string>() == "Saga 1")!;
        Assert.Equal(cbzBytes.Length, saga1Before["sizeBytes"]!.GetValue<long>());
        Assert.Equal("DIVINA", saga1Before["media"]!["mediaProfile"]!.GetValue<string>());
        Assert.Equal(new FileInfo(pdfPath).Length, saga1Before["original"]!["sizeBytes"]!.GetValue<long>());
        foreach (var url in new[] { $"/api/stripwolf/v1/books/{bookId}/file", $"/api/stripwolf/v1/books/{bookId}/file/Saga%201.cbz",
            $"/api/stripwolf/v1/books/{bookId}/file?format=cbz", $"/api/stripwolf/v1/books/{bookId}/file?rendition=cbz", $"/api/v1/books/{bookId}/file" })
        {
            using var cbz = await admin.GetAsync(url, Ct);
            Assert.Equal(HttpStatusCode.OK, cbz.StatusCode);
            Assert.Equal("application/zip", cbz.Content.Headers.ContentType!.MediaType);
            Assert.Equal("Saga 1.cbz", cbz.Content.Headers.ContentDisposition!.FileNameStar);
            Assert.Equal(cbzBytes, await cbz.Content.ReadAsByteArrayAsync(Ct));
        }
        using (var pdf = await admin.GetAsync($"/api/stripwolf/v1/books/{bookId}/file?rendition=original", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
            Assert.Equal("application/pdf", pdf.Content.Headers.ContentType!.MediaType);
            Assert.Equal(await File.ReadAllBytesAsync(pdfPath, Ct), await pdf.Content.ReadAsByteArrayAsync(Ct));
        }
        foreach (var url in new[] { $"/api/stripwolf/v1/books/{bookId}/file?rendition=pdf", $"/api/stripwolf/v1/books/{bookId}/file?format=cbz&rendition=original" })
        {
            using var wrong = await admin.GetAsync(url, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        }
        // the Komga API presents the book the same way, without the StripWolf field
        var komga = await TestServer.JsonAsync(await admin.GetAsync($"/api/v1/books/{bookId}", Ct));
        Assert.Equal("application/zip", komga["media"]!["mediaType"]!.GetValue<string>());
        Assert.Equal("DIVINA", komga["media"]!["mediaProfile"]!.GetValue<string>());
        Assert.Equal(cbzBytes.Length, komga["sizeBytes"]!.GetValue<long>());
        Assert.False(komga.AsObject().ContainsKey("original"));
        // the renditions: the stored CBZ first, as the default
        var renditions = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{bookId}/renditions", Ct)))["renditions"]!.AsArray();
        Assert.Equal([("cbz", "application/zip", "Saga 1.cbz", (long?)cbzBytes.Length, "ready", true), ("original", "application/pdf", "Saga 1.pdf", new FileInfo(pdfPath).Length, "ready", false)],
            renditions.Select(r => (r!["rendition"]!.GetValue<string>(), r["mediaType"]!.GetValue<string>(), r["fileName"]!.GetValue<string>(),
                r["sizeBytes"]?.GetValue<long>(), r["state"]!.GetValue<string>(), r["default"]!.GetValue<bool>())));
        Assert.Equal($"api/stripwolf/v1/books/{bookId}/file?rendition=original", renditions[1]!["url"]!.GetValue<string>());

        // a changed source is converted again, replacing the old CBZ (same book, now with 4 pages)
        File.WriteAllBytes(pdfPath, TestPdf.Images([.. Enumerable.Range(0, 4).Select(_ => (CoreTestFiles.Jpeg(300, 450), 300, 450))]));
        File.SetLastWriteTimeUtc(pdfPath, DateTime.UtcNow.AddMinutes(1));
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{source}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        var after = await BooksAsync(admin, source);
        Assert.Equal(2, after.Count);
        var saga1 = after.Single(book => book!["name"]!.GetValue<string>() == "Saga 1")!;
        Assert.Equal(bookId, saga1["id"]!.GetValue<string>());
        Assert.Equal(4, saga1["media"]!["pagesCount"]!.GetValue<int>());
        Assert.True(File.GetLastWriteTimeUtc(Path.Combine(stored, "Saga 1.pdf.cbz")) > before);
        using (var zip = System.IO.Compression.ZipFile.OpenRead(Path.Combine(stored, "Saga 1.pdf.cbz")))
        {
            Assert.Equal(4, zip.Entries.Count(entry => entry.Name.EndsWith(".jpg", StringComparison.Ordinal)));
        }

        // an original that is gone takes its CBZ with it at the next conversion pass
        File.Delete(Path.Combine(server.LibraryPath, "Saga", "Saga 2.epub"));
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{source}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        Assert.Equal(["Saga 1.pdf.cbz"], Directory.GetFiles(writePath, "*.cbz", SearchOption.AllDirectories).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_writable_library_without_write_folder_converts_into_its_root_and_text_pdfs_only_when_asked()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Solo"));
        File.WriteAllBytes(Path.Combine(server.LibraryPath, "Solo", "Solo.pdf"), DocumentServer.ComicPdf());
        File.WriteAllBytes(Path.Combine(server.LibraryPath, "Solo", "Words.pdf"), TestPdf.Text(2));
        var library = await LibraryAsync(admin, new { name = "Self", root = server.LibraryPath, writable = true, convertToCbz = true });
        await DocumentTests.SettleAsync(server);

        var stored = Path.Combine(server.LibraryPath, ".stripwolf-converted", "Solo");
        Assert.True(File.Exists(Path.Combine(stored, "Solo.pdf.cbz")));
        Assert.True(File.Exists(Path.Combine(server.LibraryPath, "Solo", "Solo.pdf")));
        Assert.False(File.Exists(Path.Combine(stored, "Words.pdf.cbz")));
        var books = (await BooksAsync(admin, library)).Select(book => (book!["name"]!.GetValue<string>(), book["media"]!["mediaType"]!.GetValue<string>())).Order().ToList();
        Assert.Equal([("Solo", "application/zip")], books); // the text PDF is an ignored file; the CBZ is not a book of its own

        // convertTextBooks alone does nothing: text books are not in the catalogue
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{library}", new { convertTextBooks = true }, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        Assert.False(File.Exists(Path.Combine(stored, "Words.pdf.cbz")));
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{library}", new { includeTextBooks = true }, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        Assert.True(File.Exists(Path.Combine(stored, "Words.pdf.cbz")));
        Assert.Equal(2, (await BooksAsync(admin, library)).Count);
    }
}
