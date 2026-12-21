using System.Net;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// <c>GET /api/stripwolf/v1/admin/server/database</c> and <c>POST server/database/cleanup</c>: the database file and "Clean up now"
/// (docs/stripwolf-api.md, "Database cleanup")
/// </summary>
public class DatabaseCleanupTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_admin_cleans_up_the_database_at_once()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        await server.WaitForIdleAsync();

        using (var response = await admin.GetAsync("/api/stripwolf/v1/admin/server/database", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            var status = await TestServer.JsonAsync(response);
            Assert.True(status["databaseBytes"]!.GetValue<long>() > 0);
            Assert.True(status["freeBytes"]!.GetValue<long>() >= 0);
            Assert.False(status["queued"]!.GetValue<bool>());
            Assert.Null(status["lastRun"]);
        }

        using (var started = await admin.PostAsync("/api/stripwolf/v1/admin/server/database/cleanup", null, Ct))
        {
            Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        }
        // the quick lane runs it at once
        var deadline = DateTime.UtcNow.AddSeconds(30);
        System.Text.Json.Nodes.JsonNode? run = null;
        while (run is null && DateTime.UtcNow < deadline)
        {
            var status = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/server/database", Ct));
            run = status["queued"]!.GetValue<bool>() || status["running"]!.GetValue<bool>() ? null : status["lastRun"];
            if (run is null)
            {
                await Task.Delay(100, Ct);
            }
            else
            {
                Assert.NotNull(status["lastCleanup"]);
            }
        }
        Assert.NotNull(run);
        Assert.True(run["manual"]!.GetValue<bool>());
        Assert.Null(run["error"]);
        Assert.NotNull(run["compaction"]);
    }

    [Fact]
    public async Task Only_admins_may_clean_up()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var readerKey = await DocumentTests.UserAsync(server, admin, "reader@example.com", ["PAGE_STREAMING"], null);
        using var reader = server.WithApiKey(readerKey);
        using var anonymous = server.Anonymous();

        foreach (var client in new[] { reader, anonymous })
        {
            using var look = await client.GetAsync("/api/stripwolf/v1/admin/server/database", Ct);
            Assert.True(look.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized, look.StatusCode.ToString());
            using var clean = await client.PostAsync("/api/stripwolf/v1/admin/server/database/cleanup", null, Ct);
            Assert.True(clean.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized, clean.StatusCode.ToString());
        }
    }
}
