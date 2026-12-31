namespace StripWolf.Server.Application.Scanning;

/// <summary>
/// Finds the image files that belong to the series and books of a library and has <see cref="LocalArtwork"/> import them: after a scan the
/// new and changed ones, on a metadata refresh all of them
/// </summary>
public sealed class LibraryArtwork(IComicFiles comicFiles, IScanRepository scans, IThumbnailRepository thumbnails, LocalArtwork artwork,
    ILogger<LibraryArtwork> logger)
{
    /// <summary>
    /// Local artwork of the walked series and books (<see cref="LocalArtwork"/>): one query for the stored SIDECAR rows, the ids
    /// from the lists read before the walk (listed again only when the walk found new series or books), then a diff by path, size
    /// and time. Series and books below unreadable folders are not in the walk, so their artwork is left as it is.
    /// </summary>
    public async Task SyncAsync(Library library, LibraryScan walk, IReadOnlyList<SeriesFileRow> storedSeries, IReadOnlyList<BookFileRow> storedBooks,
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
            var books = series.Books.Where(book => ScannedFiles.Accepts(library, book.FileName)).ToList();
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
                    owners.Add(new LocalArtwork.Owner(ThumbnailOwner.Series, id, LocalArtworkFiles.ForSeries(candidates.Where(image => Path.GetDirectoryName(image.Path) == series.Path).ToList())));
                }
                else
                {
                    notFound = true;
                }
            }
            // an image belongs to the book beside it: a series can have sub-folders
            foreach (var folder in books.GroupBy(book => Path.GetDirectoryName(book.Path), StringComparer.Ordinal))
            {
                AddBooks(folder.ToList(), candidates.Where(image => Path.GetDirectoryName(image.Path) == folder.Key).ToList());
            }
        }
        AddBooks(walk.OneShots.Where(book => ScannedFiles.Accepts(library, book.FileName)).ToList(), walk.RootArtwork);
        missing = notFound;
        return owners;
    }

    /// <summary>
    /// Komga's metadata refresh also refreshes local artwork: every artwork file of the books (and, unless one book was asked for,
    /// of their series folders) is imported again, whatever its size and time.
    /// </summary>
    public async Task RefreshAsync(Library library, IReadOnlyList<BookFileRow> stored, bool withSeries, CancellationToken cancellationToken)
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
}
