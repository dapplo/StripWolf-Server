namespace StripWolf.Server.Contracts.Admin;

/// <summary>Kinds of sync remotes (<see cref="SyncRemoteDto.Kind"/>)</summary>
public static class RemoteKinds
{
    /// <summary>A Komga server, read through the Komga API: the key's user needs FILE_DOWNLOAD there</summary>
    public const string Komga = "KOMGA";

    /// <summary>A StripWolf Server, read through its sync source API: the key's user needs SERVER_SYNC there</summary>
    public const string StripWolf = "STRIPWOLF";
}

/// <summary>States of a sync run (<see cref="SyncRunDto.State"/>)</summary>
public static class SyncRunStates
{
    public const string Queued = "QUEUED";
    public const string Running = "RUNNING";
    public const string Done = "DONE";
    public const string Partial = "PARTIAL";
    public const string Failed = "FAILED";
    public const string Cancelled = "CANCELLED";
}

/// <summary>Why a sync run started (<see cref="SyncRunDto.Trigger"/>)</summary>
public static class SyncTriggers
{
    public const string Manual = "MANUAL";
    public const string Scheduled = "SCHEDULED";
}

/// <summary>What happened to one book of a run (<see cref="SyncRunBookDto.Result"/>)</summary>
public static class SyncBookResults
{
    public const string Copied = "COPIED";
    public const string Missing = "MISSING";

    /// <summary>A dry run: not copied, the local book <see cref="SyncRunBookDto.LocalBookId"/> has the same series, number and title in another file</summary>
    public const string SameName = "SAME_NAME";

    public const string Failed = "FAILED";
}

/// <summary>What a queued run waits for before it starts (<see cref="SyncRunDto.WaitingFor"/>)</summary>
public static class SyncWaitReasons
{
    /// <summary>A scan, analysis, file hashing, conversion, metadata refresh or barcode or OCR search is queued or running here</summary>
    public const string LocalWork = "LOCAL_WORK";

    /// <summary>An admin paused the background work</summary>
    public const string Paused = "PAUSED";
}

/// <summary>Why a remote series waits for a decision (<see cref="SyncReviewDto.Reason"/>)</summary>
public static class SyncReviewReasons
{
    /// <summary>A series of that name exists in another local library, not in the mapped one</summary>
    public const string OtherLibrary = "OTHER_LIBRARY";

    /// <summary>More than one local series has that name</summary>
    public const string Several = "SEVERAL";

    /// <summary>The remote asks about every new series</summary>
    public const string AskAll = "ASK_ALL";
}

/// <summary>Decisions on a waiting series (<see cref="SyncReviewDecisionDto.Action"/>)</summary>
public static class SyncReviewActions
{
    /// <summary>Take the suggestion</summary>
    public const string Approve = "APPROVE";

    /// <summary>Never sync the series (it becomes an excluded series)</summary>
    public const string Ignore = "IGNORE";

    /// <summary>Add its books to <see cref="SyncReviewDecisionDto.LocalSeriesId"/></summary>
    public const string Series = "SERIES";

    /// <summary>Make a new series in <see cref="SyncReviewDecisionDto.LocalLibraryId"/></summary>
    public const string Library = "LIBRARY";
}

