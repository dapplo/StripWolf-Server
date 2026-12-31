namespace StripWolf.Server.Contracts.Admin;

/// <summary>How an import folder places what it identifies (<see cref="ImportFolderDto.Mode"/>)</summary>
public static class ImportModes
{
    /// <summary>Files the server is sure about are placed right away (the default)</summary>
    public const string WhenSure = "WHEN_SURE";

    /// <summary>Every file waits for an admin's Accept</summary>
    public const string Ask = "ASK";
}

/// <summary>Where an imported file stands (<see cref="ImportItemDto.State"/>)</summary>
public static class ImportStates
{
    public const string Waiting = "WAITING";
    public const string NeedsDecision = "NEEDS_DECISION";
    public const string Ready = "READY";
    public const string Duplicate = "DUPLICATE";
    public const string Failed = "FAILED";
    public const string Placed = "PLACED";
    public const string Discarded = "DISCARDED";

    /// <summary>No comic: cleaned up (<see cref="ImportFolderDto.CleanUp"/>), kept in <c>.imported</c> as long as an original</summary>
    public const string Removed = "REMOVED";
}

/// <summary>The files an import folder cleans up when nothing else is set (<see cref="ImportFolderDto.CleanUp"/>)</summary>
public static class ImportCleanUpDefaults
{
    public static readonly IReadOnlyList<string> Endings =
        [".nfo", ".nzb", ".sfv", ".par2", ".srr", ".diz", ".url", ".txt", ".jpg", ".jpeg", ".png", ".gif", ".webp"];
}

/// <summary>The import folder of a library (<c>GET imports/folders</c>)</summary>
/// <param name="LibraryId">The library the files go into (its root when that is writable, else its write folder)</param>
/// <param name="LibraryName">The library's name</param>
/// <param name="Path">The folder on the server</param>
/// <param name="Mode">One of <see cref="ImportModes"/></param>
/// <param name="Counts">Files by state (<see cref="ImportStates"/>); a state without files is left out</param>
/// <param name="Originals">Originals of placed files and cleaned-up files kept in the folder's <c>.imported</c> folder</param>
/// <param name="OriginalBytes">Their size in bytes</param>
/// <param name="KeepOriginalsDays">Days they are kept before they are deleted</param>
/// <param name="Problem">What is wrong with the folder (in English), null when it works; <see cref="ProblemCode"/> says it in a code</param>
public sealed record ImportFolderDto(
    string LibraryId,
    string LibraryName,
    string Path,
    string Mode,
    IReadOnlyDictionary<string, int> Counts,
    int Originals,
    long OriginalBytes,
    int KeepOriginalsDays,
    string? Problem)
{
    /// <summary>The endings (<c>.nfo</c>) of the files that are no comics and are moved out of the way; empty: none</summary>
    public IReadOnlyList<string> CleanUp { get; init; } = [];

    /// <summary>
    /// What is wrong, as a code: <c>MISSING</c>, <c>OVERLAPS_LIBRARY</c>, <c>OVERLAPS_IMPORT_FOLDER</c>, <c>NO_WRITE_FOLDER</c> or
    /// <c>LIBRARY_UNAVAILABLE</c>; null when the folder works
    /// </summary>
    public string? ProblemCode { get; init; }

    /// <summary>The other library's name (<c>OVERLAPS_LIBRARY</c>)</summary>
    public string? ProblemLibrary { get; init; }
}

/// <summary>Body of <c>PUT imports/folders/{libraryId}</c></summary>
/// <param name="Path">An absolute folder path outside every library root and write folder; created when its parent exists</param>
/// <param name="Mode">One of <see cref="ImportModes"/>; null: <see cref="ImportModes.WhenSure"/></param>
public sealed record ImportFolderRequestDto(string Path, string? Mode)
{
    /// <summary>
    /// The endings of the files to clean up (<c>.nfo</c>, <c>nfo</c> or <c>*.nfo</c>); empty: none; null: unchanged, for a new folder
    /// <see cref="ImportCleanUpDefaults"/>
    /// </summary>
    public IReadOnlyList<string>? CleanUp { get; init; }
}

/// <summary>What one source says about an imported file</summary>
/// <param name="Source"><c>COMICINFO</c>, <c>EPUB</c>, <c>FILE_NAME</c>, <c>FOLDER</c>, <c>BARCODE</c> or <c>CATALOGUE</c></param>
/// <param name="Detail">The catalogue's name for <c>CATALOGUE</c></param>
public sealed record ImportClueDto(string Source, string? Series, string? Number, string? Title, string? Isbn, string? Detail);

/// <summary>Where an imported file goes</summary>
/// <param name="SeriesId">The existing series, null for a new one</param>
/// <param name="Series">The series' title</param>
/// <param name="Folder">The folder relative to the library's root (or write folder)</param>
/// <param name="FileName">The file name without extension</param>
public sealed record ImportTargetDto(string? SeriesId, string Series, string Folder, string FileName, string? Number, string? Title);

