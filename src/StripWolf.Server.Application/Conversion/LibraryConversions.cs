namespace StripWolf.Server.Application.Conversion;

/// <summary>
/// Decides what is converted without anybody asking, after a scan of a library (<see cref="ConvertLibraryTask"/>), and queues it:
/// <list type="bullet">
/// <item><b>Library conversions</b> (library option <c>convertToCbz</c> with a write folder): every PDF, comic EPUB and solid archive,
/// and with <c>convertArchives</c> every other archive that is no CBZ, without a current CBZ is converted and stored in the write folder (<see cref="StoredCbzs"/>).</item>
/// <item><b>Conversions ahead of time</b> (StripWolf:ConvertOnScan, libraries that store no CBZs): every comic PDF/EPUB is converted into
/// the cache as <c>{bookId}-{stamp}.pinned.cbz</c>. Pinned CBZs use at most <see cref="CacheFolders.PinnedBudget"/> and are never evicted
/// for other files; when that share is full the remaining books are counted (<see cref="ConversionOverview.NotPreConverted"/>) and
/// converted on first use instead, so nothing churns.</item>
/// </list>
/// </summary>
public sealed class LibraryConversions(
    IBookRepository books,
    ILibraryRepository libraries,
    IConversionRepository conversions,
    PdfPages pdfPages,
    CacheFolders caches,
    ConversionQueue queue,
    ConversionTargets targets,
    StoredCbzs stored,
    ScanProgressTracker scanProgress,
    StripWolfOptions options,
    ILogger<LibraryConversions> logger)
{
    /// <summary>
    /// Whether a run of <see cref="QueueLibraryAsync"/> (<see cref="ConvertLibraryTask"/>) would do anything (<see cref="UnfinishedWork"/>):
    /// queue a conversion, delete stored CBZs whose original is gone, or log a changed problem of the write folder
    /// </summary>
    public async Task<bool> HasWorkAsync(Library library, CancellationToken cancellationToken)
    {
        if (library is not { Unavailable: false })
        {
            return false;
        }
        if (await stored.HasUselessSmallerAsync(library, cancellationToken))
        {
            return true;
        }
        if (library.ConvertToCbz)
        {
            var problem = targets.ProblemText(library);
            if (targets.IsNews(library, problem))
            {
                return true;
            }
            if (problem is null)
            {
                if (await stored.NeedsTidyingAsync(library, cancellationToken))
                {
                    return true;
                }
                var candidates = await conversions.ListCandidatesAsync(library.Id, library.ConvertTextBooks, library.ConvertSolidArchives, library.ConvertArchives, cancellationToken);
                return candidates.Any(candidate => queue.MayQueueForLibrary(candidate.BookId));
            }
        }
        if (options.ConvertOnScan)
        {
            if (queue.HasNotPreConverted(library.Id))
            {
                // counted again by a run (the cache may have room now)
                return true;
            }
            var pending = await AheadOfTimeCandidatesAsync(library, cancellationToken);
            return pending.Any(info => queue.MayQueueForCache(info.Id));
        }
        return false;
    }

    /// <summary>
    /// After a scan: queues the library conversions of every PDF/comic EPUB of a library that has no current CBZ (library option
    /// convertToCbz with a write folder), or else, with StripWolf:ConvertOnScan, the conversions ahead of time into the cache
    /// </summary>
    public async Task QueueLibraryAsync(string libraryId, CancellationToken cancellationToken)
    {
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken);
        if (library is not { Unavailable: false })
        {
            return;
        }
        await stored.DropUselessSmallerAsync(library, cancellationToken);
        if (library.ConvertToCbz)
        {
            var problem = targets.ProblemText(library);
            targets.NoteProblem(library, problem);
            if (problem is null)
            {
                await QueueLibraryConversionsAsync(library, cancellationToken);
                return;
            }
        }
        if (options.ConvertOnScan)
        {
            await QueueAheadOfTimeAsync(library, cancellationToken);
        }
    }

    private async Task QueueLibraryConversionsAsync(Library library, CancellationToken cancellationToken)
    {
        await stored.TidyAsync(library, cancellationToken);
        var candidates = await conversions.ListCandidatesAsync(library.Id, library.ConvertTextBooks, library.ConvertSolidArchives, library.ConvertArchives, cancellationToken);
        var progress = scanProgress.Find(library.Id);
        var queued = 0;
        // the books that gain most from it first: reading an archive that is not solid is as fast as reading its CBZ
        foreach (var priority in new[] { ConversionPriority.Library, ConversionPriority.Archives })
        {
            queued += queue.AddForLibrary(library.Id, candidates.Where(candidate =>
                ConvertibleBooks.IsPlainArchive(candidate.MediaType, candidate.Solid) == (priority == ConversionPriority.Archives)).Select(candidate => candidate.BookId), progress, priority);
        }
        if (queued > 0)
        {
            logger.LogInformation("Library {Library}: {Count} books queued for conversion to CBZ", library.Name, queued);
        }
    }

    /// <summary>The comic PDFs, EPUBs and solid archives of a library that have no CBZ in the cache</summary>
    private async Task<List<BookFileInfo>> AheadOfTimeCandidatesAsync(Library library, CancellationToken cancellationToken)
    {
        var convertText = library.ConvertTextBooks && library.IncludeTextBooks;
        var candidates = await conversions.ListCandidatesAsync(library.Id, convertText, library.ConvertSolidArchives, includeArchives: false, cancellationToken);
        var pending = new List<BookFileInfo>();
        foreach (var candidate in candidates)
        {
            var wanted = candidate.ContentKind == BookContentKinds.Comic || candidate.Solid
                || (convertText && candidate.ContentKind == BookContentKinds.Text && candidate.MediaType == "application/pdf");
            if (!wanted)
            {
                continue;
            }
            var info = await books.GetFileInfoAsync(candidate.BookId, LibraryAccess.System, cancellationToken);
            if (info is not null && ConvertibleBooks.CanConvert(info) && !pdfPages.HasConverted(info))
            {
                pending.Add(info);
            }
        }
        return pending;
    }

    /// <summary>
    /// Queues the comic PDFs, EPUBs and solid archives of a library without a CBZ in the cache, as long as their sizes fit the pinned share of the
    /// converted cache (what is already pinned plus what is queued); the rest is counted as not pre-converted
    /// </summary>
    private async Task QueueAheadOfTimeAsync(Library library, CancellationToken cancellationToken)
    {
        var pending = await AheadOfTimeCandidatesAsync(library, cancellationToken);
        var (queued, skipped) = queue.AddAheadOfTime(library.Id, pending, scanProgress.Find(library.Id));
        if (queued > 0)
        {
            logger.LogInformation("Library {Library}: {Count} books queued for conversion to CBZ ahead of time", library.Name, queued);
        }
        if (skipped > 0)
        {
            logger.LogWarning("Library {Library}: {Count} books not pre-converted: the conversion cache is full (ConvertedCacheMaxBytes)", library.Name, skipped);
        }
    }

    /// <summary>Deletes pinned CBZs of books that are gone or changed (their budget share would otherwise stay taken)</summary>
    public async Task PruneAheadOfTimeAsync(CancellationToken cancellationToken)
    {
        var removed = 0;
        foreach (var name in caches.Converted.Names(static name => name.EndsWith(CacheFolders.PinnedSuffix, StringComparison.Ordinal)))
        {
            var dash = name.IndexOf('-', StringComparison.Ordinal);
            var info = dash > 0 ? await books.GetFileInfoAsync(name[..dash], LibraryAccess.System, cancellationToken) : null;
            if (info is null || info.Deleted || pdfPages.PinnedName(info) != name)
            {
                caches.Converted.Remove(name);
                removed++;
            }
        }
        if (removed > 0)
        {
            logger.LogInformation("Removed {Count} CBZs converted ahead of time of books that are gone or changed", removed);
        }
    }
}
