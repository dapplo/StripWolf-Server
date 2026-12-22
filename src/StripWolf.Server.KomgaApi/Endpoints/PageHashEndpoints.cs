namespace StripWolf.Server.KomgaApi.Endpoints;

/// <summary>
/// <c>/api/v1/page-hashes</c> as Komga's PageHashController (admin only): repeated page images of the libraries with
/// <c>hashPages</c> and the decisions on them. This server never changes a file: a DELETE action makes readers skip the page
/// (StripWolf API and browser), <c>delete-all</c> marks the image DELETE_MANUAL, and <c>delete-match</c> is accepted without effect
/// (docs/komga-compatibility.md).
/// </summary>
public static class PageHashEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/page-hashes").RequireAuthorization(Policies.Admin);

        group.MapGet("", async (HttpContext context, IPageHashRepository pageHashes) =>
        {
            var actions = Http.Values(context, "action");
            foreach (var action in actions)
            {
                PageHashService.ParseAction(action);
            }
            var page = await pageHashes.ListKnownAsync(actions.Count > 0 ? actions : null, Http.Paging(context), cancellationToken: context.RequestAborted);
            return TypedResults.Ok(page.ToDto(known => new PageHashKnownDto(known.Hash, known.Size, known.Action, known.DeleteCount, known.MatchCount,
                known.Created, known.LastModified)));
        });

        group.MapGet("/unknown", async (HttpContext context, IPageHashRepository pageHashes, PageHashService service) =>
        {
            var page = await pageHashes.ListUnknownAsync(service.MinBooks, Http.Paging(context), cancellationToken: context.RequestAborted);
            return TypedResults.Ok(page.ToDto(unknown => new PageHashUnknownDto(unknown.Hash, unknown.Size, unknown.MatchCount)));
        });

        group.MapGet("/{pageHash}", async (string pageHash, HttpContext context, IPageHashRepository pageHashes, PageReader reader) =>
        {
            var page = await pageHashes.ListMatchesAsync(PageHashService.ParseHash(pageHash), Http.Paging(context), context.RequestAborted);
            // the entry names are read from the books' files (docs/architecture.md, "Page rows")
            var names = new Dictionary<string, IReadOnlyDictionary<int, string>>(StringComparer.Ordinal);
            foreach (var bookId in page.Content.Select(match => match.BookId).Distinct())
            {
                names[bookId] = await reader.EntryNamesAsync(bookId, context.RequestAborted, readNext: false);
            }
            return TypedResults.Ok(page.ToDto(match => new PageHashMatchDto(match.BookId, match.Url, match.PageNumber,
                names[match.BookId].GetValueOrDefault(match.PageNumber, ""), match.FileSize, match.MediaType)));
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

        group.MapPost("/{pageHash}/delete-all", async (string pageHash, HttpContext context, PageHashService service) =>
        {
            await service.SkipEverywhereAsync(PageHashService.ParseHash(pageHash), context.RequestAborted);
            return Results.StatusCode(StatusCodes.Status202Accepted);
        });

        group.MapPost("/{pageHash}/delete-match", async (string pageHash, HttpContext context) =>
        {
            PageHashService.ParseHash(pageHash);
            // Komga removes the page from that one file; this server never changes a file, and a single page is not skipped either
            _ = await Http.ReadJsonAsync<PageHashMatchDto>(context);
            return Results.StatusCode(StatusCodes.Status202Accepted);
        });
    }

    /// <summary>A page with the image: its thumbnail, or the page itself; 404 when no book of a library with hashPages has it</summary>
    internal static async Task<IResult> WriteImageAsync(HttpContext context, string hash, bool thumbnail, IPageHashRepository pageHashes, PageService pages)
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