/// <summary>A remote server whose books are copied into a local library (<c>GET remotes</c>)</summary>
/// <param name="Id">The remote's id on this server</param>
/// <param name="Name">The name an admin gave it</param>
/// <param name="Kind">One of <see cref="RemoteKinds"/></param>
/// <param name="Url">The remote's address</param>
/// <param name="KeyHint">The last four characters of its API key (the key is never shown again)</param>
/// <param name="LibraryId">The local library that remote libraries without a mapping go into (its write folder); null: those are not synced until mapped</param>
/// <param name="ScheduleHours">Hours between scheduled runs, 0: by hand only</param>
/// <param name="ExcludedLibraryIds">Remote libraries that are not synced (mapped to no library)</param>
/// <param name="Exclusions">The number of excluded remote series</param>
/// <param name="LastRun">The newest run (live while it runs), null before the first</param>
/// <param name="NextRun">When the schedule runs it next, null without a schedule</param>
/// <param name="CreatedDate">When it was added</param>
/// <param name="LastModifiedDate">When its settings last changed</param>
/// <param name="Libraries">The remote libraries this server knows and where each goes</param>
/// <param name="KeepInTarget">Books stay in the mapped library: they never join a series of another local library</param>
/// <param name="ReviewAll">Every new remote series waits for a decision</param>
/// <param name="SkipLabels">Remote series with one of these labels are not synced</param>
/// <param name="TagLabel">The label put on series a sync creates, null: none</param>
/// <param name="Waiting">Remote series that wait for a decision</param>
public sealed record SyncRemoteDto(
    string Id,
    string Name,
    string Kind,
    string Url,
    string KeyHint,
    string? LibraryId,
    int ScheduleHours,
    IReadOnlyList<string> ExcludedLibraryIds,
    int Exclusions,
    SyncRunDto? LastRun,
    DateTime? NextRun,
    DateTime CreatedDate,
    DateTime LastModifiedDate,
    IReadOnlyList<SyncLibraryMapDto>? Libraries = null,
    bool KeepInTarget = false,
    bool ReviewAll = false,
    IReadOnlyList<string>? SkipLabels = null,
    string? TagLabel = null,
    int Waiting = 0);

/// <summary>Where a remote library goes</summary>
/// <param name="RemoteLibraryId">The library id on the remote</param>
/// <param name="Name">Its name on the remote</param>
/// <param name="LocalLibraryId">The local library it goes into, null: not synced</param>
/// <param name="IsNew">Not mapped by an admin yet: it follows <see cref="SyncRemoteDto.LibraryId"/> (ignored in requests)</param>
public sealed record SyncLibraryMapDto(string RemoteLibraryId, string Name, string? LocalLibraryId, bool IsNew = false);

/// <summary>Body of <c>POST remotes</c> and <c>PATCH remotes/{id}</c></summary>
/// <param name="Name">1 to 100 characters</param>
/// <param name="Kind">One of <see cref="RemoteKinds"/></param>
/// <param name="Url">The remote's address: absolute http or https, no user info, query or fragment</param>
/// <param name="ApiKey">An API key of a user on the remote; required for a new remote, null or empty on a change keeps the stored key</param>
/// <param name="LibraryId">Where remote libraries without a mapping go: a local library with a write folder (or a writable root); null: not synced until mapped</param>
/// <param name="ScheduleHours">0 (by hand only), 1, 6, 12, 24 or 168</param>
/// <param name="ExcludedLibraryIds">Without <paramref name="Libraries"/>: remote libraries not to sync</param>
/// <param name="Libraries">The mapping of the remote's libraries; null keeps the stored one</param>
/// <param name="KeepInTarget">Books stay in the mapped library: they never join a series of another local library</param>
/// <param name="ReviewAll">Every new remote series waits for a decision</param>
/// <param name="SkipLabels">Remote series with one of these labels are not synced</param>
/// <param name="TagLabel">A label to put on series a sync creates, null or empty: none</param>
/// <param name="Sync">Whether the server syncs; null: on for a new one, kept on a change (a saved server that does not sync yet starts syncing with true)</param>
public sealed record SyncRemoteRequestDto(string Name, string Kind, string Url, string? ApiKey, string? LibraryId, int ScheduleHours, IReadOnlyList<string>? ExcludedLibraryIds,
    IReadOnlyList<SyncLibraryMapDto>? Libraries = null, bool KeepInTarget = false, bool ReviewAll = false, IReadOnlyList<string>? SkipLabels = null, string? TagLabel = null,
    bool? Sync = null);

/// <summary>Body of <c>POST remotes/test</c>: checks a remote before (or after) it is saved</summary>
/// <param name="Kind">One of <see cref="RemoteKinds"/></param>
/// <param name="Url">The remote's address</param>
/// <param name="ApiKey">The key to try; null or empty with <paramref name="RemoteId"/> uses the stored key</param>
/// <param name="RemoteId">A saved remote whose stored key to use</param>
public sealed record SyncRemoteTestDto(string Kind, string Url, string? ApiKey, string? RemoteId);

