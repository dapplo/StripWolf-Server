namespace StripWolf.Server.Application.Persistence;

/// <summary>A series folder (or one-shot file) found by the scanner</summary>
/// <param name="Url">Canonical path (the identity of the series within its library)</param>
/// <param name="Name">Folder name (default title and sort title)</param>
/// <param name="FileLastModified">Modification time of the folder</param>
/// <param name="Oneshot">true for a book directly in the library root (or the one-shots folder)</param>
/// <param name="Title">The readable title from the folder and its books' file names; null: <paramref name="Name"/></param>
/// <param name="Folder">The folder the series lies in, relative to the library folder, '/' separated; "" at the top</param>
/// <param name="FolderAuthor">The person its author folder is named after (<see cref="FolderRules"/>), null without one</param>
public sealed record ScannedSeries(string Url, string Name, DateTime FileLastModified, bool Oneshot = false, string? Title = null,
    string Folder = "", string? FolderAuthor = null);


/// <summary>A book file found by the scanner</summary>
/// <param name="Url">Canonical path (the identity of the book within its library)</param>
/// <param name="Name">File name without extension (default title)</param>
/// <param name="FileSize">Size in bytes</param>
/// <param name="FileLastModified">Modification time</param>
/// <param name="Oneshot">true for a one-shot</param>
/// <param name="Title">The title from the file name; null: <paramref name="Name"/></param>
/// <param name="Number">The number from the file name as written; null when it has none</param>
/// <param name="NumberSort">That number as a value to sort by; null when it has none</param>
public sealed record ScannedBook(string Url, string Name, long FileSize, DateTime FileLastModified, bool Oneshot = false,
    string? Title = null, string? Number = null, float? NumberSort = null);


/// <summary>A stored series, for diffing against the file system</summary>
public sealed record SeriesFileRow(string Id, string Url, string Name, DateTime FileLastModified, bool Deleted);


/// <summary>A stored book, for diffing against the file system</summary>
public sealed record BookFileRow(string Id, string SeriesId, string Url, long FileSize, DateTime FileLastModified, bool Deleted, string MediaStatus, string FileHash);


/// <summary>
/// What <see cref="IScanRepository.ScanSeriesAsync"/> changed. Added and changed books need (re-)analysis; moved books (a known file
/// under a new path, see the method) keep their analysis.
/// </summary>
public sealed record SeriesScanResult(
    string SeriesId,
    bool SeriesCreated,
    IReadOnlyList<string> BooksAdded,
    IReadOnlyList<string> BooksChanged,
    IReadOnlyList<string> BooksRestored,
    IReadOnlyList<string> BooksDeleted,
    IReadOnlyList<string>? BooksMoved = null);


/// <summary>A trashed book that took over a new book's file by hash (<c>TakeOverTrashedTwinAsync</c>); the removed row's thumbnail files to delete</summary>
public sealed record HashTakeOver(string KeptBookId, IReadOnlyList<string> RemovedThumbnailFiles);


/// <summary>What storing an analysis left: the book's ignored reason (null: it is part of the catalogue; see IgnoreSql)</summary>
public sealed record SavedAnalysis(string? IgnoredReason);


/// <summary>Result of analyzing a book file (<see cref="ComicFiles.IComicFiles"/>), stored by <see cref="IScanRepository.SaveAnalysisAsync"/></summary>
/// <param name="Status">READY, ERROR or UNSUPPORTED</param>
/// <param name="MediaType">Detected media type, e.g. application/zip</param>
/// <param name="Comment">Error details for ERROR/UNSUPPORTED ("" otherwise)</param>
/// <param name="Pages">Pages in reading order (numbered from 1 in this order)</param>
/// <param name="Detail">What exactly went wrong, for an admin (the exception, the pages that failed and why); null when nothing did</param>
/// <param name="ContentSamples">For PDFs: the pages sampled to tell a comic from a text book and what each looked like; null otherwise</param>
public sealed record MediaAnalysis(
    string Status,
    string MediaType,
    string Comment,
    IReadOnlyList<MediaPageInput> Pages,
    bool EpubDivinaCompatible = false,
    bool EpubIsKepub = false,
    string? ContentKind = null,
    bool Solid = false,
    string? Detail = null,
    IReadOnlyList<StripWolf.Server.Domain.ContentSample>? ContentSamples = null);


