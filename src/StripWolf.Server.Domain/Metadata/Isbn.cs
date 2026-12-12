namespace StripWolf.Server.Domain.Metadata;

/// <summary>ISBN and EAN-13 checks (no allocation beyond the result)</summary>
public static class Isbn
{
    /// <summary>
    /// Validates an ISBN-10 or ISBN-13 (hyphens and spaces allowed) and returns it as ISBN-13 digits, like Apache's ISBNValidator
    /// (Komga's rule): an ISBN-13 must start with 978 or 979 and carry the right check digit; an ISBN-10 is converted
    /// </summary>
    public static string? Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }
        var clean = code.Replace("-", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();
        if (clean.Length == 10 && clean[..9].All(char.IsAsciiDigit) && (char.IsAsciiDigit(clean[9]) || clean[9] == 'X'))
        {
            var sum = 0;
            for (var i = 0; i < 10; i++)
            {
                var digit = clean[i] == 'X' ? 10 : clean[i] - '0';
                sum += digit * (10 - i);
            }
            if (sum % 11 != 0)
            {
                return null;
            }
            var body = "978" + clean[..9];
            return body + Ean13CheckDigit(body);
        }
        return IsIsbn13(clean) ? clean : null;
    }

    /// <summary>An EAN-13 that is an ISBN: Bookland prefix 978 or 979 and a valid check digit</summary>
    public static bool IsIsbn13(string code) =>
        IsValidEan13(code) && (code.StartsWith("978", StringComparison.Ordinal) || code.StartsWith("979", StringComparison.Ordinal));

    /// <summary>13 digits with a valid EAN-13 check digit</summary>
    public static bool IsValidEan13(string code) =>
        code.Length == 13 && code.All(char.IsAsciiDigit) && Ean13CheckDigit(code.AsSpan(0, 12)) == code[12];

    /// <summary>The EAN-13 check digit of the first twelve digits</summary>
    public static char Ean13CheckDigit(ReadOnlySpan<char> twelve)
    {
        var sum = 0;
        for (var i = 0; i < 12; i++)
        {
            sum += (twelve[i] - '0') * (i % 2 == 0 ? 1 : 3);
        }
        return (char)('0' + (10 - sum % 10) % 10);
    }
}
