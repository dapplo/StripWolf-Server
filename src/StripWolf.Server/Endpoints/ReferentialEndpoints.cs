using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence;
using StripWolf.Server.Persistence.Repositories;
using StripWolf.Server.Security;

namespace StripWolf.Server.Endpoints;

/// <summary>
/// Komga's ReferentialV1Controller (filter values) and <c>GET /api/v2/authors</c>. <c>library_id</c> may repeat; it narrows the
/// caller's access and never widens it. <c>collection_id</c>, <c>series_id</c> and <c>readlist_id</c> take one id (the first one).
/// </summary>
public static class ReferentialEndpoints
{
    private delegate Task<List<string>> Lookup(IReferentialRepository repository, ReferentialScope scope, LibraryAccess access, CancellationToken cancellationToken);

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1");
        Strings(group, "/genres", (r, s, a, c) => r.GenresAsync(s, a, c));
        Strings(group, "/sharing-labels", (r, s, a, c) => r.SharingLabelsAsync(s, a, c));
        Strings(group, "/tags", (r, s, a, c) => r.TagsAsync(s, a, c));
        Strings(group, "/tags/series", (r, s, a, c) => r.SeriesTagsAsync(s, a, c));
        Strings(group, "/tags/book", (r, s, a, c) => r.BookTagsAsync(s, a, c));
        Strings(group, "/publishers", (r, s, a, c) => r.PublishersAsync(s, a, c));
        Strings(group, "/languages", (r, s, a, c) => r.LanguagesAsync(s, a, c));
        Strings(group, "/age-ratings", (r, s, a, c) => r.AgeRatingsAsync(s, a, c));
        Strings(group, "/series/release-dates", (r, s, a, c) => r.ReleaseYearsAsync(s, a, c));

        // deprecated v1 authors: a plain list
        group.MapGet("/authors", async (HttpContext context, IReferentialRepository referential) =>
        {
            var (scope, access) = Scope(context);
            return TypedResults.Ok((await referential.AuthorsAsync(Search(context), null, scope, access, context.RequestAborted)).ToDto(author => author.ToDto()));
        });
        group.MapGet("/authors/names", async (HttpContext context, IReferentialRepository referential) =>
            TypedResults.Ok(await referential.AuthorNamesAsync(Search(context), context.CurrentUser().Access, context.RequestAborted)));
        group.MapGet("/authors/roles", async (HttpContext context, IReferentialRepository referential) =>
            TypedResults.Ok(await referential.AuthorRolesAsync(context.CurrentUser().Access, context.RequestAborted)));

        var v2 = app.MapGroup("/api/v2/authors");
        v2.MapGet("", async (HttpContext context, IReferentialRepository referential) =>
        {
            var (scope, access) = Scope(context);
            var role = context.Request.Query["role"].ToString();
            var authors = await referential.AuthorsAsync(Search(context), string.IsNullOrWhiteSpace(role) ? null : role, scope, access, context.RequestAborted);
            return TypedResults.Ok(Page(authors, Http.Paging(context, withSort: false)).ToDto(author => author.ToDto()));
        });
        v2.MapGet("/names", async (HttpContext context, IReferentialRepository referential) =>
        {
            var (scope, access) = Scope(context);
            var role = context.Request.Query["role"].ToString();
            var authors = await referential.AuthorsAsync(Search(context), string.IsNullOrWhiteSpace(role) ? null : role, scope, access, context.RequestAborted);
            return TypedResults.Ok(Page(authors.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), Http.Paging(context, withSort: false)).ToDto(name => name));
        });
        v2.MapGet("/roles", async (HttpContext context, IReferentialRepository referential) =>
        {
            var (scope, access) = Scope(context);
            var authors = await referential.AuthorsAsync(null, null, scope, access, context.RequestAborted);
            var roles = authors.Select(a => a.Role).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
            return TypedResults.Ok(Page(roles, Http.Paging(context, withSort: false)).ToDto(role => role));
        });
    }

    private static void Strings(RouteGroupBuilder group, string path, Lookup lookup)
    {
        group.MapGet(path, async (HttpContext context, IReferentialRepository referential) =>
        {
            var (scope, access) = Scope(context);
            return TypedResults.Ok(await lookup(referential, scope, access, context.RequestAborted));
        });
    }

    private static (ReferentialScope Scope, LibraryAccess Access) Scope(HttpContext context)
    {
        var libraryIds = Http.Values(context, "library_id");
        var scope = new ReferentialScope(
            CollectionId: First(context, "collection_id"),
            SeriesId: First(context, "series_id"),
            ReadListId: First(context, "readlist_id"));
        return (scope, context.CurrentUser().Access.Narrow(libraryIds.Count > 0 ? libraryIds : null));
    }

    private static string? First(HttpContext context, string name) => Http.Values(context, name).FirstOrDefault();

    private static string? Search(HttpContext context)
    {
        var search = context.Request.Query["search"].ToString();
        return string.IsNullOrWhiteSpace(search) || search.Length > 256 ? null : search;
    }

    /// <summary>Spring's paging over an in-memory list (the repository caps authors at 10 000)</summary>
    private static ResultPage<T> Page<T>(List<T> items, PageRequest page)
    {
        if (page.Unpaged)
        {
            return ResultPage.Create<T>(items, 0, Math.Max(items.Count, 20), items.Count, false);
        }
        var content = items.Skip(page.Page * page.Size).Take(page.Size).ToList();
        return ResultPage.Create<T>(content, page.Page, page.Size, items.Count, false);
    }
}
