using System.Globalization;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Client.Logic;

/// <summary>One value "Fetch details" can fill into the book editor</summary>
/// <param name="Field">The editor field: <see cref="CatalogueFill.Fields"/></param>
/// <param name="Current">What the editor holds now (in the editor's text form)</param>
/// <param name="Found">What the catalogue knows (in the editor's text form)</param>
/// <param name="Take">Whether it is ticked</param>
public sealed record CatalogueFillRow(string Field, string Current, string Found, bool Take)
{
    public bool Take { get; set; } = Take;
}

/// <summary>
/// What "Fetch details" offers to fill into the book editor from a picked edition (docs/isbn-lookup.md): the merged catalogue record
/// of its ISBN, else the search's own record. Ticked by default: the ISBN, and every value the book does not have yet (a title that
/// is only the file name counts as none). Links are added to the book's, never replace them. The series title is the series' own,
/// shared by all its books: offered, but only ticked when the series has none.
/// </summary>
public static class CatalogueFill
{
    public const string Isbn = "isbn";
    public const string Series = "series";
    public const string Title = "title";
    public const string Number = "number";
    public const string ReleaseDate = "releaseDate";
    public const string Publisher = "publisher";
    public const string Summary = "summary";
    public const string Authors = "authors";
    public const string Links = "links";

    /// <summary>The fields, in the editor's order</summary>
    public static IReadOnlyList<string> Fields { get; } = [Isbn, Series, Title, Number, ReleaseDate, Publisher, Summary, Authors, Links];

    /// <param name="current">The editor's values by field</param>
    /// <param name="titleIsPlaceholder">The book's title is only its file name (the search had no title of its own to look for)</param>
    public static List<CatalogueFillRow> Rows(IReadOnlyDictionary<string, string> current, CatalogueCandidateDto candidate, CatalogueDetailsDto? details,
        bool titleIsPlaceholder)
    {
        var found = details is { Found: true } ? details : null;
        var authors = found is { Authors.Count: > 0 } ? found.Authors : candidate.Authors;
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // a Metron issue has none of its own in the search: a collected edition's comes with its details
            [Isbn] = candidate.Isbn.Length > 0 ? candidate.Isbn : found?.Isbn ?? "",
            [Series] = found?.Series ?? candidate.Series ?? "",
            [Title] = found?.Title ?? candidate.Title ?? "",
            // the number only from a record of the same series (the linked data of the KB has none: then the search's)
            [Number] = found?.Number ?? candidate.Number ?? "",
            [ReleaseDate] = (found?.ReleaseDate ?? candidate.ReleaseDate)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
            [Publisher] = found?.Publisher ?? candidate.Publisher ?? "",
            [Summary] = found?.Summary ?? "",
            [Authors] = EditField.JoinLines(authors.Select(a => $"{a.Name} | {a.Role}")),
            [Links] = "",
        };
        var links = EditField.SplitLines(current.GetValueOrDefault(Links, ""));
        var newLinks = (found?.Links ?? []).Where(l => !links.Any(line => line.EndsWith(l.Url, StringComparison.Ordinal))).Select(l => $"{l.Label} | {l.Url}").ToList();
        if (newLinks.Count > 0)
        {
            values[Links] = EditField.JoinLines([.. links, .. newLinks]);
        }
        var rows = new List<CatalogueFillRow>();
        foreach (var field in Fields)
        {
            var value = values[field].Trim();
            var now = current.GetValueOrDefault(field, "").Trim();
            if (value.Length == 0 || Same(field, value, now))
            {
                continue;
            }
            var take = field switch
            {
                Isbn or Links => true,
                Title => now.Length == 0 || titleIsPlaceholder,
                _ => now.Length == 0,
            };
            rows.Add(new CatalogueFillRow(field, now, value, take));
        }
        return rows;
    }

    private static bool Same(string field, string a, string b) => field switch
    {
        Isbn => Digits(a) == Digits(b),
        Number => a.TrimStart('0') == b.TrimStart('0'),
        Authors or Links => EditField.SplitLines(a).Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(EditField.SplitLines(b).Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase),
        _ => string.Equals(a, b, StringComparison.OrdinalIgnoreCase),
    };

    private static string Digits(string value) => new([.. value.Where(char.IsAsciiDigit)]);
}
