using StripWolf.Server.Domain;
using Microsoft.Extensions.Logging.Abstractions;

namespace StripWolf.Server.Tests.Server;

/// <summary>The background task queue: what a library's conversions wait for before they are queued</summary>
public sealed class TaskQueueTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Empty_trash_waits_on_its_own_lane_not_behind_background_work()
    {
        var queue = new TaskQueue(NullLogger<TaskQueue>.Instance);
        queue.Enqueue(new HashLibraryTask("lib"));
        queue.Enqueue(new ReadBarcodesTask("lib"));
        var hash = await queue.DequeueAsync(Ct);
        Assert.IsType<HashLibraryTask>(hash);

        // queued while the hashing runs: the second lane takes it at once, the first lane never sees it
        queue.Enqueue(new EmptyTrashTask("lib"));
        Assert.False(queue.HasWaitingAbove);
        var trash = await queue.DequeueImmediateAsync(Ct);
        Assert.IsType<EmptyTrashTask>(trash);
        Assert.Equal("lib", trash.ExclusiveLibrary);
        Assert.Equal(2, queue.CountByType().Values.Sum(count => count) - 1);
        queue.Done(trash);
        queue.Done(hash);
        Assert.IsType<ReadBarcodesTask>(await queue.DequeueAsync(Ct));
    }

    [Fact]
    public async Task What_a_person_asks_for_on_one_comic_or_series_runs_on_the_quick_lane()
    {
        var queue = new TaskQueue(NullLogger<TaskQueue>.Instance);
        queue.Enqueue(new HashLibraryTask("lib"));
        var hash = await queue.DequeueAsync(Ct);

        // the scan's own series work stays in the background; the same ask from a person moves it to the quick lane
        Assert.True(queue.Enqueue(new AnalyzeSeriesTask("lib", "s1")));
        Assert.Null(new AnalyzeSeriesTask("lib", "s1").ExclusiveLibrary);
        Assert.True(queue.Enqueue(new AnalyzeSeriesTask("lib", "s1", Asked: true)));
        Assert.True(queue.Enqueue(new RefreshSeriesMetadataTask("lib", "s2", Asked: true)));
        Assert.True(queue.Enqueue(new ReadBookIsbnTextTask("lib", "b1")));
        Assert.True(queue.Enqueue(new WriteDetailsTask("lib", "s3")));
        // asked twice: still once
        Assert.False(queue.Enqueue(new ReadBookIsbnTextTask("lib", "b1")));

        var quick = new List<ServerTask>();
        for (var i = 0; i < 4; i++)
        {
            var task = await queue.DequeueImmediateAsync(Ct);
            // series work waits for a running scan of its library; reading one comic's pages does not need to
            Assert.Equal(task is ReadBookIsbnTextTask ? null : "lib", task.ExclusiveLibrary);
            quick.Add(task);
            queue.Done(task);
        }
        Assert.Equal(["AnalyzeSeriesTask", "RefreshSeriesMetadataTask", "ReadBookIsbnTextTask", "WriteDetailsTask"],
            quick.Select(task => task.GetType().Name));
        // the promoted analysis left the background lane: only the hashing is left there, and it is running
        queue.Done(hash);
        Assert.Empty(queue.CountByType());
    }

    [Fact]
    public async Task Conversions_report_what_they_start_after()
    {
        var queue = new TaskQueue(NullLogger<TaskQueue>.Instance);
        Assert.Null(queue.ConversionsStartAfter("lib"));

        queue.Enqueue(new ScanLibraryTask("lib"));
        queue.Enqueue(new HashLibraryTask("lib"));
        queue.Enqueue(new ConvertLibraryTask("lib"));
        Assert.Equal(ConversionStartsAfter.Hashing, queue.ConversionsStartAfter("lib"));
        Assert.Null(queue.ConversionsStartAfter("other"));

        var scan = await queue.DequeueAsync(Ct);
        queue.Done(scan);
        // hashing runs: still waiting for it
        var hash = await queue.DequeueAsync(Ct);
        Assert.IsType<HashLibraryTask>(hash);
        Assert.Equal(ConversionStartsAfter.Hashing, queue.ConversionsStartAfter("lib"));
        queue.Done(hash);
        Assert.Equal(ConversionStartsAfter.Tasks, queue.ConversionsStartAfter("lib"));

        // the conversion task runs: it queues the conversions themselves, which the counts show from then on
        var convert = await queue.DequeueAsync(Ct);
        Assert.IsType<ConvertLibraryTask>(convert);
        Assert.Null(queue.ConversionsStartAfter("lib"));
        queue.Done(convert);
    }

    [Fact]
    public async Task File_work_counts_queued_and_running_tasks_but_not_the_isbn_lookup()
    {
        var queue = new TaskQueue(NullLogger<TaskQueue>.Instance);
        Assert.False(queue.HasFileWork);
        queue.Enqueue(new LookupIsbnTask("lib"));
        Assert.False(queue.HasFileWork);
        queue.Enqueue(new HashLibraryTask("lib"));
        Assert.True(queue.HasFileWork);

        var hash = await queue.DequeueAsync(Ct);
        Assert.IsType<HashLibraryTask>(hash);
        // running counts too
        Assert.True(queue.HasFileWork);
        queue.Done(hash);
        Assert.False(queue.HasFileWork);

        // the barcode search finds ISBNs: it counts, queued and running
        queue.Enqueue(new ReadBarcodesTask("lib"));
        Assert.True(queue.HasFileWork);
        var lookup = await queue.DequeueNetworkAsync(Ct);
        Assert.IsType<LookupIsbnTask>(lookup);
        queue.Done(lookup);
        var barcodes = await queue.DequeueAsync(Ct);
        Assert.IsType<ReadBarcodesTask>(barcodes);
        Assert.True(queue.HasFileWork);
        queue.Done(barcodes);
        Assert.False(queue.HasFileWork);
    }

    [Fact]
    public async Task The_isbn_lookup_runs_on_its_own_lane_beside_the_barcode_and_ocr_searches()
    {
        var queue = new TaskQueue(NullLogger<TaskQueue>.Instance);
        queue.Enqueue(new ReadBarcodesTask("a"));
        queue.Enqueue(new ReadIsbnTextTask("a"));
        var barcodes = await queue.DequeueAsync(Ct);
        Assert.Equal("barcodes:a", barcodes.Key);

        // the search found ISBNs and queues their lookup: it does not give way, the network lane takes the lookup at once
        queue.Enqueue(new LookupIsbnTask("a"));
        queue.Enqueue(new LookupIsbnTask("b"));
        Assert.False(queue.HasWaitingAhead(barcodes));
        Assert.False(queue.HasWaitingAbove);
        var lookup = await queue.DequeueNetworkAsync(Ct);
        Assert.Equal("isbn-lookup:a", lookup.Key);

        // while the lookup runs, the search queues it again (more ISBNs): it waits for the running one, the search goes on
        Assert.True(queue.Enqueue(new LookupIsbnTask("a")));
        Assert.False(queue.HasWaitingAhead(barcodes));
        queue.Done(barcodes);
        Assert.Equal("ocr:a", (await queue.DequeueAsync(Ct)).Key);
        queue.Done(lookup);
        Assert.Equal(["isbn-lookup:b", "isbn-lookup:a"], [(await queue.DequeueNetworkAsync(Ct)).Key, (await queue.DequeueNetworkAsync(Ct)).Key]);
    }

    [Fact]
    public async Task Every_barcode_search_ends_before_the_ocr_starts()
    {
        var queue = new TaskQueue(NullLogger<TaskQueue>.Instance);
        queue.Enqueue(new ReadBarcodesTask("a"));
        queue.Enqueue(new ReadIsbnTextTask("a"));
        queue.Enqueue(new ReadIsbnTextTask("b"));
        queue.Enqueue(new ReadBarcodesTask("b"));

        // the barcode search of "a" runs and gives way (a scan was queued): it resumes after the other barcode searches, but
        // before any OCR
        var running = await queue.DequeueAsync(Ct);
        Assert.Equal("barcodes:a", running.Key);
        queue.Enqueue(running);
        queue.Done(running);

        var order = new List<string>();
        while (queue.Pending > 0)
        {
            var task = await queue.DequeueAsync(Ct);
            order.Add(task.Key);
            if (task is ReadIsbnTextTask && order.Count == 3)
            {
                // a barcode search queued while the OCR runs (new books) goes first: the OCR gives way to it
                queue.Enqueue(new ReadBarcodesTask("c"));
                Assert.True(queue.HasWaitingAhead(task));
                queue.Enqueue(task);
            }
            queue.Done(task);
        }
        Assert.Equal(["barcodes:b", "barcodes:a", "ocr:a", "barcodes:c", "ocr:b", "ocr:a"], order);
    }

    [Fact]
    public async Task A_barcode_search_that_gave_way_runs_before_the_repeated_pages_and_panels()
    {
        // at startup and after a scan: barcodes, repeated pages, panels and OCR are queued; the barcode search gives way (the
        // conversions of the scan still run and a task was queued) and must not wait behind the hours of repeated pages and panels
        var queue = new TaskQueue(NullLogger<TaskQueue>.Instance);
        queue.Enqueue(new ReadBarcodesTask("a"));
        queue.Enqueue(new HashPagesTask("a"));
        queue.Enqueue(new ReadPanelsTask("a"));
        queue.Enqueue(new ReadIsbnTextTask("a"));

        var running = await queue.DequeueAsync(Ct);
        Assert.Equal("barcodes:a", running.Key);
        queue.Enqueue(running);
        queue.Done(running);

        var order = new List<string>();
        while (queue.Pending > 0)
        {
            var task = await queue.DequeueAsync(Ct);
            order.Add(task.Key);
            if (task is HashPagesTask && !order.Contains("barcodes:b"))
            {
                // a barcode search queued meanwhile (a new scan) goes first: the repeated pages give way to it
                queue.Enqueue(new ReadBarcodesTask("b"));
                Assert.True(queue.HasWaitingAhead(task));
                queue.Enqueue(task);
            }
            queue.Done(task);
        }
        Assert.Equal(["barcodes:a", "page-hashes:a", "barcodes:b", "panels:a", "page-hashes:a", "ocr:a"], order);
    }

    [Fact]
    public void Found_isbns_go_to_the_lookup_in_batches()
    {
        var clock = new ManualClock();
        var batch = new StripWolf.Server.Application.IsbnLookup.IsbnLookupBatch();
        for (var i = 1; i < StripWolf.Server.Application.IsbnLookup.IsbnLookupBatch.Size; i++)
        {
            Assert.False(batch.Found(clock));
        }
        Assert.True(batch.Found(clock));
        // a single ISBN waits at most a minute
        Assert.False(batch.Found(clock));
        clock.Ticks += (long)(StripWolf.Server.Application.IsbnLookup.IsbnLookupBatch.MaxWait.TotalSeconds * clock.TimestampFrequency);
        Assert.True(batch.Found(clock));
    }

    private sealed class ManualClock : TimeProvider
    {
        public long Ticks { get; set; } = 1;

        public override long GetTimestamp() => Ticks;
    }
}

