using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// <c>/api/stripwolf/v1/shelves</c> (StripWolf only, docs/stripwolf-api.md "Shelves"): named rules over series labels, genres and tags, browsable by
/// everyone; managed by admins under <c>/api/stripwolf/v1/admin/shelves</c>, with the shelves a user is limited to
/// (<c>admin/users/{id}/shelves</c>)
/// </summary>
public static class ShelfEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/stripwolf/v1/shelves");

        // a user limited to shelves sees only those; everyone else sees every shelf (with the series they may see)
        group.MapGet("", async (HttpContext context, IShelfRepository shelves, ISeriesRepository series) =>
        {
            var user = context.CurrentUser();
            var list = await VisibleAsync(user, shelves, context.RequestAborted);
            var result = new List<ShelfDto>(list.Count);
            foreach (var shelf in list)
            {
                result.Add(await ToDtoAsync(shelf, user, series, context.RequestAborted));
            }
            return TypedResults.Ok(result);
        });

        group.MapGet("/{id}", async (string id, HttpContext context, IShelfRepository shelves, ISeriesRepository series) =>
        {
            var user = context.CurrentUser();
            var shelf = await GetVisibleAsync(id, user, shelves, context.RequestAborted);
            return TypedResults.Ok(await ToDtoAsync(shelf, user, series, context.RequestAborted));
        });

        // the shelf's series the caller may see, with the series filters of GET series (sorted by title unless asked otherwise)
        group.MapGet("/{id}/series", async (string id, HttpContext context, IShelfRepository shelves, ISeriesRepository series) =>
            TypedResults.Ok(Http.Restrict(await SeriesAsync(id, context, shelves, series, Http.Paging(context)), context.CurrentUser())));
        group.MapGet("/{id}/series/rows", async (string id, HttpContext context, IShelfRepository shelves, ISeriesRepository series) =>
            TypedResults.Ok((await SeriesAsync(id, context, shelves, series, ListRows.Paging(context))).ToRows()));

        var admin = app.MapGroup(Api.AdminPrefix + "/shelves").RequireAuthorization(Policies.Admin);

        admin.MapPost("", async (HttpContext context, IShelfRepository shelves, ISeriesRepository series) =>
        {
            var body = await Http.ReadJsonAsync<ShelfCreationDto>(context);
            var shelf = await shelves.CreateAsync(new ShelfCreation
            {
                Name = body.Name ?? "",
                LabelsAny = body.LabelsAny ?? [],
                LabelsNone = body.LabelsNone ?? [],
                GenresAny = body.GenresAny ?? [],
                GenresNone = body.GenresNone ?? [],
                TagsAny = body.TagsAny ?? [],
                TagsNone = body.TagsNone ?? [],
                LibraryIds = body.LibraryIds ?? [],
            }, context.RequestAborted);
            return TypedResults.Created($"/api/stripwolf/v1/admin/shelves/{shelf.Id}", await ToDtoAsync(shelf, context.CurrentUser(), series, context.RequestAborted));
        });

        admin.MapMethods("/{id}", [HttpMethods.Patch], async (string id, HttpContext context, IShelfRepository shelves, ISyncRepository sync, EventHub events) =>
        {
            var body = await Http.ReadJsonAsync<ShelfUpdateDto>(context);
            var users = await shelves.UpdateAsync(id, new ShelfUpdate(body.Name, body.LabelsAny, body.LabelsNone, body.LibraryIds,
                body.GenresAny, body.GenresNone, body.TagsAny, body.TagsNone), context.RequestAborted)
                ?? throw ServiceException.NotFound();
            await AccessChangedAsync(users, sync, events, context.RequestAborted);
            return Results.NoContent();
        });

        admin.MapDelete("/{id}", async (string id, HttpContext context, IShelfRepository shelves) =>
            await shelves.DeleteAsync(id, context.RequestAborted) ? Results.NoContent() : throw ServiceException.NotFound());

        admin.MapPost("/{id}/series", async (string id, HttpContext context, IShelfRepository shelves) =>
        {
            var body = await Http.ReadJsonAsync<ShelfSeriesDto>(context);
            _ = await shelves.AddSeriesAsync(id, body.SeriesIds ?? [], body.Label, context.RequestAborted) ?? throw ServiceException.NotFound();
            return Results.NoContent();
        });

        admin.MapDelete("/{id}/series", async (string id, HttpContext context, IShelfRepository shelves) =>
        {
            var body = await Http.ReadJsonAsync<ShelfSeriesDto>(context);
            _ = await shelves.RemoveSeriesAsync(id, body.SeriesIds ?? [], context.RequestAborted) ?? throw ServiceException.NotFound();
            return Results.NoContent();
        });

        // labelled series of this shelf that were deleted for good; they come back by themselves when their files return
        admin.MapGet("/{id}/gone", async (string id, HttpContext context, IShelfRepository shelves) =>
        {
            var gone = await shelves.ListGoneAsync(id, context.RequestAborted) ?? throw ServiceException.NotFound();
            return TypedResults.Ok(gone.Select(g => new GoneSeriesDto(g.Id, g.Title, g.LibraryName, g.Labels, g.BookCount, g.GoneDate)).ToList());
        });

        app.MapDelete(Api.AdminPrefix + "/gone-series/{id}", async (string id, HttpContext context, IShelfRepository shelves) =>
            await shelves.DismissGoneAsync(id, context.RequestAborted) ? Results.NoContent() : throw ServiceException.NotFound())
            .RequireAuthorization(Policies.Admin);

        // the shelves a series is on (admins: for the series page's shelf picker)
        app.MapGet(Api.AdminPrefix + "/series/{id}/shelves", async (string id, HttpContext context, IShelfRepository shelves, ISeriesRepository series) =>
        {
            var user = context.CurrentUser();
            _ = await series.GetAsync(id, user.Id, user.Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            var result = new List<ShelfDto>();
            foreach (var shelf in await shelves.ListForSeriesAsync(id, context.RequestAborted))
            {
                result.Add(await ToDtoAsync(shelf, user, series, context.RequestAborted));
            }
            return TypedResults.Ok(result);
        }).RequireAuthorization(Policies.Admin);

        var users = app.MapGroup(Api.AdminPrefix + "/users/{userId}/shelves").RequireAuthorization(Policies.Admin);

        users.MapGet("", async (string userId, HttpContext context, IShelfRepository shelves, IUserRepository userRepository) =>
        {
            _ = await userRepository.GetAsync(userId, context.RequestAborted) ?? throw ServiceException.NotFound();
            return TypedResults.Ok(new UserShelvesDto(await shelves.ListForUserAsync(userId, context.RequestAborted)));
        });

        users.MapPut("", async (string userId, HttpContext context, IShelfRepository shelves, ISyncRepository sync, EventHub events) =>
        {
            var body = await Http.ReadJsonAsync<UserShelvesDto>(context);
            if (!await shelves.SetForUserAsync(userId, body.ShelfIds ?? [], context.RequestAborted))
            {
                throw ServiceException.NotFound();
            }
            await AccessChangedAsync([userId], sync, events, context.RequestAborted);
            return Results.NoContent();
        });
    }

    private static async Task<ResultPage<Series>> SeriesAsync(string id, HttpContext context, IShelfRepository shelves, ISeriesRepository series, PageRequest paging)
    {
        var user = context.CurrentUser();
        var shelf = await GetVisibleAsync(id, user, shelves, context.RequestAborted);
        var filters = QueryConditions.Series(context);
        var condition = new AllOfCondition([Condition(shelf), filters.Condition!]);
        var page = paging.WithDefaultSort(SortOrder.Asc("metadata.titleSort"));
        return await series.SearchAsync(new SearchRequest(condition, filters.FullTextSearch), user.Id, user.Access, page, context.RequestAborted);
    }

    /// <summary>
    /// The search condition of a shelf: one of its wanted labels, genres or tags, none of the left-out ones, in its libraries (the
    /// same rule as <c>AccessSql.ShelfPredicate</c> for users limited to shelves)
    /// </summary>
    public static SearchCondition Condition(Shelf shelf)
    {
        static IEnumerable<SearchCondition> Each(SearchField field, SearchOperator op, IReadOnlyList<string> values) =>
            values.Select(value => (SearchCondition)new StringCondition(field, op, value));
        var parts = new List<SearchCondition>
        {
            new AnyOfCondition([.. Each(SearchField.SharingLabel, SearchOperator.Is, shelf.LabelsAny), .. Each(SearchField.Genre, SearchOperator.Is, shelf.GenresAny),
                .. Each(SearchField.Tag, SearchOperator.Is, shelf.TagsAny)]),
        };
        parts.AddRange(Each(SearchField.SharingLabel, SearchOperator.IsNot, shelf.LabelsNone));
        parts.AddRange(Each(SearchField.Genre, SearchOperator.IsNot, shelf.GenresNone));
        parts.AddRange(Each(SearchField.Tag, SearchOperator.IsNot, shelf.TagsNone));
        if (shelf.LibraryIds.Count > 0)
        {
            parts.Add(new AnyOfCondition(shelf.LibraryIds.Select(libraryId => (SearchCondition)new StringCondition(SearchField.LibraryId, SearchOperator.Is, libraryId)).ToList()));
        }
        return new AllOfCondition(parts);
    }

    /// <summary>The shelf of a <c>shelf_id</c> query parameter, null without one; an unknown shelf or one the caller may not see is a 404</summary>
    public static async Task<Shelf?> FilterAsync(HttpContext context, IShelfRepository shelves)
    {
        var id = context.Request.Query["shelf_id"].ToString();
        return string.IsNullOrEmpty(id) ? null : await GetVisibleAsync(id, context.CurrentUser(), shelves, context.RequestAborted);
    }

    /// <summary>
    /// Turns the <c>shelfId</c> conditions of a StripWolf search into <see cref="ShelfCondition"/>s with the shelves the caller may see
    /// (a user limited to shelves sees only those); an unknown or hidden shelf holds nothing, as an unknown library id does
    /// </summary>
    public static async Task<SearchRequest> ResolveAsync(SearchRequest search, HttpContext context, IShelfRepository shelves)
    {
        if (!HasShelf(search.Condition))
        {
            return search;
        }
        var visible = await VisibleAsync(context.CurrentUser(), shelves, context.RequestAborted);
        return search with { Condition = Resolve(search.Condition!, visible) };
    }

    private static bool HasShelf(SearchCondition? condition) => condition switch
    {
        AllOfCondition all => all.Conditions.Any(HasShelf),
        AnyOfCondition any => any.Conditions.Any(HasShelf),
        StringCondition { Field: SearchField.ShelfId } => true,
        _ => false,
    };

    private static SearchCondition Resolve(SearchCondition condition, List<Shelf> visible) => condition switch
    {
        AllOfCondition all => new AllOfCondition([.. all.Conditions.Select(c => Resolve(c, visible))]),
        AnyOfCondition any => new AnyOfCondition([.. any.Conditions.Select(c => Resolve(c, visible))]),
        StringCondition { Field: SearchField.ShelfId } leaf => new ShelfCondition(leaf.Operator, visible.FirstOrDefault(shelf => shelf.Id == leaf.Value)),
        _ => condition,
    };

    private static async Task<List<Shelf>> VisibleAsync(AuthenticatedUser user, IShelfRepository shelves, CancellationToken cancellationToken)
    {
        var all = await shelves.ListAsync(cancellationToken);
        if (user.IsAdmin)
        {
            return all;
        }
        var own = await shelves.ListForUserAsync(user.Id, cancellationToken);
        return own.Count == 0 ? all : all.Where(shelf => own.Contains(shelf.Id, StringComparer.Ordinal)).ToList();
    }

    private static async Task<Shelf> GetVisibleAsync(string id, AuthenticatedUser user, IShelfRepository shelves, CancellationToken cancellationToken) =>
        (await VisibleAsync(user, shelves, cancellationToken)).FirstOrDefault(shelf => shelf.Id == id) ?? throw ServiceException.NotFound();

    private static async Task<ShelfDto> ToDtoAsync(Shelf shelf, AuthenticatedUser user, ISeriesRepository series, CancellationToken cancellationToken)
    {
        var count = await series.SearchAsync(new SearchRequest(Condition(shelf), null), user.Id, user.Access, PageRequest.Of(0, 1), cancellationToken);
        return new ShelfDto(shelf.Id, shelf.Name, shelf.LabelsAny, shelf.LabelsNone, shelf.LibraryIds, user.IsAdmin ? shelf.UserIds : [],
            (int)count.TotalElements, shelf.CreatedDate, shelf.LastModifiedDate)
        {
            GenresAny = shelf.GenresAny,
            GenresNone = shelf.GenresNone,
            TagsAny = shelf.TagsAny,
            TagsNone = shelf.TagsNone,
        };
    }

    private static async Task AccessChangedAsync(IReadOnlyCollection<string> userIds, ISyncRepository sync, EventHub events, CancellationToken cancellationToken)
    {
        foreach (var userId in userIds)
        {
            // the user's StripWolf clients must drop what they may no longer see; their event streams reconnect with the new access
            await sync.MarkAccessChangedAsync(userId, cancellationToken);
            events.ExpireUser(userId);
        }
    }
}
