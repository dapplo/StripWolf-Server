using System.Diagnostics;
using System.Runtime;

namespace StripWolf.Server.Application.Infrastructure;

/// <summary>
/// Gives memory back to the operating system when the server has nothing to do (<c>StripWolf:IdleTrimSeconds</c>, default 60).
/// Requests and background work (scans, analysis, conversions) are counted by <see cref="ServerActivity"/>; once nothing has run for
/// the idle delay and something ran since the last trim, the trimmer closes the archives no one reads, releases ImageSharp's pooled
/// buffers, closes the database's idle read connections but one and empties SQLite's page caches, runs one compacting full garbage
/// collection (which also returns the freed heap regions), trims glibc's native heap (<see cref="NativeHeap"/>) and finally lets the
/// operating system drop the server's own files from its cache (the database, thumbnails, rendered pages and converted CBZs: Docker
/// and Synology count that cache as the container's memory, <see cref="ForgetDataFiles"/>). It runs once per idle period, never while
/// work is in flight.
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
    private readonly ServerPaths _paths;
    private readonly IComicFiles _comicFiles;
    private readonly StripWolfOptions _options;

    public IdleTrimmer(StripWolfOptions options, TimeProvider clock, ServerActivity activity, ArchiveCache archives, IImageProcessor images, IDatabaseMaintenance database,
        ServerPaths paths, IComicFiles comicFiles, ILogger<IdleTrimmer> logger)
    {
        _options = options;
        _paths = paths;
        _comicFiles = comicFiles;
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
        var files = await Task.Run(ForgetDataFiles, cancellationToken);
        LastTrimAt = _clock.GetUtcNow();
        Trims++;
        _logger.LogDebug("Idle: gave memory back in {Milliseconds} ms (managed heap {Before} -> {After} KiB, {Archives} archives and {Connections} database connections closed, native heap trimmed: {Trimmed}, {Files} files dropped from the file cache)",
            watch.ElapsedMilliseconds, heapBefore / 1024, GC.GetTotalMemory(false) / 1024, archives, connections, trimmed, files);
    }

    /// <summary>
    /// Lets the operating system drop the thumbnails and the disk caches from its cache: once the server is idle they are only memory
    /// that Docker and Synology charge to the container (on a NAS with no memory limit for it, the kernel never needs to take that
    /// memory back). Dirty pages are written first and stay until written. Returns how many files were dropped.
    /// The database and its write-ahead log stay cached unless <see cref="StripWolfOptions.KeepDatabaseCached"/> is off: on Robin's
    /// NAS (2026-12-16) the database disk read about 2 MB/s at random, so the first admin page after each idle trim waited 70 to 90 s
    /// for its counts while the dropped database was read back.
    /// </summary>
    public int ForgetDataFiles()
    {
        var files = 0;
        // read at every trim: an admin may switch it on the Settings page while the server runs
        if (!_options.KeepDatabaseCached && _database.FilePath is { Length: > 0 } databaseFile)
        {
            foreach (var file in new[] { databaseFile, databaseFile + "-wal" })
            {
                if (_comicFiles.ForgetCachedFile(file))
                {
                    files++;
                }
            }
        }
        files += _comicFiles.ForgetCachedFiles(_paths.ThumbnailsPath);
        files += _comicFiles.ForgetCachedFiles(_paths.CachePath);
        return files;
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