/// <summary>A library's background priority orders its tasks against those of other libraries, within each tier</summary>
public sealed class LibraryPriorityQueueTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (TaskQueue Queue, LibraryPriorities Priorities) Queue(params (string Id, int Priority)[] libraries)
    {
        var priorities = new LibraryPriorities();
        foreach (var (id, priority) in libraries)
        {
            priorities.Set(new Library { Id = id, Name = id, BackgroundPriority = priority });
        }
        return (new TaskQueue(NullLogger<TaskQueue>.Instance, priorities: priorities), priorities);
    }

    private static async Task<List<string>> DrainAsync(TaskQueue queue, int count)
    {
        var order = new List<string>();
        for (var i = 0; i < count; i++)
        {
            var task = await queue.DequeueAsync(Ct);
            order.Add(task.Key);
            queue.Done(task);
        }
        return order;
    }

    [Fact]
    public async Task A_higher_library_goes_first_within_a_tier_but_never_across_tiers()
    {
        var (queue, _) = Queue(("de", LibraryPriority.Low), ("en", LibraryPriority.High));
        queue.Enqueue(new HashLibraryTask("de"));
        queue.Enqueue(new ScanLibraryTask("de"));
        queue.Enqueue(new HashLibraryTask("nl"));
        queue.Enqueue(new HashLibraryTask("en"));
        queue.Enqueue(new ScanLibraryTask("en"));
        queue.Enqueue(new ScanLibraryTask("nl"));

        // scans before hashing; in each tier high, normal (a library without a priority), low
        Assert.Equal(["scan:en", "scan:nl", "scan:de", "hash:en", "hash:nl", "hash:de"], await DrainAsync(queue, 6));
    }

    [Fact]
    public async Task The_library_priority_decides_before_the_search_order_and_orders_the_lookups()
    {
        var (queue, _) = Queue(("de", LibraryPriority.Low), ("en", LibraryPriority.Normal));
        queue.Enqueue(new ReadBarcodesTask("de"));
        queue.Enqueue(new ReadIsbnTextTask("de"));
        queue.Enqueue(new ReadIsbnTextTask("en"));
        queue.Enqueue(new LookupIsbnTask("de"));
        queue.Enqueue(new ReadBarcodesTask("en"));
        queue.Enqueue(new LookupIsbnTask("en"));

        Assert.Equal(["barcodes:en", "ocr:en", "barcodes:de", "ocr:de"], await DrainAsync(queue, 4));
        var first = await queue.DequeueNetworkAsync(Ct);
        queue.Done(first);
        var second = await queue.DequeueNetworkAsync(Ct);
        queue.Done(second);
        Assert.Equal(["isbn-lookup:en", "isbn-lookup:de"], [first.Key, second.Key]);
        Assert.Equal(0, queue.Pending);
    }

    [Fact]
    public async Task A_running_search_gives_way_to_a_library_with_a_higher_priority()
    {
        var (queue, _) = Queue(("de", LibraryPriority.Low));
        queue.Enqueue(new ReadBarcodesTask("de"));
        var running = await queue.DequeueAsync(Ct);
        // the searches ask with one task for every library: the running task of its type stands for it
        var self = new ReadBarcodesTask(string.Empty);
        queue.Enqueue(new ReadIsbnTextTask("en"));
        Assert.True(queue.HasWaitingAhead(self));
        Assert.True(queue.HasWaitingAhead(running));
        queue.Done(running);

        var (same, _) = Queue();
        same.Enqueue(new ReadBarcodesTask("a"));
        var first = await same.DequeueAsync(Ct);
        same.Enqueue(new ReadBarcodesTask("b"));
        same.Enqueue(new ReadIsbnTextTask("b"));
        // the same priority: the running library is not interrupted, the OCR waits for every barcode search
        Assert.False(same.HasWaitingAhead(self));
        same.Done(first);
    }

    [Fact]
    public async Task A_low_priority_task_gives_way_only_to_what_goes_first_and_then_finishes_its_library()
    {
        // the wide-cover crop of a low library, with the crop of a normal library and hashing waiting (Robin's NAS 2026-12-19)
        var (queue, _) = Queue(("de", LibraryPriority.Low), ("nl", LibraryPriority.Normal), ("en", LibraryPriority.Normal));
        queue.Enqueue(new CropWideCoversTask("nl"));
        var nl = await queue.DequeueAsync(Ct);
        var self = new CropWideCoversTask(string.Empty);
        queue.Enqueue(new CropWideCoversTask("de"));
        queue.Enqueue(new HashLibraryTask("en"));
        queue.Enqueue(new CropWideCoversTask("en"));
        queue.Enqueue(new ReadBarcodesTask("nl"));
        // the same or a lower priority, or a lower tier: the running crop goes on (it used to give way to every low task, after every book)
        Assert.False(queue.HasWaitingAhead(self));
        Assert.False(queue.HasWaitingAhead(nl));

        // a scan (a higher tier) goes first; the crop then goes on ahead of the other libraries of its priority
        queue.Enqueue(new ScanLibraryTask("de"));
        Assert.True(queue.HasWaitingAhead(self));
        Assert.True(queue.GiveWay(new CropWideCoversTask("nl", "book-7")));
        queue.Done(nl);
        Assert.Equal("scan:de", (await DrainAsync(queue, 1))[0]);
        var resumed = Assert.IsType<CropWideCoversTask>(await queue.DequeueAsync(Ct));
        Assert.Equal(("nl", "book-7"), (resumed.LibraryId, resumed.AfterBookId));
        queue.Done(resumed);
        Assert.Equal(["hash:en", "crop-covers:en", "crop-covers:de", "barcodes:nl"], await DrainAsync(queue, 4));

        // a low library's crop gives way to a waiting crop of a library with a higher priority
        queue.Enqueue(new CropWideCoversTask("de"));
        var de = await queue.DequeueAsync(Ct);
        queue.Enqueue(new CropWideCoversTask("nl"));
        Assert.True(queue.HasWaitingAhead(self));
        queue.Done(de);
    }

    [Fact]
    public async Task A_search_that_gave_way_finishes_its_library_before_the_next_one_of_the_same_priority()
    {
        var (queue, _) = Queue();
        queue.Enqueue(new ReadBarcodesTask("a"));
        var a = await queue.DequeueAsync(Ct);
        queue.Enqueue(new ReadBarcodesTask("b"));
        queue.Enqueue(new ReadIsbnTextTask("a"));
        queue.Enqueue(new HashLibraryTask("a"));
        Assert.True(queue.HasWaitingAhead(a));
        // queued again ahead of b's barcodes (it used to go behind them, so the libraries took turns), still before any OCR
        Assert.True(queue.GiveWay(new ReadBarcodesTask("a")));
        queue.Done(a);
        Assert.Equal(["hash:a", "barcodes:a", "barcodes:b", "ocr:a"], await DrainAsync(queue, 4));
    }

    [Fact]
    public async Task A_changed_priority_counts_for_tasks_already_queued()
    {
        var (queue, priorities) = Queue();
        queue.Enqueue(new HashLibraryTask("de"));
        queue.Enqueue(new HashLibraryTask("en"));
        priorities.Set(new Library { Id = "de", Name = "de", BackgroundPriority = LibraryPriority.Low });
        Assert.Equal(["hash:en", "hash:de"], await DrainAsync(queue, 2));
    }

    [Fact]
    public async Task Describe_lists_running_tasks_then_the_waiting_ones_in_the_order_they_run()
    {
        var (queue, _) = Queue(("de", LibraryPriority.Low), ("en", LibraryPriority.Normal));
        queue.Enqueue(new HashLibraryTask("en"));
        queue.Enqueue(new ReadIsbnTextTask("en"));
        queue.Enqueue(new ReadBarcodesTask("de"));
        queue.Enqueue(new ReadBarcodesTask("en"));
        queue.Enqueue(new LookupIsbnTask("en"));
        queue.Enqueue(new MaintenanceTask());

        var hash = await queue.DequeueAsync(Ct);
        Assert.IsType<HashLibraryTask>(hash);

        Assert.Equal(
            [
                new BackgroundTaskInfo("HashLibrary", "en", true),
                new BackgroundTaskInfo("Maintenance", null, false),
                // the lowest tier by library priority first, then barcodes before OCR
                new BackgroundTaskInfo("ReadBarcodes", "en", false),
                new BackgroundTaskInfo("ReadIsbnText", "en", false),
                new BackgroundTaskInfo("ReadBarcodes", "de", false),
                new BackgroundTaskInfo("LookupIsbn", "en", false),
            ],
            queue.Describe());
        Assert.Equal(queue.CountByType().Values.Sum(), queue.Describe().Count);
        queue.Done(hash);
    }
}
