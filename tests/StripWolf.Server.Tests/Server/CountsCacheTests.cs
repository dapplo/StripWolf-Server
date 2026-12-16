using Microsoft.Extensions.Logging.Abstractions;
using StripWolf.Server.Tests.Data;

namespace StripWolf.Server.Tests.Server;

/// <summary>The admin pages' counts: reused until a write, previous counts while a slow computation runs</summary>
public sealed class CountsCacheTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Counts_are_reused_until_a_write_and_a_slow_recount_returns_the_previous_ones()
    {
        await using var db = await TestDatabase.CreateAsync();
        var cache = new CountsCache(db.Database, TimeProvider.System, NullLogger<CountsCache>.Instance);
        var computed = 0;
        Task<string> Count(string value) => cache.GetAsync("key", _ => { computed++; return Task.FromResult(value); }, Ct);

        Assert.Equal("first", await Count("first"));
        Assert.Equal("first", await Count("second"));
        Assert.Equal(1, computed);

        // a write: counted again; a slow count gives the previous answer after the short wait, and the next request gets the new one
        await db.AddLibraryAsync();
        var slow = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("first", await cache.GetAsync("key", _ => slow.Task, Ct));
        Assert.InRange(watch.Elapsed, CountsCache.FreshWait - TimeSpan.FromMilliseconds(100), CountsCache.FreshWait + TimeSpan.FromSeconds(5));
        slow.SetResult("third");
        await Task.Delay(100, Ct);
        Assert.Equal("third", await Count("fourth"));
    }
}
