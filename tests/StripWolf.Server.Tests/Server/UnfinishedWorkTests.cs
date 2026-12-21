using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Domain;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// The passes that pick up a library's leftover work are queued only when they have some (<see cref="UnfinishedWork"/>): at the
/// start one <see cref="FindUnfinishedWorkTask"/> instead of a pass of every kind for every library, and after a scan only the passes
/// the scan left work for (docs/architecture.md, "Stopping and starting again").
/// </summary>
public class UnfinishedWorkTests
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

    /// <summary>Every task type that was ever queued or running on the server's queue, from its creation on</summary>
    private static ConcurrentDictionary<string, bool> RecordTaskTypes(TestServer server)
    {
        var seen = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);
        server.ExtraServices = services => services.AddSingleton(provider =>
        {
            var queue = ActivatorUtilities.CreateInstance<TaskQueue>(provider);
            queue.Changed += () =>
            {
                foreach (var task in queue.Describe())
                {
                    seen[task.Type] = true;
                }
            };
            return queue;
        });
        return seen;
    }

    private static async Task<string> CreateLibraryAsync(TestServer server, HttpClient client, object? options = null)
    {
        var body = new Dictionary<string, object?> { ["name"] = "Comics", ["root"] = server.LibraryPath };
        foreach (var property in options?.GetType().GetProperties() ?? [])
        {
            body[property.Name] = property.GetValue(options);
        }
        var created = await TestServer.JsonAsync(await client.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", body, Ct));
        await server.WaitForIdleAsync();
        return created["id"]!.GetValue<string>();
    }

    [Fact]
    public async Task A_start_with_nothing_left_queues_only_the_check()
    {
        var server = new TestServer();
        try
        {
            string key;
            using (var client = server.WithApiKey(key = await UploadServer.ClaimAndKeyAsync(server)))
            {
                WriteBooks(Path.Combine(server.LibraryPath, "Series"), 3);
                // every pass that can have work: hashing, barcodes, repeated pages, OCR, catalogue lookup
                await CreateLibraryAsync(server, client, new { hashFiles = true, importBarcodeIsbn = true, hashPages = true, importOcrIsbn = true });
                await server.WaitForIdleAsync();
            }

            var restarted = new TestServer(server);
            await server.DisposeAsync();
            server = restarted;
            var seen = RecordTaskTypes(server);
            using var again = server.WithApiKey(key);
            await server.WaitForIdleAsync();

            Assert.Equal(["FindUnfinishedWork"], seen.Keys.Order(StringComparer.Ordinal));
        }
        finally
        {
            server.Dispose();
        }
    }

    [Fact]
    public async Task A_start_queues_the_passes_that_have_work()
    {
        using var server = new TestServer();
        using var client = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var libraryId = await CreateLibraryAsync(server, client, new { hashFiles = true });
        var libraries = server.Services.GetRequiredService<ILibraryRepository>();
        var library = (await libraries.GetAsync(libraryId, LibraryAccess.All, Ct))!;
        var unfinished = server.Services.GetRequiredService<UnfinishedWork>();
        Assert.Empty(await unfinished.QueueAsync(library, Ct));

        // books a stop left registered but not analyzed (and so not hashed): the pause holds them, so they stay queued
        var pause = server.Services.GetRequiredService<BackgroundPause>();
        await pause.PauseAsync(Ct);
        var scans = server.Services.GetRequiredService<IScanRepository>();
        var folder = Path.Combine(server.LibraryPath, "Series");
        WriteBooks(folder, 2);
        await scans.ScanSeriesAsync(libraryId, new ScannedSeries(folder, "Series", DateTime.UtcNow),
            Directory.GetFiles(folder).Order(StringComparer.Ordinal)
                .Select(path => new ScannedBook(path, Path.GetFileNameWithoutExtension(path), new FileInfo(path).Length, File.GetLastWriteTimeUtc(path))).ToList(), Ct);

        var queued = await unfinished.QueueAsync(library, Ct);
        Assert.Equal(["AnalyzePendingTask", "HashLibraryTask"], queued.Select(task => task.GetType().Name));
        // a pass that waits already is not asked again (the hashing waits behind the analysis, which the worker holds for the pause)
        Assert.Empty(await unfinished.QueueAsync(library, Ct, task => task is HashLibraryTask));

        await pause.ResumeAsync(Ct);
        await server.WaitForIdleAsync();
        Assert.Empty(await unfinished.QueueAsync(library, Ct));
    }

    [Fact]
    public async Task A_scan_without_changes_queues_no_pass()
    {
        using var server = new TestServer();
        var seen = RecordTaskTypes(server);
        using var client = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        WriteBooks(Path.Combine(server.LibraryPath, "Series"), 3);
        var libraryId = await CreateLibraryAsync(server, client, new { hashFiles = true, importBarcodeIsbn = true, hashPages = true, importOcrIsbn = true });
        await server.WaitForIdleAsync();
        seen.Clear();

        (await client.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await server.WaitForIdleAsync();

        Assert.Equal(["ScanLibrary"], seen.Keys.Order(StringComparer.Ordinal));
    }
}
