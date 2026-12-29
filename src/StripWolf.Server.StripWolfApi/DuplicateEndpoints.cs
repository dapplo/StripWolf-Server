namespace StripWolf.Server.StripWolfApi;

/// <summary>Books and series that exist twice, for admins (docs/stripwolf-api.md, "Duplicates"). Nothing here changes or deletes a book.</summary>
public static class DuplicateEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup(Api.AdminPrefix).RequireAuthorization(Policies.Admin);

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
    }
}
