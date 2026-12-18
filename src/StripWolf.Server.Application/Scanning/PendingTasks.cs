
namespace StripWolf.Server.Application.Scanning;

/// <summary>
/// Which background tasks survive a restart, and how they are stored (<see cref="IPendingTaskRepository"/>). Saved are the tasks
/// that nothing else would queue again: scans (a scan of watched changes becomes a scan of the library, the changed paths are kept
/// in memory only), analyses, metadata refreshes, emptying the trash and a person's writing of a series' details into its files. Not saved are the tasks the server rebuilds from the
/// database at every start: pending analysis, hashing, conversions, barcodes, ISBN lookups, maintenance.
/// </summary>
public static class PendingTasks
{
    public static PendingTask? ToPending(ServerTask task) => task switch
    {
        ScanLibraryTask scan => new PendingTask("SCAN", scan.LibraryId, Deep: scan.Deep),
        ScanChangesTask changes => new PendingTask("SCAN", changes.LibraryId),
        AnalyzeLibraryTask analyze => new PendingTask("ANALYZE", analyze.LibraryId),
        RefreshMetadataTask refresh => new PendingTask("METADATA", refresh.LibraryId),
        AnalyzeSeriesTask analyze => new PendingTask("ANALYZE", analyze.LibraryId, analyze.SeriesId, analyze.BookId),
        RefreshSeriesMetadataTask refresh => new PendingTask("METADATA", refresh.LibraryId, refresh.SeriesId, refresh.BookId),
        EmptyTrashTask trash => new PendingTask("TRASH", trash.LibraryId),
        // a person's series write (the library option's run is queued again at every start)
        WriteDetailsTask { SeriesId: { } seriesId } write => new PendingTask("WRITE_DETAILS", write.LibraryId, seriesId),
        _ => null,
    };

    /// <summary>The task of a saved row; null for an unknown kind or a series task without its series</summary>
    public static ServerTask? FromPending(PendingTask task) => task.Kind switch
    {
        "SCAN" => new ScanLibraryTask(task.LibraryId, task.Deep),
        "ANALYZE" when task.SeriesId is not null => new AnalyzeSeriesTask(task.LibraryId, task.SeriesId, task.BookId),
        "ANALYZE" => new AnalyzeLibraryTask(task.LibraryId),
        "METADATA" when task.SeriesId is not null => new RefreshSeriesMetadataTask(task.LibraryId, task.SeriesId, task.BookId),
        "METADATA" => new RefreshMetadataTask(task.LibraryId),
        "TRASH" => new EmptyTrashTask(task.LibraryId),
        "WRITE_DETAILS" when task.SeriesId is not null => new WriteDetailsTask(task.LibraryId, task.SeriesId),
        _ => null,
    };

    /// <summary>
    /// What to save: the running and queued tasks that are kept (each once), then a scan of every library whose watched changes
    /// have not been scanned yet
    /// </summary>
    public static List<PendingTask> Collect(IEnumerable<ServerTask> tasks, IEnumerable<string> librariesWithChanges)
    {
        var list = new List<PendingTask>();
        foreach (var task in tasks)
        {
            if (ToPending(task) is { } pending && !list.Contains(pending))
            {
                list.Add(pending);
            }
        }
        foreach (var libraryId in librariesWithChanges)
        {
            var scan = new PendingTask("SCAN", libraryId);
            if (!list.Contains(scan) && !list.Contains(scan with { Deep = true }))
            {
                list.Add(scan);
            }
        }
        return list;
    }
}
