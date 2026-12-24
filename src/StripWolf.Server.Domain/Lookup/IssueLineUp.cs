using System.Globalization;
using System.Text.RegularExpressions;
using StripWolf.Formats.Catalogues;

namespace StripWolf.Server.Domain.Lookup;

/// <summary>A book of a series to line up with a volume's issues</summary>
public sealed record IssueLineUpBook(string BookId, string Number);

/// <summary>Where a book lands in a volume (<see cref="IssueLineUp.Place"/>)</summary>
/// <param name="Issue">The issue with the book's number, or null</param>
/// <param name="Reason">Why it has none, or why it is unsure: <see cref="IssueLineUp.NoNumber"/>, <see cref="IssueLineUp.NoIssue"/>,
/// <see cref="IssueLineUp.SameNumber"/>; null for a sure match</param>
public sealed record IssuePlace(string BookId, CatalogueIssue? Issue, string? Reason);

/// <summary>
/// Lines up the books of a series with the issues of a catalogue volume by their numbers, and ranks the volumes a series name finds
/// (docs/isbn-lookup.md, "Find in catalogue"). Pure: the catalogue answers come in, nothing is asked here.
/// </summary>
public static partial class IssueLineUp
{
    /// <summary>The book has no number</summary>
    public const string NoNumber = "NO_NUMBER";

    /// <summary>The volume has no issue with the book's number</summary>
    public const string NoIssue = "NO_ISSUE";

    /// <summary>Another book of the series has the same number: both get the issue, neither is ticked</summary>
    public const string SameNumber = "SAME_NUMBER";

    /// <summary>
    /// The key a number is compared by: lower case, without spaces, leading zeros and a whole ".0" ("007" → "7", "1.0" → "1",
    /// "½" and "1/2" → "0.5"); letters stay ("1a", "1.mu"). What a catalogue adds in brackets names an edition of the same issue
    /// ("9 [Jubiläumsausgabe]" → "9"). Null for an empty number.
    /// </summary>
    public static string? NumberKey(string? number)
    {
        var n = number?.Trim().ToLowerInvariant().Replace(" ", "", StringComparison.Ordinal);
        if (n is not null && IsEdition(n))
        {
            n = n[..n.IndexOf('[', StringComparison.Ordinal)];
        }
        if (string.IsNullOrEmpty(n))
        {
            return null;
        }
        if (n is "½" or "1/2" or "0.5" or ".5")
        {
            return "0.5";
        }
        var digits = 0;
        while (digits < n.Length && char.IsAsciiDigit(n[digits]))
        {
            digits++;
        }
        if (digits == 0)
        {
            return n;
        }
        var whole = n[..digits].TrimStart('0');
        var rest = n[digits..];
        if (rest.Length > 1 && rest[0] == '.' && rest[1..].All(c => c == '0'))
        {
            rest = "";
        }
        return (whole.Length == 0 ? "0" : whole) + rest;
    }

    /// <summary>A number with the name of an edition behind it: "9 [Jubiläumsausgabe]"</summary>
    private static bool IsEdition(string number) => number is [not '[', .., ']'] && number.Contains('[', StringComparison.Ordinal);

    /// <summary>
    /// The issue of every number: the regular one before a special edition, else the first of the list when the catalogue lists a
    /// number twice
    /// </summary>
    private static Dictionary<string, CatalogueIssue> ByNumber(IReadOnlyList<CatalogueIssue> issues)
    {
        var byNumber = new Dictionary<string, CatalogueIssue>(StringComparer.Ordinal);
        foreach (var issue in issues.OrderBy(issue => IsEdition(issue.Number)))
        {
            if (NumberKey(issue.Number) is { } key)
            {
                byNumber.TryAdd(key, issue);
            }
        }
        return byNumber;
    }

