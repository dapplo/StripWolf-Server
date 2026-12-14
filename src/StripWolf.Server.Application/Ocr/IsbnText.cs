using System.Text;
using System.Text.RegularExpressions;

namespace StripWolf.Server.Application.Ocr;

/// <summary>An ISBN found in the text of a page: as ISBN-13 digits, the line it was read from, and whether "ISBN" stood before it</summary>
public sealed record IsbnInText(string Isbn, string Line, bool Labelled);

/// <summary>
/// Finds ISBNs in recognized text (docs/ocr.md, "Finding the ISBN"): a run of digits, hyphens, spaces and dots of the length of an
/// ISBN-10 or ISBN-13, read with the usual OCR confusions inside the run (O and o as 0, I, l and | as 1, S as 5, B as 8, Z as 2),
/// that is a valid ISBN by its check digit. A labelled ISBN ("ISBN", "ISBN-13", "ISBN 978-...") wins over a bare number; of several
/// different labelled ISBNs the first is taken (the imprint of the book itself comes before the ones of other editions), several
/// different bare numbers are not taken at all, and a bare ISBN-10 is not taken (too many other numbers have a fitting check digit),
/// except on a back cover when it is printed with hyphens, as under a barcode ("90-6969-345-3"). Thread-safe.
/// </summary>
public static partial class IsbnText
{
    /// <summary>Candidates: 10 to 17 characters of digits, the confusable letters and separators, starting and ending with a digit-like character</summary>
    [GeneratedRegex(@"(?<![0-9A-Za-z])[0-9OoIlSBZ|][0-9OoIlSBZ|\-‐‑–—. ]{8,20}[0-9OoIlSBZ|Xx](?![0-9A-Za-z])", RegexOptions.CultureInvariant)]
    private static partial Regex CandidatePattern();

    /// <summary>The label before a number: "ISBN", "ISBN-13", "ISBN 10", "I5BN" (read with confusions), and a colon</summary>
    [GeneratedRegex(@"[I1l|][S5]BN(?:[\s\-]*1[03])?[\s:.]*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LabelPattern();

    /// <summary>The ISBN of the lines, or null when there is none (or only different unlabelled ones)</summary>
    /// <param name="lines">the recognized lines, in reading order</param>
    /// <param name="backCover">true: the lines are a back cover's, where a bare ISBN-10 with hyphens is taken too</param>
    public static IsbnInText? Find(IEnumerable<string> lines, bool backCover = false)
    {
        var all = FindAll(lines, backCover);
        var labelled = all.FirstOrDefault(found => found.Labelled);
        if (labelled is not null)
        {
            return labelled;
        }
        return all.Select(found => found.Isbn).Distinct(StringComparer.Ordinal).Count() == 1 ? all[0] : null;
    }

    /// <summary>Every valid ISBN in the lines, in reading order (<paramref name="backCover"/>: as in <see cref="Find"/>)</summary>
    public static List<IsbnInText> FindAll(IEnumerable<string> lines, bool backCover = false)
    {
        var found = new List<IsbnInText>();
        string? previous = null;
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }
            // the label may be a box of its own left of the number ("ISBN" and the number found as two pieces of one line)
            var labelBefore = previous is not null && LabelPattern().IsMatch(previous);
            previous = line;
            foreach (Match match in CandidatePattern().Matches(line))
            {
                // the run may start with a number of its own ("ISBN-10 3-16-...", "2019 978-..."): then from the next group on
                string? isbn = null;
                var tenDigits = false;
                var offset = 0;
                for (; offset < match.Length - 9; offset++)
                {
                    if ((offset == 0 || IsSeparator(match.Value[offset - 1])) && !IsSeparator(match.Value[offset])
                        && ToIsbn(match.Value[offset..], out tenDigits) is { } candidate)
                    {
                        isbn = candidate;
                        break;
                    }
                }
                if (isbn is null)
                {
                    continue;
                }
                var before = line[..(match.Index + offset)];
                var labelled = LabelPattern().IsMatch(before) || (labelBefore && string.IsNullOrWhiteSpace(before));
                if (tenDigits && !labelled && !(backCover && match.Value[offset..].IndexOfAny(Hyphens) > 0))
                {
                    // ten digits with a fitting check digit are one in eleven of all numbers (a phone number): only after "ISBN",
                    // or with hyphens on a back cover, where the ISBN-10 is printed under the barcode
                    continue;
                }
                found.Add(new IsbnInText(isbn, line.Trim(), labelled));
            }
        }
        return found;
    }

    private static readonly char[] Hyphens = ['-', '‐', '‑', '–', '—'];

    private static bool IsSeparator(char character) => character is ' ' or '.' or '-' or '‐' or '‑' or '–' or '—';

    /// <summary>
    /// The candidate as ISBN-13 when it is a valid ISBN-10 or ISBN-13 after mapping the confusable letters; also tries the candidate
    /// without a trailing group (a number run straight into the next one, e.g. "978-3-95839-299-1 12").
    /// </summary>
    internal static string? ToIsbn(string candidate, out bool tenDigits)
    {
        tenDigits = false;
        var digits = new StringBuilder(candidate.Length);
        foreach (var character in candidate)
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
                case 'X' or 'x':
                    digits.Append('X');
                    break;
            }
        }
        var text = digits.ToString();
        // an X only as the check digit of an ISBN-10
        if (text.IndexOf('X', StringComparison.Ordinal) is var x and >= 0 && (x != 9 || text.Length != 10))
        {
            return null;
        }
        if (text.Length == 13 && (text.StartsWith("978", StringComparison.Ordinal) || text.StartsWith("979", StringComparison.Ordinal)))
        {
            return Isbn.Normalize(text);
        }
        if (text.Length == 10)
        {
            tenDigits = true;
            return Isbn.Normalize(text);
        }
        // more digits: an ISBN-13 at the start (978/979), then whatever followed
        if (text.Length > 13 && (text.StartsWith("978", StringComparison.Ordinal) || text.StartsWith("979", StringComparison.Ordinal)))
        {
            return Isbn.Normalize(text[..13]);
        }
        return null;
    }
}
