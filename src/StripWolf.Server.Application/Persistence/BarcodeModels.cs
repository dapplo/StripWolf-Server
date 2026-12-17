namespace StripWolf.Server.Application.Persistence;

/// <summary>Results of a barcode scan (<c>book_barcode.result</c>)</summary>
public static class BarcodeResults
{
    /// <summary>An EAN-13 was read (an ISBN or another GTIN)</summary>
    public const string Found = "FOUND";

    /// <summary>The last page has no barcode the reader could read</summary>
    public const string None = "NONE";

    /// <summary>The last page could not be read (not decodable, too large, the file is gone)</summary>
    public const string Failed = "FAILED";
}

/// <summary>
/// Where the ISBN search of one kind (barcodes or OCR) stands for a whole library, from what is stored, so a rescan or a moved file
/// does not start the count again: the books in the catalogue it searched already (by the current reader, at their current file
/// state), of those the books whose ISBN it found, and the books still to search
/// </summary>
/// <param name="Done">Books searched already</param>
/// <param name="Found">Of <paramref name="Done"/>, the books whose ISBN came from this search</param>
/// <param name="Pending">Books still to search</param>
/// <param name="Upcs">Of <paramref name="Done"/>, the books without an ISBN that got an issue UPC (with its add-on) from this search</param>
public sealed record IsbnSearchCounts(int Done, int Found, int Pending, int Upcs = 0)
{
    /// <summary><see cref="Done"/> plus <see cref="Pending"/></summary>
    public int Total => Done + Pending;
}
