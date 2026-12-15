using StripWolf.Server.Application.Persistence;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Domain.Artwork;
using StripWolf.Server.Application.IO;
using StripWolf.Server.Files.Library;
using StripWolf.Server.Persistence.Repositories;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>The library watcher on a real folder: a copied book appears after the settle period, a rename keeps it, a delete removes it</summary>
public sealed class LibraryWatcherServerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const int SettleSeconds = 2;

    private static async Task<(TestServer Server, HttpClient Admin, string LibraryId)> StartAsync(bool watch = true)
    {
        var server = new TestServer();
        using var anonymous = server.Anonymous();
        using (var claim = new HttpRequestMessage(HttpMethod.Post, "/api/stripwolf/v1/claim"))
        {
            claim.Headers.Add("X-Komga-Email", TestServer.AdminEmail);
            claim.Headers.Add("X-Komga-Password", TestServer.AdminPassword);
            (await anonymous.SendAsync(claim, Ct)).EnsureSuccessStatusCode();
        }
        var admin = server.WithBasic(TestServer.AdminEmail, TestServer.AdminPassword);
        var library = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Watched", root = server.LibraryPath, watchForChanges = watch, watchSettleSeconds = SettleSeconds }, Ct));
        Assert.Equal(watch, library["watchForChanges"]!.GetValue<bool>());
        Assert.Equal(SettleSeconds, library["watchSettleSeconds"]!.GetValue<int>());
        var id = library["id"]!.GetValue<string>();
        await server.WaitForIdleAsync();
        if (watch)
        {
            var watcher = server.Services.GetRequiredService<LibraryWatcher>();
            await WaitUntilAsync(() => Task.FromResult(watcher.StateOf(id) == LibraryWatcher.State.Watching), "the watcher starts");
        }
        return (server, admin, id);
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, string what, int seconds = 30)
    {
        var watch = Stopwatch.StartNew();
        while (!await condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(seconds), "Timed out waiting until " + what);
            await Task.Delay(100, Ct);
        }
    }

    private static async Task<BookFileRow?> BookAsync(TestServer server, string libraryId, string path)
    {
        var url = PathSafety.GetCanonicalPath(path);
        return (await server.Services.GetRequiredService<IScanRepository>().ListBookFilesAsync(libraryId, Ct)).FirstOrDefault(book => book.Url == url);
    }

    [Fact]
    public async Task Copied_renamed_moved_and_deleted_books_are_picked_up_after_the_settle_period()
    {
        var (server, admin, libraryId) = await StartAsync();
        using var _ = server;
        using var __ = admin;

        // a copy in progress: half the file, then (within the settle period) the rest
        var source = Path.Combine(server.Root, "source.cbz");
        CoreTestFiles.WriteSampleCbz(source);
        var bytes = await File.ReadAllBytesAsync(source, Ct);
        var folder = Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Gamma")).FullName;
        var book = Path.Combine(folder, "Gamma 01.cbz");
        // Timings are measured, not assumed: under load (the whole suite in parallel) a delay or a write can take longer than asked,
        // and the assertions must only claim what the settle period guarantees
        Stopwatch written;
        await using (var stream = new FileStream(book, FileMode.CreateNew))
        {
            await stream.WriteAsync(bytes.AsMemory(0, bytes.Length / 2), Ct);
            await stream.FlushAsync(Ct);
            var halfWritten = Stopwatch.StartNew();
            await Task.Delay(TimeSpan.FromSeconds(SettleSeconds / 2.0), Ct);
            var half = await BookAsync(server, libraryId, book);
            if (halfWritten.Elapsed < TimeSpan.FromSeconds(SettleSeconds))
            {
                // still within the settle period of the last write: not imported yet
                Assert.Null(half);
            }
            // started before the last write: the import cannot come earlier than the settle period after this
            written = Stopwatch.StartNew();
            await stream.WriteAsync(bytes.AsMemory(bytes.Length / 2), Ct);
        }
        // copy tools write under a temporary name: never imported
        await File.WriteAllBytesAsync(Path.Combine(folder, "Gamma 02.cbz.part"), bytes, Ct);
        await WaitUntilAsync(async () => await BookAsync(server, libraryId, book) is { MediaStatus: "READY" }, "the copied book is analyzed");
        Assert.True(written.Elapsed >= TimeSpan.FromSeconds(SettleSeconds - 0.2), $"imported after {written.Elapsed} only");
        var added = (await BookAsync(server, libraryId, book))!;
        var page = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{added.Id}", Ct));
        Assert.Equal(4, page["media"]!["pagesCount"]!.GetValue<int>());
        Assert.Single(await server.Services.GetRequiredService<IScanRepository>().ListBookFilesAsync(libraryId, Ct));

        // the temporary file becomes the real one by a rename: imported
        var second = Path.Combine(folder, "Gamma 02.cbz");
        File.Move(Path.Combine(folder, "Gamma 02.cbz.part"), second);
        await WaitUntilAsync(async () => await BookAsync(server, libraryId, second) is { MediaStatus: "READY" }, "the renamed temporary file is a book");

        // a rename keeps the book (read progress, metadata and its id)
        await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{added.Id}/read-progress", new { page = 2 }, Ct);
        var renamed = Path.Combine(folder, "Gamma 1.cbz");
        File.Move(book, renamed);
        await WaitUntilAsync(async () => await BookAsync(server, libraryId, renamed) is not null, "the rename is seen");
        Assert.Equal(added.Id, (await BookAsync(server, libraryId, renamed))!.Id);

        // so does moving the series folder, and the series follows its books (same id; its title came from the files, so it stays)
        var seriesBefore = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series/{added.SeriesId}", Ct));
        var moved = Path.Combine(server.LibraryPath, "Delta");
        Directory.Move(folder, moved);
        var movedBook = Path.Combine(moved, "Gamma 1.cbz");
        await WaitUntilAsync(async () => await BookAsync(server, libraryId, movedBook) is { Deleted: false }, "the moved folder is seen");
        var row = (await BookAsync(server, libraryId, movedBook))!;
        Assert.Equal(added.Id, row.Id);
        var progress = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{added.Id}", Ct));
        Assert.Equal(2, progress["readProgress"]!["page"]!.GetValue<int>());
        Assert.Equal(added.SeriesId, row.SeriesId);
        Assert.Equal(seriesBefore["metadata"]!["title"]!.GetValue<string>(), progress["seriesTitle"]!.GetValue<string>());
        var seriesAfter = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series/{row.SeriesId}", Ct));
        Assert.Equal(("Delta", moved), (seriesAfter["name"]!.GetValue<string>(), seriesAfter["url"]!.GetValue<string>()));

        // deleting the files removes the books and the series
        Directory.Delete(moved, recursive: true);
        await WaitUntilAsync(async () => await BookAsync(server, libraryId, movedBook) is { Deleted: true }, "the deletion is seen");
        var series = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series/{row.SeriesId}", Ct));
        Assert.True(series["deleted"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Watching_follows_the_library_option_and_a_root_that_comes_back()
    {
        var (server, admin, libraryId) = await StartAsync(watch: false);
        using var _ = server;
        using var __ = admin;
        var watcher = server.Services.GetRequiredService<LibraryWatcher>();
        Assert.Equal(LibraryWatcher.State.Off, watcher.StateOf(libraryId));

        // a new book is not noticed without watching
        var book = Path.Combine(server.LibraryPath, "Lonely.cbz");
        CoreTestFiles.WriteSampleCbz(book);
        File.SetLastWriteTimeUtc(book, DateTime.UtcNow.AddMinutes(-5));
        await Task.Delay(TimeSpan.FromSeconds(SettleSeconds + 1), Ct);
        Assert.Equal(0, watcher.PendingCount(libraryId));
        Assert.Null(await BookAsync(server, libraryId, book));

        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}", new { watchForChanges = true }, Ct)).EnsureSuccessStatusCode();
        await WaitUntilAsync(() => Task.FromResult(watcher.StateOf(libraryId) == LibraryWatcher.State.Watching), "watching starts");
        await server.WaitForIdleAsync();
        Assert.NotNull(await BookAsync(server, libraryId, book));

        // the root disappears (an unmounted share): watching stops, nothing is deleted; it resumes with a full scan when it is back
        var parked = server.LibraryPath + "-parked";
        Directory.Move(server.LibraryPath, parked);
        // the watcher reports it at once (.NET: the watched directory "was deleted or moved"); the minute check would as well
        await WaitUntilAsync(() => Task.FromResult(watcher.StateOf(libraryId) == LibraryWatcher.State.RootMissing), "the watcher notices");
        await watcher.SyncAsync(Ct);
        Assert.Equal(LibraryWatcher.State.RootMissing, watcher.StateOf(libraryId));
        await server.WaitForIdleAsync();
        var kept = await BookAsync(server, libraryId, book);
        Assert.NotNull(kept);
        Assert.False(kept.Deleted);

        CoreTestFiles.WriteSampleCbz(Path.Combine(parked, "Second.cbz"));
        Directory.Move(parked, server.LibraryPath);
        await watcher.SyncAsync(Ct);
        Assert.Equal(LibraryWatcher.State.Watching, watcher.StateOf(libraryId));
        await server.WaitForIdleAsync();
        Assert.NotNull(await BookAsync(server, libraryId, Path.Combine(server.LibraryPath, "Second.cbz")));

        // the settle period is validated
        using var invalid = await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}", new { watchSettleSeconds = 1 }, Ct);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, invalid.StatusCode);
    }
}
