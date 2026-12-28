using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Tests.Core;
using StripWolf.Server.Tests.Shared;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// Conversion right after the scan (StripWolf:ConvertOnScan, docs/architecture.md "PDF and EPUB"): ahead of time into the converted
/// cache for libraries without a conversion target, the convertToCbz default, the pinned share of the cache, restart resume and the
/// admin view (<c>/api/stripwolf/v1/admin/conversions</c>).
/// </summary>
public class ConvertOnScanTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TestServer Server(TestServer? previous = null)
    {
        var server = new TestServer(previous);
        server.Settings["StripWolf:ConvertOnScan"] = "true";
        server.Settings["StripWolf:PdfRenderLongEdge"] = "1000";
        return server;
    }

    private static string ConvertedFolder(TestServer server) => Path.Combine(server.DataPath, "cache", "converted");

    private static List<string> Pinned(TestServer server) =>
        Directory.Exists(ConvertedFolder(server))
            ? Directory.GetFiles(ConvertedFolder(server), "*.pinned.cbz").Select(path => Path.GetFileName(path)).Order().ToList()
            : [];

    private static async Task<JsonNode> LibraryAsync(HttpClient admin, object body)
    {
        using var response = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", body, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await TestServer.JsonAsync(response);
    }

    private static async Task<Dictionary<string, string>> BookIdsAsync(HttpClient client, string libraryId) =>
        (await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/books?library_id={libraryId}&unpaged=true", Ct)))["content"]!.AsArray()
            .ToDictionary(book => book!["name"]!.GetValue<string>(), book => book!["id"]!.GetValue<string>());

    private static async Task<JsonNode> OverviewAsync(HttpClient admin) =>
        await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/conversions", Ct));

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out waiting for " + what);
            await Task.Delay(100, Ct);
        }
    }

    private static void WriteSaga(TestServer server)
    {
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Saga"));
        File.WriteAllBytes(Path.Combine(server.LibraryPath, "Saga", "Saga 1.pdf"), DocumentServer.ComicPdf());
        File.WriteAllBytes(Path.Combine(server.LibraryPath, "Saga", "Saga 2.epub"), DocumentServer.ComicEpub());
        File.WriteAllBytes(Path.Combine(server.LibraryPath, "Saga", "Notes.pdf"), TestPdf.Text(2));
    }

    [Fact]
    public async Task A_pause_holds_a_running_conversion_between_two_pages_until_someone_asks_for_the_book()
    {
        using var server = Server();
        // scans over the pixel limit are drawn, not passed through: the book takes seconds
        server.Settings["StripWolf:MaxImagePixels"] = "1000000";
        var jpeg = CoreTestFiles.Jpeg(1500, 2200, new SixLabors.ImageSharp.PixelFormats.Rgba32(40, 90, 200));
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Saga"));
        File.WriteAllBytes(Path.Combine(server.LibraryPath, "Saga", "Saga 1.pdf"), TestPdf.Images([.. Enumerable.Repeat((jpeg, 1500, 2200), 200)]));
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        await LibraryAsync(admin, new { name = "Docs", root = server.LibraryPath });
        async Task<int> PagesDoneAsync() => (await OverviewAsync(admin))["current"]?["pagesDone"]?.GetValue<int>() ?? 0;
        await WaitUntilAsync(async () => await PagesDoneAsync() > 0, "the conversion to start");

        (await admin.PostAsync("/api/stripwolf/v1/admin/tasks/pause", null, Ct)).EnsureSuccessStatusCode();
        // the page being drawn is finished, then nothing moves
        await Task.Delay(1000, Ct);
        var held = await PagesDoneAsync();
        Assert.InRange(held, 1, 199);
        await Task.Delay(1500, Ct);
        Assert.Equal(held, await PagesDoneAsync());
        Assert.Empty(Pinned(server));

        // someone asks for this very book: it goes on although the pause stays
        var id = (await OverviewAsync(admin))["current"]!["bookId"]!.GetValue<string>();
        (await admin.PostAsync($"/api/stripwolf/v1/admin/conversions/{id}", null, Ct)).EnsureSuccessStatusCode();
        await WaitUntilAsync(async () => await PagesDoneAsync() > held || (await OverviewAsync(admin))["current"] is null, "the conversion to go on");
        (await admin.PostAsync("/api/stripwolf/v1/admin/tasks/resume", null, Ct)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task A_scan_converts_comic_pdfs_and_epubs_ahead_of_time_into_the_cache()
    {
        using var server = Server();
        WriteSaga(server);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        // no writable place for CBZs: convertToCbz stays off, the CBZs go to the cache
        var library = await LibraryAsync(admin, new { name = "Docs", root = server.LibraryPath });
        Assert.False(library["convertToCbz"]!.GetValue<bool>());
        var libraryId = library["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);

        var books = await BookIdsAsync(admin, libraryId);
        Assert.Equal(["Saga 1", "Saga 2"], books.Keys.Order()); // the text PDF is not in the catalogue and not converted
        Assert.Equal(2, Pinned(server).Count);
        Assert.All(Pinned(server), name => Assert.True(name.StartsWith(books["Saga 1"] + "-", StringComparison.Ordinal) || name.StartsWith(books["Saga 2"] + "-", StringComparison.Ordinal)));
        foreach (var id in books.Values)
        {
            var status = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{id}/conversion", Ct));
            Assert.Equal("ready", status["state"]!.GetValue<string>());
        }
        // pages of the PDF now come from the CBZ, and the CBZ download needs no waiting
        using (var cbz = await admin.GetAsync($"/api/stripwolf/v1/books/{books["Saga 1"]}/file?format=cbz", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, cbz.StatusCode);
        }

        var overview = await OverviewAsync(admin);
        Assert.True(overview["convertOnScan"]!.GetValue<bool>());
        Assert.Equal(0, overview["waiting"]!.GetValue<int>());
        Assert.Null(overview["current"]);
        Assert.Equal(0, overview["notPreConverted"]!.GetValue<int>());
        Assert.Empty(overview["failures"]!.AsArray());
        Assert.True(overview["pinnedBytes"]!.GetValue<long>() > 0);
        Assert.Equal(overview["cacheMaxBytes"]!.GetValue<long>() / 5 * 4, overview["pinnedMaxBytes"]!.GetValue<long>());

        // the history: both books, after the scan, into the kept part of the cache
        var history = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/conversions/history", Ct)))["content"]!.AsArray();
        Assert.Equal(["Saga 1", "Saga 2"], history.Select(entry => entry!["bookName"]!.GetValue<string>()).Order());
        Assert.All(history, entry =>
        {
            Assert.Equal("SCAN", entry!["reason"]!.GetValue<string>());
            Assert.Equal("CACHE_PINNED", entry["destination"]!.GetValue<string>());
            Assert.Equal("Docs", entry["libraryName"]!.GetValue<string>());
            Assert.True(entry["bytes"]!.GetValue<long>() > 0);
            Assert.True(entry["pages"]!.GetValue<int>() > 0);
            Assert.Null(entry["error"]);
        });
        Assert.Contains(history, entry => entry!["source"]!.GetValue<string>() == "PDF");
        Assert.Contains(history, entry => entry!["source"]!.GetValue<string>() == "EPUB");
        // of one library: the book's, or none
        var historyLibrary = history[0]!["libraryId"]!.GetValue<string>();
        Assert.Equal(2, (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/conversions/history?library_id={historyLibrary}", Ct)))["content"]!.AsArray().Count);
        Assert.Empty((await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/conversions/history?library_id=other", Ct)))["content"]!.AsArray());
        // paging: newest first, the cursor leads to the older one
        var first = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/conversions/history?size=1", Ct));
        Assert.Single(first["content"]!.AsArray());
        var before = first["nextBefore"]!.GetValue<long>();
        var second = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/conversions/history?size=1&before={before}", Ct));
        Assert.True(second["content"]![0]!["id"]!.GetValue<long>() < before);
        Assert.Null(second["nextBefore"]);

        // a rescan converts nothing twice
        var times = Pinned(server).ToDictionary(name => name, name => File.GetLastWriteTimeUtc(Path.Combine(ConvertedFolder(server), name)));
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan?deep=true", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        Assert.Equal(times, Pinned(server).ToDictionary(name => name, name => File.GetLastWriteTimeUtc(Path.Combine(ConvertedFolder(server), name))));

        // the admin view is for admins only
        var readerKey = await DocumentTests.UserAsync(server, admin, "reader@example.com", ["PAGE_STREAMING", "FILE_DOWNLOAD"], null);
        using var reader = server.WithApiKey(readerKey);
        using (var forbidden = await reader.GetAsync("/api/stripwolf/v1/admin/conversions", Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        }
        using (var forbidden = await reader.PostAsync($"/api/stripwolf/v1/admin/conversions/{books["Saga 1"]}", null, Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        }
        using (var unknown = await admin.PostAsync("/api/stripwolf/v1/admin/conversions/0000000000000", null, Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        }
    }

    [Fact]
    public async Task A_pdf_over_the_image_limit_fails_and_converts_when_an_admin_tries_it_anyway()
    {
        using var server = Server();
        // scaled down: a page image of 60 000 pixels that must be decoded in full, against a limit of 20 000 (raised: 80 000)
        server.Settings["StripWolf:MaxImagePixels"] = "20000";
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Scans"));
        File.WriteAllBytes(Path.Combine(server.LibraryPath, "Scans", "Scans 1.pdf"), TestPdf.RawGrayImage(200, 300));
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var libraryId = (await LibraryAsync(admin, new { name = "Docs", root = server.LibraryPath }))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);
        var book = (await BookIdsAsync(admin, libraryId))["Scans 1"];
        (await admin.PostAsync($"/api/stripwolf/v1/books/{book}/conversion", null, Ct)).Dispose();
        await DocumentTests.SettleAsync(server);

        var failure = (await OverviewAsync(admin))["failures"]!.AsArray().Single()!;
        Assert.Equal(book, failure["bookId"]!.GetValue<string>());
        Assert.Contains("limit of 20000", failure["reason"]!.GetValue<string>());
        Assert.True(failure["overLimit"]!.GetValue<bool>());
        Assert.False(failure["raisedLimits"]!.GetValue<bool>());

        // a plain retry fails the same way; "try anyway" converts it
        (await admin.PostAsync($"/api/stripwolf/v1/admin/conversions/{book}", null, Ct)).Dispose();
        await DocumentTests.SettleAsync(server);
        Assert.Single((await OverviewAsync(admin))["failures"]!.AsArray());
        using (var tryAnyway = await admin.PostAsync($"/api/stripwolf/v1/admin/conversions/{book}?raisedLimits=true", null, Ct))
        {
            Assert.True(tryAnyway.IsSuccessStatusCode, tryAnyway.StatusCode.ToString());
        }
        await DocumentTests.SettleAsync(server);
        Assert.Empty((await OverviewAsync(admin))["failures"]!.AsArray());
        var status = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{book}/conversion", Ct));
        Assert.Equal("ready", status["state"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_failed_library_conversion_is_reported_and_leaves_no_folder_behind()
    {
        using var server = Server();
        server.Settings["StripWolf:MaxImagePixels"] = "20000";
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Scans"));
        File.WriteAllBytes(Path.Combine(server.LibraryPath, "Scans", "Scans 1.pdf"), TestPdf.RawGrayImage(200, 300));
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var writePath = Path.Combine(server.Root, "extra");
        var libraryId = (await LibraryAsync(admin, new { name = "Docs", root = server.LibraryPath, writePath }))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);

        Assert.Single((await OverviewAsync(admin))["failures"]!.AsArray());
        Assert.True(Directory.Exists(writePath));
        Assert.Empty(Directory.GetFileSystemEntries(writePath));

        // the book says so too, with the reason
        var book = (await BookIdsAsync(admin, libraryId))["Scans 1"];
        var status = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{book}/conversion", Ct));
        Assert.Equal("failed", status["state"]!.GetValue<string>());
        Assert.Contains("limit of 20000", status["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task New_libraries_convert_into_their_write_folder_by_default_and_the_books_stay_the_same()
    {
        using var server = Server();
        WriteSaga(server);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var writePath = Path.Combine(server.Root, "extra");
        var writable = await LibraryAsync(admin, new { name = "Writable", root = Path.Combine(server.Root, "writable"), writable = true });
        Assert.True(writable["convertToCbz"]!.GetValue<bool>(), "a writable library converts into its root by default");
        var source = await LibraryAsync(admin, new { name = "Source", root = server.LibraryPath, writePath });
        Assert.True(source["convertToCbz"]!.GetValue<bool>(), "a library with a write folder converts by default");
        Assert.Equal(writePath, source["writePath"]!.GetValue<string>());
        // an explicit false stays false (Komga clients send the field)
        var explicitOff = await LibraryAsync(admin, new { name = "Off", root = server.OtherLibraryPath, writable = true, convertToCbz = false });
        Assert.False(explicitOff["convertToCbz"]!.GetValue<bool>());
        await DocumentTests.SettleAsync(server);

        // the CBZs are in the write folder's hidden folder, laid out like the library; the root is never touched
        var converted = Path.Combine(writePath, ".stripwolf-converted", "Saga");
        Assert.Equal(["Saga 1.cbz", "Saga 2.cbz"], Directory.GetFiles(writePath, "*.cbz", SearchOption.AllDirectories).Select(Path.GetFileName).Order());
        Assert.True(File.Exists(Path.Combine(converted, "Saga 1.cbz")));
        Assert.Empty(Directory.GetFiles(server.LibraryPath, "*.cbz", SearchOption.AllDirectories));
        Assert.Empty(Pinned(server)); // stored in the library, not in the cache

        // the books stay the books of their library and series: no new book, nothing hidden
        var sourceId = source["id"]!.GetValue<string>();
        var books = await BookIdsAsync(admin, sourceId);
        Assert.Equal(["Saga 1", "Saga 2"], books.Keys.Order());
        var file = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{books["Saga 1"]}/file-state", Ct));
        Assert.True(file["converted"]!.GetValue<bool>());
        Assert.False(file["writable"]!.GetValue<bool>()); // the original lies in the read-only root
        var status = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{books["Saga 1"]}/conversion", Ct));
        Assert.Equal("ready", status["state"]!.GetValue<string>());
        using (var cbz = await admin.GetAsync($"/api/stripwolf/v1/books/{books["Saga 1"]}/file?format=cbz", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, cbz.StatusCode);
            Assert.Equal(new FileInfo(Path.Combine(converted, "Saga 1.cbz")).Length, (await cbz.Content.ReadAsByteArrayAsync(Ct)).Length);
        }
        using (var page = await admin.GetAsync($"/api/stripwolf/v1/books/{books["Saga 1"]}/pages/1", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        }

        // the history says where each CBZ landed
        var history = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/conversions/history", Ct)))["content"]!.AsArray();
        Assert.Equal(2, history.Count);
        Assert.All(history, entry =>
        {
            Assert.Equal("LIBRARY", entry!["destination"]!.GetValue<string>());
            Assert.Equal("Source", entry["libraryName"]!.GetValue<string>());
            Assert.StartsWith(".stripwolf-converted/Saga/Saga ", entry["targetFile"]!.GetValue<string>());
        });

        // a rescan converts nothing again, and finds no new books in the write folder
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{sourceId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        Assert.Equal(2, (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/conversions/history", Ct)))["content"]!.AsArray().Count);
        Assert.Equal(books, await BookIdsAsync(admin, sourceId));
    }

    [Fact]
    public async Task A_database_that_forgot_its_conversions_takes_the_stored_cbzs_as_they_are()
    {
        using var server = Server();
        WriteSaga(server);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var writePath = Path.Combine(server.Root, "extra");
        var first = (await LibraryAsync(admin, new { name = "Source", root = server.LibraryPath, writePath }))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);
        var cbz = Path.Combine(writePath, ".stripwolf-converted", "Saga", "Saga 1.cbz");
        var time = File.GetLastWriteTimeUtc(cbz);

        // the library is added again (a new database would do the same): the CBZs already there are used, nothing is converted twice
        (await admin.DeleteAsync($"/api/stripwolf/v1/admin/libraries/{first}", Ct)).EnsureSuccessStatusCode();
        var second = (await LibraryAsync(admin, new { name = "Source", root = server.LibraryPath, writePath }))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);
        Assert.Equal(time, File.GetLastWriteTimeUtc(cbz));
        // (the history lists the libraries that exist: the first library's two conversions are gone with it, and none is new)
        Assert.Empty((await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/conversions/history", Ct)))["content"]!.AsArray());
        var books = await BookIdsAsync(admin, second);
        Assert.True((await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{books["Saga 1"]}/file-state", Ct)))["converted"]!.GetValue<bool>());
    }

    private static byte[] Pdf(int pages) =>
        TestPdf.Images([.. Enumerable.Range(0, pages).Select(_ => (CoreTestFiles.Jpeg(300, 450), 300, 450))]);

    private static int PagesIn(string cbz)
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(cbz);
        return zip.Entries.Count(entry => entry.Name.EndsWith(".jpg", StringComparison.Ordinal));
    }

    private static List<string?> Names(string folder) => [.. Directory.GetFiles(folder, "*.cbz").Select(Path.GetFileName).Order(StringComparer.Ordinal)];

    private static async Task ScanAsync(TestServer server, HttpClient admin, string libraryId)
    {
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
    }

    /// <summary>The page count of the CBZ each book is served from, by the original's file name</summary>
    private static async Task<Dictionary<string, int>> ServedPagesAsync(TestServer server, HttpClient admin, string libraryId)
    {
        var books = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books?library_id={libraryId}&unpaged=true", Ct)))["content"]!.AsArray();
        var served = new Dictionary<string, int>();
        foreach (var book in books.Where(book => !book!["deleted"]!.GetValue<bool>()))
        {
            using var response = await admin.GetAsync($"/api/stripwolf/v1/books/{book!["id"]!.GetValue<string>()}/file?rendition=cbz", Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var copy = Path.Combine(server.Root, Guid.NewGuid().ToString("N"));
            await File.WriteAllBytesAsync(copy, await response.Content.ReadAsByteArrayAsync(Ct), Ct);
            served.Add(Path.GetFileName(book["url"]!.GetValue<string>()), PagesIn(copy));
        }
        return served;
    }

    [Fact]
    public async Task Books_that_differ_only_in_the_extension_each_keep_their_own_cbz()
    {
        using var server = Server();
        var saga = Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Saga")).FullName;
        File.WriteAllBytes(Path.Combine(saga, "Saga 1.pdf"), Pdf(5));
        File.WriteAllBytes(Path.Combine(saga, "Saga 1.epub"), DocumentServer.ComicEpub());
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var writePath = Path.Combine(server.Root, "extra");
        var id = (await LibraryAsync(admin, new { name = "Source", root = server.LibraryPath, writePath }))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);

        // the first one converted has the plain name, the other one its whole file name
        var stored = Path.Combine(writePath, ".stripwolf-converted", "Saga");
        var pdfIsPlain = PagesIn(Path.Combine(stored, "Saga 1.cbz")) == 5;
        var (plain, other) = pdfIsPlain ? ("Saga 1.pdf", "Saga 1.epub") : ("Saga 1.epub", "Saga 1.pdf");
        Assert.Equal(new[] { "Saga 1.cbz", other + ".cbz" }.Order(StringComparer.Ordinal), Names(stored));
        var served = await ServedPagesAsync(server, admin, id);
        Assert.Equal(5, served["Saga 1.pdf"]);
        Assert.NotEqual(5, served["Saga 1.epub"]);

        // a database that forgot them gives each book its own CBZ back, without converting
        var times = Directory.GetFiles(stored).ToDictionary(file => file, File.GetLastWriteTimeUtc);
        (await admin.DeleteAsync($"/api/stripwolf/v1/admin/libraries/{id}", Ct)).EnsureSuccessStatusCode();
        id = (await LibraryAsync(admin, new { name = "Source", root = server.LibraryPath, writePath }))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);
        Assert.Equal(times, Directory.GetFiles(stored).ToDictionary(file => file, File.GetLastWriteTimeUtc));
        Assert.Equal(served, await ServedPagesAsync(server, admin, id));

        // the original with the plain name goes: its CBZ goes with it, and the other book's takes over the name that is free now
        File.Delete(Path.Combine(saga, plain));
        await ScanAsync(server, admin, id);
        Assert.Equal(["Saga 1.cbz"], Names(stored));
        Assert.Equal(served[other], (await ServedPagesAsync(server, admin, id))[other]);
    }

    [Fact]
    public async Task A_book_that_takes_the_place_of_another_format_does_not_get_its_cbz()
    {
        using var server = Server();
        var saga = Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Saga")).FullName;
        File.WriteAllBytes(Path.Combine(saga, "Saga 1.pdf"), Pdf(5));
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var writePath = Path.Combine(server.Root, "extra");
        var id = (await LibraryAsync(admin, new { name = "Source", root = server.LibraryPath, writePath }))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);
        var stored = Path.Combine(writePath, ".stripwolf-converted", "Saga");
        Assert.Equal(5, PagesIn(Path.Combine(stored, "Saga 1.cbz")));

        // older than the CBZ of the PDF, which must not be taken for its own
        var pdf = File.ReadAllBytes(Path.Combine(saga, "Saga 1.pdf"));
        var pdfTime = File.GetLastWriteTimeUtc(Path.Combine(saga, "Saga 1.pdf"));
        File.Delete(Path.Combine(saga, "Saga 1.pdf"));
        File.WriteAllBytes(Path.Combine(saga, "Saga 1.epub"), DocumentServer.ComicEpub());
        File.SetLastWriteTimeUtc(Path.Combine(saga, "Saga 1.epub"), DateTime.UtcNow.AddDays(-1));
        await ScanAsync(server, admin, id);
        Assert.Equal(["Saga 1.cbz"], Names(stored));
        Assert.NotEqual(5, (await ServedPagesAsync(server, admin, id))["Saga 1.epub"]);

        // the PDF comes back exactly as it was: it gets a CBZ of its own again, not the EPUB's
        File.WriteAllBytes(Path.Combine(saga, "Saga 1.pdf"), pdf);
        File.SetLastWriteTimeUtc(Path.Combine(saga, "Saga 1.pdf"), pdfTime);
        await ScanAsync(server, admin, id);
        Assert.Equal(["Saga 1.cbz", "Saga 1.pdf.cbz"], Names(stored));
        Assert.Equal(5, (await ServedPagesAsync(server, admin, id))["Saga 1.pdf"]);
    }

    /// <summary>Makes a stored CBZ what an older version left: named after the whole file name, without a note of the original</summary>
    private static void MakeOld(string stored, string now, string old)
    {
        var bytes = File.ReadAllBytes(Path.Combine(stored, now));
        File.Delete(Path.Combine(stored, now));
        File.WriteAllBytes(Path.Combine(stored, old), bytes);
        using (var zip = System.IO.Compression.ZipFile.Open(Path.Combine(stored, old), System.IO.Compression.ZipArchiveMode.Update))
        {
            zip.Comment = "";
        }
        Assert.Null(StripWolf.Server.Files.Archives.CbzOriginalMark.Read(Path.Combine(stored, old)));
    }

    /// <summary>Records a stored CBZ under another path, as an older version did</summary>
    private static async Task RecordOldAsync(TestServer server, string bookId, string file)
    {
        var conversions = server.Services.GetRequiredService<StripWolf.Server.Application.Persistence.IConversionRepository>();
        var stamp = (await conversions.GetStoredAsync(bookId, Ct))!.Stamp!;
        await conversions.RecordAsync(bookId, file, stamp, 1, Ct);
    }

    [Fact]
    public async Task Cbzs_with_the_long_name_of_older_versions_are_renamed_without_converting_again()
    {
        using var server = Server();
        var saga = Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Saga")).FullName;
        File.WriteAllBytes(Path.Combine(saga, "Saga 1.pdf"), Pdf(5));
        File.WriteAllBytes(Path.Combine(saga, "Saga 2.epub"), DocumentServer.ComicEpub());
        File.WriteAllBytes(Path.Combine(saga, "Saga 3.pdf"), Pdf(2));
        File.WriteAllBytes(Path.Combine(saga, "Saga 3.epub"), DocumentServer.ComicEpub());
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var writePath = Path.Combine(server.Root, "extra");
        var id = (await LibraryAsync(admin, new { name = "Source", root = server.LibraryPath, writePath }))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);
        async Task<Dictionary<string, string>> IdsAsync() =>
            (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books?library_id={id}&unpaged=true", Ct)))["content"]!.AsArray()
                .ToDictionary(book => Path.GetFileName(book!["url"]!.GetValue<string>()), book => book!["id"]!.GetValue<string>());
        var books = await IdsAsync();
        var served = await ServedPagesAsync(server, admin, id);
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{books["Saga 1.pdf"]}/read-progress", new { page = 2 }, Ct)).EnsureSuccessStatusCode();
        var stored = Path.Combine(writePath, ".stripwolf-converted", "Saga");
        var conversions = server.Services.GetRequiredService<StripWolf.Server.Application.Persistence.IConversionRepository>();
        foreach (var (name, book) in books)
        {
            var file = (await conversions.GetStoredAsync(book, Ct))!.File;
            if (Path.GetFileName(file) != name + ".cbz")
            {
                MakeOld(stored, Path.GetFileName(file), name + ".cbz");
            }
            await RecordOldAsync(server, book, Path.Combine(stored, name + ".cbz"));
        }
        // one was renamed when the server was killed: the database still has the long name
        StripWolf.Server.Files.Archives.CbzOriginalMark.Write(Path.Combine(stored, "Saga 2.epub.cbz"), "Saga 2.epub");
        File.Move(Path.Combine(stored, "Saga 2.epub.cbz"), Path.Combine(stored, "Saga 2.cbz"));
        Assert.Equal(["Saga 1.pdf.cbz", "Saga 2.cbz", "Saga 3.epub.cbz", "Saga 3.pdf.cbz"], Names(stored));

        await ScanAsync(server, admin, id);

        // one of the pair has the plain name, the other keeps the long one
        var names = Names(stored);
        Assert.Equal(4, names.Count);
        Assert.Contains("Saga 1.cbz", names);
        Assert.Contains("Saga 2.cbz", names);
        Assert.Contains("Saga 3.cbz", names);
        Assert.Single(names, name => name is "Saga 3.pdf.cbz" or "Saga 3.epub.cbz");
        Assert.Equal("Saga 1.pdf", StripWolf.Server.Files.Archives.CbzOriginalMark.Read(Path.Combine(stored, "Saga 1.cbz")));
        // the same books, each with its own pages and the size of its file, nothing converted again (the four of the first scan)
        Assert.Equal(books, await IdsAsync());
        Assert.Equal(served, await ServedPagesAsync(server, admin, id));
        Assert.Equal(4, (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/conversions/history", Ct)))["content"]!.AsArray().Count);
        var saga1 = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{books["Saga 1.pdf"]}", Ct));
        Assert.Equal(2, saga1["readProgress"]!["page"]!.GetValue<int>());
        Assert.Equal(new FileInfo(Path.Combine(stored, "Saga 1.cbz")).Length, saga1["sizeBytes"]!.GetValue<long>());

        // the next scan has nothing left to rename
        var times = Directory.GetFiles(stored).ToDictionary(file => file, File.GetLastWriteTimeUtc);
        await ScanAsync(server, admin, id);
        Assert.Equal(times, Directory.GetFiles(stored).ToDictionary(file => file, File.GetLastWriteTimeUtc));
    }

    [Fact]
    public async Task A_database_that_forgot_its_conversions_takes_cbzs_with_the_long_name_too()
    {
        using var server = Server();
        WriteSaga(server);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var writePath = Path.Combine(server.Root, "extra");
        var id = (await LibraryAsync(admin, new { name = "Source", root = server.LibraryPath, writePath }))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);
        (await admin.DeleteAsync($"/api/stripwolf/v1/admin/libraries/{id}", Ct)).EnsureSuccessStatusCode();
        var stored = Path.Combine(writePath, ".stripwolf-converted", "Saga");
        MakeOld(stored, "Saga 1.cbz", "Saga 1.pdf.cbz");
        MakeOld(stored, "Saga 2.cbz", "Saga 2.epub.cbz");

        id = (await LibraryAsync(admin, new { name = "Source", root = server.LibraryPath, writePath }))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);
        await ScanAsync(server, admin, id);

        Assert.Equal(["Saga 1.cbz", "Saga 2.cbz"], Names(stored));
        Assert.Equal(["Saga 1", "Saga 2"], (await BookIdsAsync(admin, id)).Keys.Order());
        Assert.Empty((await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/conversions/history", Ct)))["content"]!.AsArray());
    }

    [Fact]
    public async Task The_option_off_converts_nothing_ahead_of_time_and_keeps_convert_to_cbz_off()
    {
        using var server = Server();
        server.Settings["StripWolf:ConvertOnScan"] = "false";
        WriteSaga(server);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var library = await LibraryAsync(admin, new { name = "Docs", root = server.LibraryPath, writable = true });
        Assert.False(library["convertToCbz"]!.GetValue<bool>());
        await DocumentTests.SettleAsync(server);
        Assert.Empty(Pinned(server));
        Assert.Empty(Directory.GetFiles(server.LibraryPath, "*.cbz", SearchOption.AllDirectories));
        var overview = await OverviewAsync(admin);
        Assert.False(overview["convertOnScan"]!.GetValue<bool>());
        Assert.Equal(0, overview["pinnedBytes"]!.GetValue<long>());

        // conversions on demand still work, into the unpinned part of the cache
        var id = (await BookIdsAsync(admin, library["id"]!.GetValue<string>()))["Saga 1"];
        using (var start = await admin.PostAsync($"/api/stripwolf/v1/books/{id}/conversion", null, Ct))
        {
            Assert.True(start.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.OK);
        }
        await DocumentTests.SettleAsync(server);
        Assert.Empty(Pinned(server));
        Assert.Single(Directory.GetFiles(ConvertedFolder(server), "*.cbz"));
    }

    [Fact]
    public async Task A_restart_resumes_the_conversions_without_redoing_finished_ones()
    {
        string key, libraryId;
        var first = Server();
        first.Settings["StripWolf:ConvertOnScan"] = "false";
        WriteSaga(first);
        using (var admin = first.WithApiKey(key = await UploadServer.ClaimAndKeyAsync(first)))
        {
            libraryId = (await LibraryAsync(admin, new { name = "Docs", root = first.LibraryPath }))["id"]!.GetValue<string>();
            await DocumentTests.SettleAsync(first);
        }
        Assert.Empty(Pinned(first));

        // the option on after a restart (no startup scan in tests): the scheduler queues every library again
        first.Settings["StripWolf:ConvertOnScan"] = "true";
        var second = await first.RestartAsync();
        Dictionary<string, DateTime> times;
        {
            using var admin = second.WithApiKey(key);
            await WaitUntilAsync(() => Task.FromResult(Pinned(second).Count == 2), "the resumed conversions");
            await DocumentTests.SettleAsync(second);
            times = Pinned(second).ToDictionary(name => name, name => File.GetLastWriteTimeUtc(Path.Combine(ConvertedFolder(second), name)));
            Assert.Equal(2, (await BookIdsAsync(admin, libraryId)).Count);
        }

        using var third = await second.RestartAsync(); // disposes the second server, keeping the folders
        using (var admin = third.WithApiKey(key))
        {
            await OverviewAsync(admin); // started
            await Task.Delay(500, Ct);
            await DocumentTests.SettleAsync(third);
            Assert.Equal(times, Pinned(third).ToDictionary(name => name, name => File.GetLastWriteTimeUtc(Path.Combine(ConvertedFolder(third), name))));
            Assert.Equal(0, (await OverviewAsync(admin))["waiting"]!.GetValue<int>());
        }
    }

    [Fact]
    public async Task A_full_cache_leaves_the_rest_unconverted_and_never_evicts_what_was_converted_ahead_of_time()
    {
        string key, libraryId, firstName;
        long cbzSize;
        var first = Server();
        Directory.CreateDirectory(Path.Combine(first.LibraryPath, "Saga"));
        File.WriteAllBytes(Path.Combine(first.LibraryPath, "Saga", "Saga 1.pdf"), DocumentServer.ComicPdf());
        using (var admin = first.WithApiKey(key = await UploadServer.ClaimAndKeyAsync(first)))
        {
            libraryId = (await LibraryAsync(admin, new { name = "Docs", root = first.LibraryPath }))["id"]!.GetValue<string>();
            await DocumentTests.SettleAsync(first);
            firstName = Assert.Single(Pinned(first));
            cbzSize = new FileInfo(Path.Combine(ConvertedFolder(first), firstName)).Length;
        }
        var sourceSize = new FileInfo(Path.Combine(first.LibraryPath, "Saga", "Saga 1.pdf")).Length;
        Assert.True(sourceSize > cbzSize * 8 / 10, $"the test needs a source about as large as its CBZ ({sourceSize} / {cbzSize})");

        // a cache with room for two CBZs, of which the pinned share (80 %) holds one
        first.Settings["StripWolf:ConvertedCacheMaxBytes"] = (cbzSize * 22 / 10).ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var server = await first.RestartAsync();
        File.WriteAllBytes(Path.Combine(server.LibraryPath, "Saga", "Saga 2.pdf"), DocumentServer.ComicPdf());
        File.WriteAllBytes(Path.Combine(server.LibraryPath, "Saga", "Saga 3.pdf"), DocumentServer.ComicPdf());
        using var admin2 = server.WithApiKey(key);
        var firstTime = File.GetLastWriteTimeUtc(Path.Combine(ConvertedFolder(server), firstName));
        for (var scan = 0; scan < 2; scan++)
        {
            (await admin2.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
            await DocumentTests.SettleAsync(server);
            Assert.Equal([firstName], Pinned(server));
            Assert.Equal(firstTime, File.GetLastWriteTimeUtc(Path.Combine(ConvertedFolder(server), firstName)));
            Assert.Equal(2, (await OverviewAsync(admin2))["notPreConverted"]!.GetValue<int>());
        }
        Assert.Single(Directory.GetFiles(ConvertedFolder(server), "*.cbz"));

        // "convert now": the book is converted (unpinned, the share is full) without evicting the pinned CBZ
        var books = await BookIdsAsync(admin2, libraryId);
        using (var now = await admin2.PostAsync($"/api/stripwolf/v1/admin/conversions/{books["Saga 2"]}", null, Ct))
        {
            Assert.Equal(HttpStatusCode.Accepted, now.StatusCode);
            // the worker may pick the task up before the answer is written
            Assert.Contains((await TestServer.JsonAsync(now))["state"]!.GetValue<string>(), new[] { "queued", "running" });
        }
        await DocumentTests.SettleAsync(server);
        var status = await TestServer.JsonAsync(await admin2.GetAsync($"/api/stripwolf/v1/books/{books["Saga 2"]}/conversion", Ct));
        Assert.Equal("ready", status["state"]!.GetValue<string>());
        Assert.Equal([firstName], Pinned(server));
        Assert.Equal(2, Directory.GetFiles(ConvertedFolder(server), "*.cbz").Length);
        Assert.Equal(1, (await OverviewAsync(admin2))["notPreConverted"]!.GetValue<int>());
    }
    [Fact]
    public async Task A_missing_write_folder_falls_back_to_the_cache_and_is_shown()
    {
        using var server = Server();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var writePath = Path.Combine(server.Root, "extra");
        var source = (await LibraryAsync(admin, new { name = "Docs", root = server.LibraryPath, convertToCbz = true, writePath }))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);
        Assert.Empty((await OverviewAsync(admin))["targetProblems"]!.AsArray());

        // the write folder goes away (an unmounted share): the library keeps its settings
        Directory.Delete(writePath, recursive: true);
        WriteSaga(server);
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{source}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);

        // nothing is written; the comic PDF and EPUB are converted into the cache instead
        Assert.False(Directory.Exists(writePath));
        Assert.Equal(2, Pinned(server).Count);
        Assert.Equal(["Saga 1", "Saga 2"], (await BookIdsAsync(admin, source)).Keys.Order());
        var problem = Assert.Single((await OverviewAsync(admin))["targetProblems"]!.AsArray())!;
        Assert.Equal((source, "Docs"), (problem["libraryId"]!.GetValue<string>(), problem["libraryName"]!.GetValue<string>()));
        var reason = problem["reason"]!.GetValue<string>();
        Assert.Contains("does not exist", reason, StringComparison.Ordinal);
        Assert.Contains("conversion cache", reason, StringComparison.Ordinal);
        Assert.Empty((await OverviewAsync(admin))["failures"]!.AsArray());

        // other changes still work; removing the write folder of a read-only library that converts is refused
        using (var rename = await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{source}", new { name = "Documents" }, Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, rename.StatusCode);
        }
        using (var remove = await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{source}", new { writePath = (string?)null }, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, remove.StatusCode);
            Assert.Contains("read-only", JsonNode.Parse(await remove.Content.ReadAsStringAsync(Ct))!["message"]!.GetValue<string>(), StringComparison.Ordinal);
        }

        // back again: the problem is gone and the next scan stores the CBZs there
        Directory.CreateDirectory(writePath);
        Assert.Empty((await OverviewAsync(admin))["targetProblems"]!.AsArray());
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{source}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        Assert.Equal(["Saga 1.cbz", "Saga 2.cbz"], Directory.GetFiles(writePath, "*.cbz", SearchOption.AllDirectories).Select(Path.GetFileName).Order());
    }

    /// <summary>A disk whose free space the test sets</summary>
    private sealed class FakeDiskSpace : StripWolf.Server.Application.Uploads.DiskSpace
    {
        public long Free = 0;

        public override long Available(string path) => Interlocked.Read(ref Free);
    }

    [Fact]
    public async Task Conversions_pause_while_the_disk_is_too_full_and_go_on_by_themselves()
    {
        var disk = new FakeDiskSpace();
        using var server = Server();
        server.ExtraServices = services => services.AddSingleton<StripWolf.Server.Application.Uploads.DiskSpace>(disk);
        WriteSaga(server);
        var conversions = server.Services.GetRequiredService<StripWolf.Server.Application.Conversion.ConversionService>();
        conversions.SpaceRetryInterval = TimeSpan.FromMilliseconds(100);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var libraryId = (await LibraryAsync(admin, new { name = "Docs", root = server.LibraryPath }))["id"]!.GetValue<string>();
        await server.WaitForIdleAsync();

        // no room for the CBZ plus the reserve: nothing is converted, nothing fails, the books wait and the admin view says why
        JsonNode overview = null!;
        await WaitUntilAsync(async () => (overview = await OverviewAsync(admin))["paused"] is JsonObject, "the pause");
        var paused = overview["paused"]!;
        Assert.Equal(ConvertedFolder(server), paused["folder"]!.GetValue<string>());
        Assert.Equal(0, paused["freeBytes"]!.GetValue<long>());
        Assert.True(paused["neededBytes"]!.GetValue<long>() > 1024L * 1024 * 1024); // the CBZ plus the 1 GiB reserve
        // the pause shows as soon as the first book meets the full disk; the second may be queued a moment later (seen on CI)
        await WaitUntilAsync(async () => (overview = await OverviewAsync(admin))["waiting"]!.GetValue<int>() == 2, "both books waiting");
        await Task.Delay(500, Ct);
        overview = await OverviewAsync(admin);
        Assert.Equal(2, overview["waiting"]!.GetValue<int>());
        Assert.Null(overview["current"]);
        Assert.Empty(overview["failures"]!.AsArray());
        Assert.Empty(Pinned(server));

        // room again: the conversions go on without a new scan
        Interlocked.Exchange(ref disk.Free, long.MaxValue);
        await WaitUntilAsync(() => Task.FromResult(Pinned(server).Count == 2), "the conversions after the pause");
        await DocumentTests.SettleAsync(server);
        overview = await OverviewAsync(admin);
        Assert.Null(overview["paused"]);
        Assert.Empty(overview["failures"]!.AsArray());
        Assert.Equal(2, (await BookIdsAsync(admin, libraryId)).Count);
    }

    [Fact]
    public void A_full_disk_is_told_apart_from_other_write_errors()
    {
        Assert.True(StripWolf.Server.Application.Conversion.ConversionService.IsDiskFull(new IOException("No space left on device", 28)));
        Assert.True(StripWolf.Server.Application.Conversion.ConversionService.IsDiskFull(new InvalidDataException("zip", new IOException("quota", 122))));
        Assert.True(StripWolf.Server.Application.Conversion.ConversionService.IsDiskFull(new IOException("full", unchecked((int)0x80070070))));
        Assert.False(StripWolf.Server.Application.Conversion.ConversionService.IsDiskFull(new IOException("The book file is missing")));
        Assert.False(StripWolf.Server.Application.Conversion.ConversionService.IsDiskFull(new UnauthorizedAccessException("denied")));
    }

    [Fact]
    public void The_expected_cbz_size_covers_rendered_pdf_pages_and_doubles_after_running_out_of_space()
    {
        static StripWolf.Server.Application.Persistence.BookFileInfo Book(string mediaType, long size, int pages) =>
            new("b", "s", "l", "n", "file:/x", size, DateTime.UtcNow, "", "READY", mediaType, pages, false);
        var estimate = StripWolf.Server.Application.Conversion.ConversionService.EstimateBytes;
        Assert.Equal(1000, estimate(Book("application/epub+zip", 1000, 10), 0));
        Assert.Equal(10L * 1024 * 1024, estimate(Book("application/pdf", 1000, 10), 0));
        Assert.Equal(50L * 1024 * 1024, estimate(Book("application/pdf", 50L * 1024 * 1024, 10), 0));
        Assert.Equal(4000, estimate(Book("application/epub+zip", 1000, 10), 2));
    }
}
