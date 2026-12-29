using System.IO.Hashing;
using System.Text;
using Microsoft.Net.Http.Headers;

namespace StripWolf.Server.KomgaApi.Endpoints;

/// <summary>
/// Serves stored thumbnails from disk: strong ETag (the thumbnail id changes with the image), 304 on If-None-Match; cacheable for a
/// year (immutable) when the request names the thumbnail's id as <c>?v=</c>
/// </summary>
public static class Thumbnails
{
    public static IResult Serve(HttpContext context, ThumbnailRecord? thumbnail)
    {
        var files = context.RequestServices.GetRequiredService<ThumbnailFiles>();
        if (thumbnail is null || files.Find(thumbnail.FileName) is not { } path)
        {
            // routine (a book not analyzed yet, a series of such books): answered without an exception
            return ApiErrorResult.NotFound();
        }
        // a versioned URL (?v= the thumbnail id, from the DTO's thumbnailId) never changes its content: the browser may keep it without
        // asking again; any other URL (Komga clients, a stale version) is revalidated as before
        context.Response.Headers.CacheControl = context.Request.Query["v"] == thumbnail.Id ? PageService.ImmutableCacheControl : PageService.CacheControl;
        return TypedResults.PhysicalFile(path, string.IsNullOrEmpty(thumbnail.MediaType) ? "image/jpeg" : thumbnail.MediaType,
            lastModified: DateTime.SpecifyKind(thumbnail.LastModified, DateTimeKind.Utc),
            entityTag: new EntityTagHeaderValue("\"" + thumbnail.Id + "\""));
    }

    /// <summary>
    /// Komga's read list and collection poster when none is selected: a mosaic of the first four members' covers (repeated when
    /// fewer), cached on disk under a name derived from the owner id and the cover ids, so it is rebuilt only when a cover changes.
    /// </summary>
    public static async Task<IResult> MosaicAsync(HttpContext context, string prefix, string ownerId, ThumbnailOwner memberKind, IReadOnlyList<string> memberIds)
    {
        var services = context.RequestServices;
        var thumbnails = services.GetRequiredService<IThumbnailRepository>();
        var files = services.GetRequiredService<ThumbnailFiles>();
        var paths = services.GetRequiredService<ServerPaths>();
        var images = services.GetRequiredService<IImageProcessor>();
        var options = services.GetRequiredService<StripWolfOptions>();
        var user = context.CurrentUser();

        var ids = new List<string>();
        while (memberIds.Count > 0 && ids.Count < 4)
        {
            ids.AddRange(memberIds.Take(4 - ids.Count));
        }
        var covers = await thumbnails.GetCoversAsync(memberKind, ids.Distinct().ToList(), user.Id, user.Access, context.RequestAborted);
        var height = Math.Clamp(options.ThumbnailHeight, 50, 2000);
        var width = (int)Math.Round(height * 0.7066666667);
        var key = string.Join('|', ids.Select(id => covers.TryGetValue(id, out var cover) ? cover.Id : "-")) + $"|{width}x{height}";
        var hash = Convert.ToHexStringLower(XxHash128.Hash(Encoding.UTF8.GetBytes(key)));
        var fileName = $"{prefix}-{ownerId}-{hash}.jpg";
        var path = paths.ThumbnailFile(fileName) ?? throw ServiceException.NotFound();
        if (!File.Exists(path))
        {
            var sources = new List<byte[]>();
            foreach (var id in ids)
            {
                sources.Add(covers.TryGetValue(id, out var cover) && files.Find(cover.FileName) is { } coverPath
                    ? await File.ReadAllBytesAsync(coverPath, context.RequestAborted)
                    : []);
            }
            foreach (var old in Directory.EnumerateFiles(paths.ThumbnailsPath, $"{prefix}-{ownerId}-*.jpg"))
            {
                files.Delete([Path.GetFileName(old)]);
            }
            await files.WriteRawAsync(fileName, destination => images.CreateMosaicAsync(sources, destination, width, height, context.RequestAborted), context.RequestAborted);
        }
        context.Response.Headers.CacheControl = "private, max-age=0, must-revalidate";
        return TypedResults.PhysicalFile(path, "image/jpeg", entityTag: new EntityTagHeaderValue("\"" + hash + "\""));
    }
}

/// <summary>
/// The posters of books, series, read lists and collections, as Komga: <c>GET .../thumbnails</c> (list) and
/// <c>GET .../thumbnails/{thumbnailId}</c>
/// </summary>
public static class ThumbnailEndpoints
{
    private sealed record Owner(ThumbnailOwner Kind, string Path, Func<HttpContext, string, Task<bool>> IsVisible);

    public static void Map(IEndpointRouteBuilder app)
    {
        Map(app, new Owner(ThumbnailOwner.Book, "/api/v1/books/{id}",
            async (context, id) => await context.RequestServices.GetRequiredService<IBookRepository>().GetFileInfoAsync(id, context.CurrentUser().Access, context.RequestAborted) is not null));
        Map(app, new Owner(ThumbnailOwner.Series, "/api/v1/series/{id}",
            async (context, id) => await context.RequestServices.GetRequiredService<ISeriesRepository>().GetLibraryIdAsync(id, context.CurrentUser().Access, context.RequestAborted) is not null));
        Map(app, new Owner(ThumbnailOwner.ReadList, "/api/v1/readlists/{id}",
            async (context, id) => await context.RequestServices.GetRequiredService<IReadListRepository>().GetAsync(id, context.CurrentUser().Access, context.RequestAborted) is not null));
        Map(app, new Owner(ThumbnailOwner.Collection, "/api/v1/collections/{id}",
            async (context, id) => await context.RequestServices.GetRequiredService<ICollectionRepository>().GetAsync(id, context.CurrentUser().Access, context.RequestAborted) is not null));
    }

    private static void Map(IEndpointRouteBuilder app, Owner owner)
    {
        app.MapGet(owner.Path + "/thumbnails", async (string id, HttpContext context, IThumbnailRepository thumbnails) =>
        {
            await EnsureVisibleAsync(context, owner, id);
            var list = await thumbnails.ListAsync(owner.Kind, id, context.RequestAborted);
            // the concrete DTO lists are registered in KomgaJsonContext
            return owner.Kind switch
            {
                ThumbnailOwner.Book => Results.Ok(list.Select(t => t.ToBookDto().ToDto()).ToList()),
                ThumbnailOwner.Series => Results.Ok(list.Select(t => t.ToSeriesDto().ToDto()).ToList()),
                ThumbnailOwner.ReadList => Results.Ok(list.Select(t => t.ToReadListDto().ToDto()).ToList()),
                _ => Results.Ok(list.Select(t => t.ToCollectionDto().ToDto()).ToList()),
            };
        });

        app.MapGet(owner.Path + "/thumbnails/{thumbnailId}", async (string id, string thumbnailId, HttpContext context, IThumbnailRepository thumbnails) =>
        {
            await EnsureVisibleAsync(context, owner, id);
            return Thumbnails.Serve(context, await thumbnails.GetAsync(owner.Kind, id, thumbnailId, context.RequestAborted));
        });
    }

    private static async Task EnsureVisibleAsync(HttpContext context, Owner owner, string id)
    {
        if (!await owner.IsVisible(context, id))
        {
            throw ServiceException.NotFound();
        }
    }
}
