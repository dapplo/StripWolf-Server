using Microsoft.Extensions.Logging.Abstractions;
using StripWolf.Server.Domain;

namespace StripWolf.Server.Tests.Core;

/// <summary>The order and the memory of the conversion queue, without converting anything</summary>
public sealed class ConversionQueueTests : IDisposable
{
    private sealed class NoSettings : IServerSettingRepository
    {
        public Task<string?> GetAsync(string name, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);

        public Task SetAsync(string name, string? value, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private readonly StripWolfOptions _options = new()
    {
        DataPath = Path.Combine(Path.GetTempPath(), "stripwolf-queue-" + Guid.NewGuid().ToString("N")),
        ConversionQueueMax = 2,
        ConvertedCacheMaxBytes = 1000,
    };

    private readonly LibraryPriorities _priorities = new();

    public void Dispose() => Directory.Delete(_options.DataPath, recursive: true);

    private ConversionQueue Queue() => new(_options, new CacheFolders(new ServerPaths(_options), _options, NullLoggerFactory.Instance), _priorities,
        new BackgroundPause(new NoSettings(), TimeProvider.System, NullLogger<BackgroundPause>.Instance));

    private static BookFileInfo Book(string id, string library = "L", long size = 1) => new(id, "S", library, id, "", size, default, "", "READY", "application/pdf", 10, false);

    private static List<string> Drain(ConversionQueue queue)
    {
        var order = new List<string>();
        while (queue.TakeNext(onlyForPeople: false) is { } job)
        {
            order.Add(job.BookId);
            queue.Start(job);
            queue.Finish(job, true);
        }
        return order;
    }

    [Fact]
    public void People_come_first_then_the_library_with_the_higher_priority()
    {
        _priorities.Set(new Library { Id = "High", Name = "High", BackgroundPriority = LibraryPriority.High });
        var queue = Queue();
        Assert.Equal(2, queue.AddForLibrary("L", ["scan 1", "scan 2"], null));
        queue.AddForLibrary("High", ["high"], null);
        queue.AddForCache(Book("read"), ConversionPriority.Reading, ConversionKinds.OnDemand, false);
        queue.AddSmaller(Book("asked"), SmallerPages.Same);
        Assert.Equal((5, false), queue.QueueCounts());
        Assert.Equal(["asked", "read", "high", "scan 1", "scan 2"], Drain(queue));
        Assert.False(queue.Busy);
    }

    [Fact]
    public void Archives_that_are_not_solid_come_last_and_hold_up_no_other_work()
    {
        var queue = Queue();
        queue.AddForLibrary("L", ["cbr 1", "cbr 2"], null, ConversionPriority.Archives);
        Assert.False(queue.Busy);
        queue.AddForLibrary("L", ["pdf"], null);
        Assert.True(queue.Busy);
        Assert.Equal(["pdf", "cbr 1", "cbr 2"], Drain(queue));
    }

    [Fact]
    public void While_paused_only_what_people_ask_for_is_taken()
    {
        var queue = Queue();
        queue.AddForLibrary("L", ["scan"], null);
        Assert.Null(queue.TakeNext(onlyForPeople: true));
        // someone wants the waiting one now
        queue.AddRequestedForLibrary(Book("scan"), false);
        Assert.Equal("scan", queue.TakeNext(onlyForPeople: true)?.BookId);
    }

    [Fact]
    public void A_failed_book_is_queued_again_only_when_someone_asks()
    {
        var queue = Queue();
        queue.AddForLibrary("L", ["book"], null);
        var job = queue.TakeNext(false)!;
        queue.Start(job);
        queue.NoteFailure(job, new ConversionFailure("book", "Book", "L", job.Kind, "broken", DateTime.UtcNow, ""));
        queue.Finish(job, false);
        Assert.Equal((ConversionStates.Failed, "broken"), (queue.StatusOf(Book("book"))!.State, queue.StatusOf(Book("book"))!.Error));
        Assert.Equal(1, queue.FailuresByLibrary()["L"]);
        Assert.Equal(0, queue.AddForLibrary("L", ["book"], null));

        queue.ForgetFailures("book");
        Assert.Null(queue.StatusOf(Book("book")));
        Assert.Equal(1, queue.AddForLibrary("L", ["book"], null));
    }

    [Fact]
    public void The_overview_of_a_library_shows_nothing_of_another_one()
    {
        var queue = Queue();
        queue.AddForLibrary("B", ["running"], null);
        queue.AddForLibrary("A", ["waiting"], null);
        queue.NoteNotPreConverted("no room", "B");
        queue.Start(queue.TakeNext(false)!);

        var ofA = queue.Snapshot(library => library == "A", "A");
        Assert.Equal(("waiting", false), Assert.Single(ofA.Shown.Select(job => (job.Job.BookId, job.Running))));
        Assert.Equal((1, 0), (ofA.Waiting, ofA.NotPreConverted));
        var ofB = queue.Snapshot(library => library == "B", "B");
        Assert.Equal(("running", true), Assert.Single(ofB.Shown.Select(job => (job.Job.BookId, job.Running))));
        Assert.Equal((0, 1), (ofB.Waiting, ofB.NotPreConverted));
        var all = queue.Snapshot(_ => true, null);
        Assert.Equal(["running", "waiting"], all.Shown.Select(job => job.Job.BookId));
        Assert.Equal((1, 1), (all.Waiting, all.NotPreConverted));
    }

    [Fact]
    public void A_job_held_for_disk_space_waits_and_runs_first_again()
    {
        var queue = Queue();
        queue.AddForLibrary("L", ["first", "second"], null);
        var job = queue.TakeNext(false)!;
        // the space is still being checked: shown as waiting
        Assert.Equal((2, false), queue.QueueCounts());
        var pause = new ConversionPause("/library", 1, 2, DateTime.UtcNow);
        Assert.True(queue.Hold(job, pause, ranOutOfSpace: false));
        Assert.False(queue.Busy);
        var again = queue.TakeNext(false)!;
        Assert.Same(job, again);
        // the same folder: nothing new to tell
        Assert.False(queue.Hold(again, pause, ranOutOfSpace: false));
        Assert.True(queue.Start(queue.TakeNext(false)!));
        Assert.Equal((1, true), queue.QueueCounts());
    }

    [Fact]
    public void Conversions_ahead_of_time_stop_at_the_pinned_share_and_readers_at_the_limit()
    {
        var queue = Queue();
        // 80 % of 1000 bytes
        Assert.Equal((2, 1), queue.AddAheadOfTime("L", [Book("a", size: 400), Book("b", size: 400), Book("c", size: 1)], null));
        Assert.True(queue.HasNotPreConverted("L"));

        queue.AddForCache(Book("1"), ConversionPriority.Reading, ConversionKinds.OnDemand, false);
        queue.AddForCache(Book("2"), ConversionPriority.Reading, ConversionKinds.OnDemand, false);
        Assert.Throws<ServiceException>(() => queue.AddForCache(Book("3"), ConversionPriority.Reading, ConversionKinds.OnDemand, false));
    }

    [Fact]
    public void A_waiting_smaller_copy_can_be_taken_back_but_not_a_running_one()
    {
        var queue = Queue();
        queue.AddSmaller(Book("book"), SmallerPages.Same);
        Assert.True(queue.IsConverting("book"));
        Assert.True(queue.CancelSmaller("book"));
        Assert.False(queue.IsConverting("book"));
        queue.AddSmaller(Book("book"), SmallerPages.Same);
        queue.Start(queue.TakeNext(false)!);
        Assert.False(queue.CancelSmaller("book"));
    }
}
