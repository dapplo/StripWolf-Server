using StripWolf.Server.Application.Helpers;
using StripWolf.Server.Application.Updates;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// The choice on the first page (docs/helpers.md): a new installation can help another server instead of being one. Anonymous like the
/// claim and open only as long as that is, and only to the computer the program runs on. The helper itself answers the same path with
/// its own endpoints (HelperMode in the host).
/// </summary>
public static class HelperModeEndpoints
{
    /// <summary>Time for the answer to reach the browser</summary>
    private static readonly TimeSpan RestartDelay = TimeSpan.FromMilliseconds(500);

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/stripwolf/v1/helper-mode", async (HttpContext context, IUserRepository users, IServerInstallation installation) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new HelperModeDto(false, await CanChooseAsync(context, users, installation), null));
        }).AllowAnonymous();

        app.MapPost("/api/stripwolf/v1/helper-mode", async (HttpContext context, IUserRepository users, IServerInstallation installation, HelperChoice choice, ServerRestart restart) =>
        {
            if (!context.Request.IsXmlHttpRequest() || !await CanChooseAsync(context, users, installation))
            {
                throw new ServiceException(ServiceError.Forbidden, "Only a new server can become a helper, on the computer it runs on");
            }
            choice.BeHelper();
            restart.Request(RestartDelay);
            return Results.Accepted();
        }).AllowAnonymous();
    }

    private static async Task<bool> CanChooseAsync(HttpContext context, IUserRepository users, IServerInstallation installation) =>
        LocalRequests.IsLocal(context) && installation.Describe().Kind != InstallationKind.Container && await users.CountAsync(context.RequestAborted) == 0;
}
