using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>The files of "Check all again" (<see cref="FileRechecks"/>): one task per library, counted down, single files taken out</summary>
public sealed class FileRecheckTests
{
    private readonly TaskQueue _queue = new(NullLogger<TaskQueue>.Instance);
    private readonly FileRechecks _rechecks;

    public FileRecheckTests() => _rechecks = new FileRechecks(_queue);

    [Fact]
    public void Many_files_are_one_task_that_counts_down()
    {
        Assert.True(_rechecks.Add("l1", Enumerable.Range(1, 340).Select(n => "b" + n)));
        Assert.True(_rechecks.Add("l1", ["b340", "b341"]));
        Assert.Equal([new CheckFilesAgainTask("l1")], _queue.Snapshot());
        Assert.Equal((0, 341), _rechecks.Count("l1"));

        var first = _rechecks.Next("l1")!;
        Assert.Equal("b1", first);
        Assert.False(_rechecks.IsReading(first));
        Assert.True(_rechecks.Begin("l1", first));
        Assert.True(_rechecks.IsReading(first));
        // asked for again while it is read: that read is good enough
        Assert.True(_rechecks.Add("l1", [first]));
        _rechecks.Done("l1", first);
        Assert.Null(_rechecks.IsReading(first));
        Assert.Equal((1, 341), _rechecks.Count("l1"));
    }

    [Fact]
    public void A_file_pressed_alone_leaves_the_list_and_runs_at_once()
    {
        _rechecks.Add("l1", ["b1", "b2", "b3"]);
        // handed to a worker that waits (a pause), but not begun
        Assert.Equal("b1", _rechecks.Next("l1"));
        _rechecks.CheckNow(Book("b1"));
        _rechecks.CheckNow(Book("b2"));
        Assert.True(_queue.IsImmediate(AnalyzeSeriesTask.BookKey("b1")));
        Assert.True(_queue.IsImmediate(AnalyzeSeriesTask.BookKey("b2")));
        Assert.False(_rechecks.Begin("l1", "b1"));
        Assert.Equal("b3", _rechecks.Next("l1"));
        Assert.Equal((2, 3), _rechecks.Count("l1"));

        // read already: nothing more is queued
        Assert.True(_rechecks.Begin("l1", "b3"));
        _rechecks.CheckNow(Book("b3"));
        Assert.False(_queue.IsQueued(AnalyzeSeriesTask.BookKey("b3")));
        Assert.Equal([("l1", "b3")], _rechecks.Left());
        _rechecks.Done("l1", "b3");
        Assert.Equal((0, 0), _rechecks.Count("l1"));
        Assert.Null(_rechecks.Next("l1"));
    }

    [Fact]
    public void A_full_queue_leaves_no_file_waiting_for_a_task_that_never_comes()
    {
        for (var n = 0; n < TaskQueue.Capacity; n++)
        {
            _queue.Enqueue(new ScanLibraryTask("x" + n));
        }
        Assert.False(_rechecks.Add("l1", ["b1"]));
        Assert.Null(_rechecks.IsReading("b1"));
    }

    [Fact]
    public async Task The_task_gives_way_to_a_library_with_a_higher_priority_and_then_reads_every_file()
    {
        var ct = TestContext.Current.CancellationToken;
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var high = Path.Combine(server.Root, "high");
        WriteBooks(Path.Combine(server.LibraryPath, "Series"), 6);
        WriteBooks(Path.Combine(high, "Series"), 1);
        async Task<string> CreateAsync(string name, string root, int priority) =>
            (await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name, root, backgroundPriority = priority }, ct)))["id"]!.GetValue<string>();
        var low = await CreateAsync("Low", server.LibraryPath, 0);
        var first = await CreateAsync("High", high, 1);
        await server.WaitForIdleAsync();

        async Task<Dictionary<string, DateTime>> ReadTimesAsync()
        {
            var books = server.Services.GetRequiredService<IScanRepository>();
            var infos = server.Services.GetRequiredService<IBookRepository>();
            var times = new Dictionary<string, DateTime>();
            foreach (var book in await books.ListBookFilesAsync(low, ct))
            {
                times[book.Id] = (await infos.GetFileInfoAsync(book.Id, StripWolf.Server.Domain.LibraryAccess.System, ct))!.LastModified;
            }
            return times;
        }
        var before = await ReadTimesAsync();
        Assert.Equal(6, before.Count);

        var queue = server.Services.GetRequiredService<TaskQueue>();
        var rechecks = server.Services.GetRequiredService<FileRechecks>();
        var pause = server.Services.GetRequiredService<BackgroundPause>();
        var finished = new System.Collections.Concurrent.ConcurrentQueue<(string Scan, int Done)>();
        await pause.PauseAsync(ct);
        await Task.Delay(1100, ct);
        Assert.True(rechecks.Add(low, before.Keys));
        for (var i = 0; i < 100 && !queue.IsRunning(new CheckFilesAgainTask(low).Key); i++)
        {
            await Task.Delay(50, ct);
        }
        queue.Enqueue(new ScanLibraryTask(first));
        queue.Changed += () =>
        {
            if (queue.IsRunning(new ScanLibraryTask(first).Key))
            {
                finished.Enqueue((first, rechecks.Count(low).Total - rechecks.Count(low).Done));
            }
        };
        await pause.ResumeAsync(ct);
        await server.WaitForIdleAsync();

        // the scan ran before any file was read again, and every file was read afterwards
        Assert.Equal((first, 6), finished.First());
        Assert.Equal((0, 0), rechecks.Count(low));
        Assert.All(await ReadTimesAsync(), book => Assert.True(book.Value > before[book.Key]));
    }

    private static void WriteBooks(string folder, int count)
    {
        Directory.CreateDirectory(folder);
        for (var number = 1; number <= count; number++)
        {
            CoreTestFiles.WriteZip(Path.Combine(folder, $"Book {number:00}.cbz"), [("001.jpg", CoreTestFiles.Jpeg(400, 600))]);
        }
    }

    private static BookFileInfo Book(string id) => new(id, "s1", "l1", id, id + ".cbz", 1, DateTime.UnixEpoch, "", "ERROR", "", 0, false);
}
