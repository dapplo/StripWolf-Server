namespace StripWolf.Server.Application.Conversion;

/// <summary>
/// The entry point for converting one book to CBZ: someone asks for a conversion or its state here. Which books are converted after a
/// scan is decided by <see cref="LibraryConversions"/>. The parts:
/// <list type="bullet">
/// <item><see cref="ConvertibleBooks"/>: which books can be converted</item>
/// <item><see cref="ConversionTargets"/>: whether a library stores the CBZs in its write folder; else they go into the cache</item>
/// <item><see cref="ConversionQueue"/>: what waits and runs, and what failed</item>
/// <item><see cref="ConversionWorker"/>: takes one conversion after the other from the queue; <see cref="ConversionRunner"/> does it,
/// <see cref="CbzWriter"/> writes the CBZ, <see cref="StoredCbzs"/> keeps those of the write folders</item>
/// <item><see cref="ConversionOverviews"/>: what the admin sees</item>
/// </list>
/// A reader who opened a PDF, or a client that asked for <c>?format=cbz</c>, gets a <b>cache conversion</b>: the CBZ goes to
/// <c>DataPath/cache/converted/{bookId}-{stamp}.cbz</c> (bounded LRU). Once it exists, the PDF's pages are served from it and the
/// book's rendered pages are dropped from the page cache.
/// </summary>
public sealed class ConversionService(
    PdfPages pdfPages,
    IBookRepository books,
    ILibraryRepository libraries,
    StripWolfOptions options,
    ConversionQueue queue)
{
    /// <summary>
    /// A reader opened a page of a solid archive that has no CBZ yet: queue its conversion into the cache (like opening a PDF), unless
    /// its library turned <c>convertSolidArchives</c> off. Never throws for a full queue (reading works without the CBZ).
    /// </summary>
    public async Task RequestForReaderAsync(BookFileInfo info, CancellationToken cancellationToken)
    {
        if (!ConvertibleBooks.IsSequential(info) || !ConvertibleBooks.CanConvert(info) || pdfPages.HasConverted(info))
        {
            return;
        }
        if (queue.IsQueuedOrFailed(info.Id))
        {
            return;
        }
        var library = await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken);
        if (library is null || (ConvertibleBooks.IsSolidArchive(info) && !library.ConvertSolidArchives))
        {
            return;
        }
        try
        {
            Request(info, ConversionPriority.Reading);
        }
        catch (ServiceException)
        {
            // the conversion queue is full: reading works without it
        }
    }

    /// <summary>The state of a book's conversion (cache or library)</summary>
    public ConversionStatus GetStatus(BookFileInfo info)
    {
        if (PdfPages.StoredFile(info) is { } stored)
        {
            return new ConversionStatus(info.Id, ConversionStates.Ready, info.PageCount, info.PageCount, new FileInfo(stored).Length);
        }
        if (!ConvertibleBooks.CanConvert(info))
        {
            // an archive that only its library converts (convertArchives) may wait for that
            return queue.StatusOf(info) ?? new ConversionStatus(info.Id, ConversionStates.Unsupported, 0, info.PageCount);
        }
        if (pdfPages.ConvertedFile(info) is { } file)
        {
            return new ConversionStatus(info.Id, ConversionStates.Ready, info.PageCount, info.PageCount, new FileInfo(file).Length);
        }
        return queue.StatusOf(info) ?? new ConversionStatus(info.Id, ConversionStates.None, 0, info.PageCount);
    }

    /// <summary>
    /// Starts the cache conversion of a book (or moves a waiting one up to <paramref name="priority"/>) and returns its state.
    /// A failure is remembered for ten minutes; an explicit request (<see cref="ConversionPriority.Requested"/>) retries it.
    /// </summary>
    /// <exception cref="ServiceException">503 when too many conversions are waiting.</exception>
    public ConversionStatus Request(BookFileInfo info, ConversionPriority priority) => Request(info, priority, ConversionKinds.OnDemand);

    /// <summary><see cref="Request(BookFileInfo, ConversionPriority)"/>, also for a conversion ahead of time</summary>
    /// <param name="kind">On demand, or ahead of time (its CBZ is pinned when it fits)</param>
    /// <param name="raisedLimits">PDF pages are rendered with <see cref="PdfLimits.Raised"/></param>
    internal ConversionStatus Request(BookFileInfo info, ConversionPriority priority, string kind, bool raisedLimits = false)
    {
        if (ConvertibleBooks.CanConvert(info) && pdfPages.ConvertedFile(info) is null)
        {
            queue.AddForCache(info, priority, kind, raisedLimits);
        }
        return GetStatus(info);
    }

    /// <summary>
    /// "Convert now" and "retry" of the admin view: forgets an earlier failure and puts the book at the front, as a library conversion
    /// when its library converts to CBZ, else into the cache (pinned when it fits the ahead-of-time share). Null when the book is
    /// unknown.
    /// </summary>
    public Task<ConversionStatus?> ConvertNowAsync(string bookId, CancellationToken cancellationToken) => ConvertNowAsync(bookId, false, cancellationToken);

    /// <summary>
    /// <see cref="ConvertNowAsync(string, CancellationToken)"/>; with <paramref name="raisedLimits"/> ("Try anyway" of a conversion that
    /// failed on a PDF limit) the book's PDF pages are rendered with <see cref="PdfLimits.Raised"/> this once
    /// </summary>
    public async Task<ConversionStatus?> ConvertNowAsync(string bookId, bool raisedLimits, CancellationToken cancellationToken)
    {
        var info = await books.GetFileInfoAsync(bookId, LibraryAccess.System, cancellationToken);
        if (info is null || info.Deleted)
        {
            return null;
        }
        if (queue.FailureOf(bookId) is { Kind: ConversionKinds.Smaller } failed)
        {
            queue.AddSmaller(info, failed.PageSize);
            return GetStatus(info);
        }
        queue.ForgetFailures(bookId);
        var library = await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken);
        if (!ConvertibleBooks.CanConvert(info) && !(library is not null && ConvertibleBooks.IsWantedBy(library, info)))
        {
            return GetStatus(info);
        }
        if (library is { ConvertToCbz: true } && (library.ConvertSolidArchives || !ConvertibleBooks.IsSolidArchive(info)) && ConversionTargets.StoresCbzs(library))
        {
            queue.AddRequestedForLibrary(info, raisedLimits);
            return GetStatus(info);
        }
        return Request(info, ConversionPriority.Requested, options.ConvertOnScan ? ConversionKinds.AheadOfTime : ConversionKinds.OnDemand, raisedLimits);
    }
}
