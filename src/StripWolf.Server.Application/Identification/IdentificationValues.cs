using System.Text.RegularExpressions;

namespace StripWolf.Server.Application.Identification;

/// <summary>
/// The result of a book's barcode search as JSON, in an identification file (docs/identification-file.md) and from a helper
/// (docs/helpers.md)
/// </summary>
/// <param name="Version">The version of the barcode reader</param>
/// <param name="Result">One of <see cref="BarcodeResults"/></param>
/// <param name="Code">The code as stored, null when none was read</param>
/// <param name="Page">The 1-based page</param>
public sealed partial record BarcodeValue(int Version, string? Result, string? Code, int Page)
{
    /// <summary>A barcode code as stored: the EAN-13, and a space and the 2- or 5-digit add-on when there is one</summary>
    [GeneratedRegex("^[0-9]{13}( [0-9]{2}| [0-9]{5})?$")]
    internal static partial Regex CodePattern();

    /// <summary>The checked result, null when a value is not valid</summary>
    public KnownBarcode? ToKnown() =>
        Version is >= 0 and <= OcrValue.MaxVersion && Page is >= 1 and <= OcrValue.MaxPage
        && (Result == BarcodeResults.Found ? Code is not null && CodePattern().IsMatch(Code) : Result is BarcodeResults.None or BarcodeResults.Failed && Code is null)
            ? new KnownBarcode(Version, Result!, Code, Page)
            : null;
}

/// <summary>The result of a book's text search as JSON (see <see cref="BarcodeValue"/>); the values are those of <see cref="OcrScan"/></summary>
public sealed record OcrValue(int Version, string? Result, string? Isbn, string[]? Isbns, int? Page, string? Line, int Pages, double Seconds, string? Code,
    int? CodePage, int[]? ReadPages, int[]? FailedPages, KeptPageValue[]? Kept)
{
    // the limits of the values: far above what a search stores, low enough that a made-up result cannot bloat the database
    internal const int MaxVersion = 1_000_000;
    internal const int MaxPage = 100_000;
    private const int MaxPages = 1_000;
    private const int MaxIsbns = 50;
    private const int MaxText = 2_000;
    private const int MaxLinesPerPage = 5_000;

    public static OcrValue Of(int version, OcrScan scan) => new(version, scan.Result, scan.Isbn, scan.Isbns.Count == 0 ? null : [.. scan.Isbns], scan.Page,
        scan.Line, scan.Pages, Math.Round(scan.Seconds, 2), scan.Code, scan.CodePage,
        scan.ReadPages.Count == 0 ? null : [.. scan.ReadPages], scan.FailedPages.Count == 0 ? null : [.. scan.FailedPages],
        scan.PageTexts.Count == 0 ? null : [.. scan.PageTexts.Select(page => new KeptPageValue(page.Page, page.Version, page.Lines is null ? null : [.. page.Lines]))]);

    /// <summary>The checked result, null when a value is not valid</summary>
    public KnownOcr? ToKnown()
    {
        var valid = Version is >= 0 and <= MaxVersion
            && Result is OcrResults.Found or OcrResults.None or OcrResults.NoTextPage or OcrResults.Failed
            && (Result == OcrResults.Found) == (Isbn is not null)
            && (Isbn is null || StripWolf.Formats.Identifiers.Isbn.IsIsbn13(Isbn))
            && (Isbns is null || (Isbns.Length <= MaxIsbns && Isbns.All(StripWolf.Formats.Identifiers.Isbn.IsIsbn13)))
            && Page is null or (>= 1 and <= MaxPage) && CodePage is null or (>= 1 and <= MaxPage)
            && (Line is null || Line.Length <= MaxText)
            && Pages is >= 0 and <= MaxPages && double.IsFinite(Seconds) && Seconds is >= 0 and <= 1_000_000
            && (Code is null || BarcodeValue.CodePattern().IsMatch(Code))
            && ValidPages(ReadPages) && ValidPages(FailedPages)
            && (Kept is null || (Kept.Length <= MaxPages && Kept.All(ValidKept) && Kept.Select(k => k.Page).Distinct().Count() == Kept.Length));
        return !valid
            ? null
            : new KnownOcr(Version, new OcrScan(Result!, Isbn, Page, Line, Pages, Seconds, Code, CodePage)
            {
                Isbns = Isbns ?? [],
                ReadPages = ReadPages ?? [],
                FailedPages = FailedPages ?? [],
                PageTexts = Kept?.Select(k => new OcrPageText(k.Page, k.Version, k.Lines)).ToList() ?? [],
            });
    }

    private static bool ValidPages(int[]? pages) => pages is null || (pages.Length <= MaxPages && pages.All(page => page is >= 1 and <= MaxPage));

    internal static bool ValidKept(KeptPageValue? page) =>
        page is not null && page.Page is >= 1 and <= MaxPage && page.Version is >= 0 and <= MaxVersion
        && (page.Lines is null || (page.Lines.Length <= MaxLinesPerPage && page.Lines.All(text => text is not null && text.Length <= MaxText)));
}

/// <summary>A page kept by the text search: <see cref="Lines"/> the lines read, null for a page the text page test turned down</summary>
public sealed record KeptPageValue(int Page, int Version, string[]? Lines);
