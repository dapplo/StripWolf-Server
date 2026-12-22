using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// The caller's recent lists (docs/stripwolf-api.md, "Recent lists"): <c>GET recent</c> (from when on they show books and series),
/// <c>PUT recent/seen</c> (the caller has seen them) and <c>DELETE recent/seen</c> (as if never marked, the undo of a first mark). The lists themselves are
/// <c>books/new</c>, <c>series/new</c> and <c>series/updated</c>.
/// </summary>
public static class RecentEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/stripwolf/v1/recent");

        group.MapGet("", (HttpContext context, RecentLists recent) => StateAsync(context, recent));

        group.MapPut("/seen", async (HttpContext context, RecentLists recent) =>
        {
            var seen = await Http.ReadJsonAsync<RecentSeenDto>(context);
            await recent.MarkSeenAsync(context.CurrentUser().Id, seen.Until.UtcDateTime, context.RequestAborted);
            return await StateAsync(context, recent);
        });

        group.MapDelete("/seen", async (HttpContext context, RecentLists recent) =>
        {
            await recent.ForgetSeenAsync(context.CurrentUser().Id, context.RequestAborted);
            return await StateAsync(context, recent);
        });
    }

    private static async Task<IResult> StateAsync(HttpContext context, RecentLists recent)
    {
        var state = await recent.StateAsync(context.CurrentUser().Id, context.RequestAborted);
        context.Response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new RecentStateDto(state.Since, state.Seen, state.Now));
    }
}
