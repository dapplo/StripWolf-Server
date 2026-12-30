namespace StripWolf.Server.Contracts.Admin;

/// <summary>A remote Komga or StripWolf Server (<c>GET admin/remote-servers</c>): used by the sync and by imports from a remote</summary>
/// <param name="Id">Its id on this server (the same as <see cref="SyncRemoteDto.Id"/>)</param>
/// <param name="Name">The name an admin gave it</param>
/// <param name="Kind">One of <see cref="RemoteKinds"/></param>
/// <param name="Url">Its address</param>
/// <param name="KeyHint">The last four characters of its API key (the key is never shown again)</param>
/// <param name="Sync">Its books are synced (the Sync page lists it); off: it is only used to pick books to import</param>
/// <param name="CreatedDate">When it was added</param>
/// <param name="LastModifiedDate">When it last changed</param>
public sealed record RemoteServerDto(string Id, string Name, string Kind, string Url, string KeyHint, bool Sync, DateTime CreatedDate, DateTime LastModifiedDate);

/// <summary>Body of <c>POST admin/remote-servers</c> and <c>PATCH admin/remote-servers/{id}</c> (its sync settings are kept)</summary>
/// <param name="Name">1 to 100 characters</param>
/// <param name="Kind">One of <see cref="RemoteKinds"/></param>
/// <param name="Url">Absolute http or https, no user info, query or fragment</param>
/// <param name="ApiKey">An API key of a user on the remote; required for a new server, null or empty on a change keeps the stored key</param>
/// <param name="Sync">Sync its books (set up on the Sync page)</param>
public sealed record RemoteServerRequestDto(string? Name, string? Kind, string? Url, string? ApiKey, bool Sync);

/// <summary>A library a remote server offers (<c>GET admin/remote-servers/{id}/libraries</c>)</summary>
public sealed record RemoteServerLibraryDto(string Id, string Name);

/// <summary>A series of a remote server</summary>
/// <param name="Id">The series id on the remote</param>
/// <param name="LibraryId">Its library on the remote</param>
/// <param name="Title">Its title</param>
/// <param name="Books">Its number of books</param>
public sealed record RemoteServerSeriesDto(string Id, string LibraryId, string Title, int Books);

/// <summary>A page of a remote server's series; <paramref name="Next"/> is the cursor of the next page, null at the end</summary>
public sealed record RemoteServerSeriesPageDto(IReadOnlyList<RemoteServerSeriesDto> Content, string? Next);

/// <summary>What became of a remote book here (<see cref="RemoteBookPickDto.Status"/>)</summary>
public static class RemoteBookStatuses
{
    /// <summary>Neither here nor picked</summary>
    public const string New = "NEW";

    /// <summary>This server has it (the same file, the same ISBN, or a file of the same name and size)</summary>
    public const string InLibrary = "IN_LIBRARY";

    /// <summary>This server has it in another file, such as a CBR for the remote's CBZ: a book of the same series, number and title (<see cref="RemoteBookPickDto.Local"/>)</summary>
    public const string SameName = "SAME_NAME";

    /// <summary>Picked: <see cref="RemoteBookPickDto.Import"/> tells how far it got</summary>
    public const string Picked = "PICKED";
}

/// <summary>A book of a remote series, with what became of it here (<c>GET admin/remote-servers/{id}/series/{seriesId}/books</c>)</summary>
/// <param name="Id">The book id on the remote</param>
/// <param name="SeriesId">Its series on the remote</param>
/// <param name="FileName">Its file name</param>
/// <param name="Size">Its size in bytes</param>
/// <param name="Title">Its title on the remote, "" when unknown</param>
/// <param name="Number">Its number on the remote, null when unknown</param>
/// <param name="Isbn">Its ISBN, "" when unknown</param>
/// <param name="Status">One of <see cref="RemoteBookStatuses"/></param>
/// <param name="Import">Its newest pick, null when it was never picked</param>
/// <param name="Local">The book here with the same series, number and title (<see cref="RemoteBookStatuses.SameName"/>), else null</param>
public sealed record RemoteBookPickDto(string Id, string SeriesId, string FileName, long Size, string Title, string? Number, string Isbn, string Status, RemoteImportDto? Import,
    RemoteBookLocalDto? Local = null);

