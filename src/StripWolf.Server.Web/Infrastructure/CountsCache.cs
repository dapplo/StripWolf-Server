using System.Collections.Concurrent;

namespace StripWolf.Server.Web.Infrastructure;

/// <summary>
/// Keeps the answers of the admin pages' expensive counts (the library totals, the per-library task counts: passes over every book)
/// so a page never waits minutes for them on a slow disk. An answer is used again as long as nothing was written to the database
/// since and it is younger than <see cref="MaxAge"/>; otherwise it is computed again, and the request waits for that at most
/// <see cref="FreshWait"/> before it gets the previous answer (the computation goes on and the next request gets it). Only the first
/// request for a key waits for the whole computation. One computation per key at a time; entries unused for
/// <see cref="Unused"/> are dropped, so the cache holds only what the open admin pages ask for.
/// </summary>
public sealed class CountsCache
{
    /// <summary>How long a request waits for new counts before it takes the previous ones</summary>
    public static readonly TimeSpan FreshWait = TimeSpan.FromSeconds(2);

    /// <summary>Counts are computed again after this long even without a write (they also hold in-memory queue states)</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan Unused = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly TimeProvider _clock;
    private readonly ILogger<CountsCache> _logger;
    private long _writes;

    public CountsCache(IDatabaseMaintenance database, TimeProvider clock, ILogger<CountsCache> logger)
    {
        _clock = clock;
        _logger = logger;
        database.Committed += () => Interlocked.Increment(ref _writes);
    }

    private sealed class Entry
    {
        public readonly Lock Lock = new();
        public object? Value;
        public long Writes = -1;
        public DateTimeOffset At;
        public DateTimeOffset Used;
        public Task<object>? Computing;
    }

    /// <summary>The counts for <paramref name="key"/> (include who asks when they depend on the user), computed by <paramref name="compute"/></summary>
    public async Task<T> GetAsync<T>(string key, Func<CancellationToken, Task<T>> compute, CancellationToken cancellationToken) where T : class
    {
        var now = _clock.GetUtcNow();
        DropUnused(now);
        var entry = _entries.GetOrAdd(key, _ => new Entry());
        Task<object> computing;
        object? previous;
        lock (entry.Lock)
        {
            entry.Used = now;
            var writes = Interlocked.Read(ref _writes);
            previous = entry.Value;
            if (previous is not null && entry.Writes == writes && now - entry.At < MaxAge)
            {
                return (T)previous;
            }
            computing = entry.Computing ??= ComputeAsync(key, entry, writes, compute);
        }
        if (previous is null)
        {
            return (T)await computing.WaitAsync(cancellationToken);
        }
        try
        {
            return (T)await computing.WaitAsync(FreshWait, _clock, cancellationToken);
        }
        catch (TimeoutException)
        {
            return (T)previous;
        }
    }

    private async Task<object> ComputeAsync<T>(string key, Entry entry, long writes, Func<CancellationToken, Task<T>> compute) where T : class
    {
        // not the request's token: a request that gave up must not waste the work the next one needs
        await Task.Yield();
        var started = _clock.GetUtcNow();
        try
        {
            var value = await compute(CancellationToken.None);
            lock (entry.Lock)
            {
                entry.Value = value;
                entry.Writes = writes;
                entry.At = started;
            }
            var took = _clock.GetUtcNow() - started;
            if (took > FreshWait)
            {
                _logger.LogInformation("Counting {Key} took {Seconds:0.0} s (the pages showed the previous counts meanwhile)", key, took.TotalSeconds);
            }
            return value;
        }
        finally
        {
            lock (entry.Lock)
            {
                entry.Computing = null;
            }
        }
    }

    private void DropUnused(DateTimeOffset now)
    {
        foreach (var (key, entry) in _entries)
        {
            if (now - entry.Used > Unused && entry.Computing is null)
            {
                _entries.TryRemove(key, out _);
            }
        }
    }
}
