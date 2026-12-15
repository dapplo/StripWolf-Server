using System.Net;
using System.Text;

namespace StripWolf.Server.Tests.Server;

/// <summary>Authentication, authorization, CSRF, library sharing and untrusted input on the shared scanned server</summary>
public class SecurityTests(ScannedServer server) : IClassFixture<ScannedServer>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    public static TheoryData<string> ProtectedGets =>
    [
        "/api/stripwolf/v1/libraries",
        "/api/stripwolf/v1/series",
        "/api/stripwolf/v1/books",
        "/api/stripwolf/v1/books/ondeck",
        "/api/stripwolf/v1/readlists",
        "/api/stripwolf/v1/users/me",
        "/api/stripwolf/v1/admin/users",
        "/api/stripwolf/v1/actuator/info",
        "/api/unknown",
    ];

    [Theory]
    [MemberData(nameof(ProtectedGets))]
    public async Task Anonymous_requests_get_401(string path)
    {
        using var client = server.Anonymous();
        using var response = await client.GetAsync(path, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Basic", response.Headers.WwwAuthenticate.Single().Scheme);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        var body = await TestServer.JsonAsync(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(await response.Content.ReadAsStringAsync(Ct)) });
        Assert.Equal(401, body["status"]!.GetValue<int>());
    }

    [Fact]
    public async Task Ajax_requests_get_no_basic_challenge()
    {
        using var client = server.Anonymous();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/stripwolf/v1/libraries");
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        using var response = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(response.Headers.WwwAuthenticate);
    }

    [Fact]
    public async Task Public_endpoints_need_no_credentials()
    {
        using var client = server.Anonymous();
        foreach (var path in new[] { "/health", "/alive", "/api/stripwolf/v1/claim", "/", "/series/abc" })
        {
            using var response = await client.GetAsync(path, Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {(int)response.StatusCode}");
        }
        using var claim = await client.GetAsync("/api/stripwolf/v1/claim", Ct);
        Assert.True((await TestServer.JsonAsync(claim))["isClaimed"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Security_headers_are_set()
    {
        using var client = server.Anonymous();
        using var response = await client.GetAsync("/", Ct);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("default-src 'self'", csp);
        Assert.Contains("frame-ancestors 'none'", csp);
    }

    [Theory]
    [InlineData("localhost", true)]
    [InlineData("localhost:25600", true)]
    [InlineData("comics.localhost", true)]
    [InlineData("127.0.0.1:25600", true)]
    [InlineData("[::1]:25600", true)]
    [InlineData("nas:25600", false)]
    [InlineData("192.168.1.10:25600", false)]
    [InlineData("[fe80::1]:25600", false)]
    public async Task Opener_policy_is_only_sent_where_the_browser_honours_it(string host, bool expected)
    {
        // over plain HTTP to a host name the browser ignores Cross-Origin-Opener-Policy and logs an error for it
        using var client = server.Anonymous();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Host = host;
        using var response = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, response.Headers.Contains("Cross-Origin-Opener-Policy"));
        Assert.True(response.Headers.Contains("Content-Security-Policy"));
    }

    [Fact]
    public async Task Index_loads_the_insecure_origin_shim_before_blazor()
    {
        // without the shim Blazor does not start on http://nas:25600 (crypto.subtle only exists in secure contexts)
        using var client = server.Anonymous();
        var html = await client.GetStringAsync("/", Ct);
        var shim = html.IndexOf("js/insecure-origin.js", StringComparison.Ordinal);
        var blazor = html.IndexOf("_framework/blazor.webassembly.js", StringComparison.Ordinal);
        Assert.True(shim >= 0 && shim < blazor, "insecure-origin.js must load before blazor.webassembly.js");
        using var script = await client.GetAsync("/js/insecure-origin.js", Ct);
        Assert.Equal(HttpStatusCode.OK, script.StatusCode);
    }

    [Fact]
    public async Task Unknown_api_paths_are_json_404_and_client_routes_are_html()
    {
        using var client = server.Admin();
        using var api = await client.GetAsync("/api/unknown", Ct);
        Assert.Equal(HttpStatusCode.NotFound, api.StatusCode);
        Assert.Equal("application/json", api.Content.Headers.ContentType?.MediaType);
        using var v1 = await client.GetAsync("/api/stripwolf/v1/does/not/exist", Ct);
        Assert.Equal(HttpStatusCode.NotFound, v1.StatusCode);

        using var route = await client.GetAsync("/libraries/123", Ct);
        Assert.Equal(HttpStatusCode.OK, route.StatusCode);
        Assert.Equal("text/html", route.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Wrong_api_key_and_wrong_password_get_401()
    {
        using var key = server.WithApiKey(new string('a', 64));
        using var keyResponse = await key.GetAsync("/api/stripwolf/v1/libraries", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, keyResponse.StatusCode);

        using var basic = server.WithBasic(TestServer.AdminEmail, "wrong-password");
        using var basicResponse = await basic.GetAsync("/api/stripwolf/v1/libraries", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, basicResponse.StatusCode);

        using var unknown = server.WithBasic("nobody@example.com", "whatever-password");
        using var unknownResponse = await unknown.GetAsync("/api/stripwolf/v1/libraries", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownResponse.StatusCode);
    }

    [Fact]
    public async Task Basic_authentication_works()
    {
        using var client = server.WithBasic(TestServer.AdminEmail, TestServer.AdminPassword);
        var me = await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/users/me", Ct));
        Assert.Equal(TestServer.AdminEmail, me["email"]!.GetValue<string>());
        Assert.Contains("ADMIN", me["roles"]!.AsArray().Select(role => role!.GetValue<string>()));
    }

    [Fact]
    public async Task Api_keys_are_listed_without_secret_and_can_be_deleted()
    {
        using var basic = server.WithBasic(ScannedServer.ReaderEmail, ScannedServer.ReaderPassword);
        var created = await TestServer.JsonAsync(await basic.PostAsync("/api/stripwolf/v1/users/me/api-keys", Json("""{"comment":"temporary"}"""), Ct));
        var key = created["key"]!.GetValue<string>();
        Assert.Matches("^[0-9a-f]{64}$", key);

        var list = await TestServer.JsonAsync(await basic.GetAsync("/api/stripwolf/v1/users/me/api-keys", Ct));
        Assert.All(list.AsArray(), item => Assert.DoesNotMatch("[0-9a-f]{16}", item!["key"]?.GetValue<string>() ?? ""));

        using (var withKey = server.WithApiKey(key))
        using (var ok = await withKey.GetAsync("/api/stripwolf/v1/libraries", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }
        using (var delete = await basic.DeleteAsync($"/api/stripwolf/v1/users/me/api-keys/{created["id"]!.GetValue<string>()}", Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        }
        using var revoked = server.WithApiKey(key);
        using var denied = await revoked.GetAsync("/api/stripwolf/v1/libraries", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
    }

    [Fact]
    public async Task Cookie_sign_in_CSRF_rule_and_logout()
    {
        string cookie;
        using (var basic = server.WithBasic(ScannedServer.ReaderEmail, ScannedServer.ReaderPassword))
        {
            // Without remember-me or the XHR header no cookie is issued
            using (var plain = await basic.GetAsync("/api/stripwolf/v1/users/me", Ct))
            {
                Assert.False(plain.Headers.Contains("Set-Cookie"));
            }
            using var response = await basic.GetAsync("/api/stripwolf/v1/users/me?remember-me=true", Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var setCookie = response.Headers.GetValues("Set-Cookie").Single();
            Assert.StartsWith("stripwolf_session=", setCookie);
            Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("samesite=strict", setCookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("expires=", setCookie, StringComparison.OrdinalIgnoreCase);
            cookie = setCookie.Split(';')[0];
        }

        using var client = server.Anonymous();
        client.DefaultRequestHeaders.Add("Cookie", cookie);
        var me = await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/users/me", Ct));
        Assert.Equal(ScannedServer.ReaderEmail, me["email"]!.GetValue<string>());

        // Unsafe methods with the cookie need X-Requested-With
        using (var forged = await client.PostAsync("/api/stripwolf/v1/users/me/api-keys", Json("""{"comment":"forged"}"""), Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forged.StatusCode);
        }
        using (var request = new HttpRequestMessage(HttpMethod.Post, "/api/stripwolf/v1/users/me/api-keys") { Content = Json("""{"comment":"ajax"}""") })
        {
            request.Headers.Add("X-Requested-With", "XMLHttpRequest");
            using var allowed = await client.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        using (var request = new HttpRequestMessage(HttpMethod.Post, "/api/stripwolf/v1/logout"))
        {
            request.Headers.Add("X-Requested-With", "XMLHttpRequest");
            using var logout = await client.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
            Assert.Contains(logout.Headers.GetValues("Set-Cookie"), value => value.StartsWith("stripwolf_session=;", StringComparison.Ordinal));
        }
        using var after = await client.GetAsync("/api/stripwolf/v1/users/me", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
    }

    [Fact]
    public async Task Ajax_sign_in_issues_a_session_cookie()
    {
        using var basic = server.WithBasic(ScannedServer.ReaderEmail, ScannedServer.ReaderPassword);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/stripwolf/v1/users/me");
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        using var response = await basic.SendAsync(request, Ct);
        var setCookie = response.Headers.GetValues("Set-Cookie").Single();
        Assert.DoesNotContain("expires=", setCookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Tampered_cookie_is_rejected()
    {
        using var client = server.Anonymous();
        client.DefaultRequestHeaders.Add("Cookie", "stripwolf_session=v1.x.1.0.99999999999.abc.def.ghi");
        using var response = await client.GetAsync("/api/stripwolf/v1/users/me", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Restricted_reader_only_sees_shared_libraries()
    {
        var alpha = await server.SeriesAsync("Alpha Saga");
        var alphaId = alpha["id"]!.GetValue<string>();
        var bookId = (await server.BooksOfAsync(alphaId))[0]!["id"]!.GetValue<string>();
        using var reader = server.Reader();

        var libraries = await TestServer.JsonAsync(await reader.GetAsync("/api/stripwolf/v1/libraries", Ct));
        Assert.Equal("Other", Assert.Single(libraries.AsArray())!["name"]!.GetValue<string>());
        Assert.Equal("", libraries[0]!["root"]!.GetValue<string>());

        var series = await TestServer.JsonAsync(await reader.GetAsync("/api/stripwolf/v1/series", Ct));
        Assert.Equal("Gamma", Assert.Single(series["content"]!.AsArray())!["name"]!.GetValue<string>());
        Assert.Equal("", series["content"]![0]!["url"]!.GetValue<string>());
        var books = await TestServer.JsonAsync(await reader.PostAsync("/api/stripwolf/v1/books/list", Json("{}"), Ct));
        Assert.Equal("Gamma 1.cbz", Assert.Single(books["content"]!.AsArray())!["url"]!.GetValue<string>());
        var readLists = await TestServer.JsonAsync(await reader.GetAsync("/api/stripwolf/v1/readlists", Ct));
        Assert.Empty(readLists["content"]!.AsArray());

        foreach (var path in new[]
        {
            $"/api/stripwolf/v1/libraries/{server.LibraryId}",
            $"/api/stripwolf/v1/series/{alphaId}",
            $"/api/stripwolf/v1/series/{alphaId}/books",
            $"/api/stripwolf/v1/series/{alphaId}/thumbnail",
            $"/api/stripwolf/v1/books/{bookId}",
            $"/api/stripwolf/v1/books/{bookId}/pages",
            $"/api/stripwolf/v1/books/{bookId}/pages/1",
            $"/api/stripwolf/v1/books/{bookId}/thumbnail",
            $"/api/stripwolf/v1/books/{bookId}/next",
        })
        {
            using var response = await reader.GetAsync(path, Ct);
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{path}: {(int)response.StatusCode}");
        }
        using var progress = await reader.PatchAsync($"/api/stripwolf/v1/books/{bookId}/read-progress", Json("""{"page":1}"""), Ct);
        Assert.Equal(HttpStatusCode.NotFound, progress.StatusCode);
    }

    [Fact]
    public async Task Roles_are_enforced()
    {
        var gamma = await server.SeriesAsync("Gamma");
        var bookId = (await server.BooksOfAsync(gamma["id"]!.GetValue<string>()))[0]!["id"]!.GetValue<string>();
        using var reader = server.Reader();

        // PAGE_STREAMING but no FILE_DOWNLOAD
        using (var page = await reader.GetAsync($"/api/stripwolf/v1/books/{bookId}/pages/1", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        }
        using (var file = await reader.GetAsync($"/api/stripwolf/v1/books/{bookId}/file", Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, file.StatusCode);
        }

        foreach (var (method, path) in new[]
        {
            (HttpMethod.Get, "/api/stripwolf/v1/admin/users"),
            (HttpMethod.Post, "/api/stripwolf/v1/admin/libraries"),
            (HttpMethod.Post, $"/api/stripwolf/v1/admin/libraries/{server.OtherLibraryId}/scan"),
            (HttpMethod.Delete, $"/api/stripwolf/v1/admin/libraries/{server.OtherLibraryId}"),
            (HttpMethod.Post, "/api/stripwolf/v1/readlists"),
            (HttpMethod.Patch, $"/api/stripwolf/v1/books/{bookId}/metadata"),
        })
        {
            using var request = new HttpRequestMessage(method, path) { Content = Json("{}") };
            using var response = await reader.SendAsync(request, Ct);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{method} {path}: {(int)response.StatusCode}");
        }
    }

    [Fact]
    public async Task Admin_without_download_and_streaming_roles_is_refused_like_in_Komga()
    {
        var alpha = await server.SeriesAsync("Alpha Saga");
        var bookId = (await server.BooksOfAsync(alpha["id"]!.GetValue<string>()))[0]!["id"]!.GetValue<string>();
        using (var admin = server.Admin())
        {
            var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/users", new { email = "bare-admin@example.com", password = "bare-admin-password", roles = new[] { "ADMIN" } }, Ct);
            var user = await TestServer.JsonAsync(created);
            Assert.Contains("ADMIN", user["roles"]!.AsArray().Select(r => r!.GetValue<string>()));
            Assert.DoesNotContain("FILE_DOWNLOAD", user["roles"]!.AsArray().Select(r => r!.GetValue<string>()));
        }
        using var bareAdmin = server.WithBasic("bare-admin@example.com", "bare-admin-password");

        // ADMIN does not imply FILE_DOWNLOAD or PAGE_STREAMING (Komga: @PreAuthorize("hasRole('FILE_DOWNLOAD')") etc., no role hierarchy)
        foreach (var (method, path) in new[]
        {
            (HttpMethod.Get, $"/api/stripwolf/v1/books/{bookId}/pages/1"),
            (HttpMethod.Get, $"/api/stripwolf/v1/books/{bookId}/file"),
            (HttpMethod.Get, $"/api/stripwolf/v1/books/{bookId}/file/name.cbz"),
            (HttpMethod.Get, $"/api/stripwolf/v1/books/{bookId}/file?format=cbz"),
            (HttpMethod.Post, $"/api/stripwolf/v1/books/{bookId}/conversion"),
        })
        {
            using var request = new HttpRequestMessage(method, path);
            using var response = await bareAdmin.SendAsync(request, Ct);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{method} {path}: {(int)response.StatusCode}");
        }

        // everything else an admin may do still works: page list and thumbnails (no role in Komga), administration, uploads (implied)
        foreach (var path in new[] { $"/api/stripwolf/v1/books/{bookId}/pages", $"/api/stripwolf/v1/books/{bookId}/pages/1/thumbnail", "/api/stripwolf/v1/admin/users", "/api/stripwolf/v1/admin/ignored/summary" })
        {
            using var response = await bareAdmin.GetAsync(path, Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {(int)response.StatusCode}");
        }
        using var upload = await bareAdmin.PostAsync("/api/stripwolf/v1/uploads", Json("{}"), Ct);
        Assert.NotEqual(HttpStatusCode.Forbidden, upload.StatusCode);
        Assert.NotEqual(HttpStatusCode.Unauthorized, upload.StatusCode);
    }

    [Fact]
    public async Task Library_roots_are_validated()
    {
        using var admin = server.Admin();
        var roots = new[]
        {
            "relative/path",
            Path.Combine(server.LibraryPath, "..", "comics", "Alpha"),
            server.LibraryPath + "/../comics",
            Path.Combine(server.Root, "does-not-exist"),
            server.DataPath,
            Path.Combine(server.DataPath, "thumbnails"),
            server.Root,
            Path.Combine(server.LibraryPath, "Alpha", "Alpha 001.cbz"),
        };
        foreach (var root in roots)
        {
            using var response = await admin.PostAsync("/api/stripwolf/v1/admin/libraries", Json(System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { ["name"] = "Bad", ["root"] = root })), Ct);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{root}: {(int)response.StatusCode}");
        }
    }

    [Fact]
    public async Task Invalid_input_gets_400()
    {
        var alpha = await server.SeriesAsync("Alpha Saga");
        var bookId = (await server.BooksOfAsync(alpha["id"]!.GetValue<string>()))[0]!["id"]!.GetValue<string>();
        using var admin = server.Admin();

        foreach (var body in new[] { "{", """{"condition":{"title":{"operator":"nonsense","value":"x"}}}""", """{"condition":{"unknownField":{"operator":"is","value":"x"}}}""", "[]" })
        {
            using var response = await admin.PostAsync("/api/stripwolf/v1/series/list", Json(body), Ct);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{body}: {(int)response.StatusCode}");
            Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        }

        using (var regex = await admin.GetAsync("/api/stripwolf/v1/series?search_regex=" + Uri.EscapeDataString("(a+)+$,TITLE"), Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, regex.StatusCode);
        }
        using (var page = await admin.GetAsync($"/api/stripwolf/v1/books/{bookId}/pages/4", Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, page.StatusCode);
        }
        using (var page = await admin.GetAsync($"/api/stripwolf/v1/books/{bookId}/pages/0", Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, page.StatusCode);
        }
        using (var page = await admin.GetAsync($"/api/stripwolf/v1/books/{bookId}/pages/abc", Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, page.StatusCode);
        }
        using (var flag = await admin.GetAsync("/api/stripwolf/v1/series?unpaged=maybe", Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, flag.StatusCode);
        }
        using (var huge = await admin.PostAsync("/api/stripwolf/v1/series/list", Json("{\"fullTextSearch\":\"" + new string('a', 2 * 1024 * 1024) + "\"}"), Ct))
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, huge.StatusCode);
        }
    }
}
