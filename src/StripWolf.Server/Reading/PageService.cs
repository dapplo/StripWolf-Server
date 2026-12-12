using StripWolf.Server.Domain;
using StripWolf.Server.Application.Persistence;
using System.Buffers;
using System.Globalization;
using System.IO.Hashing;
using System.Text;
using Microsoft.Net.Http.Headers;
using StripWolf.Server.Application.ComicFiles;
using StripWolf.Server.Files.Archives;
using StripWolf.Server.Domain.Formats;
using StripWolf.Server.Files.Formats;
using StripWolf.Server.Conversion;
using StripWolf.Server.Application.Imaging;
using StripWolf.Server.Files.Images;
using StripWolf.Server.Imaging;
using StripWolf.Server.Application.IO;
using StripWolf.Server.Application.Pdf;
using StripWolf.Server.Files.Pdf;
using StripWolf.Server.Persistence;
using StripWolf.Server.Persistence.Repositories;
using StripWolf.Server.Infrastructure;
using StripWolf.Server.Scanning;

namespace StripWolf.Server.Reading;

/// <summary>A book that can be read: its stored details and the verified path of its file</summary>
public sealed record ReadableBook(BookFileInfo Info, string Path);

/// <summary>
/// Page streaming (<c>GET /api/v1/books/{id}/pages/{n}</c>) and page thumbnails. The raw path copies the archive entry straight to
/// the response through a pooled buffer while holding the archive's lock (no full buffering); conversion (asked with
/// <c>convert=jpeg|png</c>, by the <c>Accept</c> header, or needed because browsers cannot show the stored format, e.g. TIFF) reads
/// the entry into a pooled buffer (<see cref="PooledBufferStream"/>, bounded by the image size limit) and converts with the bounded
/// <see cref="ImageService"/> into another one, so no page lands on the large object heap.
/// PDF pages come from <see cref="PdfPages"/> (converted CBZ, page cache, the page's own JPEG, or rendered); reading a PDF starts
/// its conversion to CBZ in the background. Comic EPUB pages are archive entries of the EPUB (served like CBZ pages).
/// </summary>
public sealed class PageService(
    IBookRepository books,
    ILibraryRepository libraries,
    ArchiveCache archives,
    ImageService images,
    PdfPages pdfPages,
    ConversionService conversions,
    ILogger<PageService> logger)
{
    /// <summary>Komga's cache header for book content: always revalidate (with ETag/Last-Modified)</summary>
    public const string CacheControl = "private, max-age=0, must-revalidate";

    /// <summary>StripWolf: a versioned URL (<c>?v=</c> the current version) never changes its content, the browser keeps it a year</summary>
    public const string ImmutableCacheControl = "private, max-age=31536000, immutable";

    /// <summary>
    /// The version of a book's pages for <c>?v=</c> of page and page thumbnail URLs: the book's lastModified (Unix seconds, as the
    /// BookDto has it; a scan that sees a changed or moved file and every analysis set it) and its file size, in hex as
    /// <c>{seconds}-{size}</c>. A client builds it from the BookDto (<c>lastModified</c>, <c>sizeBytes</c>).
    /// </summary>
    public static string PageVersion(BookFileInfo info) =>
        new DateTimeOffset(DateTime.SpecifyKind(info.LastModified, DateTimeKind.Utc)).ToUnixTimeSeconds().ToString("x", CultureInfo.InvariantCulture)
        + "-" + info.FileSize.ToString("x", CultureInfo.InvariantCulture);

    /// <summary>Immutable when the request's <c>?v=</c> is the book's current <see cref="PageVersion"/>, else Komga's revalidation</summary>
    private static string PageCacheControl(HttpContext context, BookFileInfo info) =>
        context.Request.Query["v"] is [{ Length: > 0 } version] && version == PageVersion(info) ? ImmutableCacheControl : CacheControl;

    private static readonly HashSet<string> BrowserTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/jpeg", "image/png", "image/gif", "image/webp", "image/avif", "image/bmp", "image/svg+xml",
    };

    /// <summary>
    /// The page (1-based) of an accessible, READY book, or the error answer (404 as <see cref="ResolveAsync"/> or when the book is not
    /// READY, 400 for a page number that does not exist, as Komga) without throwing: the browser asks for pages and page
    /// thumbnails of books that are not analyzed yet routinely
    /// </summary>
    public async Task<(ReadableBook? Book, BookPageInfo? Page, IResult? Error)> FindPageAsync(string bookId, int number, LibraryAccess access, CancellationToken cancellationToken)
    {
        var info = await books.GetFileInfoAsync(bookId, access, cancellationToken);
        if (info is null || await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken) is not { } library)
        {
            return (null, null, ApiErrorResult.NotFound());
        }
        if (info.MediaStatus != "READY")
        {
            return (null, null, ApiErrorResult.NotFound("Book analysis failed"));
        }
        var path = LibraryRoots.ResolveBookPath(info.Url, library);
        if (path is null || !File.Exists(path))
        {
            return (null, null, ApiErrorResult.NotFound("File not found, it may have moved"));
        }
        var pages = await books.GetPageInfosAsync(info.Id, access, cancellationToken);
        if (pages is null)
        {
            return (null, null, ApiErrorResult.NotFound());
        }
        if (number < 1 || number > pages.Count)
        {
            return (null, null, new ApiErrorResult(StatusCodes.Status400BadRequest, "Page number does not exist"));
        }
        return (new ReadableBook(info, path), pages[number - 1], null);
    }

    /// <summary>The accessible book and its file path re-checked against the library root (404 otherwise)</summary>
    public async Task<ReadableBook> ResolveAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken)
    {
        var info = await books.GetFileInfoAsync(bookId, access, cancellationToken) ?? throw ApiException.NotFound();
        var library = await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken) ?? throw ApiException.NotFound();
        var path = LibraryRoots.ResolveBookPath(info.Url, library);
        if (path is null || !File.Exists(path))
        {
            throw ApiException.NotFound("File not found, it may have moved");
        }
        return new ReadableBook(info, path);
    }

    /// <summary>Writes a page (raw or converted) with ETag/Last-Modified handling</summary>
    public async Task WritePageAsync(HttpContext context, ReadableBook book, BookPageInfo page, string? convert, bool contentNegotiation)
    {
        ImageTargetFormat? target = convert?.ToLowerInvariant() switch
        {
            null or "" => null,
            "jpeg" or "jpg" => ImageTargetFormat.Jpeg,
            "png" => ImageTargetFormat.Png,
            _ => throw ApiException.BadRequest("Invalid conversion format: " + convert),
        };
        if (PdfPages.IsPdf(book.Info))
        {
            await WritePdfPageAsync(context, book, page, target == ImageTargetFormat.Png);
            return;
        }
        if (target is null && contentNegotiation)
        {
            target = Negotiate(context.Request, page.MediaType);
        }
        if (target is null && !BrowserTypes.Contains(page.MediaType) && page.MediaType is "image/tiff" or "image/heif" or "image/heic")
        {
            target = ImageTargetFormat.Jpeg;
        }
        if (target is { } t && string.Equals(MediaTypeOf(t), page.MediaType, StringComparison.OrdinalIgnoreCase))
        {
            target = null;
        }

        var etag = ETag(book.Info, page.Number, target?.ToString() ?? "raw");
        if (NotModified(context, etag, book.Info))
        {
            return;
        }

        var cancellationToken = context.RequestAborted;
        var response = context.Response;
        if (target is { } format)
        {
            await using var bytes = await ReadEntryAsync(book, page, cancellationToken);
            await using var output = new PooledBufferStream();
            try
            {
                var details = await images.ConvertAsync(bytes, output, format, cancellationToken);
                SetHeaders(context, book, page.Number, details.MediaType, etag);
                response.ContentLength = output.Length;
                output.Position = 0;
                await output.CopyToAsync(response.Body, cancellationToken);
                return;
            }
            catch (Exception exception) when (exception is InvalidDataException or ImageTooLargeException)
            {
                if (convert is { Length: > 0 })
                {
                    throw ApiException.NotFound("The page could not be converted");
                }
                // Not decodable here (e.g. JPEG XL): serve the stored bytes
                SetHeaders(context, book, page.Number, page.MediaType, ETag(book.Info, page.Number, "raw"));
                response.ContentLength = bytes.Length;
                bytes.Position = 0;
                await bytes.CopyToAsync(response.Body, cancellationToken);
                return;
            }
        }

        try
        {
            var (lease, entry) = await OpenPageAsync(book, page, cancellationToken);
            using (lease)
            {
                await using var source = lease.Archive.OpenEntry(entry);
                SetHeaders(context, book, page.Number, page.MediaType, etag);
                await CopyAsync(source, response.Body, cancellationToken);
            }
            if (ConversionService.IsSequential(book.Info))
            {
                // A solid archive is slow to read page by page: convert it in the background, later pages then come from the CBZ
                await conversions.RequestForReaderAsync(book.Info, CancellationToken.None);
            }
        }
        catch (Exception exception) when (exception is ArchiveException or InvalidDataException or NotSupportedException or FileNotFoundException)
        {
            logger.LogWarning("Page {Page} of book {BookId} could not be read: {Reason}", page.Number, book.Info.Id, exception.Message);
            if (response.HasStarted)
            {
                context.Abort();
                return;
            }
            throw ApiException.NotFound("Book analysis failed");
        }
    }

    private async Task WritePdfPageAsync(HttpContext context, ReadableBook book, BookPageInfo page, bool png)
    {
        var etag = ETag(book.Info, page.Number, pdfPages.Variant + (png ? "png" : ""));
        if (NotModified(context, etag, book.Info))
        {
            return;
        }
        var cancellationToken = context.RequestAborted;
        using var content = await GetPdfPageAsync(book, page, cancellationToken);
        // The reader opened the PDF: convert it in the background, later pages then come from the CBZ. Not a text PDF: its pages are
        // cheap to render (about 35 ms with the JPEG) and land in the page cache, while its CBZ would hold every page as a large
        // JPEG of text (a 0.2 MB PDF of 60 pages makes a 31 MB CBZ) for the few pages someone reads. Asking for its CBZ
        // (?format=cbz, POST .../conversion) and the library option convertTextBooks still convert it.
        if (book.Info.ContentKind != BookContentKinds.Text)
        {
            try
            {
                conversions.Request(book.Info, ConversionPriority.Reading);
            }
            catch (ApiException)
            {
                // the conversion queue is full: reading works without it
            }
        }
        var response = context.Response;
        await using var source = content.OpenRead();
        if (png)
        {
            await using var output = new PooledBufferStream();
            await images.ConvertAsync(source, output, ImageTargetFormat.Png, cancellationToken);
            SetHeaders(context, book, page.Number, "image/png", etag);
            response.ContentLength = output.Length;
            output.Position = 0;
            await output.CopyToAsync(response.Body, cancellationToken);
            return;
        }
        SetHeaders(context, book, page.Number, "image/jpeg", etag);
        response.ContentLength = source.Length;
        await CopyAsync(source, response.Body, cancellationToken);
    }

    /// <summary>A PDF page as JPEG (the reader's priority); 404 when it cannot be rendered, 503 when the renderer is overloaded</summary>
    private async Task<PageContent> GetPdfPageAsync(ReadableBook book, BookPageInfo page, CancellationToken cancellationToken)
    {
        try
        {
            return await pdfPages.GetAsync(book, page.Number, PdfPriority.Interactive, cancellationToken);
        }
        catch (PdfBusyException)
        {
            throw new ApiException(StatusCodes.Status503ServiceUnavailable, "The PDF renderer is busy, try again");
        }
        catch (Exception exception) when (exception is PdfException or InvalidDataException or ImageTooLargeException or FileNotFoundException)
        {
            logger.LogWarning("Page {Page} of PDF {BookId} could not be rendered: {Reason}", page.Number, book.Info.Id, exception.Message);
            throw ApiException.NotFound("The page could not be rendered");
        }
    }

    /// <summary>A page scaled to 300 pixels on its longest side, as Komga's page thumbnails</summary>
    public async Task WritePageThumbnailAsync(HttpContext context, ReadableBook book, BookPageInfo page)
    {
        var etag = ETag(book.Info, page.Number, "thumbnail");
        if (NotModified(context, etag, book.Info))
        {
            return;
        }
        await using var output = new PooledBufferStream();
        try
        {
            ImageDetails details;
            if (PdfPages.IsPdf(book.Info))
            {
                using var content = await GetPdfPageAsync(book, page, context.RequestAborted);
                await using var source = content.OpenRead();
                details = await images.CreateThumbnailAsync(source, output, 300, 300, context.RequestAborted);
            }
            else
            {
                await using var source = await ReadEntryAsync(book, page, context.RequestAborted);
                details = await images.CreateThumbnailAsync(source, output, 300, 300, context.RequestAborted);
            }
            SetHeaders(context, book, page.Number, details.MediaType, etag);
        }
        catch (Exception exception) when (exception is InvalidDataException or ImageTooLargeException)
        {
            throw ApiException.NotFound("The page could not be converted");
        }
        context.Response.ContentLength = output.Length;
        output.Position = 0;
        await output.CopyToAsync(context.Response.Body, context.RequestAborted);
    }

    /// <summary>Strong ETag of a variant of a page: derived from the file's size and modification time, the page and the variant</summary>
    public static string ETag(BookFileInfo info, int page, string variant)
    {
        var text = string.Join('|', info.Id, info.FileSize.ToString(CultureInfo.InvariantCulture),
            info.FileLastModified.Ticks.ToString(CultureInfo.InvariantCulture), page.ToString(CultureInfo.InvariantCulture), variant);
        return "\"" + Convert.ToHexStringLower(XxHash128.Hash(Encoding.UTF8.GetBytes(text))) + "\"";
    }

    /// <summary>Answers 304 when <c>If-None-Match</c> (or, without it, <c>If-Modified-Since</c>) matches</summary>
    public static bool NotModified(HttpContext context, string etag, BookFileInfo info)
    {
        var lastModified = info.FileLastModified;
        var request = context.Request;
        var headers = request.GetTypedHeaders();
        var notModified = false;
        if (headers.IfNoneMatch is { Count: > 0 } ifNoneMatch)
        {
            notModified = ifNoneMatch.Any(tag => tag.Tag == "*" || tag.Tag.Equals(etag, StringComparison.Ordinal));
        }
        else if (headers.IfModifiedSince is { } since)
        {
            notModified = TruncateToSeconds(lastModified) <= since.UtcDateTime;
        }
        if (!notModified)
        {
            return false;
        }
        var response = context.Response;
        response.StatusCode = StatusCodes.Status304NotModified;
        response.Headers.ETag = etag;
        response.Headers.CacheControl = PageCacheControl(context, info);
        response.GetTypedHeaders().LastModified = TruncateToSeconds(lastModified);
        return true;
    }

    private static DateTime TruncateToSeconds(DateTime value)
    {
        var utc = DateTime.SpecifyKind(value, DateTimeKind.Utc);
        return utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerSecond));
    }

    private void SetHeaders(HttpContext context, ReadableBook book, int number, string mediaType, string etag)
    {
        var response = context.Response;
        response.ContentType = mediaType;
        response.Headers.ETag = etag;
        response.Headers.CacheControl = PageCacheControl(context, book.Info);
        response.GetTypedHeaders().LastModified = TruncateToSeconds(book.Info.FileLastModified);
        var extension = mediaType.StartsWith("image/", StringComparison.Ordinal) ? "." + mediaType["image/".Length..].Replace("svg+xml", "svg", StringComparison.Ordinal) : "";
        var disposition = new ContentDispositionHeaderValue("inline");
        disposition.SetHttpFileName($"{book.Info.Name}-{number}{extension}");
        response.Headers.ContentDisposition = disposition.ToString();
        // Page bytes are untrusted content: never let them run as a document (as Komga)
        response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
    }

    /// <summary>
    /// The bytes of a page of an archive or comic EPUB in a pooled buffer (positioned at the start; the caller disposes it), for
    /// background work (barcodes); a solid archive's page comes from its converted CBZ when there is one. 404 <see cref="ApiException"/>
    /// when it cannot be read.
    /// </summary>
    public Task<PooledBufferStream> ReadPageAsync(ReadableBook book, BookPageInfo page, CancellationToken cancellationToken) =>
        ReadEntryAsync(book, page, cancellationToken);

    /// <summary>The page's bytes in a pooled buffer (positioned at the start; the caller disposes it)</summary>
    private async Task<PooledBufferStream> ReadEntryAsync(ReadableBook book, BookPageInfo page, CancellationToken cancellationToken)
    {
        try
        {
            var (lease, entry) = await OpenPageAsync(book, page, cancellationToken);
            using var _ = lease;
            if (entry.Size > images.Options.MaxSourceBytes)
            {
                throw ApiException.NotFound("The page is too large to convert");
            }
            await using var source = lease.Archive.OpenEntry(entry);
            return await PooledBufferStream.CopyFromAsync(source, images.Options.MaxSourceBytes,
                () => new InvalidDataException("The entry is larger than the limit"), cancellationToken);
        }
        catch (Exception exception) when (exception is ArchiveException or InvalidDataException or NotSupportedException)
        {
            logger.LogWarning("Page {Page} of book {BookId} could not be read: {Reason}", page.Number, book.Info.Id, exception.Message);
            throw ApiException.NotFound("Book analysis failed");
        }
    }

    /// <summary>
    /// The archive and entry a page is read from: for a solid archive its converted CBZ when that is in the cache (same bytes, no
    /// decompressing of the pages before it), else the book's own file. The caller disposes the lease.
    /// </summary>
    private async Task<(ArchiveLease Lease, BookArchiveEntry Entry)> OpenPageAsync(ReadableBook book, BookPageInfo page, CancellationToken cancellationToken)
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
        throw ApiException.NotFound("Book analysis failed");
    }

    private static async Task CopyAsync(Stream source, Stream destination, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static BookFormat? FormatOf(BookFileInfo info) => BookFormats.FromMediaType(info.MediaType);

    private static string MediaTypeOf(ImageTargetFormat format) => format switch
    {
        ImageTargetFormat.Png => "image/png",
        ImageTargetFormat.Webp => "image/webp",
        _ => "image/jpeg",
    };

    /// <summary>When the client lists image types and the stored type is not among them, convert to JPEG or PNG if acceptable</summary>
    private static ImageTargetFormat? Negotiate(HttpRequest request, string stored)
    {
        var accept = request.GetTypedHeaders().Accept;
        if (accept is not { Count: > 0 })
        {
            return null;
        }
        bool Accepts(string type) => accept.Any(value => value.Quality is not 0 && (value.MediaType == "*/*" || value.MediaType == "image/*"
            || string.Equals(value.MediaType.Value, type, StringComparison.OrdinalIgnoreCase)));
        if (Accepts(stored))
        {
            return null;
        }
        if (Accepts("image/jpeg"))
        {
            return ImageTargetFormat.Jpeg;
        }
        return Accepts("image/png") ? ImageTargetFormat.Png : null;
    }
}
