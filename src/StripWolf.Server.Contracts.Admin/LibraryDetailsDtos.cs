namespace StripWolf.Server.Contracts.Admin;

/// <summary>
/// <c>GET /api/stripwolf/v1/admin/libraries/{id}/details</c>: the detailed statistics of one library (docs/stripwolf-api.md,
/// "GET admin/libraries/{id}/details"): every file of the library the server knows, also ignored files and originals hidden by a
/// replacement; books in the trash are only counted in <paramref name="TrashCount"/>. From the database only, but over every book and
/// page of the library, so the browser asks for it on the library's "Statistics" page only.
/// </summary>
/// <param name="SeriesCount">Series with at least one counted book</param>
/// <param name="FileSizes">The books' file sizes in bytes; its <c>count</c> is the number of books</param>
/// <param name="PageCounts">The pages of the analyzed books (media status <c>READY</c>)</param>
/// <param name="BooksPerSeries">Books per series</param>
/// <param name="Extensions">Per file extension (lower case, no dot; <c>""</c>: none), most books first</param>
/// <param name="Contents">What the files really are as detected (<c>CBZ</c>, <c>CBR</c>, <c>CB7</c>, <c>CBT</c>, <c>PDF</c>,
/// <c>EPUB</c>, <c>ACBF</c>; the extension in upper case for files not analyzed yet), most books first</param>
/// <param name="Statuses">Books per media status (<c>READY</c>, <c>UNKNOWN</c>, <c>OUTDATED</c>, <c>ERROR</c>, <c>UNSUPPORTED</c>)</param>
/// <param name="FileSizeRanges">Books per file size range (bytes)</param>
/// <param name="PageCountRanges">Analyzed books per page count range</param>
/// <param name="PageImages">Pages per image type, most pages first</param>
/// <param name="LargestFiles">The 5 largest files (<c>value</c>: bytes)</param>
/// <param name="MostPages">The 5 analyzed books with the most pages (<c>value</c>: pages)</param>
/// <param name="FewestPages">The 5 analyzed books with the fewest pages</param>
/// <param name="ComicInfoCount">Books whose file holds a ComicInfo.xml</param>
/// <param name="SolidCount">Solid RAR or 7z archives</param>
/// <param name="ConvertedCount">Books with a converted CBZ kept by the server</param>
/// <param name="ConvertedSize">Bytes of those CBZs</param>
/// <param name="IgnoredCount">Files kept out of the catalogue (counted above too)</param>
/// <param name="TrashCount">Books in the trash, not counted above</param>
/// <param name="Seconds">How long counting took on the server</param>
public sealed record LibraryDetailStatsDto(
    string LibraryId,
    int SeriesCount,
    NumberSummaryDto FileSizes,
    NumberSummaryDto PageCounts,
    NumberSummaryDto BooksPerSeries,
    IReadOnlyList<FormatStatsDto> Extensions,
    IReadOnlyList<NamedCountDto> Contents,
    IReadOnlyList<NamedCountDto> Statuses,
    IReadOnlyList<RangeCountDto> FileSizeRanges,
    IReadOnlyList<RangeCountDto> PageCountRanges,
    IReadOnlyList<PageImageStatsDto> PageImages,
    IReadOnlyList<BookFigureDto> LargestFiles,
    IReadOnlyList<BookFigureDto> MostPages,
    IReadOnlyList<BookFigureDto> FewestPages,
    int ComicInfoCount,
    int SolidCount,
    int ConvertedCount,
    long ConvertedSize,
    int IgnoredCount,
    int TrashCount,
    double Seconds)
{
    /// <summary>How the books are identified: by ISBN or issue UPC, and where it came from (absent from an older server)</summary>
    public LibraryIdentificationDto? Identification { get; init; }
}

