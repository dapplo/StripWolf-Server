namespace StripWolf.Server.Application.Imaging;

/// <summary>An 8-bit greyscale image, row by row without padding (<see cref="Pixels"/> may be longer than Width × Height: a reused buffer)</summary>
public readonly record struct LuminanceImage(byte[] Pixels, int Width, int Height);


/// <summary>
/// An EAN-13 found on a page: <see cref="Code"/> its 13 digits, <see cref="Isbn"/> the same when it is an ISBN (978/979),
/// <see cref="AddOn"/> the 2- or 5-digit add-on printed right of it, when one was read (on a periodical the issue, on a book its price)
/// </summary>
public sealed record BarcodeResult(string Code, string? Isbn, string? AddOn = null)
{
    /// <summary>
    /// The code as stored (<c>book_barcode.code</c>): the 13 digits, followed by a space and the add-on when there is one, as
    /// <c>Gtin.DuplicateKey</c> reads it
    /// </summary>
    public string Stored => AddOn is null ? Code : Code + " " + AddOn;
}
