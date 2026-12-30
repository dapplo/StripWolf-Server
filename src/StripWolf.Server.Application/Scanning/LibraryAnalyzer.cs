namespace StripWolf.Server.Application.Scanning;

/// <summary>
/// The tasks that analyze books without a scan: a whole library, one series or book, the books not analyzed yet, and the files an admin
/// wants to have checked again. Each queues the searches that follow.
/// </summary>
public sealed class LibraryAnalyzer(
    ILibraryRepository libraries,
    IScanRepository scans,
    IBookRepository books,
    AnalysisRunner analysis,
    ScanRuns runs,
    ScanProgressTracker progressTracker,
    TaskQueue queue,
    UnfinishedWork unfinished,
    FileRechecks rechecks,
    StripWolfOptions options,
    ILogger<LibraryAnalyzer> logger)
{
    /// <summary>Re-analyzes every book of a library, or of one series, or one book</summary>
    public async Task AnalyzeAsync(string libraryId, CancellationToken cancellationToken, string? seriesId = null, string? bookId = null)
    {
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken);
        if (library is null || library.Unavailable)
        {
            return;
        }
        // one book: looked up alone, not by listing the library
        var ids = bookId is not null
            ? await books.GetFileInfoAsync(bookId, LibraryAccess.System, cancellationToken) is { Deleted: false } info
                && info.LibraryId == libraryId && (seriesId is null || info.SeriesId == seriesId) ? [info.Id] : []
            : (await scans.ListBookFilesAsync(libraryId, cancellationToken))
                .Where(book => !book.Deleted && ScannedFiles.Matches(book, seriesId, bookId))
                .Select(book => book.Id)
                .ToList();
        logger.LogInformation("Analyzing {Count} books of library {Library}", ids.Count, library.Name);
        var done = 0;
        if (seriesId is null && bookId is null)
        {
            // a whole library: tracked like a scan (single series and books are quick)
            var progress = progressTracker.Start(libraryId, ScanKinds.Analyze, ScanSettings.For(library, options).Workers, ScanPhases.Analyzing, library.ImportBarcodeIsbn, library.ImportOcrIsbn);
            await runs.TrackAsync(progress, library, async () => done = await analysis.AnalyzeAsync(library, ids, cancellationToken, progress));
        }
        else
        {
            done = await analysis.AnalyzeAsync(library, ids, cancellationToken);
        }
        await QueueAnalysisWorkAsync(library, done, cancellationToken);
    }

    /// <summary>
    /// Analyzes the books of a library that are still UNKNOWN or OUTDATED (no walk), tracked like an analysis; nothing when there are
    /// none. Every scan does this after its comparison too. Not in the scan history: an import that stores a book every few seconds
    /// runs this for one or two books at a time, which would push the real scans out of it.
    /// </summary>
    public async Task AnalyzePendingAsync(string libraryId, CancellationToken cancellationToken)
    {
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken);
        if (library is null || library.Unavailable)
        {
            return;
        }
        var ids = await scans.ListBooksToAnalyzeAsync(libraryId, cancellationToken: cancellationToken);
        if (ids.Count == 0)
        {
            return;
        }
        logger.LogInformation("Analyzing {Count} books of library {Library} that were not analyzed yet", ids.Count, library.Name);
        var progress = progressTracker.Start(libraryId, ScanKinds.Analyze, ScanSettings.For(library, options).Workers, ScanPhases.Analyzing, library.ImportBarcodeIsbn, library.ImportOcrIsbn);
        var done = 0;
        await runs.TrackAsync(progress, library, async () => done = await analysis.AnalyzeAsync(library, ids, cancellationToken, progress), record: false);
        await QueueAnalysisWorkAsync(library, done, cancellationToken);
    }

    /// <summary>Whether <see cref="AnalyzePendingAsync"/> would find books to analyze (<see cref="UnfinishedWork"/>)</summary>
    public async Task<bool> HasBooksToAnalyzeAsync(Library library, CancellationToken cancellationToken) =>
        !library.Unavailable && (await scans.ListBooksToAnalyzeAsync(library.Id, limit: 1, cancellationToken)).Count > 0;

    /// <summary>
    /// Reads the files of a library again that an admin asked for as a list (<see cref="FileRechecks"/>), with the scan's workers, and
    /// shows how many are left as a catch-up task. Files added meanwhile are read too. Gives way between files to a task of a library
    /// with a higher priority and goes on with the files left after it.
    /// </summary>
    public async Task CheckFilesAgainAsync(string libraryId, CancellationToken cancellationToken)
    {
        var (before, total) = rechecks.Count(libraryId);
        if (total == 0)
        {
            return;
        }
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken);
        if (library is null || library.Unavailable)
        {
            rechecks.Clear(libraryId);
            return;
        }
        logger.LogInformation("Checking {Count} files of library {Library} again", total - before, library.Name);
        var self = new CheckFilesAgainTask(libraryId);
        var progress = progressTracker.Find(libraryId);
        var own = progress is null;
        progress ??= progressTracker.Start(libraryId, ScanKinds.Maintenance, ScanSettings.For(library, options).Workers, ScanPhases.Analyzing);
        progress.MaintenanceStarted(MaintenanceTasks.CheckAgain, total, before);
        var gaveWay = false;
        var done = 0;

        // handed to the workers one by one, so each step sees the files added or taken over meanwhile
        IEnumerable<string> Files()
        {
            // a pause does not end the task: its workers wait for the resume at their next file, like those of a scan
            while (!(gaveWay = !queue.IsPaused && queue.HasWaitingAhead(self)) && rechecks.Next(libraryId) is { } id)
            {
                yield return id;
            }
        }

        try
        {
            done = await analysis.AnalyzeAsync(library, Files(), total - before, cancellationToken, begin: id => rechecks.Begin(libraryId, id), end: id =>
            {
                rechecks.Done(libraryId, id);
                if (rechecks.Count(libraryId) is { Total: > 0 } count)
                {
                    progress.MaintenanceCounts(count.Done, count.Total);
                }
            });
            if (gaveWay)
            {
                queue.GiveWay(self);
            }
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // no file stays "queued" on the list without a task that reads it
            rechecks.Clear(libraryId);
            throw;
        }
        finally
        {
            progress.MaintenanceEnded();
            if (own)
            {
                progress.End(cancellationToken.IsCancellationRequested ? ScanPhases.Cancelled : ScanPhases.Done);
            }
        }
        await QueueAnalysisWorkAsync(library, done, cancellationToken);
    }

    /// <summary>Queues what follows the analysis of books: page hashes, barcodes, texts and lookups, where the library has them on</summary>
    public Task QueueAfterAnalysisAsync(Library library, CancellationToken cancellationToken) => QueueAnalysisWorkAsync(library, 1, cancellationToken);

    /// <summary>
    /// After an analysis outside a scan (a scan looks for all of its library's work when it ends): the searches the analyzed books may
    /// need, the barcodes, OCR and catalogue lookup only when they have work (<see cref="UnfinishedWork"/>). The repeated pages always:
    /// the analyzed pages' checksums may repeat others, and the query that would tell reads every page of the server, too much to ask
    /// after each comic a person analyzes (the pass asks it itself)
    /// </summary>
    private async Task QueueAnalysisWorkAsync(Library library, int done, CancellationToken cancellationToken)
    {
        if (done == 0)
        {
            return;
        }
        if (library.HashPages)
        {
            queue.Enqueue(new HashPagesTask(library.Id));
        }
        await unfinished.QueueAsync(library, cancellationToken, task => task is ApplyIdentificationFileTask or ReadBarcodesTask or ReadIsbnTextTask or LookupIsbnTask
            or MatchIsbnByTitleTask or FillMatchedIssuesTask);
    }
}
