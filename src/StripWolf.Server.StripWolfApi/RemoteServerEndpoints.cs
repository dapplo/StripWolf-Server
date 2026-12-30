namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// The remote servers, for admins (docs/imports.md "Import from a remote server", docs/remote-sync.md, docs/stripwolf-api.md "Remote
/// servers"): one list of remote Komga and StripWolf Servers with their addresses and keys, used by the sync and by imports, and the
/// browsing of a remote's libraries, series, books and covers through this server (the key never reaches the browser).
/// </summary>
public static class RemoteServerEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Api.AdminPrefix + "/remote-servers").RequireAuthorization(Policies.Admin);

        group.MapGet("", async (HttpContext context, RemoteServerService servers) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok((await servers.ListAsync(context.RequestAborted)).Select(ToDto).ToList());
        });

        group.MapPost("", async (HttpContext context, RemoteServerService servers, TaskQueue queue) =>
        {
            var body = await Http.ReadJsonAsync<RemoteServerRequestDto>(context);
            var created = ToDto(await servers.CreateAsync(ToDomain(body), context.RequestAborted));
            // there is a new place to look for missing books
            queue.Enqueue(new FindUnfinishedWorkTask());
            return TypedResults.Ok(created);
        });

        group.MapGet("/{id}", async (string id, HttpContext context, RemoteServerService servers) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(ToDto(await servers.GetAsync(id, context.RequestAborted)));
        });

        group.MapPatch("/{id}", async (string id, HttpContext context, RemoteServerService servers) =>
        {
            var body = await Http.ReadJsonAsync<RemoteServerRequestDto>(context);
            return TypedResults.Ok(ToDto(await servers.UpdateAsync(id, ToDomain(body), context.RequestAborted)));
        });

        group.MapDelete("/{id}", async (string id, HttpContext context, RemoteSyncService sync, RemoteImportService remoteImports) =>
        {
            await RemoteSyncEndpoints.DeleteRemoteAsync(id, sync, remoteImports, context.RequestAborted);
            return TypedResults.NoContent();
        });

        group.MapGet("/{id}/libraries", async (string id, HttpContext context, RemoteServerService servers) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var libraries = await RemoteSyncEndpoints.Remote(() => servers.LibrariesAsync(id, context.RequestAborted));
            return TypedResults.Ok(libraries.Select(library => new RemoteServerLibraryDto(library.Id, library.Name)).ToList());
        });

        // a page of series, searched by a part of the title (?libraryId= one library, ?cursor= the previous page's next)
        group.MapGet("/{id}/series", async (string id, HttpContext context, RemoteServerService servers, string? libraryId, string? search, string? cursor) =>
        {
            var page = await RemoteSyncEndpoints.Remote(() => servers.SeriesAsync(id, string.IsNullOrEmpty(libraryId) ? null : libraryId,
                search is { Length: > 200 } ? search[..200] : search, string.IsNullOrEmpty(cursor) ? null : cursor, context.RequestAborted));
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new RemoteServerSeriesPageDto(
                page.Content.Select(series => new RemoteServerSeriesDto(series.Id, series.LibraryId, series.Title, series.Books)).ToList(), page.Next));
        });

        group.MapGet("/{id}/series/{seriesId}/books", async (string id, string seriesId, HttpContext context, RemoteImportService remoteImports) =>
        {
            var books = await RemoteSyncEndpoints.Remote(() => remoteImports.BooksAsync(id, seriesId, context.RequestAborted));
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(books.Select(choice => new RemoteBookPickDto(choice.Book.Id, choice.Book.SeriesId, choice.Book.FileName, choice.Book.Size,
                choice.Book.Title, choice.Book.Number, choice.Book.Isbn, choice.Status, choice.Import is { } import ? RemoteImportEndpoints.ToDto(import) : null,
                choice.Local is { } local ? new RemoteBookLocalDto(local.Id, local.LibraryId, local.FileName) : null)).ToList());
        });

        group.MapGet("/{id}/series/{seriesId}/thumbnail", (string id, string seriesId, HttpContext context, RemoteServerService servers) =>
            ThumbnailAsync(context, () => servers.ThumbnailAsync(id, series: true, seriesId, context.RequestAborted)));

        group.MapGet("/{id}/books/{bookId}/thumbnail", (string id, string bookId, HttpContext context, RemoteServerService servers) =>
            ThumbnailAsync(context, () => servers.ThumbnailAsync(id, series: false, bookId, context.RequestAborted)));
    }

    /// <summary>A remote cover, kept by the browser for an hour; 404 when the remote has none or cannot be read (a missing cover is no error)</summary>
    private static async Task<IResult> ThumbnailAsync(HttpContext context, Func<Task<RemoteImage?>> read)
    {
        RemoteImage? image;
        try
        {
            image = await read();
        }
        catch (RemoteException)
        {
            image = null;
        }
        if (image is null)
        {
            return ApiErrorResult.NotFound();
        }
        context.Response.Headers.CacheControl = "private, max-age=3600";
        return Results.File(image.Bytes, image.ContentType);
    }

    private static RemoteServerRequest ToDomain(RemoteServerRequestDto body) => new(body.Name, body.Kind, body.Url, body.ApiKey, body.Sync);

    internal static RemoteServerDto ToDto(RemoteServer remote) =>
        new(remote.Id, remote.Name, remote.Kind, remote.Url, remote.KeyHint, remote.Sync, remote.CreatedDate, remote.LastModifiedDate);
}

