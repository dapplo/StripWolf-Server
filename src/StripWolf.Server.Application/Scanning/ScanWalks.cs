namespace StripWolf.Server.Application.Scanning;

/// <summary>
/// The walks of a scan: lists the files of a library, of its root and its write folder as one, or only those of changed folders.
/// It changes nothing.
/// </summary>
public sealed class ScanWalks(IComicFiles comicFiles)
{
    /// <summary>The books of the whole library</summary>
    /// <exception cref="DirectoryNotFoundException">The root of the library is missing</exception>
    public LibraryScan Walk(Library library, LibraryFolders folders, ScanProgress progress, CancellationToken cancellationToken)
    {
        var walkerOptions = WalkerOptions(library, progress);
        return folders.Merge(comicFiles.Scan(library.Root, walkerOptions, cancellationToken), WalkWriteFolder(folders, walkerOptions, cancellationToken));
    }

    /// <summary>The books of the changed folders (<see cref="ChangeScopes"/>), each series with all its books</summary>
    public LibraryScan WalkChanges(Library library, LibraryFolders folders, string root, IReadOnlyList<ChangeScope> scopes, ScanProgress progress,
        CancellationToken cancellationToken)
    {
        var walkerOptions = WalkerOptions(library, progress);
        return WithWriteHalves(folders, folders.Merge(WalkScopes(root, scopes, walkerOptions, cancellationToken), null), walkerOptions, cancellationToken);
    }

    /// <summary>How many of the walked files are books of the library</summary>
    public static int CountBooks(Library library, LibraryScan walk) =>
        walk.Series.Sum(series => series.Books.Count(book => ScannedFiles.Accepts(library, book.FileName))) + walk.OneShots.Count(book => ScannedFiles.Accepts(library, book.FileName));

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
                var other = comicFiles.ScanFolder(folders.Write, twin, folders.HoldsSubFolders(part.Path), options, cancellationToken);
                series.Add(part with { Books = [.. part.Books, .. other.Series.Where(found => folders.SeriesUrl(found.Path) == part.Path).SelectMany(found => found.Books)] });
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
        return new LibraryWalkerOptions { ExcludedDirectoryNames = ExcludedNames(library), CollectArtwork = library.ImportLocalArtwork, BooksFound = progress.FilesFound };
    }

    /// <summary>The names of the folders a scan leaves out: the usual ones and the library's own</summary>
    internal static HashSet<string> ExcludedNames(Library library)
    {
        var excluded = new HashSet<string>(LibraryWalkerOptions.Default.ExcludedDirectoryNames, StringComparer.OrdinalIgnoreCase);
        excluded.UnionWith(library.ScanDirectoryExclusions.Where(name => !string.IsNullOrWhiteSpace(name)));
        return excluded;
    }

    private static LibraryWalkerOptions WriteOptions(LibraryWalkerOptions options) => new()
    {
        ExcludedDirectoryNames = options.ExcludedDirectoryNames,
        MaxDepth = options.MaxDepth,
        CollectArtwork = false,
        BooksFound = options.BooksFound,
    };
}
