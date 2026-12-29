namespace StripWolf.Server.Application.Conversion;

/// <summary>What there is to say about a book's smaller copy (the contract's <c>SmallerCopyStates</c>)</summary>
public enum SmallerCopyState
{
    None,
    Available,
    Trying,
    Queued,
    Running,
    Ready,
    Failed,
}

/// <summary>A book's smaller copy</summary>
/// <param name="SmallerBytes">The size of the copy, 0 until it is made</param>
/// <param name="CanDeleteOriginal">The server may delete the original (it lies in the write folder or a writable library)</param>
public sealed record SmallerCopyStatus(SmallerCopyState State, long OriginalBytes, long SmallerBytes = 0, int PagesDone = 0, int PagesTotal = 0,
    bool CanDeleteOriginal = false, string? Error = null)
{
    /// <summary>The copies to choose from after a trial, the recommended one first; null before it, empty when none is worth it</summary>
    public IReadOnlyList<SmallerTrialResult>? Choices { get; init; }

    /// <summary>The page the trial's samples show</summary>
    public int SamplePage { get; init; }
}

/// <summary>
/// "Make smaller" of a book whose pages take far more bytes than anyone can see (docs/architecture.md, "Smaller copies"): offers a
/// smaller copy, tries out what it would be like (<see cref="SmallerCopyTrials"/>), has it made (<see cref="ConversionService.RequestSmaller"/>), and afterwards goes back to the original or deletes it,
/// when the copy takes its place. The original is never touched before that.
/// </summary>
public sealed class SmallerCopyService(
    IBookRepository books,
    ILibraryRepository libraries,
    IConversionRepository conversions,
    IUploadRepository uploads,
    ConversionService conversion,
    OriginalsService originals,
    SmallerCopyTrials trials,
    PageReader reader,
    FileRechecks rechecks,
    TaskQueue queue,
    ArchiveCache archives,
    CacheFolders caches,
    ILogger<SmallerCopyService> logger)
{
    /// <summary>Only a book larger than this is offered to be made smaller … (tests lower the limits)</summary>
    internal long LargeBookBytes { get; set; } = 300L * 1024 * 1024;

    /// <summary>… whose pages take more than this on average</summary>
    internal long LargePageBytes { get; set; } = 2 * 1024 * 1024;

    /// <summary>What a JPEG page of a smaller copy is expected to take per pixel (measured on scans of comics: 0.26 to 0.28) …</summary>
    private const double JpegBytesPerPixel = 0.28;

    /// <summary>… and a PNG page, which is mostly line art and screentones in 16 greys (measured on manga: 0.18 to 0.25)</summary>
    private const double PngBytesPerPixel = 0.22;

    /// <summary>
    /// A book is offered a copy when one of the same resolution probably takes at most this share of the original: most large books are
    /// simply good scans, and their pages should say nothing …
    /// </summary>
    private const double OfferedShare = 0.6;

    /// <summary>
    /// … and after a trial everything up to this share is a choice: whoever asked sees the size and decides. Also the limit of the offer
    /// for less resolution, whose pages are lighter to show too.
    /// </summary>
    private const double WorthwhileShare = 0.8;

    /// <summary>Either has to save at least this much</summary>
    internal long WorthwhileBytes { get; set; } = 20 * 1024 * 1024;

    /// <exception cref="ServiceException">404 when the book is unknown.</exception>
    public async Task<SmallerCopyStatus> GetAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken)
    {
        var info = await books.GetFileInfoAsync(bookId, access, cancellationToken) ?? throw ServiceException.NotFound();
        return await StatusAsync(info, cancellationToken);
    }

    private async Task<SmallerCopyStatus> StatusAsync(BookFileInfo info, CancellationToken cancellationToken)
    {
        var none = new SmallerCopyStatus(SmallerCopyState.None, info.FileSize, PagesTotal: info.PageCount);
        if (!ConversionService.CanMakeSmaller(info) || await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken) is not { Unavailable: false } library
            || LibraryRoots.WriteFolder(library) is not { } write || !Directory.Exists(write))
        {
            return none;
        }
        var canDelete = LibraryFiles.CanDelete(library, info.Url);
        if (info.Smaller && PdfPages.StoredFile(info) is { } copy)
        {
            return new SmallerCopyStatus(SmallerCopyState.Ready, info.FileSize, new FileInfo(copy).Length, info.PageCount, info.PageCount, canDelete);
        }
        var trial = trials.Find(info);
        var trying = trial is { Results: null, Error: null };
        // tried out again after a copy failed: the trial is what goes on now
        if (conversion.SmallerJob(info) is { } job && !(trying && job.State == ConversionService.StateFailed))
        {
            var state = job.State switch
            {
                ConversionService.StateRunning => SmallerCopyState.Running,
                ConversionService.StateFailed => SmallerCopyState.Failed,
                _ => SmallerCopyState.Queued,
            };
            return new SmallerCopyStatus(state, info.FileSize, 0, job.PagesDone, job.PagesTotal, canDelete, job.Error)
            {
                Choices = state == SmallerCopyState.Failed ? Choices(info, trial) : null,
                SamplePage = trial?.SamplePage ?? 0,
            };
        }
        // a book hidden by its replacement is not converted either
        if (info.FileSize < LargeBookBytes || info.FileSize / Math.Max(1, info.PageCount) < LargePageBytes
            || !LooksWorthwhile(info, await books.GetPageInfosAsync(info.Id, LibraryAccess.System, cancellationToken) ?? [])
            || await uploads.FindLiveReplacementAsync(info.Id, cancellationToken) is not null)
        {
            return none;
        }
        var offer = none with { CanDeleteOriginal = canDelete };
        return trial switch
        {
            null => offer with { State = SmallerCopyState.Available },
            { Error: { } error } => offer with { State = SmallerCopyState.Failed, Error = error },
            { Results: null } => offer with { State = SmallerCopyState.Trying, PagesDone = trial.Done, PagesTotal = trial.Total },
            _ => offer with { State = SmallerCopyState.Available, Choices = Choices(info, trial), SamplePage = trial.SamplePage },
        };
    }

    /// <summary>
    /// The copies that are worth it, the recommended one first; null without a trial's results. Less resolution also takes the load off
    /// the browser and the app, so it is the first choice where pages are that large.
    /// </summary>
    private List<SmallerTrialResult>? Choices(BookFileInfo info, SmallerTrial? trial) => trial?.Results?.Where(result =>
        IsWorthwhile(info.FileSize, result.Bytes, WorthwhileShare)).ToList();

    private bool IsWorthwhile(long original, long smaller, double share) =>
        smaller <= original * share && original - smaller >= WorthwhileBytes;

    /// <summary>
    /// Whether a trial is likely to find something, by the analysed sizes of the pages alone: this is asked for every book page an
    /// admin opens, and most large books are simply good scans
    /// </summary>
    internal bool LooksWorthwhile(BookFileInfo info, IReadOnlyList<BookPageInfo> pages)
    {
        double same = 0;
        double reduced = 0;
        var canShrink = false;
        foreach (var page in pages)
        {
            if (page is not { MediaType: "image/jpeg" or "image/png", Width: { } width, Height: { } height, FileSize: { } size })
            {
                continue;
            }
            var jpeg = page.MediaType == "image/jpeg";
            var perPixel = jpeg ? JpegBytesPerPixel : PngBytesPerPixel;
            same += Math.Max(0, size - ((double)width * height * perPixel));
            var (newWidth, newHeight) = SmallerPageSize.Of(width, height, SmallerPages.Reduced) is { } smaller ? smaller : (width, height);
            canShrink |= newWidth < width;
            reduced += Math.Max(0, size - ((double)newWidth * newHeight * perPixel));
        }
        return IsWorthwhile(info.FileSize, info.FileSize - (long)same, OfferedShare) || (canShrink && IsWorthwhile(info.FileSize, info.FileSize - (long)reduced, WorthwhileShare));
    }

    /// <summary>Tries out a few pages in the background to find out what a smaller copy would be like (<see cref="SmallerCopyTrials"/>)</summary>
    /// <exception cref="ServiceException">404 when the book or its file is unknown, 409 when no smaller copy is offered.</exception>
    public async Task<SmallerCopyStatus> TryAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken)
    {
        var book = await reader.ResolveAsync(bookId, access, cancellationToken);
        var status = await StatusAsync(book.Info, cancellationToken);
        if (status.State == SmallerCopyState.None)
        {
            throw NotOffered();
        }
        if (status.State is SmallerCopyState.Available or SmallerCopyState.Failed)
        {
            trials.Start(book, await books.GetPageInfosAsync(bookId, LibraryAccess.System, cancellationToken) ?? []);
        }
        return await StatusAsync(book.Info, cancellationToken);
    }

    /// <summary>
    /// A page tried out as it would be in the copy, opened for reading (the caller disposes it); null when it was not tried out or the
    /// trial is gone
    /// </summary>
    /// <param name="number">The page of the book, null for the one to show first</param>
    /// <exception cref="ServiceException">404 when the book is unknown.</exception>
    public async Task<(Stream Image, string MediaType)?> SampleAsync(string bookId, SmallerPages pages, int? number, LibraryAccess access, CancellationToken cancellationToken)
    {
        var info = await books.GetFileInfoAsync(bookId, access, cancellationToken) ?? throw ServiceException.NotFound();
        if (trials.Find(info) is not { Results: { } results } trial
            || results.FirstOrDefault(result => result.Pages == pages)?.Samples.FirstOrDefault(page => page.Number == (number ?? trial.SamplePage)) is not { } sample)
        {
            return null;
        }
        try
        {
            return (new FileStream(sample.File, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan), sample.MediaType);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null; // another trial took its place just now
        }
    }

    private static ServiceException NotOffered() =>
        new(ServiceError.Conflict, "No smaller copy can be made: the book is not oversized, is no archive, or its library has no write folder");

    /// <summary>Has the smaller copy made, ahead of all background work</summary>
    /// <param name="pages">How large its pages are</param>
    /// <exception cref="ServiceException">404 when the book is unknown, 409 when no smaller copy is offered.</exception>
    public async Task<SmallerCopyStatus> StartAsync(string bookId, SmallerPages pages, LibraryAccess access, CancellationToken cancellationToken)
    {
        var info = await books.GetFileInfoAsync(bookId, access, cancellationToken) ?? throw ServiceException.NotFound();
        var status = await StatusAsync(info, cancellationToken);
        if (status.State == SmallerCopyState.None)
        {
            throw NotOffered();
        }
        if (status.State is SmallerCopyState.Available or SmallerCopyState.Failed)
        {
            conversion.RequestSmaller(info, pages);
        }
        return await StatusAsync(info, cancellationToken);
    }

    /// <summary>
    /// Back to the original: deletes the smaller copy, or takes it off the queue. A library that converts this kind of book makes its
    /// ordinary CBZ again.
    /// </summary>
    /// <exception cref="ServiceException">404 when the book is unknown, 409 while the copy is made or when it cannot be deleted.</exception>
    public async Task<SmallerCopyStatus> DiscardAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken)
    {
        var info = await books.GetFileInfoAsync(bookId, access, cancellationToken) ?? throw ServiceException.NotFound();
        if (!conversion.CancelSmaller(bookId))
        {
            throw new ServiceException(ServiceError.Conflict, "The smaller copy is being made right now");
        }
        if (await conversions.GetStoredAsync(bookId, cancellationToken) is { Smaller: true } stored)
        {
            if (!OriginalIsThere(info))
            {
                throw new ServiceException(ServiceError.Conflict, "The original is not there any more");
            }
            var library = await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken) ?? throw ServiceException.NotFound();
            // forgotten first: a page asked for meanwhile comes from the original
            await conversions.ClearAsync(bookId, CancellationToken.None);
            OriginalsService.Delete(library, stored.File);
            archives.Invalidate(stored.File);
            caches.Pages.RemoveByPrefix(bookId + "-");
            queue.Enqueue(new ConvertLibraryTask(info.LibraryId));
            logger.LogInformation("Book {BookId}: back to the original, its smaller copy is deleted", bookId);
        }
        return await GetAsync(bookId, access, cancellationToken);
    }

    /// <summary>
    /// Deletes the original for good; the smaller copy takes its place and stays the same book. When
    /// only the last part fails, the next scan finishes it.
    /// </summary>
    /// <exception cref="ServiceException">404 when the book is unknown, 409 without a current smaller copy or when the server may not
    /// delete the original.</exception>
    public async Task KeepAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken)
    {
        var info = await books.GetFileInfoAsync(bookId, access, cancellationToken) ?? throw ServiceException.NotFound();
        var library = await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken) ?? throw ServiceException.NotFound();
        if (!info.Smaller || PdfPages.StoredFile(info) is not { } copy)
        {
            throw new ServiceException(ServiceError.Conflict, "The book has no smaller copy");
        }
        if (!LibraryFiles.CanDelete(library, info.Url))
        {
            throw new ServiceException(ServiceError.Conflict, "The server only reads this library: delete the original by hand, the next scan puts the smaller copy in its place");
        }
        await originals.ReplaceAsync(library, info, copy, cancellationToken);
        if (await books.GetFileInfoAsync(bookId, LibraryAccess.System, CancellationToken.None) is { } moved)
        {
            rechecks.CheckNow(moved);
        }
    }

    private static bool OriginalIsThere(BookFileInfo info) => File.Exists(info.Url);
}
