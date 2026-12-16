namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// <c>POST /api/stripwolf/v1/uploads/check</c>: turns what a client knows about a file into the keys the duplicates use (the file hash,
/// an ISBN-13, a <see cref="StripWolf.Formats.Identifiers.Gtin.DuplicateKey"/>) and orders the books found by them.
/// </summary>
public static class UploadDuplicateCheck
{
    /// <summary>Rows read at most (a book counts once per reason): a client shows a handful, never a whole collection</summary>
    public const int MaxMatches = 50;

    /// <summary>The XXH128 as the server stores it (32 lowercase hex characters), null when it is not one</summary>
    public static string? FileHash(string? xxh128)
    {
        var value = xxh128?.Trim();
        return value is { Length: 32 } && value.All(char.IsAsciiHexDigit) ? value.ToLowerInvariant() : null;
    }

    /// <summary>The ISBN-13 of <paramref name="isbn"/>, else of <paramref name="gtin"/> (a barcode number that is an ISBN)</summary>
    public static string? Isbn(string? isbn, string? gtin) => global::StripWolf.Formats.Identifiers.Isbn.Normalize(Limited(isbn)) ?? global::StripWolf.Formats.Identifiers.Isbn.Normalize(Limited(gtin));

    /// <summary>The duplicate key of the barcode number in <paramref name="gtin"/> (or <paramref name="isbn"/>) that is not an ISBN</summary>
    public static string? Gtin(string? isbn, string? gtin) => global::StripWolf.Formats.Identifiers.Gtin.DuplicateKey(Limited(gtin)) ?? global::StripWolf.Formats.Identifiers.Gtin.DuplicateKey(Limited(isbn));

    /// <summary>One entry per book with all its reasons; identical files first, then ISBN, then other barcode numbers</summary>
    public static IEnumerable<(string BookId, IReadOnlyList<string> Reasons)> Order(IEnumerable<DuplicateMatch> matches) =>
        matches
            .GroupBy(match => match.BookId, StringComparer.Ordinal)
            .Select(group => (BookId: group.Key, Reasons: (IReadOnlyList<string>)group.Select(match => match.Reason).Distinct().OrderBy(Rank).ToList()))
            .OrderBy(entry => Rank(entry.Reasons[0]));

    private static int Rank(string reason) => reason switch
    {
        DuplicateReasons.File => 0,
        DuplicateReasons.Isbn => 1,
        _ => 2,
    };

    private static string? Limited(string? value) => value is { Length: <= 40 } ? value : null;
}
