namespace StripWolf.Server.Application.Reading;

/// <summary>A book that can be read: its stored details and the verified path of its file</summary>
/// <param name="Original">The pages come from the book's own file although it has a smaller copy (<see cref="FromOriginal"/>)</param>
public sealed record ReadableBook(BookFileInfo Info, string Path, bool Original = false)
{
    /// <summary>
    /// The same book read from its own file instead of its smaller copy (docs/architecture.md, "Smaller copies"), to compare the two;
    /// the book as it is when it has none
    /// </summary>
    public ReadableBook FromOriginal() => Info.Smaller ? this with { Info = Info with { Smaller = false, ConvertedFile = null }, Original = true } : this;
}

/// <summary>
/// Finds the pages of a book in the catalogue (the file and the page an id and a number stand for) for the page endpoints and the
/// background work; their bytes come from <see cref="PageFiles"/>, PDF pages from <see cref="PdfPages"/>
/// </summary>
public sealed class PageReader(
    IBookRepository books,
    ILibraryRepository libraries,
    ArchiveCache archives,
    PdfPages pdfPages,
    IComicFiles comicFiles,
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
    /// The pages of a book as they are in the CBZ the server stored for it (a smaller copy, a converted PDF), by number: other pixels, bytes
    /// and formats than those in the database, which describes the original. Read from the CBZ, so only for a client that asks (to compare
    /// two books); null when the book has none. 404 <see cref="ServiceException"/> when it cannot be read.
    /// </summary>
    public async Task<IReadOnlyDictionary<int, BookPageInfo>?> StoredPagesAsync(BookFileInfo info, LibraryAccess access, CancellationToken cancellationToken)
    {
        if (PdfPages.StoredFile(info) is not { } stored || await books.GetPageInfosAsync(info.Id, access, cancellationToken) is not { } pages)
        {
            return null;
        }
        try
        {
            return ConvertedPages.Read(comicFiles, stored, pages, cancellationToken).ToDictionary(page => page.Number);
        }
        catch (IOException exception)
        {
            logger.LogWarning("The pages of the stored CBZ of book {BookId} could not be read: {Reason}", info.Id, exception.Message);
            throw ServiceException.NotFound("The stored CBZ cannot be read");
        }
    }

    /// <summary>
    /// The archive entry names of a book's pages by number, read from the entry list of its file (the database keeps only the few it
    /// needs): for the Komga API and for writes that must name an entry. A PDF page has none; a page whose name cannot be read (the file
    /// is gone or damaged) is left out. <paramref name="readNext"/>: the caller is likely to read the book, so its archive stays open;
    /// otherwise an archive opened only for the names is closed again.
    /// </summary>
    public async Task<IReadOnlyDictionary<int, string>> EntryNamesAsync(string bookId, CancellationToken cancellationToken, bool readNext = true)
    {
        var names = new Dictionary<int, string>();
        if (await books.GetFileInfoAsync(bookId, LibraryAccess.System, cancellationToken) is not { } info
            || await books.GetPageInfosAsync(bookId, LibraryAccess.System, cancellationToken) is not { } pages)
        {
            return names;
        }
        if (pages.Exists(page => page.FileName.Length == 0 && page.Crc32 is not null))
        {
            try
            {
                var book = await ResolveAsync(bookId, LibraryAccess.System, cancellationToken);
                using var reserved = readNext ? null : archives.ReserveForBackgroundWork();
                var close = !readNext && !archives.Contains(book.Path);
                try
                {
                    using var lease = await archives.AcquireAsync(book.Path, info.FileSize, info.FileLastModified, PageFiles.FormatOf(info), cancellationToken);
                    pages = PageEntryFinder.Name(lease.Archive, pages, info.PageCount);
                }
                finally
                {
                    if (close)
                    {
                        archives.ReleaseAfterBackgroundWork(book.Path);
                    }
                }
            }
            catch (Exception exception) when (exception is ServiceException or ArchiveException or InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                logger.LogDebug("The page names of book {BookId} could not be read: {Reason}", bookId, exception.Message);
            }
        }
        foreach (var page in pages.Where(page => page.FileName.Length > 0))
        {
            names[page.Number] = page.FileName;
        }
        return names;
    }
}
