namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// Moving books to another series of their library, for admins (docs/loose-books.md, docs/stripwolf-api.md "Moving books to another
/// series"). No file is touched. Done before the answer is sent, not queued.
/// </summary>
public static class BookMoveEndpoints
{
    /// <summary>The most books one request may name</summary>
    public const int MaxBooks = 1000;

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Api.AdminPrefix + "/books/move").RequireAuthorization(Policies.Admin);

        group.MapPost("/options", async (HttpContext context, BookMoveService service) =>
        {
            var body = await Http.ReadJsonAsync<BookMoveOptionsRequestDto>(context);
            var options = await service.OptionsAsync(Checked(body.BookIds), context.CurrentUser().Access, context.RequestAborted);
            return TypedResults.Ok(new BookMoveOptionsDto([.. options.LibraryIds],
                options.Series.Select(series => new BookMoveSeriesDto(series.Id, series.Title, series.Folder)).ToList(), options.AwayFromFolder));
        });

        group.MapPost("", async (HttpContext context, BookMoveService service) =>
        {
            var body = await Http.ReadJsonAsync<BookMoveRequestDto>(context);
            var user = context.CurrentUser();
            var result = await service.MoveAsync(Checked(body.BookIds), string.IsNullOrEmpty(body.SeriesId) ? null : body.SeriesId, user.Id, user.Access, context.RequestAborted)
                ?? throw ServiceException.NotFound("The books' library has no such series");
            return TypedResults.Ok(new BookMoveResultDto(result.Moved, result.Skipped));
        });
    }

    private static List<string> Checked(List<string>? bookIds) =>
        bookIds is { Count: > 0 and <= MaxBooks } && !bookIds.Any(string.IsNullOrEmpty)
            ? bookIds.Distinct(StringComparer.Ordinal).ToList()
            : throw ServiceException.BadRequest($"bookIds must name 1 to {MaxBooks} books");
}
