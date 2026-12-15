using System.Net;
using System.Net.Http.Json;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// An API key cannot take the account over (docs/api-auth.md, "What an API key cannot do"): password changes, new API keys and
/// pairing codes need the password or a browser session, in both APIs; everything else still works with the key.
/// </summary>
public class AccountChangeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string, string, string> Refused => new()
    {
        { "PATCH", "/api/v2/users/me/password", """{"password":"new-password-123"}""" },
        { "PATCH", "/api/stripwolf/v1/users/me/password", """{"password":"new-password-123"}""" },
        { "PATCH", "/api/v2/users/{me}/password", """{"password":"new-password-123"}""" },
        { "PATCH", "/api/stripwolf/v1/admin/users/{me}/password", """{"password":"new-password-123"}""" },
        { "POST", "/api/v2/users/me/api-keys", """{"comment":"stolen"}""" },
        { "POST", "/api/stripwolf/v1/users/me/api-keys", """{"comment":"stolen"}""" },
        { "POST", "/api/stripwolf/v1/pairing", """{}""" },
        { "POST", "/api/stripwolf/v1/pairing", """{"purpose":"browser"}""" },
        // an admin's key cannot make itself a second admin, or fetch the server secret and the password hashes in a backup
        { "POST", "/api/v2/users", """{"email":"second@example.com","password":"second-password-1","roles":["ADMIN"]}""" },
        { "POST", "/api/stripwolf/v1/admin/users", """{"email":"second@example.com","password":"second-password-1","roles":["ADMIN"]}""" },
        { "POST", "/api/stripwolf/v1/admin/backups/upload", "not a zip" },
        { "GET", "/api/stripwolf/v1/admin/backups/none.zip/download", "" },
        { "POST", "/api/stripwolf/v1/admin/backups/none.zip/restore", "" },
        { "DELETE", "/api/stripwolf/v1/admin/backups/none.zip", "" },
        { "PATCH", "/api/stripwolf/v1/admin/users/unknown", """{"roles":["ADMIN"]}""" },
        { "DELETE", "/api/v2/users/unknown", "" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task An_api_key_cannot_change_the_credentials(string method, string path, string body)
    {
        using var server = new TestServer();
        var key = await UploadServer.ClaimAndKeyAsync(server);
        using var basic = server.WithBasic(TestServer.AdminEmail, TestServer.AdminPassword);
        var me = (await TestServer.JsonAsync(await basic.GetAsync("/api/stripwolf/v1/users/me", Ct)))["id"]!.GetValue<string>();
        path = path.Replace("{me}", me, StringComparison.Ordinal);

        HttpRequestMessage Request() => new(new HttpMethod(method), path) { Content = body.Length == 0 ? null : new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
        using var withKey = server.WithApiKeyOnly(key);
        using (var refused = await withKey.SendAsync(Request(), Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Contains("API key", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }
        // the password still works (an unknown user or backup, or a file that is no backup, gets past the rule and is then refused as such)
        using var allowed = await basic.SendAsync(Request(), Ct);
        Assert.True(allowed.IsSuccessStatusCode || allowed.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest, $"{method} {path}: {allowed.StatusCode}");
    }

    [Fact]
    public async Task An_api_key_still_reads_lists_and_revokes_keys()
    {
        using var server = new TestServer();
        var key = await UploadServer.ClaimAndKeyAsync(server);
        using var withKey = server.WithApiKey(key);
        Assert.Equal(HttpStatusCode.OK, (await withKey.GetAsync("/api/stripwolf/v1/users/me", Ct)).StatusCode);
        var keys = (await TestServer.JsonAsync(await withKey.GetAsync("/api/v2/users/me/api-keys", Ct))).AsArray();
        var id = Assert.Single(keys)!["id"]!.GetValue<string>();
        // a key may still be revoked with itself (a lost phone's owner signs in elsewhere anyway)
        Assert.Equal(HttpStatusCode.NoContent, (await withKey.DeleteAsync($"/api/v2/users/me/api-keys/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await withKey.GetAsync("/api/stripwolf/v1/users/me", Ct)).StatusCode);
    }
}
