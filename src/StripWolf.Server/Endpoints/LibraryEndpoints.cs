using StripWolf.Server.Configuration;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Data;
using StripWolf.Server.Data.Repositories;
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

        admin.MapPost("", async (HttpContext context, LibraryRepository libraries, LibraryRoots roots, TaskQueue queue, StripWolfOptions options) =>
        {
            var creation = await Http.ReadJsonAsync<LibraryCreationDto>(context);
            ValidateName(creation.Name);
            var root = await roots.ValidateAsync(creation.Root, null, context.RequestAborted, creation.Writable);
            // absent convertToCbz: on when the server converts on scan and the CBZs have a writable place (validated below)
            var convert = creation.ConvertToCbz ?? (options.ConvertOnScan && (creation.Writable || !string.IsNullOrEmpty(creation.ConvertTargetLibraryId)));
            await ValidateConversionAsync(null, convert, creation.Writable, creation.ConvertTargetLibraryId, libraries, context.RequestAborted);
            var library = await libraries.CreateAsync(creation with
            {
                ConvertToCbz = convert,
                Name = creation.Name.Trim(),
                Root = root,
                OneshotsDirectory = string.IsNullOrWhiteSpace(creation.OneshotsDirectory) ? null : creation.OneshotsDirectory,
            }, context.RequestAborted);
            queue.Enqueue(new ScanLibraryTask(library.Id));
            return TypedResults.Ok(library);
        });

        admin.MapMethods("/{id}", [HttpMethods.Patch], async (string id, HttpContext context, LibraryRepository libraries, LibraryRoots roots, TaskQueue queue) =>
        {
            var update = await Http.ReadJsonAsync<LibraryUpdateDto>(context);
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
            await ValidateConversionAsync(id, update.ConvertToCbz ?? current.ConvertToCbz, writable,
                update.ConvertTargetLibraryId.IsSet ? update.ConvertTargetLibraryId.Value : current.ConvertTargetLibraryId, libraries, context.RequestAborted);
            _ = await libraries.UpdateAsync(id, update, context.RequestAborted) ?? throw ApiException.NotFound();
            queue.Enqueue(new ScanLibraryTask(id));
            return TypedResults.NoContent();
        });

        admin.MapDelete("/{id}", async (string id, HttpContext context, LibraryRepository libraries, ThumbnailFiles files) =>
        {
            var removed = await libraries.DeleteAsync(id, context.RequestAborted) ?? throw ApiException.NotFound();
            files.Delete(removed);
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
    /// <c>convertToCbz</c> stores the CBZ as a real book, so it needs somewhere to write: <c>convertTargetLibraryId</c> (another existing,
    /// writable library) or the library itself when it is writable. A target that is set must be valid even while conversion is off.
    /// </summary>
    private static async Task ValidateConversionAsync(string? id, bool convertToCbz, bool writable, string? targetId, LibraryRepository libraries,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(targetId))
        {
            if (targetId == id)
            {
                throw ApiException.BadRequest("convertTargetLibraryId must be another library; leave it empty to write next to the originals");
            }
            var target = await libraries.GetAsync(targetId, LibraryAccess.All, cancellationToken);
            if (target is null || !target.Writable)
            {
                throw ApiException.BadRequest("convertTargetLibraryId must be an existing writable library");
            }
        }
        else if (convertToCbz && !writable)
        {
            throw ApiException.BadRequest("convertToCbz needs a writable library: make this library writable or choose a writable convertTargetLibraryId");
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
