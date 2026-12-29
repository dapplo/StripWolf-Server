using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.StripWolfApi;

/// <summary><c>/api/stripwolf/v1/series</c> as Komga's SeriesController (the parts StripWolf and the browser client use)</summary>
public static class SeriesEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/stripwolf/v1/series");
        // the per-series tasks are server administration
        var admin = app.MapGroup(Api.AdminPrefix + "/series");

        group.MapPost("/list", async (HttpContext context, ISeriesRepository series, IShelfRepository shelves) =>
            TypedResults.Ok(Http.Restrict(await ListAsync(context, series, shelves, Http.Paging(context)), context.CurrentUser())));
        group.MapPost("/list/rows", async (HttpContext context, ISeriesRepository series, IShelfRepository shelves) =>
            TypedResults.Ok((await ListAsync(context, series, shelves, ListRows.Paging(context))).ToRows()));

        group.MapPost("/list/alphabetical-groups", async (HttpContext context, ISeriesRepository series, IShelfRepository shelves) =>
        {
            var user = context.CurrentUser();
            var search = await ShelfEndpoints.ResolveAsync(SearchRequestParser.Parse(await Http.ReadBodyAsync(context), SearchTarget.Series), context, shelves);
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

        group.MapGet("/new", async (HttpContext context, ISeriesRepository series, RecentLists recent) =>
            TypedResults.Ok(Http.Restrict(await NewAsync(context, series, recent, Http.Paging(context, withSort: false)), context.CurrentUser())));
        group.MapGet("/new/rows", async (HttpContext context, ISeriesRepository series, RecentLists recent) =>
            TypedResults.Ok((await NewAsync(context, series, recent, ListRows.Paging(context, withSort: false))).ToRows()));

        group.MapGet("/updated", async (HttpContext context, ISeriesRepository series, RecentLists recent) =>
            TypedResults.Ok(Http.Restrict(await UpdatedAsync(context, series, recent, Http.Paging(context, withSort: false)), context.CurrentUser())));
        group.MapGet("/updated/rows", async (HttpContext context, ISeriesRepository series, RecentLists recent) =>
            TypedResults.Ok((await UpdatedAsync(context, series, recent, ListRows.Paging(context, withSort: false))).ToRows()));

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

        group.MapGet("/{id}/book-rows", async (string id, HttpContext context, IBookRepository books) =>
        {
            var user = context.CurrentUser();
            return TypedResults.Ok((await books.SeriesRowsAsync(id, user.Id, user.Access, context.RequestAborted) ?? throw ServiceException.NotFound()).ToDto());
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

        // StripWolf extra: many series at once (the browser's selection)
        group.MapPut("/read-progress", async (HttpContext context, IReadProgressRepository progress) =>
        {
            var user = context.CurrentUser();
            var request = (await Http.ReadJsonAsync<SeriesReadProgressBulkDto>(context)).ToDomain();
            var ids = Http.BulkIds(request.SeriesIds, "seriesIds");
            await progress.MarkSeriesManyAsync(user.Id, ids, request.Completed, user.Access, context.RequestAborted);
            return Results.NoContent();
        });

        // StripWolf extra: add or remove single values, or set a field, on many series at once
        group.MapPost("/metadata/bulk", async (HttpContext context, IMetadataRepository metadata) =>
        {
            var edit = (await Http.ReadJsonAsync<SeriesBulkEditDto>(context)).ToDomain();
            var ids = Http.BulkIds(edit.SeriesIds, "seriesIds");
            if (edit.AgeRating is < 0)
            {
                throw ServiceException.BadRequest("ageRating must be positive or zero");
            }
            var result = edit.IsEmpty ? new BulkEditResult(0, ids.Count, 0) : await metadata.PatchSeriesManyAsync(ids, edit.PatchFor, LibraryAccess.All, context.RequestAborted);
            return TypedResults.Ok(result.ToDto());
        }).RequireAuthorization(Policies.Admin);

        admin.MapPost("/{id}/analyze", async (string id, HttpContext context, ISeriesRepository series, TaskQueue queue) =>
        {
            var libraryId = await series.GetLibraryIdAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            queue.Enqueue(new AnalyzeSeriesTask(libraryId, id, Asked: true));
            return Results.Accepted();
        }).RequireAuthorization(Policies.Admin);

        // StripWolf extra: writes the details of every book of the series into its file, in the background (docs/comicinfo.md)
        admin.MapPost("/{id}/file-details", async (string id, HttpContext context, StripWolf.Server.Application.FileDetails.FileDetailsService fileDetails) =>
        {
            var user = context.CurrentUser();
            _ = await fileDetails.QueueSeriesAsync(id, user.Id, user.Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            return Results.Accepted();
        }).RequireAuthorization(Policies.Admin);

        admin.MapPost("/{id}/metadata/refresh", async (string id, HttpContext context, ISeriesRepository series, TaskQueue queue) =>
        {
            var libraryId = await series.GetLibraryIdAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            queue.Enqueue(new RefreshSeriesMetadataTask(libraryId, id, Asked: true));
            return Results.Accepted();
        }).RequireAuthorization(Policies.Admin);

        group.MapMethods("/{id}/metadata", [HttpMethods.Patch], async (string id, HttpContext context, IMetadataRepository metadata) =>
        {
            var patch = (await Http.ReadJsonAsync<SeriesMetadataUpdateDto>(context)).ToDomain();
            patch = patch with { Genres = Http.Lower(patch.Genres), Tags = Http.Lower(patch.Tags), SharingLabels = Http.Lower(patch.SharingLabels) };
            return await metadata.PatchSeriesAsync(id, patch, LibraryAccess.All, context.RequestAborted) ? Results.NoContent() : throw ServiceException.NotFound();
        }).RequireAuthorization(Policies.Admin);
    }

    private static async Task<ResultPage<Series>> ListAsync(HttpContext context, ISeriesRepository series, IShelfRepository shelves, PageRequest paging)
    {
        var user = context.CurrentUser();
        var search = await ShelfEndpoints.ResolveAsync(SearchRequestParser.Parse(await Http.ReadBodyAsync(context), SearchTarget.Series), context, shelves);
        return await series.SearchAsync(search, user.Id, user.Access, DefaultSort(paging, search), context.RequestAborted);
    }

    private static async Task<ResultPage<Series>> NewAsync(HttpContext context, ISeriesRepository series, RecentLists recent, PageRequest paging)
    {
        var user = context.CurrentUser();
        return await series.NewAsync(QueryConditions.Shortcuts(context), user.Id, user.Access, paging, context.RequestAborted,
            await recent.SinceAsync(user.Id, context.RequestAborted));
    }

    private static async Task<ResultPage<Series>> UpdatedAsync(HttpContext context, ISeriesRepository series, RecentLists recent, PageRequest paging)
    {
        var user = context.CurrentUser();
        return await series.UpdatedAsync(QueryConditions.Shortcuts(context), user.Id, user.Access, paging, context.RequestAborted,
            await recent.SinceAsync(user.Id, context.RequestAborted));
    }

    /// <summary>Komga's default: by title sort, unless a full-text search ranks by relevance</summary>
    private static PageRequest DefaultSort(PageRequest page, SearchRequest search) =>
        string.IsNullOrWhiteSpace(search.FullTextSearch) ? page.WithDefaultSort(SortOrder.Asc("metadata.titleSort")) : page;
}
