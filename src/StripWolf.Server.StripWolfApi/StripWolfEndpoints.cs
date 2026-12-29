using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Formats.Catalogues;
using AuthorDto = StripWolf.Server.Contracts.Komga.AuthorDto;
using WebLinkDto = StripWolf.Server.Contracts.Komga.WebLinkDto;
using System.Buffers.Binary;
using System.Globalization;
using System.IO.Hashing;
using System.Text;
using Microsoft.Net.Http.Headers;

namespace StripWolf.Server.StripWolfApi;

/// <summary>The StripWolf extension API under <c>/api/stripwolf/v1/</c>; wire formats in docs/stripwolf-api.md</summary>
public static class StripWolfEndpoints
{
    public const int SyncMaxLimit = 5000;
    public const int ThumbnailBatchMaxItems = 100;
    public const int ReadProgressBatchMaxItems = 1000;
    /// <summary>Ids per bulk edit or bulk read-progress request (<c>series/metadata/bulk</c>, <c>books/metadata/bulk</c>, <c>series/read-progress</c>)</summary>
    public const int BulkMaxItems = 1000;
    public const string ThumbnailBatchMediaType = "application/vnd.stripwolf.thumbnails";

    /// <summary>The first bytes of a thumbnail batch response (format version 1)</summary>
    public static ReadOnlySpan<byte> ThumbnailBatchMagic => "SWT1"u8;

    /// <summary>Record status values of the thumbnail batch response</summary>
    public enum ThumbnailBatchStatus : byte
    {
        Ok = 0,
        Unchanged = 1,
        Missing = 2,
    }

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/stripwolf/v1");
        var admin = app.MapGroup(Api.AdminPrefix).RequireAuthorization(Policies.Admin);

