namespace StripWolf.Server.KomgaApi.Endpoints;

/// <summary>
/// <c>POST /api/v1/filesystem</c> (admins): Komga's directory listing for picking a library folder (<see cref="FolderBrowser"/>:
/// limited to <c>StripWolf:LibraryRoots</c> when set, never the data folder, hidden entries left out)
/// </summary>
public static class FileSystemEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/filesystem", async (HttpContext context, FolderBrowser browser) =>
        {
            var request = await Requests.ReadOptionalJsonAsync(context, new DirectoryRequestDto());
            var listing = browser.List(request.Path, request.ShowFiles);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new DirectoryListingDto(
                listing.Parent,
                listing.Folders.Select(entry => new PathDto("directory", entry.Name, entry.Path)).ToList(),
                listing.Files.Select(entry => new PathDto("file", entry.Name, entry.Path)).ToList()));
        }).RequireAuthorization(Policies.Admin);
    }
}