/// <summary>
/// One analyzed page: archive entry name, media type, dimensions and size when known, and what ComicInfo's <c>Pages</c> says about
/// it: normalized page types (space separated), double page, bookmark; the CRC-32 the archive declares for the entry (null when it
/// declares none), which finds repeated pages without reading them; the panels of the book's ACBF document for the page (null or
/// empty: none)
/// </summary>
public sealed record MediaPageInput(string FileName, string MediaType, int? Width, int? Height, long? FileSize, string FileHash = "",
    string? PageType = null, bool DoublePage = false, string? Bookmark = null, uint? Crc32 = null,
    IReadOnlyList<StripWolf.Formats.Panels.Panel>? AcbfPanels = null);


/// <summary>
/// ComicInfo's information about one stored page (metadata refresh without a new analysis): applied to the page with this 1-based
/// number; <see cref="Width"/>/<see cref="Height"/> only fill dimensions the server did not measure
/// </summary>
public sealed record PageMetadataInput(int Number, string? PageType, bool DoublePage, string? Bookmark, int? Width, int? Height);


/// <summary>Outcome of <see cref="IScanRepository.ApplyPageMetadataAsync"/>: the cover page (first FrontCover, else 1) before and after</summary>
public sealed record PageMetadataResult(bool Found, int PreviousCoverPage, int CoverPage);


/// <summary>
/// The ComicInfo.xml values stored besides Komga's book metadata (table <c>book_comicinfo</c> and the character, team and location
/// lists). Read-only: replaced as a whole whenever the file's ComicInfo is read. See docs/comicinfo.md.
/// </summary>
public sealed record ComicInfoInput
{
    public string? Series { get; init; }
    public int? Volume { get; init; }
    public int? Count { get; init; }
    public string? AlternateSeries { get; init; }
    public string? AlternateNumber { get; init; }
    public int? AlternateCount { get; init; }
    public string? StoryArc { get; init; }
    public string? StoryArcNumber { get; init; }
    public string? SeriesGroup { get; init; }
    public string? Imprint { get; init; }
    public string? Format { get; init; }
    public string? Notes { get; init; }
    public string? ScanInformation { get; init; }
    public string? Review { get; init; }
    public decimal? CommunityRating { get; init; }
    public string? BlackAndWhite { get; init; }
    public string? Manga { get; init; }
    public string? AgeRating { get; init; }
    public string? LanguageIso { get; init; }
    public string? Gtin { get; init; }
    public string? MainCharacterOrTeam { get; init; }
    public int? PageCount { get; init; }
    public IReadOnlyList<string> Characters { get; init; } = [];
    public IReadOnlyList<string> Teams { get; init; } = [];
    public IReadOnlyList<string> Locations { get; init; } = [];
}


/// <summary>
/// Book metadata read from the file (ComicInfo.xml). Null fields were not present and keep the stored value; present fields
/// are applied unless the field is locked by a manual edit.
/// </summary>
public sealed record BookMetadataInput
{
    public string? Title { get; init; }
    public string? Summary { get; init; }
    public string? Number { get; init; }
    public float? NumberSort { get; init; }
    public DateOnly? ReleaseDate { get; init; }
    public IReadOnlyList<Author>? Authors { get; init; }
    public IReadOnlyList<string>? Tags { get; init; }
    public string? Isbn { get; init; }
    public IReadOnlyList<WebLink>? Links { get; init; }
    public string? Publisher { get; init; }
    /// <summary>The book's own reading direction (ComicInfo <c>Manga</c>, an EPUB's <c>page-progression-direction</c>)</summary>
    public ReadingDirection? ReadingDirection { get; init; }
}


/// <summary>
/// Series metadata read from files (ComicInfo.xml of its books, series.json). Null fields were not present; present fields are
/// applied unless locked. The host decides how to combine the books' values (Komga takes the most frequent).
/// </summary>
public sealed record SeriesMetadataInput
{
    public string? Title { get; init; }
    public string? TitleSort { get; init; }
    public SeriesStatus? Status { get; init; }
    public string? Summary { get; init; }
    public ReadingDirection? ReadingDirection { get; init; }
    public string? Publisher { get; init; }
    public int? AgeRating { get; init; }
    public string? Language { get; init; }
    public IReadOnlyList<string>? Genres { get; init; }
    public IReadOnlyList<string>? Tags { get; init; }
    public int? TotalBookCount { get; init; }
    public IReadOnlyList<string>? SharingLabels { get; init; }
    public IReadOnlyList<WebLink>? Links { get; init; }
    public IReadOnlyList<AlternateTitle>? AlternateTitles { get; init; }
}
