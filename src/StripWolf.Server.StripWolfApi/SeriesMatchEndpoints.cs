using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Formats.Catalogues;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// "Find in catalogue" for a series, for admins (docs/isbn-lookup.md, docs/stripwolf-api.md "Find in catalogue"): the volumes of
/// Metron or the Grand Comics Database named like the series, the series' books lined up with a volume's issues (changes nothing), matching them, forgetting the
/// match, and the catalogue's cover images (the page's own origin only shows images of the server)
/// </summary>
public static class SeriesMatchEndpoints
{
    /// <summary>The most books one match request may name</summary>
    public const int MaxBooks = SeriesMatchService.MaxBooks;

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Api.AdminPrefix + "/series/{id}/catalogue-match").RequireAuthorization(Policies.Admin);

        group.MapGet("/volumes", async (string id, HttpContext context, SeriesMatchService service, string? catalogue, string? name) =>
        {
            var user = context.CurrentUser();
            var result = await service.VolumesAsync(id, string.IsNullOrEmpty(catalogue) ? null : Catalogue(catalogue), name, user.Id, user.Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new SeriesVolumesDto(result.Source, [.. result.Sources], result.Name, result.Year, result.CanSearch, result.Volumes.Select(ToDto).ToList(), result.Suggested?.Id,
                ToDto(result.Matched), result.Unavailable.Select(ToDto).ToList()));
        });

        group.MapGet("/issues", async (string id, HttpContext context, SeriesMatchService service, string? catalogue, string? volume_id) =>
        {
            var source = Catalogue(catalogue);
            var volumeId = VolumeId(volume_id);
            var user = context.CurrentUser();
            var result = await service.PreviewAsync(id, source, volumeId, user.Id, user.Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new SeriesMatchPreviewDto(result.Source, result.VolumeId, result.IssueCount,
                result.Rows.Select(row => new SeriesMatchRowDto(row.Book.Id, row.Book.Name, row.Book.Metadata.Number, row.Book.Metadata.Title,
                    row.Book.Metadata.ReleaseDate, row.Book.ThumbnailId, ToDto(row.Issue), row.Reason, [.. row.Fills], row.Ticked,
                    row.Current is { } current ? new BookCatalogueMatchDto(current.Source, current.VolumeId, current.IssueId, current.State, [.. current.Fields], current.ByPerson) : null))
                    .ToList(),
                result.Missing.Select(issue => ToDto(issue)!).ToList(), ToDto(result.Matched), result.Unavailable.Select(ToDto).ToList()));
        });

        group.MapPost("", async (string id, HttpContext context, SeriesMatchService service) =>
        {
            var body = await Http.ReadJsonAsync<SeriesMatchApplyDto>(context);
            if (body.Volume is not { } volume || string.IsNullOrWhiteSpace(volume.Name)
                || volume.Name.Length > CatalogueSearchQuery.MaxLength)
            {
                throw ServiceException.BadRequest("volume must name a volume of a catalogue with its name");
            }
            if (body.Books is not { Count: > 0 and <= MaxBooks } books || books.Any(b => string.IsNullOrEmpty(b.BookId) || (b.IssueId is { } issue && !IsId(issue))))
            {
                throw ServiceException.BadRequest($"books must name 1 to {MaxBooks} books, each with an issue id or none");
            }
            var user = context.CurrentUser();
            var result = await service.ApplyAsync(id, new CatalogueVolume(Catalogue(volume.Catalogue), VolumeId(volume.Id), volume.Name.Trim(),
                volume.YearBegan, volume.YearEnd, volume.IssueCount, volume.Publisher, volume.Type), [.. books.Select(b => (b.BookId, b.IssueId))], user.Id, user.Access,
                context.RequestAborted) ?? throw ServiceException.NotFound();
            return TypedResults.Ok(new SeriesMatchResultDto(result.Matched, result.Pending, result.Skipped));
        });

        group.MapGet("/titles", async (string id, HttpContext context, SeriesMatchService service) =>
        {
            var user = context.CurrentUser();
            var review = await service.TitlesAsync(id, user.Id, user.Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new SeriesTitleReviewDto([.. review.Languages], [.. review.Catalogues], review.SearchesInBackground, review.LooksUpDetails,
                review.Rows.Select(row => new SeriesTitleRowDto(row.Book.Id, row.Book.Name, row.Book.Metadata.Number, row.Book.Metadata.Title, row.Book.ThumbnailId,
                    row.Book.Metadata.Isbn, row.Book.Metadata.IsbnSource, row.Search?.Result, row.Search?.Isbn, row.Search?.Score, row.Search?.SearchedDate)).ToList()));
        });

        group.MapPost("/titles", async (string id, HttpContext context, SeriesMatchService service) =>
        {
            var body = await Http.ReadJsonAsync<SeriesTitleApplyDto>(context);
            if (body.Books is not { Count: > 0 and <= MaxBooks } books || books.Any(b => string.IsNullOrEmpty(b.BookId) || string.IsNullOrEmpty(b.Isbn)))
            {
                throw ServiceException.BadRequest($"books must name 1 to {MaxBooks} books, each with an ISBN");
            }
            var user = context.CurrentUser();
            var applied = await service.ApplyTitlesAsync(id, [.. books.Select(b => (b.BookId, b.Isbn))], user.Id, user.Access, context.RequestAborted)
                ?? throw ServiceException.NotFound();
            return TypedResults.Ok(new SeriesTitleResultDto(applied));
        });

        group.MapDelete("", async (string id, HttpContext context, SeriesMatchService service) =>
        {
            var user = context.CurrentUser();
            return await service.ForgetAsync(id, user.Id, user.Access, context.RequestAborted) ? Results.NoContent() : Results.NotFound();
        });

        // a catalogue's cover, small, through the server: the browser page may only show the server's own images
        app.MapGet(Api.AdminPrefix + "/catalogue-covers", async (HttpContext context, SeriesMatchService service, string? url) =>
        {
            if (string.IsNullOrEmpty(url))
            {
                throw ServiceException.BadRequest("url is required");
            }
            using var buffer = new MemoryStream();
            if (!await service.WriteCoverAsync(url, buffer, context.RequestAborted))
            {
                return Results.NotFound();
            }
            context.Response.Headers.CacheControl = "private, max-age=86400";
            return Results.Bytes(buffer.ToArray(), "image/jpeg");
        }).RequireAuthorization(Policies.Admin);
    }

    private static string Catalogue(string? name) => LookupSources.Parse(name) is { } source && SeriesMatchService.Sources.Contains(source)
        ? source : throw ServiceException.BadRequest($"catalogue must be one of {string.Join(", ", SeriesMatchService.Sources)}");

    private static string VolumeId(string? id) => id is not null && IsId(id) ? id : throw ServiceException.BadRequest("Not a volume id");

    private static bool IsId(string id) => id.Length is > 0 and <= 12 && id.All(char.IsAsciiDigit);

    private static CatalogueVolumeDto ToDto(CatalogueVolume volume) =>
        new(volume.Source, volume.Id, volume.Name, volume.YearBegan, volume.YearEnd, volume.IssueCount, volume.Publisher, volume.Type,
            volume.Binding, volume.Language, LookupSources.VolumeUrl(volume.Source, volume.Id));

    private static SeriesCatalogueMatchDto? ToDto(SeriesCatalogueMatch? match) =>
        match is null ? null : new SeriesCatalogueMatchDto(match.Source, match.VolumeId, match.VolumeName, match.YearBegan, match.MatchedDate, match.ListOnly);

    private static CatalogueIssueDto? ToDto(CatalogueIssue? issue) => issue is null ? null : new CatalogueIssueDto(issue.Id, issue.Number, issue.CoverDate, issue.ImageUrl);

    private static IsbnUnavailableCatalogueDto ToDto(UnavailableCatalogue catalogue) => new(catalogue.Source, catalogue.Reason, catalogue.Problem, catalogue.Until);
}
