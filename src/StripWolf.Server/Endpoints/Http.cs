using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using StripWolf.Server.Contracts.Json;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Data;
using StripWolf.Server.Infrastructure;
using StripWolf.Server.Security;

namespace StripWolf.Server.Endpoints;

/// <summary>Request helpers shared by the endpoint groups (query parsing with Spring's semantics, bodies, Komga's URL hiding)</summary>
public static class Http
{
    private const int MaxListValues = 200;

    /// <summary>Spring's paging parameters: <c>page</c>, <c>size</c>, repeatable <c>sort</c>, and <c>unpaged</c></summary>
    public static PageRequest Paging(HttpContext context, bool withSort = true)
    {
        var query = context.Request.Query;
        return PageRequest.FromQuery(query["page"], query["size"], withSort ? query["sort"].ToArray() : null, Flag(context, "unpaged") ?? false);
    }

    /// <summary>A boolean query parameter; null when absent; 400 when not a boolean (as Spring's conversion)</summary>
    public static bool? Flag(HttpContext context, string name)
    {
        var value = context.Request.Query[name].ToString();
        if (value.Length == 0)
        {
            return null;
        }
        return bool.TryParse(value, out var flag) ? flag : throw ApiException.BadRequest($"Invalid value for '{name}'");
    }

    /// <summary>A repeatable query parameter, also accepting comma-separated values like Spring</summary>
    public static List<string> Values(HttpContext context, string name)
    {
        var list = new List<string>();
        foreach (var raw in context.Request.Query[name])
        {
            if (raw is null)
            {
                continue;
            }
            foreach (var part in raw.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (list.Count >= MaxListValues)
                {
                    throw ApiException.BadRequest($"Too many values for '{name}'");
                }
                list.Add(part);
            }
        }
        return list;
    }

    /// <summary>The request body as JSON of a type registered in the API's JSON contexts; 400 when missing or malformed</summary>
    public static async Task<T> ReadJsonAsync<T>(HttpContext context)
    {
        var options = context.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
        var typeInfo = (JsonTypeInfo<T>)options.GetTypeInfo(typeof(T));
        T? value;
        try
        {
            value = await JsonSerializer.DeserializeAsync(context.Request.Body, typeInfo, context.RequestAborted);
        }
        catch (JsonException)
        {
            throw ApiException.BadRequest("Invalid JSON body");
        }
        return value ?? throw ApiException.BadRequest("A JSON body is required");
    }

    /// <summary>The raw request body (bounded by Kestrel's request size limit and <paramref name="maxBytes"/>)</summary>
    public static async Task<byte[]> ReadBodyAsync(HttpContext context, int maxBytes = 1024 * 1024)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await context.Request.Body.ReadAsync(chunk, context.RequestAborted)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                throw new ApiException(StatusCodes.Status413PayloadTooLarge, "Request body too large");
            }
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    /// <summary>
    /// The access for opening one book by id: admins also reach ignored files (the ignored files list links to them), everybody else
    /// gets 404 for them as for a missing book. Never use it for lists.
    /// </summary>
    public static LibraryAccess ById(AuthenticatedUser user) => user.IsAdmin ? user.Access.WithIgnored() : user.Access;

    /// <summary>Komga hides file paths from non-admins: series url "", book url = file name, library root ""</summary>
    public static SeriesDto Restrict(SeriesDto series, AuthenticatedUser user) => user.IsAdmin ? series : series with { Url = "" };

    public static BookDto Restrict(BookDto book, AuthenticatedUser user) => user.IsAdmin ? book : book with { Url = Path.GetFileName(book.Url) };

    public static LibraryDto Restrict(LibraryDto library, AuthenticatedUser user) =>
        user.IsAdmin ? library : library with { Root = "", WritePath = library.WritePath is null ? null : "" };

    public static KomgaPage<SeriesDto> Restrict(KomgaPage<SeriesDto> page, AuthenticatedUser user) =>
        user.IsAdmin ? page : page with { Content = page.Content.Select(series => Restrict(series, user)).ToList() };

    public static KomgaPage<BookDto> Restrict(KomgaPage<BookDto> page, AuthenticatedUser user) =>
        user.IsAdmin ? page : page with { Content = page.Content.Select(book => Restrict(book, user)).ToList() };

    /// <summary>Komga stores genres, tags and sharing labels lowercased (<c>lowerNotBlank</c>)</summary>
    public static Optional<IReadOnlyList<string>?> Lower(Optional<IReadOnlyList<string>?> values) =>
        values.IsSet && values.Value is { } list ? new Optional<IReadOnlyList<string>?>(list.Select(value => value.ToLowerInvariant()).ToList()) : values;
}
