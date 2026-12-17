using System.Globalization;
using System.IO.Hashing;
using System.Text;

namespace StripWolf.Server.Application.Reading;

/// <summary>The two bounded disk caches: rendered PDF pages and CBZ files made from PDFs/EPUBs</summary>
public sealed class CacheFolders(ServerPaths paths, StripWolfOptions options, ILoggerFactory loggers)
{
    public DiskCache Pages { get; } = new(paths.PageCachePath, options.PageCacheMaxBytes, loggers.CreateLogger("StripWolf.Server.Reading.PageCache"));

    /// <summary>The suffix of the CBZs converted ahead of time (StripWolf:ConvertOnScan): pinned in the converted cache</summary>
    public const string PinnedSuffix = ".pinned.cbz";

    public DiskCache Converted { get; } = new(paths.ConvertedPath, options.ConvertedCacheMaxBytes, loggers.CreateLogger("StripWolf.Server.Reading.ConvertedCache"),
        static name => name.EndsWith(PinnedSuffix, StringComparison.Ordinal));

    /// <summary>
    /// The share of the converted cache that CBZs converted ahead of time may fill (80 %): the rest stays for conversions on demand, so
    /// those never have to evict a pinned CBZ
    /// </summary>
    public long PinnedBudget => Converted.MaxBytes / 5 * 4;
}

/// <summary>A page's bytes: in a pooled buffer (disposed with the content), or a cached file to stream</summary>
public sealed class PageContent(PooledBufferStream? buffer, string? filePath, string source) : IDisposable
{
    /// <summary>The cached file, null when the bytes are in memory</summary>
    public string? FilePath => filePath;

    /// <summary>Where the page came from: converted, cache, passthrough or rendered</summary>
    public string Source => source;

