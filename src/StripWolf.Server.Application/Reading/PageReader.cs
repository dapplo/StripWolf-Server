namespace StripWolf.Server.Application.Reading;

/// <summary>A book that can be read: its stored details and the verified path of its file</summary>
public sealed record ReadableBook(BookFileInfo Info, string Path);

/// <summary>
/// Finds and reads the pages of a book (archive entries, comic EPUB entries, PDF pages through <see cref="PdfPages"/>) for the
/// page endpoints and the background work (barcodes, OCR). A solid archive's page comes from its converted CBZ when there is one.
/// </summary>
public sealed class PageReader(
    IBookRepository books,
    ILibraryRepository libraries,
    ArchiveCache archives,
    IImageProcessor images,
    PdfPages pdfPages,
    ILogger<PageReader> logger)
{
    /// <summary>
    /// The page (1-based) of an accessible, READY book, or the error answer (404 as <see cref="ResolveAsync"/> or when the book is not
    /// READY, 400 for a page number that does not exist, as Komga) returned, not thrown: the browser asks for pages and page
    /// thumbnails of books that are not analyzed yet routinely
    /// </summary>
    public async Task<(ReadableBook? Book, BookPageInfo? Page, ServiceException? Error)> FindPageAsync(string bookId, int number, LibraryAccess access, CancellationToken cancellationToken)
    {
        var info = await books.GetFileInfoAsync(bookId, access, cancellationToken);
        if (info is null || await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken) is not { } library)
        {
            return (null, null, ServiceException.NotFound());
        }
        if (info.MediaStatus != "READY")
        {
            return (null, null, ServiceException.NotFound("Book analysis failed"));
        }
        var path = LibraryRoots.ResolveBookPath(info.Url, library);
        if (path is null || !File.Exists(path))
        {
            return (null, null, ServiceException.NotFound("File not found, it may have moved"));
        }
        var pages = await books.GetPageInfosAsync(info.Id, access, cancellationToken);
        if (pages is null)
        {
            return (null, null, ServiceException.NotFound());
        }
        if (number < 1 || number > pages.Count)
        {
            return (null, null, ServiceException.BadRequest("Page number does not exist"));
        }
        return (new ReadableBook(info, path), pages[number - 1], null);
    }

    /// <summary>The accessible book and its file path re-checked against the library root (404 otherwise)</summary>
    public async Task<ReadableBook> ResolveAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken)
    {
        var info = await books.GetFileInfoAsync(bookId, access, cancellationToken) ?? throw ServiceException.NotFound();
        var library = await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken) ?? throw ServiceException.NotFound();
        var path = LibraryRoots.ResolveBookPath(info.Url, library);
        if (path is null || !File.Exists(path))
        {
            throw ServiceException.NotFound("File not found, it may have moved");
        }
        return new ReadableBook(info, path);
    }

    /// <summary>A PDF page as JPEG (the reader's priority); 404 when it cannot be rendered, 503 when the renderer is overloaded</summary>
    public async Task<PageContent> GetPdfPageAsync(ReadableBook book, BookPageInfo page, CancellationToken cancellationToken)
    {
        try
        {
            return await pdfPages.GetAsync(book, page.Number, PdfPriority.Interactive, cancellationToken);
        }
        catch (PdfBusyException)
        {
            throw new ServiceException(ServiceError.ServiceUnavailable, "The PDF renderer is busy, try again");
        }
        catch (Exception exception) when (exception is PdfException or InvalidDataException or ImageTooLargeException or FileNotFoundException)
        {
            logger.LogWarning("Page {Page} of PDF {BookId} could not be rendered: {Reason}", page.Number, book.Info.Id, exception.Message);
            throw ServiceException.NotFound("The page could not be rendered");
        }
    }

    /// <summary>
    /// The bytes of a page of an archive or comic EPUB in a pooled buffer (positioned at the start; the caller disposes it), for
    /// background work (barcodes); a solid archive's page comes from its converted CBZ when there is one. 404 <see cref="ServiceException"/>
    /// when it cannot be read.
    /// </summary>
    public Task<PooledBufferStream> ReadPageAsync(ReadableBook book, BookPageInfo page, CancellationToken cancellationToken) =>
        ReadEntryAsync(book, page, cancellationToken);

    /// <summary>The page's bytes in a pooled buffer (positioned at the start; the caller disposes it)</summary>
    public async Task<PooledBufferStream> ReadEntryAsync(ReadableBook book, BookPageInfo page, CancellationToken cancellationToken)
    {
        try
        {
            var (lease, entry) = await OpenPageAsync(book, page, cancellationToken);
            using var _ = lease;
            if (entry.Size > images.MaxSourceBytes)
            {
                throw ServiceException.NotFound("The page is too large to convert");
            }
            await using var source = lease.Archive.OpenEntry(entry);
            return await PooledBufferStream.CopyFromAsync(source, images.MaxSourceBytes,
                () => new InvalidDataException("The entry is larger than the limit"), cancellationToken);
        }
        catch (Exception exception) when (exception is ArchiveException or InvalidDataException or NotSupportedException)
        {
            logger.LogWarning("Page {Page} of book {BookId} could not be read: {Reason}", page.Number, book.Info.Id, exception.Message);
            throw ServiceException.NotFound("Book analysis failed");
        }
    }

    /// <summary>
    /// The archive and entry a page is read from: for a solid archive its converted CBZ when that is in the cache (same bytes, no
    /// decompressing of the pages before it), else the book's own file. The caller disposes the lease.
    /// </summary>
    public async Task<(ArchiveLease Lease, ComicArchiveEntry Entry)> OpenPageAsync(ReadableBook book, BookPageInfo page, CancellationToken cancellationToken)
    {
        if (ConversionService.IsSequential(book.Info) && pdfPages.ConvertedFile(book.Info) is { } cbz)
        {
            try
            {
                var file = new FileInfo(cbz);
                var converted = await archives.AcquireAsync(cbz, file.Length, file.LastWriteTimeUtc, BookFormat.Cbz, cancellationToken);
                if (converted.Archive.FindEntry(ConversionService.PageEntryName(page.Number, page.MediaType)) is { } convertedEntry)
                {
                    return (converted, convertedEntry);
                }
                converted.Dispose();
            }
            catch (Exception exception) when (exception is ArchiveException or InvalidDataException or IOException)
            {
                logger.LogWarning("The converted CBZ of book {BookId} is unreadable, it is dropped: {Reason}", book.Info.Id, exception.Message);
                pdfPages.DropConverted(book.Info);
            }
        }
        var lease = await archives.AcquireAsync(book.Path, book.Info.FileSize, book.Info.FileLastModified, FormatOf(book.Info), cancellationToken);
        if (lease.Archive.FindEntry(page.FileName) is { } entry)
        {
            return (lease, entry);
        }
        lease.Dispose();
        throw ServiceException.NotFound("Book analysis failed");
    }

    public static BookFormat? FormatOf(BookFileInfo info) => BookFormats.FromMediaType(info.MediaType);

}
