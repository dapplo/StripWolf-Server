using StripWolf.Server.Domain;
using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Contracts.Json;
using StripWolf.Server.Contracts.Komga;
using System.IO.Hashing;
using System.Text;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using StripWolf.Server.Configuration;
using StripWolf.Server.Application.Imaging;
using StripWolf.Server.Files.Images;
using StripWolf.Server.Imaging;
using StripWolf.Server.Application.IO;
using StripWolf.Server.Persistence;
using StripWolf.Server.Persistence.Repositories;
using StripWolf.Server.Infrastructure;
using StripWolf.Server.Reading;
using StripWolf.Server.Security;

namespace StripWolf.Server.Endpoints;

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
/// Poster management as in Komga, for books, series, read lists and collections: <c>GET .../thumbnails</c> (list),
/// <c>GET .../thumbnails/{thumbnailId}</c>, and for admins <c>POST .../thumbnails</c> (multipart upload, field <c>file</c>, optional
/// <c>selected</c>, default true), <c>PUT .../thumbnails/{thumbnailId}/selected</c> and <c>DELETE .../thumbnails/{thumbnailId}</c>
/// (both 202). Uploads are verified by decoding them (pixel and size limits) and stored unchanged under a server-made name.
/// </summary>
public static class ThumbnailEndpoints
{
    /// <summary>Uploaded posters are served as they are, so only formats every browser shows are accepted</summary>
    private static readonly Dictionary<string, string> UploadTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/jpeg"] = "jpg",
        ["image/png"] = "png",
        ["image/webp"] = "webp",
        ["image/gif"] = "gif",
    };

    private sealed record Owner(ThumbnailOwner Kind, string Path, string FilePrefix, Func<HttpContext, string, Task<bool>> IsVisible);

    public static void Map(IEndpointRouteBuilder app)
    {
        Map(app, new Owner(ThumbnailOwner.Book, "/api/v1/books/{id}", "ub",
            async (context, id) => await context.RequestServices.GetRequiredService<IBookRepository>().GetFileInfoAsync(id, context.CurrentUser().Access, context.RequestAborted) is not null));
        Map(app, new Owner(ThumbnailOwner.Series, "/api/v1/series/{id}", "us",
            async (context, id) => await context.RequestServices.GetRequiredService<ISeriesRepository>().GetLibraryIdAsync(id, context.CurrentUser().Access, context.RequestAborted) is not null));
        Map(app, new Owner(ThumbnailOwner.ReadList, "/api/v1/readlists/{id}", "ur",
            async (context, id) => await context.RequestServices.GetRequiredService<IReadListRepository>().GetAsync(id, context.CurrentUser().Access, context.RequestAborted) is not null));
        Map(app, new Owner(ThumbnailOwner.Collection, "/api/v1/collections/{id}", "uc",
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

        app.MapPost(owner.Path + "/thumbnails", async (string id, HttpContext context, IThumbnailRepository thumbnails, ThumbnailFiles files,
            IImageProcessor images, StripWolfOptions options) =>
        {
            await EnsureVisibleAsync(context, owner, id);
            var (data, selected) = await ReadUploadAsync(context, options.ThumbnailUploadMaxBytes);
            await using var _ = data;
            ImageDetails details;
            try
            {
                data.Position = 0;
                details = await images.VerifyAsync(data, context.RequestAborted);
            }
            catch (Exception exception) when (exception is InvalidDataException or ImageTooLargeException)
            {
                throw new ServiceException(ServiceError.UnsupportedMediaType, "The file is not a supported image");
            }
            if (!UploadTypes.TryGetValue(details.MediaType, out var extension))
            {
                throw new ServiceException(ServiceError.UnsupportedMediaType, "Posters must be JPEG, PNG, WebP or GIF images");
            }
            var thumbnail = await files.WriteAsync(owner.FilePrefix, id, ThumbnailType.UserUploaded, async destination =>
            {
                data.Position = 0;
                await data.CopyToAsync(destination, context.RequestAborted);
                return details;
            }, context.RequestAborted, extension);
            var added = await thumbnails.AddAsync(owner.Kind, id, thumbnail, selected, replaceSameType: false, context.RequestAborted);
            files.Delete(added.RemovedFiles);
            var record = added.Thumbnail;
            return owner.Kind switch
            {
                ThumbnailOwner.Book => Results.Ok(record.ToBookDto().ToDto()),
                ThumbnailOwner.Series => Results.Ok(record.ToSeriesDto().ToDto()),
                ThumbnailOwner.ReadList => Results.Ok(record.ToReadListDto().ToDto()),
                _ => Results.Ok(record.ToCollectionDto().ToDto()),
            };
        }).RequireAuthorization(Composition.Policies.Admin);

        app.MapPut(owner.Path + "/thumbnails/{thumbnailId}/selected", async (string id, string thumbnailId, HttpContext context, IThumbnailRepository thumbnails) =>
        {
            await EnsureVisibleAsync(context, owner, id);
            return await thumbnails.SelectAsync(owner.Kind, id, thumbnailId, context.RequestAborted)
                ? Results.Accepted()
                : throw ServiceException.NotFound();
        }).RequireAuthorization(Composition.Policies.Admin);

        app.MapDelete(owner.Path + "/thumbnails/{thumbnailId}", async (string id, string thumbnailId, HttpContext context, IThumbnailRepository thumbnails, ThumbnailFiles files) =>
        {
            await EnsureVisibleAsync(context, owner, id);
            var existing = await thumbnails.GetAsync(owner.Kind, id, thumbnailId, context.RequestAborted) ?? throw ServiceException.NotFound();
            if (existing.Type != ThumbnailType.UserUploaded)
            {
                // Komga: only uploaded posters can be deleted (400); generated covers come back with the next analysis, local artwork
                // with the next scan while its file is there
                throw ServiceException.BadRequest("Only uploaded posters can be deleted");
            }
            var file = await thumbnails.DeleteAsync(owner.Kind, id, thumbnailId, context.RequestAborted) ?? throw ServiceException.NotFound();
            files.Delete([file]);
            return Results.Accepted();
        }).RequireAuthorization(Composition.Policies.Admin);
    }

    private static async Task EnsureVisibleAsync(HttpContext context, Owner owner, string id)
    {
        if (!await owner.IsVisible(context, id))
        {
            throw ServiceException.NotFound();
        }
    }

    /// <summary>
    /// Reads a <c>multipart/form-data</c> body with one file part named <c>file</c> (at most <paramref name="maxBytes"/>) and an
    /// optional <c>selected</c> field. The request body limit is raised for this request only.
    /// </summary>
    /// <summary>The poster's bytes in a pooled buffer (the caller disposes it) and the <c>selected</c> flag</summary>
    private static async Task<(PooledBufferStream Data, bool Selected)> ReadUploadAsync(HttpContext context, long maxBytes)
    {
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = maxBytes + 64 * 1024;
        }
        if (!MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var contentType)
            || !contentType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase)
            || HeaderUtilities.RemoveQuotes(contentType.Boundary).Value is not { Length: > 0 and <= 200 } boundary)
        {
            throw new ServiceException(ServiceError.UnsupportedMediaType, "Expected multipart/form-data");
        }
        var reader = new MultipartReader(boundary, context.Request.Body) { HeadersCountLimit = 16, HeadersLengthLimit = 8 * 1024 };
        PooledBufferStream? data = null;
        var selected = true;
        var sections = 0;
        try
        {
            while (await reader.ReadNextSectionAsync(context.RequestAborted) is { } section)
            {
                if (++sections > 8)
                {
                    throw ServiceException.BadRequest("Too many form fields");
                }
                if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition) || !disposition.DispositionType.Equals("form-data", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                var name = HeaderUtilities.RemoveQuotes(disposition.Name).Value;
                if (name == "file" && data is null)
                {
                    data = await PooledBufferStream.CopyFromAsync(section.Body, maxBytes,
                        () => new ServiceException(ServiceError.PayloadTooLarge, $"Posters are limited to {maxBytes / 1024 / 1024} MB"), context.RequestAborted);
                }
                else if (name == "selected")
                {
                    using var text = new StreamReader(section.Body);
                    var value = new char[16];
                    var count = await text.ReadBlockAsync(value, context.RequestAborted);
                    selected = !bool.TryParse(new string(value, 0, count).Trim(), out var flag) || flag;
                }
            }
            if (Http.Flag(context, "selected") is { } query)
            {
                selected = query;
            }
            return (data is { Length: > 0 } ? data : throw ServiceException.BadRequest("A file part named 'file' is required"), selected);
        }
        catch
        {
            data?.Dispose();
            throw;
        }
    }
}
