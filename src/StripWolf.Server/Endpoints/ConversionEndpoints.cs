using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Contracts.Komga;
using System.Globalization;
using Microsoft.Net.Http.Headers;
using StripWolf.Server.Domain;
using StripWolf.Server.Conversion;
using StripWolf.Server.Domain.Formats;
using StripWolf.Server.Application.ComicFiles;
using StripWolf.Server.Files.Formats;
using StripWolf.Server.Persistence;
using StripWolf.Server.Persistence.Repositories;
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

        group.MapGet("/{id}/conversion", async (string id, HttpContext context, PageService pages, ConversionService conversions) =>
        {
            var user = context.CurrentUser();
            var book = await pages.ResolveAsync(id, user.Access, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(conversions.GetStatus(book.Info).ToDto());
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
                return TypedResults.Ok(status.ToDto());
            }
            context.Response.Headers.RetryAfter = RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            return TypedResults.Accepted($"/api/stripwolf/v1/books/{book.Info.Id}/conversion", status.ToDto());
        }).RequireAuthorization(Composition.Policies.FileDownload);
    }

    /// <summary>
    /// <c>GET books/{id}/file?format=cbz</c>: the book as CBZ. A CBZ book is sent as it is; a PDF or comic EPUB sends the CBZ the server
    /// made (stored in the library's write folder by a library conversion, else from the conversion cache), or 202 with the state while it is being made.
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
        if (PdfPages.StoredFile(book.Info) is { } stored)
        {
            return Send(context, stored, book.Info.Name);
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
        return TypedResults.Accepted($"/api/stripwolf/v1/books/{book.Info.Id}/conversion", status.ToDto());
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
