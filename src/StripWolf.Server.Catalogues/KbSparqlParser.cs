using System.Text.Json;

namespace StripWolf.Server.Catalogues;

/// <summary>
/// Asks and reads the linked data of the KB, the national library of the Netherlands (<c>https://data.bibliotheken.nl/sparql</c>,
/// the Nederlandse Bibliografie in schema.org terms), docs/isbn-lookup.md. One SPARQL query per ISBN, matched as ISBN-13 and as
/// ISBN-10 (older records hold only that); the answer is SPARQL JSON, one row per author:
/// <list type="bullet">
/// <item><c>schema:name</c> title; <c>schema:author</c> and <c>schema:contributor</c>/<c>rdfs:label</c> people ("Nolane, R.D. (1955-)" →
/// "R.D. Nolane"); their roles come from the statement of responsibility in the book's <c>rdfs:label</c> ("Bij de poorten van de hel /
/// scenario Richard D. Nolane ; tekeningen Maza ; inkleuring Digikore Studios ; vertaling [uit het Frans]: Kris De Saeger"), since the
/// data has no role of its own: an author whose role the statement does not name is a writer, such a contributor is left out</item>
/// <item><c>schema:publication</c>/<c>rdfs:label</c> imprint ("Antwerpen : Standaard. 2019") → publisher and year; <c>dct:issued</c> year</item>
/// <item><c>schema:inLanguage</c> language, <c>schema:description</c> summary, <c>schema:isPartOf</c>/<c>schema:name</c> + <c>schema:position</c> series and number</item>
/// <item>the record's URI (data.bibliotheken.nl) as the link</item>
/// </list>
/// Parsed with <see cref="JsonDocument"/> (no reflection).
/// </summary>
public static class KbSparqlParser
{
    public const string Endpoint = "https://data.bibliotheken.nl/sparql";

    /// <summary>The SPARQL query for <paramref name="isbn"/> (ISBN-13 digits; validated by the caller, so it is safe inside the literal)</summary>
    public static string Query(string isbn)
    {
        var values = Isbn10(isbn) is { } ten ? $"\"{isbn}\" \"{ten}\"" : $"\"{isbn}\"";
        return $$"""
            PREFIX schema: <http://schema.org/>
            PREFIX rdfs: <http://www.w3.org/2000/01/rdf-schema#>
            SELECT ?book ?isbn ?title ?label ?author ?contributor ?year ?issued ?language ?publication ?description ?series ?position WHERE {
              VALUES ?isbn { {{values}} }
              ?book schema:isbn ?isbn ; schema:name ?title .
              OPTIONAL { ?book rdfs:label ?label }
              OPTIONAL { { ?book schema:author ?a . ?a rdfs:label ?author } UNION { ?book schema:contributor ?c . ?c rdfs:label ?contributor } }
              OPTIONAL { ?book <http://purl.org/dc/terms/issued> ?year }
              OPTIONAL { ?book <http://purl.org/dc/terms#issued> ?issued }
              OPTIONAL { ?book schema:inLanguage ?language }
              OPTIONAL { ?book schema:publication ?p . ?p rdfs:label ?publication }
              OPTIONAL { ?book schema:description ?description }
              OPTIONAL { ?book schema:isPartOf ?s . ?s schema:name ?series . OPTIONAL { ?book schema:position ?position } }
            } LIMIT 100
            """;
    }

    /// <summary>The ISBN-10 of a 978 ISBN-13, or null (979 ISBNs have none)</summary>
    public static string? Isbn10(string isbn13)
    {
        if (isbn13.Length != 13 || !isbn13.StartsWith("978", StringComparison.Ordinal) || !isbn13.All(char.IsAsciiDigit))
        {
            return null;
        }
        var nine = isbn13[3..12];
        var sum = 0;
        for (var i = 0; i < 9; i++)
        {
            sum += (10 - i) * (nine[i] - '0');
        }
        var check = (11 - sum % 11) % 11;
        return nine + (check == 10 ? "X" : check.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>The record in a SPARQL JSON answer (the first book; its rows merged), or null without rows. Throws <see cref="JsonException"/> on malformed JSON.</summary>
    public static BookRecord? Parse(Stream json, string isbn)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        if (!document.RootElement.TryGetProperty("results", out var results) || !results.TryGetProperty("bindings", out var bindings)
            || bindings.ValueKind != JsonValueKind.Array)
        {
            // not a SPARQL result: the format changed
            throw new JsonException("The answer is not a SPARQL JSON result");
        }
        var rows = bindings.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object).ToList();
        if (rows.Count == 0)
        {
            return null;
        }
        // the ISBN-13 match first, then the ISBN-10 one; all rows of that book
        var book = rows.OrderBy(r => Value(r, "isbn") == isbn ? 0 : 1).Select(r => Value(r, "book")).FirstOrDefault(b => b is not null);
        var mine = book is null ? rows : rows.Where(r => Value(r, "book") == book).ToList();
        return Map(mine, book);
    }

    /// <summary>Most records a title search returns (rows: one per record and ISBN)</summary>
    public const int SearchLimit = 300;

