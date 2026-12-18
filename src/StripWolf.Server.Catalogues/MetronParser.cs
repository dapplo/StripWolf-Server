using System.Text.Json;

namespace StripWolf.Server.Catalogues;

/// <summary>
/// Reads the answers of the Metron API (docs/isbn-lookup.md, "UPC lookup"): the issue list (<c>/api/issue/?upc=…</c>,
/// <see cref="ParseList"/>) and one issue (<c>/api/issue/{id}/</c>, <see cref="ParseIssue"/>). Parsed with <see cref="JsonDocument"/>
/// (no reflection).
/// </summary>
public static class MetronParser
{
    /// <summary>The issue page's host: <c>resource_url</c> is used as the book's link only when it is there</summary>
    public const string Site = "https://metron.cloud/";

    /// <summary>
    /// The id of the first issue of a list answer (<c>{"count": 1, "results": [{"id": 12345, ...}]}</c>), or null when the list is
    /// empty. Throws <see cref="JsonException"/> on malformed JSON or an answer that is not a list.
    /// </summary>
    public static long? ParseList(Stream json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("not a Metron list (no results)");
        }
        foreach (var issue in results.EnumerateArray())
        {
            if (issue.ValueKind == JsonValueKind.Object && issue.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number
                && id.TryGetInt64(out var value) && value > 0)
            {
                return value;
            }
        }
        return null;
    }

    /// <summary>
    /// The record of one issue: <c>title</c> (the collection title of a trade), else the story titles of <c>name</c> joined by "; "
    /// as the title; <c>series.name</c> and <c>number</c> as series and number; <c>publisher.name</c>; <c>cover_date</c> (as ComicInfo's
    /// Year and Month: the date printed on the cover), else <c>store_date</c>; <c>desc</c> as the summary; <c>series.language</c>;
    /// <c>credits</c> with their roles (<see cref="Role"/>; a creator with several roles is listed once per role, the main roles first);
    /// <c>resource_url</c> as the link. Null when the answer is not an issue. Throws <see cref="JsonException"/> on malformed JSON.
    /// </summary>
    public static BookRecord? ParseIssue(Stream json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        return Issue(document.RootElement);
    }

    /// <summary>
    /// One issue (<c>/api/issue/{id}/</c>) as a search hit (docs/isbn-lookup.md, "Fetch details"): its record (<see cref="ParseIssue"/>)
    /// with its <c>isbn</c> (a collected edition's; empty for a single issue) and its id. Empty when the answer is not an issue.
    /// Throws <see cref="JsonException"/> on malformed JSON.
    /// </summary>
    public static List<CatalogueHit> ParseIssueHit(Stream json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        var issue = document.RootElement;
        if (Issue(issue) is not { } record || !issue.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var value))
        {
            return [];
        }
        var isbn = StripWolf.Formats.Identifiers.Isbn.Normalize(OpenLibraryParser.Str(issue, "isbn"));
        return [new CatalogueHit(isbn is null ? [] : [isbn], record, RecordId: value.ToString(System.Globalization.CultureInfo.InvariantCulture))];
    }

    /// <summary>
    /// The issues of a search answer (<c>/api/issue/?series_name=…&amp;number=…</c>, docs/isbn-lookup.md "Fetch details"): each with
    /// its id, <c>series.name</c> with the series' first year ("Batman (2016)": several series share a name) and <c>number</c>,
    /// <c>cover_date</c> (else <c>store_date</c>); no title, credits or ISBN (Metron's list has none: <see cref="ParseIssueHit"/> reads them when one is picked). At most
    /// <paramref name="max"/>. Throws <see cref="JsonException"/> on malformed JSON or an answer that is not a list.
    /// </summary>
    public static List<CatalogueHit> ParseSearch(Stream json, int max = 50)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("not a Metron list (no results)");
        }
        var hits = new List<CatalogueHit>();
        foreach (var issue in results.EnumerateArray())
        {
            if (hits.Count >= max)
            {
                break;
            }
            if (issue.ValueKind != JsonValueKind.Object || !issue.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number
                || !id.TryGetInt64(out var value) || value <= 0)
            {
                continue;
            }
            var series = issue.TryGetProperty("series", out var s) && s.ValueKind == JsonValueKind.Object ? s : default;
            var name = series.ValueKind == JsonValueKind.Object ? BookRecords.Clean(OpenLibraryParser.Str(series, "name")) : null;
            if (name is null)
            {
                continue;
            }
            var began = series.TryGetProperty("year_began", out var y) && y.ValueKind == JsonValueKind.Number && y.TryGetInt32(out var year) ? year : (int?)null;
            var record = new BookRecord
            {
                Source = LookupSources.Metron,
                Series = began is { } b ? $"{name} ({b.ToString(System.Globalization.CultureInfo.InvariantCulture)})" : name,
                Number = BookRecords.Clean(OpenLibraryParser.Str(issue, "number"), 20),
                ReleaseDate = BookRecords.ParseDate(OpenLibraryParser.Str(issue, "cover_date")) ?? BookRecords.ParseDate(OpenLibraryParser.Str(issue, "store_date")),
            };
            hits.Add(new CatalogueHit([], record, RecordId: value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
        return hits;
    }

    private static BookRecord? Issue(JsonElement issue)
    {
        if (issue.ValueKind != JsonValueKind.Object || !issue.TryGetProperty("id", out _))
        {
            return null;
        }
        var series = issue.TryGetProperty("series", out var s) && s.ValueKind == JsonValueKind.Object ? s : default;
        var title = BookRecords.Clean(OpenLibraryParser.Str(issue, "title"));
        if (title is null && issue.TryGetProperty("name", out var names) && names.ValueKind == JsonValueKind.Array)
        {
            var stories = names.EnumerateArray().Where(n => n.ValueKind == JsonValueKind.String)
                .Select(n => BookRecords.Clean(n.GetString())).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
            title = stories.Count == 0 ? null : BookRecords.Clean(string.Join("; ", stories));
        }
        var number = BookRecords.Clean(OpenLibraryParser.Str(issue, "number"), 20);
        var url = OpenLibraryParser.Str(issue, "resource_url");
        return new BookRecord
        {
            Source = LookupSources.Metron,
            Title = title,
            Series = series.ValueKind == JsonValueKind.Object ? BookRecords.Clean(OpenLibraryParser.Str(series, "name")) : null,
            Number = number,
            Publisher = issue.TryGetProperty("publisher", out var publisher) ? BookRecords.Clean(OpenLibraryParser.Str(publisher, "name")) : null,
            ReleaseDate = BookRecords.ParseDate(OpenLibraryParser.Str(issue, "cover_date")) ?? BookRecords.ParseDate(OpenLibraryParser.Str(issue, "store_date")),
            Summary = BookRecords.PlainText(OpenLibraryParser.Str(issue, "desc")),
            Language = series.ValueKind == JsonValueKind.Object ? BookRecords.Language(OpenLibraryParser.Str(series, "language")) : null,
            Authors = Authors(issue),
            Url = url is not null && url.StartsWith(Site, StringComparison.Ordinal) ? url : null,
        };
    }

    /// <summary>The credits with a Komga role, writers first, then the art, then the rest (bounded to <see cref="BookRecords.MaxAuthors"/>)</summary>
    private static List<BookRecordAuthor> Authors(JsonElement issue)
    {
        var authors = new List<(BookRecordAuthor Author, int Order)>();
        if (!issue.TryGetProperty("credits", out var credits) || credits.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        var index = 0;
        foreach (var credit in credits.EnumerateArray())
        {
            if (BookRecords.Clean(OpenLibraryParser.Str(credit, "creator")) is not { } name
                || !credit.TryGetProperty("role", out var roles) || roles.ValueKind != JsonValueKind.Array)
            {
                continue;
            }
            foreach (var role in roles.EnumerateArray())
            {
                if (Role(OpenLibraryParser.Str(role, "name")) is { } komga && !authors.Any(a => a.Author.Name == name && a.Author.Role == komga))
                {
                    authors.Add((new BookRecordAuthor(name, komga), Array.IndexOf(RoleOrder, komga) * 10_000 + index++));
                }
            }
        }
        return authors.OrderBy(a => a.Order).Take(BookRecords.MaxAuthors).Select(a => a.Author).ToList();
    }

    private static readonly string[] RoleOrder = ["writer", "penciller", "inker", "colorist", "letterer", "cover", "translator", "editor"];

    /// <summary>
    /// Komga's role for a Metron role name: Writer, Script, Story, Plot → writer; Artist, Penciller, Breakdowns, Layouts → penciller;
    /// Inker, Finishes, Embellisher → inker; Colorist, Colors, Color Separations, Color Assists → colorist; Letterer → letterer;
    /// Cover → cover; Translator → translator; the editors → editor. Others (Designer, Production, ...) are left out.
    /// </summary>
    public static string? Role(string? metron) => metron?.Trim().ToLowerInvariant() switch
    {
        "writer" or "script" or "story" or "plot" or "adapter" => "writer",
        "artist" or "penciller" or "breakdowns" or "layouts" => "penciller",
        "inker" or "finishes" or "embellisher" => "inker",
        "colorist" or "colors" or "color separations" or "color assists" or "color flats" => "colorist",
        "letterer" => "letterer",
        "cover" => "cover",
        "translator" => "translator",
        "editor" or "editor in chief" or "assistant editor" or "associate editor" or "group editor" or "senior editor" or "consulting editor" => "editor",
        _ => null,
    };
}
