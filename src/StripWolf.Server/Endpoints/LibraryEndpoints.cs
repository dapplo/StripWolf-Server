using StripWolf.Server.Configuration;
using StripWolf.Server.Contracts.Json;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Core.Naming;
using StripWolf.Server.Data;
using StripWolf.Server.Data.Repositories;
using StripWolf.Server.Events;
using StripWolf.Server.Infrastructure;
using StripWolf.Server.Reading;
using StripWolf.Server.Scanning;
using StripWolf.Server.Security;

namespace StripWolf.Server.Endpoints;

/// <summary><c>/api/v1/libraries</c>: listing for everyone (within their access), changes and tasks for admins</summary>
public static class LibraryEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/libraries");

        group.MapGet("", async (HttpContext context, LibraryRepository libraries) =>
        {
            var user = context.CurrentUser();
            var list = await libraries.ListAsync(user.Access, context.RequestAborted);
            return TypedResults.Ok(list.Select(library => Http.Restrict(library, user)).ToList());
        });

        group.MapGet("/{id}", async (string id, HttpContext context, LibraryRepository libraries) =>
        {
            var user = context.CurrentUser();
            var library = await libraries.GetAsync(id, user.Access, context.RequestAborted) ?? throw ApiException.NotFound();
            return TypedResults.Ok(Http.Restrict(library, user));
        });

        var admin = group.MapGroup("").RequireAuthorization(Composition.Policies.Admin);

        admin.MapPost("", async (HttpContext context, LibraryRepository libraries, LibraryRoots roots, TaskQueue queue, StripWolfOptions options, EventHub events, LibraryWatcher watcher) =>
        {
            var creation = await Http.ReadJsonAsync<LibraryCreationDto>(context);
            ValidateName(creation.Name);
            ValidateSettle(creation.WatchSettleSeconds);
            var root = await roots.ValidateAsync(creation.Root, null, context.RequestAborted, creation.Writable);
            // absent convertToCbz: on when the server converts on scan and the CBZs have a writable place (validated below)
            var convert = creation.ConvertToCbz ?? (options.ConvertOnScan && (creation.Writable || !string.IsNullOrEmpty(creation.ConvertTargetLibraryId)));
            var convertTarget = await ValidateConversionAsync(null, convert, creation.Writable, creation.ConvertTargetLibraryId, libraries, context.RequestAborted);
            var library = await libraries.CreateAsync(creation with
            {
                ConvertToCbz = convert,
                ConvertTargetLibraryId = convertTarget,
                Name = creation.Name.Trim(),
                Root = root,
                OneshotsDirectory = string.IsNullOrWhiteSpace(creation.OneshotsDirectory) ? null : creation.OneshotsDirectory,
                NamingLanguages = ValidateLanguages(creation.NamingLanguages),
            }, context.RequestAborted);
            events.PublishLibrary(SseEventNames.LibraryAdded, library.Id);
            queue.Enqueue(new ScanLibraryTask(library.Id));
            watcher.Refresh();
            return TypedResults.Ok(library);
        });

        admin.MapMethods("/{id}", [HttpMethods.Patch], async (string id, HttpContext context, LibraryRepository libraries, LibraryRoots roots, TaskQueue queue, EventHub events, LibraryWatcher watcher) =>
        {
            var update = await Http.ReadJsonAsync<LibraryUpdateDto>(context);
            if (update.WatchSettleSeconds is { } settle)
            {
                ValidateSettle(settle);
            }
            if (update.NamingLanguages is { } languages)
            {
                update = update with { NamingLanguages = ValidateLanguages(languages) };
            }
            var current = await libraries.GetAsync(id, LibraryAccess.All, context.RequestAborted) ?? throw ApiException.NotFound();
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
            // The conversion settings are checked when the request touches them. A target that became read-only later (or a library made
            // read-only by a client that does not know these fields) does not block other changes: conversions then go to the cache.
            if (update.ConvertToCbz is not null || update.Writable is not null || update.ConvertTargetLibraryId.IsSet)
            {
                var convertTarget = await ValidateConversionAsync(id, update.ConvertToCbz ?? current.ConvertToCbz, writable,
                    update.ConvertTargetLibraryId.IsSet ? update.ConvertTargetLibraryId.Value : current.ConvertTargetLibraryId, libraries, context.RequestAborted);
                if (update.ConvertTargetLibraryId.IsSet || convertTarget != current.ConvertTargetLibraryId)
                {
                    update = update with { ConvertTargetLibraryId = new Optional<string?>(convertTarget) };
                }
            }
            _ = await libraries.UpdateAsync(id, update, context.RequestAborted) ?? throw ApiException.NotFound();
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

        admin.MapDelete("/{id}", async (string id, HttpContext context, LibraryRepository libraries, ThumbnailFiles files, EventHub events, ScanProgressTracker progress,
            LibraryWatcher watcher) =>
        {
            var removed = await libraries.DeleteAsync(id, context.RequestAborted) ?? throw ApiException.NotFound();
            watcher.Refresh();
            files.Delete(removed);
            progress.Remove(id);
            events.PublishLibrary(SseEventNames.LibraryDeleted, id);
            return TypedResults.NoContent();
        });

        admin.MapPost("/{id}/scan", (string id, HttpContext context, LibraryRepository libraries, TaskQueue queue) =>
            Queue(id, context, libraries, queue, new ScanLibraryTask(id, Http.Flag(context, "deep") ?? false)));
        admin.MapPost("/{id}/analyze", (string id, HttpContext context, LibraryRepository libraries, TaskQueue queue) =>
            Queue(id, context, libraries, queue, new AnalyzeLibraryTask(id)));
        admin.MapPost("/{id}/metadata/refresh", (string id, HttpContext context, LibraryRepository libraries, TaskQueue queue) =>
            Queue(id, context, libraries, queue, new RefreshMetadataTask(id)));
        admin.MapPost("/{id}/refresh-metadata", (string id, HttpContext context, LibraryRepository libraries, TaskQueue queue) =>
            Queue(id, context, libraries, queue, new RefreshMetadataTask(id)));
        admin.MapPost("/{id}/empty-trash", (string id, HttpContext context, LibraryRepository libraries, TaskQueue queue) =>
            Queue(id, context, libraries, queue, new EmptyTrashTask(id)));
    }

    private static async Task<IResult> Queue(string id, HttpContext context, LibraryRepository libraries, TaskQueue queue, ServerTask task)
    {
        if (await libraries.GetAsync(id, LibraryAccess.All, context.RequestAborted) is null)
        {
            throw ApiException.NotFound();
        }
        queue.Enqueue(task);
        return TypedResults.Accepted((string?)null);
    }

    /// <summary>
    /// <c>convertToCbz</c> stores the CBZ as a real book, so it needs a writable library to write to: <c>convertTargetLibraryId</c> (another
    /// existing, writable library) or the library itself (no target, or its own id) only when it is writable. A target that is set must be
    /// valid even while conversion is off. Returns the target to store: null for "next to the originals".
    /// </summary>
    private static async Task<string?> ValidateConversionAsync(string? id, bool convertToCbz, bool writable, string? targetId, LibraryRepository libraries,
        CancellationToken cancellationToken)
    {
        var self = !string.IsNullOrEmpty(targetId) && targetId == id;
        if (string.IsNullOrEmpty(targetId) || self)
        {
            if (!writable && (convertToCbz || self))
            {
                throw ApiException.BadRequest("convertToCbz needs a writable library for the CBZ files: this library is read-only, so make it writable "
                    + "or set convertTargetLibraryId to another, writable library");
            }
            return null;
        }
        var target = await libraries.GetAsync(targetId, LibraryAccess.All, cancellationToken)
            ?? throw ApiException.BadRequest("convertTargetLibraryId must be an existing writable library: there is no library " + targetId);
        if (!target.Writable)
        {
            throw ApiException.BadRequest($"convertTargetLibraryId must be an existing writable library: \"{target.Name}\" is read-only");
        }
        return targetId;
    }

    /// <summary>The known language codes, in their usual order; an unknown code is a bad request</summary>
    private static IReadOnlyList<string> ValidateLanguages(IReadOnlyList<string>? languages)
    {
        var known = NamingLanguages.Normalize(languages);
        if (languages is not null && languages.Any(code => !known.Contains(code?.Trim().ToLowerInvariant() ?? "")))
        {
            throw ApiException.BadRequest($"namingLanguages may only contain {string.Join(", ", NamingLanguages.All)}");
        }
        return known;
    }

    private static void ValidateSettle(int seconds)
    {
        if (seconds is < LibraryWatcher.MinSettleSeconds or > LibraryWatcher.MaxSettleSeconds)
        {
            throw ApiException.BadRequest($"watchSettleSeconds must be {LibraryWatcher.MinSettleSeconds} to {LibraryWatcher.MaxSettleSeconds}");
        }
    }

    private static void ValidateName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 255)
        {
            throw ApiException.BadRequest("The name must have 1 to 255 characters");
        }
    }
}
