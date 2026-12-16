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
        var lookup = await queue.DequeueAsync(Ct);
        Assert.IsType<LookupIsbnTask>(lookup);
        queue.Done(lookup);
        var barcodes = await queue.DequeueAsync(Ct);
        Assert.IsType<ReadBarcodesTask>(barcodes);
        Assert.True(queue.HasFileWork);
        queue.Done(barcodes);
        Assert.False(queue.HasFileWork);
    }

    [Fact]
    public async Task The_isbn_lookup_goes_ahead_of_the_barcode_and_ocr_searches()
    {
        var queue = new TaskQueue(NullLogger<TaskQueue>.Instance);
        var barcodes = new ReadBarcodesTask("a");
        queue.Enqueue(barcodes);
        queue.Enqueue(new ReadIsbnTextTask("a"));
        Assert.False(queue.HasWaitingAhead(barcodes));
        queue.Enqueue(new LookupIsbnTask("a"));
        queue.Enqueue(new LookupIsbnTask("b"));
        // a running search gives way to the lookup, but the lookup itself does not (it is not above the lowest tier)
        Assert.True(queue.HasWaitingAhead(barcodes));
        Assert.False(queue.HasWaitingAbove);

        var order = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            var task = await queue.DequeueAsync(Ct);
            order.Add(task.Key);
            queue.Done(task);
        }
        Assert.Equal(["isbn-lookup:a", "isbn-lookup:b", "barcodes:a", "ocr:a"], order);
        Assert.False(queue.HasWaitingAhead(barcodes));
    }

    [Fact]
    public async Task Every_barcode_search_ends_before_the_ocr_starts()
    {
        var queue = new TaskQueue(NullLogger<TaskQueue>.Instance);
        queue.Enqueue(new ReadBarcodesTask("a"));
        queue.Enqueue(new ReadIsbnTextTask("a"));
        queue.Enqueue(new ReadIsbnTextTask("b"));
        queue.Enqueue(new ReadBarcodesTask("b"));

        // the barcode search of "a" runs, finds ISBNs, queues their lookup and gives way: it resumes after the lookup and the other
        // barcode searches, but before any OCR
        var running = await queue.DequeueAsync(Ct);
        Assert.Equal("barcodes:a", running.Key);
        queue.Enqueue(new LookupIsbnTask("a"));
        Assert.True(queue.HasWaitingAhead(running));
        queue.Enqueue(running);
        queue.Done(running);

        var order = new List<string>();
        while (queue.Pending > 0)
        {
            var task = await queue.DequeueAsync(Ct);
            order.Add(task.Key);
            if (task is ReadIsbnTextTask && order.Count == 4)
            {
                // a barcode search queued while the OCR runs (new books) goes first: the OCR gives way to it
                queue.Enqueue(new ReadBarcodesTask("c"));
                Assert.True(queue.HasWaitingAhead(task));
                queue.Enqueue(task);
            }
            queue.Done(task);
        }
        Assert.Equal(["isbn-lookup:a", "barcodes:b", "barcodes:a", "ocr:a", "barcodes:c", "ocr:b", "ocr:a"], order);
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
        queue.Enqueue(new LookupIsbnTask("a"));
        Assert.True(queue.HasWaitingAhead(running));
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
        Assert.Equal(["isbn-lookup:a", "barcodes:a", "page-hashes:a", "barcodes:b", "panels:a", "page-hashes:a", "ocr:a"], order);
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
