using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Infrastructure;

namespace StripWolf.Server.Endpoints;

/// <summary>
/// The server's own resources for admins (docs/stripwolf-api.md, "Server status"): <c>GET server</c> (memory, processor time, the
/// database and the data folder) and <c>POST server/trim</c> ("Free memory now": the idle trim, at once). <c>GET server</c> is not
/// counted as activity (<see cref="ActivityMiddleware"/>), so watching the numbers changes none of them.
/// </summary>
public static class ServerEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/stripwolf/v1/server").RequireAuthorization(Composition.Policies.Admin);

        group.MapGet("", (HttpContext context, ServerStatus status) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(status.Get().ToDto());
        });

        group.MapPost("/trim", async (HttpContext context, ServerStatus status) =>
        {
            await status.TrimAsync(context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(status.Get().ToDto());
        });
    }
}
