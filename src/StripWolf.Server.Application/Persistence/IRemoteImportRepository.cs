namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>RemoteImportRepository</c> (docs/imports.md, "Import from a remote server")</summary>
public interface IRemoteImportRepository
{
    /// <summary>Stores new entries (their ids and dates are set here)</summary>
    Task<List<RemoteImport>> AddAsync(IReadOnlyList<RemoteImport> imports, CancellationToken cancellationToken = default);

    Task<RemoteImport?> GetAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>The newest entries (of one remote when set), open ones first</summary>
    Task<List<RemoteImport>> ListAsync(string? remoteId, int limit, CancellationToken cancellationToken = default);

    /// <summary>The newest entry of each of these remote books</summary>
    Task<Dictionary<string, RemoteImport>> LatestAsync(string remoteId, IReadOnlyCollection<string> remoteBookIds, CancellationToken cancellationToken = default);

    /// <summary>The oldest queued entry, null when none waits</summary>
    Task<RemoteImport?> NextQueuedAsync(CancellationToken cancellationToken = default);

    Task UpdateAsync(RemoteImport import, CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>Entries a stopped server left downloading wait again (their partial file is resumed)</summary>
    Task<int> RequeueInterruptedAsync(CancellationToken cancellationToken = default);

    /// <summary>Forgets downloaded and failed entries that ended before <paramref name="before"/></summary>
    Task<int> PruneAsync(DateTime before, CancellationToken cancellationToken = default);
}
