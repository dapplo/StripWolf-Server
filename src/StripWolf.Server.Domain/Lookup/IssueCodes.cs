namespace StripWolf.Server.Domain.Lookup;

/// <summary>
/// The code a book's metadata is looked up by (docs/isbn-lookup.md): its ISBN-13, or, for a book without an ISBN, the UPC of a single
/// issue as kept in <c>book_gtin</c> (<see cref="Metadata.Gtin.DuplicateKey"/>: the EAN-13 and the 5-digit add-on joined by <c>+</c>,
/// "0759606095582+00111"). The add-on names the issue (US comics: three digits for the issue number, one for the cover, one for the
/// printing), so the code with it names one comic, as an ISBN does.
/// </summary>
public static class IssueCodes
{
    /// <summary>
    /// Whether <paramref name="code"/> is an issue UPC key (13 digits, <c>+</c>, 5 digits) with a North American EAN-13 (0 or 1, as
    /// on US comics), not an ISBN. Other codes with an add-on (a periodical's ISSN 977, a European product code) are not looked up:
    /// no catalogue knows them.
    /// </summary>
    public static bool IsUpc(string? code) =>
        code is { Length: 19 } && code[0] is '0' or '1' && code[13] == '+' && !code.AsSpan(0, 13).ContainsAnyExceptInRange('0', '9')
        && !code.AsSpan(14).ContainsAnyExceptInRange('0', '9');

    /// <summary>
    /// The code as the comic databases write it: a UPC-A (an EAN-13 with a leading 0) as its 12 digits, then the add-on
    /// ("0759606095582+00111" → "75960609558200111"); another EAN-13 keeps all 13 digits. Null when it is not an issue UPC key.
    /// </summary>
    public static string? Upc(string? code)
    {
        if (!IsUpc(code))
        {
            return null;
        }
        var main = code![..13];
        return (main[0] == '0' ? main[1..] : main) + code[14..];
    }

    /// <summary>
    /// The UPC without the add-on's last two digits (the cover and the printing): the same issue in any cover or printing
    /// ("75960609558200111" → "759606095582001"). Null when it is not an issue UPC key.
    /// </summary>
    public static string? IssuePrefix(string? code) => Upc(code) is { } upc ? upc[..^2] : null;
}
