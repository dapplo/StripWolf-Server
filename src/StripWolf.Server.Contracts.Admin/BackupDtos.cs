namespace StripWolf.Server.Contracts.Admin;

/// <summary>Why a backup was made (<see cref="BackupDto.Reason"/>)</summary>
public static class BackupReasonNames
{
    public const string Scheduled = "scheduled";
    public const string Manual = "manual";
    public const string Upgrade = "upgrade";
    public const string BeforeDelete = "before-delete";
    public const string BeforeRestore = "before-restore";
    public const string Uploaded = "uploaded";
}

/// <summary>What a backup holds</summary>
public sealed record BackupCountsDto(long Libraries, long Series, long Books, long Users, long ReadProgress, long Collections, long ReadLists);

/// <summary>One backup file (<c>GET /api/stripwolf/v1/admin/backups</c>)</summary>
/// <param name="Name">File name, also its id in the other calls</param>
/// <param name="Created">When the copy was taken (UTC)</param>
/// <param name="Reason">One of <see cref="BackupReasonNames"/></param>
/// <param name="Bytes">Size of the file</param>
/// <param name="ServerVersion">The server that made it (null when the file is not readable)</param>
/// <param name="PreviousVersion">For an upgrade backup: the version the database came from</param>
/// <param name="Counts">What it holds (null when the file is not readable)</param>
/// <param name="Restorable">Readable and made by this server version or an older one</param>
/// <param name="Suspicious">It holds less than half the books of the backup before it (a wiped or emptied database)</param>
/// <param name="Protected">Kept by the retention because the newer backups look emptied</param>
public sealed record BackupDto(string Name, DateTime Created, string Reason, long Bytes, string? ServerVersion, string? PreviousVersion,
    BackupCountsDto? Counts, bool Restorable, bool Suspicious, bool Protected);

/// <summary>A backup that runs now</summary>
public sealed record BackupRunDto(string Reason, DateTime Started);

/// <summary>How the last backup went (since the server started)</summary>
/// <param name="Name">The backup written, null when it failed</param>
/// <param name="Error">Why it failed, null when it worked</param>
public sealed record BackupResultDto(DateTime Time, string Reason, string? Name, string? Error);

/// <summary>The last check of the database file (at start and once a day)</summary>
/// <param name="Problem">Null when it passed</param>
public sealed record DatabaseCheckDto(DateTime Time, string? Problem);

/// <summary>Damage the database reported while the server ran</summary>
public sealed record DatabaseDamageDto(DateTime Since, string Message);

/// <summary>The restore the database came from</summary>
/// <param name="BackupCreated">When that backup was taken: changes after it were lost</param>
public sealed record RestoreRecordDto(string BackupName, DateTime BackupCreated, DateTime Restored);

/// <summary>The Backups page (<c>GET /api/stripwolf/v1/admin/backups</c>)</summary>
/// <param name="Enabled">Scheduled backups are on (StripWolf:Backup:Enabled)</param>
/// <param name="IntervalHours">Hours between scheduled backups</param>
/// <param name="Folder">The backup folder as the server sees it</param>
/// <param name="DataFolder">The data folder as the server sees it</param>
/// <param name="SameDiskAsData">The backup folder is on the same disk or volume as the data folder (null: unknown)</param>
/// <param name="AvailableBytes">Free space on the backup folder's volume</param>
/// <param name="TotalBytes">Size of all backups</param>
/// <param name="Running">The backup that runs now</param>
/// <param name="LastResult">How the last backup went</param>
/// <param name="LastCheck">The last check of the database file</param>
/// <param name="Damage">Damage found while running (restore a backup)</param>
/// <param name="LastRestore">The restore this database came from</param>
/// <param name="Backups">Newest first</param>
public sealed record BackupOverviewDto(bool Enabled, int IntervalHours, string Folder, string DataFolder, bool? SameDiskAsData, long AvailableBytes,
    long TotalBytes, BackupRunDto? Running, BackupResultDto? LastResult, DatabaseCheckDto? LastCheck, DatabaseDamageDto? Damage,
    RestoreRecordDto? LastRestore, List<BackupDto> Backups);
