namespace StripWolf.Server.Application.Infrastructure;

/// <summary>
/// The database cleanup (<see cref="MaintenanceTask"/>): deletes the ahead-of-time CBZs of books that are gone, prunes the change log
/// older than 30 days, updates the query planner's statistics and gives the free pages of the file back to the disk
/// (<see cref="IDatabaseMaintenance.CompactAsync"/>). It runs once a day by itself; an admin can start it at once ("Clean up the
/// database now"), and then it compacts whatever is free, not only from a quarter of the file on. Remembers the last run for the
/// Settings page (not across restarts).
/// </summary>
public sealed class DatabaseCleanup(IDatabaseMaintenance database, ISyncRepository sync, LibraryConversions conversions, DiskSpace disk,
    TimeProvider clock, ILogger<DatabaseCleanup> logger)
{
    private readonly Lock _lock = new();
    private bool _running;
    private bool _queued;
    private DatabaseCleanupRun? _last;

    /// <summary>A manual cleanup was queued (<see cref="StatusAsync"/> shows it waiting until it runs)</summary>
    public void Queued()
    {
        lock (_lock)
        {
            _queued = true;
        }
    }

    /// <summary>The database file now, whether a cleanup waits or runs, and the last one since the start</summary>
    public async Task<DatabaseCleanupStatus> StatusAsync(CancellationToken cancellationToken = default)
    {
        var file = await database.FileStateAsync(cancellationToken);
        var lastDaily = await database.LastMaintenanceAsync(cancellationToken);
        lock (_lock)
        {
            return new DatabaseCleanupStatus(file, lastDaily, _queued, _running, _last);
        }
    }

    /// <summary>Runs the cleanup; <paramref name="manual"/>: an admin asked for it, so every free page is given back</summary>
    public async Task RunAsync(bool manual, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            _running = true;
            if (manual)
            {
                _queued = false;
            }
        }
        var started = clock.GetUtcNow();
        try
        {
            await conversions.PruneAheadOfTimeAsync(cancellationToken);
            var pruned = await sync.PruneAsync(TimeSpan.FromDays(30), cancellationToken: cancellationToken);
            await database.OptimizeAsync(cancellationToken);
            logger.LogInformation("Maintenance: pruned {Count} change log rows", pruned);
            // the next daily run counts from here, also across restarts (the scheduler reads it at its start)
            await database.NoteMaintenanceAsync(started, cancellationToken);
            // a manual run gives back any free page; the daily one only when it is worth a rebuild of an older file
            var compaction = manual
                ? await database.CompactAsync(disk.Available, minFreeShare: 0, minFreeBytes: 1, cancellationToken: cancellationToken)
                : await database.CompactAsync(disk.Available, cancellationToken: cancellationToken);
            if (compaction.Outcome == DatabaseCompactionOutcome.NoDiskSpace)
            {
                logger.LogWarning("Maintenance: the database has {Free} free bytes to give back, but the disk has no room for the copy that VACUUM needs",
                    compaction.FreeBytesBefore);
            }
            else if (compaction.Outcome != DatabaseCompactionOutcome.NotNeeded)
            {
                logger.LogInformation("Maintenance: database compacted ({Outcome}) from {Before} to {After} bytes", compaction.Outcome,
                    compaction.BytesBefore, compaction.BytesAfter);
            }
            Finish(new DatabaseCleanupRun(started, clock.GetUtcNow(), manual, pruned, compaction, null));
        }
        catch (OperationCanceledException)
        {
            Finish(null);
            throw;
        }
        catch (Exception exception)
        {
            Finish(new DatabaseCleanupRun(started, clock.GetUtcNow(), manual, 0, null, exception.Message));
            throw;
        }
    }

    private void Finish(DatabaseCleanupRun? run)
    {
        lock (_lock)
        {
            _running = false;
            _last = run ?? _last;
        }
    }
}

/// <summary>What <see cref="DatabaseCleanup.StatusAsync"/> reports</summary>
/// <param name="File">The database file now</param>
/// <param name="LastDaily">When the cleanup last ran (by itself or asked for), kept across restarts; null when it never ran</param>
/// <param name="Queued">A cleanup an admin asked for waits to run</param>
/// <param name="Running">A cleanup runs now</param>
/// <param name="Last">The last cleanup since the server started, null when none ran yet</param>
public sealed record DatabaseCleanupStatus(DatabaseFileState File, DateTimeOffset? LastDaily, bool Queued, bool Running, DatabaseCleanupRun? Last);

/// <summary>One run of the cleanup</summary>
/// <param name="Started">When it started</param>
/// <param name="Finished">When it ended</param>
/// <param name="Manual">An admin asked for it</param>
/// <param name="PrunedChanges">Change log rows deleted</param>
/// <param name="Compaction">What the compaction did, null when the run failed before it</param>
/// <param name="Error">Why the run failed, null when it worked</param>
public sealed record DatabaseCleanupRun(DateTimeOffset Started, DateTimeOffset Finished, bool Manual, int PrunedChanges, DatabaseCompaction? Compaction,
    string? Error);
