namespace StripWolf.Server.Domain;

/// <summary>What kind of server a sync remote is (<see cref="SyncRemote.Kind"/>)</summary>
public static class RemoteKinds
{
    /// <summary>A Komga server, read through the Komga API (<c>/api/v1</c>): the key's user needs Komga's FILE_DOWNLOAD role</summary>
    public const string Komga = "KOMGA";

    /// <summary>
    /// A StripWolf Server, read through its sync source API (<c>/api/stripwolf/v1/sync-source</c>): the key's user needs the
    /// SERVER_SYNC role there, and only the libraries its admin shares for syncing are offered
    /// </summary>
    public const string StripWolf = "STRIPWOLF";

    public static readonly IReadOnlyList<string> All = [Komga, StripWolf];
}

/// <summary>Why a sync run started (<see cref="SyncRun.Trigger"/>)</summary>
public static class SyncTriggers
{
    /// <summary>An admin pressed "Sync now"</summary>
    public const string Manual = "MANUAL";

    /// <summary>The remote's schedule (<see cref="SyncRemote.ScheduleHours"/>)</summary>
    public const string Scheduled = "SCHEDULED";
}

/// <summary>The state of a sync run (<see cref="SyncRun.State"/>)</summary>
public static class SyncRunStates
{
    /// <summary>Waiting for another run to end (one run at a time)</summary>
    public const string Queued = "QUEUED";

    public const string Running = "RUNNING";

    /// <summary>Ended; every missing book was copied (or nothing was missing)</summary>
    public const string Done = "DONE";

    /// <summary>Ended, but some books could not be copied (<see cref="SyncRun.BooksFailed"/>); the next run tries them again</summary>
    public const string Partial = "PARTIAL";

    /// <summary>The remote could not be read at all (<see cref="SyncRun.Error"/>)</summary>
    public const string Failed = "FAILED";

    /// <summary>Stopped by an admin or by the server shutting down</summary>
    public const string Cancelled = "CANCELLED";

    public static bool IsActive(string state) => state is Queued or Running;
}

/// <summary>What happened to one remote book in a run (<see cref="SyncRunBook.Result"/>)</summary>
public static class SyncBookResults
{
    /// <summary>Downloaded into the target library</summary>
    public const string Copied = "COPIED";

    /// <summary>A dry run: it would have been copied</summary>
    public const string Missing = "MISSING";

    /// <summary>Could not be copied (<see cref="SyncRunBook.Error"/>)</summary>
    public const string Failed = "FAILED";
}

/// <summary>
/// A remote server whose books are copied into a local library (admin feature, docs/remote-sync.md). Everything the remote offers is
/// synced unless an admin excludes a remote library (<see cref="ExcludedLibraryIds"/>) or a series (<see cref="SyncExclusion"/>);
/// new libraries and series on the remote are included by default.
/// </summary>
public sealed record SyncRemote
{
    public string Id { get; init; } = "";

    /// <summary>A name for the remote ("Tom's Komga")</summary>
    public string Name { get; init; } = "";

    /// <summary>One of <see cref="RemoteKinds"/></summary>
    public string Kind { get; init; } = RemoteKinds.StripWolf;

    /// <summary>The remote's address (http or https, no user info, query or fragment), without a trailing slash</summary>
    public string Url { get; init; } = "";

    /// <summary>The last four characters of the remote API key (the key itself never leaves the server)</summary>
    public string KeyHint { get; init; } = "";

    /// <summary>The local library the books are copied into (its write folder, or its root when writable)</summary>
    public string LibraryId { get; init; } = "";

    /// <summary>Hours between scheduled runs, 0: only by hand</summary>
    public int ScheduleHours { get; init; }

    /// <summary>Remote library ids that are not synced (empty: all of them)</summary>
    public IReadOnlyList<string> ExcludedLibraryIds { get; init; } = [];

    public DateTime CreatedDate { get; init; }

    public DateTime LastModifiedDate { get; init; }
}

/// <summary>A remote series that is never synced (remembered per remote)</summary>
/// <param name="SeriesId">The series id on the remote</param>
/// <param name="Title">Its title when it was excluded (for the list)</param>
/// <param name="LibraryId">Its library on the remote</param>
/// <param name="CreatedDate">When it was excluded</param>
public sealed record SyncExclusion(string SeriesId, string Title, string LibraryId, DateTime CreatedDate);

/// <summary>One run of a sync remote: what it found, what it copied and how long it took (the newest 500 are kept)</summary>
public sealed record SyncRun
{
    /// <summary>Increasing; the cursor of the next page (<c>before</c>)</summary>
    public long Id { get; init; }

    public string RemoteId { get; init; } = "";

    /// <summary>The remote's name when the run started</summary>
    public string RemoteName { get; init; } = "";

    /// <summary>One of <see cref="SyncTriggers"/></summary>
    public string Trigger { get; init; } = SyncTriggers.Manual;

    /// <summary>One of <see cref="SyncRunStates"/></summary>
    public string State { get; init; } = SyncRunStates.Queued;