        group.MapGet("/capabilities", async (HttpContext context, StripWolfOptions options, UploadService uploads, ITextRecognition ocrEngine, IPdfRenderer pdf, HomeCertificate home) =>
        {
            var targets = await uploads.UploadLibrariesAsync(context.CurrentUser(), context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            List<string> features = pdf.CanRender
                    ? [StripWolfFeatures.Sync, StripWolfFeatures.LibrarySeries, StripWolfFeatures.SeriesBooks, StripWolfFeatures.ThumbnailBatch, StripWolfFeatures.ReadProgressBatch, StripWolfFeatures.Uploads,
                        StripWolfFeatures.PdfPages, StripWolfFeatures.CbzConversion, StripWolfFeatures.Pairing, StripWolfFeatures.LibraryStats,
                        StripWolfFeatures.Duplicates, StripWolfFeatures.BarcodeIsbn, StripWolfFeatures.IsbnLookup, StripWolfFeatures.Shelves]
                    : [StripWolfFeatures.Sync, StripWolfFeatures.LibrarySeries, StripWolfFeatures.SeriesBooks, StripWolfFeatures.ThumbnailBatch, StripWolfFeatures.ReadProgressBatch, StripWolfFeatures.Uploads,
                        StripWolfFeatures.CbzConversion, StripWolfFeatures.Pairing, StripWolfFeatures.LibraryStats, StripWolfFeatures.Duplicates,
                        StripWolfFeatures.BarcodeIsbn, StripWolfFeatures.IsbnLookup, StripWolfFeatures.Shelves];
            if (ocrEngine.IsAvailable)
            {
                features.Add(StripWolfFeatures.OcrIsbn);
            }
            features.Add(StripWolfFeatures.ServerSync);
            features.Add(StripWolfFeatures.Imports);
            features.Add(StripWolfFeatures.RepeatedPages);
            features.Add(StripWolfFeatures.UploadCheck);
            features.Add(StripWolfFeatures.Covers);
            features.Add(StripWolfFeatures.RecentLists);
            features.Add(StripWolfFeatures.PageBookmarks);
            features.Add(StripWolfFeatures.ReadingMarks);
            features.Add(StripWolfFeatures.ReadingHistory);
            return TypedResults.Ok(new CapabilitiesDto(
                StripWolfCapabilities.ServerName,
                ServerVersion.Current,
                1,
                features,
                new CapabilitiesLimitsDto(ISyncRepository.DefaultLimit, SyncMaxLimit, ThumbnailBatchMaxItems, ReadProgressBatchMaxItems, options.ThumbnailUploadMaxBytes),
                new UploadCapabilitiesDto(targets.Select(library => library.Id).ToList(), uploads.MaxBytes, uploads.ChunkBytes, Math.Max(1, options.UploadSessionsPerUser)),
                PairingEndpoints.PublicUrl(options),
                home.KeyHash));
        });

        group.MapGet("/sync", async (HttpContext context, ISyncRepository sync) =>
        {
            var user = context.CurrentUser();
            var query = context.Request.Query;
            var limit = ISyncRepository.DefaultLimit;
            if (query["limit"].ToString() is { Length: > 0 } limitText)
            {
                limit = int.TryParse(limitText, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value >= 1
                    ? Math.Min(value, SyncMaxLimit)
                    : throw ServiceException.BadRequest("limit must be a positive number");
            }
            var since = query["since"].ToString();
            var continuation = query["continuation"].ToString();
            if (since.Length > 0 && continuation.Length > 0)
            {
                throw ServiceException.BadRequest("Use either since or continuation");
            }
            SyncResult response;
            if (since.Length > 0)
            {
                var cursor = long.TryParse(since, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : throw ServiceException.BadRequest("since must be a cursor returned by this server");
                response = await sync.GetChangesAsync(cursor, user.Id, user.Access, limit, context.RequestAborted);
            }
            else
            {
                SyncPosition? position = null;
                if (continuation.Length > 0)
                {
                    position = SyncPosition.Parse(continuation) ?? throw ServiceException.BadRequest("Invalid continuation");
                }
                response = await sync.GetSnapshotAsync(position, user.Id, user.Access, limit, context.RequestAborted);
            }
            var dto = response.ToDto() with
            {
                Series = response.Series.ToDto(series => Http.Restrict(series, user)),
                Books = response.Books.ToDto(book => Http.Restrict(book, user)),
            };
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(dto);
        });

        // totals per visible library for the library cards (docs/stripwolf-api.md, "GET libraries/stats")
        admin.MapGet("/libraries/stats", async (HttpContext context, ILibraryRepository libraries, IDuplicateRepository duplicates, IBarcodeRepository barcodes,
            IOcrRepository ocr, ITextRecognition ocrEngine, IsbnLookupService isbnLookup, IBarcodeReader barcodeReader, CountsCache cache) =>
        {
            var user = context.CurrentUser();
            context.Response.Headers.CacheControl = "no-store";
            // passes over every book: on a slow disk minutes, so a page gets the previous totals rather than wait (CountsCache)
            return TypedResults.Ok(await cache.GetAsync("library-stats:" + user.Id, async cancellationToken =>
            {
                var stats = await libraries.StatsAsync(user.Id, user.Access, user.IsAdmin, cancellationToken);
                var groups = await duplicates.CountByLibraryAsync(user.Access, cancellationToken);
                // the barcode queue is the admins' business (it counts books of the whole library)
                var pending = user.IsAdmin ? await barcodes.CountPendingAsync(barcodeReader.Version, cancellationToken) : [];
                var options = user.IsAdmin ? (await libraries.ListAsync(user.Access, cancellationToken)).ToDictionary(l => l.Id, l => l.ImportBarcodeIsbn, StringComparer.Ordinal) : [];
                var lookupPending = user.IsAdmin ? await isbnLookup.CountPendingAsync(cancellationToken) : [];
                var ocrPending = user.IsAdmin && ocrEngine.IsAvailable ? await ocr.CountPendingAsync(ImprintPages.Version, barcodeReader.Version, cancellationToken) : [];
                return stats.Select(s => (s with
                {
                    DuplicateGroupsCount = groups.GetValueOrDefault(s.LibraryId),
                    BooksBarcodePendingCount = options.GetValueOrDefault(s.LibraryId) ? pending.GetValueOrDefault(s.LibraryId) : 0,
                    BooksIsbnLookupPendingCount = lookupPending.GetValueOrDefault(s.LibraryId),
                    BooksOcrPendingCount = ocrPending.GetValueOrDefault(s.LibraryId),
                }).ToDto()).ToList();
            }, context.RequestAborted));
        });

        // fills a book's empty metadata from the online catalogues by its ISBN now (docs/stripwolf-api.md, "ISBN lookup")
        group.MapPost("/books/{id}/isbn-lookup", async (string id, HttpContext context, IBookRepository books, IsbnLookupService isbnLookup) =>
        {
            _ = await books.GetFileInfoAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            var result = await isbnLookup.LookupBookAsync(id, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new IsbnLookupResultDto(result.Result, result.Fields, result.Sources, result.FieldSources)
            {
                Unavailable = result.Unavailable.Select(UnavailableDto).ToList(),
            });
        }).RequireAuthorization(Policies.Admin);

        // the book's last ISBN lookup: what was filled from which catalogue (docs/stripwolf-api.md, "ISBN lookup"); 204 when never looked up
        group.MapGet("/books/{id}/isbn-lookup", async Task<IResult> (string id, HttpContext context, IBookRepository books, IIsbnLookupRepository lookups, IsbnLookupService isbnLookup) =>
        {
            _ = await books.GetFileInfoAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            context.Response.Headers.CacheControl = "no-store";
            if (await lookups.GetBookLookupAsync(id, context.RequestAborted) is not { } lookup)
            {
                return TypedResults.NoContent();
            }
            var unavailable = lookup.Result is IsbnLookupResults.Partial or IsbnLookupResults.Failed
                ? await isbnLookup.UnavailableAsync(lookup.Isbn, context.RequestAborted) : [];
            return TypedResults.Ok(new BookIsbnLookupDto(lookup.Isbn, lookup.Result, lookup.LookedUp,
                lookup.Fields.Select(f => new IsbnFilledFieldDto(f.Field, f.Sources)).ToList())
            {
                Unavailable = unavailable.Select(UnavailableDto).ToList(),
            });
        }).RequireAuthorization(Policies.Admin);

        // "Fetch details": the editions of the book's album its language's national library knows, by title (docs/stripwolf-api.md,
        // "ISBN lookup"); sends the title words to the catalogue, changes nothing
        group.MapGet("/books/{id}/catalogue-search", async (string id, HttpContext context, CatalogueSearchService search) =>
        {
            var user = context.CurrentUser();
            var q = context.Request.Query;
            CatalogueSearchQuery? query = q.ContainsKey("title") || q.ContainsKey("series") || q.ContainsKey("number")
                ? new CatalogueSearchQuery(q["title"].ToString(), q["series"].ToString(), q["number"].ToString())
                : null;
            var result = await search.SearchAsync(id, query, user.Id, user.Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new CatalogueSearchDto(
                new CatalogueSearchQueryDto(result.Query.Title, result.Query.Series, result.Query.Number),
                result.Catalogues,
                result.Candidates.Select(c => new CatalogueCandidateDto(c.Isbn, c.Record.Source, c.Record.Title, c.Record.Series, c.Record.Number,
                    c.Record.Publisher, c.Record.ReleaseDate, c.Record.Language, c.Record.Authors.Select(a => new AuthorDto(a.Name, a.Role)).ToList(), c.Score)
                {
                    RecordId = c.RecordId,
                }).ToList())
            {
                Unavailable = result.Unavailable.Select(UnavailableDto).ToList(),
            });
        }).RequireAuthorization(Policies.Admin);

        // what the catalogues know about an ISBN, merged as a lookup would fill a book, without changing one (docs/stripwolf-api.md,
        // "ISBN lookup")
        group.MapGet("/isbn-lookup/{isbn}", async (string isbn, HttpContext context, IsbnLookupService isbnLookup) =>
        {
            var code = global::StripWolf.Formats.Identifiers.Isbn.Normalize(isbn) ?? throw ServiceException.BadRequest("Not an ISBN");
            var details = await isbnLookup.DetailsAsync(code, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(DetailsDto(details));
        }).RequireAuthorization(Policies.Admin);

        // "Fetch details": the full record of a candidate known by its catalogue's own id (a Metron issue), as for an ISBN
        // (docs/stripwolf-api.md, "ISBN lookup"); changes nothing
        group.MapGet("/catalogue-records/{catalogue}/{id}", async (string catalogue, string id, HttpContext context, CatalogueSearchService search) =>
        {
            if (StripWolf.Formats.Catalogues.LookupSources.Parse(catalogue) != StripWolf.Formats.Catalogues.LookupSources.Metron)
            {
                throw ServiceException.BadRequest("Only METRON records can be asked for by id");
            }
            if (id.Length is 0 or > 12 || !id.All(char.IsAsciiDigit))
            {
                throw ServiceException.BadRequest("Not a record id");
            }
            var details = await search.RecordAsync(StripWolf.Formats.Catalogues.LookupSources.Metron, id, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(DetailsDto(details));
        }).RequireAuthorization(Policies.Admin);

        // the barcode the barcode search found in a book, and what its first digits say (docs/stripwolf-api.md, "GET admin/books/{id}/barcode")
        admin.MapGet("/books/{id}/barcode", async Task<IResult> (string id, HttpContext context, IBookRepository books, IBarcodeRepository barcodes,
            IOcrRepository ocr) =>
        {
            var file = await books.GetFileInfoAsync(id, context.CurrentUser().Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            context.Response.Headers.CacheControl = "no-store";
            // the barcode read by the barcode search, else its numbers read by the OCR (docs/ocr.md, "Finding UPCs")
            var source = "BARCODE";
            if (await barcodes.GetFoundAsync(id, context.RequestAborted) is not { } found)
            {
                if (await ocr.GetAsync(id, context.RequestAborted, file.FileSize, file.FileLastModified) is not { Code: { } code, CodePage: { } codePage })
                {
                    return TypedResults.NotFound();
                }
                found = (code, codePage);
                source = "OCR";
            }
            var main = found.Code.Split(' ')[0];
            var prefix = global::StripWolf.Formats.Identifiers.Gtin.Kind(main);
            return TypedResults.Ok(new BookBarcodeDto(found.Code, found.Page, prefix,
                prefix == "EAN" ? global::StripWolf.Formats.Identifiers.Gtin.Country(main) : null, source));
        });

        // the stored OCR search of a book: what it read and found, so one can see why a book has no ISBN (docs/ocr.md, "A book's search")
        admin.MapGet("/books/{id}/ocr", async Task<IResult> (string id, HttpContext context, IBookRepository books, IOcrRepository ocr,
            ILibraryRepository libraries, ITextRecognition engine, TaskQueue queue, IBarcodeRepository barcodes) =>
        {
            var user = context.CurrentUser();
            var book = await books.GetAsync(id, user.Id, Http.ById(user), context.RequestAborted) ?? throw ServiceException.NotFound();
            context.Response.Headers.CacheControl = "no-store";
            var key = ReadBookIsbnTextTask.BookKey(id);
            var reading = queue.IsRunning(key) ? "RUNNING" : queue.IsQueued(key) ? "QUEUED" : null;
            var library = await libraries.GetAsync(book.LibraryId, LibraryAccess.All, context.RequestAborted);
            var canReadAgain = library is { Unavailable: false, ImportOcrIsbn: true } && engine.IsAvailable && !book.Metadata.IsbnLock
                && (book.Metadata.Isbn.Length == 0 || book.Metadata.IsbnSource == IsbnSources.Matched);
            if (await ocr.GetAsync(id, context.RequestAborted) is not { } state)
            {
                // not searched (yet, or its search was forgotten): still offer to read it, else the book page has no button for it
                return reading is null && !canReadAgain
                    ? TypedResults.NotFound()
                    : TypedResults.Ok(new BookOcrDto(null, null, 0, false, 0, 0, [], [], CanReadAgain: canReadAgain, Reading: reading));
            }
            var file = await books.GetFileInfoAsync(id, user.Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            // a book its barcode names (a UPC, a press code with its issue add-on) is not read again by a newer search
            var named = await barcodes.GetFoundAsync(id, context.RequestAborted) is { } barcode
                && global::StripWolf.Formats.Identifiers.Gtin.DuplicateKey(barcode.Code) is not null;
            var current = await ocr.GetAsync(id, context.RequestAborted, file.FileSize, file.FileLastModified) is not null
                && (state.ReaderVersion >= ImprintPages.Version || state.Result == OcrResults.Found || named
                    // the versions before read the same pages of a book without a barcode the barcode search could not read, and that
                    // ends with its back cover (IOcrRepository's list agrees)
                    || (state.ReaderVersion >= ImprintPages.AddedPagesVersion - 1
                        && await barcodes.GetUnreadPageAsync(id, file.FileSize, file.FileLastModified, context.RequestAborted) is null
                        && (state.ReaderVersion == ImprintPages.AddedPagesVersion || await EndsWithBackCoverAsync(books, id, user, context.RequestAborted))));
            return TypedResults.Ok(new BookOcrDto(state.Result, state.ScannedDate, state.ReaderVersion, current, state.Pages, Math.Round(state.Seconds, 2),
                [.. state.ReadPages], [.. state.FailedPages], state.Isbn, state.Page, state.Line, canReadAgain, reading));
        }).RequireAuthorization(Policies.Admin);

        // reads a book's imprint pages again: forgets its stored search and queues its library's (docs/ocr.md, "A book's search")
        admin.MapPost("/books/{id}/ocr", async Task<IResult> (string id, HttpContext context, IBookRepository books, OcrService ocr) =>
        {
            var user = context.CurrentUser();
            var book = await books.GetAsync(id, user.Id, Http.ById(user), context.RequestAborted) ?? throw ServiceException.NotFound();
            if (!await ocr.ReadAgainAsync(book, context.RequestAborted))
            {
                throw ServiceException.BadRequest("The book is not searched with OCR: its library does not search, the OCR cannot run here, or it has an ISBN of its own.");
            }
            return TypedResults.Accepted((string?)null);
        }).RequireAuthorization(Policies.Admin);

        // where the OCR found each library's ISBNs, and whether it tries the likely pages first (docs/ocr.md, "Which pages")
        admin.MapGet("/ocr/page-order", async (HttpContext context, ILibraryRepository libraries, OcrService ocr) =>
        {
            var result = new List<OcrPageOrderDto>();
            foreach (var library in await libraries.ListAsync(LibraryAccess.All, context.RequestAborted))
            {
                var order = await ocr.PageOrderAsync(library.Id, context.RequestAborted);
                var times = await ocr.TimesAsync(library.Id, context.RequestAborted);
                if (!library.ImportOcrIsbn && order.Hits.Count == 0 && times.Count == 0)
                {
                    continue;
                }
                var slots = order.Hits.OrderByDescending(hit => hit.Value).ThenBy(hit => hit.Key.FromBack).ThenBy(hit => hit.Key.Offset)
                    .Select(hit => new OcrPageSlotDto(hit.Key.FromBack ? "BACK" : "FRONT", hit.Key.Offset, hit.Value)).ToList();
                result.Add(new OcrPageOrderDto(library.Id, library.Name, order.Finds, order.Learned, ImprintPageOrder.MinFinds, slots,
                    times.Select(time => new OcrTimeDto(time.Result, time.Books, time.TextPages, Math.Round(time.Seconds, 1), time.Upcs)).ToList()));
            }
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(result);
        }).RequireAuthorization(Policies.Admin);

        // how each online catalogue has answered since the start (docs/isbn-lookup.md, "Catalogue health")
        admin.MapGet("/isbn-lookup/catalogues", (HttpContext context, IBookCatalogues catalogues) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            // Metron is asked about issue UPCs ("UPC") besides the ISBN lists that name it
            return TypedResults.Ok(catalogues.Health().Select(h => new IsbnCatalogueDto(h.Source,
                h.Source == StripWolf.Formats.Catalogues.LookupSources.Metron ? [.. catalogues.Groups.PrefixesOf(h.Source), "UPC"] : catalogues.Groups.PrefixesOf(h.Source),
                CatalogueStatus.Status(h), h.Asked, h.Found, h.NotFound, h.Failed, h.Unreadable, h.RateLimited, h.ProblemsInARow,
                h.LastAsked, h.LastFound, h.LastProblem, h.LastProblemReason, h.BlockedUntil)).ToList());
        }).RequireAuthorization(Policies.Admin);

        // groups of books that are the same comic (docs/stripwolf-api.md, "Duplicates"); read-only, filtered by the caller's access
        admin.MapGet("/duplicates", async (HttpContext context, IDuplicateRepository duplicates) =>
        {
            var user = context.CurrentUser();
            var query = context.Request.Query;
            var reason = query["reason"].ToString();
            if (reason.Length > 0 && !DuplicateReasons.All.Contains(reason))
            {
                throw ServiceException.BadRequest("Unknown reason; use one of " + string.Join(", ", DuplicateReasons.All));
            }
            var libraryId = query["library_id"].ToString();
            bool? decided = query["decided"].ToString() switch
            {
                "" => null,
                "true" => true,
                "false" => false,
                _ => throw ServiceException.BadRequest("decided must be true or false"),
            };
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok((await duplicates.ListAsync(user.Access, user.Id, Http.Paging(context, withSort: false),
                libraryId.Length > 0 ? libraryId : null, reason.Length > 0 ? reason : null, decided, context.RequestAborted)).ToDto(group => group.ToDto()));
        });

        // series of one library that share a name (usually a series folder that exists twice); read-only
        admin.MapGet("/duplicates/series", async (HttpContext context, StripWolf.Server.Application.Duplicates.SameNameSeriesService sameName) =>
        {
            var libraryId = context.Request.Query["library_id"].ToString();
            var groups = await sameName.ListAsync(libraryId.Length > 0 ? libraryId : null, context.CurrentUser().Access, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(groups.Select(group => new SameNameSeriesGroupDto(group.LibraryId, group.LibraryName, group.Name,
                group.Series.Select(series => new SameNameSeriesDto(series.Id, series.Title, series.Folder, series.Books)).ToList(), group.SharedNumbers)).ToList());
        });

        // the copy an admin keeps of a group; only recorded, nothing is hidden or deleted (docs/stripwolf-api.md, "Duplicates")
        admin.MapPut("/duplicates/choice", async (HttpContext context, IDuplicateRepository duplicates) =>
        {
            var user = context.CurrentUser();
            var choice = (await Http.ReadJsonAsync<DuplicateChoiceDto>(context)).ToDomain();
            if (!DuplicateReasons.All.Contains(choice.Reason ?? "") || string.IsNullOrEmpty(choice.Key) || choice.Key.Length > 64
                || string.IsNullOrEmpty(choice.KeptBookId) || choice.KeptBookId.Length > 64)
            {
                throw ServiceException.BadRequest("reason (FILE or ISBN), key and keptBookId are required");
            }
            if (!await duplicates.ChooseAsync(user.Access, choice.Reason!, choice.Key, choice.KeptBookId, user.Id, context.RequestAborted))
            {
                throw ServiceException.NotFound();
            }
            return Results.NoContent();
        }).RequireAuthorization(Policies.Admin);

        admin.MapDelete("/duplicates/choice", async (HttpContext context, IDuplicateRepository duplicates) =>
        {
            var query = context.Request.Query;
            var reason = query["reason"].ToString();
            var key = query["key"].ToString();
            if (!DuplicateReasons.All.Contains(reason) || key.Length is 0 or > 64)
            {
                throw ServiceException.BadRequest("reason (FILE or ISBN) and key are required");
            }
            await duplicates.ClearAsync(reason, key, context.RequestAborted);
            return Results.NoContent();
        }).RequireAuthorization(Policies.Admin);

        // the copies that are not kept, with their full paths, as CSV or one path per line (for a cleanup by hand or a script)
        admin.MapGet("/duplicates/cleanup", async (HttpContext context, IDuplicateRepository duplicates) =>
        {
            var user = context.CurrentUser();
            var query = context.Request.Query;
            var format = query["format"].ToString();
            if (format.Length == 0)
            {
                format = "csv";
            }
            if (format is not ("csv" or "txt"))
            {
                throw ServiceException.BadRequest("format must be csv or txt");
            }
            var libraryId = query["library_id"].ToString();
            var rows = await duplicates.CleanupAsync(user.Access, libraryId.Length > 0 ? libraryId : null, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            var name = $"duplicates-to-clean-up.{format}";
            return format == "csv"
                ? Results.File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(DuplicateCleanup.Csv(rows))).ToArray(), "text/csv; charset=utf-8", name)
                : Results.File(System.Text.Encoding.UTF8.GetBytes(DuplicateCleanup.Text(rows)), "text/plain; charset=utf-8", name);
        }).RequireAuthorization(Policies.Admin);

        group.MapGet("/libraries/{id}/series", async (string id, HttpContext context, ISeriesRepository series, ILibraryRepository libraries) =>
        {
            var user = context.CurrentUser();
            var library = await libraries.GetAsync(id, user.Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            var cursor = await series.LibraryCursorAsync(id, user.Id, user.Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            var etag = LibraryETag(id, cursor, library.SeriesCover.ToString(), user);
            context.Response.Headers.CacheControl = "private, no-cache";
            if (IfNoneMatch(context, etag))
            {
                context.Response.Headers.ETag = etag;
                return Results.StatusCode(StatusCodes.Status304NotModified);
            }
            var rows = await series.ListLibraryRowsAsync(id, user.Id, user.Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            context.Response.Headers.ETag = LibraryETag(id, rows.Cursor, library.SeriesCover.ToString(), user);
            return Results.Ok(rows.ToDto());
        });

        group.MapGet("/series/{id}/book-rows", async (string id, HttpContext context, IBookRepository books) =>
        {
            var user = context.CurrentUser();
            return TypedResults.Ok((await books.SeriesRowsAsync(id, user.Id, user.Access, context.RequestAborted) ?? throw ServiceException.NotFound()).ToDto());
        });

        group.MapPost("/thumbnails", ThumbnailBatchAsync);

        group.MapPut("/read-progress", async (HttpContext context, IReadProgressRepository progress, TimeProvider clock) =>
        {
            var user = context.CurrentUser();
            var request = (await Http.ReadJsonAsync<ReadProgressBatchRequestDto>(context)).ToDomain();
            if (request.Items is null || request.Items.Count > ReadProgressBatchMaxItems)
            {
                throw ServiceException.BadRequest($"items must be a list of at most {ReadProgressBatchMaxItems} updates");
            }
            var now = clock.GetUtcNow().UtcDateTime;
            var items = new List<ReadProgressBatchItem>(request.Items.Count);
            foreach (var item in request.Items)
            {
                if (item is null || string.IsNullOrEmpty(item.BookId) || item.BookId.Length > 64 || item.Timestamp == default)
                {
                    throw ServiceException.BadRequest("Every item needs a bookId and a timestamp");
                }
                // a client clock running ahead must not win every future conflict
                items.Add(item.Timestamp > now ? item with { Timestamp = now } : item);
            }
            var result = await progress.ApplyBatchAsync(user.Id, items, user.Access, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(result.ToDto());
        });
    }

    /// <summary>The ids of a bulk request: 1 to <see cref="BulkMaxItems"/> non-empty ids, else 400</summary>
    internal static IReadOnlyList<string> BulkIds(IReadOnlyList<string>? ids, string field)
    {
        if (ids is null || ids.Count == 0 || ids.Count > BulkMaxItems || ids.Any(id => string.IsNullOrEmpty(id) || id.Length > 64))
        {
            throw ServiceException.BadRequest($"{field} must be a list of 1 to {BulkMaxItems} ids");
        }
        return ids;
    }

    private static CatalogueDetailsDto DetailsDto(CatalogueDetails details)
    {
        var r = details.Record;
        return new CatalogueDetailsDto(details.Isbn, r is not null, r?.Title, r?.Series, r?.Number, r?.Publisher, r?.ReleaseDate, r?.Summary,
            r?.Language, r?.Authors.Select(a => new AuthorDto(a.Name, a.Role)).ToList() ?? [], details.Links.Select(l => new WebLinkDto(l.Label, l.Url)).ToList(),
            details.FieldSources)
        {
            Unavailable = details.Unavailable.Select(UnavailableDto).ToList(),
        };
    }

    private static IsbnUnavailableCatalogueDto UnavailableDto(UnavailableCatalogue catalogue) =>
        new(catalogue.Source, catalogue.Reason, catalogue.Problem, catalogue.Until);

    /// <summary>The book's last page is taken for its back cover: no page a scanner added follows it, as far as can be told</summary>
    private static async Task<bool> EndsWithBackCoverAsync(IBookRepository books, string id, AuthenticatedUser user, CancellationToken cancellationToken) =>
        await books.GetPageInfosAsync(id, user.Access, cancellationToken) is { } pages
        && global::StripWolf.Formats.Images.BookCovers.BackCoverCandidates(pages.ConvertAll(page => page.Shape)) is [var back] && back == pages.Count;

    /// <summary>
    /// Strong ETag of a library's row list for one user: it covers everything the rows depend on (the library's change cursor,
    /// which includes the user's progress, the series cover setting and the user's access), so equal tags mean equal bodies.
    /// </summary>
    private static string LibraryETag(string libraryId, long cursor, string seriesCover, AuthenticatedUser user)
    {
        var key = string.Create(CultureInfo.InvariantCulture, $"v1|{libraryId}|{cursor}|{seriesCover}|{user.Id}|{user.IsAdmin}|{user.Access.Fingerprint()}");
        return "\"" + Convert.ToHexStringLower(XxHash128.Hash(Encoding.UTF8.GetBytes(key))) + "\"";
    }

    private static bool IfNoneMatch(HttpContext context, string etag)
    {
        var header = context.Request.Headers.IfNoneMatch;
        if (header.Count == 0 || !EntityTagHeaderValue.TryParseList(header, out var tags))
        {
            return false;
        }
        var current = new EntityTagHeaderValue(etag);
        return tags.Any(tag => tag.Equals(EntityTagHeaderValue.Any) || tag.Compare(current, useStrongComparison: false));
    }

    /// <summary>
    /// <c>POST thumbnails</c>: covers of up to <see cref="ThumbnailBatchMaxItems"/> series or books as one binary stream. Covers are
    /// looked up with the caller's access (an invisible id is "missing", exactly like an unknown one) and copied from disk one after
    /// the other, never buffered whole.
    /// </summary>
    private static async Task ThumbnailBatchAsync(HttpContext context, IThumbnailRepository thumbnails, ThumbnailFiles files)
    {
        var user = context.CurrentUser();
        var request = (await Http.ReadJsonAsync<ThumbnailBatchRequestDto>(context)).ToDomain();
        if (request.Items is null || request.Items.Count > ThumbnailBatchMaxItems)
        {
            throw ServiceException.BadRequest($"items must be a list of at most {ThumbnailBatchMaxItems} entries");
        }
        foreach (var item in request.Items)
        {
            if (item is null || item.Kind is not ("series" or "book") || item.Id is not { Length: > 0 and <= 64 } || !item.Id.All(char.IsAsciiLetterOrDigit)
                || (item.ETag is { } tag && (tag.Length > 200 || !tag.All(char.IsAscii))))
            {
                throw ServiceException.BadRequest("Every item needs a kind (series or book) and an id");
            }
        }
        var series = await thumbnails.GetCoversAsync(ThumbnailOwner.Series,
            request.Items.Where(i => i.Kind == ThumbnailBatchKinds.Series).Select(i => i.Id).Distinct().ToList(), user.Id, user.Access, context.RequestAborted);
        var books = await thumbnails.GetCoversAsync(ThumbnailOwner.Book,
            request.Items.Where(i => i.Kind == "book").Select(i => i.Id).Distinct().ToList(), user.Id, user.Access, context.RequestAborted);

        var response = context.Response;
        response.ContentType = ThumbnailBatchMediaType;
        response.Headers.CacheControl = "no-store";
        var body = response.Body;
        await body.WriteAsync(ThumbnailBatchMagic.ToArray(), context.RequestAborted);
        foreach (var item in request.Items)
        {
            var covers = item.Kind == ThumbnailBatchKinds.Series ? series : books;
            var cover = covers.GetValueOrDefault(item.Id);
            if (cover is null)
            {
                await WriteRecordAsync(body, ThumbnailBatchStatus.Missing, item, "", "", 0, context.RequestAborted);
                continue;
            }
            if (item.ETag is { } known && known.Trim('"') == cover.Id)
            {
                await WriteRecordAsync(body, ThumbnailBatchStatus.Unchanged, item, cover.Id, "", 0, context.RequestAborted);
                continue;
            }
            FileStream? file = null;
            try
            {
                if (files.Find(cover.FileName) is { } path)
                {
                    file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                }
            }
            catch (IOException)
            {
                file = null;
            }
            if (file is null || file.Length > uint.MaxValue)
            {
                file?.Dispose();
                await WriteRecordAsync(body, ThumbnailBatchStatus.Missing, item, "", "", 0, context.RequestAborted);
                continue;
            }
            await using (file)
            {
                var mediaType = string.IsNullOrEmpty(cover.MediaType) ? "image/jpeg" : cover.MediaType;
                await WriteRecordAsync(body, ThumbnailBatchStatus.Ok, item, cover.Id, mediaType, (uint)file.Length, context.RequestAborted);
                await file.CopyToAsync(body, context.RequestAborted);
            }
        }
    }

    /// <summary>One record header: status (u8), kind, id, etag, media type (each u8 length + ASCII), length (u32 big-endian)</summary>
    private static async Task WriteRecordAsync(Stream body, ThumbnailBatchStatus status, ThumbnailBatchItem item, string etag, string mediaType, uint length, CancellationToken cancellationToken)
    {
        var buffer = new byte[1 + 4 * 256 + 4];
        var position = 0;
        buffer[position++] = (byte)status;
        foreach (var text in new[] { item.Kind, item.Id, etag, mediaType })
        {
            var count = Encoding.ASCII.GetBytes(text.Length > 255 ? text[..255] : text, buffer.AsSpan(position + 1));
            buffer[position] = (byte)count;
            position += 1 + count;
        }
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(position), length);
        position += 4;
        await body.WriteAsync(buffer.AsMemory(0, position), cancellationToken);
    }
}
