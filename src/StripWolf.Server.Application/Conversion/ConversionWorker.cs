using System.Diagnostics;

namespace StripWolf.Server.Application.Conversion;

/// <summary>
/// The background service that takes the conversions from the <see cref="ConversionQueue"/>, one book at a time (all PDF rendering goes
/// through the single PDFium thread anyway, at the lowest priority so readers come first), has them done (<see cref="ConversionRunner"/>)
/// and records what became of them.
/// <para>
/// <b>Free space</b>: before each conversion the volumes it writes to (the conversion temp folder or the converted cache, and a
/// library conversion's write folder) must have room for the expected CBZ (<see cref="ConversionSpace"/>) plus
/// StripWolf:ConversionReserveBytes. When one has not, or a conversion runs out of space anyway, the conversions pause
/// (<see cref="ConversionOverview.Paused"/>): the book stays queued and nothing is counted as failed; every minute the space is
/// checked again and the conversions go on by themselves. A book that ran out of space is expected to need twice as much the next
/// time; after <see cref="DiskFullTriesMax"/> such tries it fails like any other conversion.
/// </para>
/// </summary>
public sealed class ConversionWorker(
    ConversionQueue queue,
    ConversionRunner runner,
    ConversionSpace space,
    LibraryConversions libraryConversions,
    StoredCbzs stored,
    IBookRepository books,
    IConversionHistoryRepository history,
    ServerPaths paths,
    ServerActivity activity,
    BackgroundPause adminPause,
    ILogger<ConversionWorker> logger) : BackgroundService
{
    /// <summary>How often a book may run out of disk space before it counts as failed (each time it is expected to need twice as much)</summary>
    internal const int DiskFullTriesMax = 3;

    /// <summary>While the conversions are paused for disk space, the space is checked again this often (tests shorten it)</summary>
    internal TimeSpan SpaceRetryInterval { get; set; } = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        SweepTempFolder();
        try
        {
            await libraryConversions.PruneAheadOfTimeAsync(stoppingToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Pruning the converted cache failed: {Reason}", exception.Message);
        }
        try
        {
            await stored.RecordMissingSizesAsync(stoppingToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Recording the sizes of stored CBZs failed: {Reason}", exception.Message);
        }
        try
        {
            await adminPause.LoadAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        adminPause.Changed += OnPauseChanged;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await queue.WaitAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            // while an admin paused the background work only the conversions someone asked for or reads run; the others wait for
            // the resume, which signals once per job (OnPauseChanged)
            if (queue.TakeNext(onlyForPeople: adminPause.IsPaused) is not { } job)
            {
                continue;
            }
            var pause = await space.CheckAsync(job, stoppingToken);
            if (pause is { Short: true })
            {
                Hold(job, pause.Value.Pause, ranOutOfSpace: false);
                if (!await WaitForSpaceAsync(stoppingToken))
                {
                    break;
                }
                continue;
            }
            if (queue.Start(job))
            {
                logger.LogInformation("Conversions go on: there is enough free disk space again");
            }
            using var work = activity.Begin();
            var started = Stopwatch.GetTimestamp();
            // for the task the job counts for: converted, failed, or nothing to do (null)
            bool? outcome = null;
            string? failed = null;
            var heldBack = false;
            try
            {
                outcome = await runner.RunAsync(job, stoppingToken) ? true : null;
                queue.ForgetFailureOf(job);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception) when (ConversionSpace.IsDiskFull(exception) && job.DiskFullTries + 1 < DiskFullTriesMax)
            {
                // not the book's fault: it waits for room, expected to need twice as much
                job.DiskFullTries++;
                logger.LogWarning("Converting book {BookId} to CBZ ran out of disk space: {Reason}", job.BookId, exception.Message);
                heldBack = true;
            }
            catch (Exception exception)
            {
                var reason = exception is PdfException or IOException or ServiceException or InvalidDataException or NotSupportedException ? exception.Message : exception.GetType().Name;
                logger.LogWarning("Converting book {BookId} to CBZ failed: {Reason}", job.BookId, exception.Message);
                var name = "";
                var source = "";
                try
                {
                    var info = await books.GetFileInfoAsync(job.BookId, LibraryAccess.System, CancellationToken.None);
                    name = info?.Name ?? "";
                    source = ConvertibleBooks.SourceOf(info, job.Kind);
                }
                catch (Exception lookup) when (lookup is not OperationCanceledException)
                {
                    // the name is for display only
                }
                outcome = false;
                failed = reason;
                if (job.BookName.Length == 0)
                {
                    job.BookName = name;
                    job.Source = source;
                }
                queue.NoteFailure(job, new ConversionFailure(job.BookId, name, job.LibraryId, job.Kind, reason, DateTime.UtcNow, source,
                    OverLimit: exception is PdfRenderLimitException, RaisedLimits: job.RaisedLimits, PageSize: job.PageSize));
            }
            finally
            {
                if (!heldBack)
                {
                    queue.Finish(job, outcome);
                    if (outcome is not null)
                    {
                        await RecordHistoryAsync(job, failed, Stopwatch.GetElapsedTime(started));
                    }
                }
                // PDFium, the image encoder and the archive reader leave their freed working memory in the C heap. The idle trimmer gives
                // it back, but not while one book follows the other: after an hour of PDFs in a row a NAS held 2.4 GB that one trim gave back
                NativeHeap.Trim();
            }
            if (heldBack)
            {
                // the half-written CBZ is deleted by now, so the space looks free again: pause for the folder with the least room anyway
                var after = await space.CheckAsync(job, CancellationToken.None);
                Hold(job, after?.Pause ?? space.TempFolder(), ranOutOfSpace: true);
                if (!await WaitForSpaceAsync(stoppingToken))
                {
                    break;
                }
            }
        }
    }

    /// <summary>Puts a job back in the queue (it runs first again once there is room) and pauses the conversions</summary>
    private void Hold(QueuedConversion job, ConversionPause pause, bool ranOutOfSpace)
    {
        if (queue.Hold(job, pause, ranOutOfSpace))
        {
            logger.LogWarning("Conversions paused: {Folder} has {Free} bytes free, the next CBZ needs {Needed} (with StripWolf:ConversionReserveBytes); they go on once there is room",
                pause.Folder, pause.FreeBytes, pause.NeededBytes);
        }
    }

    /// <summary>After an admin resumed the background work: wakes the worker for each job the pause held back</summary>
    private void OnPauseChanged()
    {
        if (!adminPause.IsPaused)
        {
            queue.WakeForAll();
        }
    }

    /// <summary>Waits before the space is checked again; false when the server stops</summary>
    private async Task<bool> WaitForSpaceAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(SpaceRetryInterval, stoppingToken);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Adds a converted or failed book to the history (a failure to write it is logged, never thrown)</summary>
    private async Task RecordHistoryAsync(QueuedConversion job, string? error, TimeSpan took)
    {
        try
        {
            await history.AddAsync(new ConversionHistory(0, default, job.BookId, job.BookName, job.LibraryId, job.Source, job.Reason,
                error is null ? job.Destination : ConversionDestinations.None, error is null ? job.TargetFile : null,
                job.Pages, error is null ? job.Bytes : 0, took.TotalSeconds, error), CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("The conversion of book {BookId} was not added to the history: {Reason}", job.BookId, exception.Message);
        }
    }

    /// <summary>Deletes what a conversion stopped by a crash left in the conversion temp folder (no job runs yet)</summary>
    private void SweepTempFolder()
    {
        try
        {
            foreach (var entry in new DirectoryInfo(paths.ConversionTempPath).EnumerateFileSystemInfos())
            {
                if (entry is DirectoryInfo folder)
                {
                    folder.Delete(recursive: true);
                }
                else
                {
                    entry.Delete();
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("The conversion temp folder could not be cleaned: {Reason}", exception.Message);
        }
    }
}
