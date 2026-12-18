using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary><c>GET /api/stripwolf/v1/admin/libraries/stats</c>: totals per library for the admin pages (docs/stripwolf-api.md)</summary>
public class LibraryStatsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<JsonNode>> StatsAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/api/stripwolf/v1/admin/libraries/stats", Ct);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        return (await TestServer.JsonAsync(response)).AsArray().Select(node => node!).ToList();
    }

    private static (int Series, int Books, long Pages, long Size) Totals(JsonNode stats) =>
        (stats["seriesCount"]!.GetValue<int>(), stats["booksCount"]!.GetValue<int>(), stats["pagesCount"]!.GetValue<long>(), stats["fileSize"]!.GetValue<long>());

    private static (int Read, int InProgress, int Unread) Reading(JsonNode stats) =>
        (stats["booksReadCount"]!.GetValue<int>(), stats["booksInProgressCount"]!.GetValue<int>(), stats["booksUnreadCount"]!.GetValue<int>());

    private static (int NotAnalyzed, int Errors, int Trash) States(JsonNode stats) =>
        (stats["booksNotAnalyzedCount"]!.GetValue<int>(), stats["booksErrorCount"]!.GetValue<int>(), stats["booksInTrashCount"]!.GetValue<int>());

    private static async Task<JsonArray> BooksAsync(HttpClient client, string libraryId) =>
        (await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/books?library_id={libraryId}&unpaged=true", Ct)))["content"]!.AsArray();

    [Fact]
    public async Task Counts_series_books_pages_size_and_the_admins_reading_for_admins_only()
    {
        using var server = new TestServer();
        TestComics.WriteLibrary(server.LibraryPath);
        TestComics.WriteOtherLibrary(server.OtherLibraryPath);
        // a book the server cannot read: in the catalogue, counted as an error
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Broken"));
        File.WriteAllBytes(Path.Combine(server.LibraryPath, "Broken", "Broken 1.cbz"), Encoding.ASCII.GetBytes("not a zip file at all"));
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var comicsId = (await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct)))["id"]!.GetValue<string>();
        var otherId = (await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Other", root = server.OtherLibraryPath }, Ct)))["id"]!.GetValue<string>();
        // a reader of "Other" only, and a reader of everything who may not see series rated 13 or more (Alpha is "Teen")
        var otherKey = await DocumentTests.UserAsync(server, admin, "other@example.com", ["PAGE_STREAMING"], [otherId]);
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/users", new
        {
            email = "young@example.com",
            password = "user-password-1",
            roles = new[] { "PAGE_STREAMING" },
            sharedLibraries = new { all = true, libraryIds = Array.Empty<string>() },
            ageRestriction = new { age = 13, restriction = "EXCLUDE" },
        }, Ct)).EnsureSuccessStatusCode();
        using var youngBasic = server.WithBasic("young@example.com", "user-password-1");
        await server.WaitForIdleAsync();

        var books = await BooksAsync(admin, comicsId);
        Assert.Equal(5, books.Count);
        var pages = books.Sum(book => book!["media"]!["pagesCount"]!.GetValue<long>());
        var size = books.Sum(book => book!["sizeBytes"]!.GetValue<long>());
        Assert.True(pages > 0 && size > 0);

        // the admin: both libraries, by name, with the size on disk
        var stats = await StatsAsync(admin);
        Assert.Equal([comicsId, otherId], stats.Select(s => s["libraryId"]!.GetValue<string>()));
        Assert.Equal((4, 5, pages, size), Totals(stats[0]));
        Assert.Equal((0, 0, 5), Reading(stats[0]));
        Assert.Equal((0, 1, 0), States(stats[0]));
        Assert.Equal(size, stats[0]["fileSizeOnDisk"]!.GetValue<long>());
        Assert.NotNull(stats[0]["lastScanDate"]);
        Assert.Equal((1, 1, 2L), (Totals(stats[1]).Series, Totals(stats[1]).Books, Totals(stats[1]).Pages));

        // reading is the caller's own
        var alpha = books.Where(book => book!["name"]!.GetValue<string>().StartsWith("Alpha", StringComparison.Ordinal)).Select(book => book!["id"]!.GetValue<string>()).ToList();
        using (var read = await admin.PatchAsync($"/api/stripwolf/v1/books/{alpha[0]}/read-progress", JsonContent.Create(new { completed = true }), Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, read.StatusCode);
        }
        using (var started = await admin.PatchAsync($"/api/stripwolf/v1/books/{alpha[1]}/read-progress", JsonContent.Create(new { page = 1 }), Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, started.StatusCode);
        }
        Assert.Equal((1, 1, 3), Reading((await StatsAsync(admin))[0]));

        // a file that is gone: its book waits in the trash and leaves the totals and the size on disk
        var beta = books.Single(book => book!["name"]!.GetValue<string>() == "Beta 01")!;
        File.Delete(Path.Combine(server.LibraryPath, "Beta", "Beta 01.cbz"));
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{comicsId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await server.WaitForIdleAsync();
        stats = await StatsAsync(admin);
        var betaSize = beta["sizeBytes"]!.GetValue<long>();
        Assert.Equal((3, 4, pages - beta["media"]!["pagesCount"]!.GetValue<long>(), size - betaSize), Totals(stats[0]));
        Assert.Equal((0, 1, 1), States(stats[0]));
        Assert.Equal(size - betaSize, stats[0]["fileSizeOnDisk"]!.GetValue<long>());

        // the admin API: readers get 403, whatever they may see
        using var other = server.WithApiKey(otherKey);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync("/api/stripwolf/v1/admin/libraries/stats", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await youngBasic.GetAsync("/api/stripwolf/v1/admin/libraries/stats", Ct)).StatusCode);

        // anonymous: 401
        using var anonymous = server.Anonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/stripwolf/v1/admin/libraries/stats", Ct)).StatusCode);
    }

    [Fact]
    public async Task Details_count_formats_sizes_pages_and_page_images_for_admins_only()
    {
        using var server = new TestServer();
        TestComics.WriteLibrary(server.LibraryPath);
        // a ZIP archive named .cbr (the analysis tells what it really is) and a file the server cannot read
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Delta"));
        CoreTestFiles.WriteZip(Path.Combine(server.LibraryPath, "Delta", "Delta 1.cbr"), [("1.jpg", CoreTestFiles.Jpeg(500, 300)), ("2.jpg", CoreTestFiles.Jpeg(300, 450))]);
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Broken"));
        File.WriteAllBytes(Path.Combine(server.LibraryPath, "Broken", "Broken 1.cbz"), Encoding.ASCII.GetBytes("not a zip file at all"));
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var id = (await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct)))["id"]!.GetValue<string>();
        var readerKey = await DocumentTests.UserAsync(server, admin, "reader@example.com", ["PAGE_STREAMING"], [id]);
        await server.WaitForIdleAsync();

        async Task<JsonNode> DetailsAsync()
        {
            using var response = await admin.GetAsync($"/api/stripwolf/v1/admin/libraries/{id}/details", Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            return await TestServer.JsonAsync(response);
        }

        var files = Directory.EnumerateFiles(server.LibraryPath, "*.cb?", SearchOption.AllDirectories).Select(file => new FileInfo(file)).ToList();
        var details = await DetailsAsync();
        Assert.Equal(id, details["libraryId"]!.GetValue<string>());
        Assert.Equal(6, details["fileSizes"]!["count"]!.GetValue<long>());
        Assert.Equal(files.Sum(file => file.Length), details["fileSizes"]!["sum"]!.GetValue<long>());
        Assert.Equal(files.Min(file => file.Length), details["fileSizes"]!["min"]!.GetValue<long>());
        Assert.Equal(files.Max(file => file.Length), details["fileSizes"]!["max"]!.GetValue<long>());
        Assert.Equal(5, details["seriesCount"]!.GetValue<int>());

        // per extension, most books first; the .cbr file is really a ZIP archive
        var extensions = details["extensions"]!.AsArray();
        Assert.Equal(["cbz", "cbr"], extensions.Select(e => e!["extension"]!.GetValue<string>()));
        Assert.Equal(5, extensions[0]!["fileSizes"]!["count"]!.GetValue<long>());
        Assert.Equal("CBZ", extensions[1]!["contents"]![0]!["name"]!.GetValue<string>());
        Assert.Equal(2, extensions[1]!["pageCounts"]!["sum"]!.GetValue<long>());

        // pages of the analyzed books: Alpha 3 + 3, Beta 2, Lonely 1, Delta 2; the broken file is not analyzed
        var pages = details["pageCounts"]!;
        Assert.Equal((5L, 11L, 1L, 3L, 2.0), (pages["count"]!.GetValue<long>(), pages["sum"]!.GetValue<long>(), pages["min"]!.GetValue<long>(),
            pages["max"]!.GetValue<long>(), pages["median"]!.GetValue<double>()));
        // the broken file: one book the server cannot show
        Assert.Equal([("READY", 5L), ("UNSUPPORTED", 1L)], details["statuses"]!.AsArray().Select(s => (s!["name"]!.GetValue<string>(), s["count"]!.GetValue<long>())));
        Assert.Equal(2, details["comicInfoCount"]!.GetValue<int>());
        Assert.Equal(5, details["pageCountRanges"]![0]!["count"]!.GetValue<long>());
        Assert.Equal(6, details["fileSizeRanges"]![0]!["count"]!.GetValue<long>());

        // page images per type: JPEG pages of Alpha (2 each), Beta, Lonely, Delta (2, one of them landscape)
        var jpeg = details["pageImages"]!.AsArray().Single(i => i!["mediaType"]!.GetValue<string>() == "image/jpeg")!;
        Assert.Equal(8, jpeg["pages"]!.GetValue<long>());
        Assert.Equal(500, jpeg["widths"]!["max"]!.GetValue<long>());
        Assert.Equal(600, jpeg["heights"]!["max"]!.GetValue<long>());
        Assert.Equal(1, jpeg["landscape"]!.GetValue<long>());
        Assert.True(jpeg["fileSizes"]!["count"]!.GetValue<long>() > 0);

        // standouts: the fewest pages is the one-page book, the most pages an Alpha book
        Assert.Equal("Lonely", details["fewestPages"]![0]!["name"]!.GetValue<string>());
        Assert.Equal(1, details["fewestPages"]![0]!["value"]!.GetValue<long>());
        Assert.Equal(3, details["mostPages"]![0]!["value"]!.GetValue<long>());
        Assert.Equal(files.Max(file => file.Length), details["largestFiles"]![0]!["value"]!.GetValue<long>());

        // a file that is gone: its book waits in the trash and is not counted
        File.Delete(Path.Combine(server.LibraryPath, "Lonely.cbz"));
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{id}/scan", null, Ct)).EnsureSuccessStatusCode();
        await server.WaitForIdleAsync();
        details = await DetailsAsync();
        Assert.Equal(5, details["fileSizes"]!["count"]!.GetValue<long>());
        Assert.Equal(1, details["trashCount"]!.GetValue<int>());
        Assert.Equal(2, details["fewestPages"]![0]!["value"]!.GetValue<long>());

        // unknown library: 404; readers: 403
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/stripwolf/v1/admin/libraries/nope/details", Ct)).StatusCode);
        using var reader = server.WithApiKey(readerKey);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync($"/api/stripwolf/v1/admin/libraries/{id}/details", Ct)).StatusCode);
    }
}
