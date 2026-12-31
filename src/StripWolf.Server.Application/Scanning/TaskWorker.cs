
using Microsoft.Extensions.DependencyInjection;
namespace StripWolf.Server.Application.Scanning;

/// <summary>
/// The background worker: runs queued tasks one at a time until shutdown, an admin's quick actions (<see cref="ServerTask.Immediate"/>) at once on a second lane, and the catalogue lookups (<see cref="ServerTask.NetworkOnly"/>) on a third lane beside both, so the CPU and disk work never stops for a lookup that waits for a catalogue (cancellation stops the running task). When the
/// server stops, the running and queued tasks that nothing else would queue again are saved first (<see cref="PendingTasks"/>) and
/// the <see cref="Scheduler"/> queues them again at the next start.
/// </summary>
public sealed class TaskWorker(TaskQueue queue, LibraryScanner scanner, LibraryAnalyzer analyzer, MetadataRefresher metadata, LibraryHasher hasher, LibraryWatcher watcher, ServerActivity activity, IServiceProvider services,
    IPendingTaskRepository pendingTasks, BackgroundPause pause, UnfinishedWork unfinished, FileRechecks rechecks, ILogger<TaskWorker> logger) : BackgroundService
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
            var pending = PendingTasks.Collect(queue.Snapshot(), watcher.LibrariesWithChanges(), rechecks.Left());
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
                await analyzer.AnalyzeAsync(analyze.LibraryId, cancellationToken);
                break;
            case AnalyzePendingTask pending:
                await analyzer.AnalyzePendingAsync(pending.LibraryId, cancellationToken);
                break;
            case RefreshMetadataTask refresh:
                await metadata.RefreshAsync(refresh.LibraryId, cancellationToken);
                break;
            case AnalyzeSeriesTask analyzeSeries:
                await analyzer.AnalyzeAsync(analyzeSeries.LibraryId, cancellationToken, analyzeSeries.SeriesId, analyzeSeries.BookId);
                break;
            case CheckFilesAgainTask checkAgain:
                await analyzer.CheckFilesAgainAsync(checkAgain.LibraryId, cancellationToken);
                break;
            case RefreshSeriesMetadataTask refreshSeries:
                await metadata.RefreshAsync(refreshSeries.LibraryId, cancellationToken, refreshSeries.SeriesId, refreshSeries.BookId);
                break;
            case EmptyTrashTask trash:
                await scanner.EmptyTrashAsync(trash.LibraryId, cancellationToken);
                break;
            case FindUnfinishedWorkTask:
                await unfinished.QueueAllAsync(cancellationToken);
                break;
            case HashLibraryTask hash:
                await hasher.HashAsync(hash.LibraryId, cancellationToken);
                break;
            case ConvertLibraryTask convert:
                // resolved here: the conversion service depends on the scanner, which depends on the task queue
                await services.GetRequiredService<LibraryConversions>().QueueLibraryAsync(convert.LibraryId, cancellationToken);
                break;
            case ApplyIdentificationFileTask identificationFile:
                await services.GetRequiredService<Identification.KnownIdentificationService>().ApplyAsync(identificationFile.LibraryId, cancellationToken);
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
            case ReplaceOriginalsTask replaceOriginals:
                await services.GetRequiredService<Conversion.OriginalsService>().RunAsync(replaceOriginals.LibraryId, cancellationToken);
                break;
            case MoveIntoLibraryTask moveIntoLibrary:
                await services.GetRequiredService<Uploads.WriteFolderMoves>().RunAsync(moveIntoLibrary.LibraryId, cancellationToken);
                break;
            case ArrangeFilesTask arrange:
                await services.GetRequiredService<Libraries.FolderArrangement>().RunAsync(arrange, cancellationToken);
                break;
            case AutomaticCoversTask automaticCovers:
                await services.GetRequiredService<Covers.CoverService>().MakeAutomaticCoversAsync(automaticCovers, cancellationToken);
                break;
            case RemakeCoversTask remakeCovers:
                await services.GetRequiredService<Covers.CoverService>().RemakeOutdatedCoversAsync(remakeCovers, cancellationToken);
                break;
            case CropWideCoversTask cropCovers:
                await services.GetRequiredService<Covers.CoverService>().CropWideCoversAsync(cropCovers.LibraryId, cropCovers.AfterBookId, cancellationToken);
                break;
            case LookupIsbnTask lookup:
                await services.GetRequiredService<IsbnLookup.IsbnLookupService>().RunAsync(lookup.LibraryId, cancellationToken);
                break;
            case MatchIsbnByTitleTask titleMatch:
                await services.GetRequiredService<IsbnLookup.TitleMatchService>().RunAsync(titleMatch.LibraryId, cancellationToken);
                break;
            case FillMatchedIssuesTask fillMatched:
                await services.GetRequiredService<IsbnLookup.SeriesMatchService>().RunAsync(fillMatched, cancellationToken);
                break;
            case FindIssueListsTask issueLists:
                await services.GetRequiredService<IsbnLookup.VolumeSearchService>().RunAsync(issueLists, cancellationToken);
                break;
            case FindMissingBooksTask missingBooks:
                await services.GetRequiredService<MissingBooks.MissingBooksService>().RunAsync(missingBooks, cancellationToken);
                break;
            case Identification.IdentificationTestTask identificationTest:
                await services.GetRequiredService<Identification.IdentificationTestService>().RunAsync(identificationTest.LibraryId, cancellationToken);
                break;
            case ScanTestTask test:
                await services.GetRequiredService<ScanTestService>().RunAsync(test.LibraryId, cancellationToken);
                break;
            case MaintenanceTask maintenance:
                await services.GetRequiredService<DatabaseCleanup>().RunAsync(maintenance.Manual, cancellationToken);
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
    UnfinishedWork unfinished,
    FileRechecks rechecks,
    Updates.UpdateService updates,
    StripWolfOptions options,
    IDatabaseMaintenance database,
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
                // not after a resumed deep scan, which does everything a scan does
                if ((options.ScanOnStartup || library.ScanOnStartup) && !queue.IsQueued(new ScanLibraryTask(library.Id, Deep: true).Key))
                {
                    queue.Enqueue(new ScanLibraryTask(library.Id));
                }
            }
            // what a stop left unfinished (books not analyzed yet, files not hashed, conversions, searches, ...): one quick look that
            // queues only the passes with work, instead of every pass of every library (each scan looks again for its library)
            queue.Enqueue(new FindUnfinishedWorkTask());

            await SyncWatchersAsync(stoppingToken);

            // counted from the last run, which the database keeps: a server restarted more often than once a day (an update with
            // every pre-release) would otherwise never get to it, and the change log and the free pages of the database would grow
            var lastMaintenance = await database.LastMaintenanceAsync(stoppingToken) is { } ran && ran <= started ? ran : started;
            if (lastMaintenance == started)
            {
                // a new database (or a clock that went back): the first day counts from now, across restarts too
                await database.NoteMaintenanceAsync(started, stoppingToken);
            }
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
                        // details changed by edits, catalogues or scans since the last run (queued only when there are some)
                        await unfinished.QueueAsync(library, stoppingToken, task => task is WriteDetailsTask);
                    }
                }
                if (now - lastLookupRetry >= LookupRetryCheck)
                {
                    lastLookupRetry = now;
                    foreach (var library in await libraries.ListAsync(LibraryAccess.All, stoppingToken))
                    {
                        // lookups that failed or were partial become due after FailedRetryHours, unknown ISBNs after
                        // NotFoundRetryDays (queued only when a book is due); title searches likewise, and for books whose barcode
                        // and OCR searches finished meanwhile; matched series' new books and fills; series whose issue list was not searched for yet;
                        // missing books not yet (or long ago) looked up on the remote servers
                        await unfinished.QueueAsync(library, stoppingToken,
                            task => task is LookupIsbnTask or MatchIsbnByTitleTask or FillMatchedIssuesTask or FindIssueListsTask or FindMissingBooksTask);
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
            var saved = await pendingTasks.TakeAllAsync(cancellationToken);
            foreach (var library in saved.Where(pending => pending is { Kind: PendingTasks.CheckAgain, BookId: not null }).GroupBy(pending => pending.LibraryId, StringComparer.Ordinal))
            {
                if (rechecks.Add(library.Key, library.Select(pending => pending.BookId!)))
                {
                    resumed++;
                }
            }
            foreach (var pending in saved)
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
