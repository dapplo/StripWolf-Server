using StripWolf.Server.Domain;
using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Contracts.Komga;
using System.Globalization;
using StripWolf.Server.Conversion;
using StripWolf.Server.Persistence.Repositories;
using StripWolf.Server.Infrastructure;
using StripWolf.Server.Security;

namespace StripWolf.Server.Endpoints;

/// <summary>
/// The conversion worker for admins (docs/stripwolf-api.md, "Conversions"): <c>GET conversions</c> (queue, current book, failures,
/// the converted cache), <c>GET conversions/history</c> (finished conversions) and <c>POST conversions/{bookId}</c> ("convert now" and "retry"). Books and failures of libraries outside the
/// admin's own access are not shown (the counts are server-wide).
/// </summary>
public static class ConversionAdminEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/stripwolf/v1/conversions").RequireAuthorization(Composition.Policies.Admin);

        group.MapGet("", async (HttpContext context, ConversionService conversions, ILibraryRepository libraries) =>
        {
            var visible = (await libraries.ListAsync(context.CurrentUser().Access, context.RequestAborted)).Select(library => library.Id).ToHashSet(StringComparer.Ordinal);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok((await conversions.GetOverviewAsync(visible.Contains, context.RequestAborted)).ToDto());
        });

        // the finished conversions, newest first: what, why, where the CBZ went, how long it took (?before= the previous page's nextBefore)
        group.MapGet("/history", async (HttpContext context, ILibraryRepository libraries, IConversionHistoryRepository history, long? before, int? size) =>
        {
            var visible = (await libraries.ListAsync(context.CurrentUser().Access, context.RequestAborted)).ToDictionary(library => library.Id, library => library.Name, StringComparer.Ordinal);
            var page = await history.ListAsync(visible.Keys, before, Math.Clamp(size ?? 50, 1, 200), context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok((page with
            {
                Content = page.Content.Select(entry => entry with
                {
                    LibraryName = visible.GetValueOrDefault(entry.LibraryId) ?? "",
                }).ToList(),
            }).ToDto());
        });

        group.MapPost("/{bookId}", async Task<IResult> (string bookId, HttpContext context, ConversionService conversions, IBookRepository books) =>
        {
            var user = context.CurrentUser();
            if (await books.GetFileInfoAsync(bookId, Http.ById(user), context.RequestAborted) is null)
            {
                throw ApiException.NotFound();
            }
            var status = await conversions.ConvertNowAsync(bookId, context.RequestAborted) ?? throw ApiException.NotFound();
            if (status.State == ConversionService.StateUnsupported)
            {
                throw new ApiException(StatusCodes.Status409Conflict, "Only READY PDFs and comic EPUBs can be converted to CBZ");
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
