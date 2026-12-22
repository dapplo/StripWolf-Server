namespace StripWolf.Server.Application.LooseBooks;

/// <summary>What a join of loose books did</summary>
/// <param name="Joined">The books now shown in their series</param>
/// <param name="Skipped">The books asked for that were not joined: not loose (any more), their file gone, or the series gone</param>
public sealed record LooseBookJoinResult(int Joined, int Skipped);

/// <summary>
/// Loose books (docs/loose-books.md): book files in a library's root or one-shots folder, which the scanner makes one-shots. Finds the
/// series each may belong to with the import folder's rules (<see cref="ImportPlanner"/>, from ComicInfo and the file name), points
/// out a book of a series that is the same book (same file or ISBN), and joins a loose book to a series on an admin's word: the
/// server records the join and shows the book in that series everywhere, the file is not moved, copied or changed. Nothing is
/// joined by itself.
/// </summary>
public sealed class LooseBookService(
    ILooseBookRepository looseBooks,
    IImportRepository imports,
    ILibraryRepository libraries,
    IScanRepository scans,
    LibraryScanner scanner,
    ILogger<LooseBookService> logger)
{
    /// <summary>The loose books of a library with the series each may join; null when the library is unknown or not visible</summary>
    public async Task<List<LooseBookSuggestion>?> SuggestAsync(string libraryId, LibraryAccess access, CancellationToken cancellationToken)
    {
        if (await libraries.GetAsync(libraryId, access, cancellationToken) is not { } library)
        {
            return null;
        }
        var rules = NamingRules.For(library.NamingLanguages);
        var series = new ImportSeriesIndex(await CandidatesAsync(library.Id, cancellationToken), rules);
        var numbers = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        var list = new List<LooseBookSuggestion>();
        foreach (var book in await looseBooks.ListLooseAsync(library.Id, cancellationToken))
        {
            var clues = Clues(book, rules);
            var plan = ImportPlanner.Plan(clues, series, id => numbers.TryGetValue(id, out var set) ? set : new HashSet<string>(), book.Name);
            if (plan.Target?.SeriesId is { } seriesId && !numbers.ContainsKey(seriesId))
            {
                // only the series a plan points at needs its numbers: planned again with them
                numbers[seriesId] = (await imports.NumbersAsync(seriesId, cancellationToken)).Select(ImportPlanner.NormalizeNumber).OfType<string>()
                    .ToHashSet(StringComparer.Ordinal);
                plan = ImportPlanner.Plan(clues, series, id => numbers.TryGetValue(id, out var set) ? set : new HashSet<string>(), book.Name);
            }
            var twin = await looseBooks.FindTwinAsync(library.Id, book.BookId, book.FileHash, book.Isbn, cancellationToken);
            list.Add(new LooseBookSuggestion(book, plan, clues, twin));
        }
        return list;
    }

    /// <summary>The clues a loose book gives: its ComicInfo.xml (series, number and title) and its file name</summary>
    public static List<ImportClue> Clues(LooseBook book, NamingRules rules)
    {
        var clues = new List<ImportClue>();
        if (book.ComicInfoSeries is { Length: > 0 } || book.Number is { Length: > 0 })
        {
            clues.Add(new ImportClue(ImportSources.ComicInfo, Clean(book.ComicInfoSeries), Clean(book.Number), Clean(book.Title), Isbn.Normalize(book.Isbn)));
        }
        var parsed = BookNameParser.Parse(book.Name, rules);
        clues.Add(new ImportClue(ImportSources.FileName, parsed.Series, parsed.Number, parsed.Title));
        return clues;
    }

    /// <summary>
    /// Joins loose books of a library to a series each (book id to series id): the join is recorded and the series compared again, so
    /// the book moves into it with its id, read progress and metadata, and its one-shot series goes away. Null when the library is
    /// unknown or not visible.
    /// </summary>
    public async Task<LooseBookJoinResult?> JoinAsync(string libraryId, IReadOnlyCollection<(string BookId, string SeriesId)> joins, string? userId,
        LibraryAccess access, CancellationToken cancellationToken)
    {
        if (await libraries.GetAsync(libraryId, access, cancellationToken) is not { } library)
        {
            return null;
        }
        var loose = (await looseBooks.ListLooseAsync(library.Id, cancellationToken)).ToDictionary(book => book.BookId, StringComparer.Ordinal);
        var series = (await imports.SeriesAsync(library.Id, cancellationToken)).ToDictionary(entry => entry.Candidate.Id, entry => entry.Url, StringComparer.Ordinal);
        var joined = 0;
        var touched = new HashSet<string>(StringComparer.Ordinal);
        var emptied = new List<string>();
        foreach (var (bookId, seriesId) in joins)
        {
            if (!loose.TryGetValue(bookId, out var book) || !series.TryGetValue(seriesId, out var seriesUrl) || !File.Exists(book.Url))
            {
                continue;
            }
            await looseBooks.AddJoinAsync(library.Id, book.Url, seriesUrl, userId, cancellationToken);
            touched.Add(seriesUrl);
            emptied.Add(book.SeriesId);
            joined++;
        }
        foreach (var seriesUrl in touched)
        {
            await scanner.ScanSeriesFolderAsync(library, seriesUrl, cancellationToken);
        }
        // the one-shot series the books left (the next scan would delete them too)
        var stillThere = (await scans.ListBookFilesAsync(library.Id, cancellationToken)).Where(book => !book.Deleted).Select(book => book.SeriesId)
            .ToHashSet(StringComparer.Ordinal);
        var empty = emptied.Where(id => !stillThere.Contains(id)).Distinct(StringComparer.Ordinal).ToList();
        if (empty.Count > 0)
        {
            await scans.SoftDeleteSeriesAsync(empty, cancellationToken);
        }
        logger.LogInformation("Joined {Count} loose books of library {Library} to their series", joined, library.Name);
        return new LooseBookJoinResult(joined, joins.Count - joined);
    }

    /// <summary>Joins every loose book of a library whose series the server is sure of and that is not the same book as one of a series</summary>
    public async Task<LooseBookJoinResult?> JoinSureAsync(string libraryId, string? userId, LibraryAccess access, CancellationToken cancellationToken)
    {
        if (await SuggestAsync(libraryId, access, cancellationToken) is not { } suggestions)
        {
            return null;
        }
        var sure = suggestions.Where(IsSure).Select(suggestion => (suggestion.Book.BookId, suggestion.Plan.Target!.SeriesId!)).ToList();
        return await JoinAsync(libraryId, sure, userId, access, cancellationToken);
    }

    /// <summary>A suggestion the server is sure of: one existing series, a free number, and no book of a series that is the same book</summary>
    public static bool IsSure(LooseBookSuggestion suggestion) =>
        suggestion.Plan is { Sure: true, Target.SeriesId: not null } && suggestion.Twin is null;

    /// <summary>The joins of a library; null when the library is unknown or not visible</summary>
    public async Task<List<LooseBookJoin>?> JoinsAsync(string libraryId, LibraryAccess access, CancellationToken cancellationToken) =>
        await libraries.GetAsync(libraryId, access, cancellationToken) is { } library ? await looseBooks.ListJoinsAsync(library.Id, cancellationToken) : null;

    /// <summary>
    /// Takes a book file out of its series again (undo of a join): it becomes a one-shot again with its id, read progress and metadata.
    /// False when the library is not visible or the file has no join.
    /// </summary>
    public async Task<bool> UnjoinAsync(string libraryId, string bookUrl, LibraryAccess access, CancellationToken cancellationToken)
    {
        if (await libraries.GetAsync(libraryId, access, cancellationToken) is not { } library)
        {
            return false;
        }
        var joins = await looseBooks.JoinsAsync(library.Id, cancellationToken);
        if (!joins.TryGetValue(bookUrl, out var seriesUrl) || !await looseBooks.RemoveJoinAsync(library.Id, bookUrl, cancellationToken))
        {
            return false;
        }
        await scanner.ScanLooseFileAsync(library, bookUrl, cancellationToken);
        await scanner.ScanSeriesFolderAsync(library, seriesUrl, cancellationToken);
        logger.LogInformation("Took {Path} out of its series in library {Library}", bookUrl, library.Name);
        return true;
    }

    private async Task<List<ImportSeriesCandidate>> CandidatesAsync(string libraryId, CancellationToken cancellationToken) =>
        // a join needs no folder of its own: the series' folder name stands in for the planner
        (await imports.SeriesAsync(libraryId, cancellationToken)).Select(entry => entry.Candidate with { Folder = Path.GetFileName(entry.Url) }).ToList();

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
