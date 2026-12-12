using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Endpoints.Search;
using StripWolf.Server.Domain;
using StripWolf.Server.Domain.Search;
using StripWolf.Server.Persistence;
using StripWolf.Server.Persistence.Repositories;
using StripWolf.Server.Infrastructure;
using StripWolf.Server.Scanning;
using StripWolf.Server.Security;

namespace StripWolf.Server.Endpoints;

/// <summary><c>/api/v1/series</c> as Komga's SeriesController (the parts StripWolf and the browser client use)</summary>
public static class SeriesEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/series");

        group.MapPost("/list", async (HttpContext context, ISeriesRepository series) =>
        {
            var user = context.CurrentUser();
            var search = SearchRequestParser.Parse(await Http.ReadBodyAsync(context), SearchTarget.Series);
            var page = await series.SearchAsync(search, user.Id, user.Access, DefaultSort(Http.Paging(context), search), context.RequestAborted);
            return TypedResults.Ok(Http.Restrict(page, user));
        });

        group.MapPost("/list/alphabetical-groups", async (HttpContext context, ISeriesRepository series) =>
        {
            var user = context.CurrentUser();
            var search = SearchRequestParser.Parse(await Http.ReadBodyAsync(context), SearchTarget.Series);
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
            var page = await series.LatestAsync(QueryConditions.SeriesShortcuts(context), user.Id, user.Access, Http.Paging(context, withSort: false), context.RequestAborted);
            return TypedResults.Ok(Http.Restrict(page, user));
        });

        group.MapGet("/new", async (HttpContext context, ISeriesRepository series) =>
        {
            var user = context.CurrentUser();
            var page = await series.NewAsync(QueryConditions.SeriesShortcuts(context), user.Id, user.Access, Http.Paging(context, withSort: false), context.RequestAborted);
            return TypedResults.Ok(Http.Restrict(page, user));
        });

        group.MapGet("/updated", async (HttpContext context, ISeriesRepository series) =>
        {
            var user = context.CurrentUser();
            var page = await series.UpdatedAsync(QueryConditions.SeriesShortcuts(context), user.Id, user.Access, Http.Paging(context, withSort: false), context.RequestAborted);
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
                throw ApiException.NotFound();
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
                throw ApiException.NotFound();
            }
            return TypedResults.Ok((await collections.ListForSeriesAsync(id, user.Access, context.RequestAborted)).ToDto(collection => collection.ToDto()));
        });

        group.MapPost("/{id}/read-progress", async (string id, HttpContext context, IReadProgressRepository progress) =>
        {
            var user = context.CurrentUser();
            return await progress.MarkSeriesReadAsync(user.Id, id, user.Access, context.RequestAborted) ? Results.NoContent() : throw ApiException.NotFound();
        });

        group.MapDelete("/{id}/read-progress", async (string id, HttpContext context, IReadProgressRepository progress) =>
        {
            var user = context.CurrentUser();
            return await progress.MarkSeriesUnreadAsync(user.Id, id, user.Access, context.RequestAborted) ? Results.NoContent() : throw ApiException.NotFound();
        });

        group.MapPost("/{id}/analyze", async (string id, HttpContext context, ISeriesRepository series, TaskQueue queue) =>
        {
            var libraryId = await series.GetLibraryIdAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ApiException.NotFound();
            queue.Enqueue(new AnalyzeSeriesTask(libraryId, id));
            return Results.Accepted();
        }).RequireAuthorization(Composition.Policies.Admin);

        group.MapPost("/{id}/metadata/refresh", async (string id, HttpContext context, ISeriesRepository series, TaskQueue queue) =>
        {
            var libraryId = await series.GetLibraryIdAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ApiException.NotFound();
            queue.Enqueue(new RefreshSeriesMetadataTask(libraryId, id));
            return Results.Accepted();
        }).RequireAuthorization(Composition.Policies.Admin);

        group.MapMethods("/{id}/metadata", [HttpMethods.Patch], async (string id, HttpContext context, IMetadataRepository metadata) =>
        {
            var patch = (await Http.ReadJsonAsync<SeriesMetadataUpdateDto>(context)).ToDomain();
            patch = patch with { Genres = Http.Lower(patch.Genres), Tags = Http.Lower(patch.Tags), SharingLabels = Http.Lower(patch.SharingLabels) };
            return await metadata.PatchSeriesAsync(id, patch, LibraryAccess.All, context.RequestAborted) ? Results.NoContent() : throw ApiException.NotFound();
        }).RequireAuthorization(Composition.Policies.Admin);
    }

    /// <summary>Komga's default: by title sort, unless a full-text search ranks by relevance</summary>
    private static PageRequest DefaultSort(PageRequest page, SearchRequest search) =>
        string.IsNullOrWhiteSpace(search.FullTextSearch) ? page.WithDefaultSort(SortOrder.Asc("metadata.titleSort")) : page;
}
