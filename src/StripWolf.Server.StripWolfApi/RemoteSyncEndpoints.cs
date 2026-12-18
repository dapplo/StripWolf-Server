using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// Syncing books from other servers, for admins (docs/remote-sync.md, docs/stripwolf-api.md "Remote sync"): the remotes, their
/// libraries and series, excluded series, runs ("Sync now", "Check only", cancel), the run reports and the settings (speed limits,
/// the libraries this server shares with other servers).
/// </summary>
public static class RemoteSyncEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Api.AdminPrefix + "/remotes").RequireAuthorization(Policies.Admin);

        group.MapGet("", async (HttpContext context, RemoteSyncService sync) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok((await sync.ListAsync(context.RequestAborted)).Select(ToDto).ToList());
        });

        group.MapPost("", async (HttpContext context, RemoteSyncService sync) =>
        {
            var body = await Http.ReadJsonAsync<SyncRemoteRequestDto>(context);
            var created = await sync.CreateAsync(ToDomain(body), context.RequestAborted);
            return TypedResults.Ok(ToDto(await sync.GetAsync(created.Id, context.RequestAborted)));
        });

        group.MapPost("/test", async (HttpContext context, RemoteSyncService sync) =>
        {
            var body = await Http.ReadJsonAsync<SyncRemoteTestDto>(context);
            context.Response.Headers.CacheControl = "no-store";
            try
            {
                var libraries = await sync.TestAsync(body.Kind, body.Url, body.ApiKey, body.RemoteId, context.RequestAborted);
                return TypedResults.Ok(new SyncRemoteTestResultDto(true, null, null, libraries.Select(ToDto).ToList()));
            }
            catch (RemoteException exception)
            {
                return TypedResults.Ok(new SyncRemoteTestResultDto(false, exception.Code, exception.Message, []));
            }
        });

        group.MapGet("/settings", async (HttpContext context, RemoteSyncService sync) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(ToDto(await sync.SettingsAsync(context.RequestAborted)));
        });

        group.MapPut("/settings", async (HttpContext context, RemoteSyncService sync) =>
        {
            var body = await Http.ReadJsonAsync<SyncSettingsDto>(context);
            var saved = await sync.SaveSettingsAsync(new SyncSettings(body.DownloadBytesPerSecond, body.UploadBytesPerSecond, body.SharedLibraryIds ?? []), context.RequestAborted);
            return TypedResults.Ok(ToDto(saved));
        });

        // the reports, newest first (?remoteId= one remote, ?before= the previous page's nextBefore)
        group.MapGet("/runs", async (HttpContext context, RemoteSyncService sync, string? remoteId, long? before, int? size) =>
        {
            var page = await sync.RunsAsync(string.IsNullOrEmpty(remoteId) ? null : remoteId, before, Math.Clamp(size ?? 50, 1, 200), context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new SyncRunPageDto(page.Content.Select(ToDto).ToList(), page.NextBefore));
        });

        group.MapGet("/runs/{runId:long}", async (long runId, HttpContext context, RemoteSyncService sync) =>
        {
            var (run, books) = await sync.RunAsync(runId, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new SyncRunDetailDto(ToDto(run), books.Select(book =>
                new SyncRunBookDto(book.RemoteBookId, book.Series, book.Name, book.Size, book.Result, book.Error, book.LocalBookId)).ToList()));
        });

        group.MapGet("/{id}", async (string id, HttpContext context, RemoteSyncService sync) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(ToDto(await sync.GetAsync(id, context.RequestAborted)));
        });

        group.MapPatch("/{id}", async (string id, HttpContext context, RemoteSyncService sync) =>
        {
            var body = await Http.ReadJsonAsync<SyncRemoteRequestDto>(context);
            await sync.UpdateAsync(id, ToDomain(body), context.RequestAborted);
            return TypedResults.Ok(ToDto(await sync.GetAsync(id, context.RequestAborted)));
        });

        group.MapDelete("/{id}", async (string id, HttpContext context, RemoteSyncService sync, RemoteImportService remoteImports) =>
        {
            await DeleteRemoteAsync(id, sync, remoteImports, context.RequestAborted);
            return TypedResults.NoContent();
        });

        group.MapGet("/{id}/libraries", async (string id, HttpContext context, RemoteSyncService sync) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok((await Remote(() => sync.RemoteLibrariesAsync(id, context.RequestAborted))).Select(ToDto).ToList());
        });

        group.MapGet("/{id}/series", async (string id, HttpContext context, RemoteSyncService sync, string? libraryId, string? search, string? cursor) =>
        {
            var (content, next) = await Remote(() => sync.RemoteSeriesAsync(id, libraryId, search is { Length: > 200 } ? search[..200] : search, cursor, context.RequestAborted));
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new RemoteSeriesPageDto(content.Select(choice =>
                new RemoteSeriesDto(choice.Series.Id, choice.Series.LibraryId, choice.Series.Title, choice.Series.Books, choice.Excluded)).ToList(), next));
        });

        group.MapGet("/{id}/exclusions", async (string id, HttpContext context, RemoteSyncService sync) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok((await sync.ExclusionsAsync(id, context.RequestAborted)).Select(ToDto).ToList());
        });

        group.MapPost("/{id}/exclusions", async (string id, HttpContext context, RemoteSyncService sync) =>
        {
            var body = await Http.ReadJsonAsync<SyncExclusionsRequestDto>(context);
            await sync.ExcludeAsync(id, (body.Series ?? []).Select(series => new SyncExclusion(series.SeriesId ?? "", series.Title ?? "", series.LibraryId ?? "", default)).ToList(), context.RequestAborted);
            return TypedResults.Ok((await sync.ExclusionsAsync(id, context.RequestAborted)).Select(ToDto).ToList());
        });

        group.MapPost("/{id}/exclusions/delete", async (string id, HttpContext context, RemoteSyncService sync) =>
        {
            var body = await Http.ReadJsonAsync<SyncExclusionsRequestDto>(context);
            await sync.IncludeAsync(id, (body.Series ?? []).Select(series => series.SeriesId ?? "").ToList(), context.RequestAborted);
            return TypedResults.Ok((await sync.ExclusionsAsync(id, context.RequestAborted)).Select(ToDto).ToList());
        });

        group.MapGet("/{id}/review", async (string id, HttpContext context, RemoteSyncService sync) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok((await sync.ReviewsAsync(id, context.RequestAborted)).Select(ToDto).ToList());
        });

        group.MapPost("/{id}/review", async (string id, HttpContext context, RemoteSyncService sync) =>
        {
            var body = await Http.ReadJsonAsync<SyncReviewRequestDto>(context);
            await sync.DecideAsync(id, (body.Decisions ?? []).Select(decision =>
                new SyncReviewDecision(decision.SeriesId ?? "", decision.Action ?? "", decision.LocalSeriesId, decision.LocalLibraryId)).ToList(), context.RequestAborted);
            return TypedResults.Ok((await sync.ReviewsAsync(id, context.RequestAborted)).Select(ToDto).ToList());
        });

        group.MapGet("/{id}/placements", async (string id, HttpContext context, RemoteSyncService sync) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok((await sync.PlacementsAsync(id, context.RequestAborted)).Select(ToDto).ToList());
        });

        group.MapPost("/{id}/placements/delete", async (string id, HttpContext context, RemoteSyncService sync) =>
        {
            var body = await Http.ReadJsonAsync<SyncSeriesIdsDto>(context);
            await sync.ForgetPlacementsAsync(id, body.SeriesIds ?? [], context.RequestAborted);
            return TypedResults.Ok((await sync.PlacementsAsync(id, context.RequestAborted)).Select(ToDto).ToList());
        });

        group.MapPost("/{id}/run", async (string id, HttpContext context, RemoteSyncService sync) =>
        {
            var body = context.Request.ContentLength is > 0 ? await Http.ReadJsonAsync<SyncRunRequestDto>(context) : new SyncRunRequestDto(false);
            var run = await sync.StartAsync(id, SyncTriggers.Manual, body.DryRun, context.RequestAborted);
            return TypedResults.Accepted($"/api/stripwolf/v1/admin/remotes/runs/{run.Id}", ToDto(run));
        });

        group.MapPost("/{id}/cancel", async (string id, RemoteSyncService sync) =>
            await sync.CancelAsync(id) ? Results.NoContent() : throw new ServiceException(ServiceError.Conflict, "No sync of this remote is queued or running"));
    }

    /// <summary>Deletes a remote server: its sync run and downloads stop, its sync settings, reports and picks go with it</summary>
    internal static async Task DeleteRemoteAsync(string id, RemoteSyncService sync, RemoteImportService remoteImports, CancellationToken cancellationToken)
    {
        await remoteImports.ForgetRemoteAsync(id, cancellationToken);
        await sync.DeleteAsync(id, cancellationToken);
    }

    /// <summary>A remote that cannot be read is a 502 with its error code</summary>
    internal static async Task<T> Remote<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (RemoteException exception)
        {
            throw new ServiceException(ServiceError.BadGateway, $"{exception.Code}: {exception.Message}");
        }
    }

    private static SyncRemoteRequest ToDomain(SyncRemoteRequestDto body) =>
        new(body.Name ?? "", body.Kind ?? "", body.Url ?? "", body.ApiKey, body.LibraryId, body.ScheduleHours, body.ExcludedLibraryIds ?? [],
            body.Libraries?.Select(map => new SyncLibraryMap(map.RemoteLibraryId ?? "", map.Name ?? "", map.LocalLibraryId, true)).ToList(),
            body.KeepInTarget, body.ReviewAll, body.SkipLabels, body.TagLabel, body.Sync);

    private static RemoteLibraryDto ToDto(RemoteLibraryChoice choice) =>
        new(choice.Library.Id, choice.Library.Name, choice.LocalLibraryId, !choice.Decided, choice.SuggestedLibraryId);

    private static SyncReviewDto ToDto(SyncReview review) => new(review.SeriesId, review.LibraryId, review.Title, review.Books, review.Bytes, review.Reason,
        review.TargetLibraryId, review.SuggestedSeriesId,
        review.Candidates.Select(candidate => new SyncCandidateDto(candidate.Id, candidate.Title, candidate.LibraryId, candidate.LibraryName, candidate.Writable)).ToList(),
        review.UpdatedDate);

    private static SyncPlacementDto ToDto(SyncPlacement placement) => new(placement.SeriesId, placement.Title, placement.LocalSeriesId, placement.LocalLibraryId,
        placement.Automatic, placement.LocalSeriesTitle, placement.LocalLibraryName, placement.CreatedDate);

    private static SyncExclusionDto ToDto(SyncExclusion exclusion) => new(exclusion.SeriesId, exclusion.Title, exclusion.LibraryId, exclusion.CreatedDate);

    private static SyncSettingsDto ToDto(SyncSettings settings) => new(settings.DownloadBytesPerSecond, settings.UploadBytesPerSecond, settings.SharedLibraryIds);

    private static SyncRemoteDto ToDto(SyncRemoteOverview overview)
    {
        var remote = overview.Remote;
        return new SyncRemoteDto(remote.Id, remote.Name, remote.Kind, remote.Url, remote.KeyHint, remote.LibraryId, remote.ScheduleHours,
            remote.ExcludedLibraryIds.ToList(), overview.Exclusions, overview.LastRun is { } run ? ToDto(run) : null, overview.NextRun,
            remote.CreatedDate, remote.LastModifiedDate,
            remote.Libraries.Select(map => new SyncLibraryMapDto(map.RemoteLibraryId, map.Name, map.LocalLibraryId, !map.Decided)).ToList(),
            remote.KeepInTarget, remote.ReviewAll, remote.SkipLabels, remote.TagLabel, overview.Waiting);
    }

    private static SyncRunDto ToDto(SyncRun run) => new(run.Id, run.RemoteId, run.RemoteName, run.Trigger, run.State, run.DryRun, run.QueuedDate,
        run.StartedDate, run.EndedDate, run.BooksSeen, run.BooksPresent, run.BooksExcluded, run.BooksMissing, run.BooksCopied, run.BooksFailed,
        run.BytesCopied, run.BytesMissing, run.Error, run.Seconds,
        run.Current is { } current ? new SyncCurrentBookDto(current.Series, current.Name, current.Bytes, current.Size) : null,
        run.BooksWaiting, run.SeriesWaiting, run.NewLibraries, run.WaitingFor);
}
