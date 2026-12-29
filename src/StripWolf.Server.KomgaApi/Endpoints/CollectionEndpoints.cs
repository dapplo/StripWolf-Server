
namespace StripWolf.Server.KomgaApi.Endpoints;

/// <summary><c>/api/v1/collections</c> as Komga's SeriesCollectionController (Komga has no previous/next for collections)</summary>
public static class CollectionEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/collections");

        group.MapGet("", async (HttpContext context, ICollectionRepository collections) =>
        {
            var user = context.CurrentUser();
            var search = context.Request.Query["search"].ToString();
            var libraryIds = Http.Values(context, "library_id");
            return TypedResults.Ok((await collections.ListAsync(user.Access, Http.Paging(context, withSort: false),
                string.IsNullOrWhiteSpace(search) ? null : search, libraryIds.Count > 0 ? libraryIds : null, cancellationToken: context.RequestAborted)).ToDto(collection => collection.ToDto()));
        });

        group.MapGet("/{id}", async (string id, HttpContext context, ICollectionRepository collections) =>
            TypedResults.Ok((await collections.GetAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound()).ToDto()));

        // Komga ignores the sort parameter here: ordered collections by their order, the others by title
        group.MapGet("/{id}/series", async (string id, HttpContext context, ICollectionRepository collections, ISeriesRepository series) =>
        {
            var user = context.CurrentUser();
            var collection = await collections.GetAsync(id, user.Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            var filters = QueryConditions.Series(context);
            var condition = new AllOfCondition([new StringCondition(SearchField.CollectionId, SearchOperator.Is, collection.Id), filters.Condition!]);
            var sort = collection.Ordered ? SortOrder.Asc("collection.number") : SortOrder.Asc("metadata.titleSort");
            var page = Http.Paging(context, withSort: false).WithSort(sort);
            var result = await series.SearchAsync(new SearchRequest(condition, null), user.Id, user.Access, page, context.RequestAborted);
            return TypedResults.Ok(Http.Restrict(result, user));
        });

        group.MapGet("/{id}/thumbnail", async (string id, HttpContext context, ICollectionRepository collections, IThumbnailRepository thumbnails) =>
        {
            var collection = await collections.GetAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            if (await thumbnails.GetSelectedAsync(ThumbnailOwner.Collection, id, context.RequestAborted) is { } selected)
            {
                return Thumbnails.Serve(context, selected);
            }
            return await Thumbnails.MosaicAsync(context, "clm", id, ThumbnailOwner.Series, collection.SeriesIds);
        });
    }
}
