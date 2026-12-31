using DataScannedBook = StripWolf.Server.Application.Persistence.ScannedBook;

namespace StripWolf.Server.Application.Scanning;

/// <summary>
/// Compares single series and files with the database, without walking the library: after an upload, after an admin put a book in another
/// series, and for the series a scan compares one by one.
/// </summary>
public sealed class SeriesScanner(IScanRepository scans, ILooseBookRepository looseBooks)
{
    /// <summary>
    /// Registers one file of a library without walking it (an upload): lists the book files of its folder and synchronizes that one
    /// series (or the one-shot). Returns the book's id and series id, null when the file is not a book the library scans.
    /// </summary>
    public async Task<(string BookId, string SeriesId)?> ScanFileAsync(Library library, string path, CancellationToken cancellationToken)
    {
        var folders = LibraryFolders.Of(library);
        var name = Path.GetFileName(path);
        if (!ScannedFiles.Accepts(library, name) || !File.Exists(path))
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
            await ScanOneshotAsync(library, folders, new WalkedBook(path, name, info.Length, info.LastWriteTimeUtc), cancellationToken);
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
    internal async Task<HashSet<string>> PlaceBooksAsync(Library library, LibraryFolders folders, IReadOnlyCollection<string> bookUrls,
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
            if (file.Exists && ScannedFiles.Accepts(library, file.Name))
            {
                await ScanOneshotAsync(library, folders, new WalkedBook(url, file.Name, file.Length, file.LastWriteTimeUtc), cancellationToken);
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

    /// <summary>
    /// Compares one series with the database, without walking the library: the files of its folder (both halves: under the root and in
    /// the write folder) that are not in another series, and the books put in it from elsewhere. A series without any book is
    /// soft-deleted; returns whether it has one.
    /// </summary>
    internal async Task<bool> ScanSeriesFolderAsync(Library library, LibraryFolders folders, string seriesUrl, CancellationToken cancellationToken)
    {
        if (folders.CurrentSeries(seriesUrl) != seriesUrl)
        {
            // it is part of the series of a folder above it now
            await DeleteSeriesAsync(library, seriesUrl, cancellationToken);
            return false;
        }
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
            foreach (var file in Files(library, half, folders.HoldsSubFolders(seriesUrl)))
            {
                if (!file.Name.StartsWith('.') && ScannedFiles.Accepts(library, file.Name) && file.LinkTarget is null
                    && ScannedFiles.SeriesUrlOf(folders, file.FullName) == seriesUrl && !places.IsElsewhere(file.FullName, seriesUrl))
                {
                    books.Add(ScannedFiles.Book(file.FullName, file.Length, file.LastWriteTimeUtc, false, rules));
                }
            }
        }
        ScannedFiles.AddJoinedBooks(library, seriesUrl, places, books, rules, _ => null);
        if (folders.Write is not null && !folders.WriteAvailable)
        {
            // the write folder is not there right now (an unmounted share): its books are kept as they are
            books.AddRange((await scans.ListBookFilesAsync(library.Id, cancellationToken))
                .Where(stored => !stored.Deleted && folders.InWrite(stored.Url) && places.SeriesOf(stored.Url) == seriesUrl)
                .Select(stored => ScannedFiles.Book(stored.Url, stored.FileSize, stored.FileLastModified, false, rules)));
        }
        if (books.Count == 0)
        {
            await DeleteSeriesAsync(library, seriesUrl, cancellationToken);
            return false;
        }
        await scans.ScanSeriesAsync(library.Id, ScannedFiles.Series(folders, seriesUrl, ScannedFiles.SeriesTime(library, folders, seriesUrl, books), books, rules), books,
            cancellationToken, ScannedFiles.FileGone, Directory.Exists);
        return true;
    }

    /// <summary>The files of a folder, also those of its sub-folders with <paramref name="deep"/> (not the ones a scan leaves out)</summary>
    private static IEnumerable<FileInfo> Files(Library library, string folder, bool deep)
    {
        var excluded = deep ? ScanWalks.ExcludedNames(library) : [];
        var pending = new Stack<(DirectoryInfo Folder, int Depth)>([(new DirectoryInfo(folder), 0)]);
        while (pending.TryPop(out var next))
        {
            foreach (var file in next.Folder.EnumerateFiles())
            {
                yield return file;
            }
            if (!deep || next.Depth >= LibraryWalkerOptions.Default.MaxDepth)
            {
                continue;
            }
            foreach (var inner in next.Folder.EnumerateDirectories())
            {
                if (!inner.Name.StartsWith('.') && !excluded.Contains(inner.Name) && inner.LinkTarget is null)
                {
                    pending.Push((inner, next.Depth + 1));
                }
            }
        }
    }

    /// <summary>Compares a book that is no part of a series (its own series, with the path of the file as url)</summary>
    internal async Task<SeriesScanResult> ScanOneshotAsync(Library library, LibraryFolders folders, WalkedBook book, CancellationToken cancellationToken)
    {
        var rules = NamingRules.For(library.NamingLanguages);
        var data = ScannedFiles.ToData(book, true, rules);
        return await scans.ScanSeriesAsync(library.Id, ScannedFiles.Oneshot(folders, book, data.Name, rules), [data],
            cancellationToken, ScannedFiles.FileGone, Directory.Exists);
    }

    private async Task DeleteSeriesAsync(Library library, string seriesUrl, CancellationToken cancellationToken)
    {
        if (await scans.FindSeriesByUrlAsync(library.Id, seriesUrl, cancellationToken) is { Deleted: false } series)
        {
            await scans.SoftDeleteSeriesAsync([series.Id], cancellationToken);
        }
    }
}
