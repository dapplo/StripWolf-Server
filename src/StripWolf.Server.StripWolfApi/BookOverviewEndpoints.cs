using StripWolf.Server.Application.Covers;
using StripWolf.Server.Application.FileDetails;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// Everything a book screen shows in one answer instead of a request for each part (docs/stripwolf-api.md, "GET books/{id}/overview"):
/// <c>books/{id}/overview</c> for every reader, <c>admin/books/{id}/overview</c> for what only admins see. The parts are those of their
/// own endpoints, which stay for clients that need just one.
/// </summary>
public static class BookOverviewEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/stripwolf/v1/books/{id}/overview", OverviewAsync);
        app.MapGet(Api.AdminPrefix + "/books/{id}/overview", AdminOverviewAsync).RequireAuthorization(Policies.Admin);
    }

    private static async Task<IResult> OverviewAsync(string id, HttpContext context, IBookRepository books, ISeriesRepository series, IReadListRepository readLists,
        IPageBookmarkRepository bookmarks, IReadingMarkRepository marks, CoverService covers, ConversionService conversions)
    {
        var user = context.CurrentUser();
        var access = Http.ById(user);
        var ct = context.RequestAborted;
        if (await books.GetAsync(id, user.Id, access, ct) is not { } book || await books.GetFileInfoAsync(id, access, ct) is not { } file)
        {
            return ApiErrorResult.NotFound();
        }
        // ?readlist_id=: the neighbours in a read list instead of the series
        var readListId = context.Request.Query["readlist_id"].ToString();
        Task<Book?> SiblingAsync(bool next) => readListId.Length > 0
            ? books.SiblingInReadListAsync(readListId, id, next, user.Id, user.Access, ct)
            : books.SiblingInSeriesAsync(id, next, user.Id, user.Access, ct);
        async Task<string?> TitleAsync(string? bookId) => bookId is null ? null : (await books.GetAsync(bookId, user.Id, access, ct))?.Metadata.Title;

        // only uploaders and admins can act on the file or need to know what it replaces; nobody can act on an ignored book's
        var fileState = UploadService.MayUpload(user) ? await UploadEndpoints.FileStateAsync(id, user.Access, context) : null;
        var conversion = conversions.GetStatus(file);
        var overview = new BookOverviewDto(
            Http.Restrict(book, user),
            (await series.GetAsync(book.SeriesId, user.Id, access, ct))?.Metadata.ToDto(),
            (await SiblingAsync(next: false))?.Id,
            (await SiblingAsync(next: true))?.Id,
            [.. (await readLists.ListForBookAsync(id, access, ct)).Select(list => new BookReadListDto(list.Id, list.Name))],
            [.. (await bookmarks.ListAsync(user.Id, id, access, ct) ?? []).Select(bookmark => bookmark.ToDto())],
            [.. (await marks.ListAsync(user.Id, access, ct)).Where(mark => mark.BookId == id || mark.SeriesId == book.SeriesId).Select(ReadingMarkEndpoints.ToDto)])
        {
            Cover = await covers.GetBookCoverAsync(id, access, ct) is { } cover ? CoverEndpoints.ToDto(cover) : null,
            Conversion = conversion.State == ConversionService.StateUnsupported ? null : conversion.ToDto(),
            File = fileState,
            SupersedesTitle = await TitleAsync(fileState?.Supersedes),
            SupersededByTitle = await TitleAsync(fileState?.SupersededBy),
        };
        context.Response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(overview);
    }

    private static async Task<IResult> AdminOverviewAsync(string id, HttpContext context, IBookRepository books, FileDetailsService fileDetails)
    {
        var user = context.CurrentUser();
        var access = Http.ById(user);
        if (await books.GetAsync(id, user.Id, access, context.RequestAborted) is not { } book
            || await books.GetFileInfoAsync(id, access, context.RequestAborted) is not { } file)
        {
            return ApiErrorResult.NotFound();
        }
        context.Response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new AdminBookOverviewDto(
            await BookIdentification.IsbnLookupAsync(id, context),
            await BookIdentification.BarcodeAsync(file, context),
            await BookIdentification.OcrAsync(book, context),
            (await fileDetails.GetStateAsync(id, user.Access, context.RequestAborted))?.ToDto()));
    }
}
