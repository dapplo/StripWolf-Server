using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.StripWolfApi;

/// <summary><c>read-progress</c>: the progress of many books at once, for an app that read without a connection</summary>
public static class ReadProgressEndpoints
{
    /// <summary>The most updates one request has</summary>
    public const int MaxItems = 1000;

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Api.Prefix);

        group.MapPut("/read-progress", async (HttpContext context, IReadProgressRepository progress, TimeProvider clock) =>
        {
            var user = context.CurrentUser();
            var request = (await Http.ReadJsonAsync<ReadProgressBatchRequestDto>(context)).ToDomain();
            if (request.Items is null || request.Items.Count > MaxItems)
            {
                throw ServiceException.BadRequest($"items must be a list of at most {MaxItems} updates");
            }
            var now = clock.GetUtcNow().UtcDateTime;
            var items = new List<ReadProgressBatchItem>(request.Items.Count);
            foreach (var item in request.Items)
            {
                if (item is null || string.IsNullOrEmpty(item.BookId) || item.BookId.Length > 64 || item.Timestamp == default)
                {
                    throw ServiceException.BadRequest("Every item needs a bookId and a timestamp");
                }
                // a client clock running ahead must not win every future conflict
                items.Add(item.Timestamp > now ? item with { Timestamp = now } : item);
            }
            var result = await progress.ApplyBatchAsync(user.Id, items, user.Access, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(result.ToDto());
        });
    }
}
