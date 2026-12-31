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
            var library = await libraries.GetAsync(id, user.Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            var search = new SearchRequest(new AllOfCondition([
                new StringCondition(SearchField.LibraryId, SearchOperator.Is, id), new BooleanCondition(SearchField.Deleted, false)]), null);
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var folder in await series.FolderGroupsAsync(search, user.Id, user.Access, context.RequestAborted))
            {
                counts[folder.Group] = folder.Count;
                // the folders above it, which may hold no series themselves
                for (var above = folder.Group; above.Length > 0; above = FolderRules.Parent(above))
                {
                    counts.TryAdd(above, 0);
                }
            }
            var rules = library.FolderRules;
            return TypedResults.Ok(counts.OrderBy(folder => folder.Key, NaturalComparer.Instance).Select(folder => new SeriesFolderDto(folder.Key, folder.Value,
                folder.Key.Length > 0 && rules.KindOf(folder.Key) == FolderKind.Author ? FolderRules.PersonName(FolderRules.Name(folder.Key)) : null)).ToList());
        });

        var admin = app.MapGroup(Api.AdminPrefix + "/libraries/{id}/folder-rules").RequireAuthorization(Policies.Admin);

        admin.MapGet("", async (string id, HttpContext context, FolderStructure structure) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var overview = await structure.GetAsync(id, context.RequestAborted);
            var rules = new FolderRulesDto(EnumNames.Of(overview.Rules.Top), overview.Rules.Folders.ToDictionary(mark => mark.Key, mark => EnumNames.Of(mark.Value), StringComparer.Ordinal));
            return TypedResults.Ok(new FolderOverviewDto(rules, overview.Folders.Select(folder => new OuterFolderDto(folder.Path, folder.Folders, folder.Books)).ToList()));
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
    }

    private static async Task<FolderRules> RulesAsync(HttpContext context)
    {
        var body = await Http.ReadJsonAsync<FolderRulesDto>(context);
        return new FolderRules(Kind(body.TopFolders), (body.Marks ?? new Dictionary<string, string>()).ToDictionary(mark => mark.Key, mark => Kind(mark.Value), StringComparer.Ordinal));
    }

    private static FolderKind Kind(string? name) => EnumNames.ParseFolderKind(name) is var kind && EnumNames.Of(kind) == name
        ? kind
        : throw ServiceException.BadRequest("A folder is a GROUP, an AUTHOR or a SERIES");
}
