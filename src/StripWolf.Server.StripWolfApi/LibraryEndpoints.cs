using StripWolf.Server.Contracts.Komga;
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

        admin.MapGet("/{id}", async (string id, HttpContext context, ILibraryRepository libraries) =>
            TypedResults.Ok((await libraries.GetAsync(id, LibraryAccess.All, context.RequestAborted) ?? throw ServiceException.NotFound()).ToAdminDto()));

        admin.MapPost("", async (HttpContext context, ILibraryRepository libraries, LibraryRoots roots, TaskQueue queue, StripWolfOptions options, EventHub events, LibraryWatcher watcher) =>
        {
            var creation = (await Http.ReadJsonAsync<LibraryCreationDto>(context)).ToDomain();
            ValidateName(creation.Name);
            ValidateSettle(creation.WatchSettleSeconds);
            ValidateDiskReads(creation.ScanDiskReads);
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
            if (update.ScanDiskReads is { } diskReads)
            {
                ValidateDiskReads(diskReads);
            }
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
            watcher.Refresh();
            return TypedResults.NoContent();
        });

        admin.MapDelete("/{id}", async (string id, HttpContext context, ILibraryRepository libraries, ThumbnailFiles files, EventHub events, ScanProgressTracker progress,
            LibraryWatcher watcher, TaskQueue queue) =>
        {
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

    private static void ValidateDiskReads(int reads)
    {
        if (reads is < 0 or > 16)
        {
            throw ServiceException.BadRequest("scanDiskReads must be 0 (the server setting) to 16");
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
