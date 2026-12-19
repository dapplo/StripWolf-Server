namespace StripWolf.Server.Domain;

/// <summary>
/// The detailed statistics of one library (<c>GET admin/libraries/{id}/details</c>, the "Statistics" page of a library): every file of
/// the library the server knows (also ignored files and originals hidden by a replacement), books in the trash not counted. Read
/// from the database only (no file is touched), but over every book and page of the library, so it is asked for on its own page and
/// never on the library overview.
/// </summary>
/// <param name="LibraryId">The library</param>
/// <param name="SeriesCount">Series with at least one counted book</param>
/// <param name="FileSizes">The books' file sizes in bytes (its <see cref="NumberSummary.Count"/> is the number of books)</param>
/// <param name="PageCounts">The pages of the analyzed books (media status <c>READY</c> with pages)</param>
/// <param name="BooksPerSeries">Counted books per series</param>
/// <param name="Extensions">Per file extension (lower case without the dot, <c>""</c> for none): file sizes and pages, most books first</param>
/// <param name="Contents">What the files really are, as detected by the analysis (<c>CBZ</c>, <c>CBR</c>, <c>CB7</c>, <c>CBT</c>,
/// <c>PDF</c>, <c>EPUB</c>, <c>ACBF</c>; the extension in upper case for files not analyzed yet), most books first</param>
/// <param name="Statuses">Books per media status (<c>READY</c>, <c>UNKNOWN</c>, <c>OUTDATED</c>, <c>ERROR</c>, <c>UNSUPPORTED</c>)</param>
/// <param name="FileSizeRanges">Books per file size range (<see cref="LibraryDetails.FileSizeBounds"/>)</param>
/// <param name="PageCountRanges">Analyzed books per page count range (<see cref="LibraryDetails.PageCountBounds"/>)</param>
/// <param name="PageImages">The pages of the counted books per image type, most pages first</param>
/// <param name="LargestFiles">The books with the largest files, largest first</param>
/// <param name="MostPages">The analyzed books with the most pages, most first</param>
/// <param name="FewestPages">The analyzed books with the fewest pages, fewest first (often an incomplete or broken file)</param>
/// <param name="ComicInfoCount">Books whose file holds a ComicInfo.xml</param>
/// <param name="SolidCount">Solid RAR or 7z archives (converted to CBZ when the library allows it)</param>
/// <param name="ConvertedCount">Books the server keeps a converted CBZ of</param>
/// <param name="ConvertedSize">Bytes of those CBZs</param>
/// <param name="IgnoredCount">Files kept out of the catalogue (text books, unreadable files an admin ignored)</param>
/// <param name="TrashCount">Books in the trash (their file is gone), not counted above</param>
/// <param name="Seconds">How long counting took</param>
public sealed record LibraryDetailStats(
    string LibraryId,
    int SeriesCount,
    NumberSummary FileSizes,
    NumberSummary PageCounts,
    NumberSummary BooksPerSeries,
    IReadOnlyList<FormatStats> Extensions,
    IReadOnlyList<NamedCount> Contents,
    IReadOnlyList<NamedCount> Statuses,
    IReadOnlyList<RangeCount> FileSizeRanges,
    IReadOnlyList<RangeCount> PageCountRanges,
    IReadOnlyList<PageImageStats> PageImages,
    IReadOnlyList<BookFigure> LargestFiles,
    IReadOnlyList<BookFigure> MostPages,
    IReadOnlyList<BookFigure> FewestPages,
    int ComicInfoCount,
    int SolidCount,
    int ConvertedCount,
    long ConvertedSize,
    int IgnoredCount,
    int TrashCount,
    double Seconds)
{
    /// <summary>How the books are identified (by ISBN or issue UPC, and where it came from)</summary>
    public LibraryIdentification? Identification { get; init; }
}

/// <summary>Count, sum, smallest, largest, average and median of some numbers (all 0 when there are none)</summary>
/// <param name="Median">The middle value (the average of the two middle values for an even count); null where it is not computed</param>
public sealed record NumberSummary(long Count, long Sum, long Min, long Max, double? Median)
{
    public static readonly NumberSummary Empty = new(0, 0, 0, 0, null);

