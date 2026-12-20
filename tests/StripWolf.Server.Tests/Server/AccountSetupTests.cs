using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Persistence;
using System.Net;
using System.Text.Json.Nodes;

namespace StripWolf.Server.Tests.Server;

/// <summary>Setup links: a new user chooses their own password (docs/api-auth.md, "Setup links")</summary>
public class AccountSetupTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> CreateUserAsync(HttpClient admin, string email, string? password = null)
    {
        using var response = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/users",
            password is null ? new { email, roles = Array.Empty<string>() } : (object)new { email, password, roles = Array.Empty<string>() }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await TestServer.JsonAsync(response))["id"]!.GetValue<string>();
    }

    private static async Task<JsonNode> LinkAsync(HttpClient admin, string userId)
    {
        using var response = await admin.PostAsJsonAsync($"/api/stripwolf/v1/admin/users/{userId}/setup-link", new { }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        return await TestServer.JsonAsync(response);
    }

    private static string CodeOf(JsonNode link)
    {
        var url = link["link"]!.GetValue<string>();
        Assert.StartsWith("http://localhost/welcome#", url, StringComparison.Ordinal);
        return Uri.UnescapeDataString(url[(url.IndexOf('#', StringComparison.Ordinal) + 1)..]);
    }

    private static Task<HttpResponseMessage> CheckAsync(HttpClient anonymous, string code) =>
        anonymous.PostAsJsonAsync("/api/stripwolf/v1/account-setup/check", new { code }, Ct);

    private static Task<HttpResponseMessage> CompleteAsync(HttpClient anonymous, string code, string password, bool xhr = true)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/stripwolf/v1/account-setup") { Content = JsonContent.Create(new { code, password, rememberMe = true }) };
        if (xhr)
        {
            request.Headers.Add("X-Requested-With", "XMLHttpRequest");
        }
        return anonymous.SendAsync(request, Ct);
    }

    private static async Task AssertInvalidAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("The setup link is invalid, used or has expired", JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!["message"]!.GetValue<string>());
        Assert.False(response.Headers.Contains("Set-Cookie"));
        response.Dispose();
    }

    private static async Task<HttpStatusCode> SignInStatusAsync(TestServer server, string email, string password)
    {
        using var basic = server.WithBasic(email, password);
        using var response = await basic.GetAsync("/api/stripwolf/v1/users/me", Ct);
        return response.StatusCode;
    }

    private static async Task<JsonArray> StatesAsync(HttpClient admin) =>
        (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/users/setup-links", Ct))).AsArray();

    [Fact]
    public async Task A_user_added_without_a_password_chooses_it_with_the_setup_link_once()
    {
        using var server = new TestServer();
        using var admin = await PairingTests.SignedInAdminAsync(server);
        using var anonymous = server.Anonymous();
        var id = await CreateUserAsync(admin, "kid@example.com");

        // no password: nothing signs in, and the admin's list says so
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(server, "kid@example.com", ""));
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(server, "kid@example.com", "anything-at-all"));
        var state = Assert.Single(await StatesAsync(admin));
        Assert.Equal(id, state!["userId"]!.GetValue<string>());
        Assert.False(state["passwordSet"]!.GetValue<bool>());
        Assert.Null(state["expiresDate"]);

        var link = await LinkAsync(admin, id);
        var code = CodeOf(link);
        Assert.Equal(id, link["userId"]!.GetValue<string>());
        var expires = link["expiresDate"]!.GetValue<DateTime>();
        Assert.InRange(expires, DateTime.UtcNow.AddDays(6.9), DateTime.UtcNow.AddDays(7.1));
        Assert.Equal(expires, Assert.Single(await StatesAsync(admin))!["expiresDate"]!.GetValue<DateTime>());

        // the page shows whose account it is
        using (var check = await CheckAsync(anonymous, code))
        {
            Assert.Equal(HttpStatusCode.OK, check.StatusCode);
            var info = await TestServer.JsonAsync(check);
            Assert.Equal("kid@example.com", info["email"]!.GetValue<string>());
            Assert.Equal("StripWolf Server", info["serverName"]!.GetValue<string>());
        }

        // too short: refused, the link stays usable
        using (var tooShort = await CompleteAsync(anonymous, code, "short"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, tooShort.StatusCode);
            Assert.Contains("at least", await tooShort.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }
        // the login CSRF rule
        using (var noXhr = await CompleteAsync(anonymous, code, "kids-own-password", xhr: false))
        {
            Assert.Equal(HttpStatusCode.Forbidden, noXhr.StatusCode);
        }

        string cookie;
        using (var done = await CompleteAsync(anonymous, code, "kids-own-password"))
        {
            Assert.Equal(HttpStatusCode.OK, done.StatusCode);
            Assert.Equal("no-store", done.Headers.CacheControl?.ToString());
            Assert.Equal("kid@example.com", (await TestServer.JsonAsync(done))["email"]!.GetValue<string>());
            cookie = done.Headers.GetValues("Set-Cookie").Single(h => h.StartsWith(SessionTokens.CookieName + "=", StringComparison.Ordinal)).Split(';')[0];
        }
        using (var me = new HttpRequestMessage(HttpMethod.Get, "/api/stripwolf/v1/users/me"))
        {
            me.Headers.Add("Cookie", cookie);
            me.Headers.Add("X-Requested-With", "XMLHttpRequest");
            Assert.Equal(HttpStatusCode.OK, (await anonymous.SendAsync(me, Ct)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, await SignInStatusAsync(server, "kid@example.com", "kids-own-password"));

        // once only, and the user is off the admin's list
        await AssertInvalidAsync(await CheckAsync(anonymous, code));
        await AssertInvalidAsync(await CompleteAsync(anonymous, code, "another-password"));
        Assert.Empty(await StatesAsync(admin));
    }

    [Fact]
    public async Task A_new_link_replaces_the_old_one_and_a_password_change_or_revoke_ends_it()
    {
        using var server = new TestServer();
        using var admin = await PairingTests.SignedInAdminAsync(server);
        using var anonymous = server.Anonymous();
        var id = await CreateUserAsync(admin, "reader@example.com");

        var first = CodeOf(await LinkAsync(admin, id));
        var second = CodeOf(await LinkAsync(admin, id));
        await AssertInvalidAsync(await CheckAsync(anonymous, first));
        (await CheckAsync(anonymous, second)).EnsureSuccessStatusCode();

        // the admin sets a password after all: the link ends
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/users/{id}/password", new { password = "set-by-the-admin" }, Ct)).EnsureSuccessStatusCode();
        await AssertInvalidAsync(await CheckAsync(anonymous, second));

        // revoked
        var third = CodeOf(await LinkAsync(admin, id));
        using (var revoke = await admin.DeleteAsync($"/api/stripwolf/v1/admin/users/{id}/setup-link", Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        }
        await AssertInvalidAsync(await CheckAsync(anonymous, third));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/stripwolf/v1/admin/users/{id}/setup-link", Ct)).StatusCode);

        // a link for a user with a password works too (a forgotten password); the old password ends with it
        var reset = CodeOf(await LinkAsync(admin, id));
        Assert.True((await StatesAsync(admin)).Single()!["passwordSet"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.OK, await SignInStatusAsync(server, "reader@example.com", "set-by-the-admin"));
        (await CompleteAsync(anonymous, reset, "chosen-by-the-reader")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, await SignInStatusAsync(server, "reader@example.com", "set-by-the-admin"));
        Assert.Equal(HttpStatusCode.OK, await SignInStatusAsync(server, "reader@example.com", "chosen-by-the-reader"));

        // an unknown user
        using var unknown = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/users/nobody/setup-link", new { }, Ct);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task An_expired_link_no_longer_works()
    {
        using var server = new TestServer();
        server.Settings["StripWolf:SetupLinkDays"] = "1";
        using var admin = await PairingTests.SignedInAdminAsync(server);
        using var anonymous = server.Anonymous();
        var id = await CreateUserAsync(admin, "late@example.com");
        var link = await LinkAsync(admin, id);
        Assert.InRange(link["expiresDate"]!.GetValue<DateTime>(), DateTime.UtcNow.AddHours(23.9), DateTime.UtcNow.AddHours(24.1));

        // move the stored expiry into the past, as time passing would
        await server.Services.GetRequiredService<Database>().WriteAsync(session =>
        {
            using var command = session.NewCommand("UPDATE account_setup SET expires_date = '2000-01-01T00:00:00.000Z'");
            return command.ExecuteNonQuery();
        }, Ct);
        await AssertInvalidAsync(await CheckAsync(anonymous, CodeOf(link)));
        var state = Assert.Single(await StatesAsync(admin));
        Assert.True(state!["expiresDate"]!.GetValue<DateTime>() < DateTime.UtcNow);
    }

    [Fact]
    public async Task Making_a_link_needs_an_admin_and_for_an_account_with_a_password_the_admins_own_password()
    {
        using var server = new TestServer();
        var key = await UploadServer.ClaimAndKeyAsync(server);
        using var admin = server.WithBasic(TestServer.AdminEmail, TestServer.AdminPassword);
        var withoutPassword = await CreateUserAsync(admin, "new@example.com");
        var withPassword = await CreateUserAsync(admin, "old@example.com", "old-password-1");

        // an API key cannot hand out accounts
        using (var byKey = server.WithApiKeyOnly(key))
        using (var refused = await byKey.PostAsJsonAsync($"/api/stripwolf/v1/admin/users/{withoutPassword}/setup-link", new { }, Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        // a browser session: free for a user without a password, the admin's own password for one with
        using var basic = server.WithBasic(TestServer.AdminEmail, TestServer.AdminPassword);
        using var signIn = await basic.GetAsync("/api/stripwolf/v1/users/me?remember-me=true", Ct);
        using var browser = server.Anonymous();
        browser.DefaultRequestHeaders.Add("Cookie", signIn.Headers.GetValues("Set-Cookie").Single().Split(';')[0]);
        browser.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
        (await browser.PostAsJsonAsync($"/api/stripwolf/v1/admin/users/{withoutPassword}/setup-link", new { }, Ct)).EnsureSuccessStatusCode();
        using (var missing = await browser.PostAsJsonAsync($"/api/stripwolf/v1/admin/users/{withPassword}/setup-link", new { }, Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
        }
        using var proven = new HttpRequestMessage(HttpMethod.Post, $"/api/stripwolf/v1/admin/users/{withPassword}/setup-link") { Content = JsonContent.Create(new { }) };
        proven.Headers.Add("X-Current-Password", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(TestServer.AdminPassword)));
        Assert.Equal(HttpStatusCode.OK, (await browser.SendAsync(proven, Ct)).StatusCode);

        // not an admin
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/users/{withPassword}/password", new { password = "old-password-2" }, Ct)).EnsureSuccessStatusCode();
        using var user = server.WithBasic("old@example.com", "old-password-2");
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PostAsJsonAsync($"/api/stripwolf/v1/admin/users/{withoutPassword}/setup-link", new { }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync("/api/stripwolf/v1/admin/users/setup-links", Ct)).StatusCode);
    }

    [Fact]
    public async Task Wrong_codes_count_like_failed_sign_ins_and_komga_still_needs_a_password()
    {
        using var server = new TestServer();
        using var admin = await PairingTests.SignedInAdminAsync(server);
        using var anonymous = server.Anonymous();

        await AssertInvalidAsync(await CheckAsync(anonymous, "not-a-code"));
        for (var i = 0; i < 5; i++)
        {
            await AssertInvalidAsync(await CheckAsync(anonymous, new string('A', 43)));
        }
        using (var throttled = await CheckAsync(anonymous, new string('B', 43)))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
            Assert.NotNull(throttled.Headers.RetryAfter);
        }

        // Komga's API keeps Komga's rule
        using var komga = await admin.PostAsJsonAsync("/api/v2/users", new { email = "komga@example.com", roles = Array.Empty<string>() }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, komga.StatusCode);
    }
}
