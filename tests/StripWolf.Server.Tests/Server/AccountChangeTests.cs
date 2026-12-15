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

        using var withKey = server.WithApiKey(key);
        using (var refused = await withKey.SendAsync(new HttpRequestMessage(new HttpMethod(method), path) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") }, Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            Assert.Contains("API key", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }
        // the password still works
        using var allowed = await basic.SendAsync(new HttpRequestMessage(new HttpMethod(method), path) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") }, Ct);
        Assert.True(allowed.IsSuccessStatusCode, $"{method} {path}: {allowed.StatusCode}");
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
