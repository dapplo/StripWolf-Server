namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// <c>/api/stripwolf/v1/page-hashes</c> (admin only): Komga's page-hash endpoints with the StripWolf fields, plus
/// <c>DELETE {hash}</c> to forget a decision (docs/stripwolf-api.md, "Repeated pages")
/// </summary>
public static class PageHashEndpoints
{
    /// <summary><c>library_id</c>: the images on a page of that library; null when not given</summary>
    private static string? LibraryId(HttpContext context) => context.Request.Query["library_id"].ToString() is { Length: > 0 } id ? id : null;

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Api.AdminPrefix + "/page-hashes").RequireAuthorization(Policies.Admin);

        group.MapGet("", async (HttpContext context, IPageHashRepository pageHashes) =>
        {
            var actions = Http.Values(context, "action");
            foreach (var action in actions)
            {
                PageHashService.ParseAction(action);
            }
            context.Response.Headers.CacheControl = "no-store";
            var page = await pageHashes.ListKnownAsync(actions.Count > 0 ? actions : null, Http.Paging(context), LibraryId(context), context.RequestAborted);
            return TypedResults.Ok(page.ToDto(known => new PageHashKnownDto(known.Hash, known.Size, known.Action, known.DeleteCount, known.MatchCount,
                known.Created, known.LastModified, known.BookId, known.PageNumber, known.MediaType, known.Width, known.Height)));
        });

        group.MapGet("/unknown", async (HttpContext context, IPageHashRepository pageHashes, PageHashService service) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var page = await pageHashes.ListUnknownAsync(service.MinBooks, Http.Paging(context), LibraryId(context), context.RequestAborted);
            return TypedResults.Ok(page.ToDto(unknown => new PageHashUnknownDto(unknown.Hash, unknown.Size, unknown.MatchCount, unknown.BookCount,
                unknown.SeriesCount, unknown.BookId, unknown.PageNumber, unknown.MediaType, unknown.Width, unknown.Height)));
        });

        group.MapGet("/{pageHash}", async (string pageHash, HttpContext context, IPageHashRepository pageHashes) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var page = await pageHashes.ListMatchesAsync(PageHashService.ParseHash(pageHash), Http.Paging(context), context.RequestAborted);
            return TypedResults.Ok(page.ToDto(match => new PageHashMatchDto(match.BookId, match.Url, match.PageNumber, "", match.FileSize,
                match.MediaType, match.SeriesId, match.SeriesTitle, match.BookTitle, match.LibraryId, match.Skipped)));
        });

        group.MapGet("/{pageHash}/thumbnail", (string pageHash, HttpContext context, IPageHashRepository pageHashes, PageService pages) =>
            WriteImageAsync(context, PageHashService.ParseHash(pageHash), thumbnail: true, pageHashes, pages));

        group.MapGet("/unknown/{pageHash}/thumbnail", (string pageHash, HttpContext context, IPageHashRepository pageHashes, PageService pages) =>
            WriteImageAsync(context, PageHashService.ParseHash(pageHash), thumbnail: context.Request.Query.ContainsKey("resize"), pageHashes, pages));

        group.MapPut("", async (HttpContext context, IPageHashRepository pageHashes) =>
        {
            var body = await Http.ReadJsonAsync<PageHashCreationDto>(context);
            await pageHashes.SetKnownAsync(PageHashService.ParseHash(body.Hash), body.Size, PageHashService.ParseAction(body.Action), context.RequestAborted);
            return Results.StatusCode(StatusCodes.Status202Accepted);
        });

        group.MapDelete("/{pageHash}", async (string pageHash, HttpContext context, IPageHashRepository pageHashes) =>
            await pageHashes.DeleteKnownAsync(PageHashService.ParseHash(pageHash), context.RequestAborted) ? Results.NoContent() : ApiErrorResult.NotFound());

        group.MapPost("/{pageHash}/delete-all", async (string pageHash, HttpContext context, PageHashService service) =>
        {
            await service.SkipEverywhereAsync(PageHashService.ParseHash(pageHash), context.RequestAborted);
            return Results.StatusCode(StatusCodes.Status202Accepted);
        });

        group.MapPost("/{pageHash}/delete-match", async (string pageHash, HttpContext context) =>
        {
            PageHashService.ParseHash(pageHash);
            // as the Komga API: files are never changed, and a single page is not skipped either
            _ = await Http.ReadJsonAsync<PageHashMatchDto>(context);
            return Results.StatusCode(StatusCodes.Status202Accepted);
        });
    }

    /// <summary>A page with the image: its thumbnail, or the page itself; 404 when no book of a library with hashPages has it</summary>
    private static async Task<IResult> WriteImageAsync(HttpContext context, string hash, bool thumbnail, IPageHashRepository pageHashes, PageService pages)
    {
        if (await pageHashes.FindPageAsync(hash, context.RequestAborted) is not { } sample)
        {
            return ApiErrorResult.NotFound();
        }
        var (book, info, error) = await pages.FindPageAsync(sample.BookId, sample.Number, context.CurrentUser().Access, context.RequestAborted);
        if (error is not null)
        {
            return error;
        }
        if (thumbnail)
        {
            await pages.WritePageThumbnailAsync(context, book!, info!);
        }
        else
        {
            await pages.WritePageAsync(context, book!, info!, null, contentNegotiation: true);
        }
        return Results.Empty;
    }
}
