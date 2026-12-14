using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;

namespace StripWolf.Server.Web.Http;

/// <summary>Reading query parameters and bodies the same way in both APIs (Spring's conventions)</summary>
public static class Requests
{
    private const int MaxListValues = 200;

    /// <summary>Spring's paging parameters: <c>page</c>, <c>size</c>, <c>sort</c> (repeated), <c>unpaged</c></summary>
    public static PageRequest Paging(HttpContext context, bool withSort = true)
    {
        var query = context.Request.Query;
        return PageRequest.FromQuery(query["page"], query["size"], withSort ? query["sort"].ToArray() : null, Flag(context, "unpaged") ?? false);
    }

    /// <summary>A boolean query parameter; null when absent, 400 when not a boolean</summary>
    public static bool? Flag(HttpContext context, string name)
    {
        var value = context.Request.Query[name].ToString();
        if (value.Length == 0)
        {
            return null;
        }
        return bool.TryParse(value, out var flag) ? flag : throw ServiceException.BadRequest($"Invalid value for '{name}'");
    }

    /// <summary>A list query parameter: repeated and/or comma separated (Spring binds both), at most 200 values</summary>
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
                    throw ServiceException.BadRequest($"Too many values for '{name}'");
                }
                list.Add(part);
            }
        }
        return list;
    }

    /// <summary>The JSON body with the server's JSON settings; 400 when it is missing or malformed</summary>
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
            throw ServiceException.BadRequest("Invalid JSON body");
        }
        return value ?? throw ServiceException.BadRequest("A JSON body is required");
    }

    /// <summary>The JSON body, or <paramref name="empty"/> when the request has no body (Spring's <c>@RequestBody(required = false)</c>)</summary>
    public static async Task<T> ReadOptionalJsonAsync<T>(HttpContext context, T empty)
    {
        var request = context.Request;
        if (request.ContentLength == 0 || (request.ContentLength is null && !request.Headers.ContainsKey(Microsoft.Net.Http.Headers.HeaderNames.TransferEncoding)))
        {
            return empty;
        }
        return await ReadJsonAsync<T>(context);
    }

    /// <summary>The raw body, at most <paramref name="maxBytes"/> (413 otherwise)</summary>
    public static async Task<byte[]> ReadBodyAsync(HttpContext context, int maxBytes = 1024 * 1024)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await context.Request.Body.ReadAsync(chunk, context.RequestAborted)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                throw new ServiceException(ServiceError.PayloadTooLarge, "Request body too large");
            }
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    /// <summary>The access for a lookup by id: admins also reach ignored books</summary>
    public static LibraryAccess ById(AuthenticatedUser user) => user.IsAdmin ? user.Access.WithIgnored() : user.Access;
}
