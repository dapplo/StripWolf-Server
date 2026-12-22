using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Persistence;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// No book stays UNKNOWN ("Not analyzed yet"): a scan that was cancelled after registering books is completed by the next scan, by
/// the next incremental scan and by the next start (docs/architecture.md, "Scanning"), and a book whose processing fails ends as
/// ERROR without stopping the scan.
/// </summary>
public class AnalysisRecoveryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void WriteBooks(string folder, int count)
    {
        Directory.CreateDirectory(folder);
        for (var number = 1; number <= count; number++)
        {
            CoreTestFiles.WriteZip(Path.Combine(folder, $"Book {number:00}.cbz"),
            [
                ("001.jpg", CoreTestFiles.Jpeg(400, 600)),
                ("002.jpg", CoreTestFiles.Jpeg(400, 600)),
            ]);
        }
    }

    private static async Task<string> CreateLibraryAsync(TestServer server, HttpClient client)
    {
        var created = await TestServer.JsonAsync(await client.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct));
        await server.WaitForIdleAsync();
        return created["id"]!.GetValue<string>();
    }

    private static async Task<List<string>> StatusesAsync(HttpClient client) =>
        (await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray()
            .Select(book => book!["media"]!["status"]!.GetValue<string>()).ToList();

    /// <summary>Runs a scan and cancels it once <paramref name="after"/> books are analyzed (as a shutdown does)</summary>
    private static async Task ScanAndCancelAsync(TestServer server, string libraryId, int after)
    {
        var scanner = server.Services.GetRequiredService<LibraryScanner>();
        var tracker = server.Services.GetRequiredService<ScanProgressTracker>();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        void OnChanged()
        {
            if (tracker.Find(libraryId)?.Snapshot() is { Running: true, BooksDone: var done } && done >= after)
            {
                cancel.Cancel();
            }
        }
        tracker.Changed += OnChanged;
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scanner.ScanAsync(libraryId, deep: false, cancel.Token));
        }
        finally
        {
            tracker.Changed -= OnChanged;
        }
    }

    [Fact]
    public async Task A_scan_cancelled_midway_is_completed_by_the_next_scan()
    {
        using var server = new TestServer();
        server.Settings["StripWolf:ScanWorkers"] = "1";
        using var client = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var libraryId = await CreateLibraryAsync(server, client);
        WriteBooks(Path.Combine(server.LibraryPath, "Series"), 8);

        await ScanAndCancelAsync(server, libraryId, after: 2);
        var statuses = await StatusesAsync(client);
        Assert.Equal(8, statuses.Count);
        Assert.Contains("UNKNOWN", statuses);

        // the files did not change: the next scan still analyzes the books the cancelled one left
        (await client.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await server.WaitForIdleAsync();
        Assert.All(await StatusesAsync(client), status => Assert.Equal("READY", status));
    }

    [Fact]
    public async Task A_scan_cancelled_midway_is_completed_by_the_next_start_without_a_startup_scan()
    {
        var server = new TestServer();
        try
        {
            server.Settings["StripWolf:ScanWorkers"] = "1";
            string libraryId;
            string key;
            using (var client = server.WithApiKey(key = await UploadServer.ClaimAndKeyAsync(server)))
            {
                libraryId = await CreateLibraryAsync(server, client);
                WriteBooks(Path.Combine(server.LibraryPath, "Series"), 6);
                await ScanAndCancelAsync(server, libraryId, after: 1);
                Assert.Contains("UNKNOWN", await StatusesAsync(client));
            }

            // the test server does not scan on startup (StripWolf:ScanOnStartup false, the library's own option is off)
            server = await server.RestartAsync();
            using var restarted = server.WithApiKey(key);
            // the start looks for unfinished work in the background: the queue may be idle before that
            List<string> statuses;
            for (var tries = 0; (statuses = await StatusesAsync(restarted)).Contains("UNKNOWN") && tries < 300; tries++)
            {
                await Task.Delay(100, Ct);
            }
            Assert.Equal(6, statuses.Count);
            Assert.All(statuses, status => Assert.Equal("READY", status));
        }
        finally
        {
            server.Dispose();
        }
    }

    [Fact]
    public async Task An_incremental_scan_analyzes_books_left_unanalyzed_elsewhere_in_the_library()
    {
        using var server = new TestServer();
        server.Settings["StripWolf:ScanWorkers"] = "1";
        using var client = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var libraryId = await CreateLibraryAsync(server, client);
        WriteBooks(Path.Combine(server.LibraryPath, "Series"), 5);
        await ScanAndCancelAsync(server, libraryId, after: 1);
        Assert.Contains("UNKNOWN", await StatusesAsync(client));

        // a change in another folder (what the watcher hands over) analyzes every pending book of the library
        WriteBooks(Path.Combine(server.LibraryPath, "Other"), 1);
        await server.Services.GetRequiredService<LibraryScanner>().ScanChangesAsync(libraryId, [Path.Combine(server.LibraryPath, "Other")], Ct);
        await server.WaitForIdleAsync();
        var statuses = await StatusesAsync(client);
        Assert.Equal(6, statuses.Count);
        Assert.All(statuses, status => Assert.Equal("READY", status));
    }

    [Fact]
    public async Task A_book_whose_processing_fails_ends_as_error_and_the_scan_goes_on()
    {
        using var server = new TestServer();
        server.Settings["StripWolf:ScanWorkers"] = "1";
        using var client = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var libraryId = await CreateLibraryAsync(server, client);
        WriteBooks(Path.Combine(server.LibraryPath, "Series"), 3);
        // registered like a scan does; storing the first book's analysis then fails (a database error the processor does not expect)
        var scans = server.Services.GetRequiredService<IScanRepository>();
        await scans.ScanSeriesAsync(libraryId, new ScannedSeries(Path.Combine(server.LibraryPath, "Series"), "Series", DateTime.UtcNow),
            Directory.GetFiles(Path.Combine(server.LibraryPath, "Series")).Order(StringComparer.Ordinal)
                .Select(path => new ScannedBook(path, Path.GetFileNameWithoutExtension(path), new FileInfo(path).Length, File.GetLastWriteTimeUtc(path))).ToList(), Ct);
        var first = (await scans.ListBooksToAnalyzeAsync(libraryId, cancellationToken: Ct))[0];
        var database = server.Services.GetRequiredService<Database>();
        await database.WriteAsync(session =>
        {
            // a trigger cannot take parameters; the id is a generated TSID (letters and digits)
            var command = session.Command($"""
                CREATE TRIGGER test_fail BEFORE UPDATE OF status ON media
                WHEN NEW.book_id = '{first}' AND NEW.status = 'READY' BEGIN SELECT RAISE(ABORT, 'test failure'); END
                """);
            command.ExecuteNonQuery();
            return 0;
        }, Ct);

        (await client.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await server.WaitForIdleAsync();

        var books = (await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray();
        var failed = books.Single(book => book!["id"]!.GetValue<string>() == first)!;
        Assert.Equal("ERROR", failed["media"]!["status"]!.GetValue<string>());
        Assert.False(string.IsNullOrEmpty(failed["media"]!["comment"]!.GetValue<string>()));
        Assert.All(books.Where(book => book!["id"]!.GetValue<string>() != first), book => Assert.Equal("READY", book!["media"]!["status"]!.GetValue<string>()));
    }
}
