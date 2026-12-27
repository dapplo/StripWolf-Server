namespace StripWolf.Server.Application.Conversion;

/// <summary>What there is to say about a book's smaller copy (the contract's <c>SmallerCopyStates</c>)</summary>
public enum SmallerCopyState
{
    None,
    Available,
    Queued,
    Running,
    Ready,
    Failed,
}

/// <summary>A book's smaller copy</summary>
/// <param name="SmallerBytes">The size of the copy; an estimate until it is made, 0 when none is offered</param>
/// <param name="CanDeleteOriginal">The server may delete the original (it lies in the write folder or a writable library)</param>
public sealed record SmallerCopyStatus(SmallerCopyState State, long OriginalBytes, long SmallerBytes = 0, int PagesDone = 0, int PagesTotal = 0,
    bool CanDeleteOriginal = false, string? Error = null);

/// <summary>
/// "Make smaller" of a book whose pages take far more bytes than anyone can see (docs/architecture.md, "Smaller copies"): offers a
/// smaller copy, has it made (<see cref="ConversionService.RequestSmaller"/>), and afterwards goes back to the original or deletes it,
/// when the copy takes its place. The original is never touched before that.
/// </summary>
public sealed class SmallerCopyService(
    IComicFiles comicFiles,
    IBookRepository books,
    ILibraryRepository libraries,
    IConversionRepository conversions,
    IUploadRepository uploads,
    ConversionService conversion,
    LibraryScanner scanner,
    FileRechecks rechecks,
    TaskQueue queue,
    ArchiveCache archives,
    CacheFolders caches,
    ILogger<SmallerCopyService> logger)
{
    /// <summary>What a JPEG page of a smaller copy is expected to take per pixel (measured on scans of comics: 0.26 to 0.28)</summary>
    private const double BytesPerPixel = 0.28;

    /// <summary>A smaller copy is offered when it is expected to take at most this share of the original …</summary>
    private const double WorthwhileShare = 0.6;

    /// <summary>… and to save at least this much (tests lower it)</summary>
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
        var estimate = Estimate(info, await books.GetPageInfosAsync(info.Id, LibraryAccess.System, cancellationToken) ?? []);
        if (conversion.SmallerJob(info) is { } job)
        {
            return new SmallerCopyStatus(job.State switch
            {
                ConversionService.StateRunning => SmallerCopyState.Running,
                ConversionService.StateFailed => SmallerCopyState.Failed,
                _ => SmallerCopyState.Queued,
            }, info.FileSize, estimate, job.PagesDone, job.PagesTotal, canDelete, job.Error);
        }
        // a book hidden by its replacement is not converted either
        return estimate <= info.FileSize * WorthwhileShare && info.FileSize - estimate >= WorthwhileBytes
            && await uploads.FindLiveReplacementAsync(info.Id, cancellationToken) is null
            ? none with { State = SmallerCopyState.Available, SmallerBytes = estimate, CanDeleteOriginal = canDelete }
            : none;
    }

    /// <summary>The expected size of the smaller copy: what its JPEG pages save at <see cref="BytesPerPixel"/>; other pages stay as they are</summary>
    internal static long Estimate(BookFileInfo info, IReadOnlyList<BookPageInfo> pages)
    {
        double saved = 0;
        foreach (var page in pages)
        {
            if (page is { MediaType: "image/jpeg", Width: { } width, Height: { } height, FileSize: { } size })
            {
                saved += Math.Max(0, size - ((double)width * height * BytesPerPixel));
            }
        }
        return Math.Max(0, info.FileSize - (long)saved);
    }

    /// <summary>Has the smaller copy made, ahead of all background work</summary>
    /// <exception cref="ServiceException">404 when the book is unknown, 409 when no smaller copy is offered.</exception>
    public async Task<SmallerCopyStatus> StartAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken)
    {
        var info = await books.GetFileInfoAsync(bookId, access, cancellationToken) ?? throw ServiceException.NotFound();
        var status = await StatusAsync(info, cancellationToken);
        if (status.State == SmallerCopyState.None)
        {
            throw new ServiceException(ServiceError.Conflict, "No smaller copy can be made: the book is not oversized, is no archive, or its library has no write folder");
        }
        if (status.State is SmallerCopyState.Available or SmallerCopyState.Failed)
        {
            conversion.RequestSmaller(info);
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
            Delete(library, stored.File);
            archives.Invalidate(stored.File);
            caches.Pages.RemoveByPrefix(bookId + "-");
            queue.Enqueue(new ConvertLibraryTask(info.LibraryId));
            logger.LogInformation("Book {BookId}: back to the original, its smaller copy is deleted", bookId);
        }
        return await GetAsync(bookId, access, cancellationToken);
    }

    /// <summary>
    /// Deletes the original for good; the smaller copy takes its place in the library's write folder and stays the same book. When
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
        if (OriginalIsThere(info))
        {
            // the last look before the only other copy goes
            if (!IsComplete(copy, info.PageCount))
            {
                throw new ServiceException(ServiceError.Conflict, "The smaller copy cannot be read: go back to the original");
            }
            Delete(library, info.Url);
            archives.Invalidate(info.Url);
        }
        logger.LogInformation("Book {BookId}: its original {File} is deleted, the smaller copy stays", bookId, info.Url);
        // not cancelled with the request: the original is gone
        if (!await scanner.PlaceSmallerCopyAsync(library, new SmallerCopy(bookId, info.Url, copy, Current: true, info.Deleted), CancellationToken.None))
        {
            throw new ServiceException(ServiceError.Conflict, "The original is deleted, but the smaller copy could not be moved to its place yet; the next scan does it");
        }
        if (await books.GetFileInfoAsync(bookId, LibraryAccess.System, CancellationToken.None) is { } moved)
        {
            rechecks.CheckNow(moved);
        }
    }

    /// <summary>The copy is a readable CBZ with an entry for every page</summary>
    private bool IsComplete(string copy, int pages)
    {
        try
        {
            using var archive = comicFiles.Open(copy, null, BookFormat.Cbz);
            var names = archive.Entries.Where(entry => entry.Size > 0).Select(entry => Path.GetFileNameWithoutExtension(entry.Name)).ToHashSet(StringComparer.Ordinal);
            return Enumerable.Range(1, pages).All(number => names.Contains(Path.GetFileNameWithoutExtension(ConversionService.PageEntryName(number, ""))));
        }
        catch (Exception exception) when (exception is ArchiveException or InvalidDataException or IOException)
        {
            logger.LogWarning("The smaller copy {File} cannot be read: {Reason}", copy, exception.Message);
            return false;
        }
    }

    private static bool OriginalIsThere(BookFileInfo info) => File.Exists(info.Url);

    private static void Delete(Library library, string file)
    {
        try
        {
            if (File.Exists(file))
            {
                LibraryFiles.Delete(library, file);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ServiceException(ServiceError.Conflict, "The file cannot be deleted: " + exception.Message);
        }
    }
}
