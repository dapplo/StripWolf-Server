using StripWolf.Formats.Naming;

namespace StripWolf.Server.Client.Logic;

/// <summary>The series offered while a person types a part of a name (<c>MoveBooksDialog</c>)</summary>
public static class SeriesChoice
{
    /// <summary>
    /// The series whose title has every typed word, also as the start or middle of a word and without its accents; those that start
    /// with the text first, else in their order. All of them without a text.
    /// </summary>
    public static List<BookMoveSeriesDto> Matching(IEnumerable<BookMoveSeriesDto> series, string text)
    {
        var typed = TextKey.Fold(text).Trim();
        var words = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return series.Select(entry => (Entry: entry, Key: TextKey.Fold(entry.Title)))
            .Where(entry => words.All(word => entry.Key.Contains(word, StringComparison.Ordinal)))
            .OrderBy(entry => entry.Key.StartsWith(typed, StringComparison.Ordinal) ? 0 : 1)
            .Select(entry => entry.Entry).ToList();
    }
}
