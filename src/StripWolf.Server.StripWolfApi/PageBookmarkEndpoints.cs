using StripWolf.Server.Contracts.StripWolf;
using Status = StripWolf.Server.Contracts.StripWolf.ReadProgressBatchStatus;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// The caller's own bookmarks on pages (docs/stripwolf-api.md, "Page bookmarks"): per book under <c>books/{id}/bookmarks</c>, over all
/// books and as a batch of offline changes under <c>bookmarks</c>. The bookmarks inside a file are part of <c>books/{id}/pages</c>.
/// </summary>
public static class PageBookmarkEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var books = app.MapGroup("/api/stripwolf/v1/books/{id}/bookmarks");

        books.MapGet("", async (string id, HttpContext context, IPageBookmarkRepository bookmarks) =>
        {
            var user = context.CurrentUser();
            var list = await bookmarks.ListAsync(user.Id, id, Http.ById(user), context.RequestAborted) ?? throw ServiceException.NotFound();
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(list.ToDto(bookmark => bookmark.ToDto()));
        });

        books.MapPut("/{page:int}", async (string id, int page, HttpContext context, IPageBookmarkRepository bookmarks, TimeProvider clock) =>
        {
            var note = CheckNote((await Http.ReadJsonAsync<PageBookmarkUpdateDto>(context)).Note);
            var result = await ChangeAsync(context, bookmarks, new PageBookmarkChange(id, page, note, clock.GetUtcNow().UtcDateTime));
            return TypedResults.Ok(result.Current!.ToDto());
        });

        books.MapDelete("/{page:int}", async (string id, int page, HttpContext context, IPageBookmarkRepository bookmarks, TimeProvider clock) =>
        {
            await ChangeAsync(context, bookmarks, new PageBookmarkChange(id, page, null, clock.GetUtcNow().UtcDateTime, Deleted: true));
            return TypedResults.NoContent();
        });

        var all = app.MapGroup("/api/stripwolf/v1/bookmarks");

        all.MapGet("", async (HttpContext context, IPageBookmarkRepository bookmarks) =>
        {
            var user = context.CurrentUser();
            var page = await bookmarks.ListBooksAsync(user.Id, user.Access, Http.Paging(context, withSort: false), context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(page.ToDto(entry => new BookmarkedBookDto(Http.Restrict(entry.Book, user), entry.Bookmarks.ToDto(bookmark => bookmark.ToDto()))));
        });

        all.MapPut("", async (HttpContext context, IPageBookmarkRepository bookmarks, TimeProvider clock) =>
        {
            var user = context.CurrentUser();
            var items = (await Http.ReadJsonAsync<PageBookmarkBatchRequestDto>(context)).Items;
            if (items is null || items.Count > PageBookmarkLimits.BatchMaxItems)
            {
                throw ServiceException.BadRequest($"items must be a list of at most {PageBookmarkLimits.BatchMaxItems} changes");
            }
            var now = clock.GetUtcNow().UtcDateTime;
            var changes = new List<PageBookmarkChange>(items.Count);
            foreach (var item in items)
            {
                if (item is null || string.IsNullOrEmpty(item.BookId) || item.BookId.Length > 64 || item.Timestamp == default)
                {
                    throw ServiceException.BadRequest("Every item needs a bookId, a page and a timestamp");
                }
                // a client clock running ahead must not win every future conflict
                var timestamp = item.Timestamp.UtcDateTime > now ? now : item.Timestamp.UtcDateTime;
                changes.Add(new PageBookmarkChange(item.BookId, item.Page, CheckNote(item.Note), timestamp, item.Deleted));
            }
            var results = await bookmarks.ApplyAsync(user.Id, changes, user.Access, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new PageBookmarkBatchResponseDto(results.ToDto(result => new PageBookmarkBatchResultDto(result.BookId, result.Page, StatusOf(result.Outcome), result.Current?.ToDto()))));
        });
    }

    private static async Task<PageBookmarkResult> ChangeAsync(HttpContext context, IPageBookmarkRepository bookmarks, PageBookmarkChange change)
    {
        var user = context.CurrentUser();
        var result = (await bookmarks.ApplyAsync(user.Id, [change], Http.ById(user), context.RequestAborted))[0];
        return result.Outcome switch
        {
            PageBookmarkOutcome.NotFound => throw ServiceException.NotFound(),
            PageBookmarkOutcome.Invalid => throw ServiceException.BadRequest("Page number does not exist"),
            // only when the server's clock was set back since the stored change
            PageBookmarkOutcome.Stale => throw new ServiceException(ServiceError.Conflict, "The bookmark has a newer change"),
            _ => result,
        };
    }

    private static string? CheckNote(string? note)
    {
        var text = note?.Trim();
        return text?.Length > PageBookmarkLimits.NoteMaxLength
            ? throw ServiceException.BadRequest($"note must have at most {PageBookmarkLimits.NoteMaxLength} characters")
            : text;
    }

    private static string StatusOf(PageBookmarkOutcome outcome) => outcome switch
    {
        PageBookmarkOutcome.Applied => Status.Applied,
        PageBookmarkOutcome.Stale => Status.Stale,
        PageBookmarkOutcome.NotFound => Status.NotFound,
        _ => Status.Invalid,
    };
}
