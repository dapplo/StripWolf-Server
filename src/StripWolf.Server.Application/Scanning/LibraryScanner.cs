using StripWolf.Server.Application.Libraries;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace StripWolf.Server.Application.Scanning;

/// <summary>
/// Scans a library, or only its changed folders: walks (<see cref="ScanWalks"/>), compares with the database (<see cref="LibraryComparer"/>),
/// analyzes the new and changed books (<see cref="AnalysisRunner"/>), cleans up and queues what follows (<see cref="UnfinishedWork"/>).
/// Safety rules: a missing root marks the library unavailable and deletes nothing; nothing is soft-deleted below a folder the walker
/// could not read (<see cref="LibraryScan.Errors"/>).
/// </summary>
public sealed class LibraryScanner(
    ILibraryRepository libraries,
    IScanRepository scans,
    ScanWalks walks,
    LibraryComparer comparer,
    CopyPlacer copies,
    LibraryArtwork artwork,
    AnalysisRunner analysis,
    ScanRuns runs,
    ScanProgressTracker progressTracker,
    OriginalReplacement replacement,
    WriteFolderMoves writeFolderMoves,
    FolderArrangement arrangement,
    UnfinishedWork unfinished,
    ThumbnailFiles thumbnailFiles,
    BackgroundThreads background,
    StripWolfOptions options,
    TimeProvider clock,
    ILogger<LibraryScanner> logger)
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastScan = new(StringComparer.Ordinal);

    /// <summary>When a library was last scanned (in this process)</summary>
    public DateTimeOffset? LastScan(string libraryId) => _lastScan.TryGetValue(libraryId, out var time) ? time : null;

    /// <summary>Scans a whole library; with <paramref name="deep"/> every book is analyzed again, not only the new and changed ones</summary>
    public async Task ScanAsync(string libraryId, bool deep, CancellationToken cancellationToken)
    {
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken);
        if (library is null)
        {
            return;
        }
        _lastScan[libraryId] = clock.GetUtcNow();
        var progress = progressTracker.Start(libraryId, deep ? ScanKinds.DeepScan : ScanKinds.Scan, ScanSettings.For(library, options).Workers, barcodes: library.ImportBarcodeIsbn, ocr: library.ImportOcrIsbn);
        await runs.TrackAsync(progress, library, () => RunScanAsync(library, deep, progress, cancellationToken));
    }

    private async Task RunScanAsync(Library library, bool deep, ScanProgress progress, CancellationToken cancellationToken)
    {
        var libraryId = library.Id;
        var watch = Stopwatch.StartNew();
        logger.LogInformation("Scanning library {Library}{Deep}", library.Name, deep ? " (deep)" : "");

        LibraryScan walk;
        LibraryFolders folders;
        try
        {
            if (!Directory.Exists(library.Root))
            {
                throw new DirectoryNotFoundException();
            }
            folders = LibraryFolders.Of(library);
            await replacement.FinishMovesAsync(library, cancellationToken);
            await writeFolderMoves.FinishAsync(library, cancellationToken);
            await arrangement.FinishAsync(library, cancellationToken);
            walk = await background.Run(() => walks.Walk(library, folders, progress, cancellationToken), cancellationToken);
        }
        catch (DirectoryNotFoundException)
        {
            logger.LogWarning("The root of library {Library} is missing; the library is marked unavailable and nothing is deleted", library.Name);
            await libraries.SetUnavailableAsync(libraryId, true, cancellationToken);
            progress.Errors(1);
            progress.End(ScanPhases.Failed);
            return;
        }
        if (library.Unavailable)
        {
            await libraries.SetUnavailableAsync(libraryId, false, cancellationToken);
        }
        foreach (var error in walk.Errors.Take(20))
        {
            logger.LogWarning("Scan of {Library}: {Message}", library.Name, error.Message);
        }

        progress.SetFilesFound(ScanWalks.CountBooks(library, walk));
        progress.Errors(walk.Errors.Count);
        progress.SetPhase(ScanPhases.Comparing);

        var storedBooks = await scans.ListBookFilesAsync(libraryId, cancellationToken);
        var storedSeries = await scans.ListSeriesFilesAsync(libraryId, cancellationToken);
        var presentSeries = await comparer.CompareAsync(library, folders, walk, storedBooks, storedSeries, progress, cancellationToken);
        var deleted = await scans.SoftDeleteMissingSeriesAsync(libraryId, presentSeries, cancellationToken);
        progress.SeriesDeleted(deleted.Count);
        await copies.PlaceCopiesAsync(library, walk, cancellationToken);
        var analyzed = await AnalyzeAndCleanUpAsync(library, walk, storedSeries, storedBooks, deep, progress, cancellationToken);
        await libraries.SetLastScanAsync(libraryId, cancellationToken);
        logger.LogInformation("Scanned library {Library} in {Seconds:0.0} s: {Series} series folders, {Analyzed} books analyzed, {Deleted} series gone",
            library.Name, watch.Elapsed.TotalSeconds, walk.Series.Count + walk.OneShots.Count, analyzed, deleted.Count);
    }

    /// <summary>
    /// Scans only what the file watcher saw change (<see cref="LibraryWatcher"/>): the folders of the changed paths (their own files)
    /// and the changed folders (walked with their sub-folders), compared with the database like a full scan; series inside those
    /// folders that are gone are soft-deleted, nothing else is. New and changed books are analyzed as after a full scan. Falls back
    /// to a full scan when the library was unavailable or the changes are too spread out (<see cref="ChangeScopes"/>).
    /// </summary>
    public async Task ScanChangesAsync(string libraryId, IReadOnlyCollection<string> paths, CancellationToken cancellationToken)
    {
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken);
        if (library is null || paths.Count == 0)
        {
            return;
        }
        if (!Directory.Exists(library.Root))
        {
            logger.LogWarning("The root of library {Library} is missing; the library is marked unavailable and nothing is deleted", library.Name);
            await libraries.SetUnavailableAsync(libraryId, true, cancellationToken);
            return;
        }
        var root = PathSafety.GetCanonicalPath(library.Root);
        var scopes = library.Unavailable ? null : ChangeScopes.From(root, paths, Directory.Exists, File.Exists);
        if (scopes is null)
        {
            await ScanAsync(libraryId, deep: false, cancellationToken);
            return;
        }
        var progress = progressTracker.Start(libraryId, ScanKinds.Changes, ScanSettings.For(library, options).Workers, barcodes: library.ImportBarcodeIsbn, ocr: library.ImportOcrIsbn);
        await runs.TrackAsync(progress, library, () => RunChangesAsync(library, root, scopes, progress, cancellationToken));
    }

    private async Task RunChangesAsync(Library library, string root, IReadOnlyList<ChangeScope> scopes, ScanProgress progress, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        var folders = LibraryFolders.Of(library);
        scopes = ChangeScopes.WholeSeries(scopes, folders);
        await replacement.FinishMovesAsync(library, cancellationToken);
        await writeFolderMoves.FinishAsync(library, cancellationToken);
        await arrangement.FinishAsync(library, cancellationToken);
        var walk = await background.Run(() => walks.WalkChanges(library, folders, root, scopes, progress, cancellationToken), cancellationToken);
        foreach (var error in walk.Errors.Take(20))
        {
            logger.LogWarning("Scan of {Library}: {Message}", library.Name, error.Message);
        }
        progress.SetFilesFound(ScanWalks.CountBooks(library, walk));
        progress.Errors(walk.Errors.Count);
        progress.SetPhase(ScanPhases.Comparing);

        var storedBooks = await scans.ListBookFilesAsync(library.Id, cancellationToken);
        var storedSeries = await scans.ListSeriesFilesAsync(library.Id, cancellationToken);
        var presentSeries = await comparer.CompareAsync(library, folders, walk, storedBooks, storedSeries, progress, cancellationToken);

        // the series inside the scanned folders that are gone (a one-shot's url is its book file, in the folder it lies in)
        var errorPaths = walk.Errors.Select(error => error.Path).ToList();
        var bookUrls = storedBooks.Select(book => book.Url).ToHashSet(StringComparer.Ordinal);
        // read again: a series that followed its books to a new folder during the comparison has a new path now
        var gone = (await scans.ListSeriesFilesAsync(library.Id, cancellationToken))
            .Where(series => !series.Deleted && !presentSeries.Contains(series.Url) && !ScannedFiles.IsUnderAny(series.Url, errorPaths)
                && scopes.Any(scope => scope.Contains(series.Url, bookUrls.Contains(series.Url))))
            .Select(series => series.Id)
            .ToList();
        if (gone.Count > 0)
        {
            await scans.SoftDeleteSeriesAsync(gone, cancellationToken);
            progress.SeriesDeleted(gone.Count);
        }
        await copies.PlaceCopiesAsync(library, walk, cancellationToken);
        // the trash is not emptied here: the other half of a move (its new folder still busy) may come with a later batch and should
        // find the book in the trash; the next full scan empties it
        var analyzed = await AnalyzeAndCleanUpAsync(library, walk, storedSeries, storedBooks, deep: false, progress, cancellationToken, emptyTrash: false);
        logger.LogInformation("Scanned {Folders} changed folders of library {Library} in {Seconds:0.0} s: {Series} series folders, {Analyzed} books analyzed, {Deleted} series gone",
            scopes.Count, library.Name, watch.Elapsed.TotalSeconds, walk.Series.Count + walk.OneShots.Count, analyzed, gone.Count);
    }

    /// <summary>
    /// What follows the comparison: local artwork, removal of emptied series, analysis of new and changed books (all with
    /// <paramref name="deep"/>), emptying the trash (only with <paramref name="emptyTrash"/>) and queueing the passes with work left, such
    /// as hashing and conversion. Returns how many books were analyzed.
    /// </summary>
    private async Task<int> AnalyzeAndCleanUpAsync(Library library, LibraryScan walk, List<SeriesFileRow> storedSeries, List<BookFileRow> storedBooks, bool deep,
        ScanProgress progress, CancellationToken cancellationToken, bool emptyTrash = true)
    {
        var libraryId = library.Id;
        if (library.ImportLocalArtwork)
        {
            try
            {
                await artwork.SyncAsync(library, walk, storedSeries, storedBooks, cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                // artwork is optional: the analysis of new books must not depend on it
                logger.LogError(exception, "Scan of {Library}: importing local artwork failed", library.Name);
                progress.Errors(1);
            }
        }

        // series whose books all went elsewhere (a one-shot moved into a series folder) are not trash: they go right away, with or
        // without "empty trash after scan", so the library shows no empty places
        thumbnailFiles.Delete(await scans.RemoveEmptySeriesAsync(libraryId, cancellationToken));

        var toAnalyze = deep
            ? (await scans.ListBookFilesAsync(libraryId, cancellationToken)).Where(book => !book.Deleted).Select(book => book.Id).ToList()
            : await scans.ListBooksToAnalyzeAsync(libraryId, cancellationToken: cancellationToken);
        var analyzed = await analysis.AnalyzeAsync(library, toAnalyze, cancellationToken, progress);
        progress.SetPhase(ScanPhases.Finishing);

        if (emptyTrash && library.EmptyTrashAfterScan)
        {
            thumbnailFiles.Delete(await scans.EmptyTrashAsync(libraryId, cancellationToken));
        }
        // the passes with work left (hashing and the conversions after the covers of every queued analysis, then the searches); also
        // when nothing was analyzed: deleted books can end a repeated page and leave the counts of the ISBN searches, which the check
        // shows again (the books searched before keep their result, moved ones included: it belongs to the book id)
        await unfinished.QueueAsync(library, cancellationToken);
        return analyzed;
    }

    /// <summary>Removes the series and books for good whose files are gone, with their covers</summary>
    public async Task EmptyTrashAsync(string libraryId, CancellationToken cancellationToken)
    {
        thumbnailFiles.Delete(await scans.EmptyTrashAsync(libraryId, cancellationToken));
        logger.LogInformation("Emptied the trash of library {LibraryId}", libraryId);
    }
}
