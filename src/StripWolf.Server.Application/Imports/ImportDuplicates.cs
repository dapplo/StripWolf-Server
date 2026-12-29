namespace StripWolf.Server.Application.Imports;

/// <summary>
/// A file whose book the library has already (the same ISBN, or the same series and number) but in another file: compared with the library's
/// copy (<see cref="ImportQuality"/>); a clearly better one replaces it when the server is sure it is the same book. It is placed as a new
/// book that supersedes the library's copy, which is hidden, never changed or deleted.
/// </summary>
public sealed class ImportDuplicates(
    IImportRepository repository,
    IUploadRepository uploadRepository,
    BookPreparer preparer,
    ImportPlacer placer,
    ILogger<ImportDuplicates> logger)
{
    /// <summary>
    /// A file whose book the library has in another file (<paramref name="reason"/> <c>SAME_ISBN</c> or <c>SAME_NUMBER</c>): compared with the
    /// library's copy (the live replacement when that copy was replaced already); a clearly better one replaces it when the server is
    /// <paramref name="sure"/> it is the same book, placed right away (mode <see cref="ImportModes.WhenSure"/>) or offered (<see
    /// cref="ImportStates.Ready"/>). Anything else waits as a duplicate, with the comparison. The caller has the turn.
    /// </summary>
    internal async Task<ImportItem> HandleAsync(ImportFolder folder, Library library, ImportItem item, string bookId, string reason, string? detail, bool sure,
        string source, CancellationToken cancellationToken)
    {
        var live = await LiveBookAsync(bookId, cancellationToken);
        var book = await repository.LibraryBookAsync(live, cancellationToken);
        var quality = await CompareAsync(item, source, book, cancellationToken);
        item = item with { State = ImportStates.Duplicate, Reason = reason, Detail = detail, DuplicateBookId = live, Quality = quality, ReplacesBookId = null };
        if (quality.Verdict != ImportQualityVerdicts.Better || !sure || item.Held || book is null || LibraryRoots.WriteFolder(library) is null
            || ReplacementTarget(library, book, item) is not { } target)
        {
            return await repository.UpdateItemAsync(item, cancellationToken);
        }
        logger.LogInformation("Import {Item}: {Path} is better than book {Book} ({Reason}): it replaces it", item.Id, item.Path, live, quality.Reason);
        item = item with { Target = target, ReplacesBookId = live };
        if (folder.Mode == ImportModes.Ask)
        {
            return await repository.UpdateItemAsync(item with { State = ImportStates.Ready, Reason = ImportReasons.BetterQuality, Detail = null }, cancellationToken);
        }
        var placed = await placer.PlaceAsync(folder, library, item, cancellationToken);
        // not placed (disk full, the copy replaced meanwhile): it waits as what it is, a better duplicate
        return placed.State == ImportStates.Placed ? placed : await repository.UpdateItemAsync(placed with { State = ImportStates.Duplicate, Reason = reason }, cancellationToken);
    }

    /// <summary>The first book with the planned number in a series the names point at (target first); null when none has it</summary>
    internal async Task<(ImportSeriesCandidate Series, string BookId)?> SameNumberAsync(ImportPlan plan, CancellationToken cancellationToken)
    {
        if (plan.Target?.Number is not { } number || plan.Matched.Count == 0)
        {
            return null;
        }
        foreach (var series in plan.Matched.OrderBy(series => series.Id == plan.Target.SeriesId ? 0 : 1))
        {
            foreach (var (bookId, bookNumber) in await repository.NumberedBooksAsync(series.Id, cancellationToken))
            {
                if (ImportPlanner.NormalizeNumber(bookNumber) == number)
                {
                    return (series, bookId);
                }
            }
        }
        return null;
    }

    /// <summary>The book that shows a library book now: its live replacement (the last of a chain), else itself</summary>
    internal async Task<string> LiveBookAsync(string bookId, CancellationToken cancellationToken)
    {
        for (var step = 0; step < 32 && await uploadRepository.FindLiveReplacementAsync(bookId, cancellationToken) is { } replacement; step++)
        {
            bookId = replacement;
        }
        return bookId;
    }

    /// <summary>
    /// Where a better copy of <paramref name="book"/> goes: the folder of its series in the write folder (a one-shot: the folder its file
    /// lies in, else a folder named after it), named after its series and number. Null when that folder has a name the server
    /// cannot write a twin of.
    /// </summary>
    internal static ImportTarget? ReplacementTarget(Library library, ImportLibraryBook book, ImportItem item)
    {
        var rules = NamingRules.For(library.NamingLanguages);
        var folder = book.Oneshot
            ? (Path.GetDirectoryName(book.Url) is { } directory ? UploadService.RelativeSeriesFolder(library, directory) : null)
                ?? FileNameSanitizer.Sanitize(ImportPlanner.NewFolder(book.SeriesTitle), "Imported")
            : UploadService.RelativeSeriesFolder(library, book.SeriesUrl);
        if (folder is null)
        {
            return null;
        }
        var number = ImportPlanner.NormalizeNumber(book.Number) ?? item.Target?.Number;
        return ImportPlanner.Target(book.SeriesId, book.SeriesTitle, folder, number, item.Target?.Title, BookIdentifier.BaseName(item.Path), rules);
    }

    /// <summary>
    /// Compares the file to be placed (<paramref name="source"/>: the original or its CBZ) with the library's copy. Its page sizes are read
    /// from the image headers only for this (nothing is decoded); a PDF on either side is not compared.
    /// </summary>
    private async Task<ImportQualityComparison> CompareAsync(ImportItem item, string source, ImportLibraryBook? book, CancellationToken cancellationToken)
    {
        var pdf = item.Format == "PDF" || string.Equals(book?.MediaType, "application/pdf", StringComparison.OrdinalIgnoreCase);
        if (pdf || book?.Quality is null)
        {
            return ImportQuality.Compare(null, book?.Quality, pdf);
        }
        var analysis = await preparer.AnalyzeWithSizesAsync(source, cancellationToken);
        var pages = analysis.Pages.Select(page => (page.Width, page.Height, page.Size, (string?)page.MediaType)).ToList();
        return ImportQuality.Compare(ImportQuality.Measure(pages, new FileInfo(source).Length), book.Quality, pdf: false);
    }
}