    /// <summary>The average, 0 without values</summary>
    public double Average => Count == 0 ? 0 : Math.Round((double)Sum / Count, 1);

    /// <summary>The summary of <paramref name="values"/> (sorted here) with its median</summary>
    public static NumberSummary Of(List<long> values)
    {
        if (values.Count == 0)
        {
            return Empty with { Median = 0 };
        }
        values.Sort();
        var middle = values.Count / 2;
        var median = values.Count % 2 == 1 ? values[middle] : (values[middle - 1] + values[middle]) / 2.0;
        long sum = 0;
        foreach (var value in values)
        {
            sum += value;
        }
        return new NumberSummary(values.Count, sum, values[0], values[^1], median);
    }
}

/// <summary>The books of one file extension</summary>
/// <param name="Extension">Lower case without the dot (<c>cbz</c>), <c>""</c> for files without one</param>
/// <param name="FileSizes">Their file sizes (its count is the number of books)</param>
/// <param name="PageCounts">The pages of the analyzed ones</param>
/// <param name="Contents">What these files really are (a <c>.cbr</c> that is a ZIP archive counts as <c>CBZ</c>)</param>
public sealed record FormatStats(string Extension, NumberSummary FileSizes, NumberSummary PageCounts, IReadOnlyList<NamedCount> Contents);

/// <summary>A number of books (or pages) with a name</summary>
public sealed record NamedCount(string Name, long Count);

/// <summary>A number of books whose value lies from <paramref name="From"/> (included) up to <paramref name="To"/> (excluded; null: no end)</summary>
public sealed record RangeCount(long From, long? To, long Count);

/// <summary>The pages of one image type</summary>
/// <param name="MediaType">The detected image type (<c>image/jpeg</c>, <c>image/png</c>, <c>image/webp</c>, ...)</param>
/// <param name="Pages">Pages of this type</param>
/// <param name="FileSizes">Their sizes in bytes, of the pages whose size is known (no median)</param>
/// <param name="Widths">Their widths in pixels, of the pages whose dimensions are known (no median)</param>
/// <param name="Heights">Their heights in pixels, of the same pages</param>
/// <param name="Landscape">Of the pages whose dimensions are known, those wider than high (often double pages)</param>
public sealed record PageImageStats(string MediaType, long Pages, NumberSummary FileSizes, NumberSummary Widths, NumberSummary Heights, long Landscape);

/// <summary>A book with the number it stands out by (its file size or its pages)</summary>
public sealed record BookFigure(string BookId, string SeriesId, string Name, string SeriesTitle, long Value);

/// <summary>The fixed ranges of <see cref="LibraryDetailStats"/></summary>
public static class LibraryDetails
{
    private const long MiB = 1024 * 1024;

    /// <summary>Where the file size ranges start: under 10 MiB, 10 to 25, 25 to 50, 50 to 100, 100 to 250, 250 to 500, from 500 MiB</summary>
    public static readonly long[] FileSizeBounds = [0, 10 * MiB, 25 * MiB, 50 * MiB, 100 * MiB, 250 * MiB, 500 * MiB];

    /// <summary>Where the page count ranges start: 1 to 24, 25 to 49, 50 to 99, 100 to 199, 200 to 499, from 500</summary>
    public static readonly long[] PageCountBounds = [1, 25, 50, 100, 200, 500];

    /// <summary>How many books each list of standouts names</summary>
    public const int Standouts = 5;

    /// <summary>The count of <paramref name="values"/> in each range starting at <paramref name="bounds"/> (sorted values)</summary>
    public static IReadOnlyList<RangeCount> Ranges(IReadOnlyList<long> values, long[] bounds)
    {
        var counts = new long[bounds.Length];
        foreach (var value in values)
        {
            for (var i = bounds.Length - 1; i >= 0; i--)
            {
                if (value >= bounds[i])
                {
                    counts[i]++;
                    break;
                }
            }
        }
        return bounds.Select((from, i) => new RangeCount(from, i + 1 < bounds.Length ? bounds[i + 1] : null, counts[i])).ToList();
    }
}

