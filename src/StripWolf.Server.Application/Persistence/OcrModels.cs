namespace StripWolf.Server.Application.Persistence;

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
