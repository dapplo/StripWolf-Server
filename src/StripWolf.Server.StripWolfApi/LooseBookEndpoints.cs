using StripWolf.Formats.Naming;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// Loose books, for admins (docs/loose-books.md, docs/stripwolf-api.md "Loose books"): the books in a library's root or one-shots
/// folder with the series each may join, joining them (one by one, or every sure one) and taking them out again. A join changes no
/// file: the server shows the book in the series.
/// </summary>
public static class LooseBookEndpoints
{
    /// <summary>The most books one join request may name</summary>
    public const int MaxJoins = 1000;

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Api.AdminPrefix + "/loose-books").RequireAuthorization(Policies.Admin);

        group.MapGet("", async (HttpContext context, LooseBookService service, ILibraryRepository libraries, string? library_id) =>
        {
            var library = await LibraryAsync(context, libraries, library_id);
            var suggestions = await service.SuggestAsync(library.Id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new LooseBooksDto(suggestions.Select(suggestion => ToDto(library, suggestion)).ToList(), suggestions.Count(LooseBookService.IsSure)));
        });

        group.MapGet("/series", async (HttpContext context, IImportRepository imports, ILibraryRepository libraries, string? library_id) =>
        {
            var library = await LibraryAsync(context, libraries, library_id);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok((await imports.SeriesAsync(library.Id, context.RequestAborted))
                .Select(entry => new LooseBookSeriesDto(entry.Candidate.Id, entry.Candidate.Title))
                .OrderBy(series => series.Title, StringComparer.CurrentCultureIgnoreCase)
                .ToList());
        });

        group.MapPost("/join", async (HttpContext context, LooseBookService service, ILibraryRepository libraries, string? library_id) =>
        {
            var library = await LibraryAsync(context, libraries, library_id);
            var body = await Http.ReadJsonAsync<LooseBookJoinRequestDto>(context);
            if (body.Joins is not { Count: > 0 and <= MaxJoins } joins || joins.Any(join => string.IsNullOrEmpty(join.BookId) || string.IsNullOrEmpty(join.SeriesId)))
            {
                throw ServiceException.BadRequest($"joins must name 1 to {MaxJoins} books, each with a seriesId");
            }
            var user = context.CurrentUser();
            var result = await service.JoinAsync(library.Id, joins.Select(join => (join.BookId, join.SeriesId)).ToList(), user.Id, user.Access, context.RequestAborted)
                ?? throw ServiceException.NotFound();
            return TypedResults.Ok(new LooseBookJoinResultDto(result.Joined, result.Skipped));
        });

        group.MapPost("/join-sure", async (HttpContext context, LooseBookService service, ILibraryRepository libraries, string? library_id) =>
        {
            var library = await LibraryAsync(context, libraries, library_id);
            var user = context.CurrentUser();
            var result = await service.JoinSureAsync(library.Id, user.Id, user.Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            return TypedResults.Ok(new LooseBookJoinResultDto(result.Joined, result.Skipped));
        });

        group.MapGet("/joins", async (HttpContext context, LooseBookService service, ILibraryRepository libraries, string? library_id) =>
        {
            var library = await LibraryAsync(context, libraries, library_id);
            var joins = await service.JoinsAsync(library.Id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(joins.Select(join => new LooseBookJoinDto(join.BookUrl, Relative(library, join.BookUrl), join.BookId, join.BookName, join.SeriesId,
                join.SeriesTitle, join.JoinedDate)).ToList());
        });

        group.MapDelete("/joins", async (HttpContext context, LooseBookService service, ILibraryRepository libraries, string? library_id, string? path) =>
        {
            var library = await LibraryAsync(context, libraries, library_id);
            if (string.IsNullOrEmpty(path) || !await service.UnjoinAsync(library.Id, path, context.CurrentUser().Access, context.RequestAborted))
            {
                throw ServiceException.NotFound();
            }
            return TypedResults.NoContent();
        });
    }

    private static async Task<Library> LibraryAsync(HttpContext context, ILibraryRepository libraries, string? libraryId)
    {
        if (string.IsNullOrEmpty(libraryId))
        {
            throw ServiceException.BadRequest("library_id is required");
        }
        return await libraries.GetAsync(libraryId, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
    }

    private static LooseBookDto ToDto(Library library, LooseBookSuggestion suggestion)
    {
        var book = suggestion.Book;
        var target = suggestion.Plan.Target;
        var twin = suggestion.Twin;
        var sure = LooseBookService.IsSure(suggestion);
        var reason = sure ? null : twin?.Reason ?? suggestion.Plan.Reason;
        var spelling = target?.Series;
        var rules = NamingRules.For(library.NamingLanguages);
        var sources = spelling is null
            ? []
            : suggestion.Clues.Where(clue => clue.Series is { } series && ImportPlanner.Key(series, rules) == ImportPlanner.Key(spelling, rules))
                .Select(clue => clue.Source).Distinct().ToList();
        return new LooseBookDto(book.BookId, book.SeriesId, book.Name, Relative(library, book.Url), target?.SeriesId, spelling, target?.Number, sure, reason, sources,
            twin is null ? null : new LooseBookTwinDto(twin.BookId, twin.Name, twin.SeriesId, twin.SeriesTitle, twin.Reason));
    }

    private static string Relative(Library library, string path) => Path.GetRelativePath(library.Root, path).Replace('\\', '/');
}
