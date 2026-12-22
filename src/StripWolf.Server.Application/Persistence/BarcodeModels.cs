namespace StripWolf.Server.Application.Persistence;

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