/// <summary>The answer of <c>POST remotes/test</c></summary>
/// <param name="Ok">The remote answered and the key works</param>
/// <param name="Error">One of the remote error codes (<c>UNREACHABLE</c>, <c>UNAUTHORIZED</c>, <c>FORBIDDEN</c>, <c>NOT_STRIPWOLF</c>, <c>IS_STRIPWOLF</c>, <c>BAD_ANSWER</c>, <c>HTTP_ERROR</c>), null when it works</param>
/// <param name="Message">What went wrong, null when it works</param>
/// <param name="Libraries">The libraries the remote offers</param>
public sealed record SyncRemoteTestResultDto(bool Ok, string? Error, string? Message, IReadOnlyList<RemoteLibraryDto> Libraries);

/// <summary>A library a remote offers</summary>
/// <param name="Id">The library id on the remote</param>
/// <param name="Name">Its name</param>
/// <param name="LocalLibraryId">The local library it is mapped to, null: none (or not mapped yet)</param>
/// <param name="IsNew">Not mapped by an admin yet</param>
/// <param name="SuggestedLibraryId">A local library of the same name or language that can take books, null: none fits</param>
public sealed record RemoteLibraryDto(string Id, string Name, string? LocalLibraryId = null, bool IsNew = true, string? SuggestedLibraryId = null);

/// <summary>A series a remote offers, with whether it is excluded (<c>GET remotes/{id}/series</c>)</summary>
public sealed record RemoteSeriesDto(string Id, string LibraryId, string Title, int Books, bool Excluded);

/// <summary>A page of <see cref="RemoteSeriesDto"/></summary>
/// <param name="Content">The series</param>
/// <param name="Next">Pass as <c>cursor</c> for the next page; null at the end</param>
public sealed record RemoteSeriesPageDto(IReadOnlyList<RemoteSeriesDto> Content, string? Next);

/// <summary>A remote series that is never synced</summary>
/// <param name="SeriesId">The series id on the remote</param>
/// <param name="Title">Its title (for the list)</param>
/// <param name="LibraryId">Its library on the remote</param>
/// <param name="CreatedDate">When it was excluded (ignored in requests)</param>
public sealed record SyncExclusionDto(string SeriesId, string Title, string LibraryId, DateTime CreatedDate);

/// <summary>Body of <c>POST remotes/{id}/exclusions</c> (exclude) and <c>POST remotes/{id}/exclusions/delete</c> (include again)</summary>
public sealed record SyncExclusionsRequestDto(IReadOnlyList<SyncExclusionDto> Series);

/// <summary>Body of <c>POST remotes/{id}/run</c></summary>
/// <param name="DryRun">Only compare: report what would be copied, copy nothing</param>
public sealed record SyncRunRequestDto(bool DryRun);

/// <summary>One run of a remote (<c>GET remotes/runs</c>)</summary>
/// <param name="Id">Increasing; the cursor of the next page (<c>before</c>)</param>
/// <param name="RemoteId">The remote (it may be gone)</param>
/// <param name="RemoteName">Its name when the run started</param>
/// <param name="Trigger">One of <see cref="SyncTriggers"/></param>
/// <param name="State">One of <see cref="SyncRunStates"/></param>
/// <param name="DryRun">Only compared, copied nothing</param>
/// <param name="QueuedDate">When it was asked for</param>
/// <param name="StartedDate">When it started, null while queued</param>
/// <param name="EndedDate">When it ended, null while queued or running</param>
/// <param name="BooksSeen">Books the remote offered in the synced libraries</param>
/// <param name="BooksPresent">Of those, books this server already has</param>
/// <param name="BooksExcluded">Of those, books of excluded series</param>
/// <param name="BooksMissing">Of those, books this server lacks</param>
/// <param name="BooksWaiting">Of the missing books, those whose series waits for a decision (not copied)</param>
/// <param name="SeriesWaiting">The series those books belong to</param>
/// <param name="NewLibraries">Remote libraries this run met for the first time and did not sync (not mapped yet)</param>
/// <param name="BooksCopied">Books copied</param>
/// <param name="BooksFailed">Books that could not be copied (tried again next time)</param>
/// <param name="BytesCopied">Bytes copied</param>
/// <param name="BytesMissing">Bytes of the missing books</param>
/// <param name="Error">Why it failed or stopped, null otherwise</param>
/// <param name="Seconds">How long it ran (so far)</param>
/// <param name="Current">While running: the book being downloaded</param>
public sealed record SyncRunDto(
    long Id,
    string RemoteId,
    string RemoteName,
    string Trigger,
    string State,
    bool DryRun,
    DateTime QueuedDate,
    DateTime? StartedDate,
    DateTime? EndedDate,
    int BooksSeen,
    int BooksPresent,
    int BooksExcluded,
    int BooksMissing,
    int BooksCopied,
    int BooksFailed,
    long BytesCopied,
    long BytesMissing,
    string? Error,
    double Seconds,
    SyncCurrentBookDto? Current,
    int BooksWaiting = 0,
    int SeriesWaiting = 0,
    IReadOnlyList<string>? NewLibraries = null,
    string? WaitingFor = null);

