using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// <c>POST /api/stripwolf/v1/filesystem</c> (admins): Komga's directory listing with <c>readable</c> per entry and <c>truncated</c>,
/// for the folder picker of the library editor (<see cref="FolderBrowser"/>: limited to <c>StripWolf:LibraryRoots</c> when set,
/// never the data folder, hidden entries left out)
/// </summary>
public static class FileSystemEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapPost(Api.AdminPrefix + "/filesystem", async (HttpContext context, FolderBrowser browser) =>
        {
            var request = await Requests.ReadOptionalJsonAsync(context, new DirectoryRequestDto());
            var listing = browser.List(request.Path, request.ShowFiles);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new DirectoryListingDto(
                listing.Parent,
                listing.Folders.Select(entry => new PathDto("directory", entry.Name, entry.Path) { Readable = entry.Readable }).ToList(),
                listing.Files.Select(entry => new PathDto("file", entry.Name, entry.Path) { Readable = entry.Readable }).ToList())
            {
                Truncated = listing.Truncated,
            });
        }).RequireAuthorization(Policies.Admin);
    }
}
