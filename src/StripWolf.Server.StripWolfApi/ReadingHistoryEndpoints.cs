using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// What the caller read and when (docs/stripwolf-api.md, "Reading history"). Entries come with the read progress; here they are listed
/// and removed.
/// </summary>
public static class ReadingHistoryEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/stripwolf/v1/reading-history");

        group.MapGet("", async (HttpContext context, IReadingHistoryRepository history) =>
        {
            var user = context.CurrentUser();
            var page = await history.ListAsync(user.Id, user.Access, Http.Paging(context, withSort: false), context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(page.ToDto(entry => new ReadingHistoryDto(entry.Id, Http.Restrict(entry.Book, user), entry.Started, entry.Ended, entry.FromPage, entry.ToPage, entry.Completed)));
        });

        group.MapDelete("/{id}", async (string id, HttpContext context, IReadingHistoryRepository history) =>
            await history.DeleteAsync(context.CurrentUser().Id, id, context.RequestAborted) > 0 ? TypedResults.NoContent() : throw ServiceException.NotFound());

        group.MapDelete("", async (HttpContext context, IReadingHistoryRepository history) =>
        {
            await history.DeleteAsync(context.CurrentUser().Id, null, context.RequestAborted);
            return TypedResults.NoContent();
        });
    }
}
