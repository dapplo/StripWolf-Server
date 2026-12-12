using System.Text.Json;
using StripWolf.Server.Core.Metadata;

namespace StripWolf.Server.Core.Lookup;

/// <summary>
/// Reads the answer of the Open Library Books API (<c>/api/books?bibkeys=ISBN:…&amp;jscmd=data&amp;format=json</c>) into a
/// <see cref="BookRecord"/>: <c>title</c> (+ <c>subtitle</c> is ignored), <c>authors[].name</c> (as writers: the API has no roles),
/// <c>publishers[0].name</c>, <c>publish_date</c>, <c>notes</c> or <c>excerpts[0].text</c> as the summary, <c>url</c>.
/// Parsed with <see cref="JsonDocument"/> (no reflection).
/// </summary>
public static class OpenLibraryParser
{
    /// <summary>The record of <paramref name="isbn"/>, or null when the answer has none. Throws <see cref="JsonException"/> on malformed JSON.</summary>
    public static BookRecord? Parse(Stream json, string isbn)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        JsonElement book = default;
        var found = false;
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Object)
            {
                book = property.Value;
                found = true;
                if (property.Name == "ISBN:" + isbn)
                {
                    break;
                }
            }
        }
        if (!found)
        {
            return null;
        }
        var authors = new List<BookRecordAuthor>();
        if (book.TryGetProperty("authors", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var author in list.EnumerateArray())
            {
                if (authors.Count < BookRecords.MaxAuthors && BookRecords.Clean(Str(author, "name")) is { } name)
                {
                    authors.Add(new BookRecordAuthor(name, "writer"));
                }
            }
        }
        string? publisher = null;
        if (book.TryGetProperty("publishers", out var publishers) && publishers.ValueKind == JsonValueKind.Array)
        {
            publisher = publishers.EnumerateArray().Select(p => BookRecords.Clean(p.ValueKind == JsonValueKind.String ? p.GetString() : Str(p, "name")))
                .FirstOrDefault(p => p is not null);
        }
        var summary = BookRecords.PlainText(StrOrValue(book, "notes"));
        if (summary is null && book.TryGetProperty("excerpts", out var excerpts) && excerpts.ValueKind == JsonValueKind.Array)
        {
            summary = excerpts.EnumerateArray().Select(e => BookRecords.PlainText(Str(e, "text"))).FirstOrDefault(s => s is not null);
        }
        var url = Str(book, "url");
        return new BookRecord
        {
            Source = LookupSources.OpenLibrary,
            Title = BookRecords.Clean(Str(book, "title")),
            Publisher = publisher,
            ReleaseDate = BookRecords.ParseDate(Str(book, "publish_date")),
            Summary = summary,
            Authors = authors,
            Url = url is not null && url.StartsWith("https://openlibrary.org/", StringComparison.Ordinal) ? url : null,
        };
    }

    internal static string? Str(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>A string, or the <c>value</c> of an object (Open Library's text type: <c>{"type": "/type/text", "value": "…"}</c>)</summary>
    private static string? StrOrValue(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
        {
            return null;
        }
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Object => Str(value, "value"),
            _ => null,
        };
    }
}

/// <summary>
/// Reads the answer of the Google Books volumes API (<c>/books/v1/volumes?q=isbn:…</c>) into a <see cref="BookRecord"/>: the first
/// item whose <c>volumeInfo.industryIdentifiers</c> holds the ISBN (the search also returns near matches), its <c>title</c>,
/// <c>authors</c> (as writers), <c>publisher</c>, <c>publishedDate</c>, <c>description</c> (HTML removed), <c>language</c> and
/// <c>canonicalVolumeLink</c>/<c>infoLink</c>.
/// </summary>
public static class GoogleBooksParser
{
    /// <summary>The record of <paramref name="isbn"/>, or null when no item carries it. Throws <see cref="JsonException"/> on malformed JSON.</summary>
    public static BookRecord? Parse(Stream json, string isbn)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        if (!document.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return null;
        }
        foreach (var item in items.EnumerateArray())
        {
            if (!item.TryGetProperty("volumeInfo", out var info) || info.ValueKind != JsonValueKind.Object || !HasIsbn(info, isbn))
            {
                continue;
            }
            var authors = new List<BookRecordAuthor>();
            if (info.TryGetProperty("authors", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var author in list.EnumerateArray())
                {
                    if (authors.Count < BookRecords.MaxAuthors && author.ValueKind == JsonValueKind.String && BookRecords.Clean(author.GetString()) is { } name)
                    {
                        authors.Add(new BookRecordAuthor(name, "writer"));
                    }
                }
            }
            var url = OpenLibraryParser.Str(info, "canonicalVolumeLink") ?? OpenLibraryParser.Str(info, "infoLink");
            if (url is not null && url.StartsWith("http://", StringComparison.Ordinal))
            {
                url = "https://" + url["http://".Length..];
            }
            return new BookRecord
            {
                Source = LookupSources.GoogleBooks,
                Title = BookRecords.Clean(OpenLibraryParser.Str(info, "title")),
                Publisher = BookRecords.Clean(OpenLibraryParser.Str(info, "publisher")),
                ReleaseDate = BookRecords.ParseDate(OpenLibraryParser.Str(info, "publishedDate")),
                Summary = BookRecords.PlainText(OpenLibraryParser.Str(info, "description")),
                Language = BookRecords.Language(OpenLibraryParser.Str(info, "language")),
                Authors = authors,
                Url = url is not null && (url.StartsWith("https://books.google.", StringComparison.Ordinal) || url.StartsWith("https://play.google.", StringComparison.Ordinal))
                    ? url : null,
            };
        }
        return null;
    }

    private static bool HasIsbn(JsonElement info, string isbn)
    {
        if (!info.TryGetProperty("industryIdentifiers", out var ids) || ids.ValueKind != JsonValueKind.Array)
        {
            return false;
        }
        foreach (var id in ids.EnumerateArray())
        {
            if (Isbn.Normalize(OpenLibraryParser.Str(id, "identifier")) == isbn)
            {
                return true;
            }
        }
        return false;
    }
}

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

    /// <summary>
    /// Which catalogue gave each merged value (the same choice as <see cref="Merge"/>), by the field names of the lookup
    /// (<c>title</c>, <c>summary</c>, <c>number</c>, <c>releaseDate</c>, <c>authors</c>, <c>seriesPublisher</c>, <c>seriesLanguage</c>)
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
