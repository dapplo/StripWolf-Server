namespace StripWolf.Server.Application.Persistence;

/// <summary>Port to the upkeep of the database itself (implemented by the persistence adapter's <c>Database</c>)</summary>
public interface IDatabaseMaintenance
{
    /// <summary>The database file, null for an in-memory database</summary>
    string? FilePath { get; }

    /// <summary>The memory the database engine holds natively, in bytes</summary>
    long NativeMemoryUsed { get; }

    /// <summary>Raised after every committed write (the event hub reads the change feed then)</summary>
    event Action? Committed;

    /// <summary>Updates the query planner's statistics (<c>PRAGMA optimize</c>)</summary>
    Task OptimizeAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gives the free pages of the database file back to the file system when they are at least <paramref name="minFreeShare"/> of the
    /// file and at least <paramref name="minFreeBytes"/> (after a library or many books were deleted). A database in incremental
    /// auto-vacuum mode frees them in place (<c>PRAGMA incremental_vacuum</c>); an older one is rebuilt once with <c>VACUUM</c> into that
    /// mode, but only when <paramref name="availableBytes"/> reports room for the copy on the data and the temp volume. The WAL file is
    /// truncated afterwards (also when there was too little to give back). Does nothing for an in-memory database.
    /// </summary>
    /// <param name="availableBytes">Free bytes on the volume of a folder (the data folder, the temp folder)</param>
    Task<DatabaseCompaction> CompactAsync(Func<string, long> availableBytes, double minFreeShare = 0.25, long minFreeBytes = 8 * 1024 * 1024,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// How big the database file is and how much of it is free pages (what a compaction can give back), and the size of the WAL
    /// file beside it; all 0 for an in-memory database
    /// </summary>
    Task<DatabaseFileState> FileStateAsync(CancellationToken cancellationToken = default);

    /// <summary>Returns cached memory of idle connections to the system; the number of connections trimmed</summary>
    Task<int> ReleaseMemoryAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// When the daily maintenance (<c>MaintenanceTask</c>) last ran, kept in the database so a server restarted more often than once
    /// a day still runs it; null when it never ran
    /// </summary>
    Task<DateTimeOffset?> LastMaintenanceAsync(CancellationToken cancellationToken = default);

    /// <summary>Notes that the daily maintenance ran at <paramref name="at"/></summary>
    Task NoteMaintenanceAsync(DateTimeOffset at, CancellationToken cancellationToken = default);
}

/// <summary>What <see cref="IDatabaseMaintenance.CompactAsync"/> did</summary>
public enum DatabaseCompactionOutcome
{
    /// <summary>Too little free space in the file to be worth it (or an in-memory database)</summary>
    NotNeeded,

    /// <summary>The free pages were cut off in place (<c>PRAGMA incremental_vacuum</c>)</summary>
    Incremental,

    /// <summary>The file was rebuilt (<c>VACUUM</c>) and switched to incremental auto-vacuum</summary>
    Rebuilt,

    /// <summary>A rebuild was needed, but the disk has no room for the copy; tried again at the next maintenance</summary>
    NoDiskSpace,
}

/// <summary>The database file's size and the room inside it (<see cref="IDatabaseMaintenance.FileStateAsync"/>)</summary>
/// <param name="Bytes">Size of the database file</param>
/// <param name="FreeBytes">Bytes of free pages inside it, which a compaction gives back</param>
/// <param name="WalBytes">Size of the write-ahead log beside it</param>
public sealed record DatabaseFileState(long Bytes, long FreeBytes, long WalBytes);

/// <summary>The result of a compaction</summary>
/// <param name="Outcome">What was done</param>
/// <param name="BytesBefore">Size of the database file before, in bytes (0 in memory)</param>
/// <param name="BytesAfter">Size of the database file after, in bytes</param>
/// <param name="FreeBytesBefore">Bytes of free pages inside the file before</param>
public sealed record DatabaseCompaction(DatabaseCompactionOutcome Outcome, long BytesBefore, long BytesAfter, long FreeBytesBefore);