    /// <summary>
    /// The SPARQL query of a title search (docs/isbn-lookup.md, "Fetch details"): the books whose title holds each of
    /// <paramref name="words"/> (<see cref="SearchText.Words"/>: letters and digits only, so safe inside the literal), with their
    /// ISBNs, series, language and imprint. The KB's endpoint has no full text index, so the filter runs over every title: a few seconds.
    /// </summary>
    public static string SearchQuery(IReadOnlyList<string> words)
    {
        var filters = string.Join(" ", words.Where(w => w.All(char.IsLetterOrDigit)).Select(w => $"FILTER(CONTAINS(LCASE(STR(?title)), \"{w}\"))"));
        return $$"""
            PREFIX schema: <http://schema.org/>
            PREFIX rdfs: <http://www.w3.org/2000/01/rdf-schema#>
            SELECT ?book ?isbn ?title ?year ?issued ?language ?publication ?series ?position WHERE {
              ?book schema:name ?title ; schema:isbn ?isbn .
              {{filters}}
              OPTIONAL { ?book <http://purl.org/dc/terms/issued> ?year }
              OPTIONAL { ?book <http://purl.org/dc/terms#issued> ?issued }
              OPTIONAL { ?book schema:inLanguage ?language }
              OPTIONAL { ?book schema:publication ?p . ?p rdfs:label ?publication }
              OPTIONAL { ?book schema:isPartOf ?s . ?s schema:name ?series . OPTIONAL { ?book schema:position ?position } }
            } LIMIT {{SearchLimit}}
            """;
    }

