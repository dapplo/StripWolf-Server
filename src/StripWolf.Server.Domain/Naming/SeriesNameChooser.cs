using StripWolf.Server.Domain.Naming;
using StripWolf.Server.Domain.Artwork;

namespace StripWolf.Server.Domain.Naming;

/// <summary>
/// Picks a series' title when its files carry none: the folder's name made readable, or, when the books' file names spell that
/// same name (the folder may add words in front, like "Comic  die.schiffbruechigen.von.ythaq"), the nicest of those spellings:
/// the one with the most accented letters (umlauts), then the most capital letters (a name written in lower case has one at most), then the most frequent.
/// </summary>
public static class SeriesNameChooser
{
    /// <summary>The series title for a folder and the series names parsed from its books' file names</summary>
    public static string Choose(string folderName, IEnumerable<string?> bookSeries, NamingRules? rules = null)
    {
        rules ??= NamingRules.FitsMost;
        var folder = BookNameParser.Separators(UnicodeComposition.Compose(folderName));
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
}
