using StripWolf.Server.Application.Covers;
using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Formats.Images;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// Chosen covers (docs/stripwolf-api.md, "Covers"): <c>GET/PUT books/{id}/cover</c> (the cover page and the part of it the generated
/// cover is made from) and <c>GET/PUT series/{id}/cover</c> (the book whose cover a series shows) and
/// <c>POST covers/automatic</c> (many books back to the automatic cover). Reading is open to everyone who sees
/// the book or series, changing needs an admin (like uploading a poster).
/// </summary>
public static class CoverEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/stripwolf/v1");

        group.MapGet("/books/{id}/cover", async Task<IResult> (string id, HttpContext context, CoverService covers) =>
        {
            int? page = int.TryParse(context.Request.Query["page"], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : null;
            var state = await covers.GetBookCoverAsync(id, context.CurrentUser().Access, context.RequestAborted, page);
            return state is null ? ApiErrorResult.NotFound() : TypedResults.Ok(ToDto(state));
        });

        group.MapPut("/books/{id}/cover", async Task<IResult> (string id, HttpContext context, CoverService covers) =>
        {
            var body = await Http.ReadJsonAsync<BookCoverUpdateDto>(context);
            CoverCrop? crop = null;
            switch (body.Mode)
            {
                case BookCoverModes.Automatic:
                case BookCoverModes.WholePage:
                    break;
                case BookCoverModes.Crop:
                    crop = body.Crop is { } area ? new CoverCrop(area.Left, area.Top, area.Width, area.Height) : null;
                    if (crop is not { IsValid: true })
                    {
                        throw ServiceException.BadRequest("crop must lie inside the page and be at least 5 % wide and high");
                    }
                    break;
                default:
                    throw ServiceException.BadRequest($"mode must be {BookCoverModes.Automatic}, {BookCoverModes.WholePage} or {BookCoverModes.Crop}");
            }
            var user = context.CurrentUser();
            switch (await covers.SetBookCoverAsync(id, body.Page, body.Mode == BookCoverModes.Automatic, crop, user.Access, context.RequestAborted))
            {
                case null:
                    return ApiErrorResult.NotFound();
                case false:
                    throw new ServiceException(ServiceError.Conflict, "The cover could not be made: the book's file or page cannot be read");
            }
            var state = await covers.GetBookCoverAsync(id, user.Access, context.RequestAborted);
            return state is null ? ApiErrorResult.NotFound() : TypedResults.Ok(ToDto(state));
        }).RequireAuthorization(Policies.Admin);

        group.MapGet("/series/{id}/cover", async Task<IResult> (string id, HttpContext context, ISeriesRepository series, CoverService covers) =>
        {
            if (await series.GetLibraryIdAsync(id, context.CurrentUser().Access, context.RequestAborted) is null)
            {
                return ApiErrorResult.NotFound();
            }
            return TypedResults.Ok(new SeriesCoverDto(await covers.GetSeriesCoverBookAsync(id, context.RequestAborted)));
        });

        group.MapPut("/series/{id}/cover", async Task<IResult> (string id, HttpContext context, ISeriesRepository series, CoverService covers) =>
        {
            if (await series.GetLibraryIdAsync(id, context.CurrentUser().Access, context.RequestAborted) is null)
            {
                return ApiErrorResult.NotFound();
            }
            var body = await Http.ReadJsonAsync<SeriesCoverDto>(context);
            var bookId = string.IsNullOrEmpty(body.BookId) ? null : body.BookId;
            if (!await covers.SetSeriesCoverBookAsync(id, bookId, context.RequestAborted))
            {
                throw ServiceException.BadRequest("bookId must be one of the series' books");
            }
            return TypedResults.Ok(new SeriesCoverDto(bookId));
        }).RequireAuthorization(Policies.Admin);

        group.MapPost("/covers/automatic", async Task<IResult> (HttpContext context, CoverService covers) =>
        {
            var body = await Http.ReadJsonAsync<AutomaticCoversDto>(context);
            var bookIds = body.BookIds ?? [];
            var seriesIds = body.SeriesIds ?? [];
            if (bookIds.Count + seriesIds.Count is 0 or > MaxAutomaticIds)
            {
                throw ServiceException.BadRequest($"bookIds and seriesIds must hold 1 to {MaxAutomaticIds} ids together");
            }
            var user = context.CurrentUser();
            var queued = await covers.QueueAutomaticCoversAsync(bookIds, seriesIds, user.Id, user.Access, context.RequestAborted);
            return TypedResults.Accepted((string?)null, new AutomaticCoversResultDto(queued));
        }).RequireAuthorization(Policies.Admin);
    }

    /// <summary>Most ids (books and series together) one <c>POST covers/automatic</c> takes</summary>
    private const int MaxAutomaticIds = 1000;

    private static BookCoverDto ToDto(BookCoverState state) => new(
        state.Page,
        !state.Chosen ? BookCoverModes.Automatic : state.Crop is null ? BookCoverModes.WholePage : BookCoverModes.Crop,
        ToDto(state.Crop),
        ToDto(state.AutomaticCrop));

    private static CoverCropDto? ToDto(CoverCrop? crop) => crop is null ? null : new CoverCropDto(crop.Left, crop.Top, crop.Width, crop.Height);
}
