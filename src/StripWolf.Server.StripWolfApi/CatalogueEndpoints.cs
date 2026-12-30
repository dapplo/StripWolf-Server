using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Formats.Catalogues;
using AuthorDto = StripWolf.Server.Contracts.Komga.AuthorDto;
using WebLinkDto = StripWolf.Server.Contracts.Komga.WebLinkDto;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// The online catalogues, for admins (docs/isbn-lookup.md, docs/stripwolf-api.md "ISBN lookup"): looking up a book by its ISBN, searching by
/// title ("Fetch details"), one record, and how the catalogues answer
/// </summary>
public static class CatalogueEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Api.Prefix);
        var admin = app.MapGroup(Api.AdminPrefix).RequireAuthorization(Policies.Admin);

        // fills a book's empty metadata from the online catalogues by its ISBN now (docs/stripwolf-api.md, "ISBN lookup")
        group.MapPost("/books/{id}/isbn-lookup", async (string id, HttpContext context, IBookRepository books, IsbnLookupService isbnLookup) =>
        {
            _ = await books.GetFileInfoAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            var result = await isbnLookup.LookupBookAsync(id, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new IsbnLookupResultDto(result.Result, result.Fields, result.Sources, result.FieldSources)
            {
                Unavailable = result.Unavailable.Select(UnavailableDto).ToList(),
            });
        }).RequireAuthorization(Policies.Admin);

        // the book's last ISBN lookup: what was filled from which catalogue (docs/stripwolf-api.md, "ISBN lookup"); 204 when never looked up
        group.MapGet("/books/{id}/isbn-lookup", async Task<IResult> (string id, HttpContext context, IBookRepository books) =>
        {
            _ = await books.GetFileInfoAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            context.Response.Headers.CacheControl = "no-store";
            return await BookIdentification.IsbnLookupAsync(id, context) is { } lookup ? TypedResults.Ok(lookup) : TypedResults.NoContent();
        }).RequireAuthorization(Policies.Admin);

        // "Fetch details": the editions of the book's album its language's national library knows, by title (docs/stripwolf-api.md,
        // "ISBN lookup"); sends the title words to the catalogue, changes nothing
        group.MapGet("/books/{id}/catalogue-search", async (string id, HttpContext context, CatalogueSearchService search) =>
        {
            var user = context.CurrentUser();
            var q = context.Request.Query;
            CatalogueSearchQuery? query = q.ContainsKey("title") || q.ContainsKey("series") || q.ContainsKey("number")
                ? new CatalogueSearchQuery(q["title"].ToString(), q["series"].ToString(), q["number"].ToString())
                : null;
            var result = await search.SearchAsync(id, query, user.Id, user.Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new CatalogueSearchDto(
                new CatalogueSearchQueryDto(result.Query.Title, result.Query.Series, result.Query.Number),
                result.Catalogues,
                result.Candidates.Select(c => new CatalogueCandidateDto(c.Isbn, c.Record.Source, c.Record.Title, c.Record.Series, c.Record.Number,
                    c.Record.Publisher, c.Record.ReleaseDate, c.Record.Language, c.Record.Authors.Select(a => new AuthorDto(a.Name, a.Role)).ToList(), c.Score)
                {
                    RecordId = c.RecordId,
                }).ToList())
            {
                Unavailable = result.Unavailable.Select(UnavailableDto).ToList(),
            });
        }).RequireAuthorization(Policies.Admin);

        // what the catalogues know about an ISBN, merged as a lookup would fill a book, without changing one (docs/stripwolf-api.md,
        // "ISBN lookup")
        group.MapGet("/isbn-lookup/{isbn}", async (string isbn, HttpContext context, IsbnLookupService isbnLookup) =>
        {
            var code = global::StripWolf.Formats.Identifiers.Isbn.Normalize(isbn) ?? throw ServiceException.BadRequest("Not an ISBN");
            var details = await isbnLookup.DetailsAsync(code, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(DetailsDto(details));
        }).RequireAuthorization(Policies.Admin);

        // "Fetch details": the full record of a candidate known by its catalogue's own id (a Metron issue), as for an ISBN
        // (docs/stripwolf-api.md, "ISBN lookup"); changes nothing
        group.MapGet("/catalogue-records/{catalogue}/{id}", async (string catalogue, string id, HttpContext context, CatalogueSearchService search) =>
        {
            if (StripWolf.Formats.Catalogues.LookupSources.Parse(catalogue) != StripWolf.Formats.Catalogues.LookupSources.Metron)
            {
                throw ServiceException.BadRequest("Only METRON records can be asked for by id");
            }
            if (id.Length is 0 or > 12 || !id.All(char.IsAsciiDigit))
            {
                throw ServiceException.BadRequest("Not a record id");
            }
            var details = await search.RecordAsync(StripWolf.Formats.Catalogues.LookupSources.Metron, id, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(DetailsDto(details));
        }).RequireAuthorization(Policies.Admin);

        // how each online catalogue has answered since the start (docs/isbn-lookup.md, "Catalogue health")
        admin.MapGet("/isbn-lookup/catalogues", (HttpContext context, IBookCatalogues catalogues) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            // Metron is asked about issue UPCs ("UPC") besides the ISBN lists that name it
            return TypedResults.Ok(catalogues.Health().Select(h => new IsbnCatalogueDto(h.Source,
                h.Source == StripWolf.Formats.Catalogues.LookupSources.Metron ? [.. catalogues.Groups.PrefixesOf(h.Source), "UPC"] : catalogues.Groups.PrefixesOf(h.Source),
                CatalogueStatus.Status(h), h.Asked, h.Found, h.NotFound, h.Failed, h.Unreadable, h.RateLimited, h.ProblemsInARow,
                h.LastAsked, h.LastFound, h.LastProblem, h.LastProblemReason, h.BlockedUntil)).ToList());
        }).RequireAuthorization(Policies.Admin);
    }

    private static CatalogueDetailsDto DetailsDto(CatalogueDetails details)
    {
        var r = details.Record;
        return new CatalogueDetailsDto(details.Isbn, r is not null, r?.Title, r?.Series, r?.Number, r?.Publisher, r?.ReleaseDate, r?.Summary,
            r?.Language, r?.Authors.Select(a => new AuthorDto(a.Name, a.Role)).ToList() ?? [], details.Links.Select(l => new WebLinkDto(l.Label, l.Url)).ToList(),
            details.FieldSources)
        {
            Unavailable = details.Unavailable.Select(UnavailableDto).ToList(),
        };
    }

    internal static IsbnUnavailableCatalogueDto UnavailableDto(UnavailableCatalogue catalogue) =>
        new(catalogue.Source, catalogue.Reason, catalogue.Problem, catalogue.Until);
}
