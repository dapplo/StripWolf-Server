using System.IO.Hashing;
using System.Text;
using Microsoft.Net.Http.Headers;
using StripWolf.Server.Configuration;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Contracts.Komga.Search;
using StripWolf.Server.Core.Images;
using StripWolf.Server.Data;
using StripWolf.Server.Data.Repositories;
using StripWolf.Server.Infrastructure;
using StripWolf.Server.Reading;
using StripWolf.Server.Security;

namespace StripWolf.Server.Endpoints;

/// <summary><c>/api/v1/readlists</c> as Komga's ReadListController</summary>
public static class ReadListEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/readlists");

        group.MapGet("", async (HttpContext context, ReadListRepository readLists) =>
        {
            var user = context.CurrentUser();
            var search = context.Request.Query["search"].ToString();
            var libraryIds = Http.Values(context, "library_id");
            return TypedResults.Ok(await readLists.ListAsync(user.Access, Http.Paging(context, withSort: false),
                string.IsNullOrWhiteSpace(search) ? null : search, libraryIds.Count > 0 ? libraryIds : null, context.RequestAborted));
        });

        group.MapGet("/{id}", async (string id, HttpContext context, ReadListRepository readLists) =>
            TypedResults.Ok(await readLists.GetAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ApiException.NotFound()));

        group.MapGet("/{id}/books", async (string id, HttpContext context, ReadListRepository readLists, BookRepository books) =>
        {
            var user = context.CurrentUser();
            if (await readLists.GetAsync(id, user.Access, context.RequestAborted) is null)
            {
                throw ApiException.NotFound();
            }
            var filter = QueryConditions.SeriesBooks(context);
            var libraryIds = Http.Values(context, "library_id");
            var access = user.Access.Narrow(libraryIds.Count > 0 ? libraryIds : null);
            var page = await books.OfReadListAsync(id, filter, user.Id, access, Http.Paging(context), context.RequestAborted);
            return TypedResults.Ok(Http.Restrict(page, user));
        });

        group.MapGet("/{id}/books/{bookId}/previous", (string id, string bookId, HttpContext context, BookRepository books) => Sibling(id, bookId, false, context, books));
        group.MapGet("/{id}/books/{bookId}/next", (string id, string bookId, HttpContext context, BookRepository books) => Sibling(id, bookId, true, context, books));

        group.MapGet("/{id}/thumbnail", Thumbnail);

        var admin = group.MapGroup("").RequireAuthorization(Composition.Policies.Admin);

        admin.MapPost("", async (HttpContext context, ReadListRepository readLists) =>
        {
            var creation = await Http.ReadJsonAsync<ReadListCreationDto>(context);
            if (string.IsNullOrWhiteSpace(creation.Name) || creation.Name.Length > 255)
            {
                throw ApiException.BadRequest("The name must have 1 to 255 characters");
            }
            return TypedResults.Ok(await readLists.CreateAsync(creation with { Name = creation.Name.Trim() }, context.RequestAborted));
        });

        admin.MapMethods("/{id}", [HttpMethods.Patch], async (string id, HttpContext context, ReadListRepository readLists) =>
        {
            var update = await Http.ReadJsonAsync<ReadListUpdateDto>(context);
            if (update.Name is { } name && (string.IsNullOrWhiteSpace(name) || name.Length > 255))
            {
                throw ApiException.BadRequest("The name must have 1 to 255 characters");
            }
            return await readLists.UpdateAsync(id, update, context.RequestAborted) ? Results.NoContent() : throw ApiException.NotFound();
        });

        admin.MapDelete("/{id}", async (string id, HttpContext context, ReadListRepository readLists, ThumbnailFiles files) =>
        {
            var removed = await readLists.DeleteAsync(id, context.RequestAborted) ?? throw ApiException.NotFound();
            files.Delete(removed);
            return TypedResults.NoContent();
        });
    }

    /// <summary>
    /// The selected read list poster, otherwise Komga's mosaic of the first four books' covers (repeated when fewer), cached on disk
    /// under a name derived from the read list id and the cover ids, so it is rebuilt only when a cover changes.
    /// </summary>
    private static async Task<IResult> Thumbnail(string id, HttpContext context, ReadListRepository readLists, ThumbnailRepository thumbnails,
        ThumbnailFiles files, ServerPaths paths, ImageService images, StripWolfOptions options)
    {
        var user = context.CurrentUser();
        var readList = await readLists.GetAsync(id, user.Access, context.RequestAborted) ?? throw ApiException.NotFound();
        if (await thumbnails.GetSelectedAsync(ThumbnailOwner.ReadList, id, context.RequestAborted) is { } selected)
        {
            return Thumbnails.Serve(context, selected);
        }
        var bookIds = new List<string>();
        while (readList.BookIds.Count > 0 && bookIds.Count < 4)
        {
            bookIds.AddRange(readList.BookIds.Take(4 - bookIds.Count));
        }
        var covers = await thumbnails.GetCoversAsync(ThumbnailOwner.Book, bookIds.Distinct().ToList(), user.Id, user.Access, context.RequestAborted);
        var height = Math.Clamp(options.ThumbnailHeight, 50, 2000);
        var width = (int)Math.Round(height * 0.7066666667);
        var key = string.Join('|', bookIds.Select(bookId => covers.TryGetValue(bookId, out var cover) ? cover.Id : "-")) + $"|{width}x{height}";
        var hash = Convert.ToHexStringLower(XxHash128.Hash(Encoding.UTF8.GetBytes(key)));
        var fileName = $"rlm-{id}-{hash}.jpg";
        var path = paths.ThumbnailFile(fileName) ?? throw ApiException.NotFound();
        if (!File.Exists(path))
        {
            var sources = new List<byte[]>();
            foreach (var bookId in bookIds)
            {
                if (covers.TryGetValue(bookId, out var cover) && files.Find(cover.FileName) is { } coverPath)
                {
                    sources.Add(await File.ReadAllBytesAsync(coverPath, context.RequestAborted));
                }
                else
                {
                    sources.Add([]);
                }
            }
            foreach (var old in Directory.EnumerateFiles(paths.ThumbnailsPath, $"rlm-{id}-*.jpg"))
            {
                files.Delete([Path.GetFileName(old)]);
            }
            await files.WriteRawAsync(fileName, destination => images.CreateMosaicAsync(sources, destination, width, height, context.RequestAborted), context.RequestAborted);
        }
        context.Response.Headers.CacheControl = "private, max-age=3600";
        return TypedResults.PhysicalFile(path, "image/jpeg", entityTag: new EntityTagHeaderValue("\"" + hash + "\""));
    }

    private static async Task<IResult> Sibling(string readListId, string bookId, bool next, HttpContext context, BookRepository books)
    {
        var user = context.CurrentUser();
        var book = await books.SiblingInReadListAsync(readListId, bookId, next, user.Id, user.Access, context.RequestAborted) ?? throw ApiException.NotFound();
        return TypedResults.Ok(Http.Restrict(book, user));
    }
}
