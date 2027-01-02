using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using StripWolf.Server.Client.Services;

namespace StripWolf.Server.Client.Logic;

/// <summary>
/// The state of the book search page (<c>/books/search</c>) as it is kept in the URL query, so a search can be bookmarked and shared,
/// and its translation into a Komga search body for <c>POST /api/stripwolf/v1/books/list</c> (the StripWolf book conditions, docs/book-search.md).
/// Every filter is one query parameter; all filters must match (allOf). Invalid values are dropped, never sent.
/// </summary>
public sealed class BookSearchQuery
{
    public enum Kind
    {
        /// <summary>The full-text search (<c>fullTextSearch</c>)</summary>
        FullText,
        /// <summary>A string condition with <c>contains</c></summary>
        Contains,
        /// <summary>A string condition with <c>is</c> (ids and enum values)</summary>
        Is,
        /// <summary><c>yes</c> or <c>no</c>: a boolean condition (<c>isbn</c>: isNotNull/isNull)</summary>
        YesNo,
        /// <summary>
        /// <c>yes</c> or <c>no</c>: the book has an ISBN or an issue UPC, or neither; "identified" as the library statistics count it
        /// </summary>
        Identified,
        /// <summary>A whole-number condition with <c>greaterThan</c> (at least)</summary>
        Min,
        /// <summary>A whole-number condition with <c>lessThan</c> (at most)</summary>
        Max,
        /// <summary>A date condition with <c>isInTheLast</c>: a number of days up to now</summary>
        LastDays,
        /// <summary>A date condition: from the start of this day (yyyy-MM-dd) in the browser's time zone</summary>
        FromDay,
        /// <summary>A date condition: up to the end of this day (yyyy-MM-dd) in the browser's time zone</summary>
        ToDay,
    }

    /// <summary>A filter: its query parameter, how it is translated, the condition field, the allowed values (null: free text) and the unit</summary>
    /// <param name="Expert">Technical: the page shows it only with "Expert filters" on</param>
    public sealed record Filter(string Key, Kind Kind, string Field, IReadOnlyList<string>? Values = null, long Unit = 1, bool Expert = false);

    private static readonly string[] YesNo = ["yes", "no"];

    public const long MiB = 1024 * 1024;

    public static IReadOnlyList<Filter> Filters { get; } =
    [
        new("q", Kind.FullText, ""),
        new("library", Kind.Is, "libraryId"),
        new("added", Kind.LastDays, "createdDate", ["7", "30", "90", "365"]),
        new("addedFrom", Kind.FromDay, "createdDate"),
        new("addedTo", Kind.ToDay, "createdDate"),
        new("title", Kind.Contains, "title"),
        new("file", Kind.Contains, "fileName", Expert: true),
        new("path", Kind.Contains, "filePath", Expert: true),
        new("author", Kind.Contains, "authorName"),
        // one person in any role: the whole name, as the links on the book and series pages give it
        new("person", Kind.Is, "authorName"),
        new("publisher", Kind.Is, "publisher"),
        new("identified", Kind.Identified, "", YesNo, Expert: true),
        new("isbn", Kind.YesNo, "isbn", YesNo, Expert: true),
        new("isbnSource", Kind.Is, "isbnSource", ["COMICINFO", "BARCODE", "OCR", "USER", "MATCHED"], Expert: true),
        new("barcode", Kind.Is, "barcode", ["FOUND", "NONE", "FAILED", "NOT_SCANNED"], Expert: true),
        new("upc", Kind.YesNo, "upc", YesNo, Expert: true),
        new("isbnLookup", Kind.Is, "isbnLookup", ["FILLED", "NOTHING_FILLED", "NONE", "FAILED", "NOT_LOOKED_UP"], Expert: true),
        new("panels", Kind.Is, "panels", ["ACBF", "REVIEWED", "COMPLETE", "DETECTED", "NONE"], Expert: true),
        new("comicInfo", Kind.YesNo, "comicInfo", YesNo, Expert: true),
        new("manga", Kind.YesNo, "manga", YesNo),
        new("bw", Kind.YesNo, "blackAndWhite", YesNo, Expert: true),
        new("format", Kind.Is, "fileFormat", ["CBZ", "CBR", "CB7", "CBT", "PDF", "EPUB", "ACBF"], Expert: true),
        new("status", Kind.Is, "mediaStatus", ["READY", "ERROR", "UNSUPPORTED", "UNKNOWN", "OUTDATED"], Expert: true),
        new("read", Kind.Is, "readStatus", ["UNREAD", "IN_PROGRESS", "READ"]),
        new("solid", Kind.YesNo, "solid", YesNo, Expert: true),
        new("converted", Kind.YesNo, "converted", YesNo, Expert: true),
        new("replaced", Kind.YesNo, "originalReplaced", YesNo, Expert: true),
        new("uploaded", Kind.YesNo, "uploaded", YesNo, Expert: true),
        new("double", Kind.YesNo, "doublePage", YesNo, Expert: true),
        new("deleted", Kind.YesNo, "deleted", YesNo, Expert: true),
        new("pagesMin", Kind.Min, "pageCount", Expert: true),
        new("pagesMax", Kind.Max, "pageCount", Expert: true),
        new("heightMin", Kind.Min, "pageHeight", Expert: true),
        new("heightMax", Kind.Max, "pageHeight", Expert: true),
        new("widthMin", Kind.Min, "pageWidth", Expert: true),
        new("widthMax", Kind.Max, "pageWidth", Expert: true),
        new("sizeMin", Kind.Min, "fileSize", Unit: MiB, Expert: true),
        new("sizeMax", Kind.Max, "fileSize", Unit: MiB, Expert: true),
    ];

