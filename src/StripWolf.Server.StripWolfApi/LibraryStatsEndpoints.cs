namespace StripWolf.Server.StripWolfApi;

/// <summary><c>admin/libraries/stats</c>: the totals on the library cards</summary>
public static class LibraryStatsEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup(Api.AdminPrefix).RequireAuthorization(Policies.Admin);

        // totals per visible library for the library cards (docs/stripwolf-api.md, "GET libraries/stats")
        admin.MapGet("/libraries/stats", async (HttpContext context, ILibraryRepository libraries, IDuplicateRepository duplicates, IBarcodeRepository barcodes,
            IOcrRepository ocr, ITextRecognition ocrEngine, IsbnLookupService isbnLookup, IBarcodeReader barcodeReader, CountsCache cache) =>
        {
            var user = context.CurrentUser();
            context.Response.Headers.CacheControl = "no-store";
            // passes over every book: on a slow disk minutes, so a page gets the previous totals rather than wait (CountsCache)
            return TypedResults.Ok(await cache.GetAsync("library-stats:" + user.Id, async cancellationToken =>
            {
                var stats = await libraries.StatsAsync(user.Id, user.Access, user.IsAdmin, cancellationToken);
                var groups = await duplicates.CountByLibraryAsync(user.Access, cancellationToken);
                // the barcode queue is the admins' business (it counts books of the whole library)
                var pending = user.IsAdmin ? await barcodes.CountPendingAsync(barcodeReader.Version, cancellationToken) : [];
                var options = user.IsAdmin ? (await libraries.ListAsync(user.Access, cancellationToken)).ToDictionary(l => l.Id, l => l.ImportBarcodeIsbn, StringComparer.Ordinal) : [];
                var lookupPending = user.IsAdmin ? await isbnLookup.CountPendingAsync(cancellationToken) : [];
                var ocrPending = user.IsAdmin && ocrEngine.IsAvailable ? await ocr.CountPendingAsync(ImprintPages.Version, barcodeReader.Version, cancellationToken) : [];
                return stats.Select(s => (s with
                {
                    DuplicateGroupsCount = groups.GetValueOrDefault(s.LibraryId),
                    BooksBarcodePendingCount = options.GetValueOrDefault(s.LibraryId) ? pending.GetValueOrDefault(s.LibraryId) : 0,
                    BooksIsbnLookupPendingCount = lookupPending.GetValueOrDefault(s.LibraryId),
                    BooksOcrPendingCount = ocrPending.GetValueOrDefault(s.LibraryId),
                }).ToDto()).ToList();
            }, context.RequestAborted));
        });
    }
}
