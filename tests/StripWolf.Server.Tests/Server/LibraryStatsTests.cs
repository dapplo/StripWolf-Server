using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;

namespace StripWolf.Server.Tests.Server;

/// <summary><c>GET /api/stripwolf/v1/libraries/stats</c>: totals per library over what the caller sees (docs/stripwolf-api.md)</summary>
public class LibraryStatsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<JsonNode>> StatsAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/api/stripwolf/v1/libraries/stats", Ct);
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
    public async Task Counts_series_books_pages_size_and_the_callers_reading_within_their_access()
    {
        using var server = new TestServer();
        TestComics.WriteLibrary(server.LibraryPath);
        TestComics.WriteOtherLibrary(server.OtherLibraryPath);
        // a book the server cannot read: in the catalogue, counted as an error
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Broken"));
        File.WriteAllBytes(Path.Combine(server.LibraryPath, "Broken", "Broken 1.cbz"), Encoding.ASCII.GetBytes("not a zip file at all"));
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var comicsId = (await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/libraries", new { name = "Comics", root = server.LibraryPath }, Ct)))["id"]!.GetValue<string>();
        var otherId = (await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/libraries", new { name = "Other", root = server.OtherLibraryPath }, Ct)))["id"]!.GetValue<string>();
        // a reader of "Other" only, and a reader of everything who may not see series rated 13 or more (Alpha is "Teen")
        var otherKey = await DocumentTests.UserAsync(server, admin, "other@example.com", ["PAGE_STREAMING"], [otherId]);
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/users", new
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
        (await admin.PostAsync($"/api/stripwolf/v1/libraries/{comicsId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await server.WaitForIdleAsync();
        stats = await StatsAsync(admin);
        var betaSize = beta["sizeBytes"]!.GetValue<long>();
        Assert.Equal((3, 4, pages - beta["media"]!["pagesCount"]!.GetValue<long>(), size - betaSize), Totals(stats[0]));
        Assert.Equal((0, 1, 1), States(stats[0]));
        Assert.Equal(size - betaSize, stats[0]["fileSizeOnDisk"]!.GetValue<long>());

        // a reader restricted to "Other": only that library, no size on disk, their own reading
        using var other = server.WithApiKey(otherKey);
        var otherStats = Assert.Single(await StatsAsync(other));
        Assert.Equal(otherId, otherStats["libraryId"]!.GetValue<string>());
        Assert.Equal((1, 1, 2L), (Totals(otherStats).Series, Totals(otherStats).Books, Totals(otherStats).Pages));
        Assert.Equal((0, 0, 1), Reading(otherStats));
        Assert.Null(otherStats["fileSizeOnDisk"]);

        // content restrictions: the Alpha series and its books are not counted
        var young = (await StatsAsync(youngBasic))[0];
        var alphaSize = books.Where(book => book!["name"]!.GetValue<string>().StartsWith("Alpha", StringComparison.Ordinal)).Sum(book => book!["sizeBytes"]!.GetValue<long>());
        Assert.Equal((2, 2), (Totals(young).Series, Totals(young).Books));
        Assert.Equal(size - betaSize - alphaSize, Totals(young).Size);
        Assert.Equal((0, 0, 2), Reading(young));

        // anonymous: 401
        using var anonymous = server.Anonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/stripwolf/v1/libraries/stats", Ct)).StatusCode);
    }
}
