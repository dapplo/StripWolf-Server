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
/// </summary>
public static class BookDownloads
{
    /// <summary>The default download: the stored CBZ when there is one, else the book's own file</summary>
    public static PhysicalFileHttpResult Default(HttpContext context, ReadableBook book) =>
        PdfPages.StoredFile(book.Info) is { } stored ? Cbz(context, stored, book.Info.Name) : Original(context, book);

    /// <summary>The book's own file</summary>
    public static PhysicalFileHttpResult Original(HttpContext context, ReadableBook book)
    {
        var contentType = string.IsNullOrEmpty(book.Info.MediaType) ? "application/octet-stream" : book.Info.MediaType;
        return Send(context, book.Path, contentType, Path.GetFileName(book.Path));
    }

    /// <summary>A CBZ made from the book (<paramref name="path"/>), sent as <c>{name}.cbz</c></summary>
    public static PhysicalFileHttpResult Cbz(HttpContext context, string path, string name) =>
        Send(context, path, BookFormats.ZipMediaType, name + ".cbz");

    private static PhysicalFileHttpResult Send(HttpContext context, string path, string contentType, string fileName)
    {
        var file = new FileInfo(path);
        var etag = "\"" + file.Length.ToString("x", CultureInfo.InvariantCulture) + "-" + file.LastWriteTimeUtc.Ticks.ToString("x", CultureInfo.InvariantCulture) + "\"";
        context.Response.Headers.CacheControl = PageService.CacheControl;
        if (string.IsNullOrEmpty(context.Request.Headers.Range.ToString()) && context.RequestServices.GetService<IComicFiles>() is { } comicFiles)
        {
            context.Response.OnCompleted(() =>
            {
                comicFiles.ForgetCachedFile(path);
                return Task.CompletedTask;
            });
        }
        return TypedResults.PhysicalFile(path, contentType, fileName, lastModified: file.LastWriteTimeUtc,
            entityTag: new EntityTagHeaderValue(etag), enableRangeProcessing: true);
    }
}
