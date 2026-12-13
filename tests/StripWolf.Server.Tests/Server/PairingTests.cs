using StripWolf.Server.Domain;
using StripWolf.Server.Application.Persistence;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Persistence.Repositories;

namespace StripWolf.Server.Tests.Server;

/// <summary>Connecting the app with a one-time code (docs/stripwolf-api.md, "Pairing")</summary>
public class PairingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Claims the server and signs the admin in with the password: an API key cannot make pairings</summary>
    internal static async Task<HttpClient> SignedInAdminAsync(TestServer server)
    {
        _ = await UploadServer.ClaimAndKeyAsync(server);
        return server.WithBasic(TestServer.AdminEmail, TestServer.AdminPassword);
    }

    private static async Task<JsonNode> CreateAsync(HttpClient client, object? body = null)
    {
        using var response = await client.PostAsJsonAsync("/api/stripwolf/v1/pairing", body ?? new { }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        return await TestServer.JsonAsync(response);
    }

    private static Task<HttpResponseMessage> RedeemAsync(HttpClient anonymous, string code, string? deviceName = "Pixel 9") =>
        anonymous.PostAsJsonAsync("/api/stripwolf/v1/pairing/redeem", new { code, deviceName }, Ct);

    private static async Task AssertInvalidAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
        Assert.Equal("The pairing code is invalid or has expired", body["message"]!.GetValue<string>());
        response.Dispose();
    }

    /// <summary>A request with a chosen client address and headers, below HttpClient (the test host has no real connection)</summary>
    private static async Task<(int Status, string Body, IHeaderDictionary Headers)> RawAsync(TestServer server, string method, string path, string? json,
        IPAddress? remote, Action<HttpContext>? configure = null)
    {
        var context = await server.Server.SendAsync(c =>
        {
            c.Request.Method = method;
            c.Request.Path = path;
            c.Request.Host = new HostString("comics.example.org");
            c.Connection.RemoteIpAddress = remote;
            if (json is not null)
            {
                c.Request.ContentType = "application/json";
                c.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(json));
            }
            configure?.Invoke(c);
        }, Ct);
        using var reader = new StreamReader(context.Response.Body);
        return (context.Response.StatusCode, await reader.ReadToEndAsync(Ct), context.Response.Headers);
    }

    [Fact]
    public async Task A_pairing_is_redeemed_once_for_a_working_revocable_api_key()
    {
        using var server = new TestServer();
        using var admin = await SignedInAdminAsync(server);
        using var anonymous = server.Anonymous();

        var pairing = await CreateAsync(admin, new { deviceName = "Kitchen tablet" });
        var id = pairing["id"]!.GetValue<string>();
        var code = pairing["code"]!.GetValue<string>();
        Assert.Equal(43, code.Length);
        Assert.Matches("^[23456789ABCDEFGHJKLMNPQRSTUVWXYZ]{4}-[23456789ABCDEFGHJKLMNPQRSTUVWXYZ]{4}$", pairing["shortCode"]!.GetValue<string>());
        Assert.Equal("http://localhost", pairing["baseUrl"]!.GetValue<string>());
        Assert.Equal("stripwolf://pair?url=http%3A%2F%2Flocalhost&code=" + code, pairing["uri"]!.GetValue<string>());
        Assert.Equal("http://localhost/pair.html#" + code, PairingAddress.WebLink(pairing["baseUrl"]!.GetValue<string>(), code));
        Assert.Equal("Kitchen tablet", pairing["deviceName"]!.GetValue<string>());
        var expires = pairing["expires"]!.GetValue<DateTime>();
        Assert.InRange(expires - DateTime.UtcNow, TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(5.1));
        var status = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/pairing/{id}", Ct));
        Assert.Equal("pending", status["state"]!.GetValue<string>());

        // only the redeem endpoint is anonymous
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/stripwolf/v1/pairing", new { }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/stripwolf/v1/pairing/{id}", Ct)).StatusCode);

        JsonNode result;
        using (var redeem = await RedeemAsync(anonymous, code))
        {
            Assert.Equal(HttpStatusCode.OK, redeem.StatusCode);
            Assert.Equal("no-store", redeem.Headers.CacheControl?.ToString());
            result = await TestServer.JsonAsync(redeem);
        }
        Assert.Equal("http://localhost", result["baseUrl"]!.GetValue<string>());
        Assert.Equal(TestServer.AdminEmail, result["user"]!["email"]!.GetValue<string>());
        Assert.Equal("StripWolf Server", result["serverName"]!.GetValue<string>());
        Assert.False(string.IsNullOrEmpty(result["serverVersion"]!.GetValue<string>()));
        var apiKey = result["apiKey"]!.GetValue<string>();
        Assert.Matches("^[0-9a-f]{64}$", apiKey);

        // the key works like any API key and is listed with its comment
        using var app = server.WithApiKey(apiKey);
        Assert.Equal(TestServer.AdminEmail, (await TestServer.JsonAsync(await app.GetAsync("/api/stripwolf/v1/users/me", Ct)))["email"]!.GetValue<string>());
        status = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/pairing/{id}", Ct));
        Assert.Equal("connected", status["state"]!.GetValue<string>());
        Assert.Equal("Pixel 9", status["deviceName"]!.GetValue<string>());
        var keyId = status["apiKeyId"]!.GetValue<string>();
        var keys = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/users/me/api-keys", Ct))).AsArray();
        var listed = keys.Single(key => key!["id"]!.GetValue<string>() == keyId)!;
        Assert.Equal("StripWolf on Pixel 9", listed["comment"]!.GetValue<string>());
        Assert.Equal("******", listed["key"]!.GetValue<string>());
        // the request above used it (recorded in the background)
        for (var i = 0; i < 40 && listed["lastUsedDate"] is null; i++)
        {
            await Task.Delay(50, Ct);
            listed = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/users/me/api-keys", Ct))).AsArray().Single(key => key!["id"]!.GetValue<string>() == keyId)!;
        }
        Assert.NotNull(listed["lastUsedDate"]);

        // used: the same answer as an unknown code
        await AssertInvalidAsync(await RedeemAsync(anonymous, code));
        await AssertInvalidAsync(await RedeemAsync(anonymous, PairingCodes.NewLongCode()));
        await AssertInvalidAsync(await RedeemAsync(anonymous, "not a code"));

        // revoked: the key stops working
        (await admin.DeleteAsync($"/api/stripwolf/v1/users/me/api-keys/{keyId}", Ct)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.GetAsync("/api/stripwolf/v1/users/me", Ct)).StatusCode);
    }

    [Fact]
    public async Task The_short_code_works_as_typed_and_device_names_are_cleaned_and_unique()
    {
        using var server = new TestServer();
        using var admin = await SignedInAdminAsync(server);
        using var anonymous = server.Anonymous();

        var first = await CreateAsync(admin);
        var typed = " " + first["shortCode"]!.GetValue<string>().ToLowerInvariant().Replace("-", " - ", StringComparison.Ordinal) + " ";
        (await RedeemAsync(anonymous, typed, "Pixel\u00009‮  phone\n" + new string('x', 100))).EnsureSuccessStatusCode();
        var second = await CreateAsync(admin, new { deviceName = "Pixel9 phone" });
        // no device name from the app: the one given when the code was made
        (await RedeemAsync(anonymous, second["code"]!.GetValue<string>(), deviceName: null)).EnsureSuccessStatusCode();
        var third = await CreateAsync(admin, new { deviceName = "Pixel9 phone" });
        (await RedeemAsync(anonymous, third["code"]!.GetValue<string>(), "Pixel9 phone")).EnsureSuccessStatusCode();

        var comments = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/users/me/api-keys", Ct))).AsArray()
            .Select(key => key!["comment"]!.GetValue<string>()).ToList();
        Assert.Contains("StripWolf on Pixel9 phone " + new string('x', 27), comments);
        Assert.Contains("StripWolf on Pixel9 phone", comments);
        Assert.Contains("StripWolf on Pixel9 phone (2)", comments);
    }

    [Fact]
    public async Task Expired_replaced_and_invalidated_pairings_answer_like_unknown_ones()
    {
        using var server = new TestServer();
        using var admin = await SignedInAdminAsync(server);
        using var anonymous = server.Anonymous();

        // expired
        var repository = server.Services.GetRequiredService<IPairingRepository>();
        var codes = server.Services.GetRequiredService<PairingCodes>();
        var userId = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/users/me", Ct)))["id"]!.GetValue<string>();
        var expiredCode = PairingCodes.NewLongCode();
        var expiredId = await repository.CreateAsync(userId, codes.Hash(expiredCode, false), codes.Hash(PairingCodes.NewShortCode(), true), null,
            "http://localhost", DateTime.UtcNow.AddSeconds(-1), PairingEndpointsLimit, Ct);
        await AssertInvalidAsync(await RedeemAsync(anonymous, expiredCode));
        Assert.Equal("expired", (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/pairing/{expiredId}", Ct)))["state"]!.GetValue<string>());

        // a few active per user: a fourth replaces the oldest
        var created = new List<JsonNode>();
        for (var i = 0; i < 4; i++)
        {
            created.Add(await CreateAsync(admin));
        }
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/stripwolf/v1/pairing/{created[0]["id"]}", Ct)).StatusCode);
        await AssertInvalidAsync(await RedeemAsync(anonymous, created[0]["code"]!.GetValue<string>()));
        // cancelled
        (await admin.DeleteAsync($"/api/stripwolf/v1/pairing/{created[1]["id"]}", Ct)).EnsureSuccessStatusCode();
        await AssertInvalidAsync(await RedeemAsync(anonymous, created[1]["code"]!.GetValue<string>()));

        // "log out everywhere" ends every unused pairing
        (await admin.PostAsync("/api/stripwolf/v1/users/me/logout-everywhere", null, Ct)).EnsureSuccessStatusCode();
        await AssertInvalidAsync(await RedeemAsync(anonymous, created[2]["code"]!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/stripwolf/v1/pairing/{created[3]["id"]}", Ct)).StatusCode);

        // so does a password change
        var afterLogout = await CreateAsync(admin);
        (await admin.PatchAsJsonAsync("/api/stripwolf/v1/users/me/password", new { password = "another-password-2" }, Ct)).EnsureSuccessStatusCode();
        await AssertInvalidAsync(await RedeemAsync(anonymous, afterLogout["code"]!.GetValue<string>()));
        admin.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(TestServer.AdminEmail + ":another-password-2")));

        // another user cannot see or cancel someone's pairing (404, as if it did not exist)
        _ = await DocumentTests.UserAsync(server, admin, "reader@example.com", ["PAGE_STREAMING"], null);
        using var reader = server.WithBasic("reader@example.com", "user-password-1");
        var own = await CreateAsync(admin);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/stripwolf/v1/pairing/{own["id"]}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.DeleteAsync($"/api/stripwolf/v1/pairing/{own["id"]}", Ct)).StatusCode);
        // a reader pairs their own account, not the admin's
        var readerPairing = await CreateAsync(reader);
        using var redeemed = await RedeemAsync(anonymous, readerPairing["code"]!.GetValue<string>());
        Assert.Equal("reader@example.com", (await TestServer.JsonAsync(redeemed))["user"]!["email"]!.GetValue<string>());
    }

    private const int PairingEndpointsLimit = 3;

    [Fact]
    public async Task Redeeming_is_rate_limited_per_address_and_short_codes_server_wide()
    {
        using var server = new TestServer();
        using var admin = await SignedInAdminAsync(server);
        var attacker = IPAddress.Parse("198.51.100.7");
        var other = IPAddress.Parse("198.51.100.8");
        var valid = await CreateAsync(admin);

        // like failed logins: five free attempts, then an exponential delay (429 with Retry-After, the code is not even checked)
        for (var i = 0; i < 6; i++)
        {
            var wrong = await RawAsync(server, "POST", "/api/stripwolf/v1/pairing/redeem", $$"""{"code":"{{PairingCodes.NewLongCode()}}"}""", attacker);
            Assert.Equal(400, wrong.Status);
        }
        var blocked = await RawAsync(server, "POST", "/api/stripwolf/v1/pairing/redeem", $$"""{"code":"{{valid["code"]}}"}""", attacker);
        Assert.Equal(429, blocked.Status);
        Assert.True(int.Parse(blocked.Headers.RetryAfter.ToString(), System.Globalization.CultureInfo.InvariantCulture) >= 1);
        // another address is not affected
        var fine = await RawAsync(server, "POST", "/api/stripwolf/v1/pairing/redeem", $$"""{"code":"{{valid["code"]}}","deviceName":"Phone"}""", other);
        Assert.Equal(200, fine.Status);

        // JSON only
        var form = await RawAsync(server, "POST", "/api/stripwolf/v1/pairing/redeem", null, IPAddress.Parse("198.51.100.9"), c =>
        {
            c.Request.ContentType = "application/x-www-form-urlencoded";
            c.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("code=x"));
        });
        Assert.Equal(415, form.Status);

        // wrong short codes from many addresses: after 20 in ten minutes, short codes are refused server-wide; the QR code still works
        var shortPairing = await CreateAsync(admin);
        var longPairing = await CreateAsync(admin);
        for (var i = 0; i < ShortCodeGuard.MaxFailures; i++)
        {
            var wrong = await RawAsync(server, "POST", "/api/stripwolf/v1/pairing/redeem", $$"""{"code":"{{PairingCodes.NewShortCode()}}"}""",
                IPAddress.Parse($"203.0.113.{i + 1}"));
            Assert.Equal(400, wrong.Status);
        }
        var refused = await RawAsync(server, "POST", "/api/stripwolf/v1/pairing/redeem", $$"""{"code":"{{shortPairing["shortCode"]}}"}""", IPAddress.Parse("192.0.2.1"));
        Assert.Equal(429, refused.Status);
        Assert.InRange(int.Parse(refused.Headers.RetryAfter.ToString(), System.Globalization.CultureInfo.InvariantCulture), 1, 600);
        var qr = await RawAsync(server, "POST", "/api/stripwolf/v1/pairing/redeem", $$"""{"code":"{{longPairing["code"]}}"}""", IPAddress.Parse("192.0.2.2"));
        Assert.Equal(200, qr.Status);
    }

    [Fact]
    public void The_short_code_guard_opens_again_after_its_window()
    {
        var clock = new ManualClock();
        var guard = new ShortCodeGuard(clock);
        for (var i = 0; i < ShortCodeGuard.MaxFailures - 1; i++)
        {
            guard.Failure();
            clock.Advance(TimeSpan.FromSeconds(1));
        }
        Assert.Null(guard.RetryAfter());
        guard.Failure();
        Assert.NotNull(guard.RetryAfter());
        clock.Advance(ShortCodeGuard.Window - TimeSpan.FromSeconds(ShortCodeGuard.MaxFailures - 1));
        Assert.Null(guard.RetryAfter()); // the first failure left the window
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 10, 8, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    [Theory]
    [InlineData("ftp://comics.example.org")]
    [InlineData("comics.example.org")]
    [InlineData("https://user:secret@comics.example.org")]
    [InlineData("https://comics.example.org/?a=1")]
    [InlineData("https://comics.example.org/#top")]
    [InlineData("javascript:alert(1)")]
    public async Task Invalid_base_urls_are_refused(string baseUrl)
    {
        using var server = new TestServer();
        using var admin = await SignedInAdminAsync(server);
        using var response = await admin.PostAsJsonAsync("/api/stripwolf/v1/pairing", new { baseUrl }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/stripwolf/v1/pairing", new { baseUrl = "https://x.org/" + new string('a', 600) }, Ct)).StatusCode);
    }

    [Fact]
    public async Task The_base_url_comes_from_the_request_then_public_url_then_the_origin()
    {
        using var server = new TestServer();
        server.Settings["StripWolf:PublicUrl"] = "https://comics.example.org/sw/";
        using var admin = await SignedInAdminAsync(server);

        var byDefault = await CreateAsync(admin);
        Assert.Equal("https://comics.example.org/sw", byDefault["baseUrl"]!.GetValue<string>());
        Assert.StartsWith("stripwolf://pair?url=https%3A%2F%2Fcomics.example.org%2Fsw&code=", byDefault["uri"]!.GetValue<string>(), StringComparison.Ordinal);
        var overridden = await CreateAsync(admin, new { baseUrl = " http://192.168.1.20:25600/ " });
        Assert.Equal("http://192.168.1.20:25600", overridden["baseUrl"]!.GetValue<string>());
        // the redeemed pairing returns the address it was made with
        using (var anonymous = server.Anonymous())
        using (var redeem = await RedeemAsync(anonymous, overridden["code"]!.GetValue<string>()))
        {
            Assert.Equal("http://192.168.1.20:25600", (await TestServer.JsonAsync(redeem))["baseUrl"]!.GetValue<string>());
        }
        var capabilities = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/capabilities", Ct));
        Assert.Equal("https://comics.example.org/sw", capabilities["publicUrl"]!.GetValue<string>());
        Assert.Contains("pairing", capabilities["features"]!.AsArray().Select(feature => feature!.GetValue<string>()));
    }

    [Theory]
    [InlineData(true, "127.0.0.1", "https://comics.example.org")]
    [InlineData(true, "203.0.113.5", "http://comics.example.org")]
    [InlineData(false, "127.0.0.1", "http://comics.example.org")]
    public async Task Without_public_url_the_origin_follows_trusted_forwarded_headers(bool forwarded, string remote, string expected)
    {
        using var server = new TestServer();
        server.Settings["StripWolf:ForwardedHeaders:Enabled"] = forwarded ? "true" : "false";
        var key = await UploadServer.ClaimAndKeyAsync(server);
        var basic = "Basic " + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(TestServer.AdminEmail + ":" + TestServer.AdminPassword));
        var result = await RawAsync(server, "POST", "/api/stripwolf/v1/pairing", "{}", IPAddress.Parse(remote), c =>
        {
            c.Request.Headers.Authorization = basic;
            c.Request.Headers["X-Forwarded-Proto"] = "https";
            c.Request.Headers["X-Forwarded-For"] = "192.0.2.44";
        });
        Assert.Equal(201, result.Status);
        Assert.Equal(expected, JsonNode.Parse(result.Body)!["baseUrl"]!.GetValue<string>());
        var capabilities = await RawAsync(server, "GET", "/api/stripwolf/v1/capabilities", null, IPAddress.Parse(remote), c => c.Request.Headers["X-API-Key"] = key);
        Assert.Null(JsonNode.Parse(capabilities.Body)!["publicUrl"]);
    }

    [Theory]
    [InlineData("https://comics.example.org", new string[0])]
    [InlineData("http://comics.example.org", new[] { PairingWarnings.PlainHttp })]
    [InlineData("http://localhost:25600", new[] { PairingWarnings.Localhost, PairingWarnings.PlainHttp })]
    [InlineData("https://127.0.0.1", new[] { PairingWarnings.Localhost })]
    [InlineData("https://[::1]:8443", new[] { PairingWarnings.Localhost })]
    [InlineData("https://192.168.1.20", new[] { PairingWarnings.PrivateNetwork })]
    [InlineData("https://10.1.2.3", new[] { PairingWarnings.PrivateNetwork })]
    [InlineData("https://172.20.0.1", new[] { PairingWarnings.PrivateNetwork })]
    [InlineData("https://100.101.102.103", new[] { PairingWarnings.PrivateNetwork })]
    [InlineData("https://nas.local", new[] { PairingWarnings.PrivateNetwork })]
    [InlineData("https://[fd12:3456::1]", new[] { PairingWarnings.PrivateNetwork })]
    [InlineData("https://172.32.0.1", new string[0])]
    public void Addresses_get_warnings(string url, string[] expected) => Assert.Equal(expected, PairingAddress.Warnings(url));
}
