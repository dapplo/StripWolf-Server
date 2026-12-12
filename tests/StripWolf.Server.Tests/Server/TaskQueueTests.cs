using Microsoft.Extensions.Logging.Abstractions;
using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Scanning;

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
}
