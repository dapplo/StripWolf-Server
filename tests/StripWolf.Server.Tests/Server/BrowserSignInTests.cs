using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using StripWolf.Server.Security;

namespace StripWolf.Server.Tests.Server;

/// <summary>Signing in a browser on another device with a one-time code (docs/stripwolf-api.md, "Browser sign-in with a code")</summary>
public class BrowserSignInTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonNode> CreateAsync(HttpClient client, object body)
    {
        using var response = await client.PostAsJsonAsync("/api/stripwolf/v1/pairing", body, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await TestServer.JsonAsync(response);
    }

    private static Task<HttpResponseMessage> SignInAsync(HttpClient anonymous, string code, bool rememberMe = true, bool xhr = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/stripwolf/v1/pairing/sign-in") { Content = JsonContent.Create(new { code, rememberMe }) };
        if (xhr)
        {
            request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        }
        return anonymous.SendAsync(request, Ct);
    }

    private static async Task AssertInvalidAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("The pairing code is invalid or has expired", JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!["message"]!.GetValue<string>());
        Assert.False(response.Headers.Contains("Set-Cookie"));
        response.Dispose();
    }

    /// <summary>The session cookie of a response (name=value) and its attributes</summary>
    private static (string Cookie, string Header) SessionCookieOf(HttpResponseMessage response)
    {
        var header = response.Headers.GetValues("Set-Cookie").Single(h => h.StartsWith(SessionTokens.CookieName + "=", StringComparison.Ordinal));
        return (header[..header.IndexOf(';', StringComparison.Ordinal)], header);
    }

    private static async Task<HttpStatusCode> MeAsync(HttpClient anonymous, string cookie)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v2/users/me");
        request.Headers.Add("Cookie", cookie);
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        using var response = await anonymous.SendAsync(request, Ct);
        return response.StatusCode;
    }

    [Fact]
    public async Task A_browser_code_signs_a_browser_in_once_without_creating_an_api_key()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using var anonymous = server.Anonymous();
        var keysBefore = (await TestServer.JsonAsync(await admin.GetAsync("/api/v2/users/me/api-keys", Ct))).AsArray().Count;

        var pairing = await CreateAsync(admin, new { purpose = "browser", deviceName = "Living-room tablet" });
        var code = pairing["code"]!.GetValue<string>();
        Assert.Equal("browser", pairing["purpose"]!.GetValue<string>());
        // a web link the camera opens in the browser; the code is in the fragment, which browsers never send to the server
        Assert.Equal("http://localhost/code#" + code, pairing["uri"]!.GetValue<string>());

        string cookie;
        using (var response = await SignInAsync(anonymous, code))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            Assert.Equal(TestServer.AdminEmail, (await TestServer.JsonAsync(response))["email"]!.GetValue<string>());
            string header;
            (cookie, header) = SessionCookieOf(response);
            Assert.Contains("httponly", header, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("samesite=strict", header, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("expires=", header, StringComparison.OrdinalIgnoreCase); // "keep me signed in"
        }
        Assert.Equal(HttpStatusCode.OK, await MeAsync(anonymous, cookie));

        var status = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/pairing/{pairing["id"]}", Ct));
        Assert.Equal("connected", status["state"]!.GetValue<string>());
        Assert.Equal("Living-room tablet", status["deviceName"]!.GetValue<string>());
        Assert.Null(status["apiKeyId"]);
        Assert.Equal(keysBefore, (await TestServer.JsonAsync(await admin.GetAsync("/api/v2/users/me/api-keys", Ct))).AsArray().Count);

        // once only
        await AssertInvalidAsync(await SignInAsync(anonymous, code));

        // the short code, as typed, and a session cookie that ends with the browser
        var typed = await CreateAsync(admin, new { purpose = "browser" });
        using (var response = await SignInAsync(anonymous, typed["shortCode"]!.GetValue<string>().ToLowerInvariant().Replace("-", " ", StringComparison.Ordinal), rememberMe: false))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.DoesNotContain("expires=", SessionCookieOf(response).Header, StringComparison.OrdinalIgnoreCase);
        }

        // "sign out everywhere" ends the session made with the code
        (await admin.PostAsync("/api/stripwolf/v1/users/me/logout-everywhere", null, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(anonymous, cookie));
    }

    [Fact]
    public async Task App_and_browser_codes_never_work_for_each_other()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using var anonymous = server.Anonymous();

        var app = await CreateAsync(admin, new { });
        Assert.Equal("app", app["purpose"]!.GetValue<string>());
        Assert.StartsWith("stripwolf://pair?", app["uri"]!.GetValue<string>(), StringComparison.Ordinal);
        var browser = await CreateAsync(admin, new { purpose = "browser" });

        await AssertInvalidAsync(await SignInAsync(anonymous, app["code"]!.GetValue<string>()));
        await AssertInvalidAsync(await SignInAsync(anonymous, app["shortCode"]!.GetValue<string>()));
        await AssertInvalidAsync(await anonymous.PostAsJsonAsync("/api/stripwolf/v1/pairing/redeem", new { code = browser["code"]!.GetValue<string>() }, Ct));
        await AssertInvalidAsync(await anonymous.PostAsJsonAsync("/api/stripwolf/v1/pairing/redeem", new { code = browser["shortCode"]!.GetValue<string>() }, Ct));

        // both still work where they belong
        (await anonymous.PostAsJsonAsync("/api/stripwolf/v1/pairing/redeem", new { code = app["code"]!.GetValue<string>() }, Ct)).EnsureSuccessStatusCode();
        (await SignInAsync(anonymous, browser["code"]!.GetValue<string>())).EnsureSuccessStatusCode();

        // an unknown purpose is refused
        using var wrong = await admin.PostAsJsonAsync("/api/stripwolf/v1/pairing", new { purpose = "tv" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
    }

    [Fact]
    public async Task Signing_in_with_a_code_needs_json_and_the_xhr_header_and_is_rate_limited()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using var anonymous = server.Anonymous();
        var browser = await CreateAsync(admin, new { purpose = "browser" });
        var code = browser["code"]!.GetValue<string>();

        // no other site can sign a visitor in to an account of its choosing (login CSRF): a form post has neither
        using (var noXhr = await SignInAsync(anonymous, code, xhr: false))
        {
            Assert.Equal(HttpStatusCode.Forbidden, noXhr.StatusCode);
        }
        using (var form = new HttpRequestMessage(HttpMethod.Post, "/api/stripwolf/v1/pairing/sign-in") { Content = new FormUrlEncodedContent([new("code", code)]) })
        {
            form.Headers.Add("X-Requested-With", "XMLHttpRequest");
            using var response = await anonymous.SendAsync(form, Ct);
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        }

        // wrong codes count like failed logins for the address: five free, then 429 without checking the code
        HttpStatusCode last = 0;
        for (var i = 0; i < 7 && last != HttpStatusCode.TooManyRequests; i++)
        {
            using var response = await SignInAsync(anonymous, PairingCodes.NewLongCode());
            last = response.StatusCode;
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, last);
        using (var blocked = await SignInAsync(anonymous, code))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
            Assert.NotNull(blocked.Headers.RetryAfter);
        }
    }
}
