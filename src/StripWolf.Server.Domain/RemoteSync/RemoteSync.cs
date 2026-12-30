namespace StripWolf.Server.Domain;

/// <summary>What kind of server a sync remote is (<see cref="RemoteServer.Kind"/>)</summary>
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

    /// <summary>The remote's schedule (<see cref="RemoteServer.ScheduleHours"/>)</summary>
    public const string Scheduled = "SCHEDULED";
}

/// <summary>The state of a sync run (<see cref="SyncRun.State"/>)</summary>
public static class SyncRunStates
{
    /// <summary>Waiting for another run to end (one run at a time), or for the local scans and file work (<see cref="SyncRun.WaitingFor"/>)</summary>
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

    /// <summary>A dry run: it is not copied, a local book has the same series, number and title in another file</summary>
    public const string SameName = "SAME_NAME";

    /// <summary>Could not be copied (<see cref="SyncRunBook.Error"/>)</summary>
    public const string Failed = "FAILED";
}

/// <summary>What a queued run waits for before it starts (<see cref="SyncRun.WaitingFor"/>)</summary>
public static class SyncWaitReasons
{
    /// <summary>A scan, analysis, file hashing, conversion, metadata refresh or barcode or OCR search is queued or running here</summary>
    public const string LocalWork = "LOCAL_WORK";

    /// <summary>An admin paused the background work</summary>
    public const string Paused = "PAUSED";
}

/// <summary>Why a remote series waits for an admin's decision (<see cref="SyncReview.Reason"/>)</summary>
public static class SyncReviewReasons
{
    /// <summary>A series of that name exists in another local library, not in the mapped one</summary>
    public const string OtherLibrary = "OTHER_LIBRARY";

    /// <summary>More than one local series has that name</summary>
    public const string Several = "SEVERAL";

    /// <summary>The remote asks about every new series (<see cref="RemoteServer.ReviewAll"/>)</summary>
    public const string AskAll = "ASK_ALL";
}

/// <summary>What an admin decides for a remote series that waits (<c>POST remotes/{id}/review</c>)</summary>
public static class SyncReviewActions
{
    /// <summary>Take the suggestion</summary>
    public const string Approve = "APPROVE";

    /// <summary>Never sync it (it becomes an excluded series)</summary>
    public const string Ignore = "IGNORE";

    /// <summary>Add its books to a chosen local series</summary>
    public const string Series = "SERIES";

    /// <summary>Make a new series in a chosen local library</summary>
    public const string Library = "LIBRARY";

    public static readonly IReadOnlyList<string> All = [Approve, Ignore, Series, Library];
}

/// <summary>
/// A remote Komga or StripWolf Server this server reads from (admin feature, the Remote servers page): its address and API key are kept
/// in one place and used by the sync (docs/remote-sync.md, only when <see cref="Sync"/> is on) and by imports from a remote
/// (docs/imports.md, "Import from a remote server"). With the sync on, each remote library goes into the local library it is mapped to
/// (<see cref="Libraries"/>), or is not synced; libraries the remote adds later go to <see cref="LibraryId"/>, or wait until they are
/// mapped. Every series of a synced library is copied unless excluded (<see cref="SyncExclusion"/>); a series whose place is unclear
/// waits for a decision (<see cref="SyncReview"/>). Stored in the table <c>sync_remote</c> (its name from before imports used it).
/// </summary>
public sealed record RemoteServer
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

    /// <summary>
    /// Its books are synced (the Sync page lists it, its schedule runs, "Sync now" works); off: it is only used to pick books to import.
    /// The sync settings below are kept either way.
    /// </summary>
    public bool Sync { get; init; } = true;

    /// <summary>
    /// The local library that remote libraries without a mapping go into (its write folder, or its root when writable); null: such
    /// libraries are not synced until an admin maps them
    /// </summary>
    public string? LibraryId { get; init; }

    /// <summary>Hours between scheduled runs, 0: only by hand</summary>
    public int ScheduleHours { get; init; }

    /// <summary>The remote's libraries this server knows, each with its local library or none (not synced)</summary>
    public IReadOnlyList<SyncLibraryMap> Libraries { get; init; } = [];

    /// <summary>Remote libraries that are not synced (mapped to no library)</summary>
    public IEnumerable<string> ExcludedLibraryIds => Libraries.Where(map => map.Decided && map.LocalLibraryId is null).Select(map => map.RemoteLibraryId);

    /// <summary>
    /// Books stay in the mapped library: they never join a series of another local library, and no series waits for a decision
    /// because of one (a separate "from my friend" library). Whether this server already has a book still looks at every library.
    /// </summary>
    public bool KeepInTarget { get; init; }

    /// <summary>Every remote series without a decision waits for one (not only the unclear ones)</summary>
    public bool ReviewAll { get; init; }

    /// <summary>Remote series with one of these labels are not synced (lower case)</summary>
    public IReadOnlyList<string> SkipLabels { get; init; } = [];

    /// <summary>A label (lower case) put on every series a sync creates here, null: none</summary>
    public string? TagLabel { get; init; }

    public DateTime CreatedDate { get; init; }

    public DateTime LastModifiedDate { get; init; }
}

