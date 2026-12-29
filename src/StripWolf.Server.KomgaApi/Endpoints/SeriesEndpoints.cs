
namespace StripWolf.Server.KomgaApi.Endpoints;

/// <summary><c>/api/v1/series</c> as Komga's SeriesController (the parts StripWolf and the browser client use)</summary>
public static class SeriesEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/series");

        group.MapPost("/list", async (HttpContext context, ISeriesRepository series) =>
        {
            var user = context.CurrentUser();
            var search = SearchRequestParser.Parse(await Http.ReadBodyAsync(context), SearchTarget.Series, komgaOnly: true);
            var page = await series.SearchAsync(search, user.Id, user.Access, DefaultSort(Http.Paging(context), search), context.RequestAborted);
            return TypedResults.Ok(Http.Restrict(page, user));
        });

        group.MapPost("/list/alphabetical-groups", async (HttpContext context, ISeriesRepository series) =>
        {
            var user = context.CurrentUser();
            var search = SearchRequestParser.Parse(await Http.ReadBodyAsync(context), SearchTarget.Series, komgaOnly: true);
            return TypedResults.Ok((await series.AlphabeticalGroupsAsync(search, user.Id, user.Access, context.RequestAborted)).ToDto(group => group.ToDto()));
        });

        group.MapGet("", async (HttpContext context, ISeriesRepository series) =>
        {
            var user = context.CurrentUser();
            var search = QueryConditions.Series(context);
            var page = await series.SearchAsync(search, user.Id, user.Access, DefaultSort(Http.Paging(context), search), context.RequestAborted);
            return TypedResults.Ok(Http.Restrict(page, user));
        });

        group.MapGet("/latest", async (HttpContext context, ISeriesRepository series) =>
        {
            var user = context.CurrentUser();
            var page = await series.LatestAsync(QueryConditions.Shortcuts(context), user.Id, user.Access, Http.Paging(context, withSort: false), context.RequestAborted);
            return TypedResults.Ok(Http.Restrict(page, user));
        });

        group.MapGet("/new", async (HttpContext context, ISeriesRepository series) =>
        {
            var user = context.CurrentUser();
            var page = await series.NewAsync(QueryConditions.Shortcuts(context), user.Id, user.Access, Http.Paging(context, withSort: false), context.RequestAborted);
            return TypedResults.Ok(Http.Restrict(page, user));
        });

        group.MapGet("/updated", async (HttpContext context, ISeriesRepository series) =>
        {
            var user = context.CurrentUser();
            var page = await series.UpdatedAsync(QueryConditions.Shortcuts(context), user.Id, user.Access, Http.Paging(context, withSort: false), context.RequestAborted);
            return TypedResults.Ok(Http.Restrict(page, user));
        });

        group.MapGet("/{id}", async Task<IResult> (string id, HttpContext context, ISeriesRepository series) =>
        {
            var user = context.CurrentUser();
            var dto = await series.GetAsync(id, user.Id, user.Access, context.RequestAborted);
            return dto is null ? ApiErrorResult.NotFound() : TypedResults.Ok(Http.Restrict(dto, user));
        });

        group.MapGet("/{id}/books", async (string id, HttpContext context, ISeriesRepository series, IBookRepository books) =>
        {
            var user = context.CurrentUser();
            if (await series.GetLibraryIdAsync(id, user.Access, context.RequestAborted) is null)
            {
                throw ServiceException.NotFound();
            }
            var page = await books.OfSeriesAsync(id, QueryConditions.SeriesBooks(context), user.Id, user.Access,
                Http.Paging(context).WithDefaultSort(SortOrder.Asc("metadata.numberSort")), context.RequestAborted);
            return TypedResults.Ok(Http.Restrict(page, user));
        });

        group.MapGet("/{id}/thumbnail", async (string id, HttpContext context, IThumbnailRepository thumbnails) =>
        {
            var user = context.CurrentUser();
            var cover = await thumbnails.GetSeriesCoverAsync(id, user.Id, user.Access, context.RequestAborted);
            return Thumbnails.Serve(context, cover);
        });

        group.MapGet("/{id}/collections", async (string id, HttpContext context, ISeriesRepository series, ICollectionRepository collections) =>
        {
            var user = context.CurrentUser();
            if (await series.GetLibraryIdAsync(id, user.Access, context.RequestAborted) is null)
            {
                throw ServiceException.NotFound();
            }
            return TypedResults.Ok((await collections.ListForSeriesAsync(id, user.Access, context.RequestAborted)).ToDto(collection => collection.ToDto()));
        });

        group.MapPost("/{id}/read-progress", async (string id, HttpContext context, IReadProgressRepository progress) =>
        {
            var user = context.CurrentUser();
            return await progress.MarkSeriesReadAsync(user.Id, id, user.Access, context.RequestAborted) ? Results.NoContent() : throw ServiceException.NotFound();
        });

        group.MapDelete("/{id}/read-progress", async (string id, HttpContext context, IReadProgressRepository progress) =>
        {
            var user = context.CurrentUser();
            return await progress.MarkSeriesUnreadAsync(user.Id, id, user.Access, context.RequestAborted) ? Results.NoContent() : throw ServiceException.NotFound();
        });
    }

    /// <summary>Komga's default: by title sort, unless a full-text search ranks by relevance</summary>
    private static PageRequest DefaultSort(PageRequest page, SearchRequest search) =>
        string.IsNullOrWhiteSpace(search.FullTextSearch) ? page.WithDefaultSort(SortOrder.Asc("metadata.titleSort")) : page;
}
