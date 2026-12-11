using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Conversion;
using StripWolf.Server.Data.Repositories;
using StripWolf.Server.Infrastructure;
using StripWolf.Server.Scanning;
using StripWolf.Server.Security;

namespace StripWolf.Server.Endpoints;

/// <summary>
/// <c>GET /api/stripwolf/v1/tasks/progress</c> (admins, who start scans): the progress of library scans and analyses, running and the
/// last finished one per library the admin can see, plus the task and conversion queues (docs/stripwolf-api.md, "Task progress").
/// The same progress is pushed as the event <c>StripWolfScanProgress</c>.
/// </summary>
public static class TaskProgressEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/stripwolf/v1/tasks/progress", async (HttpContext context, ScanProgressTracker tracker, TaskQueue queue, ConversionService conversions,
            LibraryRepository libraries) =>
        {
            var visible = (await libraries.ListAsync(context.CurrentUser().Access, context.RequestAborted)).Select(library => library.Id).ToHashSet(StringComparer.Ordinal);
            var scans = tracker.List().Where(progress => visible.Contains(progress.LibraryId)).Select(progress => progress.Snapshot()).ToList();
            var (waiting, running) = conversions.QueueCounts();
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new TasksProgressDto(scans, queue.Pending, waiting, running));
        }).RequireAuthorization(Composition.Policies.Admin);
    }
}
