using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using StripWolf.Server.Tests.Core;
using StripWolf.Server.Tests.Shared;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// Conversion right after the scan (StripWolf:ConvertOnScan, docs/architecture.md "PDF and EPUB"): ahead of time into the converted
/// cache for libraries without a conversion target, the convertToCbz default, the pinned share of the cache, restart resume and the
/// admin view (<c>/api/stripwolf/v1/conversions</c>).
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
        using var response = await admin.PostAsJsonAsync("/api/v1/libraries", body, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await TestServer.JsonAsync(response);
    }

    private static async Task<Dictionary<string, string>> BookIdsAsync(HttpClient client, string libraryId) =>
        (await TestServer.JsonAsync(await client.GetAsync($"/api/v1/books?library_id={libraryId}&unpaged=true", Ct)))["content"]!.AsArray()
            .ToDictionary(book => book!["name"]!.GetValue<string>(), book => book!["id"]!.GetValue<string>());

    private static async Task<JsonNode> OverviewAsync(HttpClient admin) =>
        await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/conversions", Ct));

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
        var history = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/conversions/history", Ct)))["content"]!.AsArray();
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
        // paging: newest first, the cursor leads to the older one
        var first = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/conversions/history?size=1", Ct));
        Assert.Single(first["content"]!.AsArray());
        var before = first["nextBefore"]!.GetValue<long>();
        var second = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/conversions/history?size=1&before={before}", Ct));
        Assert.True(second["content"]![0]!["id"]!.GetValue<long>() < before);
        Assert.Null(second["nextBefore"]);

        // a rescan converts nothing twice
        var times = Pinned(server).ToDictionary(name => name, name => File.GetLastWriteTimeUtc(Path.Combine(ConvertedFolder(server), name)));
        (await admin.PostAsync($"/api/v1/libraries/{libraryId}/scan?deep=true", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        Assert.Equal(times, Pinned(server).ToDictionary(name => name, name => File.GetLastWriteTimeUtc(Path.Combine(ConvertedFolder(server), name))));

        // the admin view is for admins only
        var readerKey = await DocumentTests.UserAsync(server, admin, "reader@example.com", ["PAGE_STREAMING", "FILE_DOWNLOAD"], null);
        using var reader = server.WithApiKey(readerKey);
        using (var forbidden = await reader.GetAsync("/api/stripwolf/v1/conversions", Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        }
        using (var forbidden = await reader.PostAsync($"/api/stripwolf/v1/conversions/{books["Saga 1"]}", null, Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        }
        using (var unknown = await admin.PostAsync("/api/stripwolf/v1/conversions/0000000000000", null, Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        }
    }

    [Fact]
    public async Task New_libraries_convert_into_a_writable_target_by_default()
    {
        using var server = Server();
        WriteSaga(server);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var targetRoot = Path.Combine(server.Root, "target");
        var target = await LibraryAsync(admin, new { name = "Target", root = targetRoot, writable = true });
        Assert.True(target["convertToCbz"]!.GetValue<bool>(), "a writable library converts next to its originals by default");
        var source = await LibraryAsync(admin, new { name = "Source", root = server.LibraryPath, convertTargetLibraryId = target["id"]!.GetValue<string>() });
        Assert.True(source["convertToCbz"]!.GetValue<bool>());
        // an explicit false stays false (Komga clients send the field)
        var explicitOff = await LibraryAsync(admin, new { name = "Off", root = server.OtherLibraryPath, writable = true, convertToCbz = false });
        Assert.False(explicitOff["convertToCbz"]!.GetValue<bool>());
        await DocumentTests.SettleAsync(server);

        Assert.Equal(["Saga 1.cbz", "Saga 2.cbz"], Directory.GetFiles(targetRoot, "*.cbz", SearchOption.AllDirectories).Select(Path.GetFileName).Order());
        Assert.Empty(Pinned(server)); // library conversions are books, not cache files
        Assert.Empty(await BookIdsAsync(admin, source["id"]!.GetValue<string>()));

        // the history says where each CBZ landed: a book of the target library
        var history = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/conversions/history", Ct)))["content"]!.AsArray();
        Assert.Equal(2, history.Count);
        var targetBooks = await BookIdsAsync(admin, target["id"]!.GetValue<string>());
        Assert.All(history, entry =>
        {
            Assert.Equal("LIBRARY", entry!["destination"]!.GetValue<string>());
            Assert.Equal("Source", entry["libraryName"]!.GetValue<string>());
            Assert.Equal("Target", entry["targetLibraryName"]!.GetValue<string>());
            Assert.Contains(entry["targetBookId"]!.GetValue<string>(), targetBooks.Values);
            Assert.EndsWith(".cbz", entry["targetFile"]!.GetValue<string>());
        });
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
            (await admin2.PostAsync($"/api/v1/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
            await DocumentTests.SettleAsync(server);
            Assert.Equal([firstName], Pinned(server));
            Assert.Equal(firstTime, File.GetLastWriteTimeUtc(Path.Combine(ConvertedFolder(server), firstName)));
            Assert.Equal(2, (await OverviewAsync(admin2))["notPreConverted"]!.GetValue<int>());
        }
        Assert.Single(Directory.GetFiles(ConvertedFolder(server), "*.cbz"));

        // "convert now": the book is converted (unpinned, the share is full) without evicting the pinned CBZ
        var books = await BookIdsAsync(admin2, libraryId);
        using (var now = await admin2.PostAsync($"/api/stripwolf/v1/conversions/{books["Saga 2"]}", null, Ct))
        {
            Assert.Equal(HttpStatusCode.Accepted, now.StatusCode);
            Assert.Equal("queued", (await TestServer.JsonAsync(now))["state"]!.GetValue<string>());
        }
        await DocumentTests.SettleAsync(server);
        var status = await TestServer.JsonAsync(await admin2.GetAsync($"/api/stripwolf/v1/books/{books["Saga 2"]}/conversion", Ct));
        Assert.Equal("ready", status["state"]!.GetValue<string>());
        Assert.Equal([firstName], Pinned(server));
        Assert.Equal(2, Directory.GetFiles(ConvertedFolder(server), "*.cbz").Length);
        Assert.Equal(1, (await OverviewAsync(admin2))["notPreConverted"]!.GetValue<int>());
    }
    [Fact]
    public async Task A_target_made_read_only_later_falls_back_to_the_cache_and_is_shown()
    {
        using var server = Server();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var targetRoot = Path.Combine(server.Root, "target");
        var target = (await LibraryAsync(admin, new { name = "Target", root = targetRoot, writable = true, convertToCbz = false }))["id"]!.GetValue<string>();
        var source = (await LibraryAsync(admin, new { name = "Docs", root = server.LibraryPath, convertToCbz = true, convertTargetLibraryId = target }))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);
        Assert.Empty((await OverviewAsync(admin))["targetProblems"]!.AsArray());

        // the target becomes read-only after it was chosen: allowed, the source keeps its settings
        using (var readOnly = await admin.PatchAsJsonAsync($"/api/v1/libraries/{target}", new { writable = false }, Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, readOnly.StatusCode);
        }
        WriteSaga(server);
        (await admin.PostAsync($"/api/v1/libraries/{source}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);

        // nothing is written to the read-only target; the comic PDF and EPUB are converted into the cache instead
        Assert.Empty(Directory.Exists(targetRoot) ? Directory.GetFiles(targetRoot, "*.cbz", SearchOption.AllDirectories) : []);
        Assert.Equal(2, Pinned(server).Count);
        Assert.Equal(["Saga 1", "Saga 2"], (await BookIdsAsync(admin, source)).Keys.Order()); // not superseded
        var problem = Assert.Single((await OverviewAsync(admin))["targetProblems"]!.AsArray())!;
        Assert.Equal((source, "Docs"), (problem["libraryId"]!.GetValue<string>(), problem["libraryName"]!.GetValue<string>()));
        var reason = problem["reason"]!.GetValue<string>();
        Assert.Contains("\"Target\" is read-only", reason, StringComparison.Ordinal);
        Assert.Contains("conversion cache", reason, StringComparison.Ordinal);
        Assert.Empty((await OverviewAsync(admin))["failures"]!.AsArray());

        // other changes of the source still work; changing its conversion settings asks for a writable target
        using (var rename = await admin.PatchAsJsonAsync($"/api/v1/libraries/{source}", new { name = "Documents" }, Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, rename.StatusCode);
        }
        using (var convert = await admin.PatchAsJsonAsync($"/api/v1/libraries/{source}", new { convertToCbz = true }, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, convert.StatusCode);
            Assert.Contains("read-only", JsonNode.Parse(await convert.Content.ReadAsStringAsync(Ct))!["message"]!.GetValue<string>(), StringComparison.Ordinal);
        }

        // writable again: the problem is gone and the next scan stores the CBZs as books of the target
        (await admin.PatchAsJsonAsync($"/api/v1/libraries/{target}", new { writable = true }, Ct)).EnsureSuccessStatusCode();
        Assert.Empty((await OverviewAsync(admin))["targetProblems"]!.AsArray());
        (await admin.PostAsync($"/api/v1/libraries/{source}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        Assert.Equal(["Saga 1.cbz", "Saga 2.cbz"], Directory.GetFiles(targetRoot, "*.cbz", SearchOption.AllDirectories).Select(Path.GetFileName).Order());
    }
}
