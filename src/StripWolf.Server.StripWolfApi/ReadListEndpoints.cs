using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.StripWolfApi;

/// <summary><c>/api/stripwolf/v1/readlists</c> as Komga's ReadListController</summary>
public static class ReadListEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/stripwolf/v1/readlists");

        group.MapGet("", async (HttpContext context, IReadListRepository readLists, IShelfRepository shelves) =>
        {
            var user = context.CurrentUser();
            var search = context.Request.Query["search"].ToString();
            var libraryIds = Http.Values(context, "library_id");
            // StripWolf: shelf_id keeps the lists with a series on that shelf (one the caller may see)
            var shelf = await ShelfEndpoints.FilterAsync(context, shelves);
            return TypedResults.Ok((await readLists.ListAsync(user.Access, Http.Paging(context, withSort: false),
                string.IsNullOrWhiteSpace(search) ? null : search, libraryIds.Count > 0 ? libraryIds : null, shelf, context.RequestAborted)).ToDto(list => list.ToDto()));
        });

        group.MapGet("/{id}", async (string id, HttpContext context, IReadListRepository readLists) =>
            TypedResults.Ok((await readLists.GetAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound()).ToDto()));

        group.MapGet("/{id}/books", async (string id, HttpContext context, IReadListRepository readLists, IBookRepository books) =>
            TypedResults.Ok(Http.Restrict(await BooksAsync(id, context, readLists, books, Http.Paging(context)), context.CurrentUser())));
        group.MapGet("/{id}/books/rows", async (string id, HttpContext context, IReadListRepository readLists, IBookRepository books) =>
            TypedResults.Ok((await BooksAsync(id, context, readLists, books, ListRows.Paging(context))).ToRows()));

        group.MapGet("/{id}/books/{bookId}/previous", (string id, string bookId, HttpContext context, IBookRepository books) => Sibling(id, bookId, false, context, books));
        group.MapGet("/{id}/books/{bookId}/next", (string id, string bookId, HttpContext context, IBookRepository books) => Sibling(id, bookId, true, context, books));

        group.MapGet("/{id}/thumbnail", Thumbnail);

        var admin = group.MapGroup("").RequireAuthorization(Policies.Admin);

        admin.MapPost("", async (HttpContext context, IReadListRepository readLists) =>
        {
            var creation = (await Http.ReadJsonAsync<ReadListCreationDto>(context)).ToDomain();
            if (string.IsNullOrWhiteSpace(creation.Name) || creation.Name.Length > 255)
            {
                throw ServiceException.BadRequest("The name must have 1 to 255 characters");
            }
            return TypedResults.Ok((await readLists.CreateAsync(creation with { Name = creation.Name.Trim() }, context.RequestAborted)).ToDto());
        });

        admin.MapMethods("/{id}", [HttpMethods.Patch], async (string id, HttpContext context, IReadListRepository readLists) =>
        {
            var update = (await Http.ReadJsonAsync<ReadListUpdateDto>(context)).ToDomain();
            if (update.Name is { } name && (string.IsNullOrWhiteSpace(name) || name.Length > 255))
            {
                throw ServiceException.BadRequest("The name must have 1 to 255 characters");
            }
            return await readLists.UpdateAsync(id, update, context.RequestAborted) ? Results.NoContent() : throw ServiceException.NotFound();
        });

        admin.MapDelete("/{id}", async (string id, HttpContext context, IReadListRepository readLists, ThumbnailFiles files) =>
        {
            var removed = await readLists.DeleteAsync(id, context.RequestAborted) ?? throw ServiceException.NotFound();
            files.Delete(removed);
            return TypedResults.NoContent();
        });
    }

    private static async Task<ResultPage<Book>> BooksAsync(string id, HttpContext context, IReadListRepository readLists, IBookRepository books, PageRequest paging)
    {
        var user = context.CurrentUser();
        if (await readLists.GetAsync(id, user.Access, context.RequestAborted) is null)
        {
            throw ServiceException.NotFound();
        }
        var filter = QueryConditions.SeriesBooks(context);
        var libraryIds = Http.Values(context, "library_id");
        var access = user.Access.Narrow(libraryIds.Count > 0 ? libraryIds : null);
        return await books.OfReadListAsync(id, filter, user.Id, access, paging, context.RequestAborted);
    }

    /// <summary>The selected read list poster, otherwise Komga's mosaic of the first four books' covers</summary>
    private static async Task<IResult> Thumbnail(string id, HttpContext context, IReadListRepository readLists, IThumbnailRepository thumbnails)
    {
        var user = context.CurrentUser();
        var readList = await readLists.GetAsync(id, user.Access, context.RequestAborted) ?? throw ServiceException.NotFound();
        if (await thumbnails.GetSelectedAsync(ThumbnailOwner.ReadList, id, context.RequestAborted) is { } selected)
        {
            return Thumbnails.Serve(context, selected);
        }
        return await Thumbnails.MosaicAsync(context, "rlm", id, ThumbnailOwner.Book, readList.BookIds);
    }

    private static async Task<IResult> Sibling(string readListId, string bookId, bool next, HttpContext context, IBookRepository books)
    {
        var user = context.CurrentUser();
        // the first and the last book have no neighbour: a routine 404, answered without an exception
        var book = await books.SiblingInReadListAsync(readListId, bookId, next, user.Id, user.Access, context.RequestAborted);
        return book is null ? ApiErrorResult.NotFound() : TypedResults.Ok(Http.Restrict(book, user));
    }
}