    /// <summary>Only compares, copies nothing: <see cref="BooksMissing"/> says what a real run would copy</summary>
    public bool DryRun { get; init; }

    public DateTime QueuedDate { get; init; }

    public DateTime? StartedDate { get; init; }

    public DateTime? EndedDate { get; init; }

    /// <summary>Books the remote offered (in the libraries that are synced)</summary>
    public int BooksSeen { get; init; }

    /// <summary>Of those, the books this server already has (same file, same ISBN, or copied by an earlier run)</summary>
    public int BooksPresent { get; init; }

    /// <summary>Of those, the books of excluded series</summary>
    public int BooksExcluded { get; init; }

    /// <summary>Of those, the books this server does not have</summary>
    public int BooksMissing { get; init; }

    public int BooksCopied { get; init; }

    public int BooksFailed { get; init; }

    /// <summary>Bytes downloaded (copied books)</summary>
    public long BytesCopied { get; init; }

    /// <summary>Bytes of the missing books (what a run copies at most)</summary>
    public long BytesMissing { get; init; }

    /// <summary>Why the run failed or stopped early, null otherwise</summary>
    public string? Error { get; init; }

    /// <summary>Seconds from start to end (or to now while running)</summary>
    public double Seconds { get; init; }

    /// <summary>While running: the book being downloaded and its progress</summary>
    public SyncCurrentBook? Current { get; init; }
}

/// <summary>The book a running sync downloads right now</summary>
public sealed record SyncCurrentBook(string Series, string Name, long Bytes, long Size);

/// <summary>A book a run copied, would copy (dry run) or failed to copy</summary>
public sealed record SyncRunBook(string RemoteBookId, string Series, string Name, long Size, string Result, string? Error, string? LocalBookId);

/// <summary>A page of <see cref="SyncRun"/>, newest first</summary>
public sealed record SyncRunPage(IReadOnlyList<SyncRun> Content, long? NextBefore);

/// <summary>Server-wide sync settings (admins, <c>GET/PUT remotes/settings</c>)</summary>
/// <param name="DownloadBytesPerSecond">Speed limit of sync downloads from remotes, 0: none</param>
/// <param name="UploadBytesPerSecond">Speed limit of book files this server sends to other servers' syncs, 0: none</param>
/// <param name="SharedLibraryIds">The local libraries other servers may copy from (with a SERVER_SYNC user's key); none by default</param>
public sealed record SyncSettings(long DownloadBytesPerSecond, long UploadBytesPerSecond, IReadOnlyList<string> SharedLibraryIds);

/// <summary>A library a remote offers</summary>
public sealed record RemoteLibrary(string Id, string Name);

/// <summary>A series a remote offers (for exclusions)</summary>
public sealed record RemoteSeries(string Id, string LibraryId, string Title, int Books);

/// <summary>
/// A book a remote offers: enough to decide whether this server has it and where to put it
/// </summary>
/// <param name="Id">The book id on the remote</param>
/// <param name="SeriesId">Its series on the remote</param>
/// <param name="LibraryId">Its library on the remote</param>
/// <param name="SeriesTitle">The series title</param>
/// <param name="Folder">The name of the series folder on the remote (StripWolf only; null: use the title), null for one-shots</param>
/// <param name="FileName">The file name with extension</param>
/// <param name="Size">File size in bytes</param>
/// <param name="Hash">XXH3-128 of the file (lowercase hex), "" when the remote has not hashed it</param>
/// <param name="Isbn">ISBN-13 of the book, "" when unknown</param>
/// <param name="Oneshot">A one-shot (no series folder)</param>
public sealed record RemoteBook(string Id, string SeriesId, string LibraryId, string SeriesTitle, string? Folder, string FileName, long Size, string Hash, string Isbn, bool Oneshot);

/// <summary>A book this server shares with other servers (the sync source API)</summary>
public sealed record SyncSourceBook(string Id, string SeriesId, string LibraryId, string SeriesTitle, string Folder, string FileName, long Size, string Hash, string Isbn, bool Oneshot);

/// <summary>A series this server shares with other servers</summary>
public sealed record SyncSourceSeries(string Id, string LibraryId, string Title, int Books);

/// <summary>A library this server shares with other servers, with its book count and size</summary>
public sealed record SyncSourceLibrary(string Id, string Name, int Books, long Bytes);

/// <summary>A new remote or a change of one (<c>POST remotes</c>, <c>PATCH remotes/{id}</c>)</summary>
/// <param name="ApiKey">The remote API key; null on a change keeps the stored one</param>
public sealed record SyncRemoteRequest(string Name, string Kind, string Url, string? ApiKey, string LibraryId, int ScheduleHours, IReadOnlyList<string> ExcludedLibraryIds);

/// <summary>A remote with its latest run (the live one while it runs) and the next scheduled run</summary>
public sealed record SyncRemoteOverview(SyncRemote Remote, SyncRun? LastRun, DateTime? NextRun, int Exclusions);

/// <summary>A remote series with whether it is excluded</summary>
public sealed record RemoteSeriesChoice(RemoteSeries Series, bool Excluded);
