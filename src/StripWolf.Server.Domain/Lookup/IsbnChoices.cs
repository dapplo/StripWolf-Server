using System.Globalization;
using StripWolf.Formats.Catalogues;

namespace StripWolf.Server.Domain.Lookup;

/// <summary>
/// Which of a book's ISBNs the catalogues know best (docs/isbn-lookup.md, "Several ISBNs"): a digital album's imprint names the print
/// edition too, and one of them may be described much better than the other. A record counts only when it fits the book (its volume
/// number, when both have one, is the book's: a page listing "also available: volume 2, ISBN ..." must not give the book volume 2's
/// details); of those the one with the most values wins, ties going to the earlier ISBN (the OCR's order: print before digital).
/// </summary>
public static class IsbnChoices
{
    /// <summary>The index of the best ISBN of <paramref name="merged"/> (each ISBN's merged record, null when no catalogue knew it), or null when none fits</summary>
    public static int? Best(IReadOnlyList<BookRecord?> merged, string bookNumber)
    {
        int? best = null;
        var bestScore = 0;
        for (var index = 0; index < merged.Count; index++)
        {
            if (merged[index] is not { } record || !Fits(record, bookNumber))
            {
                continue;
            }
            var score = Score(record);
            if (best is null || score > bestScore)
            {
                best = index;
                bestScore = score;
            }
        }
        return best;
    }

    /// <summary>How many of the values a book can get the record has</summary>
    public static int Score(BookRecord record) =>
        (record.Title is null ? 0 : 1) + (record.Series is null ? 0 : 1) + (record.Number is null ? 0 : 1) + (record.Publisher is null ? 0 : 1)
        + (record.ReleaseDate is null ? 0 : 1) + (record.Summary is null ? 0 : 1) + (record.Language is null ? 0 : 1) + (record.Authors.Count == 0 ? 0 : 1);

    /// <summary>The record may describe the book: its volume number is the book's, or one of them has none</summary>
    public static bool Fits(BookRecord record, string bookNumber)
    {
        if (string.IsNullOrWhiteSpace(record.Number) || string.IsNullOrWhiteSpace(bookNumber))
        {
            return true;
        }
        var a = record.Number.Trim();
        var b = bookNumber.Trim();
        if (decimal.TryParse(a, NumberStyles.Number, CultureInfo.InvariantCulture, out var x) && decimal.TryParse(b, NumberStyles.Number, CultureInfo.InvariantCulture, out var y))
        {
            return x == y;
        }
        return string.Equals(a.TrimStart('0'), b.TrimStart('0'), StringComparison.OrdinalIgnoreCase);
    }
}
