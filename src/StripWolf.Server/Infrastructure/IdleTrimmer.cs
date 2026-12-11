using System.Diagnostics;
using System.Runtime;
using StripWolf.Server.Configuration;
using StripWolf.Server.Core.Images;
using StripWolf.Server.Data;
using StripWolf.Server.Reading;

namespace StripWolf.Server.Infrastructure;

/// <summary>
/// Gives memory back to the operating system when the server has nothing to do (<c>StripWolf:IdleTrimSeconds</c>, default 60).
/// Requests (<see cref="IdleTrimMiddleware"/>) and background work (scans, analysis, conversions) are counted with
/// <see cref="Begin"/>; once nothing has run for the idle delay and something ran since the last trim, the trimmer closes the
/// archives no one reads, releases ImageSharp's pooled buffers, closes the database's idle read connections but one and empties
/// SQLite's page caches, runs one compacting full garbage collection (which also returns the freed heap regions) and finally
/// trims glibc's native heap (<see cref="NativeHeap"/>). It runs once per idle period, never while work is in flight, and costs
/// two interlocked operations per request otherwise.
/// </summary>
public sealed class IdleTrimmer : BackgroundService
{
    private readonly TimeProvider _clock;
    private readonly ILogger<IdleTrimmer> _logger;
    private readonly ArchiveCache _archives;
    private readonly ImageService _images;
    private readonly Database _database;
    private int _busy;
    private long _lastActivityTicks;

    /// <summary>1 when something ran since the last trim (startup counts as work: it allocates and then stays idle)</summary>
    private int _pending = 1;

    public IdleTrimmer(StripWolfOptions options, TimeProvider clock, ArchiveCache archives, ImageService images, Database database, ILogger<IdleTrimmer> logger)
    {
        _clock = clock;
        _archives = archives;
        _images = images;
        _database = database;
        _logger = logger;
        Delay = TimeSpan.FromSeconds(Math.Clamp(options.IdleTrimSeconds, 0, 24 * 3600));
        _lastActivityTicks = clock.GetUtcNow().UtcTicks;
    }

    /// <summary>The idle delay; zero when trimming is off</summary>
    public TimeSpan Delay { get; }

    /// <summary>Number of trims so far</summary>
    public int Trims { get; private set; }

    /// <summary>Marks the start of a request or a piece of background work; dispose the result when it is done</summary>
    public Work Begin()
    {
        Interlocked.Increment(ref _busy);
        return new Work(this);
    }

    /// <summary>A running request or piece of work</summary>
    public readonly struct Work(IdleTrimmer trimmer) : IDisposable
    {
        public void Dispose() => trimmer?.End();
    }

    private void End()
    {
        Volatile.Write(ref _lastActivityTicks, _clock.GetUtcNow().UtcTicks);
        Volatile.Write(ref _pending, 1);
        Interlocked.Decrement(ref _busy);
    }

    /// <summary>true when trimming is on, nothing runs, nothing ran for the idle delay, and something ran since the last trim</summary>
    public bool IsDue()
    {
        if (Delay <= TimeSpan.Zero || Volatile.Read(ref _pending) == 0 || Volatile.Read(ref _busy) != 0)
        {
            return false;
        }
        var idle = _clock.GetUtcNow().UtcTicks - Volatile.Read(ref _lastActivityTicks);
        return idle >= Delay.Ticks;
    }

    /// <summary>Trims when <see cref="IsDue"/>; returns whether it did</summary>
    public async Task<bool> TrimIfDueAsync(CancellationToken cancellationToken)
    {
        if (!IsDue())
        {
            return false;
        }
        Volatile.Write(ref _pending, 0);
        await TrimAsync(cancellationToken);
        return true;
    }

    /// <summary>Gives memory back now (each step is cheap when there is nothing to give back)</summary>
    public async Task TrimAsync(CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        var heapBefore = GC.GetTotalMemory(false);
        var archives = _archives.CloseUnused();
        _images.ReleaseRetainedResources();
        var connections = await _database.ReleaseMemoryAsync(cancellationToken);
        // Compacting, also the large object heap; "aggressive" decommits the freed regions instead of keeping them for later
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        var trimmed = NativeHeap.Trim();
        Trims++;
        _logger.LogDebug("Idle: gave memory back in {Milliseconds} ms (managed heap {Before} -> {After} KiB, {Archives} archives and {Connections} database connections closed, native heap trimmed: {Trimmed})",
            watch.ElapsedMilliseconds, heapBefore / 1024, GC.GetTotalMemory(false) / 1024, archives, connections, trimmed);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (Delay <= TimeSpan.Zero)
        {
            return;
        }
        // Checked at half the delay (at most every 30 s): a trim comes between 1 and 1.5 delays after the last activity
        var period = TimeSpan.FromTicks(Math.Clamp(Delay.Ticks / 2, TimeSpan.TicksPerSecond, 30 * TimeSpan.TicksPerSecond));
        using var timer = new PeriodicTimer(period, _clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await TrimIfDueAsync(stoppingToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    _logger.LogWarning("Giving memory back failed: {Reason}", exception.Message);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // shutdown
        }
    }
}

/// <summary>Counts every request as activity for the <see cref="IdleTrimmer"/> (first in the pipeline)</summary>
public sealed class IdleTrimMiddleware(RequestDelegate next, IdleTrimmer trimmer)
{
    public async Task InvokeAsync(HttpContext context)
    {
        using var work = trimmer.Begin();
        await next(context);
    }
}
