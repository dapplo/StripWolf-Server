namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// The ignored files list (admins, docs/stripwolf-api.md "Ignored files"): <c>GET ignored</c>, <c>GET ignored/summary</c>,
/// <c>POST</c>/<c>DELETE ignored/{id}/include</c> and <c>POST</c>/<c>DELETE books/{id}/ignore</c>. Every call sees only the files of
/// the libraries the admin can see.
/// </summary>
public static class IgnoredEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Api.AdminPrefix).RequireAuthorization(Policies.Admin);

        group.MapGet("/ignored", async (HttpContext context, IIgnoredFileRepository ignored, TaskQueue queue, FileRechecks rechecks, BackgroundPause pause) =>
        {
            var user = context.CurrentUser();
            var (libraryId, reason, search) = Filters(context);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok((await ignored.ListAsync(user.Access, Http.Paging(context, withSort: false), libraryId, reason, search, context.RequestAborted))
                .ToDto(file => (file with { Check = CheckState(file.Id, queue, rechecks, pause) }).ToDto()));
        });

        // "Check again" of every listed file the server decided about by itself (same filters as GET ignored): read with today's rules
        group.MapPost("/ignored/check-again", async (HttpContext context, IIgnoredFileRepository ignored) =>
        {
            var (libraryId, reason, search) = Filters(context);
            var files = await ignored.ListAsync(context.CurrentUser().Access, new PageRequest(0, 0, [], Unpaged: true), libraryId, reason, search, context.RequestAborted);
            return TypedResults.Ok((await CheckAgainFilesAsync(files.Content, context)).ToDto());
        });

        // "Check again" of one listed file, a text book kept out of the catalogue too (POST books/{id}/analyze sees only the catalogue)
        group.MapPost("/ignored/{id}/check-again", async (string id, HttpContext context, IBookRepository books) =>
        {
            var info = await books.GetFileInfoAsync(id, context.CurrentUser().Access.WithIgnored(), context.RequestAborted);
            if (info is null || info.Deleted)
            {
                throw ServiceException.NotFound();
            }
            return TypedResults.Ok((await CheckAgainAsync([info], context, asked: true)).ToDto());
        });

        group.MapGet("/ignored/summary", async (HttpContext context, IIgnoredFileRepository ignored) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok((await ignored.SummaryAsync(context.CurrentUser().Access, Filters(context).LibraryId, context.RequestAborted)).ToDto());
        });

        group.MapPost("/ignored/{id}/include", (string id, HttpContext context, IIgnoredFileRepository ignored) =>
            SetAsync(id, FileOverride.Include, context, ignored));
        group.MapDelete("/ignored/{id}/include", (string id, HttpContext context, IIgnoredFileRepository ignored) =>
            SetAsync(id, null, context, ignored));
        group.MapPost("/books/{id}/ignore", (string id, HttpContext context, IIgnoredFileRepository ignored) =>
            SetAsync(id, FileOverride.Ignore, context, ignored));
        group.MapDelete("/books/{id}/ignore", (string id, HttpContext context, IIgnoredFileRepository ignored) =>
            SetAsync(id, null, context, ignored));
    }

    /// <summary>The filters of the list (<c>library_id</c>, <c>reason</c>, <c>search</c>), null when not given</summary>
    private static (string? LibraryId, string? Reason, string? Search) Filters(HttpContext context)
    {
        var query = context.Request.Query;
        var reason = query["reason"].ToString();
        if (reason.Length > 0 && !IgnoredReasons.All.Contains(reason))
        {
            throw ServiceException.BadRequest("Unknown reason; use one of " + string.Join(", ", IgnoredReasons.All));
        }
        var search = query["search"].ToString();
        if (search.Length > 200)
        {
            throw ServiceException.BadRequest("search is too long");
        }
        var libraryId = query["library_id"].ToString();
        return (libraryId.Length > 0 ? libraryId : null, reason.Length > 0 ? reason : null, search.Length > 0 ? search : null);
    }

    /// <summary>
    /// Queues a re-read of the files (only those the server decided about by itself, <see cref="IgnoredReasons.CanCheckAgain"/>):
    /// one task per library for a whole list (<see cref="FileRechecks"/>); a file that waits or is read already is not added again. A PDF with a CBZ in its library's write
    /// folder gets that CBZ made again after the re-read, since it was made with the rules of its time (page margins, PDF classifier);
    /// the library's conversion, which runs after the analyses, does that.
    /// </summary>
    private static async Task<IgnoredCheckAgain> CheckAgainFilesAsync(IEnumerable<IgnoredFile> files, HttpContext context)
    {
        var checkable = files.Where(file => file.Override is null && IgnoredReasons.CanCheckAgain(file.Reason)).Select(file => file.Id).ToList();
        var books = context.RequestServices.GetRequiredService<IBookRepository>();
        var infos = new List<BookFileInfo>(checkable.Count);
        foreach (var id in checkable)
        {
            if (await books.GetFileInfoAsync(id, LibraryAccess.System, context.RequestAborted) is { Deleted: false } info)
            {
                infos.Add(info);
            }
        }
        return await CheckAgainAsync(infos, context);
    }

    /// <param name="asked">one file a person asked about: read at once (<see cref="ServerTask.Immediate"/>), not after the background
    /// work; a whole list waits its turn like any analysis</param>
    private static async Task<IgnoredCheckAgain> CheckAgainAsync(IReadOnlyList<BookFileInfo> books, HttpContext context, bool asked = false)
    {
        var services = context.RequestServices;
        var queue = services.GetRequiredService<TaskQueue>();
        var conversions = services.GetRequiredService<IConversionRepository>();
        var libraries = services.GetRequiredService<ILibraryRepository>();
        var rechecks = services.GetRequiredService<FileRechecks>();
        var storesCbz = new Dictionary<string, bool>(StringComparer.Ordinal);
        var convert = new HashSet<string>(StringComparer.Ordinal);
        int queued = 0, reconverting = 0;
        if (asked)
        {
            foreach (var info in books)
            {
                rechecks.CheckNow(info);
                queued++;
            }
        }
        else
        {
            foreach (var library in books.GroupBy(info => info.LibraryId, StringComparer.Ordinal))
            {
                if (rechecks.Add(library.Key, library.Select(info => info.Id)))
                {
                    queued += library.Count();
                }
            }
        }
        foreach (var info in books)
        {
            if (!PdfPages.IsPdf(info))
            {
                continue;
            }
            if (!storesCbz.TryGetValue(info.LibraryId, out var stores))
            {
                stores = storesCbz[info.LibraryId] = await libraries.GetAsync(info.LibraryId, LibraryAccess.All, context.RequestAborted) is { ConvertToCbz: true };
            }
            if (stores && await conversions.MarkOutdatedAsync(info.Id, context.RequestAborted))
            {
                reconverting++;
                convert.Add(info.LibraryId);
            }
        }
        // low priority: runs once the analyses above are done, so it converts with the new classification
        foreach (var libraryId in convert)
        {
            queue.Enqueue(new ConvertLibraryTask(libraryId));
        }
        return new IgnoredCheckAgain(queued, reconverting);
    }

    /// <summary>
    /// The state of a "Check again" of a file, alone (<c>POST books/{id}/analyze</c>) or as part of a list ("Check all again"): it is
    /// read, waits, or waits while the background work is paused; null when none is asked for
    /// </summary>
    internal static string? CheckState(string bookId, TaskQueue queue, FileRechecks rechecks, BackgroundPause pause)
    {
        var key = AnalyzeSeriesTask.BookKey(bookId);
        var running = queue.IsRunning(key);
        if (!running && !queue.IsQueued(key))
        {
            return rechecks.IsReading(bookId) switch
            {
                true => Domain.IgnoredFileChecks.Running,
                false => pause.IsPaused ? Domain.IgnoredFileChecks.Paused : Domain.IgnoredFileChecks.Queued,
                null => null,
            };
        }
        // while paused the worker holds a background task it took without running it; a single "Check again" runs on the quick lane
        return pause.IsPaused && !queue.IsImmediate(key) ? Domain.IgnoredFileChecks.Paused : running ? Domain.IgnoredFileChecks.Running : Domain.IgnoredFileChecks.Queued;
    }

    private static async Task<IResult> SetAsync(string id, FileOverride? action, HttpContext context, IIgnoredFileRepository ignored)
    {
        var user = context.CurrentUser();
        if (!await ignored.SetOverrideAsync(id, action, user.Id, user.Access, context.RequestAborted))
        {
            throw ServiceException.NotFound();
        }
        // a book that joins the catalogue is converted like the others (ConvertOnScan or convertToCbz)
        var services = context.RequestServices;
        if (await services.GetRequiredService<IBookRepository>().GetFileInfoAsync(id, LibraryAccess.System, context.RequestAborted) is { } info)
        {
            services.GetRequiredService<TaskQueue>().Enqueue(new ConvertLibraryTask(info.LibraryId));
        }
        return TypedResults.NoContent();
    }
}
