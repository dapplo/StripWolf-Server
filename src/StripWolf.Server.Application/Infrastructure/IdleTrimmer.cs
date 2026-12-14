using System.Diagnostics;
using System.Runtime;

namespace StripWolf.Server.Application.Infrastructure;

/// <summary>
/// Gives memory back to the operating system when the server has nothing to do (<c>StripWolf:IdleTrimSeconds</c>, default 60).
/// Requests and background work (scans, analysis, conversions) are counted by <see cref="ServerActivity"/>; once nothing has run for
/// the idle delay and something ran since the last trim, the trimmer closes the archives no one reads, releases ImageSharp's pooled
/// buffers, closes the database's idle read connections but one and empties SQLite's page caches, runs one compacting full garbage
/// collection (which also returns the freed heap regions) and finally trims glibc's native heap (<see cref="NativeHeap"/>). It runs
/// once per idle period, never while work is in flight.
/// A client that sends a request more often than the idle delay (an open browser tab, an app syncing, a proxy's health check) would
/// keep the server from ever being idle: so it also trims when no background work has run for the delay, nothing is in flight
/// right now and the last trim is at least <see cref="BusyTrimFactor"/> delays ago (ten minutes by default).
/// </summary>
public sealed class IdleTrimmer : BackgroundService
{
    private readonly TimeProvider _clock;
    private readonly ILogger<IdleTrimmer> _logger;
    private readonly ArchiveCache _archives;
    private readonly IImageProcessor _images;
    private readonly IDatabaseMaintenance _database;
    private readonly ServerActivity _activity;

    public IdleTrimmer(StripWolfOptions options, TimeProvider clock, ServerActivity activity, ArchiveCache archives, IImageProcessor images, IDatabaseMaintenance database,
        ILogger<IdleTrimmer> logger)
    {
        _clock = clock;
        _activity = activity;
        _archives = archives;
        _images = images;
        _database = database;
        _logger = logger;
        Delay = TimeSpan.FromSeconds(Math.Clamp(options.IdleTrimSeconds, 0, 24 * 3600));
    }

    /// <summary>Delays between two trims while requests keep coming but no background work runs</summary>
    public const int BusyTrimFactor = 10;

    /// <summary>The idle delay; zero when trimming is off</summary>
    public TimeSpan Delay { get; }

    /// <summary>Number of trims so far</summary>
    public int Trims { get; private set; }

    /// <summary>When the last trim ended (UTC), null before the first</summary>
    public DateTimeOffset? LastTrimAt { get; private set; }

    /// <summary>The working set right after the last trim: the server's floor (0 before the first)</summary>
    public long WorkingSetAfterTrim { get; private set; }

    /// <summary>true when trimming is on, nothing runs, nothing ran for the idle delay, and something ran since the last trim</summary>
    public bool IsDue()
    {
        if (Delay <= TimeSpan.Zero || !_activity.HasPending || _activity.IsBusy)
        {
            return false;
        }
        if (_activity.IdleFor >= Delay)
        {
            return true;
        }
        // requests keep coming, but only requests: trim now and then anyway
        return _activity.BackgroundIdleFor >= Delay && (LastTrimAt is not { } last || _clock.GetUtcNow() - last >= Delay * BusyTrimFactor);
    }

    /// <summary>Trims when <see cref="IsDue"/>; returns whether it did</summary>
    public async Task<bool> TrimIfDueAsync(CancellationToken cancellationToken)
    {
        if (!IsDue())
        {
            return false;
        }
        _activity.TakePending();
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
        WorkingSetAfterTrim = Environment.WorkingSet;
        LastTrimAt = _clock.GetUtcNow();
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
