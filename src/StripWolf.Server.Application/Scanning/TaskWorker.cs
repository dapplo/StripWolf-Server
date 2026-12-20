
using Microsoft.Extensions.DependencyInjection;
namespace StripWolf.Server.Application.Scanning;

/// <summary>
/// The background worker: runs queued tasks one at a time until shutdown, an admin's quick actions (<see cref="ServerTask.Immediate"/>) at once on a second lane, and the catalogue lookups (<see cref="ServerTask.NetworkOnly"/>) on a third lane beside both, so the CPU and disk work never stops for a lookup that waits for a catalogue (cancellation stops the running task). When the
/// server stops, the running and queued tasks that nothing else would queue again are saved first (<see cref="PendingTasks"/>) and
/// the <see cref="Scheduler"/> queues them again at the next start.
/// </summary>
public sealed class TaskWorker(TaskQueue queue, LibraryScanner scanner, LibraryWatcher watcher, ISyncRepository sync, IDatabaseMaintenance database, ServerActivity activity, IServiceProvider services,
    IPendingTaskRepository pendingTasks, BackgroundPause pause, ILogger<TaskWorker> logger) : BackgroundService
{
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        // saved before the running task is cancelled, so the tasks are kept even when the process is killed while it stops
        // (a container's stop timeout); a task that still finishes in between runs once more after the start, which is harmless
        await SavePendingAsync(cancellationToken);
        await base.StopAsync(cancellationToken);
    }

    private async Task SavePendingAsync(CancellationToken cancellationToken)
    {
        try
        {
            var pending = PendingTasks.Collect(queue.Snapshot(), watcher.LibrariesWithChanges());
            await pendingTasks.SaveAsync(pending, cancellationToken);
            if (pending.Count > 0)
            {
                logger.LogInformation("Stopping: {Count} unfinished tasks continue after the next start", pending.Count);
            }
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "The unfinished tasks could not be saved; the next start scans as configured");
        }
    }

    /// <summary>
    /// One lock per library, held by the tasks that name it as <see cref="ServerTask.ExclusiveLibrary"/>: the emptying of a library's
    /// trash (on the second lane) never overlaps a scan of that library, which restores, moves and soft-deletes its books
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _libraryLocks = new(StringComparer.Ordinal);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(RunLaneAsync(queue.DequeueAsync, honourPause: true, stoppingToken),
            // an admin's quick actions (empty trash): they wait neither for the running task nor for a pause
            RunLaneAsync(queue.DequeueImmediateAsync, honourPause: false, stoppingToken),
            // the catalogue lookups: network only (Metron allows one request every 3.1 s), so they run beside the barcode and OCR
            // searches and the scans instead of taking turns with them; an admin's pause stops them too
            RunLaneAsync(queue.DequeueNetworkAsync, honourPause: true, stoppingToken));

    private async Task RunLaneAsync(Func<CancellationToken, Task<ServerTask>> dequeue, bool honourPause, CancellationToken stoppingToken)
    {
        // off the caller's thread: ExecuteAsync must return to the host before the first await of each lane would
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            ServerTask task;
            try
            {
                task = await dequeue(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            SemaphoreSlim? libraryLock = null;
            // names the task for the pause: while it waits for the resume (here or at its next book) the admin's list shows it paused
            // (a quick-lane task is exempt: what a person asked for on one comic or series runs also while paused)
            using var tracked = pause.Track(task, exempt: !honourPause);
            try
            {
                if (honourPause)
                {
                    // an admin's pause: the task waits (counted as running, so a stop saves it like a running one; a running task stops
                    // at its next book, see BackgroundPause)
                    await pause.WaitAsync(stoppingToken);
                }
                if (task.ExclusiveLibrary is { } library)
                {
                    libraryLock = _libraryLocks.GetOrAdd(library, _ => new SemaphoreSlim(1, 1));
                    var waited = System.Diagnostics.Stopwatch.StartNew();
                    await libraryLock.WaitAsync(stoppingToken);
                    if (waited.Elapsed > TimeSpan.FromSeconds(5))
                    {
                        logger.LogInformation("Task {Task} waited {Seconds:0} s for the scan of its library", task.Key, waited.Elapsed.TotalSeconds);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                queue.Done(task);
                break;
            }
            using var work = activity.Begin();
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
                libraryLock?.Release();
                queue.Done(task);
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
            case ScanChangesTask changes:
                switch (watcher.TakeBatch(changes.LibraryId))
                {
                    case { FullScan: true }:
                        await scanner.ScanAsync(changes.LibraryId, deep: false, cancellationToken);
                        break;
                    case { } batch:
                        await scanner.ScanChangesAsync(changes.LibraryId, batch.Paths, cancellationToken);
                        break;
                }
                break;
            case AnalyzeLibraryTask analyze:
                await scanner.AnalyzeAsync(analyze.LibraryId, cancellationToken);
                break;
            case AnalyzePendingTask pending:
                await scanner.AnalyzePendingAsync(pending.LibraryId, cancellationToken);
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
            case ReadBarcodesTask barcodes:
                // resolved here, like the conversion service (it depends on it)
                await services.GetRequiredService<Barcodes.BarcodeService>().RunAsync(barcodes.LibraryId, cancellationToken);
                break;
            case HashPagesTask pageHashes:
                await services.GetRequiredService<PageHashes.PageHashService>().RunAsync(pageHashes.LibraryId, cancellationToken);
                break;
            case ReadPanelsTask readPanels:
                await services.GetRequiredService<Panels.PanelService>().RunAsync(readPanels.LibraryId, cancellationToken);
                break;
            case ReadBookIsbnTextTask bookOcr:
                await services.GetRequiredService<Ocr.OcrService>().ReadBookAsync(bookOcr.LibraryId, bookOcr.BookId, cancellationToken);
                break;
            case ReadIsbnTextTask ocr:
                await services.GetRequiredService<Ocr.OcrService>().RunAsync(ocr.LibraryId, cancellationToken);
                break;
            case WriteDetailsTask writeDetails:
                await services.GetRequiredService<FileDetails.FileDetailsService>().RunAsync(writeDetails, cancellationToken);
                break;
            case AutomaticCoversTask automaticCovers:
                await services.GetRequiredService<Covers.CoverService>().MakeAutomaticCoversAsync(automaticCovers, cancellationToken);
                break;
            case CropWideCoversTask cropCovers:
                await services.GetRequiredService<Covers.CoverService>().CropWideCoversAsync(cropCovers.LibraryId, cropCovers.AfterBookId, cancellationToken);
                break;
            case LookupIsbnTask lookup:
                await services.GetRequiredService<IsbnLookup.IsbnLookupService>().RunAsync(lookup.LibraryId, cancellationToken);
                break;
            case Identification.IdentificationTestTask identificationTest:
                await services.GetRequiredService<Identification.IdentificationTestService>().RunAsync(identificationTest.LibraryId, cancellationToken);
                break;
            case ScanTestTask test:
                await services.GetRequiredService<ScanTestService>().RunAsync(test.LibraryId, cancellationToken);
                break;
            case MaintenanceTask:
                await services.GetRequiredService<Conversion.ConversionService>().PruneAheadOfTimeAsync(cancellationToken);
                var pruned = await sync.PruneAsync(TimeSpan.FromDays(30), cancellationToken: cancellationToken);
                await database.OptimizeAsync(cancellationToken);
                logger.LogInformation("Maintenance: pruned {Count} change log rows", pruned);
                var disk = services.GetRequiredService<Uploads.DiskSpace>();
                var compaction = await database.CompactAsync(disk.Available, cancellationToken: cancellationToken);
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
                break;
        }
    }
}

/// <summary>
/// Startup scans (<c>StripWolf:ScanOnStartup</c> or the library's own scanOnStartup), per-library interval scans (Komga's
/// scanInterval values) and daily maintenance. Also removes temporary thumbnail files left by a crash, and once a minute lets the
/// <see cref="LibraryWatcher"/> check its watchers (libraries changed, roots gone or back, failed watchers), and starts the update
/// check when it is due (<see cref="Updates.UpdateService"/>, off the queue: a few seconds of network that must not wait for scans).
/// </summary>
public sealed class Scheduler(
    TaskQueue queue,
    ILibraryRepository libraries,
    LibraryScanner scanner,
    ThumbnailFiles thumbnailFiles,
    LibraryWatcher watcher,
    IPendingTaskRepository pendingTasks,
    Updates.UpdateService updates,
    StripWolfOptions options,
    TimeProvider clock,
    ILogger<Scheduler> logger) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromMinutes(1);

    /// <summary>How often the libraries with the ISBN lookup are checked for lookups that are due again</summary>
    private static readonly TimeSpan LookupRetryCheck = TimeSpan.FromHours(1);

    /// <summary>How often the libraries that write details into their files look for books whose details changed</summary>
    private static readonly TimeSpan DetailsWriteCheck = TimeSpan.FromMinutes(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var started = clock.GetUtcNow();
        try
        {
            thumbnailFiles.CleanTemporaryFiles();
            await ResumePendingAsync(stoppingToken);
            foreach (var library in await libraries.ListAsync(LibraryAccess.All, stoppingToken))
            {
                if (options.ScanOnStartup || library.ScanOnStartup)
                {
                    // not after a resumed deep scan, which does everything a scan does
                    if (!queue.IsQueued(new ScanLibraryTask(library.Id, Deep: true).Key))
                    {
                        queue.Enqueue(new ScanLibraryTask(library.Id));
                    }
                }
                else
                {
                    // books a scan registered but could not analyze before the server stopped (a scan analyzes them anyway)
                    queue.Enqueue(new AnalyzePendingTask(library.Id));
                }
                if (library.HashFiles)
                {
                    // files a stop interrupted before they were hashed (low priority, after the scans; nothing when all have a hash)
                    queue.Enqueue(new HashLibraryTask(library.Id));
                }
                if (options.ConvertOnScan || library.ConvertToCbz)
                {
                    // resume the conversions a restart interrupted (books converted already are skipped); low priority, after the scans
                    queue.Enqueue(new ConvertLibraryTask(library.Id));
                }
                if (library.ImportBarcodeIsbn)
                {
                    // books whose barcode was not read yet (the lowest priority: after the scans and conversions)
                    queue.Enqueue(new ReadBarcodesTask(library.Id));
                }
                if (library.HashPages)
                {
                    // page checksums and hashes a stop interrupted (the lowest priority; nothing to do when all are done)
                    queue.Enqueue(new HashPagesTask(library.Id));
                }
                // covers of wrap-around scans made before they were cropped to their front cover (low priority; nothing to do when all are)
                queue.Enqueue(new CropWideCoversTask(library.Id));
                // the ACBF panels of books analyzed before panels were kept (the lowest priority; nothing to do when all are read)
                queue.Enqueue(new ReadPanelsTask(library.Id));
                if (library.ImportOcrIsbn)
                {
                    // books whose imprint page was not read yet (after the barcodes, which are cheaper)
                    queue.Enqueue(new ReadIsbnTextTask(library.Id));
                }
                if (library.LookupIsbnMetadata)
                {
                    // books whose ISBN was not looked up yet (after the barcodes, which may find more ISBNs)
                    queue.Enqueue(new LookupIsbnTask(library.Id));
                }
                if (library.WriteDetailsToFiles)
                {
                    // details that changed while the server was stopped (low priority; nothing to do when every file has them)
                    queue.Enqueue(new WriteDetailsTask(library.Id));
                }
            }

            await SyncWatchersAsync(stoppingToken);

            var lastMaintenance = started;
            var lastLookupRetry = started;
            var lastDetailsWrite = started;
            using var timer = new PeriodicTimer(Tick, clock);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                var now = clock.GetUtcNow();
                updates.CheckIfDue(now, stoppingToken);
                foreach (var library in await libraries.ListAsync(LibraryAccess.All, stoppingToken))
                {
                    if (Interval(library.ScanInterval) is { } interval && now - (scanner.LastScan(library.Id) ?? started) >= interval)
                    {
                        queue.Enqueue(new ScanLibraryTask(library.Id));
                    }
                }
                await SyncWatchersAsync(stoppingToken);
                if (now - lastMaintenance >= TimeSpan.FromDays(1))
                {
                    lastMaintenance = now;
                    queue.Enqueue(new MaintenanceTask());
                }
                if (now - lastDetailsWrite >= DetailsWriteCheck)
                {
                    lastDetailsWrite = now;
                    foreach (var library in await libraries.ListAsync(LibraryAccess.All, stoppingToken))
                    {
                        if (library.WriteDetailsToFiles)
                        {
                            // details changed by edits, catalogues or scans since the last run; the run ends at once when there are none
                            queue.Enqueue(new WriteDetailsTask(library.Id));
                        }
                    }
                }
                if (now - lastLookupRetry >= LookupRetryCheck)
                {
                    lastLookupRetry = now;
                    foreach (var library in await libraries.ListAsync(LibraryAccess.All, stoppingToken))
                    {
                        if (library.LookupIsbnMetadata)
                        {
                            // lookups that failed or were partial become due after FailedRetryHours, unknown ISBNs after
                            // NotFoundRetryDays; the run ends at once when no book is due
                            queue.Enqueue(new LookupIsbnTask(library.Id));
                        }
                    }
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

    /// <summary>Queues the tasks that had not finished when the server stopped (saved by <see cref="TaskWorker"/>), first and in their order</summary>
    private async Task ResumePendingAsync(CancellationToken cancellationToken)
    {
        try
        {
            var resumed = 0;
            foreach (var pending in await pendingTasks.TakeAllAsync(cancellationToken))
            {
                if (PendingTasks.FromPending(pending) is { } task && queue.Enqueue(task))
                {
                    resumed++;
                }
            }
            if (resumed > 0)
            {
                logger.LogInformation("Resuming {Count} tasks that had not finished when the server stopped", resumed);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "The tasks saved at the last stop could not be read");
        }
    }

    private async Task SyncWatchersAsync(CancellationToken cancellationToken)
    {
        try
        {
            await watcher.SyncAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Updating the library watchers failed");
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
