namespace StripWolf.Server.Application.Reading;

/// <summary>
/// Reads the pages of a book from its file (archive entries, comic EPUB entries), whoever knows where the file is: the server from
/// its catalogue (<see cref="PageReader"/>), a helper from the folder mounted on its machine (docs/helpers.md). A solid archive's page
/// comes from its converted CBZ when there is one.
/// </summary>
public sealed class PageFiles(
    ArchiveCache archives,
    IImageProcessor images,
    PdfPages pdfPages,
    BackgroundThreads background,
    ILogger<PageFiles> logger)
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
        wanted.Count > 1 && ConversionService.IsSequential(book.Info) && pdfPages.ConvertedFile(book.Info) is null ? new PagesAhead(this, book, wanted) : null;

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
        if (PageEntryFinder.Find(lease.Archive, page, book.Info.PageCount) is { } entry)
        {
            return (lease, entry);
        }
        lease.Dispose();
        throw ServiceException.NotFound("Book analysis failed");
    }

    /// <summary>The format of a book's file, null when its media type names none</summary>
    public static BookFormat? FormatOf(BookFileInfo info) => BookFormats.FromMediaType(info.MediaType);
}
