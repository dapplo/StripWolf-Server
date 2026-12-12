using StripWolf.Server.Domain;
using System.Globalization;

namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>SyncRepository</c></summary>
public interface ISyncRepository
{
    /// <summary>Items per sync page when the client does not ask for a limit</summary>
    const int DefaultLimit = 500;

    /// <summary>The latest sequence number (a client that loaded everything now continues from here)</summary>
    Task<long> CurrentCursorAsync(CancellationToken cancellationToken = default);

    /// <summary>The oldest cursor that still gets complete answers (older ones are told to resync)</summary>
    Task<long> MinimumCursorAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Records that a user's access (shared libraries or content restrictions) changed: every cursor the user's clients hold from
    /// before now answers <c>resync = true</c>, so they drop entities they may no longer see.
    /// </summary>
    Task MarkAccessChangedAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// One page of a full sync pass: every entity the user can see as it is now, in the order series, books, read progress, read lists,
    /// collections (each by id), at most <paramref name="limit"/> entities. Start with <paramref name="position"/> null; each page returns
    /// the position to continue from in <see cref="SyncResult.Continuation"/> while <see cref="SyncResult.HasMore"/> is true.
    /// <see cref="SyncResult.Cursor"/> is the change-log cursor taken when the pass started: after the last page the client
    /// continues with <c>since</c> = that cursor (changes made during the pass are then delivered again, which is harmless).
    /// </summary>
    Task<SyncResult> GetSnapshotAsync(SyncPosition? position, string userId, LibraryAccess access, int limit = DefaultLimit, CancellationToken cancellationToken = default);

    /// <summary>
    /// What changed for <paramref name="userId"/> after <paramref name="since"/>: at most <paramref name="limit"/> entities, each once
    /// with its current state (series/books the user cannot see are skipped; hard deletions are listed as ids). A null or too old
    /// cursor yields <c>resync = true</c> with the current cursor.
    /// </summary>
    Task<SyncResult> GetChangesAsync(long? since, string userId, LibraryAccess access, int limit = DefaultLimit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes change rows older than <paramref name="maxAge"/> and keeps at most <paramref name="maxRows"/>; clients with an older
    /// cursor will be told to resync. Returns the number of deleted rows.
    /// </summary>
    Task<int> PruneAsync(TimeSpan maxAge, int maxRows = 1_000_000, CancellationToken cancellationToken = default);
}