    /// <summary>Sort keys shown in the UI and their Komga sort properties (a second property breaks ties)</summary>
    public static readonly (string Key, string Property)[] Sorts =
    [
        ("series", "series"),
        ("title", "metadata.title"),
        ("file", "name"),
        ("pages", "media.pagesCount"),
        ("size", "fileSize"),
        ("added", "createdDate"),
        ("release", "metadata.releaseDate"),
    ];

    private const int MaxLength = 200;
    private const long MaxNumber = 1L << 53;

    private readonly Dictionary<string, string> _values;

    private BookSearchQuery(Dictionary<string, string> values, string sort, bool descending, int page)
    {
        _values = values;
        Sort = sort;
        Descending = descending;
        Page = page;
    }

    public static BookSearchQuery Empty { get; } = new(new Dictionary<string, string>(StringComparer.Ordinal), "series", false, 0);

    public string Sort { get; }

    public bool Descending { get; }

    /// <summary>The page, from 0 (the URL holds it from 1)</summary>
    public int Page { get; }

    /// <summary>The value of a filter, "" when it is not set</summary>
    public string this[string key] => _values.GetValueOrDefault(key, "");

    /// <summary>The number of filters set (the full-text search and the library count too)</summary>
    public int Count => _values.Count;

    /// <summary>Whether a technical filter (<see cref="Filter.Expert"/>) is set</summary>
    public bool HasExpert => Filters.Any(f => f.Expert && _values.ContainsKey(f.Key));

    /// <summary>The Komga sort of <c>POST /api/stripwolf/v1/books/list</c>: the chosen property, then the book order in its series</summary>
    public string KomgaSort
    {
        get
        {
            var property = Sorts.FirstOrDefault(s => s.Key == Sort).Property ?? "series";
            var direction = Descending ? ",desc" : ",asc";
            return property + direction + ";" + (property == "series" ? "metadata.numberSort" + direction : "series,asc");
        }
    }

