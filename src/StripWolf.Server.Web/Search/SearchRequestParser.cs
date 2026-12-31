using System.Globalization;
using System.Text.Json;


namespace StripWolf.Server.Web.Search;

/// <summary>A search body that is not valid; the message says what and where (the host answers 400)</summary>
public sealed class SearchRequestException(string message) : Exception(message);

/// <summary>
/// Parses Komga's search bodies (<c>{"condition": {...}, "fullTextSearch": "..."}</c>) into a <see cref="SearchRequest"/>.
/// Hand-written over <see cref="JsonElement"/> (AOT-safe, no polymorphic deserialization). The input is untrusted:
/// nesting depth, number of nodes and string lengths are bounded, unknown conditions and operators are errors.
/// Like Komga (Jackson with case-insensitive properties/values and FAIL_ON_UNKNOWN_PROPERTIES off), property names and
/// operator/enum values are matched case-insensitively and unknown properties of the body and of operator objects are ignored.
/// </summary>
public static class SearchRequestParser
{
    /// <summary>Maximum nesting of allOf/anyOf</summary>
    public const int MaxDepth = 12;

    /// <summary>Maximum number of conditions (leaves and groups) in one request</summary>
    public const int MaxNodes = 1000;

    /// <summary>Maximum length of a string value</summary>
    public const int MaxStringLength = 1024;

