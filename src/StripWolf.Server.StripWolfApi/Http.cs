using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.StripWolfApi;

/// <summary>Request helpers shared by the endpoint groups (query parsing with Spring's semantics, bodies, Komga's URL hiding)</summary>
public static class Http
{
    public static PageRequest Paging(HttpContext context, bool withSort = true) => Requests.Paging(context, withSort);

    public static bool? Flag(HttpContext context, string name) => Requests.Flag(context, name);

    public static List<string> Values(HttpContext context, string name) => Requests.Values(context, name);

    public static Task<T> ReadJsonAsync<T>(HttpContext context) => Requests.ReadJsonAsync<T>(context);

    public static Task<byte[]> ReadBodyAsync(HttpContext context, int maxBytes = 1024 * 1024) => Requests.ReadBodyAsync(context, maxBytes);

    public static LibraryAccess ById(AuthenticatedUser user) => Requests.ById(user);

    public static SeriesDto Restrict(Series series, AuthenticatedUser user) => (user.IsAdmin ? series : series with { Url = "" }).ToDto();

    public static BookDto Restrict(Book book, AuthenticatedUser user) => (user.IsAdmin ? book : book with { Url = Path.GetFileName(book.Url) }).ToDto();

    public static LibraryDto Restrict(Library library, AuthenticatedUser user) =>
        (user.IsAdmin ? library : library with { Root = "", WritePath = library.WritePath is null ? null : "" }).ToDto();

    public static KomgaPage<SeriesDto> Restrict(ResultPage<Series> page, AuthenticatedUser user) => page.ToDto(series => Restrict(series, user));

    public static KomgaPage<BookDto> Restrict(ResultPage<Book> page, AuthenticatedUser user) => page.ToDto(book => Restrict(book, user));

    /// <summary>Komga stores genres, tags and sharing labels lowercased (<c>lowerNotBlank</c>)</summary>
    public static Optional<IReadOnlyList<string>?> Lower(Optional<IReadOnlyList<string>?> values) =>
        values.IsSet && values.Value is { } list ? new Optional<IReadOnlyList<string>?>(list.Select(value => value.ToLowerInvariant()).ToList()) : values;

    /// <summary>Ids per bulk edit or bulk read-progress request (<c>series/metadata/bulk</c>, <c>books/metadata/bulk</c>, <c>series/read-progress</c>)</summary>
    public const int BulkMaxItems = 1000;

    /// <summary>The ids of a bulk request: 1 to <see cref="BulkMaxItems"/> non-empty ids, else 400</summary>
    public static IReadOnlyList<string> BulkIds(IReadOnlyList<string>? ids, string field)
    {
        if (ids is null || ids.Count == 0 || ids.Count > BulkMaxItems || ids.Any(id => string.IsNullOrEmpty(id) || id.Length > 64))
        {
            throw ServiceException.BadRequest($"{field} must be a list of 1 to {BulkMaxItems} ids");
        }
        return ids;
    }
}
