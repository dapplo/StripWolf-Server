namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>ScanHistoryRepository</c></summary>
public interface IScanHistoryRepository
{
    /// <summary>Records a finished scan or test run (its <see cref="ScanHistoryEntry.Id"/> is set here); returns it with its id</summary>
    Task<ScanHistoryEntry> AddAsync(ScanHistoryEntry entry, CancellationToken cancellationToken = default);

    /// <summary>The newest entries of a library, newest first, at most <paramref name="size"/></summary>
    Task<IReadOnlyList<ScanHistoryEntry>> ListAsync(string libraryId, int size, CancellationToken cancellationToken = default);
}