/// <summary>A file of an import folder (<c>GET imports</c>)</summary>
/// <param name="Path">Relative to the import folder</param>
/// <param name="FileHash">XXH3-128, empty until it was checked</param>
/// <param name="Format">CBZ, CBR, CB7, CBT, PDF, EPUB or ACBF; null until checked or when it is no book</param>
/// <param name="State">One of <see cref="ImportStates"/></param>
/// <param name="Reason">Why it waits or failed (<c>NO_SERIES</c>, <c>SEVERAL_SERIES</c>, <c>ONE_SOURCE</c>, <c>NO_NUMBER</c>,
/// <c>NUMBER_TAKEN</c>, <c>NAME_TAKEN</c>, <c>SAME_FILE</c>, <c>SAME_ISBN</c>, <c>SAME_NUMBER</c>, <c>NO_FOLDER</c>, <c>NO_WRITE_FOLDER</c>,
/// <c>ASK_MODE</c>, <c>BETTER_QUALITY</c>, <c>HELD</c>, <c>NOT_A_BOOK</c>, <c>UNREADABLE</c>, <c>PLACE_FAILED</c>)</param>
/// <param name="Detail">More about a failure, in English; the series with <c>SAME_NUMBER</c>, the series the names point at with <c>SEVERAL_SERIES</c></param>
/// <param name="Target">The plan or proposal</param>
/// <param name="DuplicateBookId">The library's book it duplicates</param>
/// <param name="Held">Its placement was undone: it is never placed without an admin again</param>
/// <param name="BookId">The book it became</param>
/// <param name="PlacedPath">Where it was placed</param>
/// <param name="OriginalKept">The original is still in <c>.imported</c> (or <c>.rejected</c>)</param>
public sealed record ImportItemDto(
    long Id,
    string LibraryId,
    string Path,
    long FileSize,
    DateTime FileLastModified,
    string FileHash,
    string? Format,
    int Pages,
    string State,
    string? Reason,
    string? Detail,
    IReadOnlyList<ImportClueDto> Clues,
    ImportTargetDto? Target,
    string? DuplicateBookId,
    bool Held,
    string? BookId,
    string? PlacedPath,
    bool OriginalKept,
    DateTime? PlacedDate,
    DateTime CreatedDate,
    DateTime LastModifiedDate)
{
    /// <summary>The file was converted to CBZ before it was placed (a PDF, comic EPUB, solid archive or ACBF): the CBZ is the book</summary>
    public bool Converted { get; init; }

    /// <summary>The file compared with the library's copy, for a duplicate in another file (<c>SAME_ISBN</c>, <c>SAME_NUMBER</c>); null otherwise</summary>
    public ImportQualityDto? Quality { get; init; }

    /// <summary>The library's book this better copy replaces (reason <c>BETTER_QUALITY</c>), or replaced once placed: hidden, never deleted</summary>
    public string? ReplacesBookId { get; init; }
}

/// <summary>What the quality comparison says (<see cref="ImportQualityDto.Verdict"/>)</summary>
public static class ImportQualityVerdicts
{
    public const string Better = "BETTER";
    public const string Same = "SAME";
    public const string Worse = "WORSE";
    public const string Unknown = "UNKNOWN";
}

/// <summary>The quality of one book file</summary>
/// <param name="Pages">Its pages</param>
/// <param name="Width">Width of the median page in pixels, 0 when unknown</param>
/// <param name="Height">Height of the median page in pixels, 0 when unknown</param>
/// <param name="BytesPerPage">Average bytes of a page image</param>
/// <param name="MediaType">The most common page image type</param>
/// <param name="FileSize">The file's size in bytes</param>
public sealed record ImportBookQualityDto(int Pages, int Width, int Height, long BytesPerPage, string? MediaType, long FileSize);

/// <summary>An imported file compared with the library's copy</summary>
/// <param name="Import">The imported file (as it would be placed: the CBZ when it is converted); null when not measured</param>
/// <param name="Library">The library's copy; null when not analyzed</param>
/// <param name="Verdict">One of <see cref="ImportQualityVerdicts"/></param>
/// <param name="Reason"><c>HIGHER_RESOLUTION</c>, <c>LESS_COMPRESSED</c>, <c>LOWER_RESOLUTION</c>, <c>MORE_COMPRESSED</c>, <c>FEWER_PAGES</c>,
/// <c>SAME_QUALITY</c>, <c>PDF</c> or <c>NO_SIZES</c></param>
public sealed record ImportQualityDto(ImportBookQualityDto? Import, ImportBookQualityDto? Library, string Verdict, string Reason);

/// <summary>Body of <c>POST imports/{id}/place</c>: everything optional, the proposal is taken for what is left out</summary>
/// <param name="SeriesId">An existing series of the library</param>
/// <param name="NewSeries">The title of a new series (an existing series of that name is joined instead)</param>
/// <param name="Number">The book's number</param>
/// <param name="Title">The book's title ("" for none)</param>
public sealed record ImportPlaceDto(string? SeriesId, string? NewSeries, string? Number, string? Title)
{
    /// <summary>Replace the library's copy of a duplicate (<see cref="ImportItemDto.DuplicateBookId"/>) with this file; the other fields are ignored then</summary>
    public bool Replace { get; init; }
}

/// <summary>A recorded file operation of an import (<c>GET imports/{id}/operations</c>)</summary>
/// <param name="Kind"><c>COPY</c>, <c>MOVE</c> or <c>DELETE</c></param>
public sealed record ImportOperationDto(string Kind, string Source, string? Destination, DateTime Date, DateTime? UndoneDate);

/// <summary>Answer of <c>POST imports/originals/delete</c></summary>
/// <param name="Deleted">The number of originals deleted</param>
public sealed record ImportOriginalsDeletedDto(int Deleted);
