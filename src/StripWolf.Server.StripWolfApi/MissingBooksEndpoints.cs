using StripWolf.Formats.Catalogues;
using StripWolf.Server.Application.MissingBooks;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// Missing books, for admins (docs/missing-books.md, docs/stripwolf-api.md "Missing books"): the series with gaps in their numbers and what
/// the remote servers have of them, looking one up at once, marking it complete or numbers as not missing, and retrieving books
/// </summary>
public static class MissingBooksEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Api.AdminPrefix + "/missing-books").RequireAuthorization(Policies.Admin);

        group.MapGet("", async (HttpContext context, MissingBooksService service, ILibraryRepository libraries, string? library_id) =>
        {
            var access = context.CurrentUser().Access;
            var libraryId = string.IsNullOrEmpty(library_id) ? null : library_id;
            if (libraryId is not null && await libraries.GetAsync(libraryId, access, context.RequestAborted) is null)
            {
                throw ServiceException.NotFound();
            }
            var overview = await service.ListAsync(libraryId, access, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new MissingBooksDto(overview.Series.Select(ToDto).ToList(),
                ToDto(overview.Remotes, overview.Unreachable), overview.ToCheck));
        });

        group.MapGet("/{seriesId}", async (string seriesId, HttpContext context, MissingBooksService service) =>
        {
            var found = await service.OfSeriesAsync(seriesId, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new SeriesMissingDto(found.Choice.Complete, [.. found.Choice.Ignored], found.Numbers is { } numbers ? ToDto(numbers) : null,
                found.Catalogue is { } catalogue
                    ? new CatalogueMissingDto(catalogue.Volume.Source, catalogue.Volume.VolumeId, catalogue.Volume.VolumeName, catalogue.Volume.YearBegan, catalogue.CheckedDate,
                        catalogue.IssueCount, ToDto(catalogue.Missing), ToDto(catalogue.Announced), catalogue.Volume.ListOnly,
                        LookupSources.VolumeUrl(catalogue.Volume.Source, catalogue.Volume.VolumeId))
                    : null,
                ToDto(found.Remotes, found.Unreachable, found.Checks)));
        });

        group.MapPut("/{seriesId}", async (string seriesId, HttpContext context, MissingBooksService service) =>
        {
            var body = await Http.ReadJsonAsync<MissingChoiceDto>(context);
            var ignored = body.Ignored ?? [];
            if (ignored.Count > GapFinder.MaxNumber || ignored.Any(number => number is < 1 or > GapFinder.MaxNumber))
            {
                throw ServiceException.BadRequest($"ignored must hold numbers from 1 to {GapFinder.MaxNumber}");
            }
            return await service.ChooseAsync(seriesId, new MissingChoice(body.Complete, ignored), context.CurrentUser().Access, context.RequestAborted)
                ? TypedResults.NoContent() : throw ServiceException.NotFound();
        });

        group.MapPost("/{seriesId}/check", async (string seriesId, HttpContext context, MissingBooksService service) =>
            await service.CheckNowAsync(seriesId, context.CurrentUser().Access, context.RequestAborted) ? TypedResults.Accepted((string?)null) : throw ServiceException.NotFound());

        group.MapPost("/{seriesId}/retrieve", async (string seriesId, HttpContext context, MissingBooksService service) =>
        {
            var body = await Http.ReadJsonAsync<MissingRetrieveDto>(context);
            if (body.Books is not { Count: > 0 and <= RemoteImportService.MaxPick } books || books.Any(book => string.IsNullOrEmpty(book.RemoteId) || string.IsNullOrEmpty(book.BookId)))
            {
                throw ServiceException.BadRequest($"books must name 1 to {RemoteImportService.MaxPick} books, each with remoteId and bookId");
            }
            var added = await RemoteSyncEndpoints.Remote(() => service.RetrieveAsync(seriesId, books.Select(book => (book.RemoteId, book.BookId)).ToList(),
                context.CurrentUser().Access, context.RequestAborted)) ?? throw ServiceException.NotFound();
            return TypedResults.Ok(added.Select(RemoteImportEndpoints.ToDto).ToList());
        });
    }

    private static List<MissingRemoteDto> ToDto(IReadOnlyList<RemoteServer> remotes, IReadOnlyDictionary<string, string> unreachable,
        IReadOnlyList<MissingRemoteCheck>? checks = null) =>
        remotes.Select(remote => new MissingRemoteDto(remote.Id, remote.Name, unreachable.GetValueOrDefault(remote.Id),
            checks?.FirstOrDefault(check => check.RemoteId == remote.Id)?.CheckedDate)).ToList();

    private static List<CatalogueMissingIssueDto> ToDto(IReadOnlyList<CatalogueIssue> issues) =>
        issues.Select(issue => new CatalogueMissingIssueDto(issue.Number, issue.CoverDate)).ToList();

    private static MissingSeriesDto ToDto(MissingSeries row) => new(row.Series.SeriesId, row.Series.LibraryId, row.Series.Title, row.Series.Books, row.Gaps.First, row.Gaps.Last,
        [.. row.Missing], [.. row.Choice.Ignored], row.Choice.Complete,
        row.Books.Select(book => new MissingFoundDto(book.RemoteId, book.BookId, book.Number, book.Title, book.FileName, book.Size, book.ImportState, book.ImportError, book.RemoteLibrary)).ToList(),
        row.CheckedDate, row.Error, row.Checking);
}
