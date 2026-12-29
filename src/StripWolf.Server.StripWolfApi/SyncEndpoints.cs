using System.Globalization;

namespace StripWolf.Server.StripWolfApi;

/// <summary><c>sync</c>: everything an app keeps of the library, as a snapshot and then only what changed</summary>
public static class SyncEndpoints
{
    /// <summary>The most entries one answer of <c>sync</c> has</summary>
    public const int MaxLimit = 5000;

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Api.Prefix);

        group.MapGet("/sync", async (HttpContext context, ISyncRepository sync) =>
        {
            var user = context.CurrentUser();
            var query = context.Request.Query;
            var limit = ISyncRepository.DefaultLimit;
            if (query["limit"].ToString() is { Length: > 0 } limitText)
            {
                limit = int.TryParse(limitText, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value >= 1
                    ? Math.Min(value, MaxLimit)
                    : throw ServiceException.BadRequest("limit must be a positive number");
            }
            var since = query["since"].ToString();
            var continuation = query["continuation"].ToString();
            if (since.Length > 0 && continuation.Length > 0)
            {
                throw ServiceException.BadRequest("Use either since or continuation");
            }
            SyncResult response;
            if (since.Length > 0)
            {
                var cursor = long.TryParse(since, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : throw ServiceException.BadRequest("since must be a cursor returned by this server");
                response = await sync.GetChangesAsync(cursor, user.Id, user.Access, limit, context.RequestAborted);
            }
            else
            {
                SyncPosition? position = null;
                if (continuation.Length > 0)
                {
                    position = SyncPosition.Parse(continuation) ?? throw ServiceException.BadRequest("Invalid continuation");
                }
                response = await sync.GetSnapshotAsync(position, user.Id, user.Access, limit, context.RequestAborted);
            }
            var dto = response.ToDto() with
            {
                Series = response.Series.ToDto(series => Http.Restrict(series, user)),
                Books = response.Books.ToDto(book => Http.Restrict(book, user)),
            };
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(dto);
        });
    }
}
