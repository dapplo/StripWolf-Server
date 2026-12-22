namespace StripWolf.Helpers;

/// <summary>
/// The result of a book's barcode search as JSON: from a helper (docs/helpers.md) and in the server's identification files
/// (docs/identification-file.md)
/// </summary>
/// <param name="Version">The version of the barcode reader</param>
/// <param name="Result">One of <see cref="BarcodeResults"/></param>
/// <param name="Code">The code as stored, null when none was read</param>
/// <param name="Page">The 1-based page</param>
public sealed record BarcodeValue(int Version, string? Result, string? Code, int Page);

/// <summary>The result of a book's text search as JSON (see <see cref="BarcodeValue"/>); the values are those of <see cref="OcrScan"/></summary>
public sealed record OcrValue(int Version, string? Result, string? Isbn, string[]? Isbns, int? Page, string? Line, int Pages, double Seconds, string? Code,
    int? CodePage, int[]? ReadPages, int[]? FailedPages, KeptPageValue[]? Kept)
{
    public static OcrValue Of(int version, OcrScan scan) => new(version, scan.Result, scan.Isbn, scan.Isbns.Count == 0 ? null : [.. scan.Isbns], scan.Page,
        scan.Line, scan.Pages, Math.Round(scan.Seconds, 2), scan.Code, scan.CodePage,
        scan.ReadPages.Count == 0 ? null : [.. scan.ReadPages], scan.FailedPages.Count == 0 ? null : [.. scan.FailedPages],
        scan.PageTexts.Count == 0 ? null : [.. scan.PageTexts.Select(page => new KeptPageValue(page.Page, page.Version, page.Lines is null ? null : [.. page.Lines]))]);
}

/// <summary>A page kept by the text search: <see cref="Lines"/> the lines read, null for a page the text page test turned down</summary>
public sealed record KeptPageValue(int Page, int Version, string[]? Lines);
