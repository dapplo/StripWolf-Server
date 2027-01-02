using System.Globalization;
using StripWolf.Server.Client.Services;
using static StripWolf.Server.Client.Services.Localized;

namespace StripWolf.Server.Client.Logic;

/// <summary>The wording of a library's "Statistics" page (<c>GET admin/libraries/{id}/details</c>)</summary>
public static class LibraryDetailsView
{
    private static string N(long n) => n.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>A count with decimals where it is an average ("48.5")</summary>
    public static string Decimal(double n) => n.ToString("#,0.#", CultureInfo.CurrentCulture);

    /// <summary>A file extension as a format name: <c>.cbz</c>, or "(no extension)"</summary>
    public static string Extension(string extension) => extension.Length == 0 ? L("DetailNoExtension") : "." + extension;

    /// <summary>
    /// What the files of an extension really are when the analysis found something else: "3 really CBZ, 1 really PDF"; null when all
    /// are what the extension says (or not analyzed yet)
    /// </summary>
    public static string? Really(FormatStatsDto format)
    {
        var name = format.Extension.ToUpperInvariant();
        // .zip and .rar files are comic archives like .cbz and .cbr
        var expected = name switch { "ZIP" => "CBZ", "RAR" => "CBR", "7Z" => "CB7", "TAR" => "CBT", _ => name };
        var others = format.Contents.Where(content => content.Name != expected && content.Name != name).ToList();
        return others.Count == 0 ? null : string.Join(", ", others.Select(content => F("DetailReallyIs_2", N(content.Count), content.Name)));
    }

    /// <summary>The share of a part in a whole as a percentage ("42 %", "&lt; 1 %")</summary>
    public static string Share(long part, long whole) => whole <= 0 || part <= 0
        ? "0 %"
        : part * 100.0 / whole is var share && share < 1 ? "< 1 %"
        // 99.6 % is not all of them
        : share > 99 && part < whole ? "> 99 %"
        : share.ToString("0", CultureInfo.CurrentCulture) + " %";

    /// <summary>"Smallest 1.2 MB · median 30 MB · average 32.1 MB · largest 410 MB" of byte sizes</summary>
    public static string SizeSummary(NumberSummaryDto sizes) => F("DetailSummary_4", Text.Bytes(sizes.Min), Text.Bytes((long)Math.Round(sizes.Median ?? 0)),
        Text.Bytes((long)Math.Round(sizes.Average)), Text.Bytes(sizes.Max));

    /// <summary>"Smallest 1 · median 48 · average 52.3 · largest 600" of counts</summary>
    public static string CountSummary(NumberSummaryDto counts) => F("DetailSummary_4", N(counts.Min), Decimal(counts.Median ?? 0), Decimal(counts.Average), N(counts.Max));

    /// <summary>The label of a file size range: "under 10 MB", "10 MB to 25 MB", "500 MB and more"</summary>
    public static string SizeRange(RangeCountDto range) => range switch
    {
        { From: 0, To: { } to } => F("DetailRangeUnder_1", Text.Bytes(to)),
        { To: { } to } => F("DetailRangeBetween_2", Text.Bytes(range.From), Text.Bytes(to)),
        _ => F("DetailRangeFrom_1", Text.Bytes(range.From)),
    };

    /// <summary>The label of a page count range: "1 to 24", "500 and more" (the end is shown included)</summary>
    public static string CountRange(RangeCountDto range) => range.To is { } to
        ? F("DetailRangeBetween_2", N(range.From), N(to - 1))
        : F("DetailRangeFrom_1", N(range.From));

    /// <summary>The value a bar shows for <paramref name="count"/> against the largest count: at least a visible sliver for any count</summary>
    public static double BarValue(long count, long max) => count <= 0 || max <= 0 ? 0 : Math.Max(count, max * 0.015);

    /// <summary>An image media type as a short name: <c>image/jpeg</c> is "JPEG"</summary>
    public static string ImageType(string mediaType) => mediaType.Length == 0
        ? L("DetailUnknownType")
        : (mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ? mediaType[6..] : mediaType).ToUpperInvariant();

    /// <summary>Pixels as "1,988 × 3,056"</summary>
    public static string Dimensions(double width, double height) => F("DetailDimensions_2", N((long)Math.Round(width)), N((long)Math.Round(height)));

