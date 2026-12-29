namespace StripWolf.Server.KomgaApi.Endpoints;

/// <summary><c>/api/v1/libraries</c>: the libraries the user may see</summary>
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
    }
}
