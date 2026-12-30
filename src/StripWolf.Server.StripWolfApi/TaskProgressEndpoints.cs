namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// <c>GET /api/stripwolf/v1/tasks/progress</c> (admins, who start scans): the progress of library scans and analyses, running and the
/// last finished one per library the admin can see, plus the task and conversion queues (docs/stripwolf-api.md, "Task progress").
/// The same progress is pushed as the event <c>StripWolfScanProgress</c>. With <c>?libraries=true</c> it adds each library's conversion
/// and ignored-file counts (a few queries per library, computed only when asked; the library list of the browser asks) and the
/// queue's tasks, so the admin sees what the server is busy with.
/// <c>POST tasks/pause</c> and <c>POST tasks/resume</c> (admins): pause and resume the scans, imports and conversions
/// (<see cref="BackgroundPause"/>); the progress says since when they are paused.
/// </summary>
public static class TaskProgressEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet(Api.AdminPrefix + "/tasks/progress", async (HttpContext context, ScanProgressTracker tracker, TaskQueue queue, ConversionQueue conversions, ConversionOverviews conversionCounts,
            ILibraryRepository libraries, IIgnoredFileRepository ignored, BackgroundPause pause, CountsCache cache) =>
        {
            var access = context.CurrentUser().Access;
            var list = await libraries.ListAsync(access, context.RequestAborted);
            var visible = list.Select(library => library.Id).ToHashSet(StringComparer.Ordinal);
            var scans = tracker.List().Where(progress => visible.Contains(progress.LibraryId)).Select(progress => progress.Snapshot()).ToList();
            var (waiting, running) = conversions.QueueCounts();
            List<LibraryCounts>? counts = null;
            List<BackgroundTaskInfo>? tasks = null;
            if (bool.TryParse(context.Request.Query["libraries"], out var withLibraries) && withLibraries)
            {
                // passes over the convertible books and the ignored files: on a slow disk a page gets the previous counts rather than
                // wait (CountsCache); what the conversions start after is read from the queue every time
                var (converting, files) = await cache.GetAsync("library-counts:" + context.CurrentUser().Id, async cancellationToken =>
                    Tuple.Create(await conversionCounts.CountsAsync(list, cancellationToken), await ignored.SummaryByLibraryAsync(access, cancellationToken)),
                    context.RequestAborted);
                counts = list.Where(library => converting.ContainsKey(library.Id)).Select(library =>
                {
                    var c = converting[library.Id];
                    var i = files.GetValueOrDefault(library.Id);
                    return new LibraryCounts(library.Id, c.Waiting, c.Running, c.Failed, c.Convertible, c.Converted, c.NotPreConverted,
                        i?.Ignored ?? 0, i?.NeedsALook ?? 0, i?.Failed ?? 0, queue.ConversionsStartAfter(library.Id));
                }).ToList();
                tasks = queue.Describe().Where(task => task.LibraryId is null || visible.Contains(task.LibraryId))
                    // the searches hold their lane while they wait for the conversions (BookSearchRunner)
                    .Select(task => task is { Running: true, Paused: false, Type: "ReadBarcodes" or "ReadIsbnText" } && conversions.Busy
                        ? task with { WaitingFor = BackgroundTaskInfo.Conversions } : task)
                    .ToList();
            }
            context.Response.Headers.CacheControl = "no-store";
            await pause.LoadAsync(context.RequestAborted);
            return TypedResults.Ok(new TasksProgress(scans, queue.Pending, waiting, running, counts) { BackgroundPausedSince = pause.PausedSince, Heat = pause.Heat, Tasks = tasks }.ToDto());
        }).RequireAuthorization(Policies.Admin);

        app.MapPost(Api.AdminPrefix + "/tasks/pause", async (HttpContext context, BackgroundPause pause) =>
        {
            await pause.PauseAsync(context.RequestAborted);
            return TypedResults.NoContent();
        }).RequireAuthorization(Policies.Admin);

        app.MapPost(Api.AdminPrefix + "/tasks/resume", async (HttpContext context, BackgroundPause pause) =>
        {
            await pause.ResumeAsync(context.RequestAborted);
            return TypedResults.NoContent();
        }).RequireAuthorization(Policies.Admin);
    }
}
