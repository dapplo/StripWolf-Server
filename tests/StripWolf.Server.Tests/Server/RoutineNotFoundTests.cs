using StripWolf.Server.Domain;
using StripWolf.Server.Application.Persistence;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Persistence.Repositories;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// The requests a browser makes while someone browses and reads a healthy library, including books that are not analyzed yet (no
/// cover, no pages), answer without a single exception: the 404s of covers, neighbours and pages are returned, not thrown
/// (docs/architecture.md, "Errors without exceptions").
/// </summary>
public class RoutineNotFoundTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Marks the requests of this test, so exceptions of tests running in parallel are not counted</summary>
    private static readonly AsyncLocal<bool> Counting = new();

    [Fact]
    public async Task Browsing_and_reading_throws_no_exception()
    {
        using var server = new TestServer();
        // the in-memory server runs requests in the caller's execution context, so the marker reaches them (read when a client is made)
        server.Server.PreserveExecutionContext = true;
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var ready = Path.Combine(server.LibraryPath, "Ready");
        Directory.CreateDirectory(ready);
        for (var number = 1; number <= 3; number++)
        {
            CoreTestFiles.WriteZip(Path.Combine(ready, $"Ready {number}.cbz"), [("001.jpg", CoreTestFiles.Jpeg(300, 450)), ("002.jpg", CoreTestFiles.Jpeg(300, 450))]);
        }
        var created = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/libraries",
            new { name = "Comics", root = server.LibraryPath, watchForChanges = false }, Ct));
        var libraryId = created["id"]!.GetValue<string>();
        await server.WaitForIdleAsync();

        // a series registered by a scan that did not get to analyze it yet (no covers, no pages)
        var pending = Path.Combine(server.LibraryPath, "Pending");
        Directory.CreateDirectory(pending);
        var pendingBooks = new List<ScannedBook>();
        for (var number = 1; number <= 2; number++)
        {
            var path = Path.Combine(pending, $"Pending {number}.cbz");
            CoreTestFiles.WriteZip(path, [("001.jpg", CoreTestFiles.Jpeg(300, 450))]);
            pendingBooks.Add(new ScannedBook(path, Path.GetFileNameWithoutExtension(path), new FileInfo(path).Length, File.GetLastWriteTimeUtc(path)));
        }
        await server.Services.GetRequiredService<IScanRepository>().ScanSeriesAsync(libraryId, new ScannedSeries(pending, "Pending", DateTime.UtcNow), pendingBooks, Ct);

        var books = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray();
        Assert.Equal(5, books.Count);
        var series = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/series?unpaged=true", Ct)))["content"]!.AsArray();
        var bookIds = books.Select(book => book!["id"]!.GetValue<string>()).ToList();
        var readList = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/readlists", new { name = "All", bookIds }, Ct));
        var readListId = readList["id"]!.GetValue<string>();

        var exceptions = new List<string>();
        void OnFirstChance(object? sender, FirstChanceExceptionEventArgs e)
        {
            if (Counting.Value)
            {
                lock (exceptions)
                {
                    exceptions.Add(e.Exception.GetType().Name + ": " + e.Exception.Message);
                }
            }
        }
        AppDomain.CurrentDomain.FirstChanceException += OnFirstChance;
        var statuses = new List<(string Path, HttpStatusCode Status)>();
        try
        {
            Counting.Value = true;
            async Task Get(string path)
            {
                using var response = await admin.GetAsync(path, Ct);
                await response.Content.ReadAsByteArrayAsync(Ct);
                statuses.Add((path, response.StatusCode));
            }
            await Get("/api/stripwolf/v1/series?unpaged=true");
            foreach (var item in series)
            {
                var id = item!["id"]!.GetValue<string>();
                await Get($"/api/stripwolf/v1/series/{id}");
                await Get($"/api/stripwolf/v1/series/{id}/thumbnail");
                await Get($"/api/stripwolf/v1/series/{id}/books");
                await Get($"/api/stripwolf/v1/series/{id}/book-rows");
            }
            await Get($"/api/stripwolf/v1/libraries/{libraryId}/series");
            foreach (var id in bookIds)
            {
                await Get($"/api/stripwolf/v1/books/{id}");
                await Get($"/api/stripwolf/v1/books/{id}/thumbnail");
                await Get($"/api/stripwolf/v1/books/{id}/pages");
                await Get($"/api/stripwolf/v1/books/{id}/pages/1");
                await Get($"/api/stripwolf/v1/books/{id}/pages/1/thumbnail");
                await Get($"/api/stripwolf/v1/books/{id}/next");
                await Get($"/api/stripwolf/v1/books/{id}/previous");
                await Get($"/api/stripwolf/v1/books/{id}/readlists");
                await Get($"/api/stripwolf/v1/readlists/{readListId}/books/{id}/next");
                await Get($"/api/stripwolf/v1/readlists/{readListId}/books/{id}/previous");
            }
            await Get("/api/stripwolf/v1/books/0000000000000");
            await Get("/api/stripwolf/v1/series/0000000000000/thumbnail");
        }
        finally
        {
            Counting.Value = false;
            AppDomain.CurrentDomain.FirstChanceException -= OnFirstChance;
        }

        // the routine 404s happened (covers and pages of the pending books, the ends of the series and of the read list)
        Assert.Contains(statuses, entry => entry.Path.EndsWith("/thumbnail", StringComparison.Ordinal) && entry.Status == HttpStatusCode.NotFound);
        Assert.Contains(statuses, entry => entry.Path.EndsWith("/pages", StringComparison.Ordinal) && entry.Status == HttpStatusCode.NotFound);
        Assert.Contains(statuses, entry => entry.Path.EndsWith("/next", StringComparison.Ordinal) && entry.Status == HttpStatusCode.NotFound);
        Assert.Contains(statuses, entry => entry.Path.EndsWith("/pages/1", StringComparison.Ordinal) && entry.Status == HttpStatusCode.OK);
        Assert.All(statuses, entry => Assert.True(entry.Status is HttpStatusCode.OK or HttpStatusCode.NotFound, $"{entry.Path}: {entry.Status}"));
        Assert.Empty(exceptions);
    }

    [Fact]
    public async Task A_returned_404_has_Komgas_error_body()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));

        using var response = await admin.GetAsync("/api/stripwolf/v1/books/0000000000000/thumbnail", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var body = System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
        Assert.Equal(404, body["status"]!.GetValue<int>());
        Assert.Equal("Not Found", body["error"]!.GetValue<string>());
        Assert.Equal("/api/stripwolf/v1/books/0000000000000/thumbnail", body["path"]!.GetValue<string>());
        Assert.NotNull(body["timestamp"]);
    }
}
