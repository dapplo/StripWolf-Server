namespace StripWolf.Server.Application.Conversion;

/// <summary>Conversion counts of one library (<see cref="ConversionOverviews.CountsAsync"/>, fields as in <c>LibraryCounts</c>)</summary>
public sealed record LibraryConversionCounts(int Waiting, int Running, int Failed, int Convertible, int Converted, int NotPreConverted);

/// <summary>What the admin sees of the conversions: the overview of the Conversions page and the counts on the libraries' cards</summary>
public sealed class ConversionOverviews(
    IBookRepository books,
    ILibraryRepository libraries,
    IConversionRepository conversions,
    PdfPages pdfPages,
    CacheFolders caches,
    ConversionQueue queue,
    ConversionTargets targets,
    BackgroundPause adminPause,
    StripWolfOptions options)
{
    /// <summary>
    /// The admin view: queue, current job, recent failures and the cache. With <paramref name="libraryId"/> the jobs, failures,
    /// problems and the waiting count of that library; the current job stays whichever the worker is on.
    /// </summary>
    public async Task<ConversionOverview> GetOverviewAsync(Func<string, bool> libraryVisible, string? libraryId, CancellationToken cancellationToken)
    {
        bool Asked(string library) => libraryVisible(library) && (libraryId is null || library == libraryId);
        var (shown, waiting, failures, notPreConverted, paused) = queue.Snapshot(libraryVisible, Asked, libraryId);
        var jobs = new List<ConversionJob>(shown.Count);
        foreach (var (job, running, done, total) in shown)
        {
            var info = await books.GetFileInfoAsync(job.BookId, LibraryAccess.System, cancellationToken);
            jobs.Add(new ConversionJob(job.BookId, info?.Name ?? "", job.LibraryId, job.Kind, running, done, total > 0 ? total : info?.PageCount ?? 0, ConvertibleBooks.SourceOf(info, job.Kind)));
        }
        var current = jobs.FirstOrDefault(job => job.Running);
        var targetProblems = new List<ConversionTargetProblem>();
        foreach (var library in await libraries.ListAsync(LibraryAccess.All, cancellationToken))
        {
            if (Asked(library.Id) && library.ConvertToCbz && ConversionTargets.Problem(library) is { } problem)
            {
                targetProblems.Add(new ConversionTargetProblem(library.Id, library.Name, targets.ProblemText(library)!, problem.Code, problem.Folder));
            }
        }
        return new ConversionOverview(options.ConvertOnScan, waiting, current, jobs.Where(job => !job.Running).ToList(), failures, notPreConverted,
            caches.Converted.TotalBytes, caches.Converted.MaxBytes, caches.Converted.PinnedBytes, caches.PinnedBudget)
        {
            TargetProblems = targetProblems,
            Paused = paused,
            BackgroundPausedSince = adminPause.PausedSince,
            Heat = adminPause.Heat,
        };
    }

    /// <summary>
    /// The conversion counts of each library for the admin's library list: the queue and the failures in memory (one pass over the
    /// jobs), and per library one indexed query over its convertible books with an in-memory lookup of the converted cache per book
    /// (no file is touched). The books counted are those the server converts after a scan: into the write folder
    /// (<c>convertToCbz</c>), else ahead of time into the cache (StripWolf:ConvertOnScan; PDFs of kind UNKNOWN wait for a reader);
    /// none when neither applies.
    /// </summary>
    public async Task<Dictionary<string, LibraryConversionCounts>> CountsAsync(IEnumerable<Library> libraries, CancellationToken cancellationToken)
    {
        var queued = queue.CountByLibrary();
        var result = new Dictionary<string, LibraryConversionCounts>(StringComparer.Ordinal);
        foreach (var library in libraries)
        {
            var (waiting, running, failed, notPreConverted) = queued.GetValueOrDefault(library.Id);
            int convertible = 0, converted = 0;
            var intoLibrary = library.ConvertToCbz && !library.Unavailable && ConversionTargets.StoresCbzs(library);
            if (intoLibrary || options.ConvertOnScan)
            {
                // the filters of LibraryConversions
                var convertText = intoLibrary ? library.ConvertTextBooks : library.ConvertTextBooks && library.IncludeTextBooks;
                foreach (var book in await conversions.ListConvertibleAsync(library.Id, convertText, library.ConvertSolidArchives,
                    intoLibrary && library.ConvertArchives, cancellationToken))
                {
                    if (!intoLibrary && !(book.ContentKind == BookContentKinds.Comic || book.Solid
                        || (convertText && book.ContentKind == BookContentKinds.Text && book.MediaType == "application/pdf")))
                    {
                        continue;
                    }
                    convertible++;
                    if (book.LibraryCbz || (!intoLibrary && pdfPages.HasConverted(book.BookId, book.FileSize, book.FileLastModified)))
                    {
                        converted++;
                    }
                }
            }
            result[library.Id] = new LibraryConversionCounts(waiting, running, failed, convertible, converted, notPreConverted);
        }
        return result;
    }
}
