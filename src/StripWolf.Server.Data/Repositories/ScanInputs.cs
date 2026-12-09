using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Data.Repositories;

/// <summary>A series folder (or one-shot file) found by the scanner</summary>
/// <param name="Url">Canonical path (the identity of the series within its library)</param>
/// <param name="Name">Folder name (default title and sort title)</param>
/// <param name="FileLastModified">Modification time of the folder</param>
/// <param name="Oneshot">true for a book directly in the library root (or the one-shots folder)</param>
public sealed record ScannedSeries(string Url, string Name, DateTime FileLastModified, bool Oneshot = false);

/// <summary>A book file found by the scanner</summary>
/// <param name="Url">Canonical path (the identity of the book within its library)</param>
/// <param name="Name">File name without extension (default title)</param>
/// <param name="FileSize">Size in bytes</param>
/// <param name="FileLastModified">Modification time</param>
/// <param name="Oneshot">true for a one-shot</param>
public sealed record ScannedBook(string Url, string Name, long FileSize, DateTime FileLastModified, bool Oneshot = false);

/// <summary>A stored series, for diffing against the file system</summary>
public sealed record SeriesFileRow(string Id, string Url, string Name, DateTime FileLastModified, bool Deleted);

/// <summary>A stored book, for diffing against the file system</summary>
public sealed record BookFileRow(string Id, string SeriesId, string Url, long FileSize, DateTime FileLastModified, bool Deleted, string MediaStatus, string FileHash);

/// <summary>What <see cref="ScanRepository.ScanSeriesAsync"/> changed. Added and changed books need (re-)analysis.</summary>
public sealed record SeriesScanResult(
    string SeriesId,
    bool SeriesCreated,
    IReadOnlyList<string> BooksAdded,
    IReadOnlyList<string> BooksChanged,
    IReadOnlyList<string> BooksRestored,
    IReadOnlyList<string> BooksDeleted);

/// <summary>Result of analyzing a book file (Core's archive reader), stored by <see cref="ScanRepository.SaveAnalysisAsync"/></summary>
/// <param name="Status">READY, ERROR or UNSUPPORTED</param>
/// <param name="MediaType">Detected media type, e.g. application/zip</param>
/// <param name="Comment">Error details for ERROR/UNSUPPORTED ("" otherwise)</param>
/// <param name="Pages">Pages in reading order (numbered from 1 in this order)</param>
public sealed record MediaAnalysis(
    string Status,
    string MediaType,
    string Comment,
    IReadOnlyList<MediaPageInput> Pages,
    bool EpubDivinaCompatible = false,
    bool EpubIsKepub = false);

/// <summary>One analyzed page: archive entry name, media type, dimensions and size when known</summary>
public sealed record MediaPageInput(string FileName, string MediaType, int? Width, int? Height, long? FileSize, string FileHash = "");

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
    public IReadOnlyList<AuthorDto>? Authors { get; init; }
    public IReadOnlyList<string>? Tags { get; init; }
    public string? Isbn { get; init; }
    public IReadOnlyList<WebLinkDto>? Links { get; init; }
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
    public IReadOnlyList<WebLinkDto>? Links { get; init; }
    public IReadOnlyList<AlternateTitleDto>? AlternateTitles { get; init; }
}
