using StripWolf.Server.Application.Updates;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// The server's own resources for admins (docs/stripwolf-api.md, "Server status"): <c>GET server</c> (memory, processor time, the
/// database and the data folder) and <c>POST server/trim</c> ("Free memory now": the idle trim, at once). <c>GET server</c> is not
/// counted as activity (<see cref="ActivityMiddleware"/>), so watching the numbers changes none of them.
/// The updates (docs/stripwolf-api.md, "Updates"): <c>GET server/update</c> (what the last check found), <c>POST server/update/check</c>
/// (ask GitHub now) and <c>POST server/update/install</c> (a standalone download installs a newer version and restarts into it).
/// The database cleanup (docs/stripwolf-api.md, "Database cleanup"): <c>GET server/database</c> (the file, the free room in it, the
/// last cleanup) and <c>POST server/database/cleanup</c> (runs the daily cleanup at once and gives back every free page).
/// The recently added and updated lists (docs/stripwolf-api.md, "Recent lists"): <c>GET server/recent-lists</c> (when they were
/// cleared), <c>POST server/recent-lists/clear</c> and <c>POST server/recent-lists/restore</c>.
/// The setup wizard (docs/stripwolf-api.md, "Setup wizard"): <c>GET</c> and <c>PUT server/setup</c> (how far it is).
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

        group.MapGet("/database", async (HttpContext context, DatabaseCleanup cleanup) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(ToDto(await cleanup.StatusAsync(context.RequestAborted)));
        });

        // what a person asks for runs at once on the quick lane, also while the background work is paused
        group.MapPost("/database/cleanup", async (HttpContext context, DatabaseCleanup cleanup, TaskQueue queue) =>
        {
            cleanup.Queued();
            queue.Enqueue(new MaintenanceTask(Manual: true));
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Accepted((string?)null, ToDto(await cleanup.StatusAsync(context.RequestAborted)));
        });

        group.MapGet("/recent-lists", async (HttpContext context, RecentLists recent) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new RecentListsDto(await recent.ClearedAsync(context.RequestAborted)));
        });

        group.MapPost("/recent-lists/clear", async (HttpContext context, RecentLists recent) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new RecentListsDto(await recent.ClearAsync(context.RequestAborted)));
        });

        group.MapPost("/recent-lists/restore", async (HttpContext context, RecentLists recent) =>
        {
            await recent.RestoreAsync(context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new RecentListsDto(null));
        });

        group.MapGet("/setup", async (HttpContext context, FirstSetup setup) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(ToDto(await setup.GetAsync(context.RequestAborted)));
        });

        group.MapPut("/setup", async (HttpContext context, FirstSetup setup) =>
        {
            var body = await Http.ReadJsonAsync<FirstSetupDto>(context);
            await (body.State switch
            {
                FirstSetupStates.Started => setup.StartAsync(body.Step, context.RequestAborted),
                FirstSetupStates.Done => setup.FinishAsync(context.RequestAborted),
                _ => throw ServiceException.BadRequest($"state must be {FirstSetupStates.Started} or {FirstSetupStates.Done}"),
            });
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(ToDto(await setup.GetAsync(context.RequestAborted)));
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

    private static FirstSetupDto ToDto(FirstSetupStatus status) => new(status.State switch
    {
        FirstSetupState.New => FirstSetupStates.New,
        FirstSetupState.Started => FirstSetupStates.Started,
        _ => FirstSetupStates.Done,
    }, status.Step);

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

    private static DatabaseCleanupStatusDto ToDto(DatabaseCleanupStatus status) => new(
        status.File.Bytes,
        status.File.FreeBytes,
        status.File.WalBytes,
        status.LastDaily,
        status.Queued,
        status.Running,
        status.Last is { } run
            ? new DatabaseCleanupRunDto(run.Started, run.Finished, run.Manual, run.PrunedChanges,
                run.Compaction?.Outcome switch
                {
                    null => null,
                    DatabaseCompactionOutcome.Incremental => "INCREMENTAL",
                    DatabaseCompactionOutcome.Rebuilt => "REBUILT",
                    DatabaseCompactionOutcome.NoDiskSpace => "NO_DISK_SPACE",
                    _ => "NOT_NEEDED",
                },
                run.Compaction?.BytesBefore ?? 0, run.Compaction?.BytesAfter ?? 0, run.Error)
            : null);

    private static UpdateReleaseDto ToDto(UpdateRelease release) =>
        new(release.Version.Text, release.Name, release.PreRelease, release.Published, release.Notes, release.PageUrl);
}
