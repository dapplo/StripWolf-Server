using Microsoft.Extensions.Logging.Abstractions;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Tests.Server;

/// <summary>The background task queue: what a library's conversions wait for before they are queued</summary>
public sealed class TaskQueueTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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
    public async Task The_isbn_lookup_goes_ahead_of_the_barcode_and_ocr_searches()
    {
        var queue = new TaskQueue(NullLogger<TaskQueue>.Instance);
        queue.Enqueue(new ReadBarcodesTask("a"));
        queue.Enqueue(new ReadIsbnTextTask("a"));
        Assert.False(queue.HasWaitingAboveSearch);
        queue.Enqueue(new LookupIsbnTask("a"));
        queue.Enqueue(new LookupIsbnTask("b"));
        // a running search gives way to the lookup, but the lookup itself does not (it is not above the lowest tier)
        Assert.True(queue.HasWaitingAboveSearch);
        Assert.False(queue.HasWaitingAbove);

        var order = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            var task = await queue.DequeueAsync(Ct);
            order.Add(task.Key);
            queue.Done(task);
        }
        Assert.Equal(["isbn-lookup:a", "isbn-lookup:b", "barcodes:a", "ocr:a"], order);
        Assert.False(queue.HasWaitingAboveSearch);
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
