using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace StripWolf.Formats.Naming;

/// <summary>What a book's file name says about it</summary>
/// <param name="Series">The series name before the number, null when the name has no number or nothing before it</param>
/// <param name="Number">The book's number as written, without leading zeros ("1", "12", "1.5", "12a"); null when none</param>
/// <param name="NumberSort">The number as a value to sort by; null when none</param>
/// <param name="Title">The title after the number, null when none</param>
/// <param name="Publisher">The publisher from a bracket group with a year ("(Splitter 2015-02)"), null when none</param>
/// <param name="Year">The year from a bracket group, null when none</param>
/// <param name="Month">The month next to that year ("2015-02"), null when none</param>
/// <param name="CleanName">The whole name, readable: separators as spaces, bracket groups (release and scanner tags) removed</param>
public sealed record ParsedBookName(string? Series, string? Number, float? NumberSort, string? Title, string? Publisher, int? Year, int? Month, string CleanName)
{
    /// <summary>The book's title to show when its file has none: the title from the name, else the readable name</summary>
    public string DisplayTitle => Title ?? CleanName;
}

/// <summary>
/// Reads series, number, title, publisher and year from file names of comics that have no (or an incomplete) ComicInfo.xml, such as
/// <c>die.schiffbruechigen.von.ythaq.01--terra.incognita.(splitter.2006)</c> or
/// <c>Die Schiffbrüchigen von Ythaq 12 - Die Schlüssel des Nichts (Splitter 2015-02) (2560-600) (T_Cecc)</c>.
/// Dots and underscores are word separators (a dot between digits is a decimal point); bracket groups are metadata (publisher and
/// year) or release tags (dropped); the book's number is the number followed by a separator (<c>--</c>, <c> - </c>, <c>:</c>),
/// else the one at the end, else the first standalone one, and a number in the title after a separated number counts only when written with '#'; a word like "Band" or "Tome" before it (<see cref="NamingRules"/>)
/// belongs to neither series nor title. Names written all in lower case get a capital first letter.
/// </summary>
public static partial class BookNameParser
{
    /// <summary>Parses a file name without its extension</summary>
    public static ParsedBookName Parse(string name, NamingRules? rules = null)
    {
        rules ??= NamingRules.FitsMost;
        var text = UnicodeComposition.Compose(name);

        string? publisher = null;
        int? year = null;
        int? month = null;
        foreach (Match group in BracketGroup().Matches(text))
        {
            if (year is not null)
            {
                break;
            }
            var content = Separators(group.Groups[1].Value);
            var date = YearMonth().Match(content);
            if (!date.Success)
            {
                continue;
            }
            year = int.Parse(date.Groups[1].Value, CultureInfo.InvariantCulture);
            month = date.Groups[2].Success ? int.Parse(date.Groups[2].Value, CultureInfo.InvariantCulture) : null;
            var before = content[..date.Index].Trim(' ', '-', ',');
            publisher = before.Any(char.IsLetter) && before.Length <= 40 ? FixCase(before) : null;
        }

        var main = Separators(BracketGroup().Replace(text, " "));
        main = TrimSeparators(main);
        var cleanName = FixCase(main);

        // Numbers come left to right: once one is followed by a separator ("LTB 177 - Die Jagd auf Karte Nr. 1"), the rest is
        // its title, and a number in that title is not the book's, even after a word like "Nr." or "Deel" ("Bob Morane - 45 -
        // De Tanden Van De Tijger Deel 1"). Only an issue number written with '#' ("11 - House of M #01") still counts there.
        var best = default(Candidate?);
        var inTitle = false;
        foreach (Match match in NumberToken().Matches(main))
        {
            if (inTitle && !match.Value.StartsWith('#'))
            {
                continue;
            }
            var candidate = Rate(main, match, rules);
            if (candidate is not null && (best is null || candidate.Value.Score > best.Value.Score))
            {
                best = candidate;
            }
            inTitle |= candidate is { Separated: true };
        }
        if (best is not { } chosen)
        {
            return new ParsedBookName(null, null, null, null, publisher, year, month, cleanName.Length > 0 ? cleanName : text.Trim());
        }

        var series = TrimSeparators(main[..chosen.SeriesEnd]);
        var title = TrimSeparators(main[chosen.TitleStart..]);
        return new ParsedBookName(series.Length > 0 ? FixCase(series) : null, chosen.Number, chosen.Sort, title.Length > 0 ? FixCase(title) : null,
            publisher, year, month, cleanName.Length > 0 ? cleanName : text.Trim());
    }

