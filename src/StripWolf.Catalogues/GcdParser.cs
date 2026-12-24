using System.Globalization;
using System.Text.Json;

namespace StripWolf.Catalogues;

/// <summary>
/// Reads the answers of the Grand Comics Database's API, version 2 (docs/isbn-lookup.md, "Find in catalogue"): the series list
/// (<c>/api/v2/series/?name=…</c>), the issue list (<c>/api/v2/issues/?series=…</c>) and one issue (<c>/api/v2/issues/{id}/</c>).
/// Parsed with <see cref="JsonDocument"/> (no reflection). The data is CC BY-SA 4.0: every record carries the link to its page.
/// </summary>
public static class GcdParser
{
    /// <summary>The API's address</summary>
    public const string Api = "https://www.comics.org/api/v2/";

    /// <summary>The most entries the API gives per page</summary>
    public const int PageSize = 200;

    /// <summary>
    /// The series of a series list: <c>id</c>, <c>name</c>, <c>year_began</c>, <c>year_ended</c>, <c>issue_count</c> (without variants),
    /// <c>publisher.name</c>, <c>publication_type</c> ("album", "book", "magazine"), <c>binding</c>, <c>language</c>; and whether
    /// another page follows. Throws <see cref="JsonException"/> on malformed JSON or an answer that is not a list.
    /// </summary>
    public static (List<CatalogueVolume> Items, bool HasNext) ParseSeriesList(Stream json)
    {
        using var document = Parse(json);
        var (results, next) = Results(document.RootElement);
        var volumes = new List<CatalogueVolume>();
        foreach (var series in results.EnumerateArray())
        {
            if (Id(series) is not { } id || BookRecords.Clean(OpenLibraryParser.Str(series, "name")) is not { } name)
            {
                continue;
            }
            volumes.Add(new CatalogueVolume(LookupSources.Gcd, id, name, Int(series, "year_began"), Int(series, "year_ended"), Int(series, "issue_count") ?? 0,
                NameOf(series, "publisher"), BookRecords.Clean(OpenLibraryParser.Str(series, "publication_type"), 50))
            {
                Binding = BookRecords.Clean(OpenLibraryParser.Str(series, "binding"), 100),
                Language = BookRecords.Language(OpenLibraryParser.Str(series, "language")),
            });
        }
        return (volumes, next);
    }

    /// <summary>
    /// The issues of an issue list: <c>id</c>, <c>number</c> (<see cref="Number"/>; an issue without one is left out: no book can be
    /// lined up with it), <c>key_date</c>; no covers (their addresses expire); and whether another page follows. Variants are left
    /// out: they are printings of an issue that is listed itself. Throws <see cref="JsonException"/> on malformed JSON or an answer that is not a list.
    /// </summary>
    public static (List<CatalogueIssue> Items, bool HasNext) ParseIssueList(Stream json)
    {
        using var document = Parse(json);
        var (results, next) = Results(document.RootElement);
        var issues = new List<CatalogueIssue>();
        foreach (var issue in results.EnumerateArray())
        {
            if (Id(issue) is { } id && Number(OpenLibraryParser.Str(issue, "number")) is { } number
                && !(issue.TryGetProperty("variant_of", out var parent) && parent.ValueKind == JsonValueKind.Number))
            {
                issues.Add(new CatalogueIssue(id, number, Date(issue), null));
            }
        }
        return (issues, next);
    }