    /// <summary>
    /// Every book with the issue of its number: one issue per number (the regular one, not a special edition);
    /// books that share a number all get it, marked <see cref="SameNumber"/>
    /// </summary>
    public static List<IssuePlace> Place(IReadOnlyList<IssueLineUpBook> books, IReadOnlyList<CatalogueIssue> issues)
    {
        var byNumber = ByNumber(issues);
        var counts = books.Select(b => NumberKey(b.Number)).OfType<string>().GroupBy(k => k, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var places = new List<IssuePlace>(books.Count);
        foreach (var book in books)
        {
            if (NumberKey(book.Number) is not { } key)
            {
                places.Add(new IssuePlace(book.BookId, null, NoNumber));
            }
            else if (!byNumber.TryGetValue(key, out var issue))
            {
                places.Add(new IssuePlace(book.BookId, null, NoIssue));
            }
            else
            {
                places.Add(new IssuePlace(book.BookId, issue, counts[key] > 1 ? SameNumber : null));
            }
        }
        return places;
    }

    /// <summary>
    /// The issues of the volume that no book has, in the catalogue's order: one per number, so a special edition is not missing when the
    /// regular one is here, and is not listed beside it when both are missing
    /// </summary>
    public static List<CatalogueIssue> Missing(IReadOnlyList<IssueLineUpBook> books, IReadOnlyList<CatalogueIssue> issues)
    {
        var owned = books.Select(b => NumberKey(b.Number)).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var byNumber = ByNumber(issues);
        return [.. issues.Where(i => NumberKey(i.Number) is { } key && !owned.Contains(key) && ReferenceEquals(byNumber[key], i))];
    }

    /// <summary>
    /// The name a catalogue is searched by for a series title: without a year or other bracketed part at its end ("Batman (2016)" →
    /// "Batman"), and the year itself, when the title ends with one in brackets (the year the volume began, as Metron and Mylar name
    /// volumes)
    /// </summary>
    public static (string Name, int? Year) SplitYear(string? title)
    {
        var t = (title ?? "").Trim();
        int? year = null;
        while (TrailingBrackets().Match(t) is { Success: true } match)
        {
            if (year is null && YearOnly().Match(match.Groups["inner"].Value) is { Success: true } y)
            {
                year = int.Parse(y.Groups["year"].Value, CultureInfo.InvariantCulture);
            }
            t = t[..match.Index].TrimEnd();
        }
        return (t.Length == 0 ? (title ?? "").Trim() : t, year);
    }

    /// <summary>
    /// The volumes a search found, best first, and the one to suggest (null when none stands out): a volume named like the series
    /// (accents, case, punctuation and a leading "The" ignored) before one that only contains its words; among those, the one that
    /// began in the series' <paramref name="year"/>; then one whose issue count holds the highest number of the series' books and
    /// that numbers single issues (not a trade paperback or hardcover line); then more
    /// issues first. Suggested only when the name is the series' and the year, or the numbers, leave one volume.
    /// </summary>
    public static (List<CatalogueVolume> Volumes, CatalogueVolume? Suggested) Rank(IReadOnlyList<CatalogueVolume> volumes, string seriesName, int? year,
        IReadOnlyList<IssueLineUpBook> books)
    {
        var wanted = NameKey(seriesName);
        var highest = books.Select(b => BookRecords.VolumeNumber(b.Number)).OfType<string>()
            .Select(n => double.TryParse(n, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0).DefaultIfEmpty(0).Max();
        var ranked = volumes
            .Select(v => (Volume: v, Same: NameKey(v.Name) == wanted, Year: year is not null && v.YearBegan == year,
                Fits: Fits(v, highest, books.Count)))
            .OrderByDescending(v => v.Same).ThenByDescending(v => v.Year).ThenByDescending(v => v.Fits)
            .ThenByDescending(v => v.Volume.IssueCount).ThenBy(v => v.Volume.YearBegan ?? int.MaxValue).ThenBy(v => v.Volume.Id, StringComparer.Ordinal)
            .ToList();
        CatalogueVolume? suggested = null;
        var same = ranked.Where(v => v.Same).ToList();
        if (year is not null && same.Count(v => v.Year) == 1)
        {
            suggested = same.First(v => v.Year).Volume;
        }
        else if (year is null && same.Count(v => v.Fits) == 1)
        {
            suggested = same.First(v => v.Fits).Volume;
        }
        else if (year is null && same.Count == 1)
        {
            suggested = same[0].Volume;
        }
        return ([.. ranked.Select(v => v.Volume)], suggested);
    }

    /// <summary>The volume can hold the series: enough issues for its highest number and its number of books, and single issues</summary>
    private static bool Fits(CatalogueVolume volume, double highest, int books) => volume.IssueCount >= Math.Max(highest, books) && !IsCollected(volume.Type);

    /// <summary>A line of collected editions (trade paperbacks, hardcovers, omnibuses)</summary>
    public static bool IsCollected(string? type) =>
        type is not null && (type.Contains("Trade", StringComparison.OrdinalIgnoreCase) || type.Contains("Hardcover", StringComparison.OrdinalIgnoreCase)
            || type.Contains("Omnibus", StringComparison.OrdinalIgnoreCase) || type.Contains("Graphic Novel", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The volume a series surely is, for work nobody looks at (docs/missing-books.md, "Issue lists found by themselves"), or null: one
    /// named like the series, from its year when the title has one, with room for its highest number. Several such volumes are
    /// taken for one series only when they have the same publisher and language: its softcover and hardcover editions, which number
    /// alike; the one with the most issues, then the older. A volume with fewer issues than the highest number is sure only when it is
    /// the only one of that name (it may begin later than 1). Whether its issues have the series' numbers is still to be checked (<see cref="Covers"/>).
    /// </summary>
    public static CatalogueVolume? Sure(IReadOnlyList<CatalogueVolume> volumes, string seriesName, int? year, IReadOnlyCollection<int> numbers)
    {
        var wanted = NameKey(seriesName);
        var same = volumes.Where(v => NameKey(v.Name) == wanted && !IsCollected(v.Type) && (year is null || v.YearBegan == year)).DistinctBy(v => v.Id).ToList();
        if (same.Count == 0 || numbers.Count == 0)
        {
            return null;
        }
        var fitting = same.Where(v => v.IssueCount >= numbers.Max()).ToList();
        if (fitting.Count == 0)
        {
            return same.Count == 1 ? same[0] : null;
        }
        return fitting.Select(v => (v.Publisher, v.Language)).Distinct().Count() > 1 ? null
            : fitting.OrderByDescending(v => v.IssueCount).ThenBy(v => v.YearBegan ?? int.MaxValue).ThenBy(v => v.Id, StringComparer.Ordinal).First();
    }

    /// <summary>Whether the issues are those of a series with these numbers: they have at least nine in ten of them</summary>
    public static bool Covers(IReadOnlyList<CatalogueIssue> issues, IReadOnlyCollection<int> numbers)
    {
        var known = issues.Select(i => NumberKey(i.Number)).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return numbers.Count > 0 && numbers.Count(n => known.Contains(n.ToString(CultureInfo.InvariantCulture))) * 10 >= numbers.Count * 9;
    }

    /// <summary>
    /// A name to compare: folded, without punctuation and without an article at its start or, behind a comma, at its end ("The Amazing
    /// Spider-Man" → "amazingspiderman"; "De Rode Ridder" and "Rode Ridder, De" → "roderidder")
    /// </summary>
    public static string NameKey(string name)
    {
        var trimmed = LeadingArticle().Replace(name.Trim(), "");
        return SearchText.Fold(TrailingArticle().Replace(trimmed, ""));
    }

    [GeneratedRegex(@"\s*[\(\[](?<inner>[^\(\)\[\]]*)[\)\]]\s*$")]
    private static partial Regex TrailingBrackets();

    [GeneratedRegex(@"^\s*(?<year>(?:19|20)\d\d)\s*(?:-\s*(?:(?:19|20)\d\d)?\s*)?$")]
    private static partial Regex YearOnly();

    [GeneratedRegex(@"^(?:the|de|het|der|die|das|le|la|les)\s+(?=\S)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LeadingArticle();

    [GeneratedRegex(@"(?<=\S),\s*(?:the|de|het|der|die|das|le|la|les)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrailingArticle();
}
