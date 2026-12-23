using System.Globalization;
using StripWolf.Formats.Naming;

namespace StripWolf.Server.Domain;

/// <summary>A series of the library an imported file may join</summary>
/// <param name="Folder">Its folder relative to the library folder it lies in ('/' separated), null when no twin can be written there</param>
public sealed record ImportSeriesCandidate(string Id, string Name, string Title, string? Folder);

/// <summary>What <see cref="ImportPlanner.Plan"/> decided</summary>
/// <param name="Sure">The file may be placed without an admin (the folder's mode and a hold still apply)</param>
/// <param name="Reason">Why it is not sure (one of <see cref="ImportReasons"/>), null when sure</param>
/// <param name="Target">Where it goes, also as a proposal when not sure; null when nothing can be proposed</param>
/// <param name="Matched">Every series of the library a name found points at (several with <see cref="ImportReasons.SeveralSeries"/>)</param>
public sealed record ImportPlan(bool Sure, string? Reason, ImportTarget? Target, IReadOnlyList<ImportSeriesCandidate>? Matched = null)
{
    /// <summary>Every series of the library a name found points at</summary>
    public IReadOnlyList<ImportSeriesCandidate> Matched { get; init; } = Matched ?? [];
}

/// <summary>
/// The series of a library by the names they are compared by (<see cref="ImportPlanner.Key"/> of title and folder name). Folding every
/// name is the costly part of a plan, so it is done once here: build one index and plan any number of files with it.
/// </summary>
public sealed class ImportSeriesIndex
{
    private readonly Dictionary<string, List<ImportSeriesCandidate>> _byKey = new(StringComparer.Ordinal);

    /// <param name="series">The series of the library (one-shots left out); series of the same name are found in this order</param>
    /// <param name="rules">The library's naming rules, which the names are folded with</param>
    public ImportSeriesIndex(IEnumerable<ImportSeriesCandidate> series, NamingRules rules)
    {
        Rules = rules;
        foreach (var candidate in series)
        {
            var title = ImportPlanner.Key(candidate.Title, rules);
            Add(title, candidate);
            if (candidate.Name != candidate.Title && ImportPlanner.Key(candidate.Name, rules) is var name && name != title)
            {
                Add(name, candidate);
            }
        }
    }

    /// <summary>The naming rules the names were folded with</summary>
    public NamingRules Rules { get; }

    /// <summary>The series whose title or folder name has this key</summary>
    public IReadOnlyList<ImportSeriesCandidate> Find(string key) => _byKey.TryGetValue(key, out var found) ? found : [];

    private void Add(string key, ImportSeriesCandidate candidate)
    {
        if (!_byKey.TryGetValue(key, out var entries))
        {
            _byKey[key] = entries = [];
        }
        entries.Add(candidate);
    }
}

/// <summary>
/// Decides from the clues about an imported file where it belongs (docs/imports.md, "When the server is sure"). Series names are
/// compared folded (<see cref="NamingRules.Fold"/>, collection status tags like <c>(ic) 1-12</c> left out, "Legendariërs, De" as "De Legendariërs"). Sure means: the series
/// is one existing series of the library that a source names (and no other name has more sources), or a new series that at least
/// two sources name alike; the number is known and not in that series yet.
/// </summary>
public static class ImportPlanner
{
    /// <summary>Sources in the order their values win (series spelling, number, title)</summary>
    private static readonly string[] Priority =
        [ImportSources.ComicInfo, ImportSources.Epub, ImportSources.Catalogue, ImportSources.Folder, ImportSources.FileName];