    /// <summary>
    /// The bytes from the start: the buffer itself (disposing it is the same as disposing the content) or the cached file, opened for
    /// sequential reading
    /// </summary>
    public Stream OpenRead()
    {
        if (buffer is not null)
        {
            buffer.Position = 0;
            return buffer;
        }
        return new FileStream(filePath!, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    public void Dispose() => buffer?.Dispose();
}

/// <summary>
/// PDF pages as JPEG, from the cheapest source first: the book's converted CBZ (when it exists), the page cache, the page's own JPEG
/// (passed through unchanged, not cached), else rendered by PDFium and encoded (then cached). At most <c>ImageWorkers</c> pages are
/// fetched at the same time per process (each holds at most one rendered bitmap), on top of the single PDFium thread.
/// </summary>
public sealed class PdfPages(IPdfRenderer pdf, IImageProcessor images, CacheFolders caches, ArchiveCache archives, StripWolfOptions options, ILogger<PdfPages> logger)
{
    /// <summary>Bumped when the CBZ layout or the page rendering changes, so old cache files are not reused</summary>
    private const string FormatVersion = "2";

    private readonly SemaphoreSlim _slots = new(Math.Clamp(options.ImageWorkers, 1, 16));

    /// <summary>Long edge of rendered pages</summary>
    public int LongEdge { get; } = Math.Clamp(options.PdfRenderLongEdge, 200, 8000);

    /// <summary>JPEG quality of rendered pages</summary>
    public int Quality { get; } = Math.Clamp(options.PdfJpegQuality, 1, 100);

    /// <summary>The ETag variant of PDF pages (changes with the render settings)</summary>
    public string Variant => $"pdf{LongEdge}q{Quality}v{FormatVersion}";

    public static bool IsPdf(BookFileInfo info) => BookFormats.FromMediaType(info.MediaType) == BookFormat.Pdf;

    public static bool IsEpub(BookFileInfo info) => BookFormats.FromMediaType(info.MediaType) == BookFormat.Epub;

    /// <summary>Cache name of a rendered page: book id (for dropping all pages of a book), a hash of the file state and settings, the page</summary>
    public string PageCacheName(BookFileInfo info, int number) => $"{info.Id}-{Stamp(info)}-{number.ToString("D5", CultureInfo.InvariantCulture)}.jpg";

    /// <summary>Cache name of the CBZ made from a book in its current state</summary>
    public string ConvertedName(BookFileInfo info) => $"{info.Id}-{Stamp(info)}.cbz";

    /// <summary>Cache name of the CBZ converted ahead of time (pinned, see <see cref="CacheFolders.PinnedSuffix"/>)</summary>
    public string PinnedName(BookFileInfo info) => $"{info.Id}-{Stamp(info)}{CacheFolders.PinnedSuffix}";

    /// <summary>
    /// True when the CBZ of the book's current state is in the cache or stored in its library's write folder (its use is not recorded)
    /// </summary>
    public bool HasConverted(BookFileInfo info) => StoredFile(info) is not null || HasConverted(info.Id, info.FileSize, info.FileLastModified);

    /// <summary>True when the CBZ of a book in this file state is in the cache (its use is not recorded; an in-memory lookup)</summary>
    public bool HasConverted(string bookId, long fileSize, DateTime fileLastModified)
    {
        var stamp = Stamp(bookId, fileSize, fileLastModified);
        return caches.Converted.Contains($"{bookId}-{stamp}.cbz") || caches.Converted.Contains($"{bookId}-{stamp}{CacheFolders.PinnedSuffix}");
    }

    /// <summary>The entry name of page <paramref name="number"/> in a CBZ made from a PDF</summary>
    public static string PdfEntryName(int number) => number.ToString("D4", CultureInfo.InvariantCulture) + ".jpg";

    /// <summary>
    /// The converted CBZ of a book: the one a library conversion stored in the library's write folder for its current file, else the
    /// one in the cache (its use is recorded)
    /// </summary>
    public string? ConvertedFile(BookFileInfo info) =>
        StoredFile(info) ?? caches.Converted.TryGet(PinnedName(info)) ?? caches.Converted.TryGet(ConvertedName(info));

    /// <summary>The CBZ a library conversion stored for the book's current file, when it exists</summary>
    public static string? StoredFile(BookFileInfo info) => info.ConvertedFile is { } file && File.Exists(file) ? file : null;

    /// <summary>Removes the book's converted CBZs from the cache (an unreadable one)</summary>
    public void DropConverted(BookFileInfo info)
    {
        caches.Converted.Remove(ConvertedName(info));
        caches.Converted.Remove(PinnedName(info));
    }

    /// <summary>One PDF page (1-based) as JPEG; the caller disposes the content</summary>
    public async Task<PageContent> GetAsync(ReadableBook book, int number, PdfPriority priority, CancellationToken cancellationToken)
    {
        if (await ReadConvertedAsync(book, number, cancellationToken) is { } converted)
        {
            return new PageContent(converted, null, "converted");
        }
        var name = PageCacheName(book.Info, number);
        if (caches.Pages.TryGet(name) is { } cached)
        {
            return new PageContent(null, cached, "cache");
        }

        await _slots.WaitAsync(cancellationToken);
        try
        {
            using var image = await pdf.GetPageImageAsync(book.Path, number - 1, LongEdge, priority, cancellationToken);
            var output = new PooledBufferStream();
            try
            {
                if (image.IsJpeg)
                {
                    output.Write(image.Jpeg.Span);
                    return new PageContent(output, null, "passthrough");
                }
                await images.EncodeAsJpegAsync(image, Quality, output, cancellationToken);
            }
            catch
            {
                await output.DisposeAsync();
                throw;
            }
            try
            {
                output.Position = 0;
                await caches.Pages.WriteAsync(name, output, CancellationToken.None);
            }
            catch (IOException exception)
            {
                logger.LogWarning("A rendered page could not be cached: {Reason}", exception.Message);
            }
            return new PageContent(output, null, "rendered");
        }
        finally
        {
            _slots.Release();
        }
    }

    /// <summary>
    /// A page (1-based) from the book's converted CBZ, when there is one (an unreadable CBZ is dropped); null otherwise. The caller
    /// disposes the buffer.
    /// </summary>
    public async Task<PooledBufferStream?> ReadConvertedAsync(ReadableBook book, int number, CancellationToken cancellationToken)
    {
        if (ConvertedFile(book.Info) is not { } cbz)
        {
            return null;
        }
        try
        {
            var file = new FileInfo(cbz);
            using var lease = await archives.AcquireAsync(cbz, file.Length, file.LastWriteTimeUtc, BookFormat.Cbz, cancellationToken);
            if (lease.Archive.FindEntry(PdfEntryName(number)) is { } entry && entry.Size <= images.MaxSourceBytes)
            {
                await using var stream = lease.Archive.OpenEntry(entry);
                return await PooledBufferStream.CopyFromAsync(stream, images.MaxSourceBytes,
                    () => new InvalidDataException("The page is larger than the image size limit"), cancellationToken);
            }
        }
        catch (Exception exception) when (exception is ArchiveException or InvalidDataException or IOException)
        {
            if (cbz == book.Info.ConvertedFile)
            {
                // a stored CBZ is never deleted here: the page is rendered from the original instead, the next conversion replaces it
                logger.LogWarning("The stored CBZ of book {BookId} is unreadable: {Reason}", book.Info.Id, exception.Message);
                return null;
            }
            logger.LogWarning("The converted CBZ of book {BookId} is unreadable, it is dropped: {Reason}", book.Info.Id, exception.Message);
            caches.Converted.Remove(ConvertedName(book.Info));
            caches.Converted.Remove(PinnedName(book.Info));
        }
        return null;
    }

    /// <summary>
    /// Writes a page for a conversion into <paramref name="destination"/> (a CBZ entry; written from a worker thread): the page cache
    /// when it has it, else passthrough or rendered (not cached, to keep the readers' pages). Nothing is buffered on the way.
    /// </summary>
    public async Task WriteForConversionAsync(ReadableBook book, int number, Stream destination, CancellationToken cancellationToken,
        PdfLimits limits = PdfLimits.Normal)
    {
        if (caches.Pages.TryGet(PageCacheName(book.Info, number)) is { } cached)
        {
            await using var file = new FileStream(cached, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await file.CopyToAsync(destination, cancellationToken);
            return;
        }
        await _slots.WaitAsync(cancellationToken);
        try
        {
            await pdf.WritePageJpegAsync(book.Path, number - 1, LongEdge, Quality, PdfPriority.Bulk, destination, cancellationToken, limits);
        }
        finally
        {
            _slots.Release();
        }
    }

    /// <summary>
    /// Writes page <paramref name="number"/> of a PDF that is no book (yet: a file of an import folder) for its conversion into
    /// <paramref name="destination"/>, rendered like a book's pages and not cached
    /// </summary>
    public async Task WriteFileForConversionAsync(string path, int number, Stream destination, CancellationToken cancellationToken)
    {
        await _slots.WaitAsync(cancellationToken);
        try
        {
            await pdf.WritePageJpegAsync(path, number - 1, LongEdge, Quality, PdfPriority.Bulk, destination, cancellationToken);
        }
        finally
        {
            _slots.Release();
        }
    }

    private string Stamp(BookFileInfo info) => Stamp(info.Id, info.FileSize, info.FileLastModified);

    private string Stamp(string bookId, long fileSize, DateTime fileLastModified)
    {
        var text = string.Join('|', bookId, fileSize.ToString(CultureInfo.InvariantCulture),
            fileLastModified.Ticks.ToString(CultureInfo.InvariantCulture), Variant);
        return Convert.ToHexStringLower(XxHash64.Hash(Encoding.UTF8.GetBytes(text)));
    }
}
