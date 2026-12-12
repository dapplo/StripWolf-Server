using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Domain;
using StripWolf.Server.Conversion;
using StripWolf.Server.Persistence.Repositories;
using StripWolf.Server.Infrastructure;
using StripWolf.Server.Scanning;
using StripWolf.Server.Security;

namespace StripWolf.Server.Endpoints;

/// <summary>
/// <c>GET /api/stripwolf/v1/tasks/progress</c> (admins, who start scans): the progress of library scans and analyses, running and the
/// last finished one per library the admin can see, plus the task and conversion queues (docs/stripwolf-api.md, "Task progress").
/// The same progress is pushed as the event <c>StripWolfScanProgress</c>. With <c>?libraries=true</c> it adds each library's conversion
/// and ignored-file counts (a few queries per library, computed only when asked; the library list of the browser asks).
/// </summary>
public static class TaskProgressEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/stripwolf/v1/tasks/progress", async (HttpContext context, ScanProgressTracker tracker, TaskQueue queue, ConversionService conversions,
            ILibraryRepository libraries, IIgnoredFileRepository ignored) =>
        {
            var access = context.CurrentUser().Access;
            var list = await libraries.ListAsync(access, context.RequestAborted);
            var visible = list.Select(library => library.Id).ToHashSet(StringComparer.Ordinal);
            var scans = tracker.List().Where(progress => visible.Contains(progress.LibraryId)).Select(progress => progress.Snapshot()).ToList();
            var (waiting, running) = conversions.QueueCounts();
            List<LibraryCounts>? counts = null;
            if (bool.TryParse(context.Request.Query["libraries"], out var withLibraries) && withLibraries)
            {
                var converting = await conversions.CountsAsync(list, context.RequestAborted);
                var files = await ignored.SummaryByLibraryAsync(access, context.RequestAborted);
                counts = list.Select(library =>
                {
                    var c = converting[library.Id];
                    var i = files.GetValueOrDefault(library.Id);
                    return new LibraryCounts(library.Id, c.Waiting, c.Running, c.Failed, c.Convertible, c.Converted, c.NotPreConverted,
                        i?.Ignored ?? 0, i?.NeedsALook ?? 0, i?.Failed ?? 0, queue.ConversionsStartAfter(library.Id));
                }).ToList();
            }
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new TasksProgress(scans, queue.Pending, waiting, running, counts).ToDto());
        }).RequireAuthorization(Composition.Policies.Admin);
    }
}