/// <summary>The local book a remote book was recognized as by its names</summary>
/// <param name="Id">The local book's id</param>
/// <param name="LibraryId">Its library</param>
/// <param name="FileName">Its file name</param>
public sealed record RemoteBookLocalDto(string Id, string LibraryId, string FileName);

/// <summary>States of a picked remote book (<see cref="RemoteImportDto.State"/>)</summary>
public static class RemoteImportStates
{
    public const string Queued = "QUEUED";
    public const string Downloading = "DOWNLOADING";

    /// <summary>In the import folder: the Import page's list shows what became of it</summary>
    public const string Downloaded = "DOWNLOADED";

    public const string Failed = "FAILED";
}

/// <summary>A book picked on a remote server to import (<c>GET admin/imports/remote</c>)</summary>
/// <param name="Id">The pick's id</param>
/// <param name="RemoteId">The remote server</param>
/// <param name="RemoteBookId">The book id on the remote</param>
/// <param name="LibraryId">The library whose import folder it goes into</param>
/// <param name="Series">The series title on the remote</param>
/// <param name="FileName">The file name on the remote</param>
/// <param name="Size">Its size in bytes</param>
/// <param name="State">One of <see cref="RemoteImportStates"/></param>
/// <param name="Error">Why it failed, null otherwise</param>
/// <param name="Path">Where it is written, relative to the import folder; null before its download starts</param>
/// <param name="Bytes">Bytes downloaded so far (while it downloads)</param>
/// <param name="CreatedDate">When it was picked</param>
/// <param name="EndedDate">When it was downloaded or failed</param>
public sealed record RemoteImportDto(long Id, string RemoteId, string RemoteBookId, string LibraryId, string Series, string FileName, long Size, string State, string? Error,
    string? Path, long Bytes, DateTime CreatedDate, DateTime? EndedDate);

/// <summary>How many picks are in each state (<c>GET admin/imports/remote/counts</c>)</summary>
/// <param name="Failed">Could not be downloaded: try again, or remove</param>
/// <param name="Downloading">Being downloaded</param>
/// <param name="Queued">Wait for their download</param>
/// <param name="Downloaded">Downloaded in the last 30 days</param>
/// <param name="ToDecide">Files in the import folders that need a decision, however they got there (<c>GET admin/imports</c>)</param>
public sealed record RemoteImportCountsDto(int Failed, int Downloading, int Queued, int Downloaded, int ToDecide);

/// <summary>Body of <c>POST admin/imports/remote</c>: books of one remote series to import into a library's import folder</summary>
/// <param name="RemoteId">The remote server</param>
/// <param name="LibraryId">A library with an import folder</param>
/// <param name="SeriesId">The series on the remote</param>
/// <param name="BookIds">Its books to import (1 to 500)</param>
public sealed record RemoteImportRequestDto(string? RemoteId, string? LibraryId, string? SeriesId, IReadOnlyList<string>? BookIds);

/// <summary>A library books from a remote can be imported into (<c>GET admin/imports/remote/targets</c>): one with an import folder</summary>
/// <param name="LibraryId">The library</param>
/// <param name="Name">Its name</param>
/// <param name="Problem">Why its import folder cannot be used now (in English), null when it works</param>
public sealed record RemoteImportTargetDto(string LibraryId, string Name, string? Problem)
{
    /// <summary>
    /// What is wrong, as a code: <c>MISSING</c>, <c>OVERLAPS_LIBRARY</c>, <c>OVERLAPS_IMPORT_FOLDER</c>, <c>NO_WRITE_FOLDER</c> or
    /// <c>LIBRARY_UNAVAILABLE</c>; null when the folder works
    /// </summary>
    public string? ProblemCode { get; init; }

    /// <summary>The other library's name (<c>OVERLAPS_LIBRARY</c>)</summary>
    public string? ProblemLibrary { get; init; }
}
