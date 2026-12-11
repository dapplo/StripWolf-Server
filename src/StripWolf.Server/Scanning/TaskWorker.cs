using StripWolf.Server.Configuration;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Data;
using StripWolf.Server.Data.Repositories;
using StripWolf.Server.Infrastructure;
using StripWolf.Server.Reading;

namespace StripWolf.Server.Scanning;

/// <summary>The single background worker: runs queued tasks one at a time until shutdown (cancellation stops the running task)</summary>
public sealed class TaskWorker(TaskQueue queue, LibraryScanner scanner, SyncRepository sync, Database database, IdleTrimmer trimmer, IServiceProvider services,
    ILogger<TaskWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            ServerTask task;
            try
            {
                task = await queue.DequeueAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            using var work = trimmer.Begin();
            try
            {
                await RunAsync(task, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                logger.LogInformation("Task {Task} cancelled by shutdown", task.Key);
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Task {Task} failed", task.Key);
            }
            finally
            {
                queue.Done();
            }
        }
    }

    private async Task RunAsync(ServerTask task, CancellationToken cancellationToken)
    {
        switch (task)
        {
            case ScanLibraryTask scan:
                await scanner.ScanAsync(scan.LibraryId, scan.Deep, cancellationToken);
                break;
            case AnalyzeLibraryTask analyze:
                await scanner.AnalyzeAsync(analyze.LibraryId, cancellationToken);
                break;
            case RefreshMetadataTask refresh:
                await scanner.RefreshMetadataAsync(refresh.LibraryId, cancellationToken);
                break;
            case AnalyzeSeriesTask analyzeSeries:
                await scanner.AnalyzeAsync(analyzeSeries.LibraryId, cancellationToken, analyzeSeries.SeriesId, analyzeSeries.BookId);
                break;
            case RefreshSeriesMetadataTask refreshSeries:
                await scanner.RefreshMetadataAsync(refreshSeries.LibraryId, cancellationToken, refreshSeries.SeriesId, refreshSeries.BookId);
                break;
            case EmptyTrashTask trash:
                await scanner.EmptyTrashAsync(trash.LibraryId, cancellationToken);
                break;
            case HashLibraryTask hash:
                await scanner.HashAsync(hash.LibraryId, cancellationToken);
                break;
            case ConvertLibraryTask convert:
                // resolved here: the conversion service depends on the scanner, which depends on the task queue
                await services.GetRequiredService<Conversion.ConversionService>().QueueLibraryAsync(convert.LibraryId, cancellationToken);
                break;
            case RegenerateCoversTask:
                await scanner.RegenerateCoversAsync(cancellationToken);
                break;
            case MaintenanceTask:
                await services.GetRequiredService<Conversion.ConversionService>().PruneAheadOfTimeAsync(cancellationToken);
                var pruned = await sync.PruneAsync(TimeSpan.FromDays(30), cancellationToken: cancellationToken);
                await database.OptimizeAsync(cancellationToken);
                logger.LogInformation("Maintenance: pruned {Count} change log rows", pruned);
                break;
        }
    }
}

/// <summary>
/// Startup scans (<c>StripWolf:ScanOnStartup</c> or the library's own scanOnStartup), per-library interval scans (Komga's
/// scanInterval values) and daily maintenance. Also removes temporary thumbnail files left by a crash.
/// </summary>
public sealed class Scheduler(
    TaskQueue queue,
    LibraryRepository libraries,
    LibraryScanner scanner,
    ThumbnailFiles thumbnailFiles,
    StripWolfOptions options,
    TimeProvider clock,
    ILogger<Scheduler> logger) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var started = clock.GetUtcNow();
        try
        {
            thumbnailFiles.CleanTemporaryFiles();
            // after the startup scans (low priority): covers made for another ThumbnailWidth/ThumbnailHeight are made again
            queue.Enqueue(new RegenerateCoversTask());
            foreach (var library in await libraries.ListAsync(LibraryAccess.All, stoppingToken))
            {
                if (options.ScanOnStartup || library.ScanOnStartup)
                {
                    queue.Enqueue(new ScanLibraryTask(library.Id));
                }
                if (options.ConvertOnScan || library.ConvertToCbz)
                {
                    // resume the conversions a restart interrupted (books converted already are skipped); low priority, after the scans
                    queue.Enqueue(new ConvertLibraryTask(library.Id));
                }
            }

            var lastMaintenance = started;
            using var timer = new PeriodicTimer(Tick, clock);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                var now = clock.GetUtcNow();
                foreach (var library in await libraries.ListAsync(LibraryAccess.All, stoppingToken))
                {
                    if (Interval(library.ScanInterval) is { } interval && now - (scanner.LastScan(library.Id) ?? started) >= interval)
                    {
                        queue.Enqueue(new ScanLibraryTask(library.Id));
                    }
                }
                if (now - lastMaintenance >= TimeSpan.FromDays(1))
                {
                    lastMaintenance = now;
                    queue.Enqueue(new MaintenanceTask());
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // shutdown
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "The scheduler stopped");
        }
    }

    public static TimeSpan? Interval(ScanInterval interval) => interval switch
    {
        ScanInterval.Hourly => TimeSpan.FromHours(1),
        ScanInterval.Every6H => TimeSpan.FromHours(6),
        ScanInterval.Every12H => TimeSpan.FromHours(12),
        ScanInterval.Daily => TimeSpan.FromDays(1),
        ScanInterval.Weekly => TimeSpan.FromDays(7),
        _ => null,
    };
}
