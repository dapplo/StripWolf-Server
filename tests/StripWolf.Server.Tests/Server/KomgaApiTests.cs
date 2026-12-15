using System.Net;
using System.Text.Json.Nodes;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// The Komga adapter (/api/v1, /api/v2) speaks Komga's JSON only: no StripWolf fields, roles or search conditions.
/// The StripWolf API (/api/stripwolf/v1) is where those live.
/// </summary>
public class KomgaApiTests(ScannedServer server) : IClassFixture<ScannedServer>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void HasNone(JsonNode? node, params string[] fields)
    {
        Assert.NotNull(node);
        var obj = node.AsObject();
        foreach (var field in fields)
            Assert.False(obj.ContainsKey(field), $"Komga JSON must not contain '{field}'");
    }

    private async Task<string> FirstBookIdAsync()
    {
        var alpha = (await server.SeriesAsync("Alpha Saga"))["id"]!.GetValue<string>();
        return (await server.BooksOfAsync(alpha))[0]!["id"]!.GetValue<string>();
    }

    [Fact]
    public async Task Book_has_only_Komga_fields()
    {
        using var admin = server.Admin();
        var id = await FirstBookIdAsync();
        var book = await TestServer.JsonAsync(await admin.GetAsync($"/api/v1/books/{id}", Ct));
        HasNone(book, "thumbnailId");
        HasNone(book["media"], "contentKind", "solid");
        HasNone(book["metadata"], "comicInfo", "isbnSource");
        Assert.Equal(id, book["id"]!.GetValue<string>());

        // the StripWolf API still has them
        var full = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{id}", Ct));
        Assert.True(full["media"]!.AsObject().ContainsKey("contentKind"));
        Assert.True(full["metadata"]!.AsObject().ContainsKey("comicInfo"));
    }

    [Fact]
    public async Task Pages_have_only_Komga_fields()
    {
        using var admin = server.Admin();
        var id = await FirstBookIdAsync();
        var pages = (await TestServer.JsonAsync(await admin.GetAsync($"/api/v1/books/{id}/pages", Ct))).AsArray();
        Assert.NotEmpty(pages);
        foreach (var page in pages)
        {
            HasNone(page, "type", "doublePage", "bookmark");
            Assert.True(page!["number"]!.GetValue<int>() > 0);
        }
    }

    [Fact]
    public async Task Series_and_libraries_have_only_Komga_fields()
    {
        using var admin = server.Admin();
        var series = await TestServer.JsonAsync(await admin.GetAsync("/api/v1/series?unpaged=true", Ct));
        foreach (var item in series["content"]!.AsArray())
            HasNone(item, "thumbnailId");

        var libraries = (await TestServer.JsonAsync(await admin.GetAsync("/api/v1/libraries", Ct))).AsArray();
        Assert.Equal(2, libraries.Count);
        foreach (var library in libraries)
            HasNone(library, "writable", "writePath", "convertTextBooks", "includeTextBooks", "convertSolidArchives",
                "watchForChanges", "watchSettleSeconds", "namingLanguages", "lookupIsbnMetadata", "importOcrIsbn", "scanDiskReads");
    }

    [Fact]
    public async Task StripWolf_search_conditions_are_refused()
    {
        using var admin = server.Admin();
        var refused = await admin.PostAsJsonAsync("/api/v1/books/list",
            new { condition = new { fileName = new { @operator = "contains", value = "alpha" } } }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        var accepted = await admin.PostAsJsonAsync("/api/stripwolf/v1/books/list",
            new { condition = new { fileName = new { @operator = "contains", value = "alpha" } } }, Ct);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);

        var komga = await admin.PostAsJsonAsync("/api/v1/books/list",
            new { condition = new { title = new { @operator = "contains", value = "a" } } }, Ct);
        Assert.Equal(HttpStatusCode.OK, komga.StatusCode);
    }

    [Fact]
    public async Task User_roles_are_Komga_roles_and_StripWolf_roles_survive_a_Komga_patch()
    {
        using var admin = server.Admin();
        var me = await TestServer.JsonAsync(await admin.GetAsync("/api/v2/users/me", Ct));
        var roles = me["roles"]!.AsArray().Select(role => role!.GetValue<string>()).ToList();
        Assert.Contains("ADMIN", roles);
        Assert.DoesNotContain("UPLOAD", roles);
        Assert.DoesNotContain("BOOK_REPLACE", roles);

        // give the reader UPLOAD through the StripWolf API, then patch its roles through Komga's
        var patch = await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/users/{server.ReaderId}", new { roles = new[] { "PAGE_STREAMING", "UPLOAD" } }, Ct);
        Assert.True(patch.IsSuccessStatusCode, await patch.Content.ReadAsStringAsync(Ct));
        try
        {
            var komgaPatch = await admin.PatchAsJsonAsync($"/api/v2/users/{server.ReaderId}", new { roles = new[] { "PAGE_STREAMING", "FILE_DOWNLOAD" } }, Ct);
            Assert.True(komgaPatch.IsSuccessStatusCode, await komgaPatch.Content.ReadAsStringAsync(Ct));

            var komgaUsers = (await TestServer.JsonAsync(await admin.GetAsync("/api/v2/users", Ct))).AsArray();
            var komgaReader = komgaUsers.First(user => user!["id"]!.GetValue<string>() == server.ReaderId)!;
            Assert.Equal(["FILE_DOWNLOAD", "PAGE_STREAMING", "USER"], komgaReader["roles"]!.AsArray().Select(r => r!.GetValue<string>()).Order());

            var users = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/users", Ct))).AsArray();
            var reader = users.First(user => user!["id"]!.GetValue<string>() == server.ReaderId)!;
            var all = reader["roles"]!.AsArray().Select(r => r!.GetValue<string>()).ToList();
            Assert.Contains("UPLOAD", all);
            Assert.Contains("FILE_DOWNLOAD", all);
        }
        finally
        {
            await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/users/{server.ReaderId}", new { roles = new[] { "PAGE_STREAMING" } }, Ct);
        }
    }

    [Fact]
    public async Task Api_keys_have_only_Komga_fields()
    {
        using var admin = server.Admin();
        var keys = (await TestServer.JsonAsync(await admin.GetAsync("/api/v2/users/me/api-keys", Ct))).AsArray();
        Assert.NotEmpty(keys);
        foreach (var key in keys)
            HasNone(key, "lastUsedDate");
    }

    [Theory]
    [InlineData("/api/v1/books/{0}/file-state")]
    [InlineData("/api/v1/series/{1}/book-rows")]
    [InlineData("/api/v2/books")]
    public async Task StripWolf_routes_are_not_under_the_Komga_prefix(string template)
    {
        using var admin = server.Admin();
        var alpha = (await server.SeriesAsync("Alpha Saga"))["id"]!.GetValue<string>();
        var response = await admin.GetAsync(string.Format(template, await FirstBookIdAsync(), alpha), Ct);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