/// <summary>
/// How the books of a library are identified. A book is identified when it has a number that names exactly its album or issue: an ISBN,
/// or for a comic without one the UPC of a single issue (with its 5-digit add-on). Counted are the books of the catalogue (not in the
/// trash, not ignored, not hidden by a replacement), as on the library card.
/// </summary>
/// <param name="Books">The books counted</param>
/// <param name="Identified">Of those, the books with an ISBN or an issue UPC</param>
/// <param name="Ways">How they were identified, every way in a fixed order (also with 0 books); each book counts once, an ISBN wins over a UPC</param>
/// <param name="OtherCodes">Of the books not identified, those with another barcode number only (European product code, ISSN, UPC
/// without its issue add-on): it finds duplicates, but no catalogue knows it</param>
/// <param name="Unidentified">The books not identified (<paramref name="OtherCodes"/> included)</param>
/// <param name="OtherIsbns">Books with more than one ISBN (such as a print and a digital edition)</param>
/// <param name="Lookups">Of the identified books, the online lookup: <c>FOUND</c>, <c>NOT_FOUND</c>, <c>FAILED</c>, <c>NOT_YET</c>, in that order</param>
/// <param name="LookupEnabled">The library looks books up in online catalogues (<c>lookupIsbnMetadata</c>)</param>
public sealed record LibraryIdentificationDto(int Books, int Identified, IReadOnlyList<IdentificationWayDto> Ways, int OtherCodes, int Unidentified,
    int OtherIsbns, IReadOnlyList<NamedCountDto> Lookups, bool LookupEnabled)
{
    /// <summary>Of the books not identified, those whose back cover the barcode search has not read yet</summary>
    public int BarcodePending { get; init; }

    /// <summary>Of the books not identified, those whose imprint pages the OCR has not read yet</summary>
    public int OcrPending { get; init; }
}

/// <summary>The books identified one way</summary>
/// <param name="Kind"><c>ISBN</c> or <c>UPC</c></param>
/// <param name="Source"><c>COMICINFO</c> (ComicInfo.xml or EPUB metadata), <c>BARCODE</c>, <c>OCR</c>, <c>MATCHED</c> (picked from a
/// catalogue search, ISBN only) or <c>USER</c> (edited, ISBN only)</param>
public sealed record IdentificationWayDto(string Kind, string Source, long Count);

/// <summary>Count, sum, smallest, largest, average and median of some numbers (0 without values)</summary>
/// <param name="Median">The middle value; null where it is not computed (the page images)</param>
public sealed record NumberSummaryDto(long Count, long Sum, long Min, long Max, double Average, double? Median);

/// <summary>The books of one file extension</summary>
/// <param name="Contents">What these files really are (a <c>.cbr</c> that is a ZIP archive counts as <c>CBZ</c>)</param>
public sealed record FormatStatsDto(string Extension, NumberSummaryDto FileSizes, NumberSummaryDto PageCounts, IReadOnlyList<NamedCountDto> Contents);

/// <summary>A count with a name</summary>
public sealed record NamedCountDto(string Name, long Count);

/// <summary>Books whose value lies from <paramref name="From"/> (included) up to <paramref name="To"/> (excluded; null: no end)</summary>
public sealed record RangeCountDto(long From, long? To, long Count);

/// <summary>The pages of one image type</summary>
/// <param name="FileSizes">Bytes, of the pages whose size is known</param>
/// <param name="Widths">Pixels, of the pages whose dimensions are known (the library option <c>analyzeDimensions</c>)</param>
/// <param name="Heights">Pixels, of the same pages</param>
/// <param name="Landscape">Of those pages, the ones wider than high (often double pages)</param>
public sealed record PageImageStatsDto(string MediaType, long Pages, NumberSummaryDto FileSizes, NumberSummaryDto Widths, NumberSummaryDto Heights, long Landscape);

/// <summary>A book that stands out, with its value (bytes or pages)</summary>
public sealed record BookFigureDto(string BookId, string SeriesId, string Name, string SeriesTitle, long Value);
