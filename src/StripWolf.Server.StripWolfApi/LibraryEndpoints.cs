using Microsoft.AspNetCore.Http.HttpResults;
using StripWolf.Formats.Naming;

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

        admin.MapPost("", async (HttpContext context, ILibraryRepository libraries, LibraryRoots roots, TaskQueue queue, StripWolfOptions options, EventHub events, LibraryWatcher watcher) =>
        {
            var creation = (await Http.ReadJsonAsync<LibraryCreationDto>(context)).ToDomain();
            ValidateName(creation.Name);
            ValidateSettle(creation.WatchSettleSeconds);
            ValidateScanSettings(creation.ScanDiskReads, creation.ScanWorkers, creation.ScanReadKilobytes);
            ValidatePriority(creation.BackgroundPriority);
            var root = await roots.ValidateAsync(creation.Root, null, context.RequestAborted, creation.Writable);
            var writePath = string.IsNullOrWhiteSpace(creation.WritePath) ? null : await roots.ValidateWritePathAsync(creation.WritePath, root, null, context.RequestAborted);
            // absent convertToCbz: on when the server converts on scan and the CBZs have a place (checked below)
            var convert = creation.ConvertToCbz ?? (options.ConvertOnScan && (creation.Writable || writePath is not null));
            ValidateConversion(convert, creation.Writable, writePath);
            var library = await libraries.CreateAsync(creation with
            {
                ConvertToCbz = convert,
                WritePath = writePath,
                Name = creation.Name.Trim(),
                Root = root,
                OneshotsDirectory = string.IsNullOrWhiteSpace(creation.OneshotsDirectory) ? null : creation.OneshotsDirectory,
                NamingLanguages = ValidateLanguages(creation.NamingLanguages),
            }, context.RequestAborted);
            events.PublishLibrary(SseEventNames.LibraryAdded, library.Id);
            queue.Enqueue(new ScanLibraryTask(library.Id));
            watcher.Refresh();
            return TypedResults.Ok(library.ToAdminDto());
        });

        admin.MapMethods("/{id}", [HttpMethods.Patch], async (string id, HttpContext context, ILibraryRepository libraries, LibraryRoots roots, TaskQueue queue, EventHub events, LibraryWatcher watcher) =>
        {
            var update = (await Http.ReadJsonAsync<LibraryUpdateDto>(context)).ToDomain();
            if (update.WatchSettleSeconds is { } settle)
            {
                ValidateSettle(settle);
            }
            ValidateScanSettings(update.ScanDiskReads, update.ScanWorkers, update.ScanReadKilobytes);
            ValidatePriority(update.BackgroundPriority);
            if (update.NamingLanguages is { } languages)
            {
                update = update with { NamingLanguages = ValidateLanguages(languages) };
            }
            var current = await libraries.GetAsync(id, LibraryAccess.All, context.RequestAborted) ?? throw ServiceException.NotFound();
            if (update.Name is not null)
            {
                ValidateName(update.Name);
                update = update with { Name = update.Name.Trim() };
            }
            var writable = update.Writable ?? current.Writable;
            if (update.Root is not null || (writable && !current.Writable))
            {
                // switching to writable checks that the server can really write to the root
                update = update with { Root = await roots.ValidateAsync(update.Root ?? current.Root, id, context.RequestAborted, writable) };
            }
            var writePath = update.WritePath.IsSet ? update.WritePath.Value : current.WritePath;
            if (string.IsNullOrWhiteSpace(writePath))
            {
                writePath = null;
                if (update.WritePath.IsSet)
                {
                    update = update with { WritePath = new Optional<string?>(null) };
                }
            }
            else if (update.WritePath.IsSet || update.Root is not null)
            {
                // a new write folder, or a new root it must not overlap
                writePath = await roots.ValidateWritePathAsync(writePath, update.Root ?? current.Root, id, context.RequestAborted);
                update = update with { WritePath = new Optional<string?>(writePath) };
            }
            // The conversion settings are checked when the request touches them. A library made read-only by a client that does not
            // know these fields does not block other changes: its conversions then go to the cache.
            if (update.ConvertToCbz is not null || update.Writable is not null || update.WritePath.IsSet)
            {
                ValidateConversion(update.ConvertToCbz ?? current.ConvertToCbz, writable, writePath);
            }
            _ = await libraries.UpdateAsync(id, update, context.RequestAborted) ?? throw ServiceException.NotFound();
            events.PublishLibrary(SseEventNames.LibraryChanged, id);
            queue.Enqueue(new ScanLibraryTask(id));
            if (update.ImportBarcodeIsbn == true && !current.ImportBarcodeIsbn)
            {
                // the books analyzed before (the scan queues it only when it analyzed books); the lowest priority, after the scan
                queue.Enqueue(new ReadBarcodesTask(id));
            }
            if (update.ImportOcrIsbn == true && !current.ImportOcrIsbn)
            {
                // the books analyzed before; the lowest priority, after the scan and the barcodes
                queue.Enqueue(new ReadIsbnTextTask(id));
            }
            if (update.LookupIsbnMetadata == true && !current.LookupIsbnMetadata)
            {
                // the books that have an ISBN already; the lowest priority, after the scan and the barcodes
                queue.Enqueue(new LookupIsbnTask(id));
            }
            if (update.MatchIsbnByTitle == true && !current.MatchIsbnByTitle)
            {
                // the books whose barcode and OCR searches are done; one search at a time, on the network lane
                queue.Enqueue(new MatchIsbnByTitleTask(id));
            }
            watcher.Refresh();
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
        admin.MapPost("/scan-test", async (HttpContext context, LibraryRoots roots, ScanTestService tests) =>
        {
            var request = await Http.ReadJsonAsync<NewLibraryScanTestRequestDto>(context);
            var creation = (request.Library ?? throw ServiceException.BadRequest("library is required")).ToDomain();
            var size = ValidateSampleSize(request.SampleSize);
            ValidateScanSettings(creation.ScanDiskReads, creation.ScanWorkers, creation.ScanReadKilobytes);
            var root = await roots.ValidateAsync(creation.Root, null, context.RequestAborted);
            var writePath = string.IsNullOrWhiteSpace(creation.WritePath) ? null : await roots.ValidateWritePathAsync(creation.WritePath, root, null, context.RequestAborted);
            var draft = new Library
            {
                Name = creation.Name.Trim(),
                Root = root,
                WritePath = writePath,
                ScanCbx = creation.ScanCbx,
                ScanPdf = creation.ScanPdf,
                ScanEpub = creation.ScanEpub,
                ScanDirectoryExclusions = creation.ScanDirectoryExclusions,
                HashFiles = creation.HashFiles,
                AnalyzeDimensions = creation.AnalyzeDimensions,
                ImportComicInfoBook = creation.ImportComicInfoBook,
                ScanWorkers = creation.ScanWorkers,
                ScanDiskReads = creation.ScanDiskReads,
                ScanReadKilobytes = creation.ScanReadKilobytes,
            };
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

        admin.MapDelete("/{id}", async (string id, HttpContext context, ILibraryRepository libraries, ThumbnailFiles files, EventHub events, ScanProgressTracker progress,
            LibraryWatcher watcher, TaskQueue queue, ScanTestService tests, IdentificationTestService identificationTests,
            StripWolf.Server.Application.Backups.BackupService backups) =>
        {
            // a backup first (unless a fresh one is there): the library's read progress, edits and lists go with it (docs/backup.md)
            await backups.BeforeDeletionAsync(context.RequestAborted);
            tests.Remove(id);
            identificationTests.Remove(id);
            var removed = await libraries.DeleteAsync(id, context.RequestAborted) ?? throw ServiceException.NotFound();
            watcher.Refresh();
            files.Delete(removed);
            // gives the freed database pages back to the disk (when they are worth it) instead of waiting for the daily run
            queue.Enqueue(new MaintenanceTask());
            progress.Remove(id);
            events.PublishLibrary(SseEventNames.LibraryDeleted, id);
            return TypedResults.NoContent();
        });

        admin.MapPost("/{id}/scan", (string id, HttpContext context, ILibraryRepository libraries, TaskQueue queue) =>
            Queue(id, context, libraries, queue, new ScanLibraryTask(id, Http.Flag(context, "deep") ?? false)));
        admin.MapPost("/{id}/analyze", (string id, HttpContext context, ILibraryRepository libraries, TaskQueue queue) =>
            Queue(id, context, libraries, queue, new AnalyzeLibraryTask(id)));
        admin.MapPost("/{id}/metadata/refresh", (string id, HttpContext context, ILibraryRepository libraries, TaskQueue queue) =>
            Queue(id, context, libraries, queue, new RefreshMetadataTask(id)));
        admin.MapPost("/{id}/refresh-metadata", (string id, HttpContext context, ILibraryRepository libraries, TaskQueue queue) =>
            Queue(id, context, libraries, queue, new RefreshMetadataTask(id)));
        admin.MapPost("/{id}/empty-trash", (string id, HttpContext context, ILibraryRepository libraries, TaskQueue queue) =>
            Queue(id, context, libraries, queue, new EmptyTrashTask(id)));
    }

    private static LibrariesAttentionDto ToDto(LibraryAttention counts, IEnumerable<string> libraryIds)
    {
        LibraryAttentionDto Of(Func<LibraryTally, int> count, int sync) => new(count(counts.Ignored), count(counts.Duplicates), count(counts.RepeatedPages),
            count(counts.LooseBooks), count(counts.MissingBooks), count(counts.Conversions), count(counts.Imports), count(counts.RemoteImports), sync);
        return new LibrariesAttentionDto(Of(tally => tally.All, counts.Sync),
            libraryIds.ToDictionary(id => id, id => Of(tally => tally.Libraries.GetValueOrDefault(id), 0), StringComparer.Ordinal));
    }

    private static async Task<IResult> Queue(string id, HttpContext context, ILibraryRepository libraries, TaskQueue queue, ServerTask task)
    {
        if (await libraries.GetAsync(id, LibraryAccess.All, context.RequestAborted) is null)
        {
            throw ServiceException.NotFound();
        }
        queue.Enqueue(task);
        return TypedResults.Accepted((string?)null);
    }

    /// <summary>
    /// <c>convertToCbz</c> stores the CBZs in the library's write folder (<c>writePath</c>), or in a writable library's root: a read-only
    /// library without a write folder cannot convert to CBZ
    /// </summary>
    private static void ValidateConversion(bool convertToCbz, bool writable, string? writePath)
    {
        if (convertToCbz && !writable && writePath is null)
        {
            throw ServiceException.BadRequest("convertToCbz needs a place for the CBZ files: this library is read-only, so set its writePath (a write folder) "
                + "or make it writable");
        }
    }

    /// <summary>The known language codes, in their usual order; an unknown code is a bad request</summary>
    private static IReadOnlyList<string> ValidateLanguages(IReadOnlyList<string>? languages)
    {
        var known = NamingLanguages.Normalize(languages);
        if (languages is not null && languages.Any(code => !known.Contains(code?.Trim().ToLowerInvariant() ?? "")))
        {
            throw ServiceException.BadRequest($"namingLanguages may only contain {string.Join(", ", NamingLanguages.All)}");
        }
        return known;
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

    private static void ValidatePriority(int? priority)
    {
        if (LibraryPriority.Validate(priority) is { } problem)
        {
            throw ServiceException.BadRequest(problem);
        }
    }

    private static void ValidateScanSettings(int? diskReads, int? workers, int? readKilobytes)
    {
        if (ScanSettings.ProblemWithLibraryValues(diskReads, workers, readKilobytes) is { } problem)
        {
            throw ServiceException.BadRequest(problem);
        }
    }

    private static void ValidateSettle(int seconds)
    {
        if (seconds is < LibraryWatcher.MinSettleSeconds or > LibraryWatcher.MaxSettleSeconds)
        {
            throw ServiceException.BadRequest($"watchSettleSeconds must be {LibraryWatcher.MinSettleSeconds} to {LibraryWatcher.MaxSettleSeconds}");
        }
    }

    private static void ValidateName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 255)
        {
            throw ServiceException.BadRequest("The name must have 1 to 255 characters");
        }
    }
}
