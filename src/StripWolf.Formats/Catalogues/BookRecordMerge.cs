using StripWolf.Formats.Naming;

namespace StripWolf.Formats.Catalogues;

/// <summary>Combines the records of several catalogues: per value the first catalogue (in the configured order) that has one wins</summary>
public static class BookRecordMerge
{
    /// <summary>The merged record (its <see cref="BookRecord.Source"/> and <see cref="BookRecord.Url"/> are the first record's), or null without records</summary>
    public static BookRecord? Merge(IReadOnlyList<BookRecord> records)
    {
        var useful = records.Where(r => !r.IsEmpty).ToList();
        if (useful.Count == 0)
        {
            return null;
        }
        var first = useful[0];
        return first with
        {
            Title = useful.Select(r => r.Title).FirstOrDefault(v => v is not null),
            // series and number belong together: both from the same record
            Series = useful.FirstOrDefault(r => r.Series is not null)?.Series,
            Number = useful.FirstOrDefault(r => r.Series is not null)?.Number,
            Publisher = useful.Select(r => r.Publisher).FirstOrDefault(v => v is not null),
            ReleaseDate = useful.Select(r => r.ReleaseDate).FirstOrDefault(v => v is not null),
            Summary = useful.Select(r => r.Summary).FirstOrDefault(v => v is not null),
            Language = useful.Select(r => r.Language).FirstOrDefault(v => v is not null),
            // authors from the first record that has any (DNB has roles, the others only names)
            Authors = useful.FirstOrDefault(r => r.Authors.Count > 0)?.Authors ?? [],
        };
    }

    /// <summary>Every value a book can get is known: no need to ask the next catalogue</summary>
    public static bool IsComplete(IReadOnlyList<BookRecord> records) =>
        Merge(records) is { Title: not null, Publisher: not null, ReleaseDate: not null, Summary: not null, Language: not null } merged && merged.Authors.Count > 0;

    /// <summary>
    /// The catalogue's series is the book's series: their folded titles are equal, or the catalogue's ends with the book's as whole
    /// words (catalogue "Die Legende der Drachenritter", folder "Drachenritter"; not "Die große Asterix-Comic-Kollektion", a
    /// collection that numbers its volumes on its own, and not "Thorgal" for "Die Welten von Thorgal", a spin-off); false without a
    /// series in the catalogue
    /// </summary>
    public static bool SameSeries(string? catalogue, string series)
    {
        if (string.IsNullOrWhiteSpace(catalogue))
        {
            return false;
        }
        var a = TextKey.Fold(catalogue).Trim();
        var b = TextKey.Fold(series).Trim();
        return a == b || EndsWithWords(a, b);
    }

    private static bool EndsWithWords(string text, string end) =>
        end.Length >= 3 && text.Length > end.Length && text.EndsWith(end, StringComparison.Ordinal) && !char.IsLetterOrDigit(text[^(end.Length + 1)]);

    /// <summary>
    /// Which catalogue gave each merged value (the same choice as <see cref="Merge"/>), by the field names of the lookup
    /// (<c>title</c>, <c>summary</c>, <c>number</c>, <c>releaseDate</c>, <c>authors</c>, <c>publisher</c>, <c>seriesPublisher</c>, <c>seriesLanguage</c>)
    /// </summary>
    public static Dictionary<string, string> Origins(IReadOnlyList<BookRecord> records)
    {
        var useful = records.Where(r => !r.IsEmpty).ToList();
        var origins = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string field, BookRecord? record)
        {
            if (record is not null)
            {
                origins[field] = record.Source;
            }
        }
        Add("title", useful.FirstOrDefault(r => r.Title is not null));
        Add("number", useful.FirstOrDefault(r => r.Series is not null));
        Add("publisher", useful.FirstOrDefault(r => r.Publisher is not null));
        Add("seriesPublisher", useful.FirstOrDefault(r => r.Publisher is not null));
        Add("releaseDate", useful.FirstOrDefault(r => r.ReleaseDate is not null));
        Add("summary", useful.FirstOrDefault(r => r.Summary is not null));
        Add("seriesLanguage", useful.FirstOrDefault(r => r.Language is not null));
        Add("authors", useful.FirstOrDefault(r => r.Authors.Count > 0));
        var linked = useful.Where(r => r.Url is not null).Select(r => r.Source).ToList();
        if (linked.Count > 0)
        {
            origins["links"] = string.Join('+', linked);
        }
        return origins;
    }
}
