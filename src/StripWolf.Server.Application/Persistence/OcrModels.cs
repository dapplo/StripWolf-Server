using StripWolf.Server.Domain;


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


/// <summary>One OCR search to store: what it found and where</summary>
public sealed record OcrScan(string Result, string? Isbn, int? Page, string? Line, int Pages, double Seconds);


/// <summary>The stored OCR search of a book</summary>
public sealed record OcrScanState(string Result, string? Isbn, int? Page, string? Line, int Pages, double Seconds, DateTime ScannedDate);
