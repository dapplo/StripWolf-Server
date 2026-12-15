using System.Net;
using System.Net.Http.Json;

namespace StripWolf.Server.Tests.Server;

/// <summary>A lost admin password (docs/api-auth.md): only with the container setting, only with the code of that start, once</summary>
public class AdminPasswordResetTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Without_the_setting_nothing_can_be_reset()
    {
        using var server = new TestServer();
        await UploadServer.ClaimAndKeyAsync(server);
        using var anonymous = server.Anonymous();
        Assert.False((await TestServer.JsonAsync(await anonymous.GetAsync("/api/stripwolf/v1/password-reset", Ct)))["available"]!.GetValue<bool>());
        using var refused = await anonymous.PostAsJsonAsync("/api/stripwolf/v1/password-reset", new { code = "ABCD-EFGH-JKMN", password = "another-password-1" }, Ct);
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.False(File.Exists(Path.Combine(server.DataPath, AdminPasswordReset.CodeFileName)));
    }

    [Fact]
    public async Task The_code_of_the_start_sets_a_new_admin_password_once()
    {
        using var server = new TestServer();
        server.Settings["StripWolf:AdminEmail"] = TestServer.AdminEmail;
        server.Settings["StripWolf:AdminPassword"] = TestServer.AdminPassword;
        server.Settings["StripWolf:ResetAdminPassword"] = "true";
        using var anonymous = server.Anonymous();
        Assert.True((await TestServer.JsonAsync(await anonymous.GetAsync("/api/stripwolf/v1/password-reset", Ct)))["available"]!.GetValue<bool>());

        var file = Path.Combine(server.DataPath, AdminPasswordReset.CodeFileName);
        var lines = await File.ReadAllLinesAsync(file, Ct);
        var code = lines[0];
        Assert.Matches("^[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}$", code);
        Assert.Contains(lines, line => line.Trim() == TestServer.AdminEmail);

        // a session of the admin from before the reset
        using var basic = server.WithBasic(TestServer.AdminEmail, TestServer.AdminPassword);
        using var signIn = await basic.GetAsync("/api/stripwolf/v1/users/me?remember-me=true", Ct);
        using var session = server.Anonymous();
        session.DefaultRequestHeaders.Add("Cookie", signIn.Headers.GetValues("Set-Cookie").Single().Split(';')[0]);

        using (var wrong = await anonymous.PostAsJsonAsync("/api/stripwolf/v1/password-reset", new { code = "AAAA-AAAA-AAAA", password = "another-password-1" }, Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        }
        using (var weak = await anonymous.PostAsJsonAsync("/api/stripwolf/v1/password-reset", new { code, password = "short" }, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
        }
        using (var notAdmin = await anonymous.PostAsJsonAsync("/api/stripwolf/v1/password-reset", new { code, password = "another-password-1", email = "nobody@example.com" }, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, notAdmin.StatusCode);
        }
        Assert.True(File.Exists(file));

        // typed without dashes and in lower case, no email: there is one admin
        var done = await TestServer.JsonAsync(await anonymous.PostAsJsonAsync("/api/stripwolf/v1/password-reset",
            new { code = code.Replace("-", "", StringComparison.Ordinal).ToLowerInvariant(), password = "another-password-1" }, Ct));
        Assert.Equal(TestServer.AdminEmail, done["email"]!.GetValue<string>());
        Assert.False(File.Exists(file));

        using (var oldSession = await session.GetAsync("/api/stripwolf/v1/users/me", Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, oldSession.StatusCode);
        }
        using (var oldPassword = await basic.GetAsync("/api/stripwolf/v1/users/me", Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, oldPassword.StatusCode);
        }
        using var fresh = server.WithBasic(TestServer.AdminEmail, "another-password-1");
        Assert.Equal(HttpStatusCode.OK, (await fresh.GetAsync("/api/stripwolf/v1/users/me", Ct)).StatusCode);

        // used: not again until the next start
        Assert.False((await TestServer.JsonAsync(await anonymous.GetAsync("/api/stripwolf/v1/password-reset", Ct)))["available"]!.GetValue<bool>());
        using var again = await anonymous.PostAsJsonAsync("/api/stripwolf/v1/password-reset", new { code, password = "third-password-12" }, Ct);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }
}
