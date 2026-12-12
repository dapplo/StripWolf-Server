using StripWolf.Server.Domain;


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