/// <summary>The book a running sync downloads</summary>
/// <param name="Series">Its series title</param>
/// <param name="Name">Its file name</param>
/// <param name="Bytes">Bytes downloaded so far</param>
/// <param name="Size">Its size</param>
public sealed record SyncCurrentBookDto(string Series, string Name, long Bytes, long Size);

/// <summary>A page of runs, newest first</summary>
/// <param name="Content">The runs</param>
/// <param name="NextBefore">Pass as <c>before</c> for the next (older) page; null when there is none</param>
public sealed record SyncRunPageDto(IReadOnlyList<SyncRunDto> Content, long? NextBefore);

/// <summary>A book of a run: copied, failed, or (a dry run) missing or here in another file</summary>
public sealed record SyncRunBookDto(string RemoteBookId, string Series, string Name, long Size, string Result, string? Error, string? LocalBookId);

/// <summary>A run with its books (<c>GET remotes/runs/{id}</c>)</summary>
public sealed record SyncRunDetailDto(SyncRunDto Run, IReadOnlyList<SyncRunBookDto> Books);

/// <summary>The server-wide sync settings (<c>GET/PUT remotes/settings</c>)</summary>
/// <param name="DownloadBytesPerSecond">Speed limit of this server's sync downloads, 0: none</param>
/// <param name="UploadBytesPerSecond">Speed limit of the book files this server sends to other servers' syncs, 0: none</param>
/// <param name="SharedLibraryIds">The local libraries other servers may copy from (with the key of a user who has SERVER_SYNC and sees them)</param>
public sealed record SyncSettingsDto(long DownloadBytesPerSecond, long UploadBytesPerSecond, IReadOnlyList<string> SharedLibraryIds);

/// <summary>The sync source overview (<c>GET sync-source</c>): what this server shares with the caller</summary>
/// <param name="Server">Always <c>StripWolf</c></param>
/// <param name="Version">The server version</param>
/// <param name="Libraries">The shared libraries the caller can see</param>
public sealed record SyncSourceDto(string Server, string Version, IReadOnlyList<SyncSourceLibraryDto> Libraries);

/// <summary>A shared library with its book count and size</summary>
public sealed record SyncSourceLibraryDto(string Id, string Name, int Books, long Bytes);

/// <summary>A shared series (<c>GET sync-source/series</c>) with its labels</summary>
public sealed record SyncSourceSeriesDto(string Id, string LibraryId, string Title, int Books, IReadOnlyList<string>? Labels = null);

/// <summary>A shared book (<c>GET sync-source/books</c>)</summary>
/// <param name="Id">The book id</param>
/// <param name="SeriesId">Its series</param>
/// <param name="LibraryId">Its library</param>
/// <param name="SeriesTitle">The series title</param>
/// <param name="Folder">The name of its series folder ("" for one-shots), never a full path</param>
/// <param name="FileName">The file name with extension</param>
/// <param name="Size">File size in bytes</param>
/// <param name="Hash">XXH3-128 of the file as it is sent (lowercase hex), "" when not hashed yet</param>
/// <param name="Isbn">ISBN-13, "" when unknown</param>
/// <param name="Oneshot">A one-shot</param>
/// <param name="KnownHashes">Other checksums the book is known by: the original it was converted from, earlier versions of the file, and downloads of it</param>
public sealed record SyncSourceBookDto(string Id, string SeriesId, string LibraryId, string SeriesTitle, string Folder, string FileName, long Size, string Hash, string Isbn, bool Oneshot,
    IReadOnlyList<string>? KnownHashes = null);

