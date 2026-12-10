using System.Globalization;
using System.IO.Hashing;
using System.Text;
using StripWolf.Server.Configuration;
using StripWolf.Server.Core.Archives;
using StripWolf.Server.Core.Formats;
using StripWolf.Server.Core.Images;
using StripWolf.Server.Core.Pdf;
using StripWolf.Server.Data.Repositories;
using StripWolf.Server.Infrastructure;

namespace StripWolf.Server.Reading;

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

/// <summary>A page's bytes: in memory, or a cached file to stream</summary>
public sealed record PageContent(byte[]? Bytes, string? FilePath, string Source)
{
    public async Task<byte[]> ReadAllAsync(CancellationToken cancellationToken) => Bytes ?? await File.ReadAllBytesAsync(FilePath!, cancellationToken);
}

/// <summary>
/// PDF pages as JPEG, from the cheapest source first: the book's converted CBZ (when it exists), the page cache, the page's own JPEG
/// (passed through unchanged, not cached), else rendered by PDFium and encoded (then cached). At most <c>ImageWorkers</c> pages are
/// fetched at the same time per process (each holds at most one rendered bitmap), on top of the single PDFium thread.
/// </summary>
public sealed class PdfPages(PdfService pdf, ImageService images, CacheFolders caches, ArchiveCache archives, StripWolfOptions options, ILogger<PdfPages> logger)
{
    /// <summary>Bumped when the CBZ layout or the page rendering changes, so old cache files are not reused</summary>
    private const string FormatVersion = "1";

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

    /// <summary>True when the CBZ of the book's current state is in the cache (its use is not recorded)</summary>
    public bool HasConverted(BookFileInfo info) => caches.Converted.Contains(ConvertedName(info)) || caches.Converted.Contains(PinnedName(info));

    /// <summary>The entry name of page <paramref name="number"/> in a CBZ made from a PDF</summary>
    public static string PdfEntryName(int number) => number.ToString("D4", CultureInfo.InvariantCulture) + ".jpg";

    /// <summary>The converted CBZ of a book when it is in the cache (its use is recorded)</summary>
    public string? ConvertedFile(BookFileInfo info) => caches.Converted.TryGet(PinnedName(info)) ?? caches.Converted.TryGet(ConvertedName(info));

    /// <summary>Removes the book's converted CBZs from the cache (an unreadable one)</summary>
    public void DropConverted(BookFileInfo info)
    {
        caches.Converted.Remove(ConvertedName(info));
        caches.Converted.Remove(PinnedName(info));
    }

    /// <summary>One PDF page (1-based) as JPEG</summary>
    public async Task<PageContent> GetAsync(ReadableBook book, int number, PdfPriority priority, CancellationToken cancellationToken)
    {
        if (ConvertedFile(book.Info) is { } cbz)
        {
            try
            {
                var file = new FileInfo(cbz);
                using var lease = await archives.AcquireAsync(cbz, file.Length, file.LastWriteTimeUtc, BookFormat.Cbz, cancellationToken);
                if (lease.Archive.FindEntry(PdfEntryName(number)) is { } entry && entry.Size <= images.Options.MaxSourceBytes)
                {
                    await using var stream = lease.Archive.OpenEntry(entry);
                    using var buffer = new MemoryStream((int)entry.Size);
                    await stream.CopyToAsync(buffer, cancellationToken);
                    return new PageContent(buffer.ToArray(), null, "converted");
                }
            }
            catch (Exception exception) when (exception is ArchiveException or InvalidDataException or IOException)
            {
                logger.LogWarning("The converted CBZ of book {BookId} is unreadable, it is dropped: {Reason}", book.Info.Id, exception.Message);
                caches.Converted.Remove(ConvertedName(book.Info));
                caches.Converted.Remove(PinnedName(book.Info));
            }
        }
        var name = PageCacheName(book.Info, number);
        if (caches.Pages.TryGet(name) is { } cached)
        {
            return new PageContent(null, cached, "cache");
        }

        await _slots.WaitAsync(cancellationToken);
        try
        {
            var image = await pdf.GetPageImageAsync(book.Path, number - 1, LongEdge, priority, cancellationToken);
            if (image.Jpeg is { } jpeg)
            {
                return new PageContent(jpeg, null, "passthrough");
            }
            using var output = new MemoryStream();
            await images.EncodeBgraAsJpegAsync(image.Pixels!, image.Width, image.Height, Quality, output, cancellationToken);
            var bytes = output.ToArray();
            try
            {
                await caches.Pages.WriteAsync(name, bytes, CancellationToken.None);
            }
            catch (IOException exception)
            {
                logger.LogWarning("A rendered page could not be cached: {Reason}", exception.Message);
            }
            return new PageContent(bytes, null, "rendered");
        }
        finally
        {
            _slots.Release();
        }
    }

    /// <summary>A page for a conversion: the page cache when it has it, else passthrough or rendered (not cached, to keep the readers' pages)</summary>
    public async Task<byte[]> GetForConversionAsync(ReadableBook book, int number, CancellationToken cancellationToken)
    {
        if (caches.Pages.TryGet(PageCacheName(book.Info, number)) is { } cached)
        {
            return await File.ReadAllBytesAsync(cached, cancellationToken);
        }
        await _slots.WaitAsync(cancellationToken);
        try
        {
            var image = await pdf.GetPageImageAsync(book.Path, number - 1, LongEdge, PdfPriority.Bulk, cancellationToken);
            if (image.Jpeg is { } jpeg)
            {
                return jpeg;
            }
            using var output = new MemoryStream();
            await images.EncodeBgraAsJpegAsync(image.Pixels!, image.Width, image.Height, Quality, output, cancellationToken);
            return output.ToArray();
        }
        finally
        {
            _slots.Release();
        }
    }

    private string Stamp(BookFileInfo info)
    {
        var text = string.Join('|', info.Id, info.FileSize.ToString(CultureInfo.InvariantCulture),
            info.FileLastModified.Ticks.ToString(CultureInfo.InvariantCulture), Variant);
        return Convert.ToHexStringLower(XxHash64.Hash(Encoding.UTF8.GetBytes(text)));
    }
}