/// <summary>Where a remote library goes</summary>
/// <param name="RemoteLibraryId">The library id on the remote</param>
/// <param name="Name">Its name on the remote (as last seen)</param>
/// <param name="LocalLibraryId">The local library it is copied into, null: not synced</param>
/// <param name="Decided">An admin chose; false: new on the remote, it follows <see cref="RemoteServer.LibraryId"/></param>
public sealed record SyncLibraryMap(string RemoteLibraryId, string Name, string? LocalLibraryId, bool Decided);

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

    /// <summary>Of the missing books, those whose series waits for a decision (not copied)</summary>
    public int BooksWaiting { get; init; }

    /// <summary>The series those books belong to</summary>
    public int SeriesWaiting { get; init; }

    /// <summary>Remote libraries this run met for the first time that are not synced until mapped</summary>
    public IReadOnlyList<string> NewLibraries { get; init; } = [];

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

    /// <summary>While queued: one of <see cref="SyncWaitReasons"/> when the run waits for this server's own work, null otherwise</summary>
    public string? WaitingFor { get; init; }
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

/// <summary>A library a remote offers, with where it goes here</summary>
/// <param name="Library">The remote library</param>
/// <param name="LocalLibraryId">The mapped local library, null: none (or not mapped yet)</param>
/// <param name="Known">The remote has a mapping row for it (an admin decided, or a run saw it)</param>
/// <param name="Decided">An admin chose its place</param>
/// <param name="SuggestedLibraryId">A local library of the same name or language, null: none fits</param>
public sealed record RemoteLibraryChoice(RemoteLibrary Library, string? LocalLibraryId, bool Known, bool Decided, string? SuggestedLibraryId);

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
/// <param name="Title">The book's title on the remote, "" when unknown (only the lists of one series have it)</param>
/// <param name="Number">The book's number on the remote, null when unknown (only the lists of one series have it)</param>
/// <param name="KnownHashes">Other checksums a StripWolf Server knows the book by: earlier versions of the file, and downloads of it</param>
public sealed record RemoteBook(string Id, string SeriesId, string LibraryId, string SeriesTitle, string? Folder, string FileName, long Size, string Hash, string Isbn, bool Oneshot,
    string Title = "", string? Number = null, IReadOnlyList<string>? KnownHashes = null);

/// <summary>A local series a remote series could join</summary>
/// <param name="Id">The local series id</param>
/// <param name="Title">Its title</param>
/// <param name="LibraryId">Its library</param>
/// <param name="LibraryName">The library's name</param>
/// <param name="Writable">Its library has a write folder (or a writable root): books can be added</param>
public sealed record SyncCandidate(string Id, string Title, string LibraryId, string LibraryName, bool Writable);

/// <summary>A remote series whose books wait until an admin decides where they go (or ignores it)</summary>
/// <param name="SeriesId">The series id on the remote</param>
/// <param name="LibraryId">Its library on the remote</param>
/// <param name="Title">Its title on the remote</param>
/// <param name="Folder">Its folder name on the remote, null when unknown</param>
/// <param name="Books">Its missing books</param>
/// <param name="Bytes">Their size</param>
/// <param name="Reason">One of <see cref="SyncReviewReasons"/></param>
/// <param name="TargetLibraryId">The local library the remote library is mapped to</param>
/// <param name="SuggestedSeriesId">The local series the books would join, null: a new series in <paramref name="TargetLibraryId"/></param>
/// <param name="Candidates">The local series of that name</param>
/// <param name="UpdatedDate">When a run last found it</param>
public sealed record SyncReview(string SeriesId, string LibraryId, string Title, string? Folder, int Books, long Bytes, string Reason, string TargetLibraryId,
    string? SuggestedSeriesId, IReadOnlyList<SyncCandidate> Candidates, DateTime UpdatedDate);

