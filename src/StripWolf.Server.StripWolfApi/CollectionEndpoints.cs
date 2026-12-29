using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.StripWolfApi;

/// <summary><c>/api/stripwolf/v1/collections</c> as Komga's SeriesCollectionController (Komga has no previous/next for collections)</summary>
public static class CollectionEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/stripwolf/v1/collections");

        group.MapGet("", async (HttpContext context, ICollectionRepository collections, IShelfRepository shelves) =>
        {
            var user = context.CurrentUser();
            var search = context.Request.Query["search"].ToString();
            var libraryIds = Http.Values(context, "library_id");
            // StripWolf: shelf_id keeps the lists with a series on that shelf (one the caller may see)
            var shelf = await ShelfEndpoints.FilterAsync(context, shelves);
            return TypedResults.Ok((await collections.ListAsync(user.Access, Http.Paging(context, withSort: false),
                string.IsNullOrWhiteSpace(search) ? null : search, libraryIds.Count > 0 ? libraryIds : null, shelf, context.RequestAborted)).ToDto(collection => collection.ToDto()));
        });

        group.MapGet("/{id}", async (string id, HttpContext context, ICollectionRepository collections) =>
            TypedResults.Ok((await collections.GetAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound()).ToDto()));

        // Komga ignores the sort parameter here: ordered collections by their order, the others by title
        group.MapGet("/{id}/series", async (string id, HttpContext context, ICollectionRepository collections, ISeriesRepository series) =>
            TypedResults.Ok(Http.Restrict(await SeriesAsync(id, context, collections, series, Http.Paging(context, withSort: false)), context.CurrentUser())));
        group.MapGet("/{id}/series/rows", async (string id, HttpContext context, ICollectionRepository collections, ISeriesRepository series) =>
            TypedResults.Ok((await SeriesAsync(id, context, collections, series, ListRows.Paging(context, withSort: false))).ToRows()));

        group.MapGet("/{id}/thumbnail", async (string id, HttpContext context, ICollectionRepository collections, IThumbnailRepository thumbnails) =>
        {
            var collection = await collections.GetAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            if (await thumbnails.GetSelectedAsync(ThumbnailOwner.Collection, id, context.RequestAborted) is { } selected)
            {
                return Thumbnails.Serve(context, selected);
            }
            return await Thumbnails.MosaicAsync(context, "clm", id, ThumbnailOwner.Series, collection.SeriesIds);
        });

        var admin = group.MapGroup("").RequireAuthorization(Policies.Admin);

        admin.MapPost("", async (HttpContext context, ICollectionRepository collections) =>
        {
            var creation = (await Http.ReadJsonAsync<CollectionCreationDto>(context)).ToDomain();
            ValidateName(creation.Name);
            return TypedResults.Ok((await collections.CreateAsync(creation with { Name = creation.Name.Trim() }, context.RequestAborted)).ToDto());
        });

        admin.MapMethods("/{id}", [HttpMethods.Patch], async (string id, HttpContext context, ICollectionRepository collections) =>
        {
            var update = (await Http.ReadJsonAsync<CollectionUpdateDto>(context)).ToDomain();
            if (update.Name is { } name)
            {
                ValidateName(name);
                update = update with { Name = name.Trim() };
            }
            if (await collections.GetAsync(id, context.CurrentUser().Access, context.RequestAborted) is null)
            {
                throw ServiceException.NotFound();
            }
            return await collections.UpdateAsync(id, update, context.RequestAborted) ? Results.NoContent() : throw ServiceException.NotFound();
        });

        admin.MapDelete("/{id}", async (string id, HttpContext context, ICollectionRepository collections, ThumbnailFiles files) =>
        {
            if (await collections.GetAsync(id, context.CurrentUser().Access, context.RequestAborted) is null)
            {
                throw ServiceException.NotFound();
            }
            var removed = await collections.DeleteAsync(id, context.RequestAborted) ?? throw ServiceException.NotFound();
            files.Delete(removed);
            return TypedResults.NoContent();
        });
    }

    private static async Task<ResultPage<Series>> SeriesAsync(string id, HttpContext context, ICollectionRepository collections, ISeriesRepository series, PageRequest paging)
    {
        var user = context.CurrentUser();
        var collection = await collections.GetAsync(id, user.Access, context.RequestAborted) ?? throw ServiceException.NotFound();
        var filters = QueryConditions.Series(context);
        var condition = new AllOfCondition([new StringCondition(SearchField.CollectionId, SearchOperator.Is, collection.Id), filters.Condition!]);
        var sort = collection.Ordered ? SortOrder.Asc("collection.number") : SortOrder.Asc("metadata.titleSort");
        var page = paging.WithSort(sort);
        return await series.SearchAsync(new SearchRequest(condition, null), user.Id, user.Access, page, context.RequestAborted);
    }

    private static void ValidateName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 255)
        {
            throw ServiceException.BadRequest("The name must have 1 to 255 characters");
        }
    }
}
