using System.Text.RegularExpressions;

namespace StripWolf.Server.Application.Identification;

/// <summary>
/// Checks the search results that come from outside as JSON (<see cref="BarcodeValue"/>, <see cref="OcrValue"/>): from a helper
/// (docs/helpers.md) and from an identification file (docs/identification-file.md)
/// </summary>
public static partial class IdentificationValues
{
    // the limits of the values: far above what a search stores, low enough that a made-up result cannot bloat the database
    internal const int MaxVersion = 1_000_000;
    internal const int MaxPage = 100_000;
    private const int MaxPages = 1_000;
    private const int MaxIsbns = 50;
    private const int MaxText = 2_000;
    private const int MaxLinesPerPage = 5_000;

    /// <summary>A barcode code as stored: the EAN-13, and a space and the 2- or 5-digit add-on when there is one</summary>
    [GeneratedRegex("^[0-9]{13}( [0-9]{2}| [0-9]{5})?$")]
    internal static partial Regex CodePattern();

    /// <summary>The checked result, null when a value is not valid</summary>
    public static KnownBarcode? ToKnown(this BarcodeValue value) =>
        value.Version is >= 0 and <= MaxVersion && value.Page is >= 1 and <= MaxPage
        && (value.Result == BarcodeResults.Found ? value.Code is not null && CodePattern().IsMatch(value.Code) : value.Result is BarcodeResults.None or BarcodeResults.Failed && value.Code is null)
            ? new KnownBarcode(value.Version, value.Result!, value.Code, value.Page)
            : null;

    /// <summary>The checked result, null when a value is not valid</summary>
    public static KnownOcr? ToKnown(this OcrValue value)
    {
        var (version, result, isbn, isbns, page, line, pages, seconds, code, codePage, readPages, failedPages, kept) = value;
        var valid = version is >= 0 and <= MaxVersion
            && result is OcrResults.Found or OcrResults.None or OcrResults.NoTextPage or OcrResults.Failed
            && (result == OcrResults.Found) == (isbn is not null)
            && (isbn is null || Isbn.IsIsbn13(isbn))
            && (isbns is null || (isbns.Length <= MaxIsbns && isbns.All(Isbn.IsIsbn13)))
            && page is null or (>= 1 and <= MaxPage) && codePage is null or (>= 1 and <= MaxPage)
            && (line is null || line.Length <= MaxText)
            && pages is >= 0 and <= MaxPages && double.IsFinite(seconds) && seconds is >= 0 and <= 1_000_000
            && (code is null || CodePattern().IsMatch(code))
            && ValidPages(readPages) && ValidPages(failedPages)
            && (kept is null || (kept.Length <= MaxPages && kept.All(ValidKept) && kept.Select(k => k.Page).Distinct().Count() == kept.Length));
        return !valid
            ? null
            : new KnownOcr(version, new OcrScan(result!, isbn, page, line, pages, seconds, code, codePage)
            {
                Isbns = isbns ?? [],
                ReadPages = readPages ?? [],
                FailedPages = failedPages ?? [],
                PageTexts = kept?.Select(k => new OcrPageText(k.Page, k.Version, k.Lines)).ToList() ?? [],
            });
    }

    private static bool ValidPages(int[]? pages) => pages is null || (pages.Length <= MaxPages && pages.All(page => page is >= 1 and <= MaxPage));

    internal static bool ValidKept(KeptPageValue? page) =>
        page is not null && page.Page is >= 1 and <= MaxPage && page.Version is >= 0 and <= MaxVersion
        && (page.Lines is null || (page.Lines.Length <= MaxLinesPerPage && page.Lines.All(text => text is not null && text.Length <= MaxText)));
}
