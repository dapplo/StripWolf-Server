using System.Globalization;
using Microsoft.Net.Http.Headers;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Conversion;
using StripWolf.Server.Core.Formats;
using StripWolf.Server.Data;
using StripWolf.Server.Data.Repositories;
using StripWolf.Server.Infrastructure;
using StripWolf.Server.Reading;
using StripWolf.Server.Scanning;
using StripWolf.Server.Security;

namespace StripWolf.Server.Endpoints;

/// <summary>
/// PDFs, comic EPUBs and solid RAR/7z archives as CBZ (docs/stripwolf-api.md, "CBZ from PDF and EPUB"): <c>GET books/{id}/file?format=cbz</c> (200 with
/// the CBZ, or 202 while it is being made), <c>GET books/{id}/conversion</c> (state), <c>POST books/{id}/conversion</c> (start).
/// Access is checked like every book request (a hidden book is a 404); downloading and starting a conversion need FILE_DOWNLOAD.
/// </summary>
public static class ConversionEndpoints
{
    /// <summary>Seconds a client should wait before asking again while a conversion runs</summary>
    public const int RetryAfterSeconds = 2;

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/stripwolf/v1/books");

        group.MapGet("/{id}/conversion", async (string id, HttpContext context, PageService pages, ConversionService conversions,
            ConversionRepository records, BookRepository books) =>
        {
            var user = context.CurrentUser();
            var book = await pages.ResolveAsync(id, user.Access, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            if (await LibraryConvertedAsync(book.Info, user, records, books, pages, context.RequestAborted) is { } converted)
            {
                return TypedResults.Ok(new ConversionStatusDto(id, ConversionService.StateReady, book.Info.PageCount, book.Info.PageCount, new FileInfo(converted.Path).Length));
            }
            return TypedResults.Ok(conversions.GetStatus(book.Info));
        });

        group.MapPost("/{id}/conversion", async Task<IResult> (string id, HttpContext context, PageService pages, ConversionService conversions) =>
        {
            var user = context.CurrentUser();
            var book = await pages.ResolveAsync(id, user.Access, context.RequestAborted);
            if (!ConversionService.CanConvert(book.Info))
            {
                throw new ApiException(StatusCodes.Status409Conflict, "Only PDFs, comic EPUBs, solid RAR/7z archives and ACBF files can be converted to CBZ");
            }
            var status = conversions.Request(book.Info, ConversionPriority.Requested);
            context.Response.Headers.CacheControl = "no-store";
            if (status.State == ConversionService.StateReady)
            {
                return TypedResults.Ok(status);
            }
            context.Response.Headers.RetryAfter = RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            return TypedResults.Accepted($"/api/stripwolf/v1/books/{book.Info.Id}/conversion", status);
        }).RequireAuthorization(Composition.Policies.FileDownload);
    }

    /// <summary>
    /// <c>GET books/{id}/file?format=cbz</c>: the book as CBZ. A CBZ book is sent as it is; a PDF or comic EPUB sends the CBZ the server
    /// made (from a library conversion the caller can see, else from the conversion cache), or 202 with the state while it is being made.
    /// </summary>
    public static async Task<IResult> CbzAsync(string id, HttpContext context)
    {
        var services = context.RequestServices;
        var pages = services.GetRequiredService<PageService>();
        var conversions = services.GetRequiredService<ConversionService>();
        var user = context.CurrentUser();
        if (!string.Equals(context.Request.Query["format"].ToString(), "cbz", StringComparison.OrdinalIgnoreCase))
        {
            throw ApiException.BadRequest("Unknown format; only format=cbz is supported");
        }
        var book = await pages.ResolveAsync(id, user.Access, context.RequestAborted);
        if (!context.User.IsInRole(UserRoles.FileDownload))
        {
            throw ApiException.Forbidden();
        }
        if (BookFormats.FromMediaType(book.Info.MediaType) == BookFormat.Cbz)
        {
            return Send(context, book.Path, book.Info.Name);
        }
        var converted = await LibraryConvertedAsync(book.Info, user, services.GetRequiredService<ConversionRepository>(), services.GetRequiredService<BookRepository>(),
            pages, context.RequestAborted);
        if (converted is not null)
        {
            return Send(context, converted.Path, book.Info.Name);
        }
        if (!ConversionService.CanConvert(book.Info))
        {
            throw new ApiException(StatusCodes.Status409Conflict, book.Info.ContentKind == "TEXT"
                ? "This is a text book; it is not converted to CBZ"
                : "Only PDFs, comic EPUBs, solid RAR/7z archives and ACBF files can be converted to CBZ");
        }
        if (services.GetRequiredService<PdfPages>().ConvertedFile(book.Info) is { } file)
        {
            return Send(context, file, book.Info.Name);
        }
        var status = conversions.Request(book.Info, ConversionPriority.Requested);
        if (status.State == ConversionService.StateFailed)
        {
            throw new ApiException(StatusCodes.Status422UnprocessableEntity, "The conversion failed: " + status.Error);
        }
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.RetryAfter = RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        return TypedResults.Accepted($"/api/stripwolf/v1/books/{book.Info.Id}/conversion", status);
    }

    /// <summary>The live CBZ a library conversion made from this book in its current state, when the caller can see it</summary>
    private static async Task<ReadableBook?> LibraryConvertedAsync(BookFileInfo info, AuthenticatedUser user, ConversionRepository records, BookRepository books,
        PageService pages, CancellationToken cancellationToken)
    {
        if (await records.FindConvertedAsync(info.Id, cancellationToken) is not { } converted
            || converted.Stamp is null
            || converted.Stamp != await records.GetStampAsync(info.Id, cancellationToken)
            || await books.GetFileInfoAsync(converted.BookId, user.Access, cancellationToken) is null)
        {
            return null;
        }
        try
        {
            return await pages.ResolveAsync(converted.BookId, user.Access, cancellationToken);
        }
        catch (ApiException)
        {
            return null;
        }
    }

    private static IResult Send(HttpContext context, string path, string name)
    {
        var file = new FileInfo(path);
        var etag = "\"" + file.Length.ToString("x", CultureInfo.InvariantCulture) + "-" + file.LastWriteTimeUtc.Ticks.ToString("x", CultureInfo.InvariantCulture) + "\"";
        context.Response.Headers.CacheControl = PageService.CacheControl;
        return TypedResults.PhysicalFile(path, "application/zip", name + ".cbz", lastModified: file.LastWriteTimeUtc,
            entityTag: new EntityTagHeaderValue(etag), enableRangeProcessing: true);
    }
}
