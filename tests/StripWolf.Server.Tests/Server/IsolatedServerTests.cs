using System.Net;
using System.Text;

namespace StripWolf.Server.Tests.Server;

/// <summary>Tests that change global state (claim, throttling, passwords, files on disk) and get a server of their own</summary>
public class IsolatedServerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private static async Task<HttpResponseMessage> ClaimAsync(TestServer server, string email, string password)
    {
        using var client = server.Anonymous();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/stripwolf/v1/claim");
        request.Headers.Add("X-Komga-Email", email);
        request.Headers.Add("X-Komga-Password", password);
        return await client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task Server_can_be_claimed_only_once()
    {
        using var server = new TestServer();
        using var anonymous = server.Anonymous();
        Assert.False((await TestServer.JsonAsync(await anonymous.GetAsync("/api/stripwolf/v1/claim", Ct)))["isClaimed"]!.GetValue<bool>());

        using (var invalid = await ClaimAsync(server, "not-an-email", "admin-password-1"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
        using (var weak = await ClaimAsync(server, TestServer.AdminEmail, "short"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);
        }

        var user = await TestServer.JsonAsync(await ClaimAsync(server, TestServer.AdminEmail, TestServer.AdminPassword));
        var roles = user["roles"]!.AsArray().Select(role => role!.GetValue<string>()).ToList();
        Assert.Contains("ADMIN", roles);
        Assert.Contains("FILE_DOWNLOAD", roles);
        Assert.Contains("PAGE_STREAMING", roles);
        Assert.Contains("UPLOAD", roles);
        Assert.Contains("BOOK_REPLACE", roles);

        using var again = await ClaimAsync(server, "attacker@example.com", "attacker-password");
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.True((await TestServer.JsonAsync(await anonymous.GetAsync("/api/stripwolf/v1/claim", Ct)))["isClaimed"]!.GetValue<bool>());

        // The password is stored hashed only
        var database = await File.ReadAllBytesAsync(Directory.GetFiles(server.DataPath, "*.db").Single(), Ct);
        Assert.DoesNotContain(TestServer.AdminPassword, Encoding.UTF8.GetString(database));
    }

    [Fact]
    public async Task Repeated_wrong_passwords_are_throttled()
    {
        using var server = new TestServer();
        (await ClaimAsync(server, TestServer.AdminEmail, TestServer.AdminPassword)).EnsureSuccessStatusCode();

        using var wrong = server.WithBasic(TestServer.AdminEmail, "wrong-password");
        HttpStatusCode last = HttpStatusCode.OK;
        HttpResponseMessage? throttled = null;
        for (var attempt = 0; attempt < 10 && throttled is null; attempt++)
        {
            var response = await wrong.GetAsync("/api/stripwolf/v1/libraries", Ct);
            last = response.StatusCode;
            if (last == HttpStatusCode.TooManyRequests)
            {
                throttled = response;
            }
            else
            {
                Assert.Equal(HttpStatusCode.Unauthorized, last);
                response.Dispose();
            }
        }
        Assert.NotNull(throttled);
        Assert.True(throttled.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        throttled.Dispose();

        // Even the right password is not checked while blocked
        using var right = server.WithBasic(TestServer.AdminEmail, TestServer.AdminPassword);
        using var blocked = await right.GetAsync("/api/stripwolf/v1/libraries", Ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
    }

    [Fact]
    public async Task Password_change_and_logout_everywhere_end_sessions()
    {
        using var server = new TestServer();
        (await ClaimAsync(server, TestServer.AdminEmail, TestServer.AdminPassword)).EnsureSuccessStatusCode();

        async Task<HttpClient> SignInAsync(string password)
        {
            using var basic = server.WithBasic(TestServer.AdminEmail, password);
            using var response = await basic.GetAsync("/api/stripwolf/v1/users/me?remember-me=true", Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var client = server.Anonymous();
            client.DefaultRequestHeaders.Add("Cookie", response.Headers.GetValues("Set-Cookie").Single().Split(';')[0]);
            client.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
            return client;
        }

        using var first = await SignInAsync(TestServer.AdminPassword);
        using var second = await SignInAsync(TestServer.AdminPassword);

        // A browser session must prove the password again: without it, or with a wrong one, nothing changes (in both APIs)
        static HttpRequestMessage Change(string path, string? current)
        {
            var request = new HttpRequestMessage(HttpMethod.Patch, path) { Content = Json("""{"password":"new-password-1"}""") };
            if (current is not null)
            {
                request.Headers.Add("X-Current-Password", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(current)));
            }
            return request;
        }
        var me = (await TestServer.JsonAsync(await first.GetAsync("/api/stripwolf/v1/users/me", Ct)))["id"]!.GetValue<string>();
        foreach (var path in new[] { "/api/stripwolf/v1/users/me/password", "/api/v2/users/me/password", $"/api/v2/users/{me}/password", $"/api/stripwolf/v1/admin/users/{me}/password" })
        {
            using var missing = await first.SendAsync(Change(path, null), Ct);
            Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
            Assert.Contains("current password", await missing.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var wrong = await first.SendAsync(Change("/api/stripwolf/v1/users/me/password", "not-the-password"), Ct);
            Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        }
        using (var still = await second.GetAsync("/api/stripwolf/v1/users/me", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, still.StatusCode);
        }
        // wrong attempts count like failed sign-ins: after six the session is told to wait
        using (var throttled = await first.SendAsync(Change("/api/stripwolf/v1/users/me/password", "not-the-password"), Ct))
        {
            Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
        }
        Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<LoginThrottle>(server.Services).Success(LoginThrottle.AddressKey(null), TestServer.AdminEmail);

        // A password change through the first session keeps it (new cookie) and ends the second
        using var change = await first.SendAsync(Change("/api/stripwolf/v1/users/me/password", TestServer.AdminPassword), Ct);
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
        var renewed = change.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        using (var secondAfter = await second.GetAsync("/api/stripwolf/v1/users/me", Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, secondAfter.StatusCode);
        }
        using (var oldBasic = server.WithBasic(TestServer.AdminEmail, TestServer.AdminPassword))
        using (var oldPassword = await oldBasic.GetAsync("/api/stripwolf/v1/users/me", Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, oldPassword.StatusCode);
        }
        using var current = server.Anonymous();
        current.DefaultRequestHeaders.Add("Cookie", renewed);
        current.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
        using (var ok = await current.GetAsync("/api/stripwolf/v1/users/me", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        using var third = await SignInAsync("new-password-1");
        using (var everywhere = await current.PostAsync("/api/stripwolf/v1/users/me/logout-everywhere", null, Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, everywhere.StatusCode);
        }
        using var thirdAfter = await third.GetAsync("/api/stripwolf/v1/users/me", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, thirdAfter.StatusCode);
        using var currentAfter = await current.GetAsync("/api/stripwolf/v1/users/me", Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, currentAfter.StatusCode);
    }

    [Fact]
    public async Task Rescans_follow_the_files_and_a_missing_root_deletes_nothing()
    {
        using var server = new TestServer();
        TestComics.WriteLibrary(server.LibraryPath);
        (await ClaimAsync(server, TestServer.AdminEmail, TestServer.AdminPassword)).EnsureSuccessStatusCode();
        using var admin = server.WithBasic(TestServer.AdminEmail, TestServer.AdminPassword);
        var libraryId = (await TestServer.JsonAsync(await admin.PostAsync("/api/stripwolf/v1/admin/libraries",
            Json(System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { ["name"] = "Comics", ["root"] = server.LibraryPath })), Ct)))["id"]!.GetValue<string>();
        await server.WaitForIdleAsync();

        // Komga's GET /api/stripwolf/v1/books has no deleted filter; the search body has
        async Task<int> CountAsync(string path)
        {
            var body = path.EndsWith("deleted=true", StringComparison.Ordinal) ? """{"condition":{"deleted":{"operator":"isTrue"}}}"""
                : path.EndsWith("deleted=false", StringComparison.Ordinal) ? """{"condition":{"deleted":{"operator":"isFalse"}}}""" : "{}";
            return (await TestServer.JsonAsync(await admin.PostAsync("/api/stripwolf/v1/books/list", Json(body), Ct)))["totalElements"]!.GetValue<int>();
        }
        Assert.Equal(4, await CountAsync("/api/stripwolf/v1/books"));

        // A new book and a removed book
        File.Copy(Path.Combine(server.LibraryPath, "Alpha", "Alpha 002.cbz"), Path.Combine(server.LibraryPath, "Alpha", "Alpha 003.cbz"));
        File.Delete(Path.Combine(server.LibraryPath, "Lonely.cbz"));
        using (var scan = await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct))
        {
            Assert.Equal(HttpStatusCode.Accepted, scan.StatusCode);
        }
        await server.WaitForIdleAsync();
        Assert.Equal(4, await CountAsync("/api/stripwolf/v1/books?deleted=false"));
        Assert.Equal(1, await CountAsync("/api/stripwolf/v1/books?deleted=true"));

        using (var empty = await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/empty-trash", null, Ct))
        {
            Assert.Equal(HttpStatusCode.Accepted, empty.StatusCode);
        }
        await server.WaitForIdleAsync();
        Assert.Equal(0, await CountAsync("/api/stripwolf/v1/books?deleted=true"));

        // The root disappears (unmounted share): the library is unavailable, nothing is deleted
        var moved = server.LibraryPath + "-away";
        Directory.Move(server.LibraryPath, moved);
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct)).Dispose();
        await server.WaitForIdleAsync();
        var library = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/libraries/{libraryId}", Ct));
        Assert.True(library["unavailable"]!.GetValue<bool>());
        Assert.Equal(4, await CountAsync("/api/stripwolf/v1/books?deleted=false"));

        Directory.Move(moved, server.LibraryPath);
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan?deep=true", null, Ct)).Dispose();
        await server.WaitForIdleAsync();
        library = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/libraries/{libraryId}", Ct));
        Assert.False(library["unavailable"]!.GetValue<bool>());
        Assert.Equal(4, await CountAsync("/api/stripwolf/v1/books?deleted=false"));
    }

    [Fact]
    public async Task A_series_emptied_by_moves_goes_away_while_a_vanished_series_waits_in_the_trash()
    {
        using var server = new TestServer();
        TestComics.WriteLibrary(server.LibraryPath);
        (await ClaimAsync(server, TestServer.AdminEmail, TestServer.AdminPassword)).EnsureSuccessStatusCode();
        using var admin = server.WithBasic(TestServer.AdminEmail, TestServer.AdminPassword);
        var libraryId = (await TestServer.JsonAsync(await admin.PostAsync("/api/stripwolf/v1/admin/libraries",
            Json(System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { ["name"] = "Comics", ["root"] = server.LibraryPath })), Ct)))["id"]!.GetValue<string>();
        await server.WaitForIdleAsync();

        async Task<Dictionary<string, string>> SeriesAsync(string deleted)
        {
            var page = await TestServer.JsonAsync(await admin.PostAsync("/api/stripwolf/v1/series/list?size=50",
                Json("""{"condition":{"deleted":{"operator":"OP"}}}""".Replace("OP", deleted, StringComparison.Ordinal)), Ct));
            return page["content"]!.AsArray().ToDictionary(series => series!["name"]!.GetValue<string>(), series => series!["id"]!.GetValue<string>());
        }
        var before = await SeriesAsync("isFalse");
        var lonelySeries = before["Lonely"];
        var lonelyBook = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series/{lonelySeries}/books", Ct)))["content"]![0]!["id"]!.GetValue<string>();

        // the one-shot moves into a series folder, and a whole series folder disappears
        File.Move(Path.Combine(server.LibraryPath, "Lonely.cbz"), Path.Combine(server.LibraryPath, "Beta", "Lonely.cbz"));
        Directory.Delete(Path.Combine(server.LibraryPath, "Alpha"), recursive: true);
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct)).Dispose();
        await server.WaitForIdleAsync();

        // the book kept its id and joined Beta; its old series held nothing anymore and is gone, not waiting in the trash
        var book = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{lonelyBook}", Ct));
        Assert.Equal(before["Beta"], book["seriesId"]!.GetValue<string>());
        using (var gone = await admin.GetAsync($"/api/stripwolf/v1/series/{lonelySeries}", Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        }
        Assert.Equal(["Beta"], (await SeriesAsync("isFalse")).Keys);
        // Alpha's books are in the trash: the series stays there until the trash is emptied
        Assert.Equal(["Alpha"], (await SeriesAsync("isTrue")).Keys);
    }

    [Fact]
    public async Task Configured_library_roots_are_enforced()
    {
        using var server = new RestrictedRootsServer();
        (await ClaimAsync(server, TestServer.AdminEmail, TestServer.AdminPassword)).EnsureSuccessStatusCode();
        using var admin = server.WithBasic(TestServer.AdminEmail, TestServer.AdminPassword);
        using (var outside = await admin.PostAsync("/api/stripwolf/v1/admin/libraries",
            Json(System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { ["name"] = "Outside", ["root"] = server.OtherLibraryPath })), Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, outside.StatusCode);
        }
        using var inside = await admin.PostAsync("/api/stripwolf/v1/admin/libraries",
            Json(System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { ["name"] = "Inside", ["root"] = server.LibraryPath })), Ct);
        Assert.Equal(HttpStatusCode.OK, inside.StatusCode);
    }

    private sealed class RestrictedRootsServer : TestServer
    {
        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("StripWolf:LibraryRoots:0", LibraryPath);
        }
    }
}
