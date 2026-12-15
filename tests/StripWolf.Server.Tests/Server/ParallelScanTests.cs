using System.Net;
using System.Text;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// A scan analyzes several books at a time (StripWolf:ScanWorkers), hashes each file in the same pass and refreshes the series
/// aggregates once per series afterwards (docs/architecture.md, "Scanning").
/// </summary>
public class ParallelScanTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static byte[] ComicInfo(string series, int number, string writer) => Encoding.UTF8.GetBytes($"""
        <?xml version="1.0" encoding="utf-8"?>
        <ComicInfo><Series>{series}</Series><Number>{number}</Number><Writer>{writer}</Writer><Summary>Book {number}</Summary></ComicInfo>
        """);

    [Theory]
    [InlineData(1, 2)]
    [InlineData(3, 2)]
    [InlineData(3, 1)]
    [InlineData(3, 0)]
    public async Task Every_book_is_analyzed_hashed_and_covered_and_the_series_aggregates_are_complete(int workers, int diskReads)
    {
        using var server = new TestServer();
        server.Settings["StripWolf:ScanWorkers"] = workers.ToString(System.Globalization.CultureInfo.InvariantCulture);
        // fewer disk reads than workers (or no limit) must neither lose a book nor a hash
        server.Settings["StripWolf:ScanDiskReads"] = diskReads.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var series in new[] { "Alpha", "Beta", "Gamma" })
        {
            Directory.CreateDirectory(Path.Combine(server.LibraryPath, series));
            for (var number = 1; number <= 4; number++)
            {
                CoreTestFiles.WriteZip(Path.Combine(server.LibraryPath, series, $"{series} {number}.cbz"),
                [
                    ("ComicInfo.xml", ComicInfo(series, number, $"{series} Writer {number}")),
                    ("001.jpg", CoreTestFiles.Jpeg(600, 900)),
                    ("002.jpg", CoreTestFiles.Jpeg(600, 900)),
                ]);
            }
        }
        using var client = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        (await client.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct)).EnsureSuccessStatusCode();
        await server.WaitForIdleAsync();

        var books = (await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray();
        Assert.Equal(12, books.Count);
        foreach (var book in books)
        {
            Assert.Equal("READY", book!["media"]!["status"]!.GetValue<string>());
            Assert.Equal(2, book["media"]!["pagesCount"]!.GetValue<int>());
            Assert.Matches("^[0-9a-f]{32}$", book["fileHash"]!.GetValue<string>());
            using var cover = await client.GetAsync($"/api/stripwolf/v1/books/{book["id"]!.GetValue<string>()}/thumbnail", Ct);
            Assert.Equal(HttpStatusCode.OK, cover.StatusCode);
        }

        var allSeries = (await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/series?unpaged=true", Ct)))["content"]!.AsArray();
        Assert.Equal(3, allSeries.Count);
        foreach (var item in allSeries)
        {
            var name = item!["name"]!.GetValue<string>();
            Assert.Equal(4, item["booksCount"]!.GetValue<int>());
            // the aggregation over all four books, refreshed once after the analysis
            var authors = item["booksMetadata"]!["authors"]!.AsArray().Select(author => author!["name"]!.GetValue<string>()).Order().ToList();
            Assert.Equal(Enumerable.Range(1, 4).Select(number => $"{name} Writer {number}"), authors);
            Assert.Equal("Book 1", item["booksMetadata"]!["summary"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task A_library_keeps_its_own_disk_read_limit_and_scans_with_it()
    {
        using var server = new TestServer();
        server.Settings["StripWolf:ScanWorkers"] = "3";
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Alpha"));
        for (var number = 1; number <= 6; number++)
        {
            CoreTestFiles.WriteZip(Path.Combine(server.LibraryPath, "Alpha", $"Alpha {number}.cbz"),
                [("001.jpg", CoreTestFiles.Jpeg(600, 900)), ("002.jpg", CoreTestFiles.Jpeg(600, 900))]);
        }
        using var client = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using var tooMany = await client.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath, scanDiskReads = 17 }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        using var created = await client.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath, scanDiskReads = 1 }, Ct);
        created.EnsureSuccessStatusCode();
        var library = await TestServer.JsonAsync(created);
        Assert.Equal(1, library["scanDiskReads"]!.GetValue<int>());
        await server.WaitForIdleAsync();

        var books = (await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray();
        Assert.Equal(6, books.Count);
        Assert.All(books, book => Assert.Matches("^[0-9a-f]{32}$", book!["fileHash"]!.GetValue<string>()));

        var libraryId = library["id"]!.GetValue<string>();
        (await client.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}", new { scanDiskReads = 0 }, Ct)).EnsureSuccessStatusCode();
        using var invalid = await client.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}", new { scanDiskReads = -1 }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var updated = await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}", Ct));
        Assert.Equal(0, updated["scanDiskReads"]!.GetValue<int>());
    }

    [Fact]
    public void Disk_reads_are_not_limited_by_default() => Assert.Equal(0, new StripWolfOptions().ScanDiskReads);

    [Theory]
    [InlineData(0, 1, 1)]
    [InlineData(0, 8, 4)]
    [InlineData(0, 2, 2)]
    [InlineData(6, 2, 6)]
    [InlineData(40, 2, 16)]
    public void Scan_workers_default_to_the_processors_and_are_capped(int configured, int processors, int expected)
    {
        var options = new StripWolfOptions { ScanWorkers = configured };

        Assert.Equal(expected, options.ScanWorkersFor(processors));
    }
}
