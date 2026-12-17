using System.Text;
using System.Text.RegularExpressions;

namespace StripWolf.Formats.Identifiers;

/// <summary>
/// A barcode number found in the text of a page: <see cref="Code"/> its 13 digits (a UPC-A with a leading 0), <see cref="AddOn"/> the
/// 5-digit add-on read near it (on a comic the issue, the cover and the printing), <see cref="Line"/> the line it was read from
/// </summary>
public sealed record IssueCodeInText(string Code, string? AddOn, string Line)
{
    /// <summary>The code as the barcode search stores it (<see cref="BarcodeResult.Stored"/>): the 13 digits, a space and the add-on</summary>
    public string Stored => AddOn is null ? Code : Code + " " + AddOn;
}

/// <summary>
/// Finds the numbers printed under a barcode that is not an ISBN (docs/ocr.md, "Finding UPCs"): a UPC-A (12 digits, as US comics
/// print it in groups, "0 75960 60955 8 2") or an EAN-13 that is no ISBN, with a valid check digit, read with the same OCR confusions
/// as <see cref="IsbnText"/>. The 5-digit add-on that names the issue is printed above the small bars right of the code and comes as
/// a line of its own (or on the same line after the code): a line of exactly five digits at most <see cref="AddOnDistance"/> lines
/// away is taken as it, the nearest first. Only meant for the pages a barcode is printed on (the covers, the indicia pages,
/// <see cref="BarcodePages"/>): one in ten of all 12-digit numbers has a fitting check digit. A code with an add-on wins; of several
/// different ones the first is taken, of several different codes without one none. Thread-safe.
/// </summary>
public static partial class IssueCodeText
{
    /// <summary>How many lines before or after the code its add-on may be (the add-on is printed higher, right of the code)</summary>
    public const int AddOnDistance = 3;

    /// <summary>Candidates: 10 to 30 characters of digits, the confusable letters and separators, starting and ending with a digit-like character</summary>
    [GeneratedRegex(@"(?<![0-9A-Za-z])[0-9OoIlSBZ|][0-9OoIlSBZ|\-‐‑–—. ""'’,]{8,28}[0-9OoIlSBZ|](?![0-9A-Za-z])", RegexOptions.CultureInvariant)]
    private static partial Regex CandidatePattern();

    /// <summary>A line that is an add-on: five digit-like characters, nothing else but the quiet zone mark (">") right of it</summary>
    [GeneratedRegex(@"^\s*[0-9OoIlSBZ|]{5}\s*>?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex AddOnPattern();

    /// <summary>The barcode number of the lines, or null when there is none (or only different ones without an add-on)</summary>
    /// <param name="lines">the recognized lines, in reading order</param>
    /// <param name="series">
    /// the full code (13 digits) of a UPC known in the library by its ten middle digits (the digits 3 to 12 of the 13), or null when
    /// none or several are known; null: no completion
    /// </param>
    public static IssueCodeInText? Find(IReadOnlyList<string> lines, Func<string, string?>? series = null)
    {
        var all = FindAll(lines, series);
        var withAddOn = all.FirstOrDefault(found => found.AddOn is not null);
        if (withAddOn is not null)
        {
            return withAddOn;
        }
        return all.Select(found => found.Code).Distinct(StringComparer.Ordinal).Count() == 1 ? all[0] : null;
    }

    /// <summary>Every barcode number in the lines, in reading order, each with its add-on when one was found (<paramref name="series"/>: as in <see cref="Find"/>)</summary>
    public static List<IssueCodeInText> FindAll(IReadOnlyList<string> lines, Func<string, string?>? series = null)
    {
        var found = new List<IssueCodeInText>();
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }
            foreach (Match match in CandidatePattern().Matches(line))
            {
                // the run may start with a number of its own ("No. 12 0 75960 ..."): then from a later group on
                var taken = false;
                for (var offset = 0; offset < match.Length - 11; offset++)
                {
                    if ((offset == 0 || IsSeparator(match.Value[offset - 1])) && !IsSeparator(match.Value[offset])
                        && ToCode(Digits(match.Value[offset..])) is { } code)
                    {
                        var addOn = code.AddOn ?? NearbyAddOn(lines, index);
                        found.Add(new IssueCodeInText(code.Code, addOn, line.Trim()));
                        taken = true;
                        break;
                    }
                }
                // the ten digits under the bars of a series known in the library, with an add-on near them
                if (!taken && series is not null && Digits(match.Value) is { Length: >= 10 and <= 14 } digits && NearbyAddOn(lines, index) is { } nearby)
                {
                    for (var start = 0; start + 10 <= digits.Length; start++)
                    {
                        if (series(digits.Substring(start, 10)) is { } known)
                        {
                            found.Add(new IssueCodeInText(known, nearby, line.Trim()));
                            break;
                        }
                    }
                }
            }
        }
        return found;
    }

    /// <summary>The ten digits under the bars of a UPC (13 digits with the leading 0: the digits 3 to 12), as <c>series</c> of <see cref="Find"/> takes them; null when it is not one</summary>
    public static string? MiddleDigits(string code) =>
        code is { Length: 13 } && code[0] == '0' && Isbn.IsValidEan13(code) ? code.Substring(2, 10) : null;

    /// <summary>The add-on a line holds by itself (five digits, the quiet zone mark allowed), or null</summary>
    public static string? AddOnOf(string line) => AddOnPattern().IsMatch(line) ? Digits(line) : null;

    /// <summary>The add-on of a code read on line <paramref name="index"/>: the nearest line of five digits, the next lines before the earlier ones</summary>
    private static string? NearbyAddOn(IReadOnlyList<string> lines, int index)
    {
        for (var distance = 1; distance <= AddOnDistance; distance++)
        {
            foreach (var other in (ReadOnlySpan<int>)[index + distance, index - distance])
            {
                if (other >= 0 && other < lines.Count && AddOnOf(lines[other]) is { } addOn)
                {
                    return addOn;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// The digits as a barcode number: 12 (UPC-A) or 13 (EAN-13, not an ISBN), each followed by nothing or a 5-digit add-on; the
    /// 13-digit form of a UPC-A gets its leading 0
    /// </summary>
    internal static (string Code, string? AddOn)? ToCode(string digits)
    {
        foreach (var length in (ReadOnlySpan<int>)[12, 13])
        {
            if (digits.Length != length && digits.Length != length + 5)
            {
                continue;
            }
            var code = length == 12 ? "0" + digits[..12] : digits[..13];
            if (Isbn.IsValidEan13(code) && !Isbn.IsIsbn13(code))
            {
                return (code, digits.Length > length ? digits[length..] : null);
            }
        }
        return null;
    }

    /// <summary>The digits of a run, the confusable letters read as the digits they stand for, the separators dropped</summary>
    private static string Digits(string run)
    {
        var digits = new StringBuilder(run.Length);
        foreach (var character in run)
        {
            switch (character)
            {
                case >= '0' and <= '9':
                    digits.Append(character);
                    break;
                case 'O' or 'o':
                    digits.Append('0');
                    break;
                case 'I' or 'l' or '|':
                    digits.Append('1');
                    break;
                case 'S':
                    digits.Append('5');
                    break;
                case 'B':
                    digits.Append('8');
                    break;
                case 'Z':
                    digits.Append('2');
                    break;
            }
        }
        return digits.ToString();
    }

    /// <summary>A gap between digit groups (spaces, hyphens, dots; a quote or comma is what OCR makes of a guard bar between them)</summary>
    private static bool IsSeparator(char character) => character is ' ' or '.' or '-' or '‐' or '‑' or '–' or '—' or '"' or '\'' or '’' or ',';
}
