using System.Text;
using System.Text.RegularExpressions;

namespace StripWolf.Formats.Identifiers;

/// <summary>An ISBN found in the text of a page: as ISBN-13 digits, the line it was read from, and whether "ISBN" stood before it</summary>
public sealed record IsbnInText(string Isbn, string Line, bool Labelled)
{
    /// <summary>Its label, or the words in front of it, name a digital edition ("ISBN (PDF):", "E-Book-ISBN", "eISBN", "PDF 978-…")</summary>
    public bool Digital { get; init; }
}

/// <summary>
/// Finds ISBNs in recognized text (docs/ocr.md, "Finding the ISBN"): a run of digits, hyphens, spaces and dots of the length of an
/// ISBN-10 or ISBN-13, read with the usual OCR confusions inside the run (O and o as 0, I, l and | as 1, S as 5, B as 8, Z as 2),
/// that is a valid ISBN by its check digit. The number is what counts: a valid ISBN-13 (978/979 and its check digit) is taken with
/// or without a label. The label ("ISBN", "ISBN-13", "ISBN (PDF):", "ISBN der Printausgabe:") and the words in front of the number
/// only choose between several different ones: a printed edition's before a digital one's ("PDF", "E-Book", "eISBN"; a digital
/// album names its print edition too, which the catalogues describe best and other copies of the album carry), then a labelled one
/// before a bare one, then the first (the imprint of the book itself comes before the ones of other editions). A bare ISBN-10 is not
/// taken (one in eleven of all ten-digit numbers, a phone number, has a fitting check digit), except on a back cover when it is
/// printed with hyphens, as under a barcode ("90-6969-345-3"). Thread-safe.
/// </summary>
public static partial class IsbnText
{
    /// <summary>Candidates: 10 to 17 characters of digits, the confusable letters and separators, starting and ending with a digit-like character</summary>
    [GeneratedRegex(@"(?<![0-9A-Za-z])[0-9OoIlSBZ|][0-9OoIlSBZ|\-‐‑–—. ]{8,20}[0-9OoIlSBZ|Xx](?![0-9A-Za-z])", RegexOptions.CultureInvariant)]
    private static partial Regex CandidatePattern();

    /// <summary>
    /// A number run straight into the word before it ("ISBN SOFTCOVER9789088862847", "ISBN9050560148"): real digits only (no
    /// confusable letters, which would be the end of the word), taken as an ISBN-13, or as an ISBN-10 right after "ISBN"
    /// </summary>
    [GeneratedRegex(@"(?<=\p{L})[0-9][0-9\-‐‑–—. ]{8,20}[0-9Xx](?![0-9A-Za-z])", RegexOptions.CultureInvariant)]
    private static partial Regex GluedPattern();

