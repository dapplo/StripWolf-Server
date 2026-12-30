using System.Globalization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Net.Http.Headers;
using StripWolf.Server.Domain.Formats;

namespace StripWolf.Server.Web.Reading;

/// <summary>
/// Sends a book's file (<c>GET books/{id}/file</c> of both APIs). By default a book with a CBZ the server stored for its current file
/// (library option <c>convertToCbz</c>, <see cref="PdfPages.StoredFile"/>) is sent as that CBZ, the way its book DTO presents it
/// (<see cref="Book.AsStoredCbz"/>); every other book as its own file. Range, If-Range and If-None-Match are handled by the file
/// result, with a strong ETag from the sent file's size and modification time. A download of the whole file (no Range) is dropped from
/// the operating system's cache once it is sent: an app downloading books for offline reading would otherwise leave every book it took
/// in the cache, which Docker and Synology count as the container's memory. Range requests (a client reading from the file) keep it.
/// The StripWolf API sends CBZs with the book's details in their ComicInfo.xml (<see cref="CbzDownloads"/>, the <c>WithDetails</c>
/// methods); the Komga API sends every file as it is, as Komga does.
/// </summary>
public static class BookDownloads
{
    /// <summary>The default download: the stored CBZ when there is one, else the book's own file</summary>
    public static IResult Default(HttpContext context, ReadableBook book) =>
        PdfPages.StoredFile(book.Info) is { } stored ? Cbz(context, book.Info, stored) : Original(context, book);

    /// <summary>The book's own file</summary>
    public static PhysicalFileHttpResult Original(HttpContext context, ReadableBook book)
    {
        var contentType = string.IsNullOrEmpty(book.Info.MediaType) ? "application/octet-stream" : book.Info.MediaType;
        return Send(context, book.Path, contentType, Path.GetFileName(book.Path));
    }

    /// <summary>A CBZ made from the book (<paramref name="path"/>), sent as <c>{name}.cbz</c></summary>
    private static IResult Cbz(HttpContext context, BookFileInfo info, string path) =>
        SendCopy(context, info, path, BookFormats.ZipMediaType, info.Name + ".cbz");

    /// <summary>
    /// <see cref="Default"/> with the book's details in the ComicInfo.xml of a CBZ (the stored CBZ, or the book's own file when it is
    /// one); every other file as it is
    /// </summary>
    public static async Task<IResult> DefaultWithDetailsAsync(HttpContext context, ReadableBook book)
    {
        if (PdfPages.StoredFile(book.Info) is { } stored)
        {
            return await CbzWithDetailsAsync(context, book, stored);
        }
        if (BookFormats.FromMediaType(book.Info.MediaType) == BookFormat.Cbz)
        {
            return await SendWithDetailsAsync(context, book.Info, book.Path, book.Info.MediaType, Path.GetFileName(book.Path));
        }
        return Original(context, book);
    }

    /// <summary><see cref="Cbz"/> with the book's details in its ComicInfo.xml</summary>
    public static Task<IResult> CbzWithDetailsAsync(HttpContext context, ReadableBook book, string path) =>
        SendWithDetailsAsync(context, book.Info, path, BookFormats.ZipMediaType, book.Info.Name + ".cbz");

    private static async Task<IResult> SendWithDetailsAsync(HttpContext context, BookFileInfo info, string path, string contentType, string fileName)
    {
        var withDetails = context.RequestServices.GetService<CbzDownloads>() is { } downloads
            ? await downloads.OpenWithDetailsAsync(info, path, context.RequestAborted)
            : null;
        if (withDetails is null)
        {
            return path == info.Url ? Send(context, path, contentType, fileName) : SendCopy(context, info, path, contentType, fileName);
        }
        var file = new FileInfo(path);
        var etag = "\"" + file.Length.ToString("x", CultureInfo.InvariantCulture) + "-" + file.LastWriteTimeUtc.Ticks.ToString("x", CultureInfo.InvariantCulture) +
            "-" + withDetails.Version + "\"";
        var modified = withDetails.DetailsModified > file.LastWriteTimeUtc ? withDetails.DetailsModified : file.LastWriteTimeUtc;
        context.Response.Headers.CacheControl = PageService.CacheControl;
        ForgetAfterWholeDownload(context, path);
        return TypedResults.Stream(Hashed(context, info, withDetails.Content), contentType, fileName, lastModified: new DateTimeOffset(DateTime.SpecifyKind(modified, DateTimeKind.Utc)),
            entityTag: new EntityTagHeaderValue(etag), enableRangeProcessing: true);
    }

    private static void ForgetAfterWholeDownload(HttpContext context, string path)
    {
        if (string.IsNullOrEmpty(context.Request.Headers.Range.ToString()) && context.RequestServices.GetService<IComicFiles>() is { } comicFiles)
        {
            context.Response.OnCompleted(() =>
            {
                comicFiles.ForgetCachedFile(path);
                return Task.CompletedTask;
            });
        }
    }

    /// <summary>
    /// The download, noting its checksum for the book once it was sent as a whole (docs/data-layer.md, "Checksums of a book"): what is sent
    /// here is not the book's own file, whose checksum the server has already
    /// </summary>
    private static Stream Hashed(HttpContext context, BookFileInfo info, Stream content)
    {
        if (!string.IsNullOrEmpty(context.Request.Headers.Range.ToString()) || context.RequestServices.GetService<IBookHashRepository>() is not { } hashes)
        {
            return content;
        }
        var download = new HashedDownload(content);
        context.Response.OnCompleted(() => download.Hash is { } hash ? hashes.AddAsync(info.Id, [hash], CancellationToken.None) : Task.CompletedTask);
        return download;
    }

    /// <summary>A file the server made of the book, as it is</summary>
    private static FileStreamHttpResult SendCopy(HttpContext context, BookFileInfo info, string path, string contentType, string fileName)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var file = new FileInfo(path);
        context.Response.Headers.CacheControl = PageService.CacheControl;
        ForgetAfterWholeDownload(context, path);
        return TypedResults.Stream(Hashed(context, info, stream), contentType, fileName, lastModified: file.LastWriteTimeUtc, entityTag: EntityTag(file), enableRangeProcessing: true);
    }

    private static EntityTagHeaderValue EntityTag(FileInfo file) =>
        new("\"" + file.Length.ToString("x", CultureInfo.InvariantCulture) + "-" + file.LastWriteTimeUtc.Ticks.ToString("x", CultureInfo.InvariantCulture) + "\"");

    private static PhysicalFileHttpResult Send(HttpContext context, string path, string contentType, string fileName)
    {
        var file = new FileInfo(path);
        context.Response.Headers.CacheControl = PageService.CacheControl;
        ForgetAfterWholeDownload(context, path);
        return TypedResults.PhysicalFile(path, contentType, fileName, lastModified: file.LastWriteTimeUtc,
            entityTag: EntityTag(file), enableRangeProcessing: true);
    }
}
