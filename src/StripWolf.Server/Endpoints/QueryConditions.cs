using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Endpoints.Search;
using System.Globalization;
using StripWolf.Server.Domain.Search;
using StripWolf.Server.Infrastructure;

namespace StripWolf.Server.Endpoints;

/// <summary>
/// Builds the search AST from the query parameters of Komga's deprecated GET list endpoints (each parameter is an <c>anyOf</c>,
/// all of them an <c>allOf</c>, as Komga's controllers do).
/// </summary>
public static class QueryConditions
{
    private static readonly string[] SeriesStatuses = ["ENDED", "ONGOING", "ABANDONED", "HIATUS"];
    private static readonly string[] ReadStatuses = ["UNREAD", "READ", "IN_PROGRESS"];
    private static readonly string[] MediaStatuses = ["UNKNOWN", "ERROR", "READY", "UNSUPPORTED", "OUTDATED"];

    /// <summary><c>GET /api/v1/series</c></summary>
    public static SearchRequest Series(HttpContext context)
    {
        var all = new List<SearchCondition>();
        AnyOf(all, context, "library_id", value => new StringCondition(SearchField.LibraryId, SearchOperator.Is, value));
        AnyOf(all, context, "collection_id", value => new StringCondition(SearchField.CollectionId, SearchOperator.Is, value));
        AnyOf(all, context, "status", value => new StringCondition(SearchField.SeriesStatus, SearchOperator.Is, Enum(value, SeriesStatuses, "status")));
        AnyOf(all, context, "publisher", value => new StringCondition(SearchField.Publisher, SearchOperator.Is, value));
        AnyOf(all, context, "language", value => new StringCondition(SearchField.Language, SearchOperator.Is, value));
        AnyOf(all, context, "genre", value => new StringCondition(SearchField.Genre, SearchOperator.Is, value));
        AnyOf(all, context, "tag", value => new StringCondition(SearchField.Tag, SearchOperator.Is, value));
        AnyOf(all, context, "read_status", value => new StringCondition(SearchField.ReadStatus, SearchOperator.Is, Enum(value, ReadStatuses, "read_status")));
        AnyOf(all, context, "age_rating", value => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var age)
            ? new NumericCondition(SearchField.AgeRating, SearchOperator.Is, age)
            : new NumericCondition(SearchField.AgeRating, SearchOperator.IsNull, null));
        var years = Http.Values(context, "release_year")
            .Select(value => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var year) && year is > 1 and < 9999 ? year : (int?)null)
            .OfType<int>()
            .Select(year => (SearchCondition)new AllOfCondition([
                new DateCondition(SearchField.ReleaseDate, SearchOperator.After, new DateTimeOffset(year - 1, 12, 31, 12, 0, 0, TimeSpan.Zero), null),
                new DateCondition(SearchField.ReleaseDate, SearchOperator.Before, new DateTimeOffset(year + 1, 1, 1, 12, 0, 0, TimeSpan.Zero), null),
            ]))
            .ToList();
        if (years.Count > 0)
        {
            all.Add(new AnyOfCondition(years));
        }
        AnyOf(all, context, "sharing_label", value => new StringCondition(SearchField.SharingLabel, SearchOperator.Is, value));
        Authors(all, context);
        Bool(all, context, "oneshot", SearchField.OneShot);
        Bool(all, context, "complete", SearchField.Complete);
        Bool(all, context, "deleted", SearchField.Deleted);
        if (context.Request.Query["search_regex"].ToString() is { Length: > 0 } regex)
        {
            all.Add(Regex(regex));
        }
        return new SearchRequest(new AllOfCondition(all), FullText(context));
    }

    /// <summary><c>GET /api/v1/books</c></summary>
    public static SearchRequest Books(HttpContext context)
    {
        var all = new List<SearchCondition>();
        AnyOf(all, context, "library_id", value => new StringCondition(SearchField.LibraryId, SearchOperator.Is, value));
        AnyOf(all, context, "media_status", value => new StringCondition(SearchField.MediaStatus, SearchOperator.Is, Enum(value, MediaStatuses, "media_status")));
        AnyOf(all, context, "read_status", value => new StringCondition(SearchField.ReadStatus, SearchOperator.Is, Enum(value, ReadStatuses, "read_status")));
        AnyOf(all, context, "tag", value => new StringCondition(SearchField.Tag, SearchOperator.Is, value));
        if (context.Request.Query["released_after"].ToString() is { Length: > 0 } released)
        {
            if (!DateOnly.TryParseExact(released, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                throw ServiceException.BadRequest("Invalid value for 'released_after'");
            }
            all.Add(new DateCondition(SearchField.ReleaseDate, SearchOperator.After, new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), null));
        }
        return new SearchRequest(new AllOfCondition(all), FullText(context));
    }

    /// <summary>Filters of <c>GET /api/v1/series/{id}/books</c></summary>
    public static SearchCondition SeriesBooks(HttpContext context)
    {
        var all = new List<SearchCondition>();
        AnyOf(all, context, "media_status", value => new StringCondition(SearchField.MediaStatus, SearchOperator.Is, Enum(value, MediaStatuses, "media_status")));
        AnyOf(all, context, "read_status", value => new StringCondition(SearchField.ReadStatus, SearchOperator.Is, Enum(value, ReadStatuses, "read_status")));
        AnyOf(all, context, "tag", value => new StringCondition(SearchField.Tag, SearchOperator.Is, value));
        Authors(all, context);
        Bool(all, context, "deleted", SearchField.Deleted);
        return new AllOfCondition(all);
    }

    /// <summary>Filters of <c>/series/latest|new|updated</c> (<c>library_id</c>, <c>deleted</c>, <c>oneshot</c>)</summary>
    public static SearchCondition SeriesShortcuts(HttpContext context)
    {
        var all = new List<SearchCondition>();
        AnyOf(all, context, "library_id", value => new StringCondition(SearchField.LibraryId, SearchOperator.Is, value));
        Bool(all, context, "deleted", SearchField.Deleted);
        Bool(all, context, "oneshot", SearchField.OneShot);
        return new AllOfCondition(all);
    }

    /// <summary>
    /// <c>search_regex=regex,field</c> without running user regexes: only the prefix forms clients send are accepted,
    /// <c>^literal.*</c> (with <c>\</c> escapes of punctuation, as .NET's and Java's quoting produce) and <c>^[0-9].*</c>.
    /// Fields: TITLE, TITLE_SORT. Anything else is a 400.
    /// </summary>
    public static SearchCondition Regex(string parameter)
    {
        var comma = parameter.LastIndexOf(',');
        if (comma <= 0)
        {
            throw ServiceException.BadRequest("search_regex must be 'regex,field'");
        }
        var field = parameter[(comma + 1)..].Trim().ToUpperInvariant() switch
        {
            "TITLE" => SearchField.Title,
            "TITLE_SORT" => SearchField.TitleSort,
            _ => throw ServiceException.BadRequest("search_regex field must be TITLE or TITLE_SORT"),
        };
        var regex = parameter[..comma];
        if (regex.Length > 256 || !regex.StartsWith('^'))
        {
            throw ServiceException.BadRequest("Only prefix patterns (^text.*) are supported in search_regex");
        }
        var body = regex[1..];
        if (body.EndsWith(".*", StringComparison.Ordinal) && !body.EndsWith("\\.*", StringComparison.Ordinal))
        {
            body = body[..^2];
        }
        if (body == "[0-9]")
        {
            return new AnyOfCondition(Enumerable.Range(0, 10)
                .Select(digit => (SearchCondition)new StringCondition(field, SearchOperator.BeginsWith, digit.ToString(CultureInfo.InvariantCulture)))
                .ToList());
        }
        var literal = new System.Text.StringBuilder();
        for (var i = 0; i < body.Length; i++)
        {
            var c = body[i];
            if (c == '\\')
            {
                if (i + 1 >= body.Length || char.IsAsciiLetterOrDigit(body[i + 1]))
                {
                    throw ServiceException.BadRequest("Unsupported escape in search_regex");
                }
                literal.Append(body[++i]);
            }
            else if (c is '.' or '*' or '+' or '?' or '|' or '(' or ')' or '[' or ']' or '{' or '}' or '^' or '$')
            {
                throw ServiceException.BadRequest("Only prefix patterns (^text.*) are supported in search_regex");
            }
            else
            {
                literal.Append(c);
            }
        }
        if (literal.Length == 0)
        {
            return new AllOfCondition([]);
        }
        return new StringCondition(field, SearchOperator.BeginsWith, literal.ToString());
    }

    private static string? FullText(HttpContext context)
    {
        var search = context.Request.Query["search"].ToString();
        if (search.Length > SearchRequestParser.MaxFullTextLength)
        {
            throw ServiceException.BadRequest("search is too long");
        }
        return string.IsNullOrWhiteSpace(search) ? null : search;
    }

    private static void AnyOf(List<SearchCondition> all, HttpContext context, string name, Func<string, SearchCondition> map)
    {
        var values = Http.Values(context, name);
        if (values.Count > 0)
        {
            all.Add(new AnyOfCondition(values.Select(map).ToList()));
        }
    }

    private static void Bool(List<SearchCondition> all, HttpContext context, string name, SearchField field)
    {
        if (Http.Flag(context, name) is { } value)
        {
            all.Add(new BooleanCondition(field, value));
        }
    }

    /// <summary><c>author=name,role</c> (repeatable; role optional)</summary>
    private static void Authors(List<SearchCondition> all, HttpContext context)
    {
        var authors = new List<SearchCondition>();
        foreach (var raw in context.Request.Query["author"])
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }
            var comma = raw.LastIndexOf(',');
            var name = comma < 0 ? raw : raw[..comma];
            var role = comma < 0 ? null : raw[(comma + 1)..];
            authors.Add(new AuthorCondition(SearchOperator.Is, string.IsNullOrWhiteSpace(name) ? null : name.Trim(), string.IsNullOrWhiteSpace(role) ? null : role.Trim()));
        }
        if (authors.Count > 0)
        {
            all.Add(new AnyOfCondition(authors));
        }
    }

    private static string Enum(string value, string[] allowed, string name)
    {
        var upper = value.ToUpperInvariant();
        return allowed.Contains(upper) ? upper : throw ServiceException.BadRequest($"Invalid value for '{name}'");
    }
}
