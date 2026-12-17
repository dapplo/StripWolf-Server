using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Contracts.StripWolf;

/// <summary>The values of the StripWolf book conditions <c>fileFormat</c>, <c>isbnSource</c> and <c>barcode</c></summary>
/// <remarks>The same values as the server's domain (<c>Domain.Search.BookSearchValues</c>), checked by a test.</remarks>
public static class BookSearchValues
{
    /// <summary><c>fileFormat</c>: the format of the book file, by its detected media type</summary>
    public static IReadOnlyList<string> FileFormats { get; } = ["CBZ", "CBR", "CB7", "CBT", "PDF", "EPUB", "ACBF"];

    /// <summary><c>isbnSource</c>: where the ISBN came from (<c>BookMetadata.isbnSource</c>)</summary>
    public static IReadOnlyList<string> IsbnSources { get; } = ["COMICINFO", "BARCODE", "OCR", "USER", "MATCHED"];

    /// <summary><c>barcode</c>: the result of the barcode search on the last page; NOT_SCANNED when it has not run</summary>
    public static IReadOnlyList<string> BarcodeResults { get; } = ["FOUND", "NONE", "FAILED", "NOT_SCANNED"];

    /// <summary>
    /// <c>panels</c>: <c>ACBF</c>: pages with panels from the comic's ACBF document; <c>REVIEWED</c>: at least one page with reviewed
    /// panels; <c>COMPLETE</c>: every page has reviewed panels; <c>DETECTED</c>: panels, none of them reviewed; <c>NONE</c>: no panels
    /// </summary>
    public static IReadOnlyList<string> PanelStates { get; } = ["ACBF", "REVIEWED", "COMPLETE", "DETECTED", "NONE"];

    /// <summary>The media types of a <c>fileFormat</c> value</summary>
    public static IReadOnlyList<string> MediaTypesOf(string fileFormat) => fileFormat switch
    {
        "CBZ" => ["application/zip", "application/vnd.comicbook+zip", "application/x-cbz"],
        "CBR" => ["application/x-rar-compressed", "application/x-rar-compressed; version=4", "application/x-rar-compressed; version=5",
            "application/vnd.comicbook-rar", "application/x-cbr"],
        "CB7" => ["application/x-7z-compressed", "application/x-cb7"],
        "CBT" => ["application/x-tar", "application/x-cbt"],
        "PDF" => MediaProfiles.PdfMediaTypes,
        "EPUB" => MediaProfiles.EpubMediaTypes,
        "ACBF" => ["application/x-acbf+xml"],
        _ => [],
    };
}