    /// <summary>Every book of a title search's answer, its rows merged. Throws <see cref="JsonException"/> on malformed JSON.</summary>
    public static List<CatalogueHit> ParseAll(Stream json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        if (!document.RootElement.TryGetProperty("results", out var results) || !results.TryGetProperty("bindings", out var bindings)
            || bindings.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("The answer is not a SPARQL JSON result");
        }
        var hits = new List<CatalogueHit>();
        foreach (var group in bindings.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object).GroupBy(r => Value(r, "book") ?? ""))
        {
            var rows = group.ToList();
            var isbns = rows.Select(r => Isbn.Normalize(Value(r, "isbn"))).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
            if (isbns.Count > 0)
            {
                hits.Add(new CatalogueHit(isbns, Map(rows, group.Key.Length > 0 ? group.Key : null)));
            }
        }
        return hits;
    }

    private static BookRecord Map(List<JsonElement> mine, string? book)
    {
        string? First(string name) => mine.Select(r => Value(r, name)).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

        var (publisher, imprintYear) = Imprint(First("publication"));
        var statement = Statement(First("label"));
        var authors = new List<BookRecordAuthor>();
        void Add(string? label, bool author)
        {
            if (label is null)
            {
                return;
            }
            var person = WithoutDates(label);
            var roles = Roles(statement, person);
            if (roles.Count == 0 && author)
            {
                roles = ["writer"];
            }
            if (BookRecords.DisplayName(person) is not { } name)
            {
                return;
            }
            foreach (var role in roles)
            {
                if (authors.Count < BookRecords.MaxAuthors
                    && !authors.Any(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase) && a.Role == role))
                {
                    authors.Add(new BookRecordAuthor(name, role));
                }
            }
        }
        foreach (var label in mine.Select(r => Value(r, "author")).Distinct(StringComparer.Ordinal))
        {
            Add(label, author: true);
        }
        foreach (var label in mine.Select(r => Value(r, "contributor")).Distinct(StringComparer.Ordinal))
        {
            Add(label, author: false);
        }
        // writers first, as the other catalogues give them
        authors = [.. authors.OrderBy(a => a.Role == "writer" ? 0 : 1)];
        var series = BookRecords.TrimPeriod(BookRecords.Clean(First("series")));
        var title = BookRecords.TrimPeriod(BookRecords.Clean(First("title")));
        var number = series is null ? null : BookRecords.VolumeNumber(First("position"));
        if (title is not null && number is not null && string.Equals(title, series, StringComparison.OrdinalIgnoreCase))
        {
            title = series + " " + number;
        }
        return new BookRecord
        {
            Source = LookupSources.Kb,
            Title = title,
            Series = series,
            Number = number,
            Publisher = publisher,
            ReleaseDate = BookRecords.ParseDate(First("year")) ?? BookRecords.ParseDate(First("issued")) ?? imprintYear,
            Summary = BookRecords.Clean(First("description"), BookRecords.MaxSummary),
            Language = BookRecords.Language(First("language")),
            Authors = authors,
            Url = Link(book),
        };
    }

    /// <summary>"Antwerpen : Standaard. 2019" or "Baarn : Fontein, 1980" → ("Standaard", 2019-01-01)</summary>
    internal static (string? Publisher, DateOnly? Year) Imprint(string? label)
    {
        if (BookRecords.Clean(label) is not { } text)
        {
            return (null, null);
        }
        var colon = text.IndexOf(" : ", StringComparison.Ordinal);
        var rest = colon >= 0 ? text[(colon + 3)..] : text;
        var year = BookRecords.ParseDate(rest);
        // the publisher ends where the year part starts (". 2019", ", 2019", " [2019]")
        var end = rest.Length;
        for (var i = 0; i + 4 <= rest.Length; i++)
        {
            if (char.IsAsciiDigit(rest[i]) && (i == 0 || !char.IsAsciiDigit(rest[i - 1])) && rest[i..].Take(4).All(char.IsAsciiDigit))
            {
                end = i;
                break;
            }
        }
        var head = rest[..end].TrimEnd();
        if (head == "c" || head.EndsWith(" c", StringComparison.Ordinal) || head.EndsWith(",c", StringComparison.Ordinal))
        {
            // "Standaard, c2019"
            head = head[..^1];
        }
        var publisher = BookRecords.Clean(head.TrimEnd(' ', '.', ',', '[', '('));
        return (BookRecords.TrimPeriod(publisher), year);
    }

    /// <summary>The statement of responsibility of a label ("Title / scenario X ; tekeningen Y" → "scenario X ; tekeningen Y"), or null</summary>
    private static string? Statement(string? label)
    {
        var slash = label?.IndexOf(" / ", StringComparison.Ordinal) ?? -1;
        return slash < 0 ? null : label![(slash + 3)..];
    }

    /// <summary>The words that name a role in a statement of responsibility (Dutch, French, English, German), by the start of a word; the first match wins ("inkleuring" is colouring, not ink)</summary>
    private static readonly (string Word, string Role)[] RoleWords =
    [
        ("scenario", "writer"), ("scénario", "writer"), ("tekst", "writer"), ("verhaal", "writer"), ("geschreven", "writer"),
        ("script", "writer"), ("story", "writer"), ("written", "writer"), ("text", "writer"), ("texte", "writer"),
        ("tekening", "penciller"), ("getekend", "penciller"), ("illustratie", "penciller"), ("dessin", "penciller"),
        ("art", "penciller"), ("drawing", "penciller"), ("drawn", "penciller"), ("illustrat", "penciller"), ("zeichnung", "penciller"),
        ("inkleuring", "colorist"), ("ingekleurd", "colorist"), ("kleur", "colorist"), ("couleur", "colorist"), ("colo", "colorist"),
        ("inkt", "inker"), ("encrage", "inker"), ("ink", "inker"),
        ("belettering", "letterer"), ("lettering", "letterer"), ("lettrage", "letterer"),
        ("vertaling", "translator"), ("vertaald", "translator"), ("traduction", "translator"), ("tradu", "translator"),
        ("translat", "translator"), ("übersetz", "translator"),
        ("omslag", "cover"), ("couverture", "cover"), ("cover", "cover"),
    ];

    /// <summary>
    /// The roles the statement gives <paramref name="person"/> ("Nolane, R.D." or "Maza"): the role words of the part (between
    /// " ; ") that names the person's surname, before that name ("scenario en tekeningen Willy Vandersteen" → writer, penciller)
    /// </summary>
    internal static List<string> Roles(string? statement, string person)
    {
        var roles = new List<string>();
        var comma = person.IndexOf(", ", StringComparison.Ordinal);
        var surname = (comma > 0 ? person[..comma] : person).Trim();
        if (statement is null || surname.Length < 2)
        {
            return roles;
        }
        foreach (var part in statement.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var at = WordIndex(part, surname);
            if (at < 0)
            {
                continue;
            }
            var words = part[..at].Split([' ', ',', ':', '[', ']', '(', ')', '/', '.'], StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < words.Length; i++)
            {
                if (i > 0 && char.IsUpper(words[i][0]))
                {
                    // a first name ("Arthur"), not a role word: those are written in lower case after the part's first word
                    continue;
                }
                var lower = words[i].ToLowerInvariant();
                if (RoleWords.FirstOrDefault(r => lower.StartsWith(r.Word, StringComparison.Ordinal)).Role is { } role && !roles.Contains(role))
                {
                    roles.Add(role);
                }
            }
            if (roles.Count > 0)
            {
                break;
            }
        }
        return roles;
    }

    /// <summary>Where <paramref name="name"/> stands in <paramref name="text"/> as whole words (case ignored), or -1</summary>
    private static int WordIndex(string text, string name)
    {
        for (var at = text.IndexOf(name, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(name, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            var end = at + name.Length;
            if ((at == 0 || !char.IsLetter(text[at - 1])) && (end == text.Length || !char.IsLetter(text[end])))
            {
                return at;
            }
        }
        return -1;
    }

    /// <summary>"Vandersteen, Willy (1913-1990)" → "Vandersteen, Willy"</summary>
    private static string WithoutDates(string label)
    {
        var open = label.LastIndexOf(" (", StringComparison.Ordinal);
        return open > 0 && label.EndsWith(')') ? label[..open] : label;
    }

    private static string? Link(string? uri) =>
        uri is not null && Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && parsed.Host == "data.bibliotheken.nl"
            ? "https://data.bibliotheken.nl" + parsed.AbsolutePath
            : null;

    private static string? Value(JsonElement row, string name) =>
        row.TryGetProperty(name, out var cell) && cell.ValueKind == JsonValueKind.Object && cell.TryGetProperty("value", out var value)
        && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
