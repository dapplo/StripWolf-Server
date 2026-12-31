using StripWolf.Formats.Sorting;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// The folder structure of a library (docs/folder-structure.md): browsing the series by folder for everyone, and for admins what the
/// folders stand for
/// </summary>
public static class FolderStructureEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/stripwolf/v1/libraries/{id}/series-folders", async (string id, HttpContext context, ILibraryRepository libraries, ISeriesRepository series) =>
        {
            var user = context.CurrentUser();
            _ = await libraries.GetAsync(id, user.Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            var search = new SearchRequest(new AllOfCondition([
                new StringCondition(SearchField.LibraryId, SearchOperator.Is, id), new BooleanCondition(SearchField.Deleted, false)]), null);
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            var authors = new HashSet<string>(StringComparer.Ordinal);
            foreach (var folder in await series.FolderGroupsAsync(search, user.Id, user.Access, context.RequestAborted))
            {
                counts[folder.Folder] = folder.Count;
                // the folders above it, which may hold no series themselves
                for (var above = folder.Folder; above.Length > 0; above = FolderRules.Parent(above))
                {
                    counts.TryAdd(above, 0);
                    // the scan stored whom the series got their author from
                    if (folder.Author is not null && folder.Author == FolderRules.PersonName(FolderRules.Name(above)))
                    {
                        authors.Add(above);
                    }
                }
            }
            return TypedResults.Ok(counts.OrderBy(folder => folder.Key, NaturalComparer.Instance).Select(folder => new SeriesFolderDto(folder.Key, folder.Value,
                authors.Contains(folder.Key) ? FolderRules.PersonName(FolderRules.Name(folder.Key)) : null)).ToList());
        });

        var admin = app.MapGroup(Api.AdminPrefix + "/libraries/{id}/folder-rules").RequireAuthorization(Policies.Admin);

        admin.MapGet("", async (string id, HttpContext context, FolderStructure structure) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var overview = await structure.GetAsync(id, context.RequestAborted);
            var rules = new FolderRulesDto(
                overview.Rules.Levels.ToDictionary(depth => depth.Key, IReadOnlyList<string> (depth) => depth.Value.Select(EnumNames.Of).ToList()),
                overview.Rules.Folders.ToDictionary(mark => mark.Key, mark => EnumNames.Of(mark.Value), StringComparer.Ordinal));
            return TypedResults.Ok(new FolderOverviewDto(rules, overview.Folders.Select(folder => new OuterFolderDto(folder.Path, folder.Folders, folder.Books, folder.Depths)).ToList(),
                overview.Depths.Select(depth => new FolderDepthDto(depth.Depth, depth.Folders, depth.Books, depth.Example)).ToList()));
        });

        admin.MapPost("/preview", async (string id, HttpContext context, FolderStructure structure) =>
        {
            var preview = await structure.PreviewAsync(id, await RulesAsync(context), context.RequestAborted);
            return TypedResults.Ok(new FolderPreviewDto(preview.SeriesBefore, preview.SeriesAfter,
                preview.MergedCount, preview.Merged.Select(series => new MergedSeriesDto(series.Path, series.Title, series.Folders, series.Books)).ToList(),
                preview.RetitledCount, preview.Retitled.Select(series => new RetitledSeriesDto(series.Path, series.Before, series.After)).ToList(),
                preview.AuthorCount, preview.Authors.Select(author => new AuthorFolderDto(author.Path, author.Name, author.Series)).ToList()));
        });

        admin.MapPut("", async (string id, HttpContext context, FolderStructure structure) =>
        {
            await structure.SaveAsync(id, await RulesAsync(context), context.RequestAborted);
            return TypedResults.NoContent();
        });

        MapArrangement(app.MapGroup(Api.AdminPrefix + "/libraries/{id}/arrangement").RequireAuthorization(Policies.Admin));
    }

    /// <summary>Moving the files into a structure (docs/folder-structure.md, "Arranging the files")</summary>
    private static void MapArrangement(RouteGroupBuilder admin)
    {
        admin.MapGet("", async (string id, HttpContext context, FolderArrangement arrangement) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var overview = await arrangement.GetAsync(id, context.RequestAborted);
            var library = overview.Library;
            return TypedResults.Ok(new ArrangementDto(EnumNames.Of(library.FolderTarget), library is { Writable: true, Unavailable: false },
                FolderPlanner.Problem(library.FolderRules, FolderTarget.AuthorSeries) is null, overview.Running, overview.Runs.Select(run => new ArrangementRunDto(
                    run.Id, EnumNames.Of(run.Target), run.CreatedDate, run.Series.Count,
                    run.Series.Count(series => series.State is SeriesMoveStates.Waiting or SeriesMoveStates.Moving),
                    run.Series.Count(series => series.State is SeriesMoveStates.Moved or SeriesMoveStates.Undoing),
                    run.Series.Count(series => series.State == SeriesMoveStates.Undone),
                    run.Id == overview.UndoableRun,
                    run.Series.Where(series => series.Problem is not null)
                        .Select(series => new ArrangementProblemDto(series.Title, series.From, series.To, series.Problem!, series.Detail)).ToList())).ToList()));
        });

        admin.MapGet("/plan", async (string id, HttpContext context, FolderArrangement arrangement) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var plan = await arrangement.PlanAsync(id, Target(context.Request.Query["target"]), context.RequestAborted);
            return TypedResults.Ok(new ArrangementPlanDto(EnumNames.Of(plan.Target), plan.Token, plan.SeriesCount,
                plan.Moves.Where(move => move.Problem is null).Select(move => new ArrangementMoveDto(move.SeriesId, move.Title, move.From, move.To, move.Files.Count,
                    move.Files.Where(file => file.Loose).Select(file => file.Source).ToList(), move.Joins)).ToList(),
                plan.Moves.Where(move => move.Problem is not null).Select(move => new ArrangementProblemDto(move.Title, move.From, move.To, move.Problem!, null)).ToList()));
        });

        admin.MapPut("", async (string id, HttpContext context, FolderArrangement arrangement) =>
        {
            await arrangement.SaveTargetAsync(id, Target((await Http.ReadJsonAsync<ArrangementTargetDto>(context)).Target), context.RequestAborted);
            return TypedResults.NoContent();
        });

        // both in the background (202)
        admin.MapPost("", async (string id, HttpContext context, FolderArrangement arrangement) =>
        {
            var body = await Http.ReadJsonAsync<ArrangementStartDto>(context);
            await arrangement.StartAsync(id, Target(body.Target), body.Token ?? "", body.LeaveOut ?? [], context.RequestAborted);
            return TypedResults.Accepted((string?)null);
        });
        admin.MapPost("/{run:long}/undo", async (string id, long run, HttpContext context, FolderArrangement arrangement) =>
        {
            await arrangement.UndoAsync(id, run, context.RequestAborted);
            return TypedResults.Accepted((string?)null);
        });
    }

    private static FolderTarget Target(string? name) => EnumNames.ParseFolderTarget(name) is var target && EnumNames.Of(target) == name
        ? target
        : throw ServiceException.BadRequest("The structure is NONE, SERIES or AUTHOR_SERIES");

    private static async Task<FolderRules> RulesAsync(HttpContext context)
    {
        var body = await Http.ReadJsonAsync<FolderRulesDto>(context);
        return new FolderRules((body.Levels ?? new Dictionary<int, IReadOnlyList<string>>()).ToDictionary(depth => depth.Key, IReadOnlyList<FolderKind> (depth) => (depth.Value ?? []).Select(Kind).ToList()),
            (body.Marks ?? new Dictionary<string, string>()).ToDictionary(mark => mark.Key, mark => Kind(mark.Value), StringComparer.Ordinal));
    }

    private static FolderKind Kind(string? name) => EnumNames.ParseFolderKind(name) is var kind && EnumNames.Of(kind) == name
        ? kind
        : throw ServiceException.BadRequest("A folder is a GROUP, an AUTHOR or a SERIES");
}
