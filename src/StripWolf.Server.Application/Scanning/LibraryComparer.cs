namespace StripWolf.Server.Application.Scanning;

/// <summary>
/// Compares what a walk found with the database: adds, changes, moves and removes the books of each series, and says which series are
/// there. The caller removes the series that are not.
/// </summary>
public sealed class LibraryComparer(IScanRepository scans, ILooseBookRepository looseBooks, SeriesScanner seriesScanner, ILogger<LibraryComparer> logger)
{
    /// <summary>
    /// Compares the walked series and one-shots with the database (<see cref="IScanRepository.ScanSeriesAsync"/>, moves and renames
    /// included) and returns the urls of the series that are present: the walked ones, those below unreadable folders, and in a
    /// writable library those with a book stored by an upload during the walk.
    /// <para>
    /// Books an admin put in another series than the one of their folder (docs/loose-books.md) are compared with that series
    /// (<see cref="BookPlaces"/>); the file stays where it is. A folder whose books are all in other series is not present.
    /// </para>
    /// </summary>
    public async Task<HashSet<string>> CompareAsync(Library library, LibraryFolders folders, LibraryScan walk, List<BookFileRow> storedBooks,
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
        var liveByFolder = takesFiles ? live.Values.ToLookup(book => ScannedFiles.SeriesUrlOf(folders, book.Url), StringComparer.Ordinal) : null;
        // series with books from elsewhere, compared after the walked ones when the walk has no folder of theirs; also when such a
        // book is gone, which a walk of changed folders sees in the folder it lay in, not in its series
        var joinedSeries = places.Joins.Keys.Where(url => live.ContainsKey(url) && !ScannedFiles.IsUnderAny(url, errorPaths) && !File.Exists(url))
            .Select(places.JoinedTo).OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var series in walk.Series)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bookFiles = series.Books.Where(book => ScannedFiles.Accepts(library, book.FileName)).ToList();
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
                    await CompareOneAsync(library, book.Path, progress, 1, () => seriesScanner.ScanOneshotAsync(library, folders, book, cancellationToken), cancellationToken);
                }
                continue;
            }

            joinedSeries.UnionWith(bookFiles.Where(book => places.IsElsewhere(book.Path, series.Path)).Select(book => places.JoinedTo(book.Path)!));
            var scanned = bookFiles.Where(book => !places.IsElsewhere(book.Path, series.Path)).Select(book => ScannedFiles.ToData(book, false, rules)).ToList();
            if (liveByFolder is not null)
            {
                // An upload may have been stored after the walk listed this folder: keep books whose file exists now
                foreach (var stored in liveByFolder[series.Path])
                {
                    if (!places.IsElsewhere(stored.Url, series.Path) && scanned.All(book => book.Url != stored.Url) && File.Exists(stored.Url))
                    {
                        scanned.Add(ScannedFiles.Book(stored.Url, stored.FileSize, stored.FileLastModified, false, rules));
                    }
                }
            }
            // Books below an unreadable sub-folder are kept as they are
            foreach (var stored in storedBooks)
            {
                if (!stored.Deleted && ScannedFiles.IsUnderAny(stored.Url, errorPaths)
                    && (PathSafety.IsUnder(stored.Url, series.Path) || ScannedFiles.SeriesUrlOf(folders, stored.Url) == series.Path)
                    && !places.IsElsewhere(stored.Url, series.Path) && scanned.All(book => book.Url != stored.Url))
                {
                    scanned.Add(ScannedFiles.Book(stored.Url, stored.FileSize, stored.FileLastModified, false, rules));
                }
            }
            ScannedFiles.AddJoinedBooks(library, series.Path, places, scanned, rules, url => ScannedFiles.IsUnderAny(url, errorPaths) ? live.GetValueOrDefault(url) : null);
            if (scanned.Count == 0)
            {
                continue;
            }
            presentSeries.Add(series.Path);
            await CompareOneAsync(library, series.Path, progress, bookFiles.Count,
                () => scans.ScanSeriesAsync(libraryId, ScannedFiles.Series(folders, series.Path, ScannedFiles.SeriesTime(library, folders, series.Path, scanned), scanned, rules), scanned,
                    cancellationToken, ScannedFiles.FileGone, Directory.Exists),
                cancellationToken);
        }
        foreach (var oneshot in walk.OneShots.Where(book => ScannedFiles.Accepts(library, book.FileName)))
        {
            if (places.JoinedTo(oneshot.Path) is { } target)
            {
                joinedSeries.Add(target);
                continue;
            }
            presentSeries.Add(oneshot.Path);
            await CompareOneAsync(library, oneshot.Path, progress, 1, () => seriesScanner.ScanOneshotAsync(library, folders, oneshot, cancellationToken), cancellationToken);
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
                presentSeries.UnionWith(await seriesScanner.PlaceBooksAsync(library, folders, changed, before, cancellationToken));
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
            if (!stored.Deleted && ScannedFiles.IsUnderAny(stored.Url, errorPaths))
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
                    && seriesBooks.Any(book => !places.IsElsewhere(book.Url, stored.Url) && (ScannedFiles.IsUnderAny(book.Url, errorPaths) || File.Exists(book.Url))))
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
                if (await seriesScanner.ScanSeriesFolderAsync(library, folders, url, cancellationToken))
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
        var walked = walk.Series.SelectMany(series => series.Books).Concat(walk.OneShots).Where(book => ScannedFiles.Accepts(library, book.FileName))
            .Select(book => (book, places.FolderSeries(book.Path)));
        var renames = JoinRenames.Find(joins, storedBooks, walked, places.FolderSeries, url => !ScannedFiles.IsUnderAny(url, errorPaths) && !File.Exists(url),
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

    private static void Compared(ScanProgress progress, int files, SeriesScanResult result) =>
        progress.Compared(files, result.BooksAdded.Count, result.BooksChanged.Count + result.BooksRestored.Count, result.BooksDeleted.Count);
}