/// <summary>A page of the sync source, by id</summary>
/// <param name="Content">The items</param>
/// <param name="Next">Pass as <c>after</c> for the next page; null at the end</param>
public sealed record SyncSourcePageDto<T>(IReadOnlyList<T> Content, string? Next);

/// <summary>A local series a waiting remote series could join</summary>
/// <param name="Id">The local series id</param>
/// <param name="Title">Its title</param>
/// <param name="LibraryId">Its library</param>
/// <param name="LibraryName">The library's name</param>
/// <param name="Writable">Its library can take books (a write folder or a writable root)</param>
public sealed record SyncCandidateDto(string Id, string Title, string LibraryId, string LibraryName, bool Writable);

/// <summary>A remote series whose missing books wait until an admin decides where they go (<c>GET remotes/{id}/review</c>)</summary>
/// <param name="SeriesId">The series id on the remote</param>
/// <param name="LibraryId">Its library on the remote</param>
/// <param name="Title">Its title on the remote</param>
/// <param name="Books">Its missing books</param>
/// <param name="Bytes">Their size</param>
/// <param name="Reason">One of <see cref="SyncReviewReasons"/></param>
/// <param name="TargetLibraryId">The local library its remote library is mapped to</param>
/// <param name="SuggestedSeriesId">The local series "Approve" adds the books to, null: a new series in <paramref name="TargetLibraryId"/></param>
/// <param name="Candidates">The local series of that name</param>
/// <param name="UpdatedDate">When a run last found it</param>
public sealed record SyncReviewDto(string SeriesId, string LibraryId, string Title, int Books, long Bytes, string Reason, string TargetLibraryId,
    string? SuggestedSeriesId, IReadOnlyList<SyncCandidateDto> Candidates, DateTime UpdatedDate);

/// <summary>An admin's decision on a waiting series</summary>
/// <param name="SeriesId">The remote series id</param>
/// <param name="Action">One of <see cref="SyncReviewActions"/></param>
/// <param name="LocalSeriesId">For <see cref="SyncReviewActions.Series"/>: the local series to add the books to</param>
/// <param name="LocalLibraryId">For <see cref="SyncReviewActions.Library"/>: the local library to make a new series in</param>
public sealed record SyncReviewDecisionDto(string SeriesId, string Action, string? LocalSeriesId, string? LocalLibraryId);

/// <summary>Body of <c>POST remotes/{id}/review</c></summary>
public sealed record SyncReviewRequestDto(IReadOnlyList<SyncReviewDecisionDto> Decisions);

/// <summary>Where the books of a remote series go (<c>GET remotes/{id}/placements</c>)</summary>
/// <param name="SeriesId">The series id on the remote</param>
/// <param name="Title">Its title on the remote</param>
/// <param name="LocalSeriesId">The local series its books join, null: a new series in <paramref name="LocalLibraryId"/></param>
/// <param name="LocalLibraryId">The local library</param>
/// <param name="Automatic">Remembered from the first copy, not an admin's choice</param>
/// <param name="LocalSeriesTitle">The local series' title, null when none</param>
/// <param name="LocalLibraryName">The local library's name</param>
/// <param name="CreatedDate">When it was decided</param>
public sealed record SyncPlacementDto(string SeriesId, string Title, string? LocalSeriesId, string? LocalLibraryId, bool Automatic, string? LocalSeriesTitle,
    string? LocalLibraryName, DateTime CreatedDate);

/// <summary>Body of <c>POST remotes/{id}/placements/delete</c>: forget these placements (the series are placed again by the next run)</summary>
public sealed record SyncSeriesIdsDto(IReadOnlyList<string> SeriesIds);
