using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Web.Security;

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
    public async Task User_roles_are_Komga_roles()
    {
        using var admin = server.Admin();
        var me = await TestServer.JsonAsync(await admin.GetAsync("/api/v2/users/me", Ct));
        var roles = me["roles"]!.AsArray().Select(role => role!.GetValue<string>()).ToList();
        Assert.Contains("ADMIN", roles);
        Assert.DoesNotContain("UPLOAD", roles);
        Assert.DoesNotContain("BOOK_REPLACE", roles);
    }

    /// <summary>Komga's administration and editing live only in the StripWolf API: here everything that writes is the caller's own</summary>
    [Fact]
    public void Nothing_but_the_callers_own_account_and_progress_can_be_changed()
    {
        var endpoints = server.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } path && (path.StartsWith("/api/v1/", StringComparison.Ordinal) || path.StartsWith("/api/v2/", StringComparison.Ordinal)))
            .ToList();
        Assert.NotEmpty(endpoints);
        Assert.DoesNotContain(endpoints, e => e.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(data => data.Policy == Policies.Admin));
        Assert.DoesNotContain(endpoints, e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null);

        var writes = endpoints.SelectMany(e => e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods
            .Where(method => method != "GET").Select(method => $"{method} {e.RoutePattern.RawText!.TrimEnd('/')}"));
        Assert.Equal(new[]
        {
            "DELETE /api/v1/books/{id}/read-progress",
            "DELETE /api/v1/series/{id}/read-progress",
            "DELETE /api/v2/users/me/api-keys/{keyId}",
            "PATCH /api/v1/books/{id}/read-progress",
            "PATCH /api/v2/users/me/password",
            "POST /api/v1/books/list", // a search
            "POST /api/v1/series/list",
            "POST /api/v1/series/list/alphabetical-groups",
            "POST /api/v1/series/{id}/read-progress",
            "POST /api/v1/users/logout",
            "POST /api/v2/users/me/api-keys",
        }, writes.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("DELETE", "/api/v1/libraries/{0}")]
    [InlineData("POST", "/api/v1/libraries/{0}/scan")]
    [InlineData("POST", "/api/v1/collections")]
    [InlineData("GET", "/api/v2/users")]
    public async Task Administration_is_refused_even_to_an_admin(string method, string template)
    {
        using var admin = server.Admin();
        var library = (await TestServer.JsonAsync(await admin.GetAsync("/api/v1/libraries", Ct)))[0]!["id"]!.GetValue<string>();
        using var request = new HttpRequestMessage(new HttpMethod(method), string.Format(template, library));
        using var response = await admin.SendAsync(request, Ct);
        Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, response.StatusCode.ToString());
        using var still = await admin.GetAsync($"/api/v1/libraries/{library}", Ct);
        Assert.Equal(HttpStatusCode.OK, still.StatusCode);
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
