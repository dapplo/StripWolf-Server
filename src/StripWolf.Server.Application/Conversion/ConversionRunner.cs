namespace StripWolf.Server.Application.Conversion;

/// <summary>
/// Does one conversion of the <see cref="ConversionQueue"/>: checks that it is still needed, has the CBZ written (<see cref="CbzWriter"/>) and
/// puts it where it belongs, into the converted cache or the library's write folder (<see cref="StoredCbzs"/>). Notes in the job what was
/// converted, for the history.
/// </summary>
public sealed class ConversionRunner(
    IComicFiles comicFiles,
    PdfPages pdfPages,
    CacheFolders caches,
    IBookRepository books,
    ILibraryRepository libraries,
    IConversionRepository conversions,
    IUploadRepository uploads,
    StripWolfOptions options,
    ConversionService conversion,
    ConversionQueue queue,
    ConversionTargets targets,
    CbzWriter writer,
    StoredCbzs stored,
    ILogger<ConversionRunner> logger)
{
    /// <summary>A smaller copy with the same resolution must have at most this share of the original's size, or it is not kept (a little more than a
    /// trial may promise: it tries only a few pages)</summary>
    private const double SmallerShare = 0.9;

    /// <summary>Does the conversion; false when there was nothing to do</summary>
    internal Task<bool> RunAsync(QueuedConversion job, CancellationToken cancellationToken) => job.Kind switch
    {
        ConversionKinds.Library => RunLibraryJobAsync(job, cancellationToken),
        ConversionKinds.Smaller => RunSmallerJobAsync(job, cancellationToken),
        _ => RunCacheJobAsync(job, cancellationToken),
    };

    /// <summary>Converts into the cache; false when there was nothing to do (converted meanwhile, or not pre-converted: the cache is full)</summary>
    private async Task<bool> RunCacheJobAsync(QueuedConversion job, CancellationToken cancellationToken)
    {
        var book = await ResolveAsync(job.BookId, cancellationToken);
        job.Describe(book.Info);
        if (!ConvertibleBooks.CanConvert(book.Info) || pdfPages.HasConverted(book.Info))
        {
            return false;
        }
        var temp = caches.Converted.NewTempPath();
        try
        {
            await writer.WriteAsync(book, temp, job, cancellationToken);
            job.Bytes = new FileInfo(temp).Length;
            // Older CBZs of this book (an earlier state of its file) go
            caches.Converted.RemoveByPrefix(book.Info.Id + "-");
            var pinned = job.Kind == ConversionKinds.AheadOfTime && caches.Converted.TryCommitPinned(pdfPages.PinnedName(book.Info), temp, caches.PinnedBudget);
            if (!pinned)
            {
                if (job.Kind == ConversionKinds.AheadOfTime && job.Priority > ConversionPriority.Reading)
                {
                    // nobody waits for it: keep the cache as it is and convert on first use
                    queue.NoteNotPreConverted(book.Info.Id, job.LibraryId);
                    logger.LogInformation("Book {BookId} not pre-converted: the conversion cache is full", book.Info.Id);
                    return false;
                }
                if (!caches.Converted.Commit(pdfPages.ConvertedName(book.Info), temp))
                {
                    throw new IOException("The CBZ is larger than the whole conversion cache (ConvertedCacheMaxBytes)");
                }
            }
            queue.NotePreConverted(book.Info.Id);
            job.Destination = pinned ? ConversionDestinations.CachePinned : ConversionDestinations.Cache;
            // The pages now come from the CBZ
            caches.Pages.RemoveByPrefix(book.Info.Id + "-");
            logger.LogInformation("Book {BookId} converted to CBZ ({Pages} pages{Pinned})", book.Info.Id, book.Info.PageCount, pinned ? ", ahead of time" : "");
            return true;
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>
    /// Converts into the library's write folder; false when there was nothing to do (converted meanwhile, or not wanted any more), or
    /// when the library stores nothing now: then the book is queued for the cache
    /// </summary>
    private async Task<bool> RunLibraryJobAsync(QueuedConversion job, CancellationToken cancellationToken)
    {
        var book = await ResolveAsync(job.BookId, cancellationToken);
        job.Describe(book.Info);
        var source = await libraries.GetAsync(book.Info.LibraryId, LibraryAccess.All, cancellationToken) ?? throw new IOException("The library is gone");
        if (!source.ConvertToCbz || !ConvertibleBooks.CanConvert(book.Info)
            || (book.Info.ContentKind == BookContentKinds.Text && !(source.ConvertTextBooks && PdfPages.IsPdf(book.Info)))
            || (ConvertibleBooks.IsSolidArchive(book.Info) && !source.ConvertSolidArchives))
        {
            return false;
        }
        if (!ConversionTargets.StoresCbzs(source))
        {
            // the write folder went away (or the library became read-only) after the job was queued: convert into the cache instead,
            // as after a scan
            targets.NoteProblem(source, targets.ProblemText(source));
            if (options.ConvertOnScan)
            {
                conversion.Request(book.Info, ConversionPriority.AheadOfTime, ConversionKinds.AheadOfTime);
                queue.CountInPlaceOf(job, book.Info.Id);
            }
            return false;
        }
        var stamp = await conversions.GetStampAsync(book.Info.Id, cancellationToken) ?? throw new IOException("The book is gone");
        var previous = await conversions.GetStoredAsync(book.Info.Id, cancellationToken);
        if (previous?.Stamp == stamp && File.Exists(previous.File))
        {
            return false;
        }
        if (await uploads.FindLiveReplacementAsync(book.Info.Id, cancellationToken) is not null)
        {
            logger.LogInformation("Book {BookId} is superseded by an upload; it is not converted", book.Info.Id);
            return false;
        }
        return await stored.StoreAsync(job, book, source, stamp, previous, async temp =>
        {
            if (pdfPages.ConvertedFile(book.Info) is { } cached)
            {
                File.Copy(cached, temp);
                comicFiles.ForgetCachedFile(cached);
            }
            else
            {
                await writer.WriteAsync(book, temp, job, cancellationToken);
            }
        }, cancellationToken);
    }

    /// <summary>Makes the smaller copy of a book; false when there is one already</summary>
    private async Task<bool> RunSmallerJobAsync(QueuedConversion job, CancellationToken cancellationToken)
    {
        var book = await ResolveAsync(job.BookId, cancellationToken);
        job.Describe(book.Info);
        var library = await libraries.GetAsync(book.Info.LibraryId, LibraryAccess.All, cancellationToken) ?? throw new IOException("The library is gone");
        if (!ConvertibleBooks.CanMakeSmaller(book.Info) || !ConversionTargets.StoresCbzs(library))
        {
            throw new IOException("No smaller copy can be made: it needs an archive in a library with a write folder");
        }
        var stamp = await conversions.GetStampAsync(book.Info.Id, cancellationToken) ?? throw new IOException("The book is gone");
        var previous = await conversions.GetStoredAsync(book.Info.Id, cancellationToken);
        if (previous is { Smaller: true } && previous.Stamp == stamp && File.Exists(previous.File))
        {
            return false;
        }
        return await stored.StoreAsync(job, book, library, stamp, previous, async temp =>
        {
            await writer.WriteAsync(book, temp, job, cancellationToken);
            // with less resolution the pages are also lighter to show, whatever the file saves
            if (new FileInfo(temp).Length > book.Info.FileSize * (job.PageSize == SmallerPages.Same ? SmallerShare : 1))
            {
                throw new InvalidDataException("The copy would hardly be smaller than the original");
            }
        }, cancellationToken);
    }

    private async Task<ReadableBook> ResolveAsync(string bookId, CancellationToken cancellationToken)
    {
        var info = await books.GetFileInfoAsync(bookId, LibraryAccess.System, cancellationToken) ?? throw new IOException("The book is gone");
        var library = await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken) ?? throw new IOException("The library is gone");
        var path = LibraryRoots.ResolveBookPath(info.Url, library);
        if (path is null || !File.Exists(path))
        {
            throw new IOException("The book file is missing");
        }
        return new ReadableBook(info, path);
    }
}
