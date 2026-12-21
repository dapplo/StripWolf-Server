using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Persistence;
using StripWolf.Server.Persistence.Repositories;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// Tasks that had not finished when the server stopped (scans, analyses, metadata refreshes, emptying the trash) are saved at
/// shutdown and queued again at the next start (docs/architecture.md, "Stopping and starting again")
/// </summary>
public sealed class PendingTaskTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Kept_tasks_map_to_rows_and_back()
    {
        ServerTask[] kept =
        [
            new ScanLibraryTask("l1"),
            new ScanLibraryTask("l1", Deep: true),
            new AnalyzeLibraryTask("l1"),
            new RefreshMetadataTask("l1"),
            new AnalyzeSeriesTask("l1", "s1"),
            new AnalyzeSeriesTask("l1", "s1", "b1"),
            new RefreshSeriesMetadataTask("l1", "s1"),
            new RefreshSeriesMetadataTask("l1", "s1", "b1"),
            new EmptyTrashTask("l1"),
        ];
        foreach (var task in kept)
        {
            Assert.Equal(task, PendingTasks.FromPending(PendingTasks.ToPending(task)!));
        }
        // the watched paths are in memory only: their scan becomes a scan of the library
        Assert.Equal(new ScanLibraryTask("l1"), PendingTasks.FromPending(PendingTasks.ToPending(new ScanChangesTask("l1"))!));

        // rebuilt from the database at every start
        ServerTask[] rebuilt =
        [
            new AnalyzePendingTask("l1"), new HashLibraryTask("l1"), new ConvertLibraryTask("l1"), new ReadBarcodesTask("l1"),
            new LookupIsbnTask("l1"), new MaintenanceTask(),
        ];
        Assert.All(rebuilt, task => Assert.Null(PendingTasks.ToPending(task)));
        Assert.Null(PendingTasks.FromPending(new PendingTask("UNKNOWN", "l1")));
    }

    [Fact]
    public void Collect_keeps_the_order_drops_duplicates_and_adds_watched_changes()
    {
        var pending = PendingTasks.Collect(
            [new ScanLibraryTask("l1", Deep: true), new HashLibraryTask("l1"), new ScanChangesTask("l2"), new ScanLibraryTask("l2"), new EmptyTrashTask("l1")],
            ["l1", "l3"], [("l1", "b1"), ("l2", "b2")]);
        Assert.Equal(
        [
            new PendingTask("SCAN", "l1", Deep: true),
            new PendingTask("SCAN", "l2"),
            new PendingTask("TRASH", "l1"),
            new PendingTask("CHECK_AGAIN", "l1", BookId: "b1"),
            new PendingTask("CHECK_AGAIN", "l2", BookId: "b2"),
            new PendingTask("SCAN", "l3"),
        ], pending);
    }

    [Fact]
    public async Task Saved_tasks_are_taken_once_in_their_order()
    {
        var folder = Path.Combine(Path.GetTempPath(), "stripwolf-tests", Guid.NewGuid().ToString("N"));
        try
        {
            await using var database = await Database.OpenAsync(new DatabaseOptions { DataPath = folder }, Ct);
            var repository = new PendingTaskRepository(database);
            PendingTask[] tasks = [new("SCAN", "l1", Deep: true), new("ANALYZE", "l1", "s1", "b1"), new("TRASH", "l2")];
            await repository.SaveAsync([new("METADATA", "old")], Ct);
            await repository.SaveAsync(tasks, Ct);
            await repository.RemoveAsync(tasks[1], Ct);
            Assert.Equal([tasks[0], tasks[2]], await repository.TakeAllAsync(Ct));
            Assert.Empty(await repository.TakeAllAsync(Ct));
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }
        }
    }

    [Fact]
    public async Task A_scan_interrupted_by_a_stop_runs_again_after_the_start()
    {
        var server = new TestServer();
        try
        {
            server.Settings["StripWolf:ScanWorkers"] = "1";
            string key;
            string libraryId;
            using (var client = server.WithApiKey(key = await UploadServer.ClaimAndKeyAsync(server)))
            {
                var created = await TestServer.JsonAsync(await client.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct));
                libraryId = created["id"]!.GetValue<string>();
                await server.WaitForIdleAsync();
                WriteBooks(Path.Combine(server.LibraryPath, "Series"), 30);
                var queue = server.Services.GetRequiredService<TaskQueue>();
                queue.Enqueue(new ScanLibraryTask(libraryId, Deep: true));
                queue.Enqueue(new RefreshMetadataTask(libraryId));
            }

            // stopped while the scan runs; a book added while the server is down is found only by the resumed scan
            // (the test server does not scan at startup)
            server = await server.RestartAsync();
            WriteBooks(Path.Combine(server.LibraryPath, "Later"), 1);
            using var restarted = server.WithApiKey(key);
            await server.WaitForIdleAsync();
            var books = (await TestServer.JsonAsync(await restarted.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray();
            Assert.Equal(31, books.Count);
            Assert.All(books, book => Assert.Equal("READY", book!["media"]!["status"]!.GetValue<string>()));
            Assert.Empty(await server.Services.GetRequiredService<IPendingTaskRepository>().TakeAllAsync(Ct));
        }
        finally
        {
            server.Dispose();
        }
    }

    [Fact]
    public async Task The_files_left_of_a_check_all_again_go_on_after_the_start_as_one_task()
    {
        var server = new TestServer();
        try
        {
            string key;
            string libraryId;
            List<string> ids;
            using (var client = server.WithApiKey(key = await UploadServer.ClaimAndKeyAsync(server)))
            {
                WriteBooks(Path.Combine(server.LibraryPath, "Series"), 5);
                libraryId = (await TestServer.JsonAsync(await client.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct)))["id"]!.GetValue<string>();
                await server.WaitForIdleAsync();
                var books = (await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray();
                ids = [.. books.Select(book => book!["id"]!.GetValue<string>())];
                // paused, so nothing is read before the stop; the pause is kept over the restart
                await server.Services.GetRequiredService<BackgroundPause>().PauseAsync(Ct);
                Assert.True(server.Services.GetRequiredService<FileRechecks>().Add(libraryId, ids));
            }

            server = await server.RestartAsync();
            using var restarted = server.WithApiKey(key);
            var queue = server.Services.GetRequiredService<TaskQueue>();
            var rechecks = server.Services.GetRequiredService<FileRechecks>();
            for (var i = 0; i < 300 && rechecks.Count(libraryId).Total < ids.Count; i++)
            {
                await Task.Delay(100, Ct);
            }
            Assert.Equal((0, ids.Count), rechecks.Count(libraryId));
            await server.Services.GetRequiredService<BackgroundPause>().ResumeAsync(Ct);
            await server.WaitForIdleAsync();
            Assert.Equal((0, 0), rechecks.Count(libraryId));
            Assert.Empty(queue.Snapshot());
        }
        finally
        {
            server.Dispose();
        }
    }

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
}
