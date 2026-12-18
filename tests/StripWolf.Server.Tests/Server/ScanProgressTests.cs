namespace StripWolf.Server.Tests.Server;

/// <summary>The scan progress tracker: phases, unknown and known totals, speed over the window, ETA, throttling, finished tasks</summary>
public sealed class ScanProgressTests
{
    /// <summary>A clock that moves only when told to; timestamps follow it</summary>
    private sealed class StepClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;

        public override long GetTimestamp() => Now.UtcTicks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public void Advance(double seconds) => Now += TimeSpan.FromSeconds(seconds);
    }

    /// <summary>A running conversion as the conversion worker shows it</summary>
    private sealed class FakeConversion : IRunningConversion
    {
        public string Name { get; set; } = "";
        public int PagesDone { get; set; }
        public int PagesTotal { get; set; }
    }

    private static readonly FakeConversion Book = new();

    [Fact]
    public void The_total_is_unknown_until_discovery_ends()
    {
        var clock = new StepClock();
        var tracker = new ScanProgressTracker(clock);
        var progress = tracker.Start("lib", "SCAN", 4);
        progress.FilesFound(10);
        progress.FilesFound(5);
        clock.Advance(3);

        var discovering = progress.Snapshot();
        Assert.Equal("DISCOVERING", discovering.Phase);
        Assert.True(discovering.Running);
        Assert.Equal(15, discovering.FilesFound);
        Assert.Null(discovering.BooksTotal);
        Assert.Null(discovering.EtaSeconds);
        Assert.Null(discovering.BooksPerSecond);
        Assert.Equal(3, discovering.ElapsedSeconds);
        Assert.Null(discovering.EndedAt);

        progress.SetFilesFound(14);
        progress.SetPhase("COMPARING");
        progress.Compared(14, added: 6, changed: 2, deleted: 1);
        progress.SeriesDeleted(1);
        var compared = progress.Snapshot();
        Assert.Equal("COMPARING", compared.Phase);
        Assert.Equal(14, compared.FilesFound);
        Assert.Equal(14, compared.FilesCompared);
        Assert.Equal((6, 2, 1, 1), (compared.BooksAdded, compared.BooksChanged, compared.BooksDeleted, compared.SeriesDeleted));
        Assert.Null(compared.BooksTotal);
    }

    [Fact]
    public void Speed_and_eta_follow_the_recent_window()
    {
        var clock = new StepClock();
        var progress = new ScanProgressTracker(clock).Start("lib", "SCAN", 2);
        progress.StartAnalysis(100, null);

        // under the minimum span: no speed yet, so no ETA
        clock.Advance(1);
        progress.BookDone(1_000_000, error: false);
        var early = progress.Snapshot();
        Assert.Equal(100, early.BooksTotal);
        Assert.Equal(1, early.BooksDone);
        Assert.Null(early.BooksPerSecond);
        Assert.Null(early.EtaSeconds);

        // 2 books a second for 10 s: 21 books (one counted above)
        for (var i = 0; i < 10; i++)
        {
            clock.Advance(1);
            progress.BookDone(1_000_000, error: false);
            progress.BookDone(1_000_000, error: false);
        }
        var steady = progress.Snapshot();
        Assert.Equal(21, steady.BooksDone);
        Assert.Equal(21_000_000, steady.BytesDone);
        Assert.Equal(21 / 11d, steady.BooksPerSecond!.Value, 2);
        Assert.Equal(21_000_000 / 11d, steady.BytesPerSecond!.Value, 0);
        Assert.Equal(Math.Round(79 / (21 / 11d)), steady.EtaSeconds);

        // then 40 s at one book every 2 s: the window (30 s) forgets the fast start
        for (var i = 0; i < 20; i++)
        {
            clock.Advance(2);
            progress.BookDone(1_000_000, error: false);
        }
        var slow = progress.Snapshot();
        Assert.Equal(41, slow.BooksDone);
        Assert.InRange(slow.BooksPerSecond!.Value, 0.45, 0.55);
        Assert.InRange(slow.EtaSeconds!.Value, 59 / 0.55, 59 / 0.45);

        // nothing finishes for a while: the speed drops to zero, the ETA is unknown
        clock.Advance(40);
        var stalled = progress.Snapshot();
        Assert.Equal(0, stalled.BooksPerSecond);
        Assert.Null(stalled.EtaSeconds);
    }

    [Fact]
    public void A_finished_task_keeps_its_counts_and_reports_the_average_speed()
    {
        var clock = new StepClock();
        var tracker = new ScanProgressTracker(clock);
        var progress = tracker.Start("lib", "DEEP_SCAN", 2);
        progress.Errors(1);
        clock.Advance(2);
        progress.StartAnalysis(4, null);
        for (var i = 0; i < 4; i++)
        {
            clock.Advance(1);
            progress.BookDone(500, error: i == 3);
        }
        progress.SetPhase("FINISHING");
        clock.Advance(3);
        progress.End();
        progress.End("FAILED"); // ended already: stays done
        clock.Advance(10);

        var done = progress.Snapshot();
        Assert.Equal("DONE", done.Phase);
        Assert.False(done.Running);
        Assert.Equal(4, done.BooksDone);
        Assert.Equal(2, done.Errors);
        Assert.Equal(9, done.ElapsedSeconds);
        Assert.Equal(done.StartedAt.AddSeconds(9), done.EndedAt);
        Assert.Equal(1, done.BooksPerSecond);
        Assert.Equal(500, done.BytesPerSecond);
        Assert.Null(done.EtaSeconds);
        Assert.False(tracker.AnyRunning);

        // listed for a day, then forgotten
        Assert.Single(tracker.List());
        clock.Advance(ScanProgressTracker.KeepFinished.TotalSeconds + 1);
        Assert.Empty(tracker.List());
    }

    [Fact]
    public void Running_tasks_are_listed_first_and_a_new_task_replaces_the_librarys_last()
    {
        var clock = new StepClock();
        var tracker = new ScanProgressTracker(clock);
        var changes = 0;
        tracker.Changed += () => changes++;
        tracker.Start("a", "SCAN", 1).End();
        clock.Advance(1);
        var b = tracker.Start("b", "ANALYZE", 1, "ANALYZING");
        clock.Advance(1);
        tracker.Start("a", "SCAN", 1);
        Assert.Equal(["a", "b"], tracker.List().Select(p => p.LibraryId));
        b.End();
        Assert.True(tracker.AnyRunning);
        Assert.True(changes >= 4);
        tracker.Remove("a");
        Assert.Equal(["b"], tracker.List().Select(p => p.LibraryId));
    }

    [Fact]
    public void Throttling_by_a_reader_is_reported_while_analyzing()
    {
        var clock = new StepClock();
        var activity = new ServerActivity(new StripWolfOptions { InteractiveQuietMilliseconds = 2000 }, clock);
        var progress = new ScanProgressTracker(clock).Start("lib", "SCAN", 4);
        progress.StartAnalysis(10, new BackgroundThrottle(activity, clock, 4));
        Assert.False(progress.Snapshot().Throttled);

        using (activity.BeginRequest(interactive: true))
        {
            var throttled = progress.Snapshot();
            Assert.True(throttled.Throttled);
            Assert.Equal(4, throttled.Workers);
        }
        clock.Advance(3);
        Assert.False(progress.Snapshot().Throttled);

        // one worker: nothing to slow down
        var single = new ScanProgressTracker(clock).Start("other", "SCAN", 1);
        single.StartAnalysis(10, new BackgroundThrottle(activity, clock, 1));
        using (activity.BeginRequest(interactive: true))
        {
            Assert.False(single.Snapshot().Throttled);
        }
    }

    [Fact]
    public void Ignored_books_and_conversions_are_counted_after_the_scan_ended()
    {
        var clock = new StepClock();
        var tracker = new ScanProgressTracker(clock);
        var changes = 0;
        tracker.Changed += () => changes++;
        var first = tracker.Start("lib", "SCAN", 2);
        first.StartAnalysis(3, null);
        first.BookDone(100, error: false);
        first.BookDone(100, error: false, ignored: true);
        first.BookDone(100, error: true);
        first.End();
        Assert.Same(first, tracker.Find("lib"));
        Assert.Null(tracker.Find("other"));

        // three conversions queued after the scan: one runs, one converts, one fails, one had nothing to do
        first.ConversionAttached(Book, running: false);
        first.ConversionAttached(Book, running: false);
        first.ConversionAttached(Book, running: false);
        var queued = first.Snapshot();
        Assert.Equal((1, 1), (queued.BooksIgnored, queued.Errors));
        Assert.Equal((3, 0, 0, 0), (queued.ConversionsWaiting, queued.ConversionsRunning, queued.ConversionsDone, queued.ConversionsFailed));
        var version = first.Version;
        var before = changes;
        first.ConversionStarted(Book);
        Assert.True(first.Version > version, "a finished task changes (and is sent again) while its conversions go on");
        Assert.True(changes > before);
        var running = first.Snapshot();
        Assert.Equal((2, 1), (running.ConversionsWaiting, running.ConversionsRunning));
        first.ConversionEnded(converted: true);
        first.ConversionStarted(Book);
        first.ConversionEnded(converted: false);
        first.ConversionStarted(Book);
        first.ConversionEnded(converted: null);
        var ended = first.Snapshot();
        Assert.Equal((0, 0, 1, 1), (ended.ConversionsWaiting, ended.ConversionsRunning, ended.ConversionsDone, ended.ConversionsFailed));
        Assert.False(ended.Running);

        // a waiting and a running conversion move to the next scan of the library
        first.ConversionAttached(Book, running: false);
        first.ConversionAttached(Book, running: false);
        first.ConversionStarted(Book);
        var second = tracker.Start("lib", "SCAN", 2);
        first.ConversionDetached(running: true);
        second.ConversionAttached(Book, running: true);
        first.ConversionDetached(running: false);
        second.ConversionAttached(Book, running: false);
        Assert.Equal((0, 0), (first.Snapshot().ConversionsWaiting, first.Snapshot().ConversionsRunning));
        var moved = second.Snapshot();
        Assert.Equal((1, 1, 0, 0, 0), (moved.ConversionsWaiting, moved.ConversionsRunning, moved.ConversionsDone, moved.ConversionsFailed, moved.BooksIgnored));
    }

    [Fact]
    public void Conversions_show_the_book_pages_time_left_and_how_long_they_took()
    {
        var clock = new StepClock();
        var scan = new ScanProgressTracker(clock).Start("lib", "SCAN", 2);
        scan.End();
        var none = scan.Snapshot();
        Assert.Null(none.ConversionBook);
        Assert.Null(none.ConversionsElapsedSeconds);
        Assert.Null(none.ConversionsEtaSeconds);

        var first = new FakeConversion { Name = "Alpha 001" };
        var second = new FakeConversion { Name = "Alpha 002" };
        var third = new FakeConversion { Name = "Alpha 003" };
        scan.ConversionAttached(first, running: false);
        scan.ConversionAttached(second, running: false);
        scan.ConversionAttached(third, running: false);
        scan.ConversionStarted(first);
        first.PagesTotal = 40;
        first.PagesDone = 10;
        clock.Advance(10);
        var running = scan.Snapshot();
        Assert.Equal(("Alpha 001", 10, 40), (running.ConversionBook, running.ConversionPagesDone, running.ConversionPagesTotal));
        Assert.Equal(10, running.ConversionsElapsedSeconds);
        // no book converted yet: no average, no estimate
        Assert.Null(running.ConversionSecondsPerBook);
        Assert.Null(running.ConversionsEtaSeconds);

        clock.Advance(10);
        scan.ConversionEnded(converted: true);
        scan.ConversionStarted(second);
        second.PagesTotal = 10;
        second.PagesDone = 5;
        clock.Advance(4);
        var later = scan.Snapshot();
        Assert.Equal("Alpha 002", later.ConversionBook);
        Assert.Equal(20, later.ConversionSecondsPerBook);
        // one waiting (20 s) and half of the running one (10 s)
        Assert.Equal(30, later.ConversionsEtaSeconds);
        Assert.Equal(24, later.ConversionsElapsedSeconds);

        clock.Advance(6);
        scan.ConversionEnded(converted: true);
        scan.ConversionStarted(third);
        clock.Advance(5);
        scan.ConversionEnded(converted: false);
        clock.Advance(100);
        var done = scan.Snapshot();
        Assert.Null(done.ConversionBook);
        Assert.Null(done.ConversionsEtaSeconds);
        // from the first start to the last end, not until now; the failed book does not count for the average
        Assert.Equal(35, done.ConversionsElapsedSeconds);
        Assert.Equal(15, done.ConversionSecondsPerBook);
    }

    [Fact]
    public void A_catch_up_task_estimates_its_time_left_from_its_speed_since_it_started_or_resumed()
    {
        var clock = new StepClock();
        var tracker = new ScanProgressTracker(clock);
        var progress = tracker.Start("lib", ScanKinds.Maintenance, 1, ScanPhases.Analyzing);
        progress.MaintenanceStarted(Domain.MaintenanceTasks.PageHashes, 100);
        Assert.Null(progress.Snapshot().MaintenanceEtaSeconds);

        // too early: 2 books in 20 s
        clock.Advance(20);
        progress.MaintenanceBookDone();
        progress.MaintenanceBookDone();
        Assert.Null(progress.Snapshot().MaintenanceEtaSeconds);

        // 10 books in 50 s: 5 s a book, 90 books left
        clock.Advance(30);
        for (var i = 0; i < 8; i++)
        {
            progress.MaintenanceBookDone();
        }
        var running = progress.Snapshot();
        Assert.Equal((10, 100), (running.MaintenanceDone, running.MaintenanceTotal));
        Assert.Equal(450, running.MaintenanceEtaSeconds);

        // it gave way and resumes with 90 left: the estimate starts over
        progress.MaintenanceEnded();
        Assert.Null(progress.Snapshot().MaintenanceEtaSeconds);
        clock.Advance(600);
        progress.MaintenanceStarted(Domain.MaintenanceTasks.PageHashes, 90);
        clock.Advance(10);
        for (var i = 0; i < 10; i++)
        {
            progress.MaintenanceBookDone();
        }
        Assert.Equal(80, progress.Snapshot().MaintenanceEtaSeconds);
    }
}
