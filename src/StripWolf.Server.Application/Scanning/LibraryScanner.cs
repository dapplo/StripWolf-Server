using System.Collections.Concurrent;
using System.Diagnostics;
using DataScannedBook = StripWolf.Server.Application.Persistence.ScannedBook;
using DataScannedSeries = StripWolf.Server.Application.Persistence.ScannedSeries;

namespace StripWolf.Server.Application.Scanning;

/// <summary>
/// The library tasks of the background worker: scan (walk + diff), analyze, metadata refresh, empty trash, hashing.
/// Safety rules: a missing root marks the library unavailable and deletes nothing; nothing is soft-deleted below a folder the walker
/// could not read (<see cref="LibraryScan.Errors"/>).
/// </summary>
public sealed class LibraryScanner(
    IComicFiles comicFiles,
    ILibraryRepository libraries,
    IScanRepository scans,
    IBookRepository books,
    ICollectionRepository collections,
    BookProcessor processor,
    LocalArtwork artwork,
    IThumbnailRepository thumbnails,
    ThumbnailFiles thumbnailFiles,
    TaskQueue queue,
    StripWolfOptions options,
    ServerActivity activity,
    BackgroundThreads background,
    ScanProgressTracker progressTracker,
    BackgroundPause pause,
    IScanHistoryRepository history,
    ILooseBookRepository looseBooks,
    UnfinishedWork unfinished,
    FileRechecks rechecks,
    OriginalReplacement replacement,
    TimeProvider clock,
    ILogger<LibraryScanner> logger)
{
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromSeconds(30);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastScan = new(StringComparer.Ordinal);

    /// <summary>When a library was last scanned (in this process)</summary>
    public DateTimeOffset? LastScan(string libraryId) => _lastScan.TryGetValue(libraryId, out var time) ? time : null;

    public async Task ScanAsync(string libraryId, bool deep, CancellationToken cancellationToken)
    {
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken);
        if (library is null)
        {
            return;
        }
        _lastScan[libraryId] = clock.GetUtcNow();
        var progress = progressTracker.Start(libraryId, deep ? ScanKinds.DeepScan : ScanKinds.Scan, ScanSettings.For(library, options).Workers, barcodes: library.ImportBarcodeIsbn, ocr: library.ImportOcrIsbn);
        await TrackAsync(progress, library, () => ScanAsync(library, deep, progress, cancellationToken));
    }

    /// <summary>
    /// Runs a tracked task and ends its progress: done, failed, or cancelled by shutdown; then adds it to the library's scan history
    /// (docs/scan-speed.md) unless <paramref name="record"/> is false
    /// </summary>
    private async Task TrackAsync(ScanProgress progress, Library library, Func<Task> work, bool record = true)
    {
        var cpu = Environment.CpuUsage.TotalTime;
        try
        {
            await work();
            progress.End();
        }
        catch (OperationCanceledException)
        {
            progress.End(ScanPhases.Cancelled);
            throw;
        }
        catch
        {
            progress.End(ScanPhases.Failed);
            throw;
        }
        finally
        {
            if (record)
            {
                await RecordAsync(progress, library, (Environment.CpuUsage.TotalTime - cpu).TotalSeconds);
            }
        }
    }

    /// <summary>Adds a finished task to the scan history; a scan of watched changes only when it analyzed books (there are many small ones)</summary>
    private async Task RecordAsync(ScanProgress progress, Library library, double cpuSeconds)
    {
        var info = progress.Snapshot();
        if (info.Kind == ScanKinds.Changes && info.BooksDone == 0)
        {
            return;
        }
        var settings = ScanSettings.For(library, options);
        try
        {
            await history.AddAsync(new ScanHistoryEntry(0, library.Id, info.Kind, info.Phase switch
                {
                    ScanPhases.Cancelled => ScanOutcomes.Cancelled,
                    ScanPhases.Failed => ScanOutcomes.Failed,
                    _ => ScanOutcomes.Done,
                }, info.StartedAt, info.ElapsedSeconds, info.FilesFound, info.BooksDone, info.BytesDone, info.Errors, progress.AnalysisSeconds,
                cpuSeconds, settings.Workers, settings.DiskReads, settings.ReadKilobytes, library.HashFiles, progress.Slowed), CancellationToken.None);
        }
        catch (Exception exception)
        {
            // the history must never fail a scan
            logger.LogWarning(exception, "The scan of library {Library} could not be added to its history", library.Name);
        }
    }

    private async Task ScanAsync(Library library, bool deep, ScanProgress progress, CancellationToken cancellationToken)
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
            var walkerOptions = WalkerOptions(library, progress);
            walk = await background.Run(() => folders.Merge(comicFiles.Scan(library.Root, walkerOptions, cancellationToken),
                WalkWriteFolder(folders, walkerOptions, cancellationToken)), cancellationToken);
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

        progress.SetFilesFound(CountBooks(library, walk));
        progress.Errors(walk.Errors.Count);
        progress.SetPhase(ScanPhases.Comparing);

        var storedBooks = await scans.ListBookFilesAsync(libraryId, cancellationToken);
        var storedSeries = await scans.ListSeriesFilesAsync(libraryId, cancellationToken);
        var presentSeries = await CompareAsync(library, folders, walk, storedBooks, storedSeries, progress, cancellationToken);
        var deleted = await scans.SoftDeleteMissingSeriesAsync(libraryId, presentSeries, cancellationToken);
        progress.SeriesDeleted(deleted.Count);
        await PlaceCopiesAsync(library, walk, cancellationToken);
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
        await TrackAsync(progress, library, () => ScanChangesAsync(library, root, scopes, progress, cancellationToken));
    }

    private async Task ScanChangesAsync(Library library, string root, IReadOnlyList<ChangeScope> scopes, ScanProgress progress, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        var walkerOptions = WalkerOptions(library, progress);
        var folders = LibraryFolders.Of(library);
        await replacement.FinishMovesAsync(library, cancellationToken);
        var walk = await background.Run(() => WithWriteHalves(folders, WalkScopes(root, scopes, walkerOptions, cancellationToken), walkerOptions, cancellationToken),
            cancellationToken);
        foreach (var error in walk.Errors.Take(20))
        {
            logger.LogWarning("Scan of {Library}: {Message}", library.Name, error.Message);
        }
        progress.SetFilesFound(CountBooks(library, walk));
        progress.Errors(walk.Errors.Count);
        progress.SetPhase(ScanPhases.Comparing);

        var storedBooks = await scans.ListBookFilesAsync(library.Id, cancellationToken);
        var storedSeries = await scans.ListSeriesFilesAsync(library.Id, cancellationToken);
        var presentSeries = await CompareAsync(library, folders, walk, storedBooks, storedSeries, progress, cancellationToken);

        // the series inside the scanned folders that are gone (a one-shot's url is its book file, in the folder it lies in)
        var errorPaths = walk.Errors.Select(error => error.Path).ToList();
        var bookUrls = storedBooks.Select(book => book.Url).ToHashSet(StringComparer.Ordinal);
        // read again: a series that followed its books to a new folder during the comparison has a new path now
        var gone = (await scans.ListSeriesFilesAsync(library.Id, cancellationToken))
            .Where(series => !series.Deleted && !presentSeries.Contains(series.Url) && !IsUnderAny(series.Url, errorPaths)
                && scopes.Any(scope => scope.Contains(series.Url, bookUrls.Contains(series.Url))))
            .Select(series => series.Id)
            .ToList();
        if (gone.Count > 0)
        {
            await scans.SoftDeleteSeriesAsync(gone, cancellationToken);
            progress.SeriesDeleted(gone.Count);
        }
        await PlaceCopiesAsync(library, walk, cancellationToken);
        // the trash is not emptied here: the other half of a move (its new folder still busy) may come with a later batch and should
        // find the book in the trash; the next full scan empties it
        var analyzed = await AnalyzeAndCleanUpAsync(library, walk, storedSeries, storedBooks, deep: false, progress, cancellationToken, emptyTrash: false);
        logger.LogInformation("Scanned {Folders} changed folders of library {Library} in {Seconds:0.0} s: {Series} series folders, {Analyzed} books analyzed, {Deleted} series gone",
            scopes.Count, library.Name, watch.Elapsed.TotalSeconds, walk.Series.Count + walk.OneShots.Count, analyzed, gone.Count);
    }

    /// <summary>
    /// The books whose original was deleted while they have a smaller copy (docs/architecture.md, "Replacing the originals"): the copy
    /// takes its place. After the comparison, which follows an original that was only moved. Nothing happens for a folder that could not be read,
    /// or when the root is empty (a share that is not mounted).
    /// </summary>
    private async Task PlaceCopiesAsync(Library library, LibraryScan walk, CancellationToken cancellationToken)
    {
        var orphans = await replacement.ListOrphansAsync(library, cancellationToken);
        if (orphans.Count == 0 || !Directory.EnumerateFileSystemEntries(library.Root).Any())
        {
            return;
        }
        var errorPaths = walk.Errors.Select(error => error.Path).ToList();
        foreach (var copy in orphans.Where(copy => !IsUnderAny(copy.Url, errorPaths)))
        {
            await PlaceCopyAsync(library, copy, cancellationToken);
        }
    }

    /// <summary>
    /// Lets the stored CBZ of a book whose original is gone take its place (<see cref="OriginalReplacement.TakePlaceAsync"/>) and moves the
    /// book there; it still has to be analyzed. False when that did not work: the next scan tries again.
    /// </summary>
    public async Task<bool> PlaceCopyAsync(Library library, ReplacingCopy copy, CancellationToken cancellationToken) =>
        await replacement.TakePlaceAsync(library, copy, cancellationToken) is { } path && await ScanFileAsync(library, path, cancellationToken) is not null;

    /// <summary>Analyzes these books of a library (a caller that shows its own progress), without the searches that follow an analysis</summary>
    public Task AnalyzeAsync(Library library, IReadOnlyList<string> bookIds, CancellationToken cancellationToken) =>
        AnalyzeBooksAsync(library, bookIds, cancellationToken);

    /// <summary>Queues what follows the analysis of books: page hashes, barcodes, texts and lookups, where the library has them on</summary>
    public Task QueueAfterAnalysisAsync(Library library, CancellationToken cancellationToken) => QueueAnalysisWorkAsync(library, 1, cancellationToken);

    /// <summary>The walks of the scopes as one walk (they do not overlap, see <see cref="ChangeScopes"/>); a folder that is gone adds nothing</summary>
    private LibraryScan WalkScopes(string root, IReadOnlyList<ChangeScope> scopes, LibraryWalkerOptions walkerOptions, CancellationToken cancellationToken)
    {
        var series = new List<WalkedSeries>();
        var oneShots = new List<WalkedBook>();
        IReadOnlyList<ScannedArtwork> rootArtwork = [];
        var errors = new List<ScanError>();
        foreach (var scope in scopes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LibraryScan part;
            try
            {
                part = comicFiles.ScanFolder(root, scope.Folder, scope.Recursive, walkerOptions, cancellationToken);
            }
            catch (DirectoryNotFoundException)
            {
                continue;
            }
            series.AddRange(part.Series);
            oneShots.AddRange(part.OneShots);
            if (part.OneShots.Count > 0 || scope.Folder == root)
            {
                rootArtwork = part.RootArtwork;
            }
            errors.AddRange(part.Errors);
        }
        return new LibraryScan { Root = root, Series = series, OneShots = oneShots, RootArtwork = rootArtwork, Errors = errors };
    }

    /// <summary>
    /// The walk of the library's write folder (artwork is not collected there), null without one; a missing write folder is an
    /// unreadable folder, so its books are kept as they are
    /// </summary>
    private LibraryScan? WalkWriteFolder(LibraryFolders folders, LibraryWalkerOptions walkerOptions, CancellationToken cancellationToken)
    {
        if (folders.Write is null)
        {
            return null;
        }
        if (folders.WriteAvailable)
        {
            try
            {
                return comicFiles.Scan(folders.Write, WriteOptions(walkerOptions), cancellationToken);
            }
            catch (DirectoryNotFoundException)
            {
                // gone since it was checked
            }
        }
        return new LibraryScan { Root = folders.Write, Series = [], OneShots = [], Errors = [new ScanError(folders.Write, "The write folder is missing")] };
    }

    private static LibraryWalkerOptions WriteOptions(LibraryWalkerOptions options) => new()
    {
        ExcludedDirectoryNames = options.ExcludedDirectoryNames,
        MaxDepth = options.MaxDepth,
        CollectArtwork = false,
        BooksFound = options.BooksFound,
    };

    /// <summary>
    /// A walk of changed folders of the root completed with the books of their halves in the write folder (the file watcher watches
    /// the root only): a series is always compared with all its books, or the ones in the write folder would look deleted
    /// </summary>
    private LibraryScan WithWriteHalves(LibraryFolders folders, LibraryScan walk, LibraryWalkerOptions walkerOptions, CancellationToken cancellationToken)
    {
        if (folders.Write is null)
        {
            return walk;
        }
        var options = WriteOptions(walkerOptions);
        var series = new List<WalkedSeries>(walk.Series.Count);
        var errors = new List<ScanError>(walk.Errors);
        foreach (var part in walk.Series)
        {
            var twin = folders.Twin(part.Path);
            if (twin is null || !folders.WriteAvailable)
            {
                if (twin is not null)
                {
                    errors.Add(new ScanError(twin, "The write folder is missing"));
                }
                series.Add(part);
                continue;
            }
            try
            {
                var other = comicFiles.ScanFolder(folders.Write, twin, recursive: false, options, cancellationToken);
                series.Add(part with { Books = [.. part.Books, .. other.Series.Where(found => found.Path == twin).SelectMany(found => found.Books)] });
                errors.AddRange(other.Errors);
            }
            catch (DirectoryNotFoundException)
            {
                series.Add(part);
            }
        }
        return new LibraryScan { Root = walk.Root, Series = series, OneShots = walk.OneShots, RootArtwork = walk.RootArtwork, Errors = errors };
    }

    private static LibraryWalkerOptions WalkerOptions(Library library, ScanProgress progress)
    {
        var excluded = new HashSet<string>(LibraryWalkerOptions.Default.ExcludedDirectoryNames, StringComparer.OrdinalIgnoreCase);
        excluded.UnionWith(library.ScanDirectoryExclusions.Where(name => !string.IsNullOrWhiteSpace(name)));
        return new LibraryWalkerOptions { ExcludedDirectoryNames = excluded, CollectArtwork = library.ImportLocalArtwork, BooksFound = progress.FilesFound };
    }

    private static int CountBooks(Library library, LibraryScan walk) =>
        walk.Series.Sum(series => series.Books.Count(book => Accepts(library, book.FileName))) + walk.OneShots.Count(book => Accepts(library, book.FileName));

    /// <summary>
    /// Compares the walked series and one-shots with the database (<see cref="IScanRepository.ScanSeriesAsync"/>, moves and renames
    /// included) and returns the urls of the series that are present: the walked ones, those below unreadable folders, and in a
    /// writable library those with a book stored by an upload during the walk.
    /// <para>
    /// Books an admin put in another series than the one of their folder (docs/loose-books.md) are compared with that series
    /// (<see cref="BookPlaces"/>); the file stays where it is. A folder whose books are all in other series is not present.
    /// </para>
    /// </summary>
    private async Task<HashSet<string>> CompareAsync(Library library, LibraryFolders folders, LibraryScan walk, List<BookFileRow> storedBooks,
        List<SeriesFileRow> storedSeries, ScanProgress progress, CancellationToken cancellationToken)
    {
        var libraryId = library.Id;
        var errorPaths = walk.Errors.Select(error => error.Path).ToList();
        var presentSeries = new HashSet<string>(StringComparer.Ordinal);
        var rules = NamingRules.For(library.NamingLanguages);
        // the server stores files in this library (uploads, conversions): one may land while the walk runs
        var takesFiles = library.Writable || folders.Write is not null;
        var places = new BookPlaces(library, folders, await FollowRenamesAsync(library, folders, walk, storedBooks, errorPaths, cancellationToken), errorPaths);
        var live = new Dictionary<string, BookFileRow>(StringComparer.Ordinal);
        foreach (var stored in storedBooks.Where(book => !book.Deleted))
        {
            live[stored.Url] = stored;
        }
        // series with books from elsewhere, compared after the walked ones when the walk has no folder of theirs; also when such a
        // book is gone, which a walk of changed folders sees in the folder it lay in, not in its series
        var joinedSeries = places.Joins.Keys.Where(url => live.ContainsKey(url) && !IsUnderAny(url, errorPaths) && !File.Exists(url))
            .Select(places.JoinedTo).OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var series in walk.Series)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bookFiles = series.Books.Where(book => Accepts(library, book.FileName)).ToList();
            if (bookFiles.Count == 0)
            {
                continue;
            }
            if (!string.IsNullOrEmpty(library.OneshotsDirectory) && string.Equals(series.Name, library.OneshotsDirectory, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var book in bookFiles)
                {
                    if (places.JoinedTo(book.Path) is { } target)
                    {
                        joinedSeries.Add(target);
                        continue;
                    }
                    presentSeries.Add(book.Path);
                    await CompareOneAsync(library, book.Path, progress, 1, () => ScanOneshotAsync(library, book, cancellationToken), cancellationToken);
                }
                continue;
            }

            joinedSeries.UnionWith(bookFiles.Where(book => places.IsElsewhere(book.Path, series.Path)).Select(book => places.JoinedTo(book.Path)!));
            var scanned = bookFiles.Where(book => !places.IsElsewhere(book.Path, series.Path)).Select(book => ToData(book, false, rules)).ToList();
            if (takesFiles)
            {
                // An upload may have been stored after the walk listed this folder: keep books whose file exists now
                foreach (var stored in storedBooks)
                {
                    if (!stored.Deleted && SeriesUrlOf(folders, stored.Url) == series.Path && !places.IsElsewhere(stored.Url, series.Path) && scanned.All(book => book.Url != stored.Url) && File.Exists(stored.Url))
                    {
                        scanned.Add(Book(stored.Url, stored.FileSize, stored.FileLastModified, false, rules));
                    }
                }
            }
            // Books below an unreadable sub-folder are kept as they are
            foreach (var stored in storedBooks)
            {
                if (!stored.Deleted && IsUnderAny(stored.Url, errorPaths)
                    && (PathSafety.IsUnder(stored.Url, series.Path) || SeriesUrlOf(folders, stored.Url) == series.Path)
                    && !places.IsElsewhere(stored.Url, series.Path) && scanned.All(book => book.Url != stored.Url))
                {
                    scanned.Add(Book(stored.Url, stored.FileSize, stored.FileLastModified, false, rules));
                }
            }
            AddJoinedBooks(library, series.Path, places, scanned, rules, url => IsUnderAny(url, errorPaths) ? live.GetValueOrDefault(url) : null);
            if (scanned.Count == 0)
            {
                continue;
            }
            presentSeries.Add(series.Path);
            await CompareOneAsync(library, series.Path, progress, bookFiles.Count,
                () => scans.ScanSeriesAsync(libraryId, Series(series.Path, series.Name, SeriesTime(library, folders, series.Path, scanned), scanned, rules), scanned,
                    cancellationToken, FileGone, Directory.Exists),
                cancellationToken);
        }
        foreach (var oneshot in walk.OneShots.Where(book => Accepts(library, book.FileName)))
        {
            if (places.JoinedTo(oneshot.Path) is { } target)
            {
                joinedSeries.Add(target);
                continue;
            }
            presentSeries.Add(oneshot.Path);
            await CompareOneAsync(library, oneshot.Path, progress, 1, () => ScanOneshotAsync(library, oneshot, cancellationToken), cancellationToken);
        }

        foreach (var url in joinedSeries.Except(presentSeries).ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (places.IsUnreadable(url))
            {
                // its own books are unknown now: compared by a scan that can read its folder
                presentSeries.Add(url);
                continue;
            }
            await CompareJoinedAsync(url);
        }
        // an admin may have moved books while the scan ran: compared again with the joins as they are now
        var now = await looseBooks.JoinsAsync(libraryId, cancellationToken);
        var changed = places.Joins.Keys.Union(now.Keys, StringComparer.Ordinal).Where(url => places.Joins.GetValueOrDefault(url) != now.GetValueOrDefault(url)).ToList();
        if (changed.Count > 0)
        {
            var before = changed.Select(places.SeriesOf).OfType<string>().ToList();
            try
            {
                presentSeries.UnionWith(await PlaceBooksAsync(library, folders, changed, before, cancellationToken));
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogError(exception, "Scan of {Library}: comparing the books moved meanwhile failed; the next scan does it again", library.Name);
                progress.Errors(1);
                presentSeries.UnionWith(changed);
                presentSeries.UnionWith(before);
                presentSeries.UnionWith(now.Values);
            }
        }

        foreach (var stored in storedSeries)
        {
            if (!stored.Deleted && IsUnderAny(stored.Url, errorPaths))
            {
                presentSeries.Add(stored.Url);
            }
        }
        if (takesFiles)
        {
            // Series created by an upload after the walk (or only in the write folder, outside the folders a change scan walked):
            // kept while one of their books exists, or lies in an unreadable folder (a missing write folder)
            var liveBySeries = storedBooks.Where(book => !book.Deleted).GroupBy(book => book.SeriesId, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
            foreach (var stored in storedSeries)
            {
                if (!stored.Deleted && !presentSeries.Contains(stored.Url) && liveBySeries.TryGetValue(stored.Id, out var seriesBooks)
                    && seriesBooks.Any(book => !places.IsElsewhere(book.Url, stored.Url) && (IsUnderAny(book.Url, errorPaths) || File.Exists(book.Url))))
                {
                    presentSeries.Add(stored.Url);
                }
            }
        }
        return presentSeries;

        async Task CompareJoinedAsync(string url)
        {
            try
            {
                if (await ScanSeriesFolderAsync(library, folders, url, cancellationToken))
                {
                    presentSeries.Add(url);
                }
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogError(exception, "Scan of {Library}: comparing {Path} failed; it is kept as it was", library.Name, url);
                progress.Errors(1);
                presentSeries.Add(url);
            }
        }
    }

    /// <summary>The joins of a library, those whose file or series folder was renamed on the disk with their new paths (<see cref="JoinRenames"/>)</summary>
    private async Task<Dictionary<string, string>> FollowRenamesAsync(Library library, LibraryFolders folders, LibraryScan walk, List<BookFileRow> storedBooks,
        IReadOnlyList<string> errorPaths, CancellationToken cancellationToken)
    {
        var joins = await looseBooks.JoinsAsync(library.Id, cancellationToken);
        if (joins.Count == 0)
        {
            return joins;
        }
        var places = new BookPlaces(library, folders, joins, errorPaths);
        var walked = walk.Series.SelectMany(series => series.Books).Concat(walk.OneShots).Where(book => Accepts(library, book.FileName))
            .Select(book => (book, places.FolderSeries(book.Path)));
        var renames = JoinRenames.Find(joins, storedBooks, walked, places.FolderSeries, url => !IsUnderAny(url, errorPaths) && !File.Exists(url),
            url => !places.IsUnreadable(url) && !folders.HasSeriesFolder(url));
        foreach (var rename in renames)
        {
            await looseBooks.RenameJoinAsync(library.Id, rename.BookUrl, rename.NewBookUrl, rename.NewSeriesUrl, cancellationToken);
            joins.Remove(rename.BookUrl);
            joins[rename.NewBookUrl] = rename.NewSeriesUrl;
            logger.LogInformation("Library {Library}: {Path} stays in series {Series} after a rename", library.Name, rename.NewBookUrl, rename.NewSeriesUrl);
        }
        return joins;
    }

    /// <summary>
    /// Compares one series folder or one-shot. A failure is logged and counted as a scan error, and the folder is kept as it is (it
    /// stays in the present series): one folder must not stop the scan, or the books of every folder (and the analysis after the
    /// comparison) would wait for it at every scan.
    /// </summary>
    private async Task CompareOneAsync(Library library, string path, ScanProgress progress, int files, Func<Task<SeriesScanResult>> compare, CancellationToken cancellationToken)
    {
        try
        {
            Compared(progress, files, await compare());
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(exception, "Scan of {Library}: comparing {Path} failed; it is kept as it was", library.Name, path);
            progress.Errors(1);
        }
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
                await SyncArtworkAsync(library, walk, storedSeries, storedBooks, cancellationToken);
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
        var analyzed = await AnalyzeBooksAsync(library, toAnalyze, cancellationToken, progress);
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

    /// <summary>
    /// Local artwork of the walked series and books (<see cref="LocalArtwork"/>): one query for the stored SIDECAR rows, the ids
    /// from the lists read before the walk (listed again only when the walk found new series or books), then a diff by path, size
    /// and time. Series and books below unreadable folders are not in the walk, so their artwork is left as it is.
    /// </summary>
    private async Task SyncArtworkAsync(Library library, LibraryScan walk, IReadOnlyList<SeriesFileRow> storedSeries, IReadOnlyList<BookFileRow> storedBooks,
        CancellationToken cancellationToken)
    {
        var seriesIds = IdsByUrl(storedSeries.Select(row => (row.Url, row.Id, row.Deleted)));
        var bookIds = IdsByUrl(storedBooks.Select(row => (row.Url, row.Id, row.Deleted)));
        var owners = ArtworkOwners(library, walk, seriesIds, bookIds, out var missing);
        if (missing)
        {
            seriesIds = IdsByUrl((await scans.ListSeriesFilesAsync(library.Id, cancellationToken)).Select(row => (row.Url, row.Id, row.Deleted)));
            bookIds = IdsByUrl((await scans.ListBookFilesAsync(library.Id, cancellationToken)).Select(row => (row.Url, row.Id, row.Deleted)));
            owners = ArtworkOwners(library, walk, seriesIds, bookIds, out _);
        }
        var changes = await artwork.SyncAsync(walk.Root, owners, await thumbnails.ListSidecarsAsync(library.Id, cancellationToken), force: false, cancellationToken);
        if (changes > 0)
        {
            logger.LogInformation("Library {Library}: {Count} local artwork thumbnails added, changed or removed", library.Name, changes);
        }
    }

    private static Dictionary<string, string> IdsByUrl(IEnumerable<(string Url, string Id, bool Deleted)> rows)
    {
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (url, id, deleted) in rows)
        {
            if (!deleted || !ids.ContainsKey(url))
            {
                ids[url] = id;
            }
        }
        return ids;
    }

    /// <summary>The series folders and books of a walk with their artwork files; one-shots (root, oneshots folder) have no series artwork</summary>
    private static List<LocalArtwork.Owner> ArtworkOwners(Library library, LibraryScan walk, Dictionary<string, string> seriesIds, Dictionary<string, string> bookIds, out bool missing)
    {
        var owners = new List<LocalArtwork.Owner>();
        var notFound = false;
        void AddBooks(IReadOnlyList<WalkedBook> books, IReadOnlyList<ScannedArtwork> candidates)
        {
            var index = LocalArtworkFiles.IndexForBooks(candidates);
            var names = candidates.Count == 0 ? null : LocalArtworkFiles.BookNames(books.Select(book => book.FileName));
            foreach (var book in books)
            {
                if (bookIds.TryGetValue(book.Path, out var id))
                {
                    owners.Add(new LocalArtwork.Owner(ThumbnailOwner.Book, id, candidates.Count == 0 ? [] : LocalArtworkFiles.ForBook(book.FileName, index, names)));
                }
                else
                {
                    notFound = true;
                }
            }
        }
        foreach (var series in walk.Series)
        {
            var books = series.Books.Where(book => Accepts(library, book.FileName)).ToList();
            if (books.Count == 0)
            {
                continue;
            }
            var candidates = series.Artwork ?? [];
            var oneshots = !string.IsNullOrEmpty(library.OneshotsDirectory) && string.Equals(series.Name, library.OneshotsDirectory, StringComparison.OrdinalIgnoreCase);
            if (!oneshots)
            {
                if (seriesIds.TryGetValue(series.Path, out var id))
                {
                    owners.Add(new LocalArtwork.Owner(ThumbnailOwner.Series, id, LocalArtworkFiles.ForSeries(candidates)));
                }
                else
                {
                    notFound = true;
                }
            }
            AddBooks(books, candidates);
        }
        AddBooks(walk.OneShots.Where(book => Accepts(library, book.FileName)).ToList(), walk.RootArtwork);
        missing = notFound;
        return owners;
    }

    /// <summary>
    /// Registers one file of a library without walking it (an upload): lists the book files of its folder and synchronizes that one
    /// series (or the one-shot). Returns the book's id and series id, null when the file is not a book the library scans.
    /// </summary>
    public async Task<(string BookId, string SeriesId)?> ScanFileAsync(Library library, string path, CancellationToken cancellationToken)
    {
        var folders = LibraryFolders.Of(library);
        var name = Path.GetFileName(path);
        if (!Accepts(library, name) || !File.Exists(path))
        {
            return null;
        }
        var places = new BookPlaces(library, folders, await looseBooks.JoinsAsync(library.Id, cancellationToken));
        if (places.SeriesOf(path) is { } seriesUrl)
        {
            await ScanSeriesFolderAsync(library, folders, seriesUrl, cancellationToken);
        }
        else
        {
            var info = new FileInfo(path);
            await ScanOneshotAsync(library, new WalkedBook(path, name, info.Length, info.LastWriteTimeUtc), cancellationToken);
        }
        return await scans.FindBookByUrlAsync(library.Id, path, cancellationToken) is { } row ? (row.Id, row.SeriesId) : null;
    }

    /// <summary>
    /// Compares the series of these book files with the database, without walking the library, after their joins changed
    /// (docs/loose-books.md): each book moves to the series it belongs to now with its id, read progress and metadata.
    /// <paramref name="seriesBefore"/> are the urls of the series they were in; one that has no book left is soft-deleted.
    /// </summary>
    public Task PlaceBooksAsync(Library library, IReadOnlyCollection<string> bookUrls, IReadOnlyCollection<string> seriesBefore, CancellationToken cancellationToken) =>
        PlaceBooksAsync(library, LibraryFolders.Of(library), bookUrls, seriesBefore, cancellationToken);

    /// <summary>See the public overload; returns the urls of the series the books are in now</summary>
    private async Task<HashSet<string>> PlaceBooksAsync(Library library, LibraryFolders folders, IReadOnlyCollection<string> bookUrls,
        IReadOnlyCollection<string> seriesBefore, CancellationToken cancellationToken)
    {
        var places = new BookPlaces(library, folders, await looseBooks.JoinsAsync(library.Id, cancellationToken));
        var present = new HashSet<string>(StringComparer.Ordinal);
        // the series they go to first: a book that left its old series is not missing there
        foreach (var url in bookUrls.Select(places.SeriesOf).OfType<string>().Distinct(StringComparer.Ordinal))
        {
            if (folders.HasSeriesFolder(url) && await ScanSeriesFolderAsync(library, folders, url, cancellationToken))
            {
                present.Add(url);
            }
        }
        foreach (var url in bookUrls.Where(url => places.SeriesOf(url) is null))
        {
            var file = new FileInfo(url);
            if (file.Exists && Accepts(library, file.Name))
            {
                await ScanOneshotAsync(library, new WalkedBook(url, file.Name, file.Length, file.LastWriteTimeUtc), cancellationToken);
                present.Add(url);
            }
        }
        foreach (var url in seriesBefore.Concat(bookUrls).Except(present, StringComparer.Ordinal))
        {
            if (folders.HasSeriesFolder(url))
            {
                await ScanSeriesFolderAsync(library, folders, url, cancellationToken);
            }
            else if (places.JoinedTo(url) is not null)
            {
                // the one-shot series of a file that is in a series now
                await DeleteSeriesAsync(library, url, cancellationToken);
            }
        }
        return present;
    }

    private async Task DeleteSeriesAsync(Library library, string seriesUrl, CancellationToken cancellationToken)
    {
        if (await scans.FindSeriesByUrlAsync(library.Id, seriesUrl, cancellationToken) is { Deleted: false } series)
        {
            await scans.SoftDeleteSeriesAsync([series.Id], cancellationToken);
        }
    }

    /// <summary>
    /// Compares one series with the database, without walking the library: the files of its folder (both halves: under the root and in
    /// the write folder) that are not in another series, and the books put in it from elsewhere. A series without any book is
    /// soft-deleted; returns whether it has one.
    /// </summary>
    private async Task<bool> ScanSeriesFolderAsync(Library library, LibraryFolders folders, string seriesUrl, CancellationToken cancellationToken)
    {
        var rules = NamingRules.For(library.NamingLanguages);
        var places = new BookPlaces(library, folders, await looseBooks.JoinsAsync(library.Id, cancellationToken));
        var books = new List<DataScannedBook>();
        // both halves of the series: its folder under the root and the one in the write folder
        foreach (var half in new[] { seriesUrl, folders.Twin(seriesUrl) })
        {
            if (half is null || !Directory.Exists(half))
            {
                continue;
            }
            foreach (var file in new DirectoryInfo(half).EnumerateFiles())
            {
                if (!file.Name.StartsWith('.') && Accepts(library, file.Name) && file.LinkTarget is null && !places.IsElsewhere(file.FullName, seriesUrl))
                {
                    books.Add(Book(file.FullName, file.Length, file.LastWriteTimeUtc, false, rules));
                }
            }
        }
        AddJoinedBooks(library, seriesUrl, places, books, rules, _ => null);
        if (folders.Write is not null && !folders.WriteAvailable)
        {
            // the write folder is not there right now (an unmounted share): its books are kept as they are
            books.AddRange((await scans.ListBookFilesAsync(library.Id, cancellationToken))
                .Where(stored => !stored.Deleted && folders.InWrite(stored.Url) && places.SeriesOf(stored.Url) == seriesUrl)
                .Select(stored => Book(stored.Url, stored.FileSize, stored.FileLastModified, false, rules)));
        }
        if (books.Count == 0)
        {
            await DeleteSeriesAsync(library, seriesUrl, cancellationToken);
            return false;
        }
        await scans.ScanSeriesAsync(library.Id, Series(seriesUrl, Path.GetFileName(seriesUrl), SeriesTime(library, folders, seriesUrl, books), books, rules), books,
            cancellationToken, FileGone, Directory.Exists);
        return true;
    }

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
                .Where(book => !book.Deleted && Matches(book, seriesId, bookId))
                .Select(book => book.Id)
                .ToList();
        logger.LogInformation("Analyzing {Count} books of library {Library}", ids.Count, library.Name);
        var done = 0;
        if (seriesId is null && bookId is null)
        {
            // a whole library: tracked like a scan (single series and books are quick)
            var progress = progressTracker.Start(libraryId, ScanKinds.Analyze, ScanSettings.For(library, options).Workers, ScanPhases.Analyzing, library.ImportBarcodeIsbn, library.ImportOcrIsbn);
            await TrackAsync(progress, library, async () => done = await AnalyzeBooksAsync(library, ids, cancellationToken, progress));
        }
        else
        {
            done = await AnalyzeBooksAsync(library, ids, cancellationToken);
        }
        await QueueAnalysisWorkAsync(library, done, cancellationToken);
    }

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
            done = await AnalyzeBooksAsync(library, Files(), total - before, cancellationToken, begin: id => rechecks.Begin(libraryId, id), end: id =>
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
        await TrackAsync(progress, library, async () => done = await AnalyzeBooksAsync(library, ids, cancellationToken, progress), record: false);
        await QueueAnalysisWorkAsync(library, done, cancellationToken);
    }

    /// <summary>Whether <see cref="AnalyzePendingAsync"/> would find books to analyze (<see cref="UnfinishedWork"/>)</summary>
    public async Task<bool> HasBooksToAnalyzeAsync(Library library, CancellationToken cancellationToken) =>
        !library.Unavailable && (await scans.ListBooksToAnalyzeAsync(library.Id, limit: 1, cancellationToken)).Count > 0;

    /// <summary>Whether <see cref="HashAsync"/> would find files without a hash (<see cref="UnfinishedWork"/>)</summary>
    public async Task<bool> HasFilesToHashAsync(Library library, CancellationToken cancellationToken) =>
        library is { Unavailable: false, HashFiles: true }
        && (await scans.ListBookFilesAsync(library.Id, cancellationToken)).Any(book => !book.Deleted && book.FileHash.Length == 0);

    /// <summary>Re-reads ComicInfo.xml of every book (of the library, one series or one book) and refreshes the series (Komga's metadata refresh)</summary>
    public async Task RefreshMetadataAsync(string libraryId, CancellationToken cancellationToken, string? seriesId = null, string? bookId = null)
    {
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken);
        if (library is null || library.Unavailable)
        {
            return;
        }
        var stored = (await scans.ListBookFilesAsync(libraryId, cancellationToken)).Where(book => !book.Deleted && Matches(book, seriesId, bookId)).ToList();
        logger.LogInformation("Refreshing metadata of {Count} books of library {Library}", stored.Count, library.Name);
        var patches = new Dictionary<string, SeriesPatch?>(StringComparer.Ordinal);
        foreach (var book in stored)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (LibraryRoots.ResolveBookPath(book.Url, library) is not { } path)
            {
                continue;
            }
            var comicInfo = await background.Run(() => processor.ReadComicInfo(path), cancellationToken);
            patches[book.Id] = comicInfo is null ? null : ComicInfoMapping.ToSeriesPatch(comicInfo, library.ImportComicInfoSeriesAppendVolume);
            if (comicInfo is not null)
            {
                await processor.ApplyBookMetadataAsync(book.Id, comicInfo, library, cancellationToken);
                if (book.MediaStatus == "READY")
                {
                    await processor.RefreshPagesAsync(book.Id, path, comicInfo, library, cancellationToken);
                }
            }
        }
        await RefreshSeriesAsync(library, stored.Select(book => book.SeriesId).ToHashSet(StringComparer.Ordinal), patches, cancellationToken);
        if (library.ImportLocalArtwork)
        {
            await RefreshArtworkAsync(library, stored, bookId is null, cancellationToken);
        }
    }

    /// <summary>
    /// Komga's metadata refresh also refreshes local artwork: every artwork file of the books (and, unless one book was asked for,
    /// of their series folders) is imported again, whatever its size and time.
    /// </summary>
    private async Task RefreshArtworkAsync(Library library, IReadOnlyList<BookFileRow> stored, bool withSeries, CancellationToken cancellationToken)
    {
        var folderBooks = (await scans.ListBookFilesAsync(library.Id, cancellationToken)).Where(book => !book.Deleted)
            .GroupBy(book => Path.GetDirectoryName(book.Url) ?? "", StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => LocalArtworkFiles.BookNames(group.Select(book => Path.GetFileName(book.Url))), StringComparer.Ordinal);
        var seriesUrls = (await scans.ListSeriesFilesAsync(library.Id, cancellationToken)).Where(row => !row.Deleted).ToDictionary(row => row.Id, row => row.Url, StringComparer.Ordinal);
        var owners = new List<LocalArtwork.Owner>();
        foreach (var folder in stored.GroupBy(book => Path.GetDirectoryName(book.Url) ?? "", StringComparer.Ordinal))
        {
            if (folder.Key.Length == 0 || comicFiles.ListArtwork(folder.Key, library.Root) is not { } candidates)
            {
                continue;
            }
            var index = LocalArtworkFiles.IndexForBooks(candidates);
            foreach (var book in folder)
            {
                owners.Add(new LocalArtwork.Owner(ThumbnailOwner.Book, book.Id, LocalArtworkFiles.ForBook(Path.GetFileName(book.Url), index, folderBooks.GetValueOrDefault(folder.Key))));
            }
            if (withSeries)
            {
                // a series folder (a one-shot's series url is its book file, which is not a folder)
                foreach (var seriesId in folder.Select(book => book.SeriesId).Distinct(StringComparer.Ordinal))
                {
                    if (seriesUrls.TryGetValue(seriesId, out var url) && url == folder.Key)
                    {
                        owners.Add(new LocalArtwork.Owner(ThumbnailOwner.Series, seriesId, LocalArtworkFiles.ForSeries(candidates)));
                    }
                }
            }
        }
        await artwork.SyncAsync(PathSafety.GetCanonicalPath(library.Root), owners, await thumbnails.ListSidecarsAsync(library.Id, cancellationToken), force: true, cancellationToken);
    }

    public async Task EmptyTrashAsync(string libraryId, CancellationToken cancellationToken)
    {
        thumbnailFiles.Delete(await scans.EmptyTrashAsync(libraryId, cancellationToken));
        logger.LogInformation("Emptied the trash of library {LibraryId}", libraryId);
    }

    /// <summary>The longest pause between two files that the hashing makes while someone reads</summary>
    private static readonly TimeSpan MaxHashGap = TimeSpan.FromSeconds(5);

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    /// <summary>
    /// Hashes the files that have no hash yet (low priority, after everything else), one at a time; while someone reads, it pauses
    /// after each file as long as the file took (at most <see cref="MaxHashGap"/>)
    /// </summary>
    public async Task HashAsync(string libraryId, CancellationToken cancellationToken)
    {
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken);
        if (library is null || library.Unavailable || !library.HashFiles)
        {
            return;
        }
        var pending = (await scans.ListBookFilesAsync(libraryId, cancellationToken)).Where(book => !book.Deleted && book.FileHash.Length == 0).ToList();
        if (pending.Count == 0)
        {
            return;
        }
        logger.LogInformation("Hashing {Count} files of library {Library}", pending.Count, library.Name);
        var progress = Stopwatch.StartNew();
        var done = 0;
        foreach (var row in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await pause.WaitAsync(cancellationToken);
            if (await books.GetFileInfoAsync(row.Id, LibraryAccess.System, cancellationToken) is { } info)
            {
                var took = Stopwatch.StartNew();
                await processor.HashAsync(info, library, cancellationToken);
                // while someone reads, the disk is theirs at least half the time: a whole-file read competes with their page reads
                // on the same disks (the low I/O priority helps only where the kernel's I/O scheduler honours it)
                if (activity.IsInteractive)
                {
                    await Task.Delay(Min(took.Elapsed, MaxHashGap), clock, cancellationToken);
                }
            }
            if (++done < pending.Count && progress.Elapsed > ProgressInterval)
            {
                logger.LogInformation("Library {Library}: hashed {Done} of {Total} files", library.Name, done, pending.Count);
                progress.Restart();
            }
        }
        logger.LogInformation("Hashed {Count} files of library {Library}", pending.Count, library.Name);
        // files with a hash now may have results in an uploaded identification file
        await unfinished.QueueAsync(library, cancellationToken, task => task is ApplyIdentificationFileTask);
    }

    /// <summary>
    /// Analyzes books, the library's <see cref="ScanSettings.Workers"/> at a time (file reading overlaps with image work and
    /// database writes; covers still share the image worker slots, writes the single writer), hashing each file right before its
    /// analysis when the library hashes files (else reading it through the same way), so the file is read from disk once, in large
    /// sequential reads. While someone uses the server
    /// (<see cref="ServerActivity.IsInteractive"/>) only one book is analyzed at a time (<see cref="BackgroundThrottle"/>).
    /// </summary>
    private Task<int> AnalyzeBooksAsync(Library library, IReadOnlyList<string> bookIds, CancellationToken cancellationToken, ScanProgress? tracked = null) =>
        AnalyzeBooksAsync(library, bookIds, bookIds.Count, cancellationToken, tracked);

    /// <param name="bookIds">read one by one as workers get free, so it may be a list that changes meanwhile</param>
    /// <param name="total">how many books that are, for the progress</param>
    /// <param name="begin">called when a worker starts with a book (after it waited for a pause or a reader); false skips the book</param>
    /// <param name="end">called when a book that began is done, analyzed or gone</param>
    private async Task<int> AnalyzeBooksAsync(Library library, IEnumerable<string> bookIds, int total, CancellationToken cancellationToken,
        ScanProgress? tracked = null, Func<string, bool>? begin = null, Action<string>? end = null)
    {
        var patches = new ConcurrentDictionary<string, SeriesPatch?>(StringComparer.Ordinal);
        var series = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        var progress = Stopwatch.StartNew();
        var done = 0;
        var settings = ScanSettings.For(library, options);
        var throttle = new BackgroundThrottle(activity, clock, settings.Workers, pause);
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = throttle.Workers, CancellationToken = cancellationToken };
        using var diskReads = BookProcessor.CreateDiskReadLimit(settings);
        tracked?.StartAnalysis(total, throttle);
        try
        {
            await Parallel.ForEachAsync(bookIds, parallel, async (bookId, token) =>
            {
                using var turn = await throttle.EnterAsync(token);
                if (begin?.Invoke(bookId) == false)
                {
                    return;
                }
                if (await books.GetFileInfoAsync(bookId, LibraryAccess.System, token) is not { Deleted: false } info || info.LibraryId != library.Id)
                {
                    tracked?.BookDone(0, error: false);
                    end?.Invoke(bookId);
                    return;
                }
                series.TryAdd(info.SeriesId, 0);
                BookProcessResult result;
                try
                {
                    result = await processor.ProcessAsync(info, library, token, hash: library.HashFiles, readThrough: true, diskReads: diskReads, readSize: settings.ReadBytes);
                }
                catch (Exception exception) when (!token.IsCancellationRequested)
                {
                    // one book's failure must neither end the scan (the books after it would stay UNKNOWN, and the next scan would
                    // stop at the same book again) nor leave the book UNKNOWN
                    result = await processor.RecordFailureAsync(info, exception, token);
                }
                patches[bookId] = result.SeriesPatch;
                tracked?.BookDone(info.FileSize, result.Problem, result.Ignored);
                end?.Invoke(bookId);
                var count = Interlocked.Increment(ref done);
                lock (progress)
                {
                    if (progress.Elapsed > ProgressInterval)
                    {
                        logger.LogInformation("Library {Library}: analyzed {Done} of {Total} books", library.Name, count, total);
                        progress.Restart();
                    }
                }
            });
        }
        finally
        {
            tracked?.SetPhase(ScanPhases.Finishing);
            // once per series instead of once per book (also when the scan was cancelled, so no series keeps stale aggregates)
            foreach (var seriesId in series.Keys)
            {
                await scans.RefreshSeriesAggregatesAsync(seriesId, CancellationToken.None);
            }
        }
        if (!series.IsEmpty)
        {
            await RefreshSeriesAsync(library, series.Keys.ToHashSet(StringComparer.Ordinal), patches, cancellationToken);
        }
        return done;
    }

    /// <summary>
    /// Series metadata from the ComicInfo of all their books (Komga reads every book of the series), collections from SeriesGroup.
    /// Patches of books processed in this task are reused; the others are read from their files.
    /// </summary>
    private async Task RefreshSeriesAsync(Library library, IReadOnlySet<string> seriesIds, IReadOnlyDictionary<string, SeriesPatch?> known, CancellationToken cancellationToken)
    {
        if (!library.ImportComicInfoSeries && !library.ImportComicInfoCollection)
        {
            return;
        }
        var bySeries = (await scans.ListBookFilesAsync(library.Id, cancellationToken))
            .Where(book => !book.Deleted && seriesIds.Contains(book.SeriesId))
            .GroupBy(book => book.SeriesId, StringComparer.Ordinal);
        foreach (var group in bySeries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var patches = new List<SeriesPatch>();
            foreach (var book in group)
            {
                if (!known.TryGetValue(book.Id, out var patch))
                {
                    var path = LibraryRoots.ResolveBookPath(book.Url, library);
                    var comicInfo = path is null || book.MediaStatus != "READY" ? null : await background.Run(() => processor.ReadComicInfo(path), cancellationToken);
                    patch = comicInfo is null ? null : ComicInfoMapping.ToSeriesPatch(comicInfo, library.ImportComicInfoSeriesAppendVolume);
                }
                if (patch is not null)
                {
                    patches.Add(patch);
                }
            }
            if (patches.Count == 0)
            {
                continue;
            }
            if (library.ImportComicInfoSeries)
            {
                await scans.ApplySeriesMetadataAsync(group.Key, ComicInfoMapping.Aggregate(patches), cancellationToken);
            }
            if (library.ImportComicInfoCollection)
            {
                foreach (var name in patches.SelectMany(patch => patch.Collections).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    await collections.AddSeriesByNameAsync(name, group.Key, cancellationToken);
                }
            }
        }
    }

    private async Task<SeriesScanResult> ScanOneshotAsync(Library library, WalkedBook book, CancellationToken cancellationToken)
    {
        var rules = NamingRules.For(library.NamingLanguages);
        var data = ToData(book, true, rules);
        var title = BookNameParser.Parse(data.Name, rules).CleanName;
        return await scans.ScanSeriesAsync(library.Id, new DataScannedSeries(book.Path, data.Name, book.LastWriteUtc, Oneshot: true, Title: title), [data],
            cancellationToken, FileGone, Directory.Exists);
    }

    /// <summary>
    /// Adds the books put in a series from elsewhere (whose files exist and the library scans) to its books; one whose folder cannot
    /// be read right now as the database knows it (<paramref name="kept"/>)
    /// </summary>
    private static void AddJoinedBooks(Library library, string seriesUrl, BookPlaces places, List<DataScannedBook> books, NamingRules rules, Func<string, BookFileRow?> kept)
    {
        foreach (var bookUrl in places.JoinedBooks(seriesUrl))
        {
            if (!Accepts(library, Path.GetFileName(bookUrl)) || books.Any(book => book.Url == bookUrl))
            {
                continue;
            }
            var file = new FileInfo(bookUrl);
            if (file.Exists && file.LinkTarget is null)
            {
                books.Add(Book(bookUrl, file.Length, file.LastWriteTimeUtc, false, rules));
            }
            else if (kept(bookUrl) is { } stored)
            {
                books.Add(Book(bookUrl, stored.FileSize, stored.FileLastModified, false, rules));
            }
        }
    }

    private static void Compared(ScanProgress progress, int files, SeriesScanResult result) =>
        progress.Compared(files, result.BooksAdded.Count, result.BooksChanged.Count + result.BooksRestored.Count, result.BooksDeleted.Count);

    private static DataScannedBook ToData(WalkedBook book, bool oneshot, NamingRules rules) =>
        Book(book.Path, book.Size, book.LastWriteUtc, oneshot, rules);

    /// <summary>A book file with what its name says (title and number, see <see cref="BookNameParser"/>)</summary>
    private static DataScannedBook Book(string path, long size, DateTime lastWriteUtc, bool oneshot, NamingRules rules)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var parsed = BookNameParser.Parse(name, rules);
        return new DataScannedBook(path, name, size, lastWriteUtc, oneshot, parsed.DisplayTitle, parsed.Number, parsed.NumberSort);
    }

    /// <summary>A series folder with its readable title (see <see cref="SeriesNameChooser"/>)</summary>
    private static DataScannedSeries Series(string path, string name, DateTime lastModified, IEnumerable<DataScannedBook> books, NamingRules rules) =>
        new(path, name, lastModified, Title: SeriesNameChooser.Choose(name, books.Select(book => BookNameParser.Parse(book.Name, rules).Series), rules));

    private static bool Matches(BookFileRow book, string? seriesId, string? bookId) =>
        (seriesId is null || book.SeriesId == seriesId) && (bookId is null || book.Id == bookId);

    /// <summary>
    /// The series' modification time: its folder's, or with Komga's <c>scanForceModifiedTime</c> the latest of the folder and its books
    /// (for file systems that do not update a folder's time when a file in it changes). Komga needs it to notice changed books at
    /// all; this scanner compares every file anyway, so the option only changes the series' <c>fileLastModified</c>.
    /// </summary>
    private static DateTime SeriesTime(Library library, LibraryFolders folders, string folder, IReadOnlyList<DataScannedBook> books)
    {
        // a series only in the write folder: that folder's time
        var time = FolderTime(Directory.Exists(folder) ? folder : folders.Twin(folder) ?? folder);
        if (library.ScanForceModifiedTime)
        {
            foreach (var book in books)
            {
                if (book.FileLastModified > time)
                {
                    time = book.FileLastModified;
                }
            }
        }
        return time;
    }

    private static DateTime FolderTime(string path)
    {
        try
        {
            return Directory.GetLastWriteTimeUtc(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return DateTime.UnixEpoch;
        }
    }

    /// <summary>The series url of a stored book (its folder, a folder of the write folder mapped to the root, see <see cref="LibraryFolders"/>)</summary>
    private static string? SeriesUrlOf(LibraryFolders folders, string bookUrl) => Path.GetDirectoryName(bookUrl) is { } folder ? folders.SeriesUrl(folder) : null;

    /// <summary>For move and rename detection: the file of a stored book is gone (also when its folder or the whole path cannot be read)</summary>
    private static bool FileGone(string path) => !File.Exists(path);

    private static bool IsUnderAny(string path, IReadOnlyList<string> roots)
    {
        foreach (var root in roots)
        {
            if (PathSafety.IsUnder(path, root))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>The library's scanCbx/scanPdf/scanEpub switches</summary>
    internal static bool Accepts(Library library, string fileName) => BookFormats.FromExtension(fileName) switch
    {
        BookFormat.Pdf => library.ScanPdf,
        BookFormat.Epub => library.ScanEpub,
        null => false,
        _ => library.ScanCbx,
    };
}
