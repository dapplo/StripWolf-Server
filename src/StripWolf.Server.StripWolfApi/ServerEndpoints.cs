using StripWolf.Server.Application.Updates;
using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// The server's own resources for admins (docs/stripwolf-api.md, "Server status"): <c>GET server</c> (memory, processor time, the
/// database and the data folder) and <c>POST server/trim</c> ("Free memory now": the idle trim, at once). <c>GET server</c> is not
/// counted as activity (<see cref="ActivityMiddleware"/>), so watching the numbers changes none of them.
/// The updates (docs/stripwolf-api.md, "Updates"): <c>GET server/update</c> (what the last check found), <c>POST server/update/check</c>
/// (ask GitHub now) and <c>POST server/update/install</c> (a standalone download installs a newer version and restarts into it).
/// </summary>
public static class ServerEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Api.AdminPrefix + "/server").RequireAuthorization(Policies.Admin);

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

        group.MapGet("/update", (HttpContext context, UpdateService updates) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(ToDto(updates.Status()));
        });

        group.MapPost("/update/check", async (HttpContext context, UpdateService updates) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(ToDto(await updates.CheckAsync(context.RequestAborted)));
        });

        // Replaces the server's own program files: like a restore, it needs the password or a browser session, not an API key
        group.MapPost("/update/install", (UpdateInstallRequestDto request, UpdateService updates) =>
            TypedResults.Accepted((string?)null, ToDto(updates.StartInstall(request.Version ?? ""))))
            .RequirePasswordOrSession();
    }

    private static UpdateStatusDto ToDto(UpdateStatus status) => new(
        status.CurrentVersion,
        status.Installation.Kind switch
        {
            InstallationKind.Standalone => "STANDALONE",
            InstallationKind.Container => "CONTAINER",
            _ => "DEVELOPMENT",
        },
        status.Installation.Platform,
        status.Installation.Folder,
        status.Installation.CanInstall,
        status.Installation.Problem,
        status.CheckEnabled,
        status.PreReleases,
        status.LastCheck,
        status.LastCheckError,
        status.Checking,
        status.Newer.Count > 0,
        status.Latest is { } latest ? ToDto(latest) : null,
        [.. status.Newer.Select(ToDto)],
        new UpdateInstallDto(status.Install.Phase.ToString().ToUpperInvariant(), status.Install.Version, status.Install.Bytes, status.Install.TotalBytes,
            status.Install.Error),
        status.LastUpdate is { } last ? new UpdateOutcomeDto(last.FromVersion, last.ToVersion, last.At, last.Error) : null);

    private static UpdateReleaseDto ToDto(UpdateRelease release) =>
        new(release.Version.Text, release.Name, release.PreRelease, release.Published, release.Notes, release.PageUrl);
}
