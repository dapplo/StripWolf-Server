namespace StripWolf.Server.Domain.Metadata;

/// <summary>
/// Barcode numbers other than ISBNs (EAN-13, EAN-8, UPC-A, GTIN-14), as used to group duplicates (<see cref="DuplicateReasons.Gtin"/>)
/// </summary>
public static class Gtin
{
    /// <summary>
    /// The duplicate key of a GTIN from a ComicInfo.xml or a back-cover barcode, or null when it does not identify one comic:
    /// <list type="bullet">
    /// <item>hyphens and spaces are dropped; the rest must be digits with a valid check digit. UPC-A (12 digits) and GTIN-14 with a
    /// leading 0 become the EAN-13 they stand for, EAN-8 stays as it is; a GTIN-14 of a trade unit (not a leading 0) is ignored.</item>
    /// <item>ISBNs (978, 979) are left out: the ISBN groups cover them.</item>
    /// <item>Codes that name a periodical rather than one issue are left out: ISSN (977), German press codes (414, 419, 434, 439) and
    /// North American UPCs (prefixes 0 and 1, the series of a US comic), because every issue carries the same code; the issue is in a
    /// 2- or 5-digit add-on.</item>
    /// <item>Codes for internal use only (EAN-13 prefix 2, refunds and coupons 98 and 99, EAN-8 prefixes 0 and 2) are left out.</item>
    /// <item>A code written with its add-on (EAN-13 or UPC-A followed by 2 or 5 digits, 15, 17 or 18 digits) is kept with the add-on as
    /// <c>main+addon</c>, and then periodical codes count too (the add-on is the issue); with an ISBN the add-on is a price, so it is
    /// still left out.</item>
    /// </list>
    /// </summary>
    public static string? DuplicateKey(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 40)
        {
            return null;
        }
        var clean = code.Replace("-", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal);
        if (clean.Length == 0 || !clean.All(char.IsAsciiDigit))
        {
            return null;
        }
        switch (clean.Length)
        {
            case 8:
                return ValidCheckDigit(clean) && clean[0] is not ('0' or '2') ? clean : null;
            case 12:
                return Main("0" + clean);
            case 13:
                return Main(clean);
            case 14:
                return clean[0] == '0' ? Main(clean[1..]) : null;
            case 15: // EAN-13 + 2
                return WithAddOn(clean[..13], clean[13..]);
            case 17: // UPC-A + 5
                return WithAddOn("0" + clean[..12], clean[12..]);
            case 18: // EAN-13 + 5
                return WithAddOn(clean[..13], clean[13..]);
            default:
                return null;
        }
    }

    /// <summary>An EAN-13 without add-on: valid, and neither an ISBN nor a periodical's or internal code</summary>
    private static string? Main(string ean13) => Isbn.IsValidEan13(ean13) && !IsBook(ean13) && !IsInternal(ean13) && !IsPeriodical(ean13) ? ean13 : null;

    /// <summary>An EAN-13 with its add-on: the add-on names the issue, so periodical codes count; books and internal codes do not</summary>
    private static string? WithAddOn(string ean13, string addOn) =>
        Isbn.IsValidEan13(ean13) && !IsBook(ean13) && !IsInternal(ean13) ? ean13 + "+" + addOn : null;

    private static bool IsBook(string ean13) => ean13.StartsWith("978", StringComparison.Ordinal) || ean13.StartsWith("979", StringComparison.Ordinal);

    private static bool IsInternal(string ean13) =>
        ean13[0] == '2' || ean13.StartsWith("98", StringComparison.Ordinal) || ean13.StartsWith("99", StringComparison.Ordinal);

    private static bool IsPeriodical(string ean13) =>
        ean13[0] is '0' or '1' || ean13.StartsWith("977", StringComparison.Ordinal)
        || ean13.StartsWith("414", StringComparison.Ordinal) || ean13.StartsWith("419", StringComparison.Ordinal)
        || ean13.StartsWith("434", StringComparison.Ordinal) || ean13.StartsWith("439", StringComparison.Ordinal);

    /// <summary>
    /// What the first digits of an EAN-13 say about it: <c>ISBN</c> (978, 979), <c>ISSN</c> (977, a periodical), <c>UPC</c> (a North
    /// American code: 0 or 1, as on US comics), <c>IN_STORE</c> (2), <c>COUPON</c> (98, 99), else <c>EAN</c> (a product code registered in
    /// the country of <see cref="Country"/>)
    /// </summary>
    public static string Kind(string ean13) =>
        IsBook(ean13) ? "ISBN"
        : ean13.StartsWith("977", StringComparison.Ordinal) ? "ISSN"
        : ean13.Length > 0 && ean13[0] is '0' or '1' ? "UPC"
        : ean13.Length > 0 && ean13[0] == '2' ? "IN_STORE"
        : ean13.StartsWith("98", StringComparison.Ordinal) || ean13.StartsWith("99", StringComparison.Ordinal) ? "COUPON"
        : "EAN";

    /// <summary>
    /// The country of the GS1 member organisation that hands out an EAN-13's prefix (two-letter code), for the prefixes of the countries
    /// whose comics are common in European collections; null for any other prefix. The prefix says where the code was registered, not
    /// where the product was made.
    /// </summary>
    public static string? Country(string ean13)
    {
        if (ean13.Length < 3 || ean13.AsSpan(0, 3).ContainsAnyExceptInRange('0', '9'))
        {
            return null;
        }
        var prefix = int.Parse(ean13.AsSpan(0, 3), System.Globalization.CultureInfo.InvariantCulture);
        return prefix switch
        {
            >= 300 and <= 379 => "FR",
            >= 400 and <= 440 => "DE",
            >= 450 and <= 459 or >= 490 and <= 499 => "JP",
            >= 500 and <= 509 => "GB",
            >= 540 and <= 549 => "BE",
            >= 570 and <= 579 => "DK",
            >= 640 and <= 649 => "FI",
            >= 700 and <= 709 => "NO",
            >= 730 and <= 739 => "SE",
            >= 760 and <= 769 => "CH",
            >= 800 and <= 839 => "IT",
            >= 840 and <= 849 => "ES",
            >= 870 and <= 879 => "NL",
            >= 900 and <= 919 => "AT",
            >= 930 and <= 939 => "AU",
            _ => null,
        };
    }

    /// <summary>The GS1 check digit (the last digit) of any GTIN length</summary>
    private static bool ValidCheckDigit(string digits)
    {
        var sum = 0;
        for (var i = digits.Length - 2; i >= 0; i--)
        {
            sum += (digits[i] - '0') * ((digits.Length - 2 - i) % 2 == 0 ? 3 : 1);
        }
        return (10 - sum % 10) % 10 == digits[^1] - '0';
    }
}