/// <summary>Where the books of a remote series go (an admin's decision, or remembered after a first copy)</summary>
/// <param name="SeriesId">The series id on the remote</param>
/// <param name="Title">Its title on the remote</param>
/// <param name="LocalSeriesId">The local series its books join, null: <paramref name="LocalLibraryId"/></param>
/// <param name="LocalLibraryId">The local library a new series is made in (when <paramref name="LocalSeriesId"/> is null)</param>
/// <param name="Automatic">Remembered by a run (the first book went there), not chosen by an admin</param>
/// <param name="LocalSeriesTitle">The local series' title (for the list), null when none</param>
/// <param name="LocalLibraryName">The local library's name (for the list)</param>
/// <param name="CreatedDate">When it was decided</param>
public sealed record SyncPlacement(string SeriesId, string Title, string? LocalSeriesId, string? LocalLibraryId, bool Automatic, string? LocalSeriesTitle,
    string? LocalLibraryName, DateTime CreatedDate);

/// <summary>An admin's decision on a waiting series</summary>
/// <param name="SeriesId">The remote series</param>
/// <param name="Action">One of <see cref="SyncReviewActions"/></param>
/// <param name="LocalSeriesId">For <see cref="SyncReviewActions.Series"/></param>
/// <param name="LocalLibraryId">For <see cref="SyncReviewActions.Library"/></param>
public sealed record SyncReviewDecision(string SeriesId, string Action, string? LocalSeriesId, string? LocalLibraryId);

/// <summary>A local series by its comparable names (<c>RemoteSyncMatching</c>)</summary>
public sealed record LocalSeriesEntry(string Id, string LibraryId, string Name, string Title, string Url);

/// <summary>
/// A book this server shares with other servers (the sync source API): <paramref name="Hash"/> is the checksum of the file that is sent,
/// <paramref name="KnownHashes"/> the others the book is known by
/// </summary>
public sealed record SyncSourceBook(string Id, string SeriesId, string LibraryId, string SeriesTitle, string Folder, string FileName, long Size, string Hash, string Isbn, bool Oneshot,
    IReadOnlyList<string> KnownHashes);

/// <summary>A series this server shares with other servers, with its labels</summary>
public sealed record SyncSourceSeries(string Id, string LibraryId, string Title, int Books, IReadOnlyList<string> Labels);

/// <summary>A library this server shares with other servers, with its book count and size</summary>
public sealed record SyncSourceLibrary(string Id, string Name, int Books, long Bytes);

/// <summary>A new remote or a change of one (<c>POST remotes</c>, <c>PATCH remotes/{id}</c>)</summary>
/// <param name="ApiKey">The remote API key; null on a change keeps the stored one</param>
/// <param name="LibraryId">Where libraries without a mapping go, null: not synced until mapped</param>
/// <param name="Libraries">The mapping (null: keep the stored one; <paramref name="ExcludedLibraryIds"/> then marks libraries not to sync)</param>
public sealed record SyncRemoteRequest(string Name, string Kind, string Url, string? ApiKey, string? LibraryId, int ScheduleHours, IReadOnlyList<string> ExcludedLibraryIds,
    IReadOnlyList<SyncLibraryMap>? Libraries = null, bool KeepInTarget = false, bool ReviewAll = false, IReadOnlyList<string>? SkipLabels = null, string? TagLabel = null,
    bool? Sync = null);

/// <summary>A remote with its latest run (the live one while it runs), the next scheduled run and what waits for an admin</summary>
public sealed record SyncRemoteOverview(RemoteServer Remote, SyncRun? LastRun, DateTime? NextRun, int Exclusions, int Waiting = 0);

/// <summary>A remote series with whether it is excluded</summary>
public sealed record RemoteSeriesChoice(RemoteSeries Series, bool Excluded);

/// <summary>A local book by its names, to recognize a remote book that is the same comic in another file</summary>
/// <param name="Id">The book</param>
/// <param name="LibraryId">Its library</param>
/// <param name="SeriesTitle">The title of its series</param>
/// <param name="SeriesFolder">The folder name of its series</param>
/// <param name="FileName">Its file name with extension</param>
/// <param name="Title">Its title</param>
/// <param name="Oneshot">A one-shot (its series is the book itself)</param>
public sealed record LocalBookName(string Id, string LibraryId, string SeriesTitle, string SeriesFolder, string FileName, string Title, bool Oneshot);
