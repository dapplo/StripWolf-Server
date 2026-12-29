using System.Globalization;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.StripWolfApi;

/// <summary><c>/api/stripwolf/v1/books</c> as Komga's BookController: lists, details, pages, file download, read progress</summary>
public static class BookEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/stripwolf/v1/books");
        // the per-book tasks are server administration
        var admin = app.MapGroup(Api.AdminPrefix + "/books");

        group.MapPost("/list", async (HttpContext context, IBookRepository books, IShelfRepository shelves) =>
            TypedResults.Ok(Http.Restrict(await ListAsync(context, books, shelves, Http.Paging(context)), context.CurrentUser())));
        group.MapPost("/list/rows", async (HttpContext context, IBookRepository books, IShelfRepository shelves) =>
            TypedResults.Ok((await ListAsync(context, books, shelves, ListRows.Paging(context))).ToRows()));

        group.MapGet("", async (HttpContext context, IBookRepository books) =>
        {
            var user = context.CurrentUser();
            var search = QueryConditions.Books(context);
            // StripWolf addition for admins: superseded=true lists the originals hidden by an uploaded replacement
            var superseded = Http.Flag(context, "superseded") switch
            {
                true when user.IsAdmin => SupersededFilter.Only,
                true => throw ServiceException.Forbidden(),
                _ => SupersededFilter.Hide,
            };
            var page = await books.SearchAsync(search, user.Id, user.Access, DefaultSort(Http.Paging(context), search), context.RequestAborted, superseded);
            return TypedResults.Ok(Http.Restrict(page, user));
        });

        group.MapGet("/latest", async (HttpContext context, IBookRepository books) =>
        {
            var user = context.CurrentUser();
            var page = await books.LatestAsync(user.Id, user.Access, Http.Paging(context, withSort: false), context.RequestAborted);
            return TypedResults.Ok(Http.Restrict(page, user));
        });

        // StripWolf only: what was added, newest first (latest also brings up every changed book)
        group.MapGet("/new", async (HttpContext context, IBookRepository books, RecentLists recent) =>
            TypedResults.Ok(Http.Restrict(await NewAsync(context, books, recent, Http.Paging(context, withSort: false)), context.CurrentUser())));
        group.MapGet("/new/rows", async (HttpContext context, IBookRepository books, RecentLists recent) =>
            TypedResults.Ok((await NewAsync(context, books, recent, ListRows.Paging(context, withSort: false))).ToRows()));

        // StripWolf only: the books in progress without the series the caller set aside
        group.MapGet("/keep-reading", async (HttpContext context, IBookRepository books) =>
            TypedResults.Ok(Http.Restrict(await KeepReadingAsync(context, books, Http.Paging(context, withSort: false)), context.CurrentUser())));
        group.MapGet("/keep-reading/rows", async (HttpContext context, IBookRepository books) =>
            TypedResults.Ok((await KeepReadingAsync(context, books, ListRows.Paging(context, withSort: false))).ToRows()));

        // unlike Komga's without the series the caller set aside
        group.MapGet("/ondeck", async (HttpContext context, IBookRepository books) =>
            TypedResults.Ok(Http.Restrict(await OnDeckAsync(context, books, Http.Paging(context, withSort: false)), context.CurrentUser())));
        group.MapGet("/ondeck/rows", async (HttpContext context, IBookRepository books) =>
            TypedResults.Ok((await OnDeckAsync(context, books, ListRows.Paging(context, withSort: false))).ToRows()));

        group.MapGet("/{id}", async Task<IResult> (string id, HttpContext context, IBookRepository books) =>
        {
            var user = context.CurrentUser();
            var book = await books.GetAsync(id, user.Id, Http.ById(user), context.RequestAborted);
            return book is null ? ApiErrorResult.NotFound() : TypedResults.Ok(Http.Restrict(book, user));
        });

        group.MapGet("/{id}/previous", (string id, HttpContext context, IBookRepository books) => Sibling(id, false, context, books));
        group.MapGet("/{id}/next", (string id, HttpContext context, IBookRepository books) => Sibling(id, true, context, books));

        group.MapGet("/{id}/readlists", async Task<IResult> (string id, HttpContext context, IBookRepository books, IReadListRepository readLists) =>
        {
            var user = context.CurrentUser();
            if (await books.GetFileInfoAsync(id, Http.ById(user), context.RequestAborted) is null)
            {
                return ApiErrorResult.NotFound();
            }
            return TypedResults.Ok((await readLists.ListForBookAsync(id, Http.ById(user), context.RequestAborted)).ToDto(list => list.ToDto()));
        });

        group.MapGet("/{id}/thumbnail", async (string id, HttpContext context, IThumbnailRepository thumbnails) =>
            Thumbnails.Serve(context, await thumbnails.GetBookCoverAsync(id, Http.ById(context.CurrentUser()), context.RequestAborted)));

        group.MapGet("/{id}/pages", async Task<IResult> (string id, HttpContext context, IBookRepository books, PageReader reader) =>
        {
            var user = context.CurrentUser();
            // the reader asks for the pages of books not analyzed yet too: 404 without an exception
            var info = await books.GetFileInfoAsync(id, Http.ById(user), context.RequestAborted);
            switch (info?.MediaStatus)
            {
                case null: return ApiErrorResult.NotFound();
                case "UNKNOWN": return ApiErrorResult.NotFound("Book has not been analyzed yet");
                case "OUTDATED": return ApiErrorResult.NotFound("Book is outdated and must be re-analyzed");
                case "ERROR": return ApiErrorResult.NotFound("Book analysis failed");
                case "UNSUPPORTED": return ApiErrorResult.NotFound("Book format is not supported");
            }
            var list = await books.GetPagesAsync(id, Http.ById(user), context.RequestAborted);
            if (list is null)
            {
                return ApiErrorResult.NotFound();
            }
            // ?rendition=cbz: the pages as they are in the CBZ the server stored for the book, such as its smaller copy
            var stored = context.Request.Query["rendition"].ToString() switch
            {
                "" => null,
                var rendition when string.Equals(rendition, BookRenditions.Cbz, StringComparison.OrdinalIgnoreCase) =>
                    await reader.StoredPagesAsync(info, Http.ById(user), context.RequestAborted),
                _ => throw ServiceException.BadRequest("Unknown rendition of the pages; use rendition=cbz"),
            };
            if (stored is not null)
            {
                var withNames = Http.Flag(context, "fileNames") == true;
                return TypedResults.Ok(list.ToDto(page => stored.TryGetValue(page.Number, out var at) ? InCbz(page, at, withNames).ToDto() : page.ToDto()));
            }
            // the entry names are read from the book's file (docs/architecture.md, "Page rows"), only for a client that asks for them:
            // neither the browser reader nor the app needs them
            var names = Http.Flag(context, "fileNames") == true ? await reader.EntryNamesAsync(id, context.RequestAborted) : null;
            return TypedResults.Ok(list.ToDto(page => (page with { FileName = names?.GetValueOrDefault(page.Number, "") ?? "" }).ToDto()));
        });

        group.MapGet("/{id}/panels", async Task<IResult> (string id, HttpContext context, StripWolf.Server.Application.Panels.PanelService panels) =>
        {
            // the panels of the pages that have them (docs/panels.md); the reader asks before it knows whether there are any
            var list = await panels.GetBookPanelsAsync(id, Http.ById(context.CurrentUser()), context.RequestAborted);
            return list is null ? ApiErrorResult.NotFound() : TypedResults.Ok(list.ToDto(id));
        });

        group.MapPut("/{id}/panels/{number:int}", async Task<IResult> (string id, int number, HttpContext context, StripWolf.Server.Application.Panels.PanelService panels) =>
        {
            // the panel editor saves one page (docs/panels.md); 404 for a book the user cannot see or a page it does not have
            var body = await Http.ReadJsonAsync<PagePanelsUpdateDto>(context);
            var (clean, error) = StripWolf.Server.Domain.Panels.PanelEdits.Clean(body.Panels?.Select(panel => panel?.ToDomain()!).ToList());
            if (error is not null)
            {
                throw ServiceException.BadRequest(error);
            }
            var saved = await panels.SavePageAsync(id, number, body.Reviewed, clean!, context.CurrentUser().Access, context.RequestAborted);
            return saved is null ? ApiErrorResult.NotFound() : TypedResults.Ok(saved.ToDto());
        }).RequireAuthorization(Policies.PanelEdit);

        group.MapPut("/{id}/pages/{number:int}/type", async Task<IResult> (string id, int number, HttpContext context, StripWolf.Server.Application.Panels.PanelService panels) =>
        {
            // the panel editor sets a page's type (docs/panels.md); 404 for a book the user cannot see or a page it does not have
            var body = await Http.ReadJsonAsync<PageTypeUpdateDto>(context);
            if (body.Type is { Length: > 0 } type && StripWolf.Formats.Metadata.ComicPageTypes.Canonical(type) is null)
            {
                throw ServiceException.BadRequest("type must be one of " + string.Join(", ", StripWolf.Formats.Metadata.ComicPageTypes.All));
            }
            return await panels.SavePageTypeAsync(id, number, body.Type is { Length: > 0 } ? body.Type : null, body.DoublePage, context.CurrentUser().Access, context.RequestAborted)
                ? Results.NoContent()
                : ApiErrorResult.NotFound();
        }).RequireAuthorization(Policies.PanelEdit);

        group.MapGet("/{id}/panels/file", async Task<IResult> (string id, HttpContext context, StripWolf.Server.Application.Panels.PanelService panels) =>
        {
            // whether the panel editor offers "Save panels into the file" (docs/panels.md)
            var state = await panels.GetFileStateAsync(id, context.CurrentUser().Access, context.RequestAborted);
            return state is null ? ApiErrorResult.NotFound() : TypedResults.Ok(new PanelFileDto(state.Value.ToDto()));
        }).RequireAuthorization(Policies.PanelEdit);

        group.MapPost("/{id}/panels/file", async Task<IResult> (string id, HttpContext context, StripWolf.Server.Application.Panels.PanelService panels) =>
        {
            // saves the checked pages' panels into the CBZ's ACBF document; 409 when the file cannot take them
            var written = await panels.WriteFileAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            return written.State switch
            {
                StripWolf.Server.Application.Panels.PanelFileState.Writable or StripWolf.Server.Application.Panels.PanelFileState.Converted =>
                    TypedResults.Ok(new PanelFileDto(written.State.ToDto(), written.DocumentName, written.Created, written.Pages, written.PageTypes)),
                // the conversion to the stored CBZ was started; it writes the panels when it is done
                StripWolf.Server.Application.Panels.PanelFileState.Converting => TypedResults.Accepted((string?)null, new PanelFileDto(written.State.ToDto())),
                StripWolf.Server.Application.Panels.PanelFileState.Format => throw new ServiceException(ServiceError.Conflict,
                    "Only a CBZ gets panels written into it (or the CBZ a library that converts to CBZ keeps in its write folder)"),
                StripWolf.Server.Application.Panels.PanelFileState.ReadOnly => throw new ServiceException(ServiceError.Conflict, "The library is read-only"),
                StripWolf.Server.Application.Panels.PanelFileState.Missing => throw new ServiceException(ServiceError.Conflict, "The book's file is not there"),
                _ => throw new ServiceException(ServiceError.Conflict, "No page is checked, there is nothing to save"),
            };
        }).RequireAuthorization(Policies.PanelEdit);

        group.MapGet("/{id}/pages/{number}", async (string id, string number, HttpContext context, PageService pages) =>
        {
            var user = context.CurrentUser();
            var page = PageNumber(number, Http.Flag(context, "zero_based") ?? false);
            var (book, info, error) = await pages.FindPageAsync(id, page, Http.ById(user), context.RequestAborted);
            if (error is not null)
            {
                return error;
            }
            // ?rendition=original: the page of the book's own file when it has a smaller copy (docs/stripwolf-api.md, "Downloads and renditions")
            var original = context.Request.Query["rendition"].ToString() switch
            {
                "" => false,
                var rendition when string.Equals(rendition, BookRenditions.Original, StringComparison.OrdinalIgnoreCase) => true,
                _ => throw ServiceException.BadRequest("Unknown rendition of a page; use rendition=original"),
            };
            await pages.WritePageAsync(context, original ? book!.FromOriginal() : book!, info!, context.Request.Query["convert"].ToString(), Http.Flag(context, "contentNegotiation") ?? true);
            return Results.Empty;
        }).RequireAuthorization(Policies.PageStreaming);

        group.MapGet("/{id}/pages/{number}/thumbnail", async (string id, string number, HttpContext context, PageService pages) =>
        {
            var user = context.CurrentUser();
            var (book, info, error) = await pages.FindPageAsync(id, PageNumber(number, false), Http.ById(user), context.RequestAborted);
            if (error is not null)
            {
                return error;
            }
            await pages.WritePageThumbnailAsync(context, book!, info!);
            return Results.Empty;
        });

        // the stored CBZ when there is one, else the book's own file; ?rendition=original: the book's own file; ?rendition=cbz or
        // ?format=cbz: the CBZ of a PDF, EPUB or solid archive (docs/stripwolf-api.md, "Downloads and renditions")
        group.MapGet("/{id}/file", (string id, HttpContext context, PageService pages) => File(id, context, pages))
            .RequireAuthorization(Policies.FileDownload);
        group.MapGet("/{id}/file/{*name}", (string id, HttpContext context, PageService pages) => File(id, context, pages))
            .RequireAuthorization(Policies.FileDownload);
        group.MapGet("/{id}/renditions", (string id, HttpContext context) => ConversionEndpoints.RenditionsAsync(id, context));

        group.MapMethods("/{id}/read-progress", [HttpMethods.Patch], async (string id, HttpContext context, IReadProgressRepository progress) =>
        {
            var user = context.CurrentUser();
            var body = (await Http.ReadJsonAsync<ReadProgressUpdateDto>(context)).ToDomain();
            ReadProgressUpdate update;
            if (body.Completed == true)
            {
                // Komga needs no page with completed=true; StripWolf may send page 0 then, which is accepted here
                update = new ReadProgressUpdate(null, true);
            }
            else if (body.Page is { } p && p > 0)
            {
                update = new ReadProgressUpdate(p, body.Completed);
            }
            else
            {
                throw ServiceException.BadRequest("page must be specified if completed is false or null");
            }
            var result = await progress.UpdateAsync(user.Id, id, update, Http.ById(user), context.RequestAborted);
            return result.Outcome switch
            {
                ReadProgressOutcome.NotFound => throw ServiceException.NotFound(),
                ReadProgressOutcome.Invalid => throw ServiceException.BadRequest("Page number does not exist"),
                _ => Results.NoContent(),
            };
        });

        group.MapDelete("/{id}/read-progress", async (string id, HttpContext context, IReadProgressRepository progress) =>
        {
            var user = context.CurrentUser();
            return await progress.DeleteAsync(user.Id, id, Http.ById(user), context.RequestAborted) ? Results.NoContent() : throw ServiceException.NotFound();
        });

        // Komga's per-book tasks (202); destructive file deletion is deliberately not offered
        admin.MapPost("/{id}/analyze", async (string id, HttpContext context, IBookRepository books, FileRechecks rechecks) =>
        {
            var info = await books.GetFileInfoAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            // a second press while the book's analysis waits or runs queues nothing: the one under way reads the file as it is now
            rechecks.CheckNow(info);
            return Results.Accepted();
        }).RequireAuthorization(Policies.Admin);

        // StripWolf extra: the book's details in its file (docs/comicinfo.md, "Writing details into the files")
        admin.MapGet("/{id}/file-details", async Task<IResult> (string id, HttpContext context, StripWolf.Server.Application.FileDetails.FileDetailsService fileDetails) =>
        {
            var status = await fileDetails.GetStateAsync(id, context.CurrentUser().Access, context.RequestAborted);
            return status is null ? ApiErrorResult.NotFound() : TypedResults.Ok(status.ToDto());
        }).RequireAuthorization(Policies.Admin);

        admin.MapPost("/{id}/file-details", async Task<IResult> (string id, HttpContext context, StripWolf.Server.Application.FileDetails.FileDetailsService fileDetails) =>
        {
            // writes them (200 with the elements written), or starts the conversion that takes them (202); 409 when the file cannot take them
            var status = await fileDetails.WriteBookAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            return status.State switch
            {
                StripWolf.Server.Application.FileDetails.FileDetailsState.Writable or StripWolf.Server.Application.FileDetails.FileDetailsState.Converted =>
                    TypedResults.Ok(status.ToDto()),
                StripWolf.Server.Application.FileDetails.FileDetailsState.Converting => TypedResults.Accepted((string?)null, status.ToDto()),
                StripWolf.Server.Application.FileDetails.FileDetailsState.ReadOnly => throw new ServiceException(ServiceError.Conflict,
                    "The library is read-only and has no write folder that holds the file"),
                StripWolf.Server.Application.FileDetails.FileDetailsState.Format => throw new ServiceException(ServiceError.Conflict,
                    "Only a CBZ takes the details (or the CBZ a library that converts to CBZ keeps in its write folder)"),
                StripWolf.Server.Application.FileDetails.FileDetailsState.Unsupported => throw new ServiceException(ServiceError.Conflict,
                    "The CBZ cannot be changed safely (an unusual ZIP or an unreadable ComicInfo.xml)"),
                StripWolf.Server.Application.FileDetails.FileDetailsState.Convert => throw new ServiceException(ServiceError.Conflict, "The book is not converted yet"),
                _ => throw new ServiceException(ServiceError.Conflict, "The book's file is not there"),
            };
        }).RequireAuthorization(Policies.Admin);

        // StripWolf extra: a smaller copy of an oversized book (docs/architecture.md, "Smaller copies")
        admin.MapGet("/{id}/smaller", async (string id, HttpContext context, SmallerCopyService smaller) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok((await smaller.GetAsync(id, context.CurrentUser().Access, context.RequestAborted)).ToDto());
        }).RequireAuthorization(Policies.Admin);

        // tries out a few pages in the background (202): what the copies to choose from would be like
        admin.MapPost("/{id}/smaller/samples", async (string id, HttpContext context, SmallerCopyService smaller) =>
            TypedResults.Accepted((string?)null, (await smaller.TryAsync(id, context.CurrentUser().Access, context.RequestAborted)).ToDto()))
            .RequireAuthorization(Policies.Admin);

        // a page tried out as it would be in the copy: ?page=, else the one to show first
        admin.MapGet("/{id}/smaller/samples/{resolution}", async (string id, string resolution, int? page, HttpContext context, SmallerCopyService smaller) =>
        {
            var sample = await smaller.SampleAsync(id, SmallerCopyMapping.PagesOf(resolution), page, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            context.Response.Headers.CacheControl = "private, max-age=600"; // the same file is tried out the same way again
            return Results.Stream(sample.Image, sample.MediaType);
        }).RequireAuthorization(Policies.Admin);

        // makes the copy in the background (202); 409 when it would not be worth it or cannot be made
        admin.MapPost("/{id}/smaller", async (string id, HttpContext context, SmallerCopyService smaller) =>
            TypedResults.Accepted((string?)null, (await smaller.StartAsync(id, SmallerCopyMapping.PagesOf(context.Request.Query["resolution"]), context.CurrentUser().Access, context.RequestAborted)).ToDto()))
            .RequireAuthorization(Policies.Admin);

        // back to the original: the copy is deleted
        admin.MapDelete("/{id}/smaller", async (string id, HttpContext context, SmallerCopyService smaller) =>
            TypedResults.Ok((await smaller.DiscardAsync(id, context.CurrentUser().Access, context.RequestAborted)).ToDto()))
            .RequireAuthorization(Policies.Admin);

        // the original is deleted for good and the copy takes its place
        admin.MapPost("/{id}/smaller/keep", async (string id, HttpContext context, SmallerCopyService smaller) =>
        {
            await smaller.KeepAsync(id, context.CurrentUser().Access, context.RequestAborted);
            return TypedResults.NoContent();
        }).RequireAuthorization(Policies.Admin);

        admin.MapPost("/{id}/metadata/refresh", async (string id, HttpContext context, IBookRepository books, TaskQueue queue) =>
        {
            var info = await books.GetFileInfoAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            queue.Enqueue(new RefreshSeriesMetadataTask(info.LibraryId, info.SeriesId, info.Id, Asked: true));
            return Results.Accepted();
        }).RequireAuthorization(Policies.Admin);

        // StripWolf extra: add or remove tags and authors, or shift the numbers, of many books at once
        group.MapPost("/metadata/bulk", async (HttpContext context, IMetadataRepository metadata) =>
        {
            var edit = (await Http.ReadJsonAsync<BookBulkEditDto>(context)).ToDomain();
            var ids = StripWolfEndpoints.BulkIds(edit.BookIds, "bookIds");
            if (edit.NumberShift is { } shift && (!float.IsFinite(shift) || Math.Abs(shift) > 100_000))
            {
                throw ServiceException.BadRequest("numberShift must be a number between -100000 and 100000");
            }
            if ((edit.AddAuthors ?? []).Any(a => string.IsNullOrWhiteSpace(a.Name) || string.IsNullOrWhiteSpace(a.Role)))
            {
                throw ServiceException.BadRequest("addAuthors need a name and a role");
            }
            var result = edit.IsEmpty ? new BulkEditResult(0, ids.Count, 0) : await metadata.PatchBooksManyAsync(ids, edit.PatchFor, LibraryAccess.All, context.RequestAborted);
            return TypedResults.Ok(result.ToDto());
        }).RequireAuthorization(Policies.Admin);

        group.MapMethods("/{id}/metadata", [HttpMethods.Patch], async (string id, HttpContext context, IMetadataRepository metadata, IBookRepository books,
            ILibraryRepository libraries, TaskQueue queue) =>
        {
            var patch = (await Http.ReadJsonAsync<BookMetadataUpdateDto>(context)).ToDomain();
            patch = patch with { Tags = Http.Lower(patch.Tags) };
            if (!await metadata.PatchBookAsync(id, patch, LibraryAccess.All, context.RequestAborted))
            {
                throw ServiceException.NotFound();
            }
            if (patch.Isbn is { IsSet: true, Value.Length: > 0 } && await books.GetFileInfoAsync(id, LibraryAccess.System, context.RequestAborted) is { } info
                && await libraries.GetAsync(info.LibraryId, LibraryAccess.All, context.RequestAborted) is { LookupIsbnMetadata: true })
            {
                // a new ISBN: its catalogue metadata can fill the fields still empty (docs/isbn-lookup.md)
                queue.Enqueue(new LookupIsbnTask(info.LibraryId));
            }
            return Results.NoContent();
        }).RequireAuthorization(Policies.Admin);
    }

    /// <summary>
    /// Streams a rendition of the book (<c>?rendition=</c>, see <see cref="BookRenditions"/>; <c>?format=cbz</c> is the older name of
    /// <c>?rendition=cbz</c>): by default the CBZ the server stored for it, else its own file (<see cref="BookDownloads"/>); a CBZ with the
    /// book's details in its ComicInfo.xml, <c>?rendition=original</c> the file byte for byte
    /// </summary>
    private static async Task<IResult> File(string id, HttpContext context, PageService pages)
    {
        var query = context.Request.Query;
        var rendition = query["rendition"].ToString();
        if (query.ContainsKey("format"))
        {
            if (!string.Equals(query["format"].ToString(), "cbz", StringComparison.OrdinalIgnoreCase))
            {
                throw ServiceException.BadRequest("Unknown format; only format=cbz is supported");
            }
            if (rendition.Length > 0 && !string.Equals(rendition, BookRenditions.Cbz, StringComparison.OrdinalIgnoreCase))
            {
                throw ServiceException.BadRequest("format=cbz and rendition=" + rendition + " contradict each other");
            }
            rendition = BookRenditions.Cbz;
        }
        if (string.Equals(rendition, BookRenditions.Cbz, StringComparison.OrdinalIgnoreCase))
        {
            return await ConversionEndpoints.CbzAsync(id, context);
        }
        if (rendition.Length > 0 && !string.Equals(rendition, BookRenditions.Original, StringComparison.OrdinalIgnoreCase))
        {
            throw ServiceException.BadRequest("Unknown rendition; use rendition=original or rendition=cbz");
        }
        var user = context.CurrentUser();
        var book = await pages.ResolveAsync(id, Http.ById(user), context.RequestAborted);
        return rendition.Length > 0 ? BookDownloads.Original(context, book) : await BookDownloads.DefaultWithDetailsAsync(context, book);
    }

    private static async Task<IResult> Sibling(string id, bool next, HttpContext context, IBookRepository books)
    {
        var user = context.CurrentUser();
        // the reader asks for both neighbours of every book: the first and the last book have none, a 404 without an exception
        if (await books.GetFileInfoAsync(id, user.Access, context.RequestAborted) is null)
        {
            return ApiErrorResult.NotFound();
        }
        var book = await books.SiblingInSeriesAsync(id, next, user.Id, user.Access, context.RequestAborted);
        return book is null ? ApiErrorResult.NotFound() : TypedResults.Ok(Http.Restrict(book, user));
    }

    private static int PageNumber(string value, bool zeroBased)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
        {
            throw ServiceException.BadRequest("Invalid page number");
        }
        return zeroBased ? number + 1 : number;
    }

    private static async Task<ResultPage<Book>> ListAsync(HttpContext context, IBookRepository books, IShelfRepository shelves, PageRequest paging)
    {
        var user = context.CurrentUser();
        var search = await ShelfEndpoints.ResolveAsync(SearchRequestParser.Parse(await Http.ReadBodyAsync(context), SearchTarget.Book), context, shelves);
        return await books.SearchAsync(search, user.Id, user.Access, DefaultSort(paging, search), context.RequestAborted);
    }

    private static async Task<ResultPage<Book>> NewAsync(HttpContext context, IBookRepository books, RecentLists recent, PageRequest paging)
    {
        var user = context.CurrentUser();
        return await books.NewAsync(QueryConditions.Shortcuts(context), user.Id, user.Access, paging, context.RequestAborted,
            await recent.SinceAsync(user.Id, context.RequestAborted));
    }

    private static async Task<ResultPage<Book>> KeepReadingAsync(HttpContext context, IBookRepository books, PageRequest paging)
    {
        var user = context.CurrentUser();
        var libraryIds = Http.Values(context, "library_id");
        return await books.InProgressAsync(user.Id, user.Access, paging, libraryIds.Count > 0 ? libraryIds : null, context.RequestAborted);
    }

    private static async Task<ResultPage<Book>> OnDeckAsync(HttpContext context, IBookRepository books, PageRequest paging)
    {
        var user = context.CurrentUser();
        var libraryIds = Http.Values(context, "library_id");
        return await books.OnDeckAsync(user.Id, user.Access, paging, libraryIds.Count > 0 ? libraryIds : null, withSetAside: false, context.RequestAborted);
    }

    private static PageRequest DefaultSort(PageRequest page, SearchRequest search) =>
        string.IsNullOrWhiteSpace(search.FullTextSearch) ? page.WithDefaultSort(SortOrder.Asc("metadata.numberSort")) : page;

    /// <summary>A page with the pixels, bytes and format it has in the CBZ the server stored for the book</summary>
    private static PageDetails InCbz(PageDetails page, BookPageInfo stored, bool withName) => page with
    {
        FileName = withName ? stored.FileName : "",
        MediaType = stored.MediaType,
        Width = stored.Width ?? 0,
        Height = stored.Height ?? 0,
        SizeBytes = stored.FileSize ?? 0,
        Size = StripWolf.Server.Domain.ByteSize.Format(stored.FileSize ?? 0),
    };
}
