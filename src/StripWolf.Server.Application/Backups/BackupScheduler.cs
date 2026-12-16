namespace StripWolf.Server.Application.Backups;

/// <summary>
/// Scheduled backups and the daily database check (docs/backup.md). Checks once a minute: a backup is due when the newest regular
/// backup is <c>StripWolf:Backup:IntervalHours</c> old and something changed since it, or a day old in any case. Not while an admin
/// paused the background work (neither the daily check nor the backup before an upgrade, which waits) or while the database is damaged (a copy of a damaged database must not push good backups out).
/// Runs beside the task queue, not in it: a long scan must not hold back a backup, and a backup reads while scans write.
/// </summary>
public sealed class BackupScheduler(BackupService backups, IDatabaseBackups database, BackgroundPause pause, StripWolfOptions options,
    TimeProvider clock, ILogger<BackupScheduler> logger) : BackgroundService
{
    /// <summary>How often the schedule is checked</summary>
    public static readonly TimeSpan Tick = TimeSpan.FromMinutes(1);

    /// <summary>The first scheduled backup waits this long after the start (the start's own work goes first)</summary>
    public static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan CheckInterval = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            backups.CleanTemporaryFiles();
            // the backup before an upgrade: the start only copied the database, so the server answered sooner (docs/backup.md)
            await backups.FinishPendingUpgradesAsync(stoppingToken);
            var started = clock.GetUtcNow();
            using var timer = new PeriodicTimer(Tick, clock);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                var now = clock.GetUtcNow();
                if (now - started < StartDelay)
                {
                    continue;
                }
                // the check reads the whole database: not while an admin paused the background work
                if (!pause.IsPaused && (backups.LastCheck is not { } check || now - check.Time >= CheckInterval))
                {
                    await backups.CheckAsync(stoppingToken);
                }
                if (await IsDueAsync(now, stoppingToken))
                {
                    try
                    {
                        await backups.CreateAsync(BackupReasons.Scheduled, cancellationToken: stoppingToken);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        // noted in LastResult and the log; tried again at the next tick only after an hour
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // shutting down
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "The backup schedule stopped");
        }
    }

    /// <summary>Whether a scheduled backup is due now</summary>
    public async Task<bool> IsDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var settings = options.Backup;
        if (!settings.Enabled || pause.IsPaused || database.Damage is not null || backups.Running is not null)
        {
            return false;
        }
        // after a failure, wait an hour before trying again (a full disk does not fill up less by trying every minute)
        if (backups.LastResult is { Error: not null } failed && now - failed.Time < TimeSpan.FromHours(1))
        {
            return false;
        }
        var latest = backups.List().FirstOrDefault(b => b.Manifest is not null && b.Reason is BackupReasons.Scheduled or BackupReasons.Manual);
        if (latest?.Manifest is not { } manifest)
        {
            return true;
        }
        var age = now - latest.Created;
        if (age >= TimeSpan.FromDays(1))
        {
            return true;
        }
        if (age < TimeSpan.FromHours(Math.Clamp(settings.IntervalHours, 1, 24)))
        {
            return false;
        }
        return await database.ChangeMarkerAsync(cancellationToken) != manifest.ChangeMarker;
    }
}
