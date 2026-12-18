using System.Globalization;
using System.Net.Http.Headers;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// The sync source API (docs/remote-sync.md, docs/stripwolf-api.md "Sync source"): another StripWolf Server copies books from this
/// one with the API key of a user who has SERVER_SYNC (admins always may). Only the libraries an admin shares for syncing
/// (<c>remotes/settings</c>) that the user can see are offered, with the user's content restrictions. Lists are paged by id; files go
/// out at most at the upload speed limit and can be resumed (<c>Range: bytes=N-</c>). Folders are names, never server paths.
/// </summary>
public static class SyncSourceEndpoints
{
    public const int MaxBookPage = 1000;
    public const int MaxSeriesPage = 500;

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/stripwolf/v1/sync-source").RequireAuthorization(Policies.ServerSync);

        group.MapGet("", async (HttpContext context, ISyncSourceRepository source) =>
        {
            var libraries = await source.LibrariesAsync(context.CurrentUser().Access, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new SyncSourceDto("StripWolf", ServerVersion.Current,
                libraries.Select(library => new SyncSourceLibraryDto(library.Id, library.Name, library.Books, library.Bytes)).ToList()));
        });

        group.MapGet("/series", async (HttpContext context, ISyncSourceRepository source, string? search, string? after, int? size) =>
        {
            var limit = Math.Clamp(size ?? 100, 1, MaxSeriesPage);
            var list = await source.SeriesAsync(context.CurrentUser().Access, Http.Values(context, "libraryId"), search is { Length: > 200 } ? search[..200] : search, after, limit, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new SyncSourcePageDto<SyncSourceSeriesDto>(
                list.Select(series => new SyncSourceSeriesDto(series.Id, series.LibraryId, series.Title, series.Books, series.Labels)).ToList(),
                list.Count == limit ? list[^1].Id : null));
        });

        group.MapGet("/books", async (HttpContext context, ISyncSourceRepository source, string? seriesId, string? after, int? size) =>
        {
            var limit = Math.Clamp(size ?? MaxBookPage, 1, MaxBookPage);
            var list = await source.BooksAsync(context.CurrentUser().Access, Http.Values(context, "libraryId"), string.IsNullOrEmpty(seriesId) ? null : seriesId, after, limit,
                context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new SyncSourcePageDto<SyncSourceBookDto>(
                list.Select(book => new SyncSourceBookDto(book.Id, book.SeriesId, book.LibraryId, book.SeriesTitle, book.Folder, book.FileName, book.Size,
                    book.Hash, book.Isbn, book.Oneshot)).ToList(),
                list.Count == limit ? list[^1].Id : null));
        });

        // covers, so an admin picking books to import sees them (only of what is shared, like the lists)
        group.MapGet("/series/{id}/thumbnail", async Task<IResult> (string id, HttpContext context, ISyncSourceRepository source, IThumbnailRepository thumbnails) =>
        {
            var user = context.CurrentUser();
            if (!await source.IsSharedSeriesAsync(id, user.Access, context.RequestAborted))
            {
                return ApiErrorResult.NotFound();
            }
            return Thumbnails.Serve(context, await thumbnails.GetSeriesCoverAsync(id, user.Id, user.Access, context.RequestAborted));
        });

        group.MapGet("/books/{id}/thumbnail", async Task<IResult> (string id, HttpContext context, ISyncSourceRepository source, IThumbnailRepository thumbnails) =>
        {
            var user = context.CurrentUser();
            if (await source.FileAsync(id, user.Access, context.RequestAborted) is null)
            {
                return ApiErrorResult.NotFound();
            }
            return Thumbnails.Serve(context, await thumbnails.GetBookCoverAsync(id, Http.ById(user), context.RequestAborted));
        });

        group.MapGet("/books/{id}/file", async Task<IResult> (string id, HttpContext context, ISyncSourceRepository source, SyncBandwidth bandwidth, IComicFiles comicFiles, ILoggerFactory logs) =>
        {
            var file = await source.FileAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            FileStream stream;
            try
            {
                stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw ServiceException.NotFound("The file cannot be read");
            }
            await using (stream)
            {
                var length = stream.Length;
                long start = 0;
                if (RangeStart(context.Request.Headers.Range.ToString()) is { } from)
                {
                    if (from >= length)
                    {
                        context.Response.Headers.ContentRange = $"bytes */{length.ToString(CultureInfo.InvariantCulture)}";
                        return Results.StatusCode(StatusCodes.Status416RangeNotSatisfiable);
                    }
                    start = from;
                    context.Response.StatusCode = StatusCodes.Status206PartialContent;
                    context.Response.Headers.ContentRange = new ContentRangeHeaderValue(start, length - 1, length).ToString();
                }
                stream.Position = start;
                context.Response.ContentType = "application/octet-stream";
                context.Response.ContentLength = length - start;
                context.Response.Headers.AcceptRanges = "bytes";
                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileNameStar = file.FileName }.ToString();
                try
                {
                    await SyncBandwidth.CopyAsync(stream, context.Response.Body, bandwidth.Upload, null, context.RequestAborted);
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    // the other server went away; it resumes with a range
                }
                catch (IOException exception)
                {
                    logs.CreateLogger("StripWolf.Server.SyncSource").LogInformation("Sending {File} to another server stopped: {Reason}", file.FileName, exception.Message);
                }
                // the other server has (most of) it now: the file must not stay in the operating system's cache, which Docker and
                // Synology count as this container's memory
                comicFiles.ForgetCachedFile(file.Path);
                return Results.Empty;
            }
        });
    }

    /// <summary>The start of a <c>bytes=N-</c> range (the only form a sync asks for); null for none or any other form</summary>
    internal static long? RangeStart(string header)
    {
        if (!header.StartsWith("bytes=", StringComparison.Ordinal) || !header.EndsWith('-'))
        {
            return null;
        }
        var number = header.AsSpan(6, header.Length - 7);
        return long.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var start) ? start : null;
    }
}