    /// <param name="clues">What the sources say</param>
    /// <param name="series">The series of the library (one-shots left out), with the library's naming rules</param>
    /// <param name="numbersOf">The numbers (as <see cref="NormalizeNumber"/> gives them) of a series' books</param>
    /// <param name="originalName">The file name without extension, kept when neither number nor title is known</param>
    public static ImportPlan Plan(IReadOnlyList<ImportClue> clues, ImportSeriesIndex series, Func<string, IReadOnlySet<string>> numbersOf, string originalName)
    {
        var rules = series.Rules;
        var ordered = clues.OrderBy(clue => Rank(clue.Source)).ToList();
        var number = ordered.Select(clue => NormalizeNumber(clue.Number)).FirstOrDefault(value => value is not null);
        var title = ordered.Select(clue => Clean(clue.Title)).FirstOrDefault(value => value is not null);

        // the names, folded, with the sources that give them (in priority order, so the first spelling is the best one)
        var names = new List<(string Key, string Spelling, HashSet<string> Sources)>();
        foreach (var clue in ordered)
        {
            if (Clean(clue.Series) is not { } spelling || Key(spelling, rules) is not { Length: > 0 } key)
            {
                continue;
            }
            var index = names.FindIndex(name => name.Key == key);
            if (index < 0)
            {
                names.Add((key, spelling, [clue.Source]));
            }
            else
            {
                names[index].Sources.Add(clue.Source);
            }
        }
        if (names.Count == 0)
        {
            return new ImportPlan(false, ImportReasons.NoSeries, null);
        }

        var matches = names.Select(name => (Name: name, Series: series.Find(name.Key))).ToList();
        var matched = matches.SelectMany(match => match.Series).DistinctBy(candidate => candidate.Id).ToList();

        if (matched.Count > 0)
        {
            var best = matches.Where(match => match.Series.Count > 0).OrderByDescending(match => match.Name.Sources.Count).First();
            var target = best.Series[0];
            var plan = Target(target.Id, target.Title, target.Folder, number, title, originalName, rules);
            if (matched.Count > 1)
            {
                return new ImportPlan(false, ImportReasons.SeveralSeries, plan, matched);
            }
            // another name that more (or as many, at least two) sources agree on contradicts the match
            if (names.Any(name => name.Key != best.Name.Key && name.Sources.Count >= Math.Max(2, best.Name.Sources.Count)))
            {
                return new ImportPlan(false, ImportReasons.SeveralSeries, plan, matched);
            }
            if (target.Folder is null)
            {
                return new ImportPlan(false, ImportReasons.NoFolder, plan, matched);
            }
            if (number is null)
            {
                return new ImportPlan(false, ImportReasons.NoNumber, plan, matched);
            }
            if (numbersOf(target.Id).Contains(number))
            {
                return new ImportPlan(false, ImportReasons.NumberTaken, plan, matched);
            }
            return new ImportPlan(true, null, plan, matched);
        }

        // a new series: the name most sources agree on (the better source first on a tie)
        var name = names.OrderByDescending(entry => entry.Sources.Count).First();
        var proposal = Target(null, name.Spelling, NewFolder(name.Spelling), number, title, originalName, rules);
        if (name.Sources.Count < 2)
        {
            return new ImportPlan(false, ImportReasons.OneSource, proposal);
        }
        if (names.Any(other => other.Key != name.Key && other.Sources.Count >= name.Sources.Count))
        {
            return new ImportPlan(false, ImportReasons.SeveralSeries, proposal);
        }
        if (number is null)
        {
            return new ImportPlan(false, ImportReasons.NoNumber, proposal);
        }
        return new ImportPlan(true, null, proposal);
    }

    /// <summary>The target in a series (an existing one by id, or a new one) with the file name for its naming</summary>
    public static ImportTarget Target(string? seriesId, string series, string? folder, string? number, string? title, string originalName, NamingRules rules) =>
        new(seriesId, series, folder ?? NewFolder(series), FileName(series, number, title, originalName, rules), number, title);

    /// <summary>The folder of a new series: its name made safe for a folder (no separators, no leading dot)</summary>
    public static string NewFolder(string series)
    {
        var builder = new System.Text.StringBuilder(series.Length);
        foreach (var c in series)
        {
            builder.Append(c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' || char.IsControl(c) ? ' ' : c);
        }
        var folder = string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim('.', ' ');
        return folder.Length == 0 ? "Imported" : folder;
    }

    /// <summary>
    /// The file name for the series' naming: <c>Series 05 - Title</c> (<c>Series 05</c> without a title, numbers below 10 with a
    /// leading zero); the original name when neither number nor title is known
    /// </summary>
    public static string FileName(string series, string? number, string? title, string originalName, NamingRules rules)
    {
        if (number is null)
        {
            return title is null ? originalName : $"{series} - {title}";
        }
        var shown = number.Length > 0 && char.IsAsciiDigit(number[0]) && (number.Length == 1 || !char.IsAsciiDigit(number[1])) ? "0" + number : number;
        return title is null || rules.Fold(title) == rules.Fold(series) ? $"{series} {shown}" : $"{series} {shown} - {title}";
    }

    /// <summary>A book number to compare: trimmed, ',' as '.', leading zeros of the whole part removed, letters lower case; null when empty</summary>
    public static string? NormalizeNumber(string? number)
    {
        if (string.IsNullOrWhiteSpace(number))
        {
            return null;
        }
        var text = number.Trim().Replace(',', '.').ToLower(CultureInfo.InvariantCulture);
        var digits = 0;
        while (digits < text.Length && char.IsAsciiDigit(text[digits]))
        {
            digits++;
        }
        if (digits == 0)
        {
            return text;
        }
        var whole = text[..digits].TrimStart('0');
        var rest = text[digits..];
        // "12.0" and "12" are the same number
        if (rest.Length > 1 && rest[0] == '.' && rest[1..].All(c => c == '0'))
        {
            rest = "";
        }
        return (whole.Length == 0 ? "0" : whole) + rest;
    }

    /// <summary>The key a series name is compared by: folded, without collection status tags, an article at the end (", De") in front</summary>
    public static string Key(string name, NamingRules rules) => rules.Fold(SeriesNameChooser.ArticleFirst(SeriesNameChooser.WithoutStatusTags(name)));

    private static int Rank(string source)
    {
        var index = Array.IndexOf(Priority, source);
        return index < 0 ? Priority.Length : index;
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
