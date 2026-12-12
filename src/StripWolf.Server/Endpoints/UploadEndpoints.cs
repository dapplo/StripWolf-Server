using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Contracts.Komga;
using System.Globalization;
using Microsoft.Net.Http.Headers;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence;
using StripWolf.Server.Persistence.Repositories;
using StripWolf.Server.Infrastructure;
using StripWolf.Server.Reading;
using StripWolf.Server.Security;
using StripWolf.Server.Uploads;

namespace StripWolf.Server.Endpoints;

/// <summary>
/// Uploads, replacing and deleting book files of writable libraries (<c>/api/stripwolf/v1/...</c>); wire protocol in
/// docs/stripwolf-api.md, "Uploads". Everything here needs the UPLOAD role (or ADMIN) except reading a book's file state; an upload
/// that replaces a book needs BOOK_REPLACE too (checked in <see cref="UploadService"/> at creation and completion).
/// </summary>
public static class UploadEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/stripwolf/v1");
        var upload = group.MapGroup("").RequireAuthorization(Composition.Policies.Upload);

        upload.MapPost("/uploads", async (HttpContext context, UploadService uploads) =>
        {
            var request = (await Http.ReadJsonAsync<UploadCreateDto>(context)).ToDomain();
            var row = await uploads.CreateAsync(context.CurrentUser(), request, context.RequestAborted);
            NoStore(context, row.Received);
            return TypedResults.Created($"/api/stripwolf/v1/uploads/{row.Id}", uploads.Describe(row).ToDto());
        });

        upload.MapMethods("/uploads/{id}", [HttpMethods.Get, HttpMethods.Head], async (string id, HttpContext context, UploadService uploads) =>
        {
            var row = await uploads.GetOwnAsync(context.CurrentUser(), id, context.RequestAborted);
            NoStore(context, row.Received);
            return TypedResults.Ok(uploads.Describe(row).ToDto());
        });

        upload.MapPatch("/uploads/{id}", async (string id, HttpContext context, UploadService uploads) =>
        {
            if (!MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var type)
                || !type.MediaType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase))
            {
                throw new ServiceException(ServiceError.UnsupportedMediaType, "Chunks are sent as application/octet-stream");
            }
            if (!long.TryParse(context.Request.Query["offset"].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var offset))
            {
                throw ServiceException.BadRequest("offset (the number of bytes already sent) is required");
            }
            var row = await uploads.AppendAsync(context.CurrentUser(), id, offset, new HttpUploadBody(context));
            NoStore(context, row.Received);
            return TypedResults.Ok(uploads.Describe(row).ToDto());
        });

        upload.MapDelete("/uploads/{id}", async (string id, HttpContext context, UploadService uploads) =>
        {
            await uploads.CancelAsync(context.CurrentUser(), id, context.RequestAborted);
            return TypedResults.NoContent();
        });

        upload.MapPost("/uploads/{id}/complete", async (string id, HttpContext context, UploadService uploads) =>
        {
            var user = context.CurrentUser();
            return Stored(context, user, await uploads.CompleteAsync(user, id, context.RequestAborted));
        });

        upload.MapPost("/libraries/{id}/books", async (string id, HttpContext context, UploadService uploads) =>
        {
            var user = context.CurrentUser();
            return Stored(context, user, await uploads.UploadDirectAsync(user, id, new HttpUploadBody(context)));
        });

        upload.MapGet("/libraries/{id}/folders", async (string id, HttpContext context, UploadService uploads, IUploadRepository repository) =>
        {
            var user = context.CurrentUser();
            var library = (await uploads.UploadLibrariesAsync(user, context.RequestAborted)).FirstOrDefault(library => library.Id == id)
                ?? throw ServiceException.NotFound();
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new LibraryFoldersDto(library.Id, await repository.ListSeriesFoldersAsync(library.Id, context.RequestAborted)));
        });

        group.MapGet("/books/{id}/file", async Task<IResult> (string id, HttpContext context, IUploadRepository repository, ILibraryRepository libraries) =>
        {
            if (context.Request.Query.ContainsKey("format"))
            {
                return await ConversionEndpoints.CbzAsync(id, context);
            }
            var user = context.CurrentUser();
            var state = await repository.GetFileStateAsync(id, user.Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            var mayUpload = UploadService.MayUpload(user);
            // a hidden book is replaced through its replacement (also one the caller cannot see)
            var mayReplace = UploadService.MayReplace(user) && await repository.FindLiveReplacementAsync(state.BookId, context.RequestAborted) is null;
            var own = user.IsAdmin || (state.UploadedBy is not null && state.UploadedBy == user.Id);
            // the file can be changed only in the write folder (or under the root of a writable library)
            var writable = state.Writable && await libraries.GetAsync(state.LibraryId, LibraryAccess.All, context.RequestAborted) is { } library
                && LibraryFiles.CanDelete(library, state.Url);
            // Replacing never touches the book's file (it is only hidden), so it needs no ownership: the role and the access suffice
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new BookFileStateDto
            {
                BookId = state.BookId,
                LibraryId = state.LibraryId,
                Writable = writable,
                CanReplace = mayReplace,
                CanDelete = mayUpload && writable && own,
                UploadedBy = state.UploadedBy,
                UploadedDate = state.UploadedDate,
                Supersedes = state.Supersedes,
                SupersededBy = state.SupersededBy,
                Converted = state.Converted,
            });
        });

        upload.MapDelete("/books/{id}", async (string id, HttpContext context, IUploadRepository repository, ILibraryRepository libraries, ThumbnailFiles thumbnails,
            IConversionRepository conversions, ILogger<UploadService> logger) =>
        {
            var user = context.CurrentUser();
            var state = await repository.GetFileStateAsync(id, user.Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            var library = await libraries.GetAsync(state.LibraryId, LibraryAccess.All, context.RequestAborted) ?? throw ServiceException.NotFound();
            if (!state.Writable || !LibraryFiles.CanDelete(library, state.Url))
            {
                throw new ServiceException(ServiceError.Conflict, "Files of read-only libraries are never deleted (only files in the write folder)");
            }
            if (!user.IsAdmin && state.UploadedBy != user.Id)
            {
                throw new ServiceException(ServiceError.Forbidden, "Only admins and the uploader may delete this file");
            }
            try
            {
                LibraryFiles.Delete(library, state.Url);
            }
            catch (LibraryWriteException exception)
            {
                throw new ServiceException(ServiceError.Conflict, "The file cannot be deleted: " + exception.Message);
            }
            // the CBZ the server stored for the book goes with it
            var stored = await conversions.GetStoredAsync(state.BookId, CancellationToken.None);
            thumbnails.Delete(await repository.DeleteBookAsync(state.BookId, CancellationToken.None));
            if (stored is not null && File.Exists(stored.File))
            {
                try
                {
                    LibraryFiles.Delete(library, stored.File);
                }
                catch (IOException exception)
                {
                    logger.LogWarning("The stored CBZ of book {Book} could not be deleted: {Reason}", state.BookId, exception.Message);
                }
            }
            if (Path.GetDirectoryName(state.Url) is { } folder)
            {
                LibraryFiles.DeleteFolderIfEmpty(library, folder);
            }
            logger.LogInformation("Book {Book} deleted by {User}", state.BookId, user.Id);
            return TypedResults.NoContent();
        });
    }

    /// <summary>A stored upload is always a new book (a replacement too: the original is hidden, never overwritten)</summary>
    private static IResult Stored(HttpContext context, AuthenticatedUser user, Book book)
    {
        context.Response.Headers.CacheControl = "no-store";
        return TypedResults.Created($"/api/v1/books/{book.Id}", Http.Restrict(book, user));
    }

    private static void NoStore(HttpContext context, long offset)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers[UploadService.OffsetHeader] = offset.ToString(CultureInfo.InvariantCulture);
    }
}
