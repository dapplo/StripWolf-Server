namespace StripWolf.Server.Application.Scanning;

/// <summary>Runs a task of a library with its progress, and keeps how it went in the library's scan history (docs/scan-speed.md)</summary>
public sealed class ScanRuns(IScanHistoryRepository history, StripWolfOptions options, ILogger<ScanRuns> logger)
{
    /// <summary>
    /// Runs a tracked task and ends its progress: done, failed, or cancelled by shutdown; then adds it to the library's scan history
    /// (docs/scan-speed.md) unless <paramref name="record"/> is false
    /// </summary>
    public async Task TrackAsync(ScanProgress progress, Library library, Func<Task> work, bool record = true)
    {
        var cpu = Environment.CpuUsage.TotalTime;
        try
        {
            await work();
            progress.End();
        }
        catch (OperationCanceledException)
        {
            progress.End(ScanPhases.Cancelled);
            throw;
        }
        catch
        {
            progress.End(ScanPhases.Failed);
            throw;
        }
        finally
        {
            if (record)
            {
                await RecordAsync(progress, library, (Environment.CpuUsage.TotalTime - cpu).TotalSeconds);
            }
        }
    }

    /// <summary>Adds a finished task to the scan history; a scan of watched changes only when it analyzed books (there are many small ones)</summary>
    private async Task RecordAsync(ScanProgress progress, Library library, double cpuSeconds)
    {
        var info = progress.Snapshot();
        if (info.Kind == ScanKinds.Changes && info.BooksDone == 0)
        {
            return;
        }
        var settings = ScanSettings.For(library, options);
        try
        {
            await history.AddAsync(new ScanHistoryEntry(0, library.Id, info.Kind, info.Phase switch
                {
                    ScanPhases.Cancelled => ScanOutcomes.Cancelled,
                    ScanPhases.Failed => ScanOutcomes.Failed,
                    _ => ScanOutcomes.Done,
                }, info.StartedAt, info.ElapsedSeconds, info.FilesFound, info.BooksDone, info.BytesDone, info.Errors, progress.AnalysisSeconds,
                cpuSeconds, settings.Workers, settings.DiskReads, settings.ReadKilobytes, library.HashFiles, progress.Slowed), CancellationToken.None);
        }
        catch (Exception exception)
        {
            // the history must never fail a scan
            logger.LogWarning(exception, "The scan of library {Library} could not be added to its history", library.Name);
        }
    }
}