    /// <param name="Separated">The number is followed by a separator, so what comes after it is the title</param>
    private readonly record struct Candidate(int Score, int SeriesEnd, int TitleStart, string Number, float Sort, bool Separated);

    private static Candidate? Rate(string main, Match match, NamingRules rules)
    {
        var digits = match.Groups["num"].Value.Replace(',', '.');
        var suffix = match.Groups["suffix"].Value;
        var before = main[..match.Index];
        var rest = main[(match.Index + match.Length)..];

        // A word like "Band" or "Vol" right before the number
        var seriesEnd = match.Index;
        var announced = match.Value.StartsWith('#');
        var lastSpace = before.TrimEnd().LastIndexOf(' ');
        var previous = before.TrimEnd()[(lastSpace + 1)..].TrimEnd('.', '#');
        if (previous.Length > 0 && rules.IsNumberWord(previous) && before.Length > 0 && (before[^1] == ' ' || previous.EndsWith('°')))
        {
            announced = true;
            seriesEnd = lastSpace + 1;
        }

        var isYear = suffix.Length == 0 && digits.Length == 4 && digits[0] is '1' or '2' && YearMonth().IsMatch(digits);
        if (isYear && !announced)
        {
            return null;
        }

        var trimmed = rest.TrimStart();
        var separated = false;
        int score;
        int titleStart;
        if (trimmed.Length == 0)
        {
            score = 2;
            titleStart = main.Length;
        }
        else if (trimmed.StartsWith('-') || trimmed.StartsWith(':'))
        {
            score = 3;
            separated = true;
            titleStart = main.Length - trimmed.Length;
        }
        else if (rest.Length > 0 && rest[0] == ' ')
        {
            // "Asterix 01 Asterix der Gallier"; a leading "100 Bullets" also lands here, so the later number wins on a tie
            score = 1;
            titleStart = main.Length - trimmed.Length;
        }
        else
        {
            return null;
        }
        if (announced)
        {
            score += 2;
        }

        var value = double.Parse(digits, NumberStyles.Float, CultureInfo.InvariantCulture);
        if (suffix.Length > 0)
        {
            value += (char.ToLowerInvariant(suffix[0]) - 'a' + 1) / 100.0;
        }
        if (!double.IsFinite(value) || value > 1_000_000)
        {
            return null;
        }
        return new Candidate(score, seriesEnd, titleStart, TrimZeros(digits) + suffix.ToLowerInvariant(), (float)value, separated);
    }

    private static string TrimZeros(string digits)
    {
        var point = digits.IndexOf('.');
        var whole = (point < 0 ? digits : digits[..point]).TrimStart('0');
        var fraction = point < 0 ? "" : digits[point..].TrimEnd('0').TrimEnd('.');
        return (whole.Length == 0 ? "0" : whole) + fraction;
    }

    /// <summary>Dots (not between digits) and underscores become spaces, dashes are unified, whitespace is collapsed</summary>
    internal static string Separators(string text)
    {
        var builder = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '.' && i > 0 && i + 1 < text.Length && char.IsAsciiDigit(text[i - 1]) && char.IsAsciiDigit(text[i + 1]))
            {
                builder.Append('.');
            }
            else if (c is '.' or '_' || char.IsWhiteSpace(c))
            {
                if (builder.Length > 0 && builder[^1] != ' ')
                {
                    builder.Append(' ');
                }
            }
            else
            {
                builder.Append(c is '–' or '—' or '‒' ? '-' : c);
            }
        }
        return builder.ToString().Trim();
    }

    private static string TrimSeparators(string text) => text.Trim(' ', '-', ':', ',', ';', '#', '+', '~');

    /// <summary>A name written all in lower case gets a capital first letter; anything else is kept as written</summary>
    internal static string FixCase(string text)
    {
        if (text.Length == 0 || text.Any(char.IsUpper) || !char.IsLower(text[0]))
        {
            return text;
        }
        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    [GeneratedRegex(@"[\(\[\{]([^\(\)\[\]\{\}]*)[\)\]\}]")]
    private static partial Regex BracketGroup();

    [GeneratedRegex(@"(?<![0-9])((?:19|20)[0-9]{2})(?:[-.]((?:0[1-9]|1[0-2])))?(?![0-9])")]
    private static partial Regex YearMonth();

    [GeneratedRegex(@"(?<![\p{L}\p{N}.,'’])#?(?<num>[0-9]{1,7}(?:[.,][0-9]+)?)(?<suffix>[a-zA-Z])?(?![\p{L}\p{N}])")]
    private static partial Regex NumberToken();
}