    /// <summary>
    /// One issue as a search hit: its <c>title</c>, else the titles of its comic stories joined by "; "; series, number, publisher as
    /// printed, date; the synopsis when it has a single comic story; the credits of its comic stories and cover
    /// (<see cref="Credit"/>); its <c>isbn</c>; the link to its page. Empty when the answer is not an issue. Throws
    /// <see cref="JsonException"/> on malformed JSON.
    /// </summary>
    public static List<CatalogueHit> ParseIssueHit(Stream json)
    {
        using var document = Parse(json);
        var issue = document.RootElement;
        if (Id(issue) is not { } id)
        {
            return [];
        }
        var sequences = issue.TryGetProperty("stories", out var all) && all.ValueKind == JsonValueKind.Array
            ? all.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.Object).ToList() : [];
        var stories = sequences.Where(s => NameOf(s, "type") == "comic story").ToList();
        var titles = stories.Select(s => BookRecords.Clean(OpenLibraryParser.Str(s, "title"))).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var record = new BookRecord
        {
            Source = LookupSources.Gcd,
            Title = BookRecords.Clean(OpenLibraryParser.Str(issue, "title")) ?? (titles.Count == 0 ? null : BookRecords.Clean(string.Join("; ", titles))),
            Series = NameOf(issue, "series"),
            Number = Number(OpenLibraryParser.Str(issue, "number")),
            Publisher = NameOf(issue, "indicia_publisher"),
            ReleaseDate = Date(issue),
            Summary = stories.Count == 1 ? BookRecords.PlainText(OpenLibraryParser.Str(stories[0], "synopsis")) : null,
            Authors = Authors(stories, sequences.Where(s => NameOf(s, "type") == "cover")),
            Url = $"https://www.comics.org/issue/{id}/",
        };
        // several ISBNs stand beside each other ("978-…; 978-…"): the first is the issue's
        var isbn = (OpenLibraryParser.Str(issue, "isbn") ?? "").Split(';', StringSplitOptions.TrimEntries).Select(Isbn.Normalize).OfType<string>().FirstOrDefault();
        return [new CatalogueHit(isbn is null ? [] : [isbn], record, RecordId: id)];
    }

    /// <summary>An issue's number: brackets mean that it is not printed on the issue ("[4]" → "4"); "[nn]" and "nn" mean that it has none: null</summary>
    public static string? Number(string? number)
    {
        var n = BookRecords.Clean(number, 20);
        if (n is ['[', .., ']'])
        {
            n = BookRecords.Clean(n[1..^1], 20);
        }
        return n is null || n.Equals("nn", StringComparison.OrdinalIgnoreCase) ? null : n;
    }

    /// <summary>
    /// The person of a credit and whether it says that they translated: without what brackets add ("Willy Vandersteen (signed)", "Marck
    /// Meul [als Marck]"); null for an unknown one ("?", "? (Vertaling)", "typeset")
    /// </summary>
    public static (string? Name, bool Translator) Credit(string? credit)
    {
        var text = BookRecords.Clean(credit) ?? "";
        var end = text.IndexOfAny(['(', '[']);
        var name = (end < 0 ? text : text[..end]).Trim();
        var added = end < 0 ? "" : text[end..];
        var translator = TranslationWords.Any(word => added.Contains(word, StringComparison.OrdinalIgnoreCase));
        return (!name.Any(char.IsLetter) || name.Contains('?', StringComparison.Ordinal) || NoNames.Contains(name) ? null : name, translator);
    }

    private static readonly string[] TranslationWords = ["translat", "vertal", "übersetz", "uebersetz", "traduct"];

    private static readonly HashSet<string> NoNames = new(StringComparer.OrdinalIgnoreCase) { "none", "typeset", "various", "see notes" };

    private static readonly (string Field, string Role)[] StoryCredits =
        [("script", "writer"), ("pencils", "penciller"), ("inks", "inker"), ("colors", "colorist"), ("letters", "letterer")];

    private static List<BookRecordAuthor> Authors(List<JsonElement> stories, IEnumerable<JsonElement> covers)
    {
        var authors = new List<BookRecordAuthor>();
        void Add(IEnumerable<JsonElement> sequences, string field, string role)
        {
            foreach (var sequence in sequences)
            {
                if (!sequence.TryGetProperty(field, out var credits) || credits.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }
                foreach (var credit in credits.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.String))
                {
                    var (name, translator) = Credit(credit.GetString());
                    if (name is not null && new BookRecordAuthor(name, translator ? "translator" : role) is var author && !authors.Contains(author))
                    {
                        authors.Add(author);
                    }
                }
            }
        }
        foreach (var (field, role) in StoryCredits)
        {
            Add(stories, field, role);
        }
        Add(covers, "pencils", "cover");
        return [.. authors.Take(BookRecords.MaxAuthors)];
    }

    /// <summary><c>key_date</c>, the date on the issue with 00 for what is not known ("1981-00-00", "2004-01-00"), as its first day</summary>
    private static DateOnly? Date(JsonElement issue) =>
        BookRecords.ParseDate(OpenLibraryParser.Str(issue, "key_date")?.Replace("-00", "-01", StringComparison.Ordinal));

    private static JsonDocument Parse(Stream json) => JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });

    private static (JsonElement Results, bool Next) Results(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("not a Grand Comics Database list (no results)");
        }
        return (results, root.TryGetProperty("next", out var next) && next.ValueKind == JsonValueKind.String && next.GetString()!.Length > 0);
    }

    private static string? NameOf(JsonElement item, string property) =>
        item.TryGetProperty(property, out var named) && named.ValueKind == JsonValueKind.Object ? BookRecords.Clean(OpenLibraryParser.Str(named, "name")) : null;

    private static string? Id(JsonElement item) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt64(out var value) && value > 0
            ? value.ToString(CultureInfo.InvariantCulture) : null;

    private static int? Int(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;
}
