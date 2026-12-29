namespace StripWolf.Server.StripWolfApi;

/// <summary>What the barcode search and the text recognition found in a book, and reading it again, for admins (docs/ocr.md)</summary>
public static class BarcodeAndOcrEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup(Api.AdminPrefix).RequireAuthorization(Policies.Admin);

        // the barcode the barcode search found in a book, and what its first digits say (docs/stripwolf-api.md, "GET admin/books/{id}/barcode")
        admin.MapGet("/books/{id}/barcode", async Task<IResult> (string id, HttpContext context, IBookRepository books) =>
        {
            var file = await books.GetFileInfoAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            context.Response.Headers.CacheControl = "no-store";
            return await BookIdentification.BarcodeAsync(file, context) is { } barcode ? TypedResults.Ok(barcode) : TypedResults.NotFound();
        });

        // the stored OCR search of a book: what it read and found, so one can see why a book has no ISBN (docs/ocr.md, "A book's search")
        admin.MapGet("/books/{id}/ocr", async Task<IResult> (string id, HttpContext context, IBookRepository books) =>
        {
            var user = context.CurrentUser();
            var book = await books.GetAsync(id, user.Id, Http.ById(user), context.RequestAborted) ?? throw ServiceException.NotFound();
            context.Response.Headers.CacheControl = "no-store";
            return await BookIdentification.OcrAsync(book, context) is { } search ? TypedResults.Ok(search) : TypedResults.NotFound();
        }).RequireAuthorization(Policies.Admin);

        // reads a book's imprint pages again: forgets its stored search and queues its library's (docs/ocr.md, "A book's search")
        admin.MapPost("/books/{id}/ocr", async Task<IResult> (string id, HttpContext context, IBookRepository books, OcrService ocr) =>
        {
            var user = context.CurrentUser();
            var book = await books.GetAsync(id, user.Id, Http.ById(user), context.RequestAborted) ?? throw ServiceException.NotFound();
            if (!await ocr.ReadAgainAsync(book, context.RequestAborted))
            {
                throw ServiceException.BadRequest("The book is not searched with OCR: its library does not search, the OCR cannot run here, or it has an ISBN of its own.");
            }
            return TypedResults.Accepted((string?)null);
        }).RequireAuthorization(Policies.Admin);

        // where the OCR found each library's ISBNs, and whether it tries the likely pages first (docs/ocr.md, "Which pages")
        admin.MapGet("/ocr/page-order", async (HttpContext context, ILibraryRepository libraries, OcrService ocr) =>
        {
            var result = new List<OcrPageOrderDto>();
            foreach (var library in await libraries.ListAsync(LibraryAccess.All, context.RequestAborted))
            {
                var order = await ocr.PageOrderAsync(library.Id, context.RequestAborted);
                var times = await ocr.TimesAsync(library.Id, context.RequestAborted);
                if (!library.ImportOcrIsbn && order.Hits.Count == 0 && times.Count == 0)
                {
                    continue;
                }
                var slots = order.Hits.OrderByDescending(hit => hit.Value).ThenBy(hit => hit.Key.FromBack).ThenBy(hit => hit.Key.Offset)
                    .Select(hit => new OcrPageSlotDto(hit.Key.FromBack ? "BACK" : "FRONT", hit.Key.Offset, hit.Value)).ToList();
                result.Add(new OcrPageOrderDto(library.Id, library.Name, order.Finds, order.Learned, ImprintPageOrder.MinFinds, slots,
                    times.Select(time => new OcrTimeDto(time.Result, time.Books, time.TextPages, Math.Round(time.Seconds, 1), time.Upcs)).ToList()));
            }
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(result);
        }).RequireAuthorization(Policies.Admin);
    }
}
