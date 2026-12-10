using Microsoft.Net.Http.Headers;
using StripWolf.Server.Data.Repositories;
using StripWolf.Server.Infrastructure;
using StripWolf.Server.Reading;

namespace StripWolf.Server.Endpoints;

/// <summary>Serves stored thumbnails from disk: strong ETag (the thumbnail id changes with the image), 304 on If-None-Match</summary>
public static class Thumbnails
{
    public static IResult Serve(HttpContext context, ThumbnailRecord? thumbnail)
    {
        var files = context.RequestServices.GetRequiredService<ThumbnailFiles>();
        if (thumbnail is null || files.Find(thumbnail.FileName) is not { } path)
        {
            throw ApiException.NotFound();
        }
        context.Response.Headers.CacheControl = PageService.CacheControl;
        return TypedResults.PhysicalFile(path, string.IsNullOrEmpty(thumbnail.MediaType) ? "image/jpeg" : thumbnail.MediaType,
            lastModified: DateTime.SpecifyKind(thumbnail.LastModified, DateTimeKind.Utc),
            entityTag: new EntityTagHeaderValue("\"" + thumbnail.Id + "\""));
    }
}
