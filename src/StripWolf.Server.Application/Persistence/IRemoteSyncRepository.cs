namespace StripWolf.Server.Application.Persistence;

/// <summary>The keys that tell whether this server already has a book (every library, trash left out)</summary>
/// <param name="Hashes">File hashes (XXH3-128, lowercase hex) of the local books</param>
/// <param name="Isbns">ISBNs of the local books</param>
/// <param name="NamesAndSizes"><see cref="NameAndSize"/> of the local books (for remote books without a hash)</param>
public sealed record LocalBookKeys(HashSet<string> Hashes, HashSet<string> Isbns, HashSet<string> NamesAndSizes)
{
    /// <summary>The key of a file by name (case-insensitive) and size</summary>
    public static string NameAndSize(string fileName, long size) =>
        fileName.ToLowerInvariant() + "\u001f" + size.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Port: see the adapter <c>RemoteSyncRepository</c></summary>
public interface IRemoteSyncRepository
{
    Task<List<SyncRemote>> ListRemotesAsync(CancellationToken cancellationToken = default);

    Task<SyncRemote?> GetRemoteAsync(string id, CancellationToken cancellationToken = default);

    /// <summary>The sealed (encrypted) API key of a remote, null when the remote is gone</summary>
    Task<byte[]?> GetSealedKeyAsync(string id, CancellationToken cancellationToken = default);

    /// <summary>Stores a new remote (its id and dates are set here)</summary>
    Task<SyncRemote> AddRemoteAsync(SyncRemote remote, byte[] sealedKey, CancellationToken cancellationToken = default);

    /// <summary>Replaces a remote's settings; <paramref name="sealedKey"/> null keeps the key</summary>
    Task<SyncRemote?> UpdateRemoteAsync(SyncRemote remote, byte[]? sealedKey, CancellationToken cancellationToken = default);

    Task<bool> DeleteRemoteAsync(string id, CancellationToken cancellationToken = default);

    Task<List<SyncExclusion>> ListExclusionsAsync(string remoteId, CancellationToken cancellationToken = default);

    /// <summary>Adds (or renames) excluded series</summary>
    Task AddExclusionsAsync(string remoteId, IReadOnlyList<SyncExclusion> exclusions, CancellationToken cancellationToken = default);

    Task RemoveExclusionsAsync(string remoteId, IReadOnlyList<string> seriesIds, CancellationToken cancellationToken = default);

    /// <summary>The remote book ids earlier runs copied from this remote</summary>
    Task<HashSet<string>> CopiedAsync(string remoteId, CancellationToken cancellationToken = default);

    Task AddCopiedAsync(string remoteId, string remoteBookId, string fileHash, string? localBookId, CancellationToken cancellationToken = default);

    /// <summary>The keys of every local book (not in the trash), to compare a remote with</summary>
    Task<LocalBookKeys> LocalBookKeysAsync(CancellationToken cancellationToken = default);

    /// <summary>Stores a new run (its id is set here); keeps only the newest runs</summary>
    Task<SyncRun> AddRunAsync(SyncRun run, CancellationToken cancellationToken = default);

    /// <summary>Saves a run's state and counters</summary>
    Task UpdateRunAsync(SyncRun run, CancellationToken cancellationToken = default);

    /// <summary>Appends books to a run's list (beyond the limit they are only counted)</summary>
    Task AddRunBooksAsync(long runId, IReadOnlyList<SyncRunBook> books, CancellationToken cancellationToken = default);

    /// <summary>The newest runs, of one remote when <paramref name="remoteId"/> is set, older than <paramref name="before"/> when set</summary>
    Task<SyncRunPage> ListRunsAsync(string? remoteId, long? before, int size, CancellationToken cancellationToken = default);

    Task<SyncRun?> GetRunAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>The books of a run, in the order they were handled</summary>
    Task<List<SyncRunBook>> RunBooksAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>The newest run of each remote</summary>
    Task<Dictionary<string, SyncRun>> LatestRunsAsync(CancellationToken cancellationToken = default);

    /// <summary>The newest run of each remote that was not a dry run (its start decides the next scheduled run)</summary>
    Task<Dictionary<string, DateTime>> LastRealRunStartsAsync(CancellationToken cancellationToken = default);

    /// <summary>Runs left queued or running by a stopped server end as cancelled</summary>
    Task<int> CancelInterruptedRunsAsync(string reason, CancellationToken cancellationToken = default);

    Task<SyncSettings> GetSettingsAsync(CancellationToken cancellationToken = default);

    /// <summary>Saves the settings (shared library ids that do not exist are dropped)</summary>
    Task SaveSettingsAsync(SyncSettings settings, CancellationToken cancellationToken = default);
}

/// <summary>Port: see the adapter <c>SyncSourceRepository</c> (what this server offers other servers' syncs)</summary>
public interface ISyncSourceRepository
{
    /// <summary>The shared libraries <paramref name="access"/> can see, with their book counts and sizes</summary>
    Task<List<SyncSourceLibrary>> LibrariesAsync(LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>
    /// Series of the shared libraries <paramref name="access"/> can see (narrowed to <paramref name="libraryIds"/> when not empty), by
    /// id after <paramref name="after"/>, at most <paramref name="size"/>; <paramref name="search"/> filters by a part of the title
    /// </summary>
    Task<List<SyncSourceSeries>> SeriesAsync(LibraryAccess access, IReadOnlyCollection<string> libraryIds, string? search, string? after, int size, CancellationToken cancellationToken = default);

    /// <summary>Books of the shared libraries <paramref name="access"/> can see, by id after <paramref name="after"/>, at most <paramref name="size"/></summary>
    Task<List<SyncSourceBook>> BooksAsync(LibraryAccess access, IReadOnlyCollection<string> libraryIds, string? after, int size, CancellationToken cancellationToken = default);

    /// <summary>The file of a shared book <paramref name="access"/> can see (path, size), null otherwise</summary>
    Task<(string Path, long Size, string FileName)?> FileAsync(string bookId, LibraryAccess access, CancellationToken cancellationToken = default);
}
