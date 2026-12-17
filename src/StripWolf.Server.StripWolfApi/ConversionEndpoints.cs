using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Contracts.StripWolf;
using System.Globalization;
using Microsoft.Net.Http.Headers;
using StripWolf.Server.Domain.Formats;

namespace StripWolf.Server.StripWolfApi;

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
                throw new ServiceException(ServiceError.Conflict, "Only PDFs, comic EPUBs, solid RAR/7z archives and ACBF files can be converted to CBZ");
            }
            var status = conversions.Request(book.Info, ConversionPriority.Requested);
            context.Response.Headers.CacheControl = "no-store";
            if (status.State == ConversionService.StateReady)
            {
                return TypedResults.Ok(status.ToDto());
            }
            context.Response.Headers.RetryAfter = RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            return TypedResults.Accepted($"/api/stripwolf/v1/books/{book.Info.Id}/conversion", status.ToDto());
        }).RequireAuthorization(Policies.FileDownload);
    }

    /// <summary>
    /// <c>GET books/{id}/file?format=cbz</c>: the book as CBZ, with its details in the ComicInfo.xml. A CBZ book is sent as its own file; a PDF or comic EPUB sends the CBZ the server
    /// made (stored in the library's write folder by a library conversion, else from the conversion cache), or 202 with the state while it is being made.
    /// </summary>
    public static async Task<IResult> CbzAsync(string id, HttpContext context)
    {
        var services = context.RequestServices;
        var pages = services.GetRequiredService<PageService>();
        var conversions = services.GetRequiredService<ConversionService>();
        var user = context.CurrentUser();
        var book = await pages.ResolveAsync(id, user.Access, context.RequestAborted);
        if (!context.User.IsInRole(UserRoles.FileDownload))
        {
            throw ServiceException.Forbidden();
        }
        if (BookFormats.FromMediaType(book.Info.MediaType) == BookFormat.Cbz)
        {
            return await BookDownloads.CbzWithDetailsAsync(context, book, book.Path);
        }
        if (PdfPages.StoredFile(book.Info) is { } stored)
        {
            return await BookDownloads.CbzWithDetailsAsync(context, book, stored);
        }
        if (!ConversionService.CanConvert(book.Info))
        {
            throw new ServiceException(ServiceError.Conflict, book.Info.ContentKind == "TEXT"
                ? "This is a text book; it is not converted to CBZ"
                : "Only PDFs, comic EPUBs, solid RAR/7z archives and ACBF files can be converted to CBZ");
        }
        if (services.GetRequiredService<PdfPages>().ConvertedFile(book.Info) is { } file)
        {
            return await BookDownloads.CbzWithDetailsAsync(context, book, file);
        }
        var status = conversions.Request(book.Info, ConversionPriority.Requested);
        if (status.State == ConversionService.StateFailed)
        {
            throw new ServiceException(ServiceError.UnprocessableEntity, "The conversion failed: " + status.Error);
        }
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.RetryAfter = RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        return TypedResults.Accepted($"/api/stripwolf/v1/books/{book.Info.Id}/conversion", status.ToDto());
    }

    /// <summary>
    /// <c>GET books/{id}/renditions</c>: the ways to download the book, the default first. A CBZ book has only its own file; a PDF,
    /// comic EPUB, solid archive or ACBF file also has its CBZ (the one the server stored, or the one in the conversion cache, or one
    /// still to be made, with its conversion state). Nothing is converted or read here.
    /// </summary>
    public static async Task<IResult> RenditionsAsync(string id, HttpContext context)
    {
        var services = context.RequestServices;
        var pages = services.GetRequiredService<PageService>();
        var conversions = services.GetRequiredService<ConversionService>();
        var user = context.CurrentUser();
        var book = await pages.ResolveAsync(id, user.Access, context.RequestAborted);
        var info = book.Info;
        var file = $"api/stripwolf/v1/books/{Uri.EscapeDataString(info.Id)}/file";
        var mediaType = string.IsNullOrEmpty(info.MediaType) ? "application/octet-stream" : info.MediaType;
        var stored = PdfPages.StoredFile(info) is not null;
        var original = new RenditionDto(BookRenditions.Original, mediaType, Path.GetFileName(book.Path), info.FileSize, ConversionService.StateReady,
            !stored, file + "?rendition=" + BookRenditions.Original);
        var list = new List<RenditionDto>();
        if (stored || ConversionService.CanConvert(info))
        {
            var status = conversions.GetStatus(info);
            var state = status.State == ConversionService.StateUnsupported ? ConversionService.StateNone : status.State;
            list.Add(new RenditionDto(BookRenditions.Cbz, BookFormats.ZipMediaType, info.Name + ".cbz",
                state == ConversionService.StateReady ? status.Size : null, state, stored, file + "?rendition=" + BookRenditions.Cbz));
        }
        list.Insert(stored ? 1 : 0, original);
        context.Response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new BookRenditionsDto(info.Id, list));
    }
}
