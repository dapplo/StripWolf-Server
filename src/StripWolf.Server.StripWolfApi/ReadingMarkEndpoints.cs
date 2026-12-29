using StripWolf.Server.Contracts.StripWolf;
using Status = StripWolf.Server.Contracts.StripWolf.ReadProgressBatchStatus;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// What the caller still wants to read and which series they set aside (docs/stripwolf-api.md, "Want to read and set aside"): the marks
/// under <c>reading-marks</c>, and the list with the books and series under <c>want-to-read</c>
/// </summary>
public static class ReadingMarkEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/stripwolf/v1");

        group.MapGet("/reading-marks", async (HttpContext context, IReadingMarkRepository marks) =>
        {
            var user = context.CurrentUser();
            var list = await marks.ListAsync(user.Id, user.Access, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(list.ToDto(ToDto));
        });

        group.MapPut("/reading-marks", async (HttpContext context, IReadingMarkRepository marks, TimeProvider clock) =>
        {
            var user = context.CurrentUser();
            var items = (await Http.ReadJsonAsync<ReadingMarkBatchRequestDto>(context)).Items;
            if (items is null || items.Count > ReadingMarks.BatchMaxItems)
            {
                throw ServiceException.BadRequest($"items must be a list of at most {ReadingMarks.BatchMaxItems} changes");
            }
            var now = clock.GetUtcNow().UtcDateTime;
            var results = await marks.ApplyAsync(user.Id, [.. items.Select(item => Change(item, now))], user.Access, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new ReadingMarkBatchResponseDto([.. results.Select(result => result switch
            {
                ReadingMarkOutcome.Applied => Status.Applied,
                ReadingMarkOutcome.Stale => Status.Stale,
                _ => Status.NotFound,
            })]));
        });

        group.MapGet("/want-to-read", async (HttpContext context, IReadingMarkRepository marks) =>
        {
            var user = context.CurrentUser();
            var page = await WantToReadAsync(context, marks, Http.Paging(context, withSort: false));
            return TypedResults.Ok(page.ToDto(entry => new WantToReadDto(
                entry.Book is { } book ? Http.Restrict(book, user) : null,
                entry.Series is { } series ? Http.Restrict(series, user) : null,
                entry.Added)));
        });
        group.MapGet("/want-to-read/rows", async (HttpContext context, IReadingMarkRepository marks) =>
            TypedResults.Ok((await WantToReadAsync(context, marks, ListRows.Paging(context, withSort: false))).ToRows()));
    }

    private static async Task<ResultPage<WantToReadEntry>> WantToReadAsync(HttpContext context, IReadingMarkRepository marks, PageRequest paging)
    {
        var user = context.CurrentUser();
        var libraryIds = Http.Values(context, "library_id");
        context.Response.Headers.CacheControl = "no-store";
        return await marks.WantToReadAsync(user.Id, user.Access, paging, libraryIds.Count > 0 ? libraryIds : null, context.RequestAborted);
    }

    internal static ReadingMarkDto ToDto(ReadingMark mark) =>
        new(mark.Kind == ReadingMarkKind.WantToRead ? ReadingMarks.WantToRead : ReadingMarks.SetAside, mark.SeriesId, mark.BookId, mark.Date);

    private static ReadingMarkChange Change(ReadingMarkBatchItemDto? item, DateTime now)
    {
        if (item is null || string.IsNullOrEmpty(item.SeriesId) == string.IsNullOrEmpty(item.BookId))
        {
            throw ServiceException.BadRequest("Every item needs a mark and either a seriesId or a bookId");
        }
        var kind = item.Mark switch
        {
            ReadingMarks.WantToRead => ReadingMarkKind.WantToRead,
            ReadingMarks.SetAside when !string.IsNullOrEmpty(item.SeriesId) => ReadingMarkKind.SetAside,
            _ => throw ServiceException.BadRequest($"mark must be {ReadingMarks.WantToRead}, or {ReadingMarks.SetAside} for a series"),
        };
        // a client clock running ahead must not win every future conflict
        var timestamp = item.Timestamp is { } made && made.UtcDateTime < now ? made.UtcDateTime : now;
        return new ReadingMarkChange(kind, string.IsNullOrEmpty(item.SeriesId) ? null : item.SeriesId, string.IsNullOrEmpty(item.BookId) ? null : item.BookId, item.Set, timestamp);
    }
}
