using System.Text.Json.Nodes;

namespace StripWolf.Server.Tests.Server;

/// <summary>Filter values (Komga's ReferentialController) and authors, within the caller's access</summary>
public class ReferentialTests(ScannedServer server) : IClassFixture<ScannedServer>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<string>> StringsAsync(HttpClient client, string url) =>
        (await TestServer.JsonAsync(await client.GetAsync(url, Ct))).AsArray().Select(value => value!.GetValue<string>()).ToList();

    [Fact]
    public async Task Filter_values_for_admin_and_reader()
    {
        using var admin = server.Admin();
        Assert.Equal(["adventure", "fantasy"], await StringsAsync(admin, "/api/stripwolf/v1/genres"));
        Assert.Equal(["adventure", "fantasy"], await StringsAsync(admin, $"/api/stripwolf/v1/genres?library_id={server.LibraryId}"));
        Assert.Empty(await StringsAsync(admin, $"/api/stripwolf/v1/genres?library_id={server.OtherLibraryId}"));
        Assert.Equal(["Wolf Press"], await StringsAsync(admin, "/api/stripwolf/v1/publishers"));
        Assert.Equal(["en"], await StringsAsync(admin, "/api/stripwolf/v1/languages"));
        Assert.Contains("13", await StringsAsync(admin, "/api/stripwolf/v1/age-ratings"));
        Assert.Equal(["2020"], await StringsAsync(admin, "/api/stripwolf/v1/series/release-dates"));
        Assert.Equal(["dragons", "quest"], await StringsAsync(admin, "/api/stripwolf/v1/tags/book"));
        Assert.Equal(["dragons", "quest"], await StringsAsync(admin, "/api/stripwolf/v1/tags"));
        Assert.Empty(await StringsAsync(admin, "/api/stripwolf/v1/sharing-labels"));
        Assert.Empty(await StringsAsync(admin, "/api/stripwolf/v1/tags/series"));

        var alpha = (await server.SeriesAsync("Alpha Saga"))["id"]!.GetValue<string>();
        Assert.Equal(["dragons", "quest"], await StringsAsync(admin, $"/api/stripwolf/v1/tags/book?series_id={alpha}"));
        var collection = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/collections", Ct)))["content"]![0]!["id"]!.GetValue<string>();
        Assert.Equal(["adventure", "fantasy"], await StringsAsync(admin, $"/api/stripwolf/v1/genres?collection_id={collection}"));

        // the reader sees only library "Other", which has no metadata; asking for the other library does not widen the access
        using var reader = server.Reader();
        Assert.Empty(await StringsAsync(reader, "/api/stripwolf/v1/genres"));
        Assert.Empty(await StringsAsync(reader, $"/api/stripwolf/v1/genres?library_id={server.LibraryId}"));
        Assert.Empty(await StringsAsync(reader, "/api/stripwolf/v1/publishers"));
        Assert.Empty(await StringsAsync(reader, "/api/stripwolf/v1/tags/book"));
        Assert.Empty((await TestServer.JsonAsync(await reader.GetAsync("/api/stripwolf/v1/authors", Ct)))["content"]!.AsArray());
    }

    [Fact]
    public async Task Authors_v1_and_paged_v2()
    {
        using var admin = server.Admin();
        var v1 = (await TestServer.JsonAsync(await admin.GetAsync("/api/v1/authors", Ct))).AsArray();
        Assert.Contains(v1, a => a!["name"]!.GetValue<string>() == "Wanda Writer" && a["role"]!.GetValue<string>() == "writer");

        var page = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/authors?size=3&page=0", Ct));
        Assert.Equal(3, page["content"]!.AsArray().Count);
        Assert.Equal(4, page["totalElements"]!.GetValue<int>());
        Assert.Equal(2, page["totalPages"]!.GetValue<int>());
        Assert.False(page["last"]!.GetValue<bool>());
        var last = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/authors?size=3&page=1", Ct));
        Assert.Single(last["content"]!.AsArray());
        Assert.True(last["last"]!.GetValue<bool>());

        var writers = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/authors?role=writer&unpaged=true", Ct));
        Assert.Equal(["Walter Words", "Wanda Writer"], writers["content"]!.AsArray().Select(a => a!["name"]!.GetValue<string>()));
        var search = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/authors?search=pen", Ct));
        Assert.Equal("Paula Pencil", search["content"]!.AsArray().Single()!["name"]!.GetValue<string>());

        var arc = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/readlists", Ct)))["content"]![0]!["id"]!.GetValue<string>();
        var byReadList = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/authors?readlist_id={arc}&unpaged=true", Ct));
        Assert.Equal(4, byReadList["content"]!.AsArray().Count);
        var other = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/authors?library_id={server.OtherLibraryId}", Ct));
        Assert.Empty(other["content"]!.AsArray());

        Assert.Contains("Wanda Writer", await StringsAsync(admin, "/api/v1/authors/names"));
        Assert.Equal(["cover", "penciller", "writer"], await StringsAsync(admin, "/api/v1/authors/roles"));
        var roles = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/authors/roles", Ct));
        Assert.Equal(3, roles["totalElements"]!.GetValue<int>());
    }
}