    /// <summary>Maximum length of <c>fullTextSearch</c></summary>
    public const int MaxFullTextLength = 512;

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        // two JSON levels per condition level, plus the body and operator objects
        MaxDepth = MaxDepth * 2 + 8,
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
    };

    private enum Family
    {
        IdEquality,
        StringEquality,
        EnumEquality,
        NullableEquality,
        StringOp,
        Boolean,
        Date,
        Float,
        NullableInt,
        Author,
        NotableEntity,
        Poster,
        PageType,
        NullableStringOp,
        WholeNumber,
        Timestamp,
    }

    /// <param name="Extension">A StripWolf condition, refused by the Komga API (as Komga refuses any unknown condition)</param>
    /// <param name="KomgaBook">The condition applies to books in Komga (Komga's publisher and language are series only)</param>
    private sealed record FieldSpec(SearchField Field, Family Family, bool Series, bool Book, string[]? EnumValues = null, bool Extension = false, bool KomgaBook = true);

    private static readonly FieldSpec[] Specs =
    [
        new(SearchField.LibraryId, Family.IdEquality, true, true),
        new(SearchField.CollectionId, Family.IdEquality, true, false),
        new(SearchField.ReadListId, Family.IdEquality, false, true),
        new(SearchField.SeriesId, Family.IdEquality, false, true),
        new(SearchField.Deleted, Family.Boolean, true, true),
        new(SearchField.Complete, Family.Boolean, true, false),
        new(SearchField.OneShot, Family.Boolean, true, true),
        new(SearchField.Title, Family.StringOp, true, true),
        new(SearchField.TitleSort, Family.StringOp, true, false),
        new(SearchField.ReleaseDate, Family.Date, true, true),
        new(SearchField.NumberSort, Family.Float, false, true),
        new(SearchField.Tag, Family.NullableEquality, true, true),
        new(SearchField.SharingLabel, Family.NullableEquality, true, false),
        new(SearchField.Publisher, Family.StringEquality, true, true, KomgaBook: false),
        new(SearchField.Language, Family.StringEquality, true, true, KomgaBook: false),
        new(SearchField.Genre, Family.NullableEquality, true, false),
        new(SearchField.AgeRating, Family.NullableInt, true, false),
        new(SearchField.ReadStatus, Family.EnumEquality, true, true, ["UNREAD", "READ", "IN_PROGRESS"]),
        new(SearchField.MediaStatus, Family.EnumEquality, false, true, ["UNKNOWN", "ERROR", "READY", "UNSUPPORTED", "OUTDATED"]),
        new(SearchField.SeriesStatus, Family.EnumEquality, true, false, ["ENDED", "ONGOING", "ABANDONED", "HIATUS"]),
        new(SearchField.MediaProfile, Family.EnumEquality, false, true, ["DIVINA", "PDF", "EPUB"]),
        new(SearchField.Author, Family.Author, true, true),
        new(SearchField.NotableEntity, Family.NotableEntity, true, true),
        new(SearchField.Poster, Family.Poster, false, true),
        // StripWolf extensions (books only); Komga answers 400 for them, as for any unknown condition
        new(SearchField.Character, Family.NullableEquality, false, true, Extension: true),
        new(SearchField.Team, Family.NullableEquality, false, true, Extension: true),
        new(SearchField.Location, Family.NullableEquality, false, true, Extension: true),
        new(SearchField.PageType, Family.PageType, false, true, Extension: true),
        new(SearchField.FileName, Family.StringOp, false, true, Extension: true),
        new(SearchField.FilePath, Family.StringOp, false, true, Extension: true),
        new(SearchField.AuthorName, Family.StringOp, false, true, Extension: true),
        new(SearchField.ComicInfo, Family.Boolean, false, true, Extension: true),
        new(SearchField.Isbn, Family.NullableStringOp, false, true, Extension: true),
        new(SearchField.IsbnSource, Family.EnumEquality, false, true, [.. BookSearchValues.IsbnSources], Extension: true),
        new(SearchField.Barcode, Family.EnumEquality, false, true, [.. BookSearchValues.BarcodeResults], Extension: true),
        new(SearchField.Upc, Family.NullableStringOp, false, true, Extension: true),
        new(SearchField.IsbnLookup, Family.EnumEquality, false, true, [.. BookSearchValues.IsbnLookupResults], Extension: true),
        new(SearchField.Panels, Family.EnumEquality, false, true, [.. BookSearchValues.PanelStates], Extension: true),
        new(SearchField.CreatedDate, Family.Timestamp, false, true, Extension: true),
        new(SearchField.PageCount, Family.WholeNumber, false, true, Extension: true),
        new(SearchField.PageWidth, Family.WholeNumber, false, true, Extension: true),
        new(SearchField.PageHeight, Family.WholeNumber, false, true, Extension: true),
        new(SearchField.FileSize, Family.WholeNumber, false, true, Extension: true),
        new(SearchField.FileFormat, Family.EnumEquality, false, true, [.. BookSearchValues.FileFormats], Extension: true),
        new(SearchField.Manga, Family.Boolean, false, true, Extension: true),
        new(SearchField.BlackAndWhite, Family.Boolean, false, true, Extension: true),
        new(SearchField.Solid, Family.Boolean, false, true, Extension: true),
        new(SearchField.Converted, Family.Boolean, false, true, Extension: true),
        new(SearchField.OriginalReplaced, Family.Boolean, false, true, Extension: true),
        new(SearchField.Uploaded, Family.Boolean, false, true, Extension: true),
        new(SearchField.DoublePage, Family.Boolean, false, true, Extension: true),
        // StripWolf extension for series and books: the API resolves the shelf with the caller's visible shelves
        new(SearchField.ShelfId, Family.IdEquality, true, true, Extension: true),
        new(SearchField.Folder, Family.StringEquality, true, false, Extension: true),
    ];

    private static readonly string[] PosterTypes = ["GENERATED", "SIDECAR", "USER_UPLOADED"];

    /// <summary>Parses a UTF-8 JSON body; an empty body means "no condition"</summary>
    /// <exception cref="SearchRequestException">The body is not a valid search request</exception>
    public static SearchRequest Parse(ReadOnlyMemory<byte> utf8Json, SearchTarget target, bool komgaOnly = false)
    {
        if (IsBlank(utf8Json.Span))
        {
            return SearchRequest.Empty;
        }
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(utf8Json, DocumentOptions);
        }
        catch (JsonException e)
        {
            throw new SearchRequestException("Malformed JSON: " + e.Message);
        }
        using (document)
        {
            return Parse(document.RootElement, target, komgaOnly);
        }
    }

    /// <summary>Parses a body that is already a <see cref="JsonElement"/></summary>
    /// <exception cref="SearchRequestException">The body is not a valid search request</exception>
    /// <param name="komgaOnly">Only Komga's conditions (the Komga API): the StripWolf extensions are a 400</param>
    public static SearchRequest Parse(JsonElement root, SearchTarget target, bool komgaOnly = false)
    {
        if (root.ValueKind == JsonValueKind.Null || root.ValueKind == JsonValueKind.Undefined)
        {
            return SearchRequest.Empty;
        }
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new SearchRequestException("The search body must be a JSON object");
        }

        var state = new State(target, komgaOnly);
        SearchCondition? condition = null;
        string? fullText = null;
        foreach (var property in root.EnumerateObject())
        {
            if (Is(property.Name, "condition"))
            {
                condition = property.Value.ValueKind == JsonValueKind.Null ? null : ParseCondition(property.Value, "$.condition", 1, state);
            }
            else if (Is(property.Name, "fullTextSearch"))
            {
                fullText = property.Value.ValueKind switch
                {
                    JsonValueKind.Null => null,
                    JsonValueKind.String => property.Value.GetString(),
                    _ => throw new SearchRequestException("$.fullTextSearch must be a string"),
                };
                if (fullText is { Length: > MaxFullTextLength })
                {
                    throw new SearchRequestException($"$.fullTextSearch is longer than {MaxFullTextLength} characters");
                }
            }
            // other properties are ignored, as Komga does
        }
        return new SearchRequest(condition, string.IsNullOrWhiteSpace(fullText) ? null : fullText);
    }

    private sealed class State(SearchTarget target, bool komgaOnly)
    {
        public SearchTarget Target { get; } = target;

        public bool KomgaOnly { get; } = komgaOnly;
        public int Nodes { get; set; }
    }

    private static SearchCondition ParseCondition(JsonElement element, string path, int depth, State state)
    {
        if (++state.Nodes > MaxNodes)
        {
            throw new SearchRequestException($"The condition has more than {MaxNodes} nodes");
        }
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new SearchRequestException($"{path} must be an object");
        }

        JsonProperty? single = null;
        foreach (var property in element.EnumerateObject())
        {
            if (single is not null)
            {
                throw new SearchRequestException($"{path} must have exactly one property (found '{single.Value.Name}' and '{property.Name}')");
            }
            single = property;
        }
        if (single is not { } prop)
        {
            throw new SearchRequestException($"{path} is an empty condition");
        }

        var name = prop.Name;
        var propertyPath = path + "." + name;
        if (Is(name, "allOf") || Is(name, "anyOf"))
        {
            if (depth > MaxDepth)
            {
                throw new SearchRequestException($"{path} is nested deeper than {MaxDepth} levels");
            }
            if (prop.Value.ValueKind != JsonValueKind.Array)
            {
                throw new SearchRequestException($"{propertyPath} must be an array");
            }
            var children = new List<SearchCondition>(prop.Value.GetArrayLength());
            var index = 0;
            foreach (var child in prop.Value.EnumerateArray())
            {
                children.Add(ParseCondition(child, $"{propertyPath}[{index++}]", depth + 1, state));
            }
            return Is(name, "allOf") ? new AllOfCondition(children) : new AnyOfCondition(children);
        }

        var spec = FindSpec(name) ?? throw new SearchRequestException($"Unknown condition '{name}' at {path}");
        if ((state.Target == SearchTarget.Series && !spec.Series) || (state.Target == SearchTarget.Book && !spec.Book)
            || (state.KomgaOnly && (spec.Extension || (state.Target == SearchTarget.Book && !spec.KomgaBook))))
        {
            throw new SearchRequestException($"Condition '{SearchFields.JsonName(spec.Field)}' at {path} is not supported for {(state.Target == SearchTarget.Series ? "series" : "books")}");
        }
        return ParseLeaf(spec, prop.Value, propertyPath);
    }

    private static SearchCondition ParseLeaf(FieldSpec spec, JsonElement element, string path)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new SearchRequestException($"{path} must be an operator object like {{\"operator\":\"is\",\"value\":...}}");
        }
        var opName = GetProperty(element, "operator") is { ValueKind: JsonValueKind.String } opElement
            ? opElement.GetString()!
            : throw new SearchRequestException($"{path}.operator is missing");
        if (!SearchFields.TryParseOperator(opName, out var op))
        {
            throw new SearchRequestException($"Unknown operator '{Truncate(opName)}' at {path}");
        }

        var field = spec.Field;
        switch (spec.Family)
        {
            case Family.IdEquality:
            case Family.StringEquality:
                RequireOperator(op, path, SearchOperator.Is, SearchOperator.IsNot);
                return new StringCondition(field, op, GetString(element, "value", path));

            case Family.EnumEquality:
            {
                RequireOperator(op, path, SearchOperator.Is, SearchOperator.IsNot);
                var value = GetString(element, "value", path).ToUpperInvariant();
                if (Array.IndexOf(spec.EnumValues!, value) < 0)
                {
                    throw new SearchRequestException($"{path}.value must be one of {string.Join(", ", spec.EnumValues!)}");
                }
                return new StringCondition(field, op, value);
            }

            case Family.NullableEquality:
                RequireOperator(op, path, SearchOperator.Is, SearchOperator.IsNot, SearchOperator.IsNull, SearchOperator.IsNotNull);
                return new StringCondition(field, op, op is SearchOperator.IsNull or SearchOperator.IsNotNull ? null : GetString(element, "value", path));

            case Family.StringOp:
                RequireOperator(op, path, SearchOperator.Is, SearchOperator.IsNot, SearchOperator.Contains, SearchOperator.DoesNotContain,
                    SearchOperator.BeginsWith, SearchOperator.DoesNotBeginWith, SearchOperator.EndsWith, SearchOperator.DoesNotEndWith);
                return new StringCondition(field, op, GetString(element, "value", path));

            case Family.NullableStringOp:
                RequireOperator(op, path, SearchOperator.Is, SearchOperator.IsNot, SearchOperator.Contains, SearchOperator.DoesNotContain,
                    SearchOperator.BeginsWith, SearchOperator.DoesNotBeginWith, SearchOperator.EndsWith, SearchOperator.DoesNotEndWith,
                    SearchOperator.IsNull, SearchOperator.IsNotNull);
                return new StringCondition(field, op, op is SearchOperator.IsNull or SearchOperator.IsNotNull ? null : GetString(element, "value", path));

            case Family.WholeNumber:
                RequireOperator(op, path, SearchOperator.Is, SearchOperator.IsNot, SearchOperator.GreaterThan, SearchOperator.LessThan);
                return new NumericCondition(field, op, GetWholeNumber(element, path));

            case Family.Boolean:
                RequireOperator(op, path, SearchOperator.IsTrue, SearchOperator.IsFalse);
                return new BooleanCondition(field, op == SearchOperator.IsTrue);

            case Family.Date or Family.Timestamp:
                if (spec.Family == Family.Timestamp)
                {
                    // always set, so there is no isNull
                    RequireOperator(op, path, SearchOperator.Before, SearchOperator.After, SearchOperator.IsInTheLast, SearchOperator.IsNotInTheLast);
                }
                else
                {
                    RequireOperator(op, path, SearchOperator.Before, SearchOperator.After, SearchOperator.IsInTheLast, SearchOperator.IsNotInTheLast,
                        SearchOperator.IsNull, SearchOperator.IsNotNull);
                }
                return op switch
                {
                    SearchOperator.Before or SearchOperator.After => new DateCondition(field, op, GetDateTime(element, path), null),
                    SearchOperator.IsInTheLast or SearchOperator.IsNotInTheLast => new DateCondition(field, op, null, GetDuration(element, path)),
                    _ => new DateCondition(field, op, null, null),
                };

            case Family.Float:
                RequireOperator(op, path, SearchOperator.Is, SearchOperator.IsNot, SearchOperator.GreaterThan, SearchOperator.LessThan);
                return new NumericCondition(field, op, GetNumber(element, path, integer: false));

            case Family.NullableInt:
                RequireOperator(op, path, SearchOperator.Is, SearchOperator.IsNot, SearchOperator.GreaterThan, SearchOperator.LessThan,
                    SearchOperator.IsNull, SearchOperator.IsNotNull);
                return new NumericCondition(field, op, op is SearchOperator.IsNull or SearchOperator.IsNotNull ? null : GetNumber(element, path, integer: true));

            case Family.Author:
            {
                RequireOperator(op, path, SearchOperator.Is, SearchOperator.IsNot);
                var value = GetObject(element, path);
                return new AuthorCondition(op, GetOptionalString(value, "name", path + ".value"), GetOptionalString(value, "role", path + ".value"));
            }

            case Family.NotableEntity:
            {
                RequireOperator(op, path, SearchOperator.Is, SearchOperator.IsNot);
                var value = GetObject(element, path);
                return new NotableEntityCondition(op, GetOptionalString(value, "name", path + ".value"), GetOptionalString(value, "kind", path + ".value"));
            }

            case Family.Poster:
            {
                RequireOperator(op, path, SearchOperator.Is, SearchOperator.IsNot);
                var value = GetObject(element, path);
                var type = GetOptionalString(value, "type", path + ".value")?.ToUpperInvariant();
                if (type is not null && Array.IndexOf(PosterTypes, type) < 0)
                {
                    throw new SearchRequestException($"{path}.value.type must be one of {string.Join(", ", PosterTypes)}");
                }
                bool? selected = GetProperty(value, "selected") switch
                {
                    null or { ValueKind: JsonValueKind.Null } => null,
                    { ValueKind: JsonValueKind.True } => true,
                    { ValueKind: JsonValueKind.False } => false,
                    _ => throw new SearchRequestException($"{path}.value.selected must be a boolean"),
                };
                return new PosterCondition(op, type, selected);
            }

            case Family.PageType:
            {
                RequireOperator(op, path, SearchOperator.Is, SearchOperator.IsNot);
                var value = PageTypeNames.Canonical(GetString(element, "value", path))
                    ?? throw new SearchRequestException($"{path}.value must be one of {string.Join(", ", PageTypeNames.All)}");
                return new StringCondition(field, op, value);
            }

            default:
                throw new SearchRequestException($"Unsupported condition at {path}");
        }
    }

    private static FieldSpec? FindSpec(string name)
    {
        foreach (var spec in Specs)
        {
            if (Is(name, SearchFields.JsonName(spec.Field)))
            {
                return spec;
            }
        }
        return null;
    }

    private static void RequireOperator(SearchOperator op, string path, params SearchOperator[] allowed)
    {
        if (Array.IndexOf(allowed, op) < 0)
        {
            var names = new string[allowed.Length];
            for (var i = 0; i < allowed.Length; i++)
            {
                names[i] = SearchFields.JsonName(allowed[i]);
            }
            throw new SearchRequestException($"Operator '{SearchFields.JsonName(op)}' is not valid at {path} (expected {string.Join(", ", names)})");
        }
    }

    private static JsonElement? GetProperty(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (Is(property.Name, name))
            {
                return property.Value;
            }
        }
        return null;
    }

    private static string GetString(JsonElement element, string name, string path)
    {
        if (GetProperty(element, name) is not { ValueKind: JsonValueKind.String } value)
        {
            throw new SearchRequestException($"{path}.{name} must be a string");
        }
        var text = value.GetString()!;
        if (text.Length > MaxStringLength)
        {
            throw new SearchRequestException($"{path}.{name} is longer than {MaxStringLength} characters");
        }
        return text;
    }

    private static string? GetOptionalString(JsonElement element, string name, string path)
    {
        return GetProperty(element, name) switch
        {
            null or { ValueKind: JsonValueKind.Null } => null,
            { ValueKind: JsonValueKind.String } => GetString(element, name, path),
            _ => throw new SearchRequestException($"{path}.{name} must be a string"),
        };
    }

    private static JsonElement GetObject(JsonElement element, string path)
    {
        return GetProperty(element, "value") is { ValueKind: JsonValueKind.Object } value
            ? value
            : throw new SearchRequestException($"{path}.value must be an object");
    }

    private static double GetNumber(JsonElement element, string path, bool integer)
    {
        if (GetProperty(element, "value") is not { ValueKind: JsonValueKind.Number } value)
        {
            throw new SearchRequestException($"{path}.value must be a number");
        }
        if (integer)
        {
            return value.TryGetInt32(out var i) ? i : throw new SearchRequestException($"{path}.value must be an integer");
        }
        var d = value.GetDouble();
        return double.IsFinite(d) && Math.Abs(d) <= float.MaxValue ? d : throw new SearchRequestException($"{path}.value is out of range");
    }

    // a non-negative whole number up to 2^53 (exact as a double): page counts, pixel sizes, file sizes in bytes
    private static double GetWholeNumber(JsonElement element, string path)
    {
        if (GetProperty(element, "value") is not { ValueKind: JsonValueKind.Number } value || !value.TryGetInt64(out var number))
        {
            throw new SearchRequestException($"{path}.value must be a whole number");
        }
        return number is >= 0 and <= 1L << 53 ? number : throw new SearchRequestException($"{path}.value is out of range");
    }

    private static DateTimeOffset GetDateTime(JsonElement element, string path)
    {
        if (GetProperty(element, "dateTime") is not { ValueKind: JsonValueKind.String } value
            || !DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var result))
        {
            throw new SearchRequestException($"{path}.dateTime must be an ISO-8601 date-time");
        }
        return result;
    }

    private static TimeSpan GetDuration(JsonElement element, string path)
    {
        var value = GetProperty(element, "duration");
        if (value is { ValueKind: JsonValueKind.Number } number && number.TryGetDouble(out var seconds) && seconds >= 0 && seconds < TimeSpan.MaxValue.TotalSeconds / 2)
        {
            // Jackson reads a number as seconds
            return TimeSpan.FromSeconds(seconds);
        }
        if (value is { ValueKind: JsonValueKind.String } text && TryParseIsoDuration(text.GetString()!, out var duration))
        {
            return duration;
        }
        throw new SearchRequestException($"{path}.duration must be an ISO-8601 duration such as P30D or PT12H");
    }

    /// <summary>Parses a Java <c>Duration</c> string: <c>[-]PnDTnHnMn.nS</c> (days, hours, minutes, seconds; case-insensitive)</summary>
    public static bool TryParseIsoDuration(string text, out TimeSpan duration)
    {
        duration = default;
        if (text.Length is 0 or > 64)
        {
            return false;
        }
        var s = text.ToUpperInvariant();
        var negative = false;
        var i = 0;
        if (s[i] is '-' or '+')
        {
            negative = s[i] == '-';
            i++;
        }
        if (i >= s.Length || s[i] != 'P')
        {
            return false;
        }
        i++;
        var inTime = false;
        var any = false;
        double total = 0;
        while (i < s.Length)
        {
            if (s[i] == 'T')
            {
                if (inTime)
                {
                    return false;
                }
                inTime = true;
                i++;
                continue;
            }
            var start = i;
            if (i < s.Length && s[i] is '-' or '+')
            {
                i++;
            }
            while (i < s.Length && (char.IsAsciiDigit(s[i]) || s[i] == '.'))
            {
                i++;
            }
            if (i == start || i >= s.Length
                || !double.TryParse(s.AsSpan(start, i - start), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
            {
                return false;
            }
            var unit = s[i++];
            switch (unit)
            {
                case 'D' when !inTime: total += number * 86400; break;
                case 'H' when inTime: total += number * 3600; break;
                case 'M' when inTime: total += number * 60; break;
                case 'S' when inTime: total += number; break;
                default: return false;
            }
            any = true;
        }
        if (!any || double.IsNaN(total) || Math.Abs(total) > TimeSpan.MaxValue.TotalSeconds / 2)
        {
            return false;
        }
        duration = TimeSpan.FromSeconds(negative ? -total : total);
        return true;
    }

    private static bool Is(string name, string expected) => string.Equals(name, expected, StringComparison.OrdinalIgnoreCase);

    private static string Truncate(string value) => value.Length <= 40 ? value : value[..40] + "...";

    private static bool IsBlank(ReadOnlySpan<byte> span)
    {
        foreach (var b in span)
        {
            if (b is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n'))
            {
                return false;
            }
        }
        return true;
    }
}