    /// <summary>Reads a URL query (with or without '?'); unknown parameters and invalid values are ignored</summary>
    public static BookSearchQuery Parse(string? query)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        string sort = "series";
        var descending = false;
        var page = 0;
        foreach (var part in (query ?? "").TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=');
            var key = Unescape(equals < 0 ? part : part[..equals]);
            var value = equals < 0 ? "" : Unescape(part[(equals + 1)..]);
            switch (key)
            {
                case "sort" when Sorts.Any(s => s.Key == value):
                    sort = value;
                    break;
                case "dir":
                    descending = value == "desc";
                    break;
                case "page" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var p) && p is >= 1 and <= 100_000:
                    page = p - 1;
                    break;
                default:
                    if (Filters.FirstOrDefault(f => f.Key == key) is { } filter && Normalize(filter, value) is { } normalized)
                    {
                        values[key] = normalized;
                    }
                    break;
            }
        }
        return new BookSearchQuery(values, sort, descending, page);
    }

    /// <summary>A copy with one filter set (an empty or invalid value removes it); back to the first page</summary>
    public BookSearchQuery With(string key, string? value)
    {
        var values = new Dictionary<string, string>(_values, StringComparer.Ordinal);
        if (Filters.FirstOrDefault(f => f.Key == key) is { } filter && Normalize(filter, value) is { } normalized)
        {
            values[key] = normalized;
        }
        else
        {
            values.Remove(key);
        }
        return new BookSearchQuery(values, Sort, Descending, 0);
    }

    /// <summary>A copy with several filters set at once (presets), on the first page</summary>
    public BookSearchQuery With(params (string Key, string? Value)[] changes)
    {
        var query = this;
        foreach (var (key, value) in changes)
        {
            query = query.With(key, value);
        }
        return query;
    }

    /// <summary>Sorting by a column: the same column again flips the direction</summary>
    public BookSearchQuery SortBy(string key) =>
        Sorts.Any(s => s.Key == key) ? new BookSearchQuery(_values, key, key == Sort && !Descending, 0) : this;

    public BookSearchQuery WithPage(int page) => new(_values, Sort, Descending, Math.Max(0, page));

    /// <summary>A copy without filters (sort kept)</summary>
    public BookSearchQuery Cleared() => new(new Dictionary<string, string>(StringComparer.Ordinal), Sort, Descending, 0);

    /// <summary>The URL query (without '?'): only what differs from the defaults, in a stable order</summary>
    public string ToQueryString()
    {
        var sb = new StringBuilder();
        void Add(string name, string value) => sb.Append(sb.Length == 0 ? "" : "&").Append(name).Append('=').Append(Uri.EscapeDataString(value));
        foreach (var filter in Filters)
        {
            if (_values.TryGetValue(filter.Key, out var value))
            {
                Add(filter.Key, value);
            }
        }
        if (Sort != "series") Add("sort", Sort);
        if (Descending) Add("dir", "desc");
        if (Page > 0) Add("page", (Page + 1).ToString(CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    /// <summary>The search body; deleted books are left out unless the <c>deleted</c> filter asks for them</summary>
    public string ToJson()
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteStartObject("condition");
            w.WriteStartArray("allOf");
            if (!_values.ContainsKey("deleted"))
            {
                Leaf(w, "deleted", "isFalse");
            }
            foreach (var filter in Filters)
            {
                if (!_values.TryGetValue(filter.Key, out var value))
                {
                    continue;
                }
                switch (filter.Kind)
                {
                    case Kind.Contains:
                        Leaf(w, filter.Field, "contains", value);
                        break;
                    case Kind.Is:
                        Leaf(w, filter.Field, "is", value);
                        break;
                    case Kind.YesNo when filter.Field is "isbn" or "upc":
                        Leaf(w, filter.Field, value == "yes" ? "isNotNull" : "isNull");
                        break;
                    case Kind.YesNo:
                        Leaf(w, filter.Field, value == "yes" ? "isTrue" : "isFalse");
                        break;
                    case Kind.Identified when value == "yes":
                        w.WriteStartObject();
                        w.WriteStartArray("anyOf");
                        Leaf(w, "isbn", "isNotNull");
                        Leaf(w, "upc", "isNotNull");
                        w.WriteEndArray();
                        w.WriteEndObject();
                        break;
                    case Kind.Identified:
                        Leaf(w, "isbn", "isNull");
                        Leaf(w, "upc", "isNull");
                        break;
                    case Kind.LastDays:
                        DateLeaf(w, filter.Field, "isInTheLast", "duration", $"P{value}D");
                        break;
                    case Kind.FromDay:
                        DateLeaf(w, filter.Field, "after", "dateTime", StartOfDay(ParseDay(value)!.Value));
                        break;
                    case Kind.ToDay:
                        // the whole day counts: before the start of the next one
                        DateLeaf(w, filter.Field, "before", "dateTime", StartOfDay(ParseDay(value)!.Value.AddDays(1)));
                        break;
                    case Kind.Min or Kind.Max:
                        var number = (long)Math.Min(MaxNumber, Math.Floor(double.Parse(value, CultureInfo.InvariantCulture) * filter.Unit));
                        w.WriteStartObject();
                        w.WriteStartObject(filter.Field);
                        w.WriteString("operator", filter.Kind == Kind.Min ? "greaterThan" : "lessThan");
                        w.WriteNumber("value", number);
                        w.WriteEndObject();
                        w.WriteEndObject();
                        break;
                }
            }
            w.WriteEndArray();
            w.WriteEndObject();
            if (_values.TryGetValue("q", out var text))
            {
                w.WriteString("fullTextSearch", text);
            }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void Leaf(Utf8JsonWriter w, string field, string op, string? value = null)
    {
        w.WriteStartObject();
        w.WriteStartObject(field);
        w.WriteString("operator", op);
        if (value is not null)
        {
            w.WriteString("value", value);
        }
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static void DateLeaf(Utf8JsonWriter w, string field, string op, string property, string value)
    {
        w.WriteStartObject();
        w.WriteStartObject(field);
        w.WriteString("operator", op);
        w.WriteString(property, value);
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static string StartOfDay(DateOnly day) => LocalTime.StartOfDayUtc(day).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    // a date input also reports half-typed years (0002-01-01): not a day to search for
    private static DateOnly? ParseDay(string value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day.Year is >= 1900 and <= 9000 ? day : null;

    private static string? Normalize(Filter filter, string? value)
    {
        value = value?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length > MaxLength)
        {
            return null;
        }
        switch (filter.Kind)
        {
            case Kind.FromDay or Kind.ToDay:
                return ParseDay(value) is null ? null : value;
            case Kind.Min or Kind.Max:
                // whole numbers; file sizes in MiB may have decimals (0.5)
                var styles = filter.Unit == 1 ? NumberStyles.None : NumberStyles.AllowDecimalPoint;
                return double.TryParse(value.Replace(',', '.'), styles, CultureInfo.InvariantCulture, out var number) && number >= 0 && number * filter.Unit <= MaxNumber
                    ? number.ToString(CultureInfo.InvariantCulture)
                    : null;
            default:
                if (filter.Values is { } allowed)
                {
                    return allowed.FirstOrDefault(v => string.Equals(v, value, StringComparison.OrdinalIgnoreCase));
                }
                return value;
        }
    }

    private static string Unescape(string text)
    {
        try
        {
            return Uri.UnescapeDataString(text.Replace('+', ' '));
        }
        catch (UriFormatException)
        {
            return "";
        }
    }
}