    /// <summary>How long counting took: "Counted in 0.4 s"</summary>
    public static string CountedIn(double seconds) => F("DetailCountedIn_1", seconds.ToString(seconds < 10 ? "0.0#" : "0", CultureInfo.CurrentCulture));

    /// <summary>The value a standout book is listed with: its size or its pages</summary>
    public static string Pages(long pages) => pages == 1 ? L("DetailPagesValue_1") : F("DetailPagesValue_2", N(pages));

    /// <summary>The other facts of the files, as short lines; only the ones that are not zero</summary>
    public static IReadOnlyList<string> Facts(LibraryDetailStatsDto stats)
    {
        var facts = new List<string> { F("DetailComicInfo_2", N(stats.ComicInfoCount), Share(stats.ComicInfoCount, stats.FileSizes.Count)) };
        if (stats.SolidCount > 0)
        {
            facts.Add(F("DetailSolid_1", N(stats.SolidCount)));
        }
        if (stats.ConvertedCount > 0)
        {
            facts.Add(F("DetailConverted_2", N(stats.ConvertedCount), Text.Bytes(stats.ConvertedSize)));
        }
        if (stats.IgnoredCount > 0)
        {
            facts.Add(F("DetailIgnored_1", N(stats.IgnoredCount)));
        }
        if (stats.TrashCount > 0)
        {
            facts.Add(F("DetailTrash_1", N(stats.TrashCount)));
        }
        return facts;
    }
    /// <summary>"1,234 of 2,000 books identified": the headline of the identified books</summary>
    public static string Identified(LibraryIdentificationDto identification) =>
        F("DetailIdentified_2", N(identification.Identified), N(identification.Books));

    /// <summary>The library's books that are not identified, in "Find books": the same books the statistics count</summary>
    public static string NotIdentifiedLink(string libraryId) =>
        "books/search?" + BookSearchQuery.Empty.With(("library", libraryId), ("identified", "no")).ToQueryString();

    /// <summary>The books identified by one kind of number (<c>ISBN</c>, <c>UPC</c>)</summary>
    public static long IdentifiedBy(LibraryIdentificationDto identification, string kind) =>
        identification.Ways.Where(way => way.Kind == kind).Sum(way => way.Count);

    /// <summary>A way of identifying a book: where its ISBN or UPC came from</summary>
    public static string Way(IdentificationWayDto way) => (way.Kind, way.Source) switch
    {
        ("ISBN", "COMICINFO") => L("DetailWayIsbnComicInfo"),
        ("ISBN", "BARCODE") => L("DetailWayIsbnBarcode"),
        ("ISBN", "OCR") => L("DetailWayIsbnOcr"),
        ("ISBN", "MATCHED") => L("DetailWayIsbnMatched"),
        ("ISBN", "USER") => L("DetailWayIsbnUser"),
        ("UPC", "COMICINFO") => L("DetailWayUpcComicInfo"),
        ("UPC", "BARCODE") => L("DetailWayUpcBarcode"),
        ("UPC", "OCR") => L("DetailWayUpcOcr"),
        _ => way.Kind + " " + way.Source,
    };

    /// <summary>"12 books have more than one ISBN ..."</summary>
    public static string OtherIsbns(long books) => books == 1 ? L("DetailOtherIsbns_0") : F("DetailOtherIsbns_1", N(books));

    /// <summary>The state of the online lookup of identified books</summary>
    public static string Lookup(string state) => state switch
    {
        "FOUND" => L("DetailLookupFound"),
        "NOT_FOUND" => L("DetailLookupNotFound"),
        "FAILED" => L("DetailLookupFailed"),
        "NOT_YET" => L("DetailLookupNotYet"),
        _ => state,
    };

    /// <summary>
    /// What is still to be searched for a number: "Still to search: 40 back covers, 12 imprints"; null when nothing is
    /// </summary>
    public static string? StillToSearch(LibraryIdentificationDto identification)
    {
        var parts = new List<string>();
        if (identification.BarcodePending > 0)
        {
            parts.Add(identification.BarcodePending == 1 ? L("DetailPendingBarcode_0") : F("DetailPendingBarcode_1", N(identification.BarcodePending)));
        }
        if (identification.OcrPending > 0)
        {
            parts.Add(identification.OcrPending == 1 ? L("DetailPendingOcr_0") : F("DetailPendingOcr_1", N(identification.OcrPending)));
        }
        return parts.Count == 0 ? null : F("DetailPending_1", string.Join(", ", parts));
    }
}
