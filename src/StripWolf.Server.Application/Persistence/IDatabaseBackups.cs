namespace StripWolf.Server.Application.Persistence;

/// <summary>
/// Port to copies and checks of the database file (implemented by the persistence adapter's <c>Database</c>), used by the backups
/// (docs/backup.md). Every method works on its own connection, so scans and readers go on meanwhile.
/// </summary>
public interface IDatabaseBackups
{
    /// <summary>
    /// Writes a consistent, compacted copy of the live database to <paramref name="targetFile"/> (it must not exist) and checks the
    /// copy. A copy that fails its check is still written: the caller decides (it deletes it). Throws when the live database cannot
    /// be read through (a damaged page), which also marks it <see cref="Damage"/>.
    /// </summary>
    Task<DatabaseInspection> SnapshotAsync(string targetFile, CancellationToken cancellationToken = default);

    /// <summary>A quick structural check of the live database (<c>PRAGMA quick_check</c>); null when it is fine, else what is wrong</summary>
    Task<string?> QuickCheckAsync(CancellationToken cancellationToken = default);

    /// <summary>A number that grows with every change people see (the newest change log entry); a backup is skipped while it stands still</summary>
    Task<long> ChangeMarkerAsync(CancellationToken cancellationToken = default);

    /// <summary>Checks a database file the server does not have open (an unpacked backup) completely; never throws for a bad file</summary>
    DatabaseInspection InspectFile(string file);

    /// <summary>
    /// Reads the versions and counts of a copy the server just made of its own database (<c>VACUUM INTO</c>, which reads every row),
    /// without the structure check: checking the whole copy again cost minutes on a NAS after every update
    /// </summary>
    DatabaseInspection InspectOwnCopy(string file);

    /// <summary>The newest schema version this server knows (a backup with a newer one cannot be restored here)</summary>
    int LatestSchemaVersion { get; }

    /// <summary>The restore this database came from, null when it was never restored</summary>
    Task<RestoreRecord?> LastRestoreAsync(CancellationToken cancellationToken = default);

    /// <summary>Set once a read or write found the database file damaged (SQLite reported it corrupt); null while all is well</summary>
    DatabaseDamage? Damage { get; }
}

/// <summary>What was found when the database reported damage</summary>
/// <param name="Since">When it was first seen</param>
/// <param name="Message">SQLite's message</param>
public sealed record DatabaseDamage(DateTimeOffset Since, string Message);

/// <summary>A restore that replaced the database</summary>
/// <param name="BackupName">The backup's file name</param>
/// <param name="BackupCreated">When the backup was taken (changes after it were lost)</param>
/// <param name="Restored">When it was restored</param>
public sealed record RestoreRecord(string BackupName, DateTimeOffset BackupCreated, DateTimeOffset Restored);

/// <summary>How many of the main things a database (or a backup of it) holds, to tell a healthy one from an emptied one</summary>
public sealed record DatabaseCounts(long Libraries, long Series, long Books, long Users, long ReadProgress, long Collections, long ReadLists);

/// <summary>The result of checking a database file</summary>
/// <param name="Problem">Null when the checks passed, else the first problem found</param>
/// <param name="Bytes">Size of the file</param>
/// <param name="SchemaVersion">The newest migration applied to it (0 when it has none)</param>
/// <param name="ServerVersion">The server version that last opened it (null for files from before this was recorded)</param>
/// <param name="ChangeMarker">See <see cref="IDatabaseBackups.ChangeMarkerAsync"/></param>
/// <param name="Counts">Null when the file could not be read far enough</param>
public sealed record DatabaseInspection(string? Problem, long Bytes, int SchemaVersion, string? ServerVersion, long ChangeMarker, DatabaseCounts? Counts)
{
    public bool Ok => Problem is null;
}
