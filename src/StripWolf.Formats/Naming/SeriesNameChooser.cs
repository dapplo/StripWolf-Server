
using System.Text.RegularExpressions;

namespace StripWolf.Formats.Naming;

/// <summary>
/// Picks a series' title when its files carry none: the folder's name made readable, or, when the books' file names spell that
/// same name (the folder may add words in front, like "Comic  die.schiffbruechigen.von.ythaq"), the nicest of those spellings:
/// the one with the most accented letters (umlauts), then the most capital letters (a name written in lower case has one at most), then the most frequent.
/// Collection status tags in the folder name are dropped first (see <see cref="WithoutStatusTags"/>).
/// </summary>
public static partial class SeriesNameChooser
{
    /// <summary>The series title for a folder and the series names parsed from its books' file names</summary>
    public static string Choose(string folderName, IEnumerable<string?> bookSeries, NamingRules? rules = null)
    {
        rules ??= NamingRules.FitsMost;
        var folder = BookNameParser.Separators(WithoutStatusTags(UnicodeComposition.Compose(folderName)));
        if (folder.Length == 0)
        {
            return folderName;
        }
        var folderKey = " " + rules.Fold(folder) + " ";

        var spellings = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var series in bookSeries)
        {
            if (string.IsNullOrWhiteSpace(series))
            {
                continue;
            }
            var key = rules.Fold(series);
            // whole words of the folder name, and not just one short word of it
            if (key.Length >= 3 && folderKey.Contains(" " + key + " ", StringComparison.Ordinal) && key.Length * 2 >= folderKey.Trim().Length)
            {
                spellings[series] = spellings.GetValueOrDefault(series) + 1;
            }
        }
        if (spellings.Count == 0)
        {
            return BookNameParser.FixCase(folder);
        }
        if (spellings.Keys.Any(spelling => " " + rules.Fold(spelling) + " " == folderKey))
        {
            spellings[folder] = spellings.GetValueOrDefault(folder);
        }
        return spellings
            .OrderByDescending(pair => pair.Key.Count(c => c > 127 && char.IsLetter(c)))
            .ThenByDescending(pair => pair.Key.Count(char.IsUpper))
            .ThenByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => BookNameParser.FixCase(pair.Key))
            .First();
    }

    /// <summary>
    /// A folder name without the tags collectors put on a series folder to say how much of it they have: <c>(ic)</c> (incomplete),
    /// <c>(c)</c> (complete) and their spelled-out forms in English, German, French and Dutch, each with the issue range next to it
    /// inside or outside the brackets (<c>Thorgal (ic) 1-12</c>, <c>Thorgal (ic 1-12, 15)</c>, <c>Thorgal 1-38 [c]</c>), and a bracketed
    /// issue range alone (<c>Thorgal (1-12)</c>). Other bracket groups stay: a year like <c>(2016)</c> can tell two series apart.
    /// The name is kept as it is when nothing else would be left.
    /// </summary>
    public static string WithoutStatusTags(string folderName)
    {
        var stripped = StatusTag().Replace(folderName, " ");
        return stripped.Any(char.IsLetterOrDigit) ? stripped : folderName;
    }

    /// <summary>
    /// A series name with the article that was put at its end for sorting in front again: "Legendariërs, De" is "De Legendariërs",
    /// "Boys, The" is "The Boys", "Schlümpfe, Die" is "Die Schlümpfe". Dutch, English, German and French articles, only after a comma;
    /// any other name is returned as it is. For comparing names: both ways of writing give the same text.
    /// </summary>
    public static string ArticleFirst(string name)
    {
        if (TrailingArticle().Match(name) is not { Success: true } match)
        {
            return name;
        }
        var article = match.Groups["article"].Value;
        return article + (article[^1] is '\'' or '’' ? "" : " ") + match.Groups["name"].Value;
    }

    // Dutch, English, German, French: not limited to a library's languages, because after a comma at the end these words are articles
    [GeneratedRegex(@"^\s*(?<name>.*[\p{L}\p{N}].*?)\s*,\s*(?<article>de|het|een|the|an?|der|die|das|eine?|les?|la|une?|l['’])\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrailingArticle();

    // An issue range: "1-12", "01 - 12", "1-12, 15", "1-3+5-7"; at most three digits a number, so years ("2019-2021") are not ranges
    private const string Range = @"[0-9]{1,3}(?:\s*-\s*[0-9]{1,3})?(?:\s*[,+&]\s*[0-9]{1,3}(?:\s*-\s*[0-9]{1,3})?)*";

    private const string RangeWithDash = @"[0-9]{1,3}\s*-\s*[0-9]{1,3}(?:\s*[,+&]\s*[0-9]{1,3}(?:\s*-\s*[0-9]{1,3})?)*";

    private const string Status = @"(?:i\.?\s?c|c|complete|complet|compleet|incomplete|incomplet|incompleet|komplett|vollst(?:ä|ae)ndig|unvollst(?:ä|ae)ndig)\.?";

    [GeneratedRegex(
        @"(?:(?<![\p{L}\p{N}])" + RangeWithDash + @"[\s._]*)?[\(\[]\s*(?:" + Status + @"(?:[\s.,:_]*" + Range + @")?|" + Range + @"[\s.,:_]+" + Status + @"|" + RangeWithDash + @")\s*[\)\]](?:[\s._]*" + RangeWithDash + @"(?![\p{L}\p{N}]))?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StatusTag();
}
