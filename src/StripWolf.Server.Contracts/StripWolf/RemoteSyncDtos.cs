namespace StripWolf.Server.Contracts.StripWolf;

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
    public const string Failed = "FAILED";
}

/// <summary>A remote server whose books are copied into a local library (<c>GET remotes</c>)</summary>
/// <param name="Id">The remote's id on this server</param>
/// <param name="Name">The name an admin gave it</param>
/// <param name="Kind">One of <see cref="RemoteKinds"/></param>
/// <param name="Url">The remote's address</param>
/// <param name="KeyHint">The last four characters of its API key (the key is never shown again)</param>
/// <param name="LibraryId">The local library the books go into (its write folder)</param>
/// <param name="ScheduleHours">Hours between scheduled runs, 0: by hand only</param>
/// <param name="ExcludedLibraryIds">Remote libraries that are not synced (empty: all)</param>
/// <param name="Exclusions">The number of excluded remote series</param>
/// <param name="LastRun">The newest run (live while it runs), null before the first</param>
/// <param name="NextRun">When the schedule runs it next, null without a schedule</param>
/// <param name="CreatedDate">When it was added</param>
/// <param name="LastModifiedDate">When its settings last changed</param>
public sealed record SyncRemoteDto(
    string Id,
    string Name,
    string Kind,
    string Url,
    string KeyHint,
    string LibraryId,
    int ScheduleHours,
    IReadOnlyList<string> ExcludedLibraryIds,
    int Exclusions,
    SyncRunDto? LastRun,
    DateTime? NextRun,
    DateTime CreatedDate,
    DateTime LastModifiedDate);

/// <summary>Body of <c>POST remotes</c> and <c>PATCH remotes/{id}</c></summary>
/// <param name="Name">1 to 100 characters</param>
/// <param name="Kind">One of <see cref="RemoteKinds"/></param>
/// <param name="Url">The remote's address: absolute http or https, no user info, query or fragment</param>
/// <param name="ApiKey">An API key of a user on the remote; required for a new remote, null or empty on a change keeps the stored key</param>
/// <param name="LibraryId">A local library with a write folder (or a writable root)</param>
/// <param name="ScheduleHours">0 (by hand only), 1, 6, 12, 24 or 168</param>
/// <param name="ExcludedLibraryIds">Remote libraries not to sync (empty: all, new ones included)</param>
public sealed record SyncRemoteRequestDto(string Name, string Kind, string Url, string? ApiKey, string LibraryId, int ScheduleHours, IReadOnlyList<string>? ExcludedLibraryIds);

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
public sealed record RemoteLibraryDto(string Id, string Name);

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
    SyncCurrentBookDto? Current);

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

/// <summary>A book of a run: copied, failed, or missing (a dry run)</summary>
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

/// <summary>A shared series (<c>GET sync-source/series</c>)</summary>
public sealed record SyncSourceSeriesDto(string Id, string LibraryId, string Title, int Books);

/// <summary>A shared book (<c>GET sync-source/books</c>)</summary>
/// <param name="Id">The book id</param>
/// <param name="SeriesId">Its series</param>
/// <param name="LibraryId">Its library</param>
/// <param name="SeriesTitle">The series title</param>
/// <param name="Folder">The name of its series folder ("" for one-shots), never a full path</param>
/// <param name="FileName">The file name with extension</param>
/// <param name="Size">File size in bytes</param>
/// <param name="Hash">XXH3-128 of the file (lowercase hex), "" when not hashed yet</param>
/// <param name="Isbn">ISBN-13, "" when unknown</param>
/// <param name="Oneshot">A one-shot</param>
public sealed record SyncSourceBookDto(string Id, string SeriesId, string LibraryId, string SeriesTitle, string Folder, string FileName, long Size, string Hash, string Isbn, bool Oneshot);

/// <summary>A page of the sync source, by id</summary>
/// <param name="Content">The items</param>
/// <param name="Next">Pass as <c>after</c> for the next page; null at the end</param>
public sealed record SyncSourcePageDto<T>(IReadOnlyList<T> Content, string? Next);