/// <summary>Books picked on remote servers to import (docs/imports.md "Import from a remote server")</summary>
public static class RemoteImportEndpoints
{
    /// <summary>The most picks one list returns</summary>
    public const int MaxList = 500;

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Api.AdminPrefix + "/imports/remote").RequireAuthorization(Policies.Admin);

        group.MapGet("/targets", async (HttpContext context, RemoteImportService remoteImports) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok((await remoteImports.TargetsAsync(context.RequestAborted))
                .Select(target => new RemoteImportTargetDto(target.LibraryId, target.Name, target.Problem?.Reason)
                {
                    ProblemCode = target.Problem?.Code,
                    ProblemLibrary = target.Problem?.Library,
                }).ToList());
        });

        // how many picks are in each state (?libraryId= one library)
        group.MapGet("/counts", async (HttpContext context, RemoteImportService remoteImports, string? libraryId) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var counts = await remoteImports.CountsAsync(string.IsNullOrEmpty(libraryId) ? null : libraryId, context.RequestAborted);
            return TypedResults.Ok(new RemoteImportCountsDto(counts.Failed, counts.Downloading, counts.Queued, counts.Downloaded, counts.ToDecide));
        });

        // the picks: failed, still to download, downloaded (?remoteId= one remote, ?libraryId= one library, ?state= some states)
        group.MapGet("", async (HttpContext context, RemoteImportService remoteImports, string? remoteId, string? libraryId, string? state, int? size) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var states = (state ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var list = await remoteImports.ListAsync(string.IsNullOrEmpty(remoteId) ? null : remoteId, string.IsNullOrEmpty(libraryId) ? null : libraryId, states,
                Math.Clamp(size ?? 100, 1, MaxList), context.RequestAborted);
            return TypedResults.Ok(list.Select(ToDto).ToList());
        });

        group.MapPost("", async (HttpContext context, RemoteImportService remoteImports) =>
        {
            var body = await Http.ReadJsonAsync<RemoteImportRequestDto>(context);
            if (string.IsNullOrEmpty(body.RemoteId) || string.IsNullOrEmpty(body.LibraryId) || string.IsNullOrEmpty(body.SeriesId))
            {
                throw ServiceException.BadRequest("remoteId, libraryId and seriesId are required");
            }
            var added = await RemoteSyncEndpoints.Remote(() => remoteImports.PickAsync(body.RemoteId, body.LibraryId, body.SeriesId, body.BookIds ?? [], context.RequestAborted));
            return TypedResults.Ok(added.Select(ToDto).ToList());
        });

        group.MapPost("/{id:long}/retry", async (long id, HttpContext context, RemoteImportService remoteImports) =>
            TypedResults.Ok(ToDto(await remoteImports.RetryAsync(id, context.RequestAborted))));

        group.MapDelete("/{id:long}", async (long id, HttpContext context, RemoteImportService remoteImports) =>
        {
            await remoteImports.RemoveAsync(id, context.RequestAborted);
            return TypedResults.NoContent();
        });
    }

    internal static RemoteImportDto ToDto(RemoteImport import) => new(import.Id, import.RemoteId, import.RemoteBookId, import.LibraryId, import.Series, import.FileName,
        import.Size, import.State, import.Error, import.Path, import.Bytes, import.CreatedDate, import.EndedDate);
}
