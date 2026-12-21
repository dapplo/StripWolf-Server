namespace StripWolf.Server.Contracts.Admin;

/// <summary>
/// <c>GET /api/stripwolf/v1/admin/server/database</c> (admins): the database file and its cleanup (docs/stripwolf-api.md, "Database
/// cleanup"); <c>POST server/database/cleanup</c> starts one at once and answers the same with 202
/// </summary>
/// <param name="DatabaseBytes">Size of the database file</param>
/// <param name="FreeBytes">Bytes of free pages inside it that a cleanup gives back to the disk</param>
/// <param name="WalBytes">Size of the write-ahead log beside it (cut back by a cleanup)</param>
/// <param name="LastCleanup">When the cleanup last ran (daily by itself or asked for), null when it never ran</param>
/// <param name="Queued">A cleanup an admin asked for waits to run</param>
/// <param name="Running">A cleanup runs now</param>
/// <param name="LastRun">The last cleanup since the server started, null when none ran yet</param>
public sealed record DatabaseCleanupStatusDto(
    long DatabaseBytes,
    long FreeBytes,
    long WalBytes,
    DateTimeOffset? LastCleanup,
    bool Queued,
    bool Running,
    DatabaseCleanupRunDto? LastRun);

/// <summary>One run of the database cleanup</summary>
/// <param name="Started">When it started</param>
/// <param name="Finished">When it ended</param>
/// <param name="Manual">An admin asked for it (else the daily run)</param>
/// <param name="PrunedChanges">Change log rows older than 30 days that were deleted</param>
/// <param name="Compaction">What the compaction did: <c>NOT_NEEDED</c> (nothing free), <c>INCREMENTAL</c> (free pages cut off in place),
/// <c>REBUILT</c> (an older file rewritten with VACUUM), <c>NO_DISK_SPACE</c> (no room for that copy); null when the run failed before it</param>
/// <param name="BytesBefore">Size of the database file before the compaction</param>
/// <param name="BytesAfter">Size after it</param>
/// <param name="Error">Why the run failed, null when it worked</param>
public sealed record DatabaseCleanupRunDto(
    DateTimeOffset Started,
    DateTimeOffset Finished,
    bool Manual,
    int PrunedChanges,
    string? Compaction,
    long BytesBefore,
    long BytesAfter,
    string? Error);
