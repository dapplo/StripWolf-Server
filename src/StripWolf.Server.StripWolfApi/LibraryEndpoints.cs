using Microsoft.AspNetCore.Http.HttpResults;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// <c>/api/stripwolf/v1/libraries</c>: listing for everyone (within their access); <c>/api/stripwolf/v1/admin/libraries</c>: the
/// libraries with all their settings, changes and tasks, for admins
/// </summary>
public static class LibraryEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/stripwolf/v1/libraries");

        group.MapGet("", async (HttpContext context, ILibraryRepository libraries) =>
        {
            var user = context.CurrentUser();
            var list = await libraries.ListAsync(user.Access, context.RequestAborted);
            if (user.Access.Restrictions.IsRestricted)
            {
                // a user who sees by labels (shelves) or age gets only the libraries holding something for them (Komga lists all)
                var stats = await libraries.StatsAsync(user.Id, user.Access, withDiskSize: false, context.RequestAborted);
                var filled = stats.Where(stat => stat.SeriesCount > 0).Select(stat => stat.LibraryId).ToHashSet(StringComparer.Ordinal);
                list = list.Where(library => filled.Contains(library.Id)).ToList();
            }
            return TypedResults.Ok(list.Select(library => Http.Restrict(library, user)).ToList());
        });

        group.MapGet("/{id}", async (string id, HttpContext context, ILibraryRepository libraries) =>
        {
            var user = context.CurrentUser();
            var library = await libraries.GetAsync(id, user.Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            return TypedResults.Ok(Http.Restrict(library, user));
        });

        var admin = app.MapGroup(Api.AdminPrefix + "/libraries").RequireAuthorization(Policies.Admin);

        admin.MapGet("", async (HttpContext context, ILibraryRepository libraries) =>
            TypedResults.Ok((await libraries.ListAsync(LibraryAccess.All, context.RequestAborted)).Select(library => library.ToAdminDto()).ToList()));

        // what waits for an admin on the pages about the libraries (docs/stripwolf-api.md, "GET admin/libraries/attention")
        admin.MapGet("/attention", async (HttpContext context, LibraryAttentionService attention, ILibraryRepository libraries, CountsCache cache) =>
        {
            var user = context.CurrentUser();
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(await cache.GetAsync("library-attention:" + user.Id, async cancellationToken =>
            {
                var counts = await attention.CountAsync(user.Access, cancellationToken);
                var visible = await libraries.ListAsync(user.Access, cancellationToken);
                return ToDto(counts, visible.Select(library => library.Id));
            }, context.RequestAborted));
        });

        admin.MapGet("/{id}", async (string id, HttpContext context, ILibraryRepository libraries) =>
            TypedResults.Ok((await libraries.GetAsync(id, LibraryAccess.All, context.RequestAborted) ?? throw ServiceException.NotFound()).ToAdminDto()));

        admin.MapPost("", async (HttpContext context, LibraryAdministration administration) =>
        {
            var creation = await Http.ReadJsonAsync<LibraryCreationDto>(context);
            return TypedResults.Ok((await administration.CreateAsync(creation.ToDomain(), context.RequestAborted)).ToAdminDto());
        });

        admin.MapMethods("/{id}", [HttpMethods.Patch], async (string id, HttpContext context, LibraryAdministration administration) =>
        {
            var update = await Http.ReadJsonAsync<LibraryUpdateDto>(context);
            await administration.UpdateAsync(id, update.ToDomain(), context.RequestAborted);
            return TypedResults.NoContent();
        });

        // the library's detailed statistics (docs/stripwolf-api.md, "GET admin/libraries/{id}/details"): reads every book and page of
        // the library, so only its own page asks for it
        admin.MapGet("/{id}/details", async (string id, HttpContext context, ILibraryRepository libraries, IBarcodeRepository barcodes, IOcrRepository ocr,
            ITextRecognition ocrEngine, IBarcodeReader barcodeReader) =>
        {
            var token = context.RequestAborted;
            var stats = await libraries.DetailStatsAsync(id, token) ?? throw ServiceException.NotFound();
            if (stats.Identification is { } identification && await libraries.GetAsync(id, LibraryAccess.System, token) is { } library)
            {
                // the barcode and OCR queues, as on the library card (counted over the whole server, then this library is taken)
                var barcodePending = library.ImportBarcodeIsbn ? (await barcodes.CountPendingAsync(barcodeReader.Version, token)).GetValueOrDefault(id) : 0;
                var ocrPending = ocrEngine.IsAvailable ? (await ocr.CountPendingAsync(ImprintPages.Version, barcodeReader.Version, token)).GetValueOrDefault(id) : 0;
                stats = stats with { Identification = identification with { BarcodePending = barcodePending, OcrPending = ocrPending } };
            }
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(stats.ToDto());
        });

        // scan speed (docs/scan-speed.md): the history of finished scans and test runs, and the scan test
        admin.MapGet("/{id}/scan-history", async (string id, int? size, HttpContext context, ILibraryRepository libraries, IScanHistoryRepository history) =>
        {
            _ = await libraries.GetAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            context.Response.Headers.CacheControl = "no-store";
            var list = await history.ListAsync(id, size ?? 50, context.RequestAborted);
            return TypedResults.Ok(list.Select(entry => entry.ToDto()).ToList());
        });

        admin.MapGet("/{id}/scan-settings", async (string id, HttpContext context, ILibraryRepository libraries, StripWolfOptions options) =>
        {
            var library = await libraries.GetAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            var settings = ScanSettings.For(library, options);
            return TypedResults.Ok(new ScanSettingValuesDto(settings.Workers, settings.EffectiveDiskReads, settings.ReadKilobytes));
        });

        // a scan test of a library that is not created yet (the new-library form): its folders are checked like a new library's
        admin.MapPost("/scan-test", async (HttpContext context, LibraryAdministration administration, ScanTestService tests) =>
        {
            var request = await Http.ReadJsonAsync<NewLibraryScanTestRequestDto>(context);
            var creation = (request.Library ?? throw ServiceException.BadRequest("library is required")).ToDomain();
            var size = ValidateSampleSize(request.SampleSize);
            var draft = await administration.DraftAsync(creation, context.RequestAborted);
            var test = tests.StartNew(draft, size) ?? throw new ServiceException(ServiceError.Conflict, "A scan test is queued or running already");
            return TypedResults.Accepted($"/api/stripwolf/v1/admin/libraries/scan-test/{test.Id}", test.ToDto());
        });

        admin.MapGet("/scan-test/{testId}", (string testId, HttpContext context, ScanTestService tests) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok((tests.GetNew(testId) ?? throw ServiceException.NotFound()).ToDto());
        });

        admin.MapDelete("/scan-test/{testId}", (string testId, ScanTestService tests) =>
            tests.CancelNew(testId) ? Results.NoContent() : Results.NotFound());

        admin.MapGet("/{id}/scan-test", async Task<Results<Ok<ScanTestDto>, NoContent>> (string id, HttpContext context, ILibraryRepository libraries, ScanTestService tests) =>
        {
            _ = await libraries.GetAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            context.Response.Headers.CacheControl = "no-store";
            return tests.Get(id) is { } test ? TypedResults.Ok(test.ToDto()) : TypedResults.NoContent();
        });

        admin.MapPost("/{id}/scan-test", async (string id, HttpContext context, ILibraryRepository libraries, ScanTestService tests) =>
        {
            var library = await libraries.GetAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            var request = context.Request.ContentLength is > 0 ? await Http.ReadJsonAsync<ScanTestRequestDto>(context) : new ScanTestRequestDto();
            var size = ValidateSampleSize(request.SampleSize);
            var test = tests.Start(library, size) ?? throw new ServiceException(ServiceError.Conflict, "A scan test is queued or running already");
            return TypedResults.Accepted($"/api/stripwolf/v1/admin/libraries/{id}/scan-test", test.ToDto());
        });

        admin.MapDelete("/{id}/scan-test", async (string id, HttpContext context, ILibraryRepository libraries, ScanTestService tests) =>
        {
            _ = await libraries.GetAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            return tests.Cancel(id) ? Results.NoContent() : Results.NotFound();
        });

        // the barcode and OCR test (docs/scan-speed.md): which identification speed, and read-ahead or not
        admin.MapGet("/{id}/identification-test", async Task<Results<Ok<IdentificationTestDto>, NoContent>> (string id, HttpContext context, ILibraryRepository libraries,
            IdentificationTestService tests) =>
        {
            _ = await libraries.GetAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            context.Response.Headers.CacheControl = "no-store";
            return tests.Get(id) is { } test ? TypedResults.Ok(test.ToDto()) : TypedResults.NoContent();
        });

        admin.MapPost("/{id}/identification-test", async (string id, HttpContext context, ILibraryRepository libraries, IdentificationTestService tests) =>
        {
            var library = await libraries.GetAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            var request = context.Request.ContentLength is > 0 ? await Http.ReadJsonAsync<IdentificationTestRequestDto>(context) : new IdentificationTestRequestDto();
            var size = request.SampleSize ?? IdentificationTestService.DefaultSampleSize;
            if (size is < IdentificationTestService.MinSampleSize or > IdentificationTestService.MaxSampleSize)
            {
                throw ServiceException.BadRequest($"sampleSize must be {IdentificationTestService.MinSampleSize} to {IdentificationTestService.MaxSampleSize}");
            }
            var test = tests.Start(library, size) ?? throw new ServiceException(ServiceError.Conflict, "An identification test is queued or running already");
            return TypedResults.Accepted($"/api/stripwolf/v1/admin/libraries/{id}/identification-test", test.ToDto());
        });

        admin.MapDelete("/{id}/identification-test", async (string id, HttpContext context, ILibraryRepository libraries, IdentificationTestService tests) =>
        {
            _ = await libraries.GetAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            return tests.Cancel(id) ? Results.NoContent() : Results.NotFound();
        });

        admin.MapDelete("/{id}", async (string id, HttpContext context, LibraryAdministration administration) =>
        {
            await administration.DeleteAsync(id, context.RequestAborted);
            return TypedResults.NoContent();
        });

        // the books in the write folders of the libraries (docs/architecture.md, "Moving books into the root")
        admin.MapGet("/write-folder", async (HttpContext context, ILibraryRepository libraries, WriteFolderMoves moves, string? library_id) =>
        {
            var visible = await libraries.ListAsync(context.CurrentUser().Access, context.RequestAborted);
            var list = await moves.ListAsync(visible.Where(library => string.IsNullOrEmpty(library_id) || library.Id == library_id), context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(list.ConvertAll(found => new WriteFolderBooksDto(found.Library.Id, found.Library.Name, found.Books, found.Bytes, found.Running)));
        });
        // moves them into the root, in the background (202)
        admin.MapPost("/{id}/write-folder/move", async (string id, HttpContext context, ILibraryRepository libraries, WriteFolderMoves moves) =>
        {
            var library = await libraries.GetAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            await moves.StartAsync(library, context.RequestAborted);
            return TypedResults.Accepted((string?)null);
        });

        admin.MapPost("/{id}/scan", (string id, HttpContext context, LibraryAdministration administration) =>
            Queue(id, context, administration, new ScanLibraryTask(id, Http.Flag(context, "deep") ?? false)));
        admin.MapPost("/{id}/analyze", (string id, HttpContext context, LibraryAdministration administration) =>
            Queue(id, context, administration, new AnalyzeLibraryTask(id)));
        admin.MapPost("/{id}/metadata/refresh", (string id, HttpContext context, LibraryAdministration administration) =>
            Queue(id, context, administration, new RefreshMetadataTask(id)));
        admin.MapPost("/{id}/empty-trash", (string id, HttpContext context, LibraryAdministration administration) =>
            Queue(id, context, administration, new EmptyTrashTask(id)));
    }

    private static LibrariesAttentionDto ToDto(LibraryAttention counts, IEnumerable<string> libraryIds)
    {
        LibraryAttentionDto Of(Func<LibraryTally, int> count, int sync) => new(count(counts.Ignored), count(counts.Duplicates), count(counts.RepeatedPages),
            count(counts.LooseBooks), count(counts.MissingBooks), count(counts.Conversions), count(counts.Imports), count(counts.RemoteImports), sync, count(counts.Files));
        return new LibrariesAttentionDto(Of(tally => tally.All, counts.Sync),
            libraryIds.ToDictionary(id => id, id => Of(tally => tally.Libraries.GetValueOrDefault(id), 0), StringComparer.Ordinal));
    }

    private static async Task<IResult> Queue(string id, HttpContext context, LibraryAdministration administration, ServerTask task)
    {
        await administration.QueueAsync(id, task, context.RequestAborted);
        return TypedResults.Accepted((string?)null);
    }

    private static int ValidateSampleSize(int? sampleSize)
    {
        var size = sampleSize ?? ScanTestService.DefaultSampleSize;
        if (size is < ScanTestService.MinSampleSize or > ScanTestService.MaxSampleSize)
        {
            throw ServiceException.BadRequest($"sampleSize must be {ScanTestService.MinSampleSize} to {ScanTestService.MaxSampleSize}");
        }
        return size;
    }
}
