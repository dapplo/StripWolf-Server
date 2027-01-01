using StripWolf.Formats.Quality;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// Import folders, for admins (docs/imports.md, docs/stripwolf-api.md "Import folders"): the folder of each library, the files found
/// there with what the server found out and planned, and the decisions (place, set aside, check again, undo, delete the kept
/// originals now).
/// </summary>
public static class ImportEndpoints
{
    /// <summary>The most files one list returns</summary>
    public const int MaxItems = 1000;

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Api.AdminPrefix + "/imports").RequireAuthorization(Policies.Admin);

        group.MapGet("/folders", async (HttpContext context, ImportFolders folders, StripWolfOptions options) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok((await folders.ListAsync(context.RequestAborted)).Select(folder => ToDto(folder, options)).ToList());
        });

        group.MapPut("/folders/{libraryId}", async (string libraryId, HttpContext context, ImportFolders folders, StripWolfOptions options) =>
        {
            var body = await Http.ReadJsonAsync<ImportFolderRequestDto>(context);
            await folders.SaveAsync(libraryId, body.Path, body.Mode, body.CleanUp, context.RequestAborted);
            var saved = (await folders.ListAsync(context.RequestAborted)).First(folder => folder.Folder.LibraryId == libraryId);
            return TypedResults.Ok(ToDto(saved, options));
        });

        group.MapDelete("/folders/{libraryId}", async (string libraryId, HttpContext context, ImportFolders folders) =>
        {
            await folders.DeleteAsync(libraryId, context.RequestAborted);
            return TypedResults.NoContent();
        });

        // the files, newest change first (?libraryId= one library, ?state= one or more states, comma separated)
        group.MapGet("", async (HttpContext context, ImportService imports, string? libraryId, string? state, int? size) =>
        {
            var states = (state ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var items = await imports.ItemsAsync(string.IsNullOrEmpty(libraryId) ? null : libraryId, states, Math.Clamp(size ?? 200, 1, MaxItems), context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(items.Select(ToDto).ToList());
        });

        // ?libraryId= the import folder of that library only
        group.MapPost("/check-now", (ImportTurns turns, string? libraryId) =>
        {
            turns.Wake(string.IsNullOrEmpty(libraryId) ? null : libraryId);
            return TypedResults.Accepted((string?)null);
        });

        group.MapPost("/originals/delete", async (HttpContext context, ImportCleaner cleaner, string? libraryId) =>
        {
            var deleted = await cleaner.DeleteOriginalsAsync(string.IsNullOrEmpty(libraryId) ? null : libraryId, context.RequestAborted);
            return TypedResults.Ok(new ImportOriginalsDeletedDto(deleted));
        });

        // every duplicate or every file set aside at once (answers the count, like originals/delete)
        group.MapPost("/delete", async (HttpContext context, ImportService imports, string? libraryId, string? state) =>
        {
            var deleted = await imports.DeleteAllAsync(string.IsNullOrEmpty(libraryId) ? null : libraryId, state ?? "", context.RequestAborted);
            return TypedResults.Ok(new ImportOriginalsDeletedDto(deleted));
        });

        group.MapGet("/{id:long}", async (long id, HttpContext context, ImportService imports) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(ToDto(await imports.ItemAsync(id, context.RequestAborted)));
        });

        group.MapGet("/{id:long}/operations", async (long id, HttpContext context, ImportService imports) =>
        {
            _ = await imports.ItemAsync(id, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok((await imports.OperationsAsync(id, context.RequestAborted))
                .Select(operation => new ImportOperationDto(operation.Kind, operation.Source, operation.Destination, operation.Date, operation.UndoneDate)).ToList());
        });

        group.MapGet("/{id:long}/cover", async (long id, HttpContext context, ImportService imports) =>
        {
            using var buffer = new MemoryStream();
            if (!await imports.CoverAsync(id, buffer, context.RequestAborted))
            {
                return Results.NotFound();
            }
            context.Response.Headers.CacheControl = "private, max-age=60";
            return Results.Bytes(buffer.ToArray(), "image/jpeg");
        });

        group.MapPost("/{id:long}/place", async (long id, HttpContext context, ImportService imports) =>
        {
            var body = context.Request.ContentLength is > 0 ? await Http.ReadJsonAsync<ImportPlaceDto>(context) : new ImportPlaceDto(null, null, null, null);
            var placed = await imports.PlaceAsync(id, new ImportDecision(body.SeriesId, body.NewSeries, body.Number, body.Title, body.Replace), context.RequestAborted);
            return TypedResults.Ok(ToDto(placed));
        });

        group.MapPost("/{id:long}/discard", async (long id, HttpContext context, ImportService imports) =>
            TypedResults.Ok(ToDto(await imports.DiscardAsync(id, context.RequestAborted))));

        group.MapPost("/{id:long}/delete", async (long id, HttpContext context, ImportService imports) =>
        {
            await imports.DeleteFileAsync(id, context.RequestAborted);
            return TypedResults.NoContent();
        });

        group.MapPost("/{id:long}/check-again", async (long id, HttpContext context, ImportService imports) =>
            TypedResults.Ok(ToDto(await imports.CheckAgainAsync(id, context.RequestAborted))));

        group.MapPost("/{id:long}/undo", async (long id, HttpContext context, ImportUndo undo) =>
            TypedResults.Ok(ToDto(await undo.UndoAsync(id, context.RequestAborted))));
    }

    private static ImportFolderDto ToDto(ImportFolderOverview overview, StripWolfOptions options) => new(
        overview.Folder.LibraryId,
        overview.LibraryName,
        overview.Folder.Path,
        overview.Folder.Mode,
        overview.Counts.States,
        overview.Counts.Originals,
        overview.Counts.OriginalBytes,
        Math.Max(0, options.ImportKeepOriginalsDays),
        overview.Problem?.Reason)
    {
        ProblemCode = overview.Problem?.Code,
        ProblemLibrary = overview.Problem?.Library,
        CleanUp = overview.Folder.CleanUp,
    };

    private static ImportItemDto ToDto(ImportItem item) => new(
        item.Id,
        item.LibraryId,
        item.Path,
        item.FileSize,
        item.FileLastModified,
        item.FileHash,
        item.Format,
        item.Pages,
        item.State,
        item.Reason,
        item.Detail,
        item.Clues.Select(clue => new ImportClueDto(clue.Source, clue.Series, clue.Number, clue.Title, clue.Isbn, clue.Detail)).ToList(),
        item.Target is { } target ? new ImportTargetDto(target.SeriesId, target.Series, target.Folder, target.FileName, target.Number, target.Title) : null,
        item.DuplicateBookId,
        item.Held,
        item.BookId,
        item.PlacedPath,
        item.OriginalPath is not null,
        item.PlacedDate,
        item.CreatedDate,
        item.LastModifiedDate)
    {
        Converted = item.Converted,
        Quality = item.Quality is { } quality ? new ImportQualityDto(ToDto(quality.Import), ToDto(quality.Library), quality.Verdict, quality.Reason) : null,
        ReplacesBookId = item.ReplacesBookId,
    };

    private static ImportBookQualityDto? ToDto(BookQuality? quality) =>
        quality is null ? null : new ImportBookQualityDto(quality.Pages, quality.Width, quality.Height, quality.BytesPerPage, quality.MediaType, quality.FileSize);
}
