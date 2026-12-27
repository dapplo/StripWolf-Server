using System.Globalization;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// The conversion worker for admins (docs/stripwolf-api.md, "Conversions"): <c>GET conversions</c> (queue, current book, failures,
/// the converted cache), <c>GET conversions/history</c> (finished conversions) and <c>POST conversions/{bookId}</c> ("convert now" and "retry"). Books and failures of libraries outside the
/// admin's own access are not shown (the counts are server-wide). <c>library_id</c> keeps one library's books.
/// </summary>
public static class ConversionAdminEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Api.AdminPrefix + "/conversions").RequireAuthorization(Policies.Admin);

        group.MapGet("", async (HttpContext context, ConversionService conversions, ILibraryRepository libraries, string? library_id) =>
        {
            var visible = (await libraries.ListAsync(context.CurrentUser().Access, context.RequestAborted)).Select(library => library.Id).ToHashSet(StringComparer.Ordinal);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok((await conversions.GetOverviewAsync(visible.Contains, string.IsNullOrEmpty(library_id) ? null : library_id, context.RequestAborted)).ToDto());
        });

        // the finished conversions, newest first: what, why, where the CBZ went, how long it took (?before= the previous page's nextBefore)
        group.MapGet("/history", async (HttpContext context, ILibraryRepository libraries, IConversionHistoryRepository history, long? before, int? size, string? library_id) =>
        {
            var visible = (await libraries.ListAsync(context.CurrentUser().Access, context.RequestAborted)).ToDictionary(library => library.Id, library => library.Name, StringComparer.Ordinal);
            var page = await history.ListAsync(string.IsNullOrEmpty(library_id) ? visible.Keys : visible.Keys.Where(id => id == library_id).ToList(), before, Math.Clamp(size ?? 50, 1, 200), context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok((page with
            {
                Content = page.Content.Select(entry => entry with
                {
                    LibraryName = visible.GetValueOrDefault(entry.LibraryId) ?? "",
                }).ToList(),
            }).ToDto());
        });

        // what replacing the originals of converted books would do, per library that has some (docs/architecture.md, "Replacing the originals")
        group.MapGet("/originals", async (HttpContext context, ILibraryRepository libraries, OriginalsService originals, string? library_id) =>
        {
            var visible = await libraries.ListAsync(context.CurrentUser().Access, context.RequestAborted);
            var list = await originals.ListAsync(visible.Where(library => string.IsNullOrEmpty(library_id) || library.Id == library_id), context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(list.ConvertAll(found => new LibraryOriginalsDto(found.Library.Id, found.Library.Name, found.Books, found.SmallerCopies,
                found.OriginalBytes, found.ConvertedBytes, found.ReadOnly, found.Running)));
        });

        // deletes those originals for good, in the background (202)
        group.MapPost("/originals/{libraryId}/replace", async (string libraryId, HttpContext context, ILibraryRepository libraries, OriginalsService originals) =>
        {
            var library = await libraries.GetAsync(libraryId, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            await originals.StartAsync(library, context.RequestAborted);
            return TypedResults.Accepted((string?)null);
        });

        // ?raisedLimits=true: "Try anyway" for a conversion that failed on a PDF limit (PdfLimits.Raised, this once)
        group.MapPost("/{bookId}", async Task<IResult> (string bookId, HttpContext context, ConversionService conversions, IBookRepository books, bool? raisedLimits) =>
        {
            var user = context.CurrentUser();
            if (await books.GetFileInfoAsync(bookId, Http.ById(user), context.RequestAborted) is null)
            {
                throw ServiceException.NotFound();
            }
            var status = await conversions.ConvertNowAsync(bookId, raisedLimits ?? false, context.RequestAborted) ?? throw ServiceException.NotFound();
            if (status.State == ConversionService.StateUnsupported)
            {
                throw new ServiceException(ServiceError.Conflict, "Only READY PDFs and comic EPUBs can be converted to CBZ");
            }
            context.Response.Headers.CacheControl = "no-store";
            if (status.State == ConversionService.StateReady)
            {
                return TypedResults.Ok(status.ToDto());
            }
            context.Response.Headers.RetryAfter = ConversionEndpoints.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            return TypedResults.Accepted($"/api/stripwolf/v1/books/{bookId}/conversion", status.ToDto());
        });
    }
}
