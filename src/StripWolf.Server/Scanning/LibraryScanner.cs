using System.Collections.Concurrent;
using System.Diagnostics;
using StripWolf.Server.Configuration;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Core.Formats;
using StripWolf.Server.Core.Library;
using StripWolf.Server.Data;
using StripWolf.Server.Data.Repositories;
using StripWolf.Server.Infrastructure;
using StripWolf.Server.Reading;
using DataScannedBook = StripWolf.Server.Data.Repositories.ScannedBook;
using DataScannedSeries = StripWolf.Server.Data.Repositories.ScannedSeries;

namespace StripWolf.Server.Scanning;

/// <summary>
/// The library tasks of the background worker: scan (walk + diff), analyze, metadata refresh, empty trash, hashing.
/// Safety rules: a missing root marks the library unavailable and deletes nothing; nothing is soft-deleted below a folder the walker
/// could not read (<see cref="LibraryScan.Errors"/>).
/// </summary>
public sealed class LibraryScanner(
    LibraryRepository libraries,
    ScanRepository scans,
    BookRepository books,
    CollectionRepository collections,
    BookProcessor processor,
    LocalArtwork artwork,
    ThumbnailRepository thumbnails,
    ThumbnailFiles thumbnailFiles,
    TaskQueue queue,
    StripWolfOptions options,
    ServerActivity activity,
    BackgroundThreads background,
    ScanProgressTracker progressTracker,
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
        var progress = progressTracker.Start(libraryId, deep ? ScanKinds.DeepScan : ScanKinds.Scan, options.EffectiveScanWorkers);
        await TrackAsync(progress, () => ScanAsync(library, deep, progress, cancellationToken));
    }

    /// <summary>Runs a tracked task and ends its progress: done, failed, or cancelled by shutdown</summary>
    private static async Task TrackAsync(ScanProgress progress, Func<Task> work)
    {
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
    }

    private async Task ScanAsync(LibraryDto library, bool deep, ScanProgress progress, CancellationToken cancellationToken)
    {
        var libraryId = library.Id;
        var watch = Stopwatch.StartNew();
        logger.LogInformation("Scanning library {Library}{Deep}", library.Name, deep ? " (deep)" : "");

        LibraryScan walk;
        try
        {
            if (!Directory.Exists(library.Root))
            {
                throw new DirectoryNotFoundException();
            }
            var excluded = new HashSet<string>(LibraryWalkerOptions.Default.ExcludedDirectoryNames, StringComparer.OrdinalIgnoreCase);
            excluded.UnionWith(library.ScanDirectoryExclusions.Where(name => !string.IsNullOrWhiteSpace(name)));
            var walkerOptions = new LibraryWalkerOptions { ExcludedDirectoryNames = excluded, CollectArtwork = library.ImportLocalArtwork, BooksFound = progress.FilesFound };
            walk = await background.Run(() => LibraryWalker.Scan(library.Root, walkerOptions, cancellationToken), cancellationToken);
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

        progress.SetFilesFound(walk.Series.Sum(series => series.Books.Count(book => Accepts(library, book.FileName)))
            + walk.OneShots.Count(book => Accepts(library, book.FileName)));
        progress.Errors(walk.Errors.Count);
        progress.SetPhase(ScanPhases.Comparing);

        var errorPaths = walk.Errors.Select(error => error.Path).ToList();
        var storedBooks = await scans.ListBookFilesAsync(libraryId, cancellationToken);
        var storedSeries = await scans.ListSeriesFilesAsync(libraryId, cancellationToken);
        var presentSeries = new HashSet<string>(StringComparer.Ordinal);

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
                    presentSeries.Add(book.Path);
                    Compared(progress, 1, await ScanOneshotAsync(libraryId, book, cancellationToken));
                }
                continue;
            }

            var scanned = bookFiles.Select(book => ToData(book, false)).ToList();
            if (library.Writable)
            {
                // An upload may have been stored after the walk listed this folder: keep books whose file exists now
                foreach (var stored in storedBooks)
                {
                    if (!stored.Deleted && Path.GetDirectoryName(stored.Url) == series.Path && scanned.All(book => book.Url != stored.Url) && File.Exists(stored.Url))
                    {
                        scanned.Add(new DataScannedBook(stored.Url, Path.GetFileNameWithoutExtension(stored.Url), stored.FileSize, stored.FileLastModified));
                    }
                }
            }
            // Books below an unreadable sub-folder are kept as they are
            foreach (var stored in storedBooks)
            {
                if (!stored.Deleted && IsUnderAny(stored.Url, errorPaths) && PathSafety.IsUnder(stored.Url, series.Path)
                    && scanned.All(book => book.Url != stored.Url))
                {
                    scanned.Add(new DataScannedBook(stored.Url, Path.GetFileNameWithoutExtension(stored.Url), stored.FileSize, stored.FileLastModified));
                }
            }
            presentSeries.Add(series.Path);
            Compared(progress, bookFiles.Count,
                await scans.ScanSeriesAsync(libraryId, new DataScannedSeries(series.Path, series.Name, SeriesTime(library, series.Path, scanned)), scanned, cancellationToken));
        }
        foreach (var oneshot in walk.OneShots.Where(book => Accepts(library, book.FileName)))
        {
            presentSeries.Add(oneshot.Path);
            Compared(progress, 1, await ScanOneshotAsync(libraryId, oneshot, cancellationToken));
        }

        foreach (var stored in storedSeries)
        {
            if (!stored.Deleted && IsUnderAny(stored.Url, errorPaths))
            {
                presentSeries.Add(stored.Url);
            }
        }
        if (library.Writable)
        {
            // Series created by an upload after the walk: kept while one of their books exists
            var live = storedBooks.Where(book => !book.Deleted).GroupBy(book => book.SeriesId, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
            foreach (var stored in storedSeries)
            {
                if (!stored.Deleted && !presentSeries.Contains(stored.Url) && live.TryGetValue(stored.Id, out var seriesBooks)
                    && seriesBooks.Any(book => File.Exists(book.Url)))
                {
                    presentSeries.Add(stored.Url);
                }
            }
        }
        var deleted = await scans.SoftDeleteMissingSeriesAsync(libraryId, presentSeries, cancellationToken);
        progress.SeriesDeleted(deleted.Count);
        if (library.ImportLocalArtwork)
        {
            await SyncArtworkAsync(library, walk, storedSeries, storedBooks, cancellationToken);
        }

        var toAnalyze = deep
            ? (await scans.ListBookFilesAsync(libraryId, cancellationToken)).Where(book => !book.Deleted).Select(book => book.Id).ToList()
            : await scans.ListBooksToAnalyzeAsync(libraryId, cancellationToken: cancellationToken);
        var analyzed = await AnalyzeBooksAsync(library, toAnalyze, cancellationToken, progress);
        progress.SetPhase(ScanPhases.Finishing);
        await libraries.SetLastScanAsync(libraryId, cancellationToken);

        if (library.EmptyTrashAfterScan)
        {
            thumbnailFiles.Delete(await scans.EmptyTrashAsync(libraryId, cancellationToken));
        }
        if (library.HashFiles)
        {
            queue.Enqueue(new HashLibraryTask(libraryId));
        }
        if (library.ConvertToCbz || options.ConvertOnScan)
        {
            // low priority: after the covers of every queued analysis, alongside hashing
            queue.Enqueue(new ConvertLibraryTask(libraryId));
        }
        logger.LogInformation("Scanned library {Library} in {Seconds:0.0} s: {Series} series folders, {Analyzed} books analyzed, {Deleted} series gone",
            library.Name, watch.Elapsed.TotalSeconds, walk.Series.Count + walk.OneShots.Count, analyzed, deleted.Count);
    }

    /// <summary>
    /// Local artwork of the walked series and books (<see cref="LocalArtwork"/>): one query for the stored SIDECAR rows, the ids
    /// from the lists read before the walk (listed again only when the walk found new series or books), then a diff by path, size
    /// and time. Series and books below unreadable folders are not in the walk, so their artwork is left as it is.
    /// </summary>
    private async Task SyncArtworkAsync(LibraryDto library, LibraryScan walk, IReadOnlyList<SeriesFileRow> storedSeries, IReadOnlyList<BookFileRow> storedBooks,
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
    private static List<LocalArtwork.Owner> ArtworkOwners(LibraryDto library, LibraryScan walk, Dictionary<string, string> seriesIds, Dictionary<string, string> bookIds, out bool missing)
    {
        var owners = new List<LocalArtwork.Owner>();
        var notFound = false;
        void AddBooks(IReadOnlyList<Core.Library.ScannedBook> books, IReadOnlyList<ScannedArtwork> candidates)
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
    public async Task<(string BookId, string SeriesId)?> ScanFileAsync(LibraryDto library, string path, CancellationToken cancellationToken)
    {
        var root = PathSafety.GetCanonicalPath(library.Root);
        var folder = Path.GetDirectoryName(path) ?? root;
        var name = Path.GetFileName(path);
        if (!Accepts(library, name) || !File.Exists(path))
        {
            return null;
        }
        var oneshot = folder == root
            || (!string.IsNullOrEmpty(library.OneshotsDirectory) && Path.GetDirectoryName(folder) == root
                && string.Equals(Path.GetFileName(folder), library.OneshotsDirectory, StringComparison.OrdinalIgnoreCase));
        if (oneshot)
        {
            var info = new FileInfo(path);
            await ScanOneshotAsync(library.Id, new Core.Library.ScannedBook(path, name, info.Length, info.LastWriteTimeUtc), cancellationToken);
        }
        else
        {
            var books = new List<DataScannedBook>();
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
            {
                if (!file.Name.StartsWith('.') && Accepts(library, file.Name) && file.LinkTarget is null)
                {
                    books.Add(new DataScannedBook(file.FullName, Path.GetFileNameWithoutExtension(file.Name), file.Length, file.LastWriteTimeUtc));
                }
            }
            await scans.ScanSeriesAsync(library.Id, new DataScannedSeries(folder, Path.GetFileName(folder), SeriesTime(library, folder, books)), books, cancellationToken);
        }
        return await scans.FindBookByUrlAsync(library.Id, path, cancellationToken) is { } row ? (row.Id, row.SeriesId) : null;
    }

    /// <summary>Re-analyzes every book of a library, or of one series, or one book</summary>
    public async Task AnalyzeAsync(string libraryId, CancellationToken cancellationToken, string? seriesId = null, string? bookId = null)
    {
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken);
        if (library is null || library.Unavailable)
        {
            return;
        }
        var ids = (await scans.ListBookFilesAsync(libraryId, cancellationToken))
            .Where(book => !book.Deleted && Matches(book, seriesId, bookId))
            .Select(book => book.Id)
            .ToList();
        logger.LogInformation("Analyzing {Count} books of library {Library}", ids.Count, library.Name);
        if (seriesId is null && bookId is null)
        {
            // a whole library: tracked like a scan (single series and books are quick)
            var progress = progressTracker.Start(libraryId, ScanKinds.Analyze, options.EffectiveScanWorkers, ScanPhases.Analyzing);
            await TrackAsync(progress, () => AnalyzeBooksAsync(library, ids, cancellationToken, progress));
        }
        else
        {
            await AnalyzeBooksAsync(library, ids, cancellationToken);
        }
    }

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
            if (LibraryRoots.ResolveBookPath(book.Url, library.Root) is not { } path)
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
    private async Task RefreshArtworkAsync(LibraryDto library, IReadOnlyList<BookFileRow> stored, bool withSeries, CancellationToken cancellationToken)
    {
        var folderBooks = (await scans.ListBookFilesAsync(library.Id, cancellationToken)).Where(book => !book.Deleted)
            .GroupBy(book => Path.GetDirectoryName(book.Url) ?? "", StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => LocalArtworkFiles.BookNames(group.Select(book => Path.GetFileName(book.Url))), StringComparer.Ordinal);
        var seriesUrls = (await scans.ListSeriesFilesAsync(library.Id, cancellationToken)).Where(row => !row.Deleted).ToDictionary(row => row.Id, row => row.Url, StringComparer.Ordinal);
        var owners = new List<LocalArtwork.Owner>();
        foreach (var folder in stored.GroupBy(book => Path.GetDirectoryName(book.Url) ?? "", StringComparer.Ordinal))
        {
            if (folder.Key.Length == 0 || LibraryWalker.ListArtwork(folder.Key, library.Root) is not { } candidates)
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

    /// <summary>Hashes the files that have no hash yet (low priority, after everything else)</summary>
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
        foreach (var row in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await books.GetFileInfoAsync(row.Id, LibraryAccess.System, cancellationToken) is { } info)
            {
                await processor.HashAsync(info, library, cancellationToken);
            }
        }
    }

    /// <summary>
    /// Analyzes books, <see cref="StripWolfOptions.EffectiveScanWorkers"/> at a time (file reading overlaps with image work and
    /// database writes; covers still share the image worker slots, writes the single writer), hashing each file right before its
    /// analysis when the library hashes files, so the file is read from disk once. While someone uses the server
    /// (<see cref="ServerActivity.IsInteractive"/>) only one book is analyzed at a time (<see cref="BackgroundThrottle"/>).
    /// </summary>
    private async Task<int> AnalyzeBooksAsync(LibraryDto library, IReadOnlyList<string> bookIds, CancellationToken cancellationToken, ScanProgress? tracked = null)
    {
        var patches = new ConcurrentDictionary<string, SeriesPatch?>(StringComparer.Ordinal);
        var series = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        var progress = Stopwatch.StartNew();
        var done = 0;
        var throttle = new BackgroundThrottle(activity, clock, options.EffectiveScanWorkers);
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = throttle.Workers, CancellationToken = cancellationToken };
        tracked?.StartAnalysis(bookIds.Count, throttle);
        try
        {
            await Parallel.ForEachAsync(bookIds, parallel, async (bookId, token) =>
            {
                using var turn = await throttle.EnterAsync(token);
                if (await books.GetFileInfoAsync(bookId, LibraryAccess.System, token) is not { Deleted: false } info)
                {
                    tracked?.BookDone(0, error: false);
                    return;
                }
                series.TryAdd(info.SeriesId, 0);
                var result = await processor.ProcessAsync(info, library, token, hash: library.HashFiles);
                patches[bookId] = result.SeriesPatch;
                tracked?.BookDone(info.FileSize, result.Problem);
                var count = Interlocked.Increment(ref done);
                lock (progress)
                {
                    if (progress.Elapsed > ProgressInterval)
                    {
                        logger.LogInformation("Library {Library}: analyzed {Done} of {Total} books", library.Name, count, bookIds.Count);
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
    private async Task RefreshSeriesAsync(LibraryDto library, IReadOnlySet<string> seriesIds, IReadOnlyDictionary<string, SeriesPatch?> known, CancellationToken cancellationToken)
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
                    var path = LibraryRoots.ResolveBookPath(book.Url, library.Root);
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

    private async Task<SeriesScanResult> ScanOneshotAsync(string libraryId, Core.Library.ScannedBook book, CancellationToken cancellationToken)
    {
        var data = ToData(book, true);
        return await scans.ScanSeriesAsync(libraryId, new DataScannedSeries(book.Path, data.Name, book.LastWriteUtc, Oneshot: true), [data], cancellationToken);
    }

    private static void Compared(ScanProgress progress, int files, SeriesScanResult result) =>
        progress.Compared(files, result.BooksAdded.Count, result.BooksChanged.Count + result.BooksRestored.Count, result.BooksDeleted.Count);

    private static DataScannedBook ToData(Core.Library.ScannedBook book, bool oneshot) =>
        new(book.Path, Path.GetFileNameWithoutExtension(book.FileName), book.Size, book.LastWriteUtc, oneshot);

    private static bool Matches(BookFileRow book, string? seriesId, string? bookId) =>
        (seriesId is null || book.SeriesId == seriesId) && (bookId is null || book.Id == bookId);

    /// <summary>
    /// The series' modification time: its folder's, or with Komga's <c>scanForceModifiedTime</c> the latest of the folder and its books
    /// (for file systems that do not update a folder's time when a file in it changes). Komga needs it to notice changed books at
    /// all; this scanner compares every file anyway, so the option only changes the series' <c>fileLastModified</c>.
    /// </summary>
    private static DateTime SeriesTime(LibraryDto library, string folder, IReadOnlyList<DataScannedBook> books)
    {
        var time = FolderTime(folder);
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
    private static bool Accepts(LibraryDto library, string fileName) => BookFormats.FromExtension(fileName) switch
    {
        BookFormat.Pdf => library.ScanPdf,
        BookFormat.Epub => library.ScanEpub,
        null => false,
        _ => library.ScanCbx,
    };
}
