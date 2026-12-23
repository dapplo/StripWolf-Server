namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>RemoteImportRepository</c> (docs/imports.md, "Import from a remote server")</summary>
public interface IRemoteImportRepository
{
    /// <summary>Stores new entries (their ids and dates are set here)</summary>
    Task<List<RemoteImport>> AddAsync(IReadOnlyList<RemoteImport> imports, CancellationToken cancellationToken = default);

    Task<RemoteImport?> GetAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>
    /// The entries (of one remote, one library and in some states when set): failed ones, the running download, those that wait in the
    /// order they are downloaded, then the downloaded ones, newest first
    /// </summary>
    Task<List<RemoteImport>> ListAsync(string? remoteId, string? libraryId, IReadOnlyCollection<string> states, int limit, CancellationToken cancellationToken = default);

    /// <summary>How many entries each library has in each state</summary>
    Task<Dictionary<string, Dictionary<string, int>>> CountsAsync(CancellationToken cancellationToken = default);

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