    /// <summary>
    /// The label before a number: "ISBN", "ISBN-13", "ISBN 10", "I5BN" (read with confusions), a word after a slash ("ISBN/CIP"), the
    /// edition in brackets ("ISBN (PDF)", "ISBN (Hardcover)") or in up to three words before a colon ("ISBN der Printausgabe:",
    /// "ISBN E-Book:"), and a colon (also the full-width one the OCR reads now and then)
    /// </summary>
    [GeneratedRegex(@"[I1l|][S5]BN(?:[\s\-]*1[03])?(?:\s*/\s*\p{L}{1,10})?(?:\s*\([^()]{1,24}\)|\s+[\p{L}\-]+(?:\s+[\p{L}\-]+){0,2}(?=\s*[:：]))?[\s:：.]*$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LabelPattern();

    /// <summary>"ISBN" (read with confusions) right in front of a number glued to it, its last word</summary>
    [GeneratedRegex(@"(?<!\p{L})[I1l|][S5]BN$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex GluedLabelPattern();

    /// <summary>What may stand left of a number whose label is the line before: nothing, a colon or a dot</summary>
    [GeneratedRegex(@"^[\s:：.]*$", RegexOptions.CultureInvariant)]
    private static partial Regex LabelRestPattern();

    /// <summary>A digital edition named in a label: "PDF", "E-Book", "eBook", "EPUB", "eISBN", "digital", "Kindle", "numérique", "online"</summary>
    [GeneratedRegex(@"(?<![\p{L}])(?:PDF|E-?Books?|EPUB|e-?ISBN|digital\p{L}*|Digitalausgabe|Kindle|num[ée]rique|online|elektronisch\p{L}*)(?![\p{L}])",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex DigitalPattern();

    /// <summary>The ISBN of the lines, or null when there is none</summary>
    /// <param name="lines">the recognized lines, in reading order</param>
    /// <param name="backCover">true: the lines are a back cover's, where a bare ISBN-10 with hyphens is taken too</param>
    public static IsbnInText? Find(IEnumerable<string> lines, bool backCover = false) => Ranked(lines, backCover).FirstOrDefault();

    /// <summary>
    /// Every different ISBN in the lines, the one <see cref="Find"/> takes first and the others in the order it would choose them
    /// (print before digital, labelled before bare, reading order): a page with the print and the PDF edition's ISBN gives both, so a
    /// catalogue lookup can try each (docs/isbn-lookup.md, "Several ISBNs")
    /// </summary>
    public static List<IsbnInText> Ranked(IEnumerable<string> lines, bool backCover = false) =>
        // OrderBy is stable: of equals, the first in reading order; of one ISBN read twice, its best reading
        FindAll(lines, backCover).OrderBy(found => found.Digital).ThenBy(found => !found.Labelled)
            .DistinctBy(found => found.Isbn, StringComparer.Ordinal).ToList();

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
            var labelLine = labelBefore ? previous : null;
            previous = line;
            // where the label of the next number starts: the line's start, then the end of the number before
            var labelStart = 0;
            // the runs in reading order, the ones glued to a word among them
            var runs = CandidatePattern().Matches(line).Select(match => (Match: match, Glued: false))
                .Concat(GluedPattern().Matches(line).Select(match => (Match: match, Glued: true))).OrderBy(run => run.Match.Index);
            foreach (var (match, glued) in runs)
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
                if (glued && offset > 0)
                {
                    // glued to a word, the number starts at the word
                    continue;
                }
                // glued: "ISBN" itself must be the word ("ISBN9050560148"), not a word after it
                var ownLabel = glued ? GluedLabelPattern().Match(before) : LabelPattern().Match(before);
                // the label as a line of its own, with only a colon or a dot left of the number (": 90-5033-018-5")
                var labelled = ownLabel.Success || (labelBefore && !glued && LabelRestPattern().IsMatch(before));
                // the label and a word or two in front of it ("E-Book-ISBN", "Digitalausgabe ISBN"), else the words just in front of
                // the number ("PDF: 978-…"), never the number before
                var label = ownLabel.Success ? before[Math.Max(labelStart, ownLabel.Index - LabelPrefix)..]
                    : labelled ? labelLine! : before[Math.Max(labelStart, before.Length - LabelPrefix)..];
                labelStart = match.Index + match.Length;
                if (tenDigits && glued && !labelled)
                {
                    // ten digits glued to a word that is not "ISBN": part of something else
                    continue;
                }
                if (tenDigits && !labelled && !(backCover && match.Value[offset..].IndexOfAny(Hyphens) > 0))
                {
                    // ten digits with a fitting check digit are one in eleven of all numbers (a phone number): only after "ISBN",
                    // or with hyphens on a back cover, where the ISBN-10 is printed under the barcode
                    continue;
                }
                found.Add(new IsbnInText(isbn, line.Trim(), labelled) { Digital = DigitalPattern().IsMatch(label) });
            }
        }
        return found;
    }

    /// <summary>How many characters in front of "ISBN" may name the edition</summary>
    private const int LabelPrefix = 16;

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
