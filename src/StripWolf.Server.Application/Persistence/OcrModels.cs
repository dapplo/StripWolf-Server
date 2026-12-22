namespace StripWolf.Server.Application.Persistence;

/// <summary>Results of an OCR search of a book's imprint page (<c>book_ocr.result</c>)</summary>
public static class OcrResults
{
    /// <summary>A valid ISBN was read on a text page</summary>
    public const string Found = "FOUND";

    /// <summary>Text pages were read, none had an ISBN</summary>
    public const string None = "NONE";

    /// <summary>None of the pages looked at holds only text</summary>
    public const string NoTextPage = "NO_TEXT_PAGE";

    /// <summary>A page could not be read (not decodable, too large, the file is gone)</summary>
    public const string Failed = "FAILED";
}


/// <summary>
/// One OCR search to store: what it found and where; <paramref name="Code"/> the barcode number read as text on a cover or indicia
/// page (<c>IssueCodeInText.Stored</c>: a UPC with its add-on), on page <paramref name="CodePage"/>
/// </summary>
public sealed record OcrScan(string Result, string? Isbn, int? Page, string? Line, int Pages, double Seconds, string? Code = null, int? CodePage = null)
{
    /// <summary><see cref="Code"/> is an issue UPC with its add-on, which the lookup can ask Metron about</summary>
    public bool IsIssueUpc => Code is not null && IssueCodes.IsUpc(Gtin.DuplicateKey(Code));

    /// <summary>
    /// Every different ISBN on the page <see cref="Isbn"/> was read from, <see cref="Isbn"/> first, the others in the order of
    /// <c>IsbnText.Ranked</c> (docs/isbn-lookup.md, "Several ISBNs"); empty without an ISBN
    /// </summary>
    public IReadOnlyList<string> Isbns { get; init; } = [];

    /// <summary>The pages the OCR read, in the order read: the text pages and the covers read as a whole</summary>
    public IReadOnlyList<int> ReadPages { get; init; } = [];

    /// <summary>The pages that could not be read (not decodable, too large)</summary>
    public IReadOnlyList<int> FailedPages { get; init; } = [];

    /// <summary>
    /// What this search read or tested in the file itself, to keep for the next search of the book (pages taken from what was kept
    /// before are not listed again)
    /// </summary>
    public IReadOnlyList<OcrPageText> PageTexts { get; init; } = [];
}

/// <summary>
/// What an OCR search learned about one page, kept for later searches of the same file (<c>book_ocr_page</c>): the lines the OCR
/// read on it, or that the text page test turned it down
/// </summary>
/// <param name="Page">The 1-based page</param>
/// <param name="Version"><c>ImprintPages.ReadVersion</c> for a page read, <c>TextPage.Version</c> for a page turned down</param>
/// <param name="Lines">The lines read, top to bottom (empty: a page without text); null for a page the text page test turned down</param>
public sealed record OcrPageText(int Page, int Version, IReadOnlyList<string>? Lines);

/// <summary>What a library's stored OCR searches with one result cost (<see cref="IOcrRepository.TimesAsync"/>)</summary>
/// <param name="Result">One of <see cref="OcrResults"/></param>
/// <param name="Books">Books searched with this result</param>
/// <param name="TextPages">Text pages of those books read by OCR (the back cover, read as a whole, is not counted)</param>
/// <param name="Seconds">How long those searches took in all: reading the pages, the text page tests and the OCR</param>
/// <param name="Upcs">Of those books, how many got a barcode number from the OCR (<c>book_ocr.code</c>)</param>
public sealed record OcrTimes(string Result, int Books, int TextPages, double Seconds, int Upcs = 0);

/// <summary>The stored OCR search of a book (<paramref name="ReaderVersion"/>: the <c>ImprintPages.Version</c> it was made with)</summary>
public sealed record OcrScanState(string Result, string? Isbn, int? Page, string? Line, int Pages, double Seconds, DateTime ScannedDate, int ReaderVersion = 0,
    string? Code = null, int? CodePage = null)
{
    /// <summary>The pages the OCR read, in the order read (<see cref="OcrScan.ReadPages"/>); empty for searches stored before it was kept</summary>
    public IReadOnlyList<int> ReadPages { get; init; } = [];

    /// <summary>The pages that could not be read (<see cref="OcrScan.FailedPages"/>)</summary>
    public IReadOnlyList<int> FailedPages { get; init; } = [];
}

/// <summary>The ISBNs a book's lookup may choose from, the primary one first (<see cref="IIsbnLookupRepository.GetIsbnChoiceAsync"/>)</summary>
/// <param name="Isbns">the primary ISBN, then the others in order of preference</param>
/// <param name="Number">the book's number, empty when it has none</param>
public sealed record IsbnChoice(IReadOnlyList<string> Isbns, string Number);
