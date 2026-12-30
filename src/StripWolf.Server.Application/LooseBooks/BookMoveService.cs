namespace StripWolf.Server.Application.LooseBooks;

/// <summary>What a move of books to another series did</summary>
/// <param name="Moved">The books now in the series asked for</param>
/// <param name="Skipped">The books that stayed where they are: unknown, their file gone, or in another library than the series</param>
public sealed record BookMoveResult(int Moved, int Skipped);

/// <summary>Where a selection of books can go</summary>
/// <param name="LibraryIds">The libraries the books are in; a series only takes books of its own library</param>
/// <param name="Series">The series of that library when it is one, else empty</param>
/// <param name="AwayFromFolder">How many of the books are in another series than the one of their folder</param>
public sealed record BookMoveOptions(IReadOnlyList<string> LibraryIds, IReadOnlyList<BookMoveSeries> Series, int AwayFromFolder);

/// <param name="Folder">Its folder relative to the library's</param>
public sealed record BookMoveSeries(string Id, string Title, string Folder);

/// <summary>
/// Moves books to another series of their library (docs/loose-books.md) without touching a file: the server records which series a
/// file belongs to (<see cref="ILooseBookRepository"/>), the scanner shows it there from now on. The book keeps its id, read
/// progress and metadata. Moving it to the series of the folder it lies in removes the record.
/// </summary>
public sealed class BookMoveService(
    ILooseBookRepository joins,
    IImportRepository imports,
    ILibraryRepository libraries,
    IBookRepository books,
    IUploadRepository uploads,
    SeriesScanner seriesScanner,
    ILogger<BookMoveService> logger)
{
    public async Task<BookMoveOptions> OptionsAsync(IReadOnlyCollection<string> bookIds, LibraryAccess access, CancellationToken cancellationToken)
    {
        var byLibrary = await FilesAsync(bookIds, access, cancellationToken);
        var away = 0;
        foreach (var (library, files) in byLibrary)
        {
            var known = await joins.JoinsAsync(library.Id, cancellationToken);
            away += files.Count(known.ContainsKey);
        }
        List<BookMoveSeries> series = [];
        if (byLibrary.Count == 1)
        {
            var library = byLibrary[0].Library;
            series = (await imports.SeriesAsync(library.Id, cancellationToken))
                .Select(entry => new BookMoveSeries(entry.Candidate.Id, entry.Candidate.Title, Path.GetRelativePath(library.Root, entry.Url).Replace('\\', '/')))
                .OrderBy(entry => entry.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(entry => entry.Folder, StringComparer.Ordinal).ToList();
        }
        return new BookMoveOptions(byLibrary.Select(entry => entry.Library.Id).ToList(), series, away);
    }

    /// <summary>Moves books to a series, or with <paramref name="seriesId"/> null back to where their files lie; null when the series is unknown</summary>
    public async Task<BookMoveResult?> MoveAsync(IReadOnlyCollection<string> bookIds, string? seriesId, string? userId, LibraryAccess access, CancellationToken cancellationToken)
    {
        var moved = 0;
        var found = seriesId is null;
        foreach (var (library, files) in await FilesAsync(bookIds, access, cancellationToken))
        {
            string? seriesUrl = null;
            if (seriesId is not null)
            {
                seriesUrl = (await imports.SeriesAsync(library.Id, cancellationToken)).FirstOrDefault(entry => entry.Candidate.Id == seriesId).Url;
                if (seriesUrl is null)
                {
                    continue;
                }
                found = true;
            }
            await PlaceAsync(library, files.Select(file => (file, seriesUrl)).ToList(), userId, cancellationToken);
            moved += files.Count;
        }
        // a book that replaced another takes it along, which is not a book of the request
        return found ? new BookMoveResult(Math.Min(moved, bookIds.Count), Math.Max(0, bookIds.Count - moved)) : null;
    }

    /// <summary>Records which series each file belongs to (null: the one of its folder, or a one-shot) and shows the books there</summary>
    internal async Task PlaceAsync(Library library, IReadOnlyCollection<(string BookUrl, string? SeriesUrl)> files, string? userId, CancellationToken cancellationToken)
    {
        if (files.Count == 0)
        {
            return;
        }
        var places = new BookPlaces(library, LibraryFolders.Of(library), await joins.JoinsAsync(library.Id, cancellationToken));
        var before = files.Select(file => places.SeriesOf(file.BookUrl)).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        foreach (var (bookUrl, seriesUrl) in files)
        {
            if (seriesUrl is null || seriesUrl == places.FolderSeries(bookUrl))
            {
                await joins.RemoveJoinAsync(library.Id, bookUrl, cancellationToken);
            }
            else
            {
                await joins.AddJoinAsync(library.Id, bookUrl, seriesUrl, userId, cancellationToken);
            }
        }
        // from here the move is recorded: it is finished even when the browser went away
        await seriesScanner.PlaceBooksAsync(library, files.Select(file => file.BookUrl).ToList(), before, CancellationToken.None);
        logger.LogInformation("Moved {Count} books of library {Library} to another series", files.Count, library.Name);
    }

    /// <summary>
    /// The files of the books the caller can see and that are there, per library; with the file each one replaced
    /// (an upload or import that took its place), which stays hidden behind it
    /// </summary>
    private async Task<List<(Library Library, List<string> Files)>> FilesAsync(IReadOnlyCollection<string> bookIds, LibraryAccess access, CancellationToken cancellationToken)
    {
        var files = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var id in bookIds.Distinct(StringComparer.Ordinal))
        {
            if (await books.GetFileInfoAsync(id, access, cancellationToken) is not { Deleted: false } book || !File.Exists(book.Url))
            {
                continue;
            }
            if (!files.TryGetValue(book.LibraryId, out var list))
            {
                files[book.LibraryId] = list = [];
            }
            list.Add(book.Url);
            var next = (await uploads.GetFileStateAsync(id, LibraryAccess.System, cancellationToken))?.Supersedes;
            while (next is not null && await uploads.GetFileStateAsync(next, LibraryAccess.System, cancellationToken) is { } original && original.LibraryId == book.LibraryId)
            {
                if (list.Contains(original.Url))
                {
                    break;
                }
                if (File.Exists(original.Url))
                {
                    list.Add(original.Url);
                }
                next = original.Supersedes;
            }
        }
        var result = new List<(Library, List<string>)>();
        foreach (var (libraryId, list) in files)
        {
            if (await libraries.GetAsync(libraryId, access, cancellationToken) is { } library)
            {
                result.Add((library, list));
            }
        }
        return result;
    }
}
