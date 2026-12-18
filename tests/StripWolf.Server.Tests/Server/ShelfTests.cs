using System.Net;
using System.Text.Json.Nodes;

namespace StripWolf.Server.Tests.Server;

/// <summary>Shelves: named rules over series labels, genres and tags, and users who see only their shelves</summary>
public class ShelfTests(ScannedServer server) : IClassFixture<ScannedServer>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static List<string> Titles(JsonNode page) => page["content"]!.AsArray().Select(s => s!["metadata"]!["title"]!.GetValue<string>()).ToList();

    private static List<string> Strings(JsonNode? array, string field) => array!.AsArray().Select(item => item![field]!.GetValue<string>()).ToList();

    [Fact]
    public async Task A_user_given_a_shelf_sees_only_its_series_and_learns_when_one_is_taken_off()
    {
        using var admin = server.Admin();
        var alpha = (await server.SeriesAsync("Alpha Saga"))["id"]!.GetValue<string>();
        var beta = (await server.SeriesAsync("Beta"))["id"]!.GetValue<string>();

        // a shelf needs a label; labels are stored trimmed and in lower case
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/shelves", new { name = "Empty", labelsAny = Array.Empty<string>() }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/shelves", new { name = "Both", labelsAny = new[] { "a" }, labelsNone = new[] { "A" } }, Ct)).StatusCode);
        var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/shelves", new { name = "Mila", labelsAny = new[] { " Kids ", "mila" }, labelsNone = new[] { "scary" } }, Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var shelf = await TestServer.JsonAsync(created);
        var id = shelf["id"]!.GetValue<string>();
        Assert.Equal(["kids", "mila"], shelf["labelsAny"]!.AsArray().Select(l => l!.GetValue<string>()));
        Assert.Equal(0, shelf["seriesCount"]!.GetValue<int>());

        // picking puts the shelf's first label on the series; a second label of the shelf counts too, a left-out one wins
        (await admin.PostAsJsonAsync($"/api/stripwolf/v1/admin/shelves/{id}/series", new { seriesIds = new[] { alpha } }, Ct)).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync($"/api/stripwolf/v1/admin/shelves/{id}/series", new { seriesIds = new[] { beta }, label = "mila" }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(["Alpha Saga", "Beta"], Titles(await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/shelves/{id}/series", Ct))));
        var alphaMetadata = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series/{alpha}", Ct));
        Assert.Contains("kids", alphaMetadata["metadata"]!["sharingLabels"]!.AsArray().Select(l => l!.GetValue<string>()));
        Assert.Equal(["Mila"], Strings(await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/series/{alpha}/shelves", Ct)), "name"));

        // a user who sees only this shelf
        var kid = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/users",
            new { email = "mila@example.com", password = "mila-password-1", roles = new[] { "PAGE_STREAMING" } }, Ct));
        var kidId = kid["id"]!.GetValue<string>();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/stripwolf/v1/admin/users/{kidId}/shelves", new { shelfIds = new[] { "nope" } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/stripwolf/v1/admin/users/{kidId}/shelves", new { shelfIds = new[] { id } }, Ct)).StatusCode);
        var given = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/users/{kidId}/shelves", Ct));
        Assert.Equal([id], given["shelfIds"]!.AsArray().Select(s => s!.GetValue<string>()));
        // the Komga view of the user: labels derived from the shelf
        var komgaUser = (await TestServer.JsonAsync(await admin.GetAsync("/api/v2/users", Ct))).AsArray().Single(u => u!["id"]!.GetValue<string>() == kidId)!;
        Assert.Equal(["kids", "mila"], komgaUser["labelsAllow"]!.AsArray().Select(l => l!.GetValue<string>()).Order());
        Assert.Equal(["scary"], komgaUser["labelsExclude"]!.AsArray().Select(l => l!.GetValue<string>()));

        using var basic = server.WithBasic("mila@example.com", "mila-password-1");
        var key = (await TestServer.JsonAsync(await basic.PostAsJsonAsync("/api/stripwolf/v1/users/me/api-keys", new { comment = "Tablet" }, Ct)))["key"]!.GetValue<string>();
        using var reader = server.WithApiKey(key);
        Assert.Equal(["Alpha Saga", "Beta"], Titles(await TestServer.JsonAsync(await reader.GetAsync("/api/stripwolf/v1/series?unpaged=true", Ct))));
        // only the libraries that hold something for them (the Komga API lists every shared library, as Komga)
        Assert.Equal(["Comics"], Strings(await TestServer.JsonAsync(await reader.GetAsync("/api/stripwolf/v1/libraries", Ct)), "name"));
        Assert.True((await TestServer.JsonAsync(await reader.GetAsync("/api/v1/libraries", Ct))).AsArray().Count > 1);
        var readerShelves = await TestServer.JsonAsync(await reader.GetAsync("/api/stripwolf/v1/shelves", Ct));
        Assert.Equal((id, 2, 0), (readerShelves[0]!["id"]!.GetValue<string>(), readerShelves[0]!["seriesCount"]!.GetValue<int>(), readerShelves[0]!["userIds"]!.AsArray().Count));
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync("/api/stripwolf/v1/admin/shelves", new { name = "Mine", labelsAny = new[] { "x" } }, Ct)).StatusCode);

        // taking Beta off the shelf: the next sync lists it as deleted for the user
        var cursor = (await TestServer.JsonAsync(await reader.GetAsync("/api/stripwolf/v1/sync?limit=5000", Ct)))["cursor"]!.GetValue<long>();
        using (var take = new HttpRequestMessage(HttpMethod.Delete, $"/api/stripwolf/v1/admin/shelves/{id}/series") { Content = JsonContent.Create(new { seriesIds = new[] { beta } }) })
        {
            Assert.Equal(HttpStatusCode.NoContent, (await admin.SendAsync(take, Ct)).StatusCode);
        }
        var changes = await TestServer.JsonAsync(await reader.GetAsync($"/api/stripwolf/v1/sync?since={cursor}&limit=5000", Ct));
        Assert.Contains(beta, changes["deleted"]!["series"]!.AsArray().Select(s => s!.GetValue<string>()));
        Assert.Equal(["Alpha Saga"], Titles(await TestServer.JsonAsync(await reader.GetAsync("/api/stripwolf/v1/series?unpaged=true", Ct))));

        // a left-out label wins over a wanted one
        (await admin.PostAsJsonAsync($"/api/stripwolf/v1/admin/shelves/{id}/series", new { seriesIds = new[] { beta } }, Ct)).EnsureSuccessStatusCode();
        await admin.PatchAsJsonAsync($"/api/stripwolf/v1/series/{beta}/metadata", new { sharingLabels = new[] { "kids", "scary" } }, Ct);
        Assert.Equal(["Alpha Saga"], Titles(await TestServer.JsonAsync(await reader.GetAsync("/api/stripwolf/v1/series?unpaged=true", Ct))));

        // a shelf given to a user cannot be deleted; giving the user everything again clears the derived labels
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.DeleteAsync($"/api/stripwolf/v1/admin/shelves/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/stripwolf/v1/admin/users/{kidId}/shelves", new { shelfIds = Array.Empty<string>() }, Ct)).StatusCode);
        Assert.Equal(Titles(await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/series?unpaged=true", Ct))).Count,
            Titles(await TestServer.JsonAsync(await reader.GetAsync("/api/stripwolf/v1/series?unpaged=true", Ct))).Count);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/stripwolf/v1/admin/shelves/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/stripwolf/v1/shelves/{id}", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_shelf_can_be_limited_to_libraries_and_renamed()
    {
        using var admin = server.Admin();
        var shelf = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/shelves",
            new { name = "Comics only", labelsAny = new[] { "fav" }, libraryIds = new[] { server.LibraryId } }, Ct));
        var id = shelf["id"]!.GetValue<string>();
        var all = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/series?unpaged=true", Ct));
        var ids = all["content"]!.AsArray().Select(s => s!["id"]!.GetValue<string>()).ToList();
        (await admin.PostAsJsonAsync($"/api/stripwolf/v1/admin/shelves/{id}/series", new { seriesIds = ids }, Ct)).EnsureSuccessStatusCode();
        var onShelf = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/shelves/{id}/series?unpaged=true", Ct));
        Assert.All(onShelf["content"]!.AsArray(), s => Assert.Equal(server.LibraryId, s!["libraryId"]!.GetValue<string>()));
        Assert.True(onShelf["content"]!.AsArray().Count < ids.Count);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/shelves/{id}", new { name = "Everything", libraryIds = Array.Empty<string>() }, Ct)).StatusCode);
        var renamed = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/shelves/{id}", Ct));
        Assert.Equal(("Everything", ids.Count), (renamed["name"]!.GetValue<string>(), renamed["seriesCount"]!.GetValue<int>()));
        using (var take = new HttpRequestMessage(HttpMethod.Delete, $"/api/stripwolf/v1/admin/shelves/{id}/series") { Content = JsonContent.Create(new { seriesIds = ids }) })
        {
            (await admin.SendAsync(take, Ct)).EnsureSuccessStatusCode();
        }
        Assert.Equal(0, (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/shelves/{id}", Ct)))["seriesCount"]!.GetValue<int>());
        (await admin.DeleteAsync($"/api/stripwolf/v1/admin/shelves/{id}", Ct)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task A_shelf_shows_series_by_genres_and_tags_and_leaving_out_always_wins()
    {
        using var admin = server.Admin();
        var alpha = (await server.SeriesAsync("Alpha Saga"))["id"]!.GetValue<string>();
        var beta = (await server.SeriesAsync("Beta"))["id"]!.GetValue<string>();
        var gamma = (await server.SeriesAsync("Gamma"))["id"]!.GetValue<string>();
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/series/{alpha}/metadata", new { genres = new[] { "Science Fiction" } }, Ct)).EnsureSuccessStatusCode();
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/series/{beta}/metadata", new { genres = new[] { "science fiction" }, sharingLabels = new[] { "nudity" } }, Ct))
            .EnsureSuccessStatusCode();
        // a tag on one of Gamma's books counts for the series, as Komga's tag filter
        var gammaBook = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series/{gamma}/books?unpaged=true", Ct)))["content"]![0]!["id"]!.GetValue<string>();
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{gammaBook}/metadata", new { tags = new[] { "space" } }, Ct)).EnsureSuccessStatusCode();

        // the same value cannot be both shown and left out; a shelf needs something to show
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/shelves",
            new { name = "Odd", genresAny = new[] { "x" }, genresNone = new[] { "X" } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/shelves", new { name = "Nothing", tagsNone = new[] { "x" } }, Ct)).StatusCode);

        // genre Science Fiction, but never the label nudity
        var sf = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/shelves",
            new { name = "Science fiction", genresAny = new[] { " Science Fiction " }, labelsNone = new[] { "nudity" } }, Ct));
        var sfId = sf["id"]!.GetValue<string>();
        Assert.Equal(["science fiction"], sf["genresAny"]!.AsArray().Select(g => g!.GetValue<string>()));
        Assert.Empty(sf["labelsAny"]!.AsArray());
        Assert.Equal(["Alpha Saga"], Titles(await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/shelves/{sfId}/series", Ct))));
        Assert.Equal(["Science fiction"], Strings(await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/series/{alpha}/shelves", Ct)), "name"));
        Assert.Empty((await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/series/{beta}/shelves", Ct))).AsArray());
        // without a label there is nothing to give a series picked by hand
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/stripwolf/v1/admin/shelves/{sfId}/series", new { seriesIds = new[] { gamma } }, Ct)).StatusCode);

        // tag space, but never science fiction
        var space = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/shelves",
            new { name = "Space", tagsAny = new[] { "space" }, genresNone = new[] { "science fiction" } }, Ct));
        var spaceId = space["id"]!.GetValue<string>();
        Assert.Equal(["Gamma"], Titles(await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/shelves/{spaceId}/series", Ct))));

        // a user given both sees each shelf by its own rule: Space leaving out science fiction does not hide Alpha
        var reader = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/users",
            new { email = "sf@example.com", password = "sf-password-12", roles = new[] { "PAGE_STREAMING" } }, Ct));
        var readerId = reader["id"]!.GetValue<string>();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/stripwolf/v1/admin/users/{readerId}/shelves", new { shelfIds = new[] { sfId, spaceId } }, Ct)).StatusCode);
        using var basic = server.WithBasic("sf@example.com", "sf-password-12");
        Assert.Equal(["Alpha Saga", "Gamma"], Titles(await TestServer.JsonAsync(await basic.GetAsync("/api/stripwolf/v1/series?unpaged=true&sort=metadata.titleSort,asc", Ct))));
        Assert.Equal(["Alpha Saga", "Gamma"], Titles(await TestServer.JsonAsync(await basic.GetAsync("/api/v1/series?unpaged=true&sort=metadata.titleSort,asc", Ct))));
        Assert.Equal(HttpStatusCode.NotFound, (await basic.GetAsync($"/api/v1/series/{beta}", Ct)).StatusCode);

        // metadata decides at once: Beta loses the label, Alpha gets it
        await admin.PatchAsJsonAsync($"/api/stripwolf/v1/series/{beta}/metadata", new { sharingLabels = Array.Empty<string>() }, Ct);
        await admin.PatchAsJsonAsync($"/api/stripwolf/v1/series/{alpha}/metadata", new { sharingLabels = new[] { "nudity" } }, Ct);
        Assert.Equal(["Beta", "Gamma"], Titles(await TestServer.JsonAsync(await basic.GetAsync("/api/stripwolf/v1/series?unpaged=true&sort=metadata.titleSort,asc", Ct))));

        // changing a given shelf's rule changes what the user sees
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/shelves/{sfId}", new { genresAny = new[] { "western" } }, Ct)).StatusCode);
        Assert.Equal(["Gamma"], Titles(await TestServer.JsonAsync(await basic.GetAsync("/api/stripwolf/v1/series?unpaged=true", Ct))));

        // clean up for the other tests of this class
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/stripwolf/v1/admin/users/{readerId}/shelves", new { shelfIds = Array.Empty<string>() }, Ct)).StatusCode);
        await admin.PatchAsJsonAsync($"/api/stripwolf/v1/series/{alpha}/metadata", new { sharingLabels = Array.Empty<string>(), genres = Array.Empty<string>() }, Ct);
        await admin.PatchAsJsonAsync($"/api/stripwolf/v1/series/{beta}/metadata", new { genres = Array.Empty<string>() }, Ct);
        (await admin.DeleteAsync($"/api/stripwolf/v1/admin/shelves/{sfId}", Ct)).EnsureSuccessStatusCode();
        (await admin.DeleteAsync($"/api/stripwolf/v1/admin/shelves/{spaceId}", Ct)).EnsureSuccessStatusCode();
    }

    private static object OnShelf(string id, string op = "is") => new { condition = new { shelfId = new { @operator = op, value = id } } };

    [Fact]
    public async Task Searches_can_be_limited_to_a_shelf_the_caller_may_see()
    {
        using var admin = server.Admin();
        var alpha = (await server.SeriesAsync("Alpha Saga"))["id"]!.GetValue<string>();
        var gamma = (await server.SeriesAsync("Gamma"))["id"]!.GetValue<string>();
        var alphaShelf = (await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/shelves", new { name = "Search A", labelsAny = new[] { "search-a" } }, Ct)))["id"]!.GetValue<string>();
        var gammaShelf = (await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/shelves", new { name = "Search G", labelsAny = new[] { "search-g" } }, Ct)))["id"]!.GetValue<string>();
        (await admin.PostAsJsonAsync($"/api/stripwolf/v1/admin/shelves/{alphaShelf}/series", new { seriesIds = new[] { alpha } }, Ct)).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync($"/api/stripwolf/v1/admin/shelves/{gammaShelf}/series", new { seriesIds = new[] { gamma } }, Ct)).EnsureSuccessStatusCode();
        var alphaList = (await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/collections", new { name = "Search alpha", ordered = false, seriesIds = new[] { alpha } }, Ct)))["id"]!.GetValue<string>();
        var bothList = (await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/collections", new { name = "Search both", ordered = false, seriesIds = new[] { alpha, gamma } }, Ct)))["id"]!.GetValue<string>();
        try
        {
            // series and books on the shelf, or not on it; an unknown shelf holds nothing
            Assert.Equal(["Gamma"], Titles(await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/series/list?unpaged=true", OnShelf(gammaShelf), Ct))));
            var notOnIt = Titles(await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/series/list?unpaged=true", OnShelf(gammaShelf, "isNot"), Ct)));
            Assert.Contains("Alpha Saga", notOnIt);
            Assert.DoesNotContain("Gamma", notOnIt);
            var books = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/books/list?unpaged=true", OnShelf(gammaShelf), Ct));
            Assert.NotEmpty(books["content"]!.AsArray());
            Assert.All(books["content"]!.AsArray(), b => Assert.Equal(gamma, b!["seriesId"]!.GetValue<string>()));
            Assert.Empty((await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/series/list", OnShelf("nope"), Ct)))["content"]!.AsArray());
            // the Komga API stays Komga: no shelfId
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/v1/series/list", OnShelf(gammaShelf), Ct)).StatusCode);

            // collections with a series on the shelf, still showing all their series
            var lists = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/collections?unpaged=true&search=search&shelf_id={gammaShelf}", Ct)))["content"]!.AsArray();
            Assert.Equal([bothList], lists.Select(c => c!["id"]!.GetValue<string>()));
            Assert.Equal(2, lists[0]!["seriesIds"]!.AsArray().Count);
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/stripwolf/v1/collections?shelf_id=nope", Ct)).StatusCode);

            // a user limited to shelf A cannot narrow to shelf G: nothing is on it for them, and its lists are not found
            var user = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/users",
                new { email = "search@example.com", password = "search-password-1", roles = new[] { "PAGE_STREAMING" } }, Ct));
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/stripwolf/v1/admin/users/{user["id"]!.GetValue<string>()}/shelves", new { shelfIds = new[] { alphaShelf } }, Ct)).StatusCode);
            using var limited = server.WithBasic("search@example.com", "search-password-1");
            Assert.Equal(["Alpha Saga"], Titles(await TestServer.JsonAsync(await limited.PostAsJsonAsync("/api/stripwolf/v1/series/list?unpaged=true", OnShelf(alphaShelf), Ct))));
            Assert.Empty((await TestServer.JsonAsync(await limited.PostAsJsonAsync("/api/stripwolf/v1/series/list?unpaged=true", OnShelf(gammaShelf), Ct)))["content"]!.AsArray());
            Assert.Empty((await TestServer.JsonAsync(await limited.PostAsJsonAsync("/api/stripwolf/v1/books/list?unpaged=true", OnShelf(gammaShelf), Ct)))["content"]!.AsArray());
            Assert.Equal(HttpStatusCode.NotFound, (await limited.GetAsync($"/api/stripwolf/v1/collections?shelf_id={gammaShelf}", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await limited.GetAsync($"/api/stripwolf/v1/readlists?shelf_id={gammaShelf}", Ct)).StatusCode);
            // "not on shelf A" leaves nothing for a user who only sees shelf A
            Assert.Empty((await TestServer.JsonAsync(await limited.PostAsJsonAsync("/api/stripwolf/v1/series/list?unpaged=true", OnShelf(alphaShelf, "isNot"), Ct)))["content"]!.AsArray());
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/stripwolf/v1/admin/users/{user["id"]!.GetValue<string>()}/shelves", new { shelfIds = Array.Empty<string>() }, Ct)).StatusCode);
        }
        finally
        {
            await admin.DeleteAsync($"/api/stripwolf/v1/collections/{alphaList}", Ct);
            await admin.DeleteAsync($"/api/stripwolf/v1/collections/{bothList}", Ct);
            await admin.PatchAsJsonAsync($"/api/stripwolf/v1/series/{alpha}/metadata", new { sharingLabels = Array.Empty<string>() }, Ct);
            await admin.PatchAsJsonAsync($"/api/stripwolf/v1/series/{gamma}/metadata", new { sharingLabels = Array.Empty<string>() }, Ct);
            await admin.DeleteAsync($"/api/stripwolf/v1/admin/shelves/{alphaShelf}", Ct);
            await admin.DeleteAsync($"/api/stripwolf/v1/admin/shelves/{gammaShelf}", Ct);
        }
    }
}
