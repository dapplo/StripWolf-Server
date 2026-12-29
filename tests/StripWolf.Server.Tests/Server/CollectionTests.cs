using System.Net;

namespace StripWolf.Server.Tests.Server;

/// <summary>Collections (Komga's SeriesCollectionController), read list navigation and the per-item tasks</summary>
public class CollectionTests(ScannedServer server) : IClassFixture<ScannedServer>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Collections_from_ComicInfo_and_access()
    {
        using var admin = server.Admin();
        var page = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/collections?unpaged=true", Ct));
        var universe = page["content"]!.AsArray().Single(c => c!["name"]!.GetValue<string>() == "Wolf Universe")!;
        var alpha = await server.SeriesAsync("Alpha Saga");
        Assert.Equal([alpha["id"]!.GetValue<string>()], universe["seriesIds"]!.AsArray().Select(id => id!.GetValue<string>()));
        Assert.False(universe["ordered"]!.GetValue<bool>());

        var series = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/collections/{universe["id"]}/series", Ct));
        Assert.Equal("Alpha Saga", series["content"]![0]!["metadata"]!["title"]!.GetValue<string>());
        var forSeries = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series/{alpha["id"]}/collections", Ct));
        Assert.Equal("Wolf Universe", forSeries[0]!["name"]!.GetValue<string>());

        // the reader only sees library "Other": the collection is hidden like a missing one
        using var reader = server.Reader();
        var readerPage = await TestServer.JsonAsync(await reader.GetAsync("/api/stripwolf/v1/collections", Ct));
        Assert.Empty(readerPage["content"]!.AsArray());
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/stripwolf/v1/collections/{universe["id"]}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/stripwolf/v1/collections/{universe["id"]}/series", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/stripwolf/v1/collections/{universe["id"]}/thumbnail", Ct)).StatusCode);
    }

    [Fact]
    public async Task Create_order_update_thumbnail_and_delete()
    {
        using var admin = server.Admin();
        var alpha = (await server.SeriesAsync("Alpha Saga"))["id"]!.GetValue<string>();
        var beta = (await server.SeriesAsync("Beta"))["id"]!.GetValue<string>();
        var created = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/collections", new { name = "  Favourites ", ordered = true, seriesIds = new[] { beta, alpha } }, Ct));
        var id = created["id"]!.GetValue<string>();
        Assert.Equal("Favourites", created["name"]!.GetValue<string>());

        // ordered: by collection position, whatever sort the client asks for
        var ordered = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/collections/{id}/series?sort=metadata.titleSort,asc", Ct));
        Assert.Equal(["Beta", "Alpha Saga"], ordered["content"]!.AsArray().Select(s => s!["metadata"]!["title"]!.GetValue<string>()));

        // duplicate names are a 400, as Komga's DuplicateNameException
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/stripwolf/v1/collections", new { name = "favourites", ordered = false, seriesIds = new[] { beta } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/stripwolf/v1/collections", new { name = " ", ordered = false, seriesIds = new[] { beta } }, Ct)).StatusCode);

        var patch = await admin.PatchAsJsonAsync($"/api/stripwolf/v1/collections/{id}", new { ordered = false }, Ct);
        Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode);
        var byTitle = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/collections/{id}/series?unpaged=true", Ct));
        Assert.Equal(["Alpha Saga", "Beta"], byTitle["content"]!.AsArray().Select(s => s!["metadata"]!["title"]!.GetValue<string>()));

        var search = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/collections?search=favour", Ct));
        Assert.Equal(id, search["content"]![0]!["id"]!.GetValue<string>());

        // mosaic poster: a JPEG with a strong ETag that answers 304
        using var thumbnail = await admin.GetAsync($"/api/stripwolf/v1/collections/{id}/thumbnail", Ct);
        Assert.Equal(HttpStatusCode.OK, thumbnail.StatusCode);
        Assert.Equal("image/jpeg", thumbnail.Content.Headers.ContentType!.MediaType);
        var etag = thumbnail.Headers.ETag!;
        using (var again = new HttpRequestMessage(HttpMethod.Get, $"/api/stripwolf/v1/collections/{id}/thumbnail"))
        {
            again.Headers.IfNoneMatch.Add(etag);
            Assert.Equal(HttpStatusCode.NotModified, (await admin.SendAsync(again, Ct)).StatusCode);
        }

        // only admins write
        using var reader = server.Reader();
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync("/api/stripwolf/v1/collections", new { name = "Mine", ordered = false, seriesIds = Array.Empty<string>() }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync($"/api/stripwolf/v1/collections/{id}", Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/stripwolf/v1/collections/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/stripwolf/v1/collections/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/stripwolf/v1/collections/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/collections/{id}", new { name = "x" }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Read_list_navigation_and_book_read_lists()
    {
        using var admin = server.Admin();
        var alpha = await server.SeriesAsync("Alpha Saga");
        var books = await server.BooksOfAsync(alpha["id"]!.GetValue<string>());
        var first = books[0]!["id"]!.GetValue<string>();
        var second = books[1]!["id"]!.GetValue<string>();

        var lists = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{first}/readlists", Ct));
        var arc = lists.AsArray().Single(l => l!["name"]!.GetValue<string>() == "The Long Arc")!;
        var arcId = arc["id"]!.GetValue<string>();

        var next = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/readlists/{arcId}/books/{first}/next", Ct));
        Assert.Equal(second, next["id"]!.GetValue<string>());
        var previous = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/readlists/{arcId}/books/{second}/previous", Ct));
        Assert.Equal(first, previous["id"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/stripwolf/v1/readlists/{arcId}/books/{second}/next", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/stripwolf/v1/readlists/{arcId}/books/{first}/previous", Ct)).StatusCode);

        using var reader = server.Reader();
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/stripwolf/v1/books/{first}/readlists", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/stripwolf/v1/readlists/{arcId}/books/{first}/next", Ct)).StatusCode);
    }

    [Fact]
    public async Task Per_item_tasks_are_admin_only_and_accepted()
    {
        using var admin = server.Admin();
        var alpha = (await server.SeriesAsync("Alpha Saga"))["id"]!.GetValue<string>();
        var book = (await server.BooksOfAsync(alpha))[0]!["id"]!.GetValue<string>();
        foreach (var path in new[] { $"/api/stripwolf/v1/admin/series/{alpha}/analyze", $"/api/stripwolf/v1/admin/series/{alpha}/metadata/refresh", $"/api/stripwolf/v1/admin/books/{book}/analyze", $"/api/stripwolf/v1/admin/books/{book}/metadata/refresh", $"/api/stripwolf/v1/admin/libraries/{server.LibraryId}/metadata/refresh" })
        {
            Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync(path, null, Ct)).StatusCode);
            using var reader = server.Reader();
            Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync(path, null, Ct)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync("/api/stripwolf/v1/admin/series/0000000000000/analyze", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync("/api/stripwolf/v1/admin/books/0000000000000/metadata/refresh", null, Ct)).StatusCode);
        // destructive file deletion is not offered
        Assert.Contains((await admin.DeleteAsync($"/api/stripwolf/v1/books/{book}/file", Ct)).StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
        await server.WaitForIdleAsync();

        // the re-analysis kept the book readable and its metadata
        var after = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{book}", Ct));
        Assert.Equal("READY", after["media"]!["status"]!.GetValue<string>());
        Assert.Equal("Chapter 1", after["metadata"]!["title"]!.GetValue<string>());
    }
}