/// <summary>
/// How the books of a library are identified (part of <see cref="LibraryDetailStats"/>, docs/stripwolf-api.md, "GET
/// admin/libraries/{id}/details"). A book is identified when it has a number that names exactly its album or issue: an ISBN, or for a
/// comic without one the UPC of a single issue (a North American barcode with its 5-digit add-on, docs/isbn-lookup.md "UPC lookup").
/// Counted are the books of the catalogue: not in the trash, not ignored, not hidden by a replacement (the books the library card
/// counts for an admin).
/// </summary>
/// <param name="Books">The books counted</param>
/// <param name="Identified">Of those, the books with an ISBN or an issue UPC</param>
/// <param name="Ways">How they were identified, every way in a fixed order (<see cref="IdentificationWays.All"/>), also with 0 books;
/// each book counts once: an ISBN wins over a UPC</param>
/// <param name="OtherCodes">Of the books not identified, those with another barcode number only (a European product code, a
/// periodical's ISSN, a UPC without its issue add-on): it finds duplicates, but no catalogue knows it</param>
/// <param name="Unidentified">The books not identified (<paramref name="OtherCodes"/> included)</param>
/// <param name="OtherIsbns">Books with more than one ISBN (print and digital edition, both printed on the imprint page)</param>
/// <param name="Lookups">Of the identified books, the state of their online catalogue lookup (<see cref="IdentificationLookups"/>), in
/// that order, also with 0 books</param>
/// <param name="LookupEnabled">The library looks books up in online catalogues (<c>lookupIsbnMetadata</c>)</param>
public sealed record LibraryIdentification(int Books, int Identified, IReadOnlyList<IdentificationWay> Ways, int OtherCodes, int Unidentified,
    int OtherIsbns, IReadOnlyList<NamedCount> Lookups, bool LookupEnabled)
{
    /// <summary>Of the books not identified, those whose back cover the barcode search has not read yet (0 when the library does not search barcodes)</summary>
    public int BarcodePending { get; init; }

    /// <summary>Of the books not identified, those whose imprint pages the OCR has not read yet (0 when the library does not use OCR or the server has none)</summary>
    public int OcrPending { get; init; }
}

/// <summary>The books identified one way</summary>
/// <param name="Kind"><c>ISBN</c> or <c>UPC</c></param>
/// <param name="Source">Where the number came from: <c>COMICINFO</c> (the file's ComicInfo.xml or EPUB metadata), <c>BARCODE</c> (the
/// barcode search), <c>OCR</c> (text recognition), <c>MATCHED</c> (picked from a catalogue search, ISBN only), <c>USER</c> (edited, ISBN only)</param>
/// <param name="Count">Books</param>
public sealed record IdentificationWay(string Kind, string Source, long Count);

/// <summary>The ways of <see cref="LibraryIdentification.Ways"/>, in their order</summary>
public static class IdentificationWays
{
    public const string Isbn = "ISBN";
    public const string Upc = "UPC";

    /// <summary>Every (kind, source), in the order they are listed</summary>
    public static IReadOnlyList<(string Kind, string Source)> All { get; } =
    [
        (Isbn, IsbnSources.ComicInfo), (Isbn, IsbnSources.Barcode), (Isbn, IsbnSources.Ocr), (Isbn, IsbnSources.Matched), (Isbn, IsbnSources.User),
        (Upc, IsbnSources.ComicInfo), (Upc, IsbnSources.Barcode), (Upc, IsbnSources.Ocr),
    ];
}

/// <summary>The lookup states of <see cref="LibraryIdentification.Lookups"/>, in their order</summary>
public static class IdentificationLookups
{
    /// <summary>A catalogue knew the number (its details were filled where empty)</summary>
    public const string Found = "FOUND";

    /// <summary>No catalogue knew it</summary>
    public const string NotFound = "NOT_FOUND";

    /// <summary>A catalogue could not be asked (tried again later)</summary>
    public const string Failed = "FAILED";

    /// <summary>Not looked up yet (or not since the number changed)</summary>
    public const string NotYet = "NOT_YET";

    public static IReadOnlyList<string> All { get; } = [Found, NotFound, Failed, NotYet];
}
