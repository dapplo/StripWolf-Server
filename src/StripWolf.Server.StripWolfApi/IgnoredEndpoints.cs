using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// The ignored files list (admins, docs/stripwolf-api.md "Ignored files"): <c>GET ignored</c>, <c>GET ignored/summary</c>,
/// <c>POST</c>/<c>DELETE ignored/{id}/include</c> and <c>POST</c>/<c>DELETE books/{id}/ignore</c>. Every call sees only the files of
/// the libraries the admin can see.
/// </summary>
public static class IgnoredEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Api.AdminPrefix).RequireAuthorization(Policies.Admin);

        group.MapGet("/ignored", async (HttpContext context, IIgnoredFileRepository ignored, TaskQueue queue, BackgroundPause pause) =>
        {
            var user = context.CurrentUser();
            var query = context.Request.Query;
            var reason = query["reason"].ToString();
            if (reason.Length > 0 && !IgnoredReasons.All.Contains(reason))
            {
                throw ServiceException.BadRequest("Unknown reason; use one of " + string.Join(", ", IgnoredReasons.All));
            }
            var search = query["search"].ToString();
            if (search.Length > 200)
            {
                throw ServiceException.BadRequest("search is too long");
            }
            var libraryId = query["library_id"].ToString();
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok((await ignored.ListAsync(user.Access, Http.Paging(context, withSort: false),
                libraryId.Length > 0 ? libraryId : null, reason.Length > 0 ? reason : null, search, context.RequestAborted))
                .ToDto(file => (file with { Check = CheckState(file.Id, queue, pause) }).ToDto()));
        });

        group.MapGet("/ignored/summary", async (HttpContext context, IIgnoredFileRepository ignored) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok((await ignored.SummaryAsync(context.CurrentUser().Access, context.RequestAborted)).ToDto());
        });

        group.MapPost("/ignored/{id}/include", (string id, HttpContext context, IIgnoredFileRepository ignored) =>
            SetAsync(id, FileOverride.Include, context, ignored));
        group.MapDelete("/ignored/{id}/include", (string id, HttpContext context, IIgnoredFileRepository ignored) =>
            SetAsync(id, null, context, ignored));
        group.MapPost("/books/{id}/ignore", (string id, HttpContext context, IIgnoredFileRepository ignored) =>
            SetAsync(id, FileOverride.Ignore, context, ignored));
        group.MapDelete("/books/{id}/ignore", (string id, HttpContext context, IIgnoredFileRepository ignored) =>
            SetAsync(id, null, context, ignored));
    }

    /// <summary>
    /// The state of a "Check again" (<c>POST books/{id}/analyze</c>) of a file: its task runs, waits, or waits while the background
    /// work is paused; null when none is queued (the queue keeps one per book, so a second press queues nothing)
    /// </summary>
    internal static string? CheckState(string bookId, TaskQueue queue, BackgroundPause pause)
    {
        var key = AnalyzeSeriesTask.BookKey(bookId);
        var running = queue.IsRunning(key);
        if (!running && !queue.IsQueued(key))
        {
            return null;
        }
        // while paused the worker holds the task it took without running it
        return pause.IsPaused ? Domain.IgnoredFileChecks.Paused : running ? Domain.IgnoredFileChecks.Running : Domain.IgnoredFileChecks.Queued;
    }

    private static async Task<IResult> SetAsync(string id, FileOverride? action, HttpContext context, IIgnoredFileRepository ignored)
    {
        var user = context.CurrentUser();
        if (!await ignored.SetOverrideAsync(id, action, user.Id, user.Access, context.RequestAborted))
        {
            throw ServiceException.NotFound();
        }
        // a book that joins the catalogue is converted like the others (ConvertOnScan or convertToCbz)
        var services = context.RequestServices;
        if (await services.GetRequiredService<IBookRepository>().GetFileInfoAsync(id, LibraryAccess.System, context.RequestAborted) is { } info)
        {
            services.GetRequiredService<TaskQueue>().Enqueue(new ConvertLibraryTask(info.LibraryId));
        }
        return TypedResults.NoContent();
    }
}
