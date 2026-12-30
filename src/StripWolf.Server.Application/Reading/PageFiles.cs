namespace StripWolf.Server.Application.Reading;

/// <summary>
/// Reads the pages of a book from its file (archive entries, comic EPUB entries), whoever knows where the file is: the server from
/// its catalogue (<see cref="PageReader"/>), a helper from the folder mounted on its machine (docs/helpers.md). A solid archive's page
/// comes from its converted CBZ when there is one. A page that turns out to be damaged is recorded (docs/architecture.md, "Damaged
/// pages"), by the server only: a helper has no <paramref name="damagedPages"/>.
/// </summary>
public sealed class PageFiles(
    ArchiveCache archives,
    IImageProcessor images,
    PdfPages pdfPages,
    BackgroundThreads background,
    ILogger<PageFiles> logger,
    IDamagedPageRepository? damagedPages = null)
{
    /// <summary>
    /// The bytes of a page of an archive or comic EPUB in a pooled buffer (positioned at the start; the caller disposes it), for
    /// background work (barcodes); a solid archive's page comes from its converted CBZ when there is one, else from
    /// <paramref name="ahead"/> when the search fetched its pages ahead (<see cref="Ahead"/>). 404 <see cref="ServiceException"/>
    /// when it cannot be read.
    /// </summary>
    public async Task<PooledBufferStream> ReadPageAsync(ReadableBook book, BookPageInfo page, CancellationToken cancellationToken, PagesAhead? ahead = null) =>
        ahead is not null && await ahead.TakeAsync(page, cancellationToken) is { } held ? held : await ReadEntryAsync(book, page, cancellationToken);

    /// <summary>
    /// For a search that may read <paramref name="wanted"/> of the book's pages: when the book's file can only be read from the
    /// start (a solid archive or standalone ACBF without a converted CBZ) and it wants several, the holder that fetches them in
    /// one pass (<see cref="PagesAhead"/>), else null (every page is read on its own at no extra cost). The caller disposes it.
    /// </summary>
    public PagesAhead? Ahead(ReadableBook book, IReadOnlyCollection<BookPageInfo> wanted) =>
        wanted.Count > 1 && ConvertibleBooks.IsSequential(book.Info) && PagesCbz(book.Info) is null ? new PagesAhead(this, book, wanted) : null;

    /// <summary>
    /// Reads <paramref name="wanted"/> pages of a book's own file in one pass in file order, each into a pooled buffer, and stops
    /// after the last of them or when <paramref name="maxBytes"/> are held; a page that is too large for an image, does not fit any
    /// more or cannot be decompressed is left out (in a solid archive nothing after a broken entry can be read: what was read
    /// before it is returned). Never throws for the archive: the caller reads what is missing page by page and gets the error there.
    /// </summary>
    internal async Task<Dictionary<int, PooledBufferStream>> ReadPagesAsync(ReadableBook book, IReadOnlyList<BookPageInfo> wanted, long maxBytes,
        CancellationToken cancellationToken)
    {
        var read = new Dictionary<int, PooledBufferStream>();
        // several pages may share a file name only in a broken catalogue: the first counts
        var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        try
        {
            using var lease = await archives.AcquireAsync(book.Path, book.Info.FileSize, book.Info.FileLastModified, FormatOf(book.Info), cancellationToken);
            foreach (var page in PageEntryFinder.Name(lease.Archive, wanted, book.Info.PageCount))
            {
                numbers.TryAdd(page.FileName, page.Number);
            }
            var left = numbers.Count;
            var room = maxBytes;
            // decompressing is processor work: on the background threads, like the searches' other work
            await background.Run(() => lease.Archive.ReadEntriesUntil(entry => numbers.ContainsKey(entry.Name), (entry, stream) =>
            {
                if (entry.Size <= Math.Min(images.MaxSourceBytes, room) && numbers.Remove(entry.Name, out var number))
                {
                    var bytes = new PooledBufferStream();
                    try
                    {
                        stream.CopyTo(bytes);
                        bytes.Position = 0;
                        read[number] = bytes;
                        room -= bytes.Length;
                    }
                    catch (Exception exception) when (exception is ArchiveException or InvalidDataException or IOException)
                    {
                        bytes.Dispose();
                        logger.LogDebug("Page {Page} of book {BookId} could not be read ahead: {Reason}", number, book.Info.Id, exception.Message);
                    }
                }
                return --left > 0 && room > 0;
            }, cancellationToken), cancellationToken);
        }
        catch (Exception exception) when (exception is ArchiveException or InvalidDataException or IOException or NotSupportedException)
        {
            logger.LogDebug("The pages of book {BookId} could not be read ahead: {Reason}", book.Info.Id, exception.Message);
        }
        catch
        {
            foreach (var bytes in read.Values)
            {
                bytes.Dispose();
            }
            throw;
        }
        return read;
    }

    /// <summary>The page's bytes in a pooled buffer (positioned at the start; the caller disposes it)</summary>
    public async Task<PooledBufferStream> ReadEntryAsync(ReadableBook book, BookPageInfo page, CancellationToken cancellationToken)
    {
        string? entryName = null;
        try
        {
            var (lease, entry) = await OpenPageAsync(book, page, cancellationToken);
            using var _ = lease;
            entryName = entry.Name;
            if (entry.Size > images.MaxSourceBytes)
            {
                throw ServiceException.NotFound("The page is too large to convert");
            }
            await using var source = lease.Archive.OpenEntry(entry);
            return await PooledBufferStream.CopyFromAsync(source, images.MaxSourceBytes,
                () => new ArchiveLimitExceededException("The entry is larger than the limit"), cancellationToken);
        }
        catch (Exception exception) when (exception is ArchiveException or InvalidDataException or NotSupportedException)
        {
            logger.LogWarning("Page {Page} of book {BookId} could not be read: {Reason}", page.Number, book.Info.Id, exception.Message);
            await RecordDamageAsync(book, page, entryName, exception);
            throw ServiceException.NotFound("Book analysis failed");
        }
    }

    /// <summary>
    /// Records that a page of the book's file is damaged when that is what <paramref name="exception"/> means, so an admin finds the
    /// book in the ignored files list; also when the request that read it was cancelled meanwhile
    /// </summary>
    public async Task RecordDamageAsync(ReadableBook book, BookPageInfo page, string? entryName, Exception exception)
    {
        // a page read from the converted CBZ says nothing about the book's own file
        if (damagedPages is not null && PageDamage.Is(exception) && PagesCbz(book.Info) is null)
        {
            await damagedPages.RecordAsync(book.Info.Id, PageDamage.Describe(page.Number, entryName, exception), CancellationToken.None);
        }
    }

    /// <summary>
    /// The archive and entry a page is read from: for a solid archive its converted CBZ when there is one (same bytes, no
    /// decompressing of the pages before it), for a book with a smaller copy that one, else the book's own file. The caller disposes the lease.
    /// </summary>
    public async Task<(ArchiveLease Lease, ComicArchiveEntry Entry)> OpenPageAsync(ReadableBook book, BookPageInfo page, CancellationToken cancellationToken)
    {
        if (PagesCbz(book.Info) is { } cbz)
        {
            try
            {
                var file = new FileInfo(cbz);
                var converted = await archives.AcquireAsync(cbz, file.Length, file.LastWriteTimeUtc, BookFormat.Cbz, cancellationToken);
                if (ConvertedPages.Find(converted.Archive, page.Number, page.MediaType) is { } found)
                {
                    return (converted, found.Entry);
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
        if (PageEntryFinder.Find(lease.Archive, page, book.Info.PageCount) is { } entry)
        {
            return (lease, entry);
        }
        lease.Dispose();
        throw ServiceException.NotFound("Book analysis failed");
    }

    /// <summary>The page with the media type it is read with: in a book's smaller copy it may have another format than in the original</summary>
    public async Task<BookPageInfo> AsReadAsync(ReadableBook book, BookPageInfo page, CancellationToken cancellationToken)
    {
        if (!book.Info.Smaller)
        {
            return page;
        }
        try
        {
            var (lease, entry) = await OpenPageAsync(book, page, cancellationToken);
            using (lease)
            {
                return ConvertedPages.Find(lease.Archive, page.Number, page.MediaType) is { } found && found.Entry.Name == entry.Name ? page with { MediaType = found.MediaType } : page;
            }
        }
        catch (Exception exception) when (exception is ArchiveException or InvalidDataException or NotSupportedException or IOException)
        {
            // reading the page reports it
            return page;
        }
    }

    /// <summary>The CBZ the pages are read from in place of the book's own file: its smaller copy, or the converted CBZ of an archive or ACBF</summary>
    private string? PagesCbz(BookFileInfo info) =>
        info.Smaller || ConvertibleBooks.IsSequential(info) || (info.ConvertedFile is not null && ConvertibleBooks.IsPlainArchive(info)) ? pdfPages.ConvertedFile(info) : null;

    /// <summary>The format of a book's file, null when its media type names none</summary>
    public static BookFormat? FormatOf(BookFileInfo info) => BookFormats.FromMediaType(info.MediaType);
}
