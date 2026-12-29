namespace StripWolf.Server.KomgaApi.Endpoints;

/// <summary><c>/api/v1/libraries</c>: listing for everyone (within their access), changes and tasks for admins</summary>
public static class LibraryEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/libraries");

        group.MapGet("", async (HttpContext context, ILibraryRepository libraries) =>
        {
            var user = context.CurrentUser();
            var list = await libraries.ListAsync(user.Access, context.RequestAborted);
            return TypedResults.Ok(list.Select(library => Http.Restrict(library, user)).ToList());
        });

        group.MapGet("/{id}", async (string id, HttpContext context, ILibraryRepository libraries) =>
        {
            var user = context.CurrentUser();
            var library = await libraries.GetAsync(id, user.Access, context.RequestAborted) ?? throw ServiceException.NotFound();
            return TypedResults.Ok(Http.Restrict(library, user));
        });

        var admin = group.MapGroup("").RequireAuthorization(Policies.Admin);

        admin.MapPost("", async (HttpContext context, LibraryAdministration administration) =>
        {
            var creation = await Http.ReadJsonAsync<LibraryCreationDto>(context);
            return TypedResults.Ok((await administration.CreateAsync(creation.ToDomain(), context.RequestAborted)).ToDto());
        });

        admin.MapMethods("/{id}", [HttpMethods.Patch], async (string id, HttpContext context, LibraryAdministration administration) =>
        {
            var update = await Http.ReadJsonAsync<LibraryUpdateDto>(context);
            await administration.UpdateAsync(id, update.ToDomain(), context.RequestAborted);
            return TypedResults.NoContent();
        });

        admin.MapDelete("/{id}", async (string id, HttpContext context, LibraryAdministration administration) =>
        {
            await administration.DeleteAsync(id, context.RequestAborted);
            return TypedResults.NoContent();
        });

        admin.MapPost("/{id}/scan", (string id, HttpContext context, LibraryAdministration administration) =>
            Queue(id, context, administration, new ScanLibraryTask(id, Http.Flag(context, "deep") ?? false)));
        admin.MapPost("/{id}/analyze", (string id, HttpContext context, LibraryAdministration administration) =>
            Queue(id, context, administration, new AnalyzeLibraryTask(id)));
        admin.MapPost("/{id}/metadata/refresh", (string id, HttpContext context, LibraryAdministration administration) =>
            Queue(id, context, administration, new RefreshMetadataTask(id)));
        admin.MapPost("/{id}/refresh-metadata", (string id, HttpContext context, LibraryAdministration administration) =>
            Queue(id, context, administration, new RefreshMetadataTask(id)));
        admin.MapPost("/{id}/empty-trash", (string id, HttpContext context, LibraryAdministration administration) =>
            Queue(id, context, administration, new EmptyTrashTask(id)));
    }

    private static async Task<IResult> Queue(string id, HttpContext context, LibraryAdministration administration, ServerTask task)
    {
        await administration.QueueAsync(id, task, context.RequestAborted);
        return TypedResults.Accepted((string?)null);
    }
}
