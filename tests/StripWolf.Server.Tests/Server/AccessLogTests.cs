using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using StripWolf.Server.Persistence;
using StripWolf.Server.Persistence.Repositories;

namespace StripWolf.Server.Tests.Server;

/// <summary>The access log of requests without a signed-in user (docs/access-log.md)</summary>
public class AccessLogTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now = start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly IPAddress Scanner = IPAddress.Parse("203.0.113.7");

    private static async Task<(AccessLog Log, Database Database, ManualClock Clock, StripWolfOptions Options)> NewLogAsync()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero));
        var database = await Database.OpenAsync(new DatabaseOptions { InMemoryName = "mem-" + Guid.NewGuid().ToString("N"), Clock = clock }, Ct);
        var options = new StripWolfOptions();
        var log = new AccessLog(new AccessAttemptRepository(database), options, new LoginThrottle(clock), clock, NullLogger<AccessLog>.Instance);
        return (log, database, clock, options);
    }

    private static AccessRequest Get(IPAddress? address, string path, int status = 200, string? agent = "Go-http-client/1.1") =>
        new(address, "GET", path, status, agent, false, null);

    [Fact]
    public async Task One_row_per_address_and_day_counts_requests_visits_and_paths()
    {
        var (log, database, clock, _) = await NewLogAsync();
        await using var _ = database;
        // a checker every 5 minutes for an hour, each visit two requests
        for (var i = 0; i < 12; i++)
        {
            log.Record(Get(Scanner, "/index.html"));
            log.Record(Get(Scanner, "/_framework/blazor.webassembly.js"));
            clock.Now += TimeSpan.FromMinutes(5);
            if (i == 5)
            {
                // written half way: the rest adds to the same row
                await log.FlushAsync(Ct);
            }
        }
        log.Record(new AccessRequest(Scanner, "GET", "/api/v1/libraries", 401, "curl/8", true, "admin"));

        var summary = Assert.Single(await log.SummaryAsync(7, Ct));
        Assert.Equal("203.0.113.7", summary.Address);
        Assert.Equal(AccessNetworks.Internet, summary.Network);
        Assert.Equal(25, summary.Requests);
        Assert.Equal(13, summary.Visits);
        Assert.Equal(1, summary.FailedSignIns);
        Assert.Equal(1, summary.Denied);
        Assert.Equal("admin", summary.Account);
        Assert.Equal("curl/8", summary.UserAgent);
        Assert.False(summary.SignedIn);
        Assert.Equal(1, summary.Days);
        // 13 visits over 60 minutes
        Assert.Equal(300, summary.IntervalSeconds!.Value, 0);
        Assert.Equal(12, summary.Paths.Single(path => path.Path == "/index.html").Count);
        // the client's files are one entry
        Assert.Equal(12, summary.Paths.Single(path => path.Path == "/_framework/…").Count);
        Assert.Equal(401, summary.Paths.Single(path => path.Path == "/api/v1/libraries").Status);
    }

    [Fact]
    public async Task Paths_are_bounded_cleaned_and_the_rest_counted()
    {
        var (log, database, _, _) = await NewLogAsync();
        await using var _ = database;
        for (var i = 0; i < AccessLog.MaxPaths + 5; i++)
        {
            log.Record(Get(Scanner, "/probe-" + i, 404));
        }
        log.Record(Get(Scanner, "/evil\n\tline" + new string('x', 500), 404));
        await log.FlushAsync(Ct);
        for (var i = 0; i < 3; i++)
        {
            log.Record(Get(Scanner, "/later-" + i, 404));
        }

        var summary = Assert.Single(await log.SummaryAsync(1, Ct));
        Assert.Equal(AccessLog.MaxPaths, summary.Paths.Count);
        Assert.Equal(5 + 1 + 3, summary.UnlistedRequests);
        Assert.Equal(AccessLog.MaxPaths + 6 + 3, summary.NotFound);
        Assert.All(summary.Paths, path => Assert.True(path.Path.Length <= 120 && !path.Path.Any(char.IsControl)));
    }

    [Fact]
    public async Task Signing_in_marks_the_address_and_signed_in_requests_are_not_counted()
    {
        var (log, database, _, _) = await NewLogAsync();
        await using var _ = database;
        var home = IPAddress.Parse("192.168.1.20");
        log.Record(Get(home, "/"));
        await log.FlushAsync(Ct);
        log.NoteSignedIn(home);
        log.NoteSignedIn(home);
        log.Record(Get(Scanner, "/.env", 200));

        var list = await log.SummaryAsync(1, Ct);
        var mine = list.Single(summary => summary.Address == "192.168.1.20");
        Assert.True(mine.SignedIn);
        Assert.Equal(1, mine.Requests);
        Assert.Equal(AccessNetworks.Local, mine.Network);
        Assert.False(list.Single(summary => summary.Address == "203.0.113.7").SignedIn);
        // an address that only signed in has no row
        log.NoteSignedIn(IPAddress.Parse("192.168.1.21"));
        Assert.Equal(2, (await log.SummaryAsync(1, Ct)).Count);
    }

    [Fact]
    public async Task Days_are_rows_of_their_own_and_old_ones_are_deleted()
    {
        var (log, database, clock, options) = await NewLogAsync();
        await using var _ = database;
        options.AccessLog.RetentionDays = 2;
        log.Record(Get(Scanner, "/a"));
        clock.Now += TimeSpan.FromDays(1);
        log.Record(Get(Scanner, "/b"));
        clock.Now += TimeSpan.FromDays(1);
        log.Record(Get(Scanner, "/c"));

        var all = Assert.Single(await log.SummaryAsync(30, Ct));
        Assert.Equal(3, all.Days);
        Assert.Equal(3, all.Requests);
        Assert.Equal(1, Assert.Single(await log.SummaryAsync(1, Ct)).Requests);

        Assert.Equal(1, await log.PruneAsync(Ct));
        Assert.Equal(2, Assert.Single(await log.SummaryAsync(30, Ct)).Days);

        Assert.Equal(2, await log.ClearAsync("203.0.113.7", Ct));
        Assert.Empty(await log.SummaryAsync(30, Ct));
    }

    [Fact]
    public async Task Nothing_is_noted_while_the_log_is_off()
    {
        var (log, database, _, options) = await NewLogAsync();
        await using var _ = database;
        options.AccessLog.Enabled = false;
        log.Record(Get(Scanner, "/wp-login.php"));
        log.NoteSignedIn(Scanner);
        Assert.Empty(await log.SummaryAsync(1, Ct));
    }

    [Theory]
    [InlineData("127.0.0.1", AccessNetworks.Loopback)]
    [InlineData("::1", AccessNetworks.Loopback)]
    [InlineData("172.17.0.1", AccessNetworks.Docker)]
    [InlineData("192.168.178.2", AccessNetworks.Local)]
    [InlineData("10.0.0.5", AccessNetworks.Local)]
    [InlineData("100.101.102.103", AccessNetworks.SharedSpace)]
    [InlineData("8.8.8.8", AccessNetworks.Internet)]
    [InlineData("fd00::1/64", AccessNetworks.Local)]
    [InlineData("2001:db8::/64", AccessNetworks.Internet)]
    public void Addresses_are_placed_in_their_network(string address, string network) =>
        Assert.Equal(network, AccessLog.NetworkOf(address));

    [Fact]
    public void Ipv6_addresses_count_per_64_network_and_mapped_ipv4_as_ipv4()
    {
        Assert.Equal("2001:db8:1:2::/64", AccessLog.AddressOf(IPAddress.Parse("2001:db8:1:2:aaaa:bbbb:cccc:dddd")));
        Assert.Equal("192.0.2.1", AccessLog.AddressOf(IPAddress.Parse("::ffff:192.0.2.1")));
        Assert.Equal("::1", AccessLog.AddressOf(IPAddress.IPv6Loopback));
        Assert.Equal("unknown", AccessLog.AddressOf(null));
    }

    [Fact]
    public async Task The_server_notes_strangers_and_failed_sign_ins_for_admins_only()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var readerKey = await DocumentTests.UserAsync(server, admin, "reader@example.com", ["PAGE_STREAMING"], null);
        using var reader = server.WithApiKey(readerKey);
        using (var cleared = await admin.DeleteAsync("/api/stripwolf/v1/admin/access-attempts", Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, cleared.StatusCode);
        }

        using var anonymous = server.Anonymous();
        anonymous.DefaultRequestHeaders.UserAgent.ParseAdd("Go-http-client/1.1");
        (await anonymous.GetAsync("/wp-login.php", Ct)).Dispose();
        (await anonymous.GetAsync("/api/v1/libraries", Ct)).Dispose();
        using (var wrongKey = new HttpRequestMessage(HttpMethod.Get, "/api/v1/libraries"))
        {
            wrongKey.Headers.Add("X-API-Key", "not-a-key");
            using var answer = await anonymous.SendAsync(wrongKey, Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, answer.StatusCode);
        }
        using (var wrongPassword = new HttpRequestMessage(HttpMethod.Get, "/api/v1/users/me"))
        {
            wrongPassword.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("root@example.com:guess")));
            using var answer = await anonymous.SendAsync(wrongPassword, Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, answer.StatusCode);
        }
        // a signed-in reader is not noted
        (await reader.GetAsync("/api/v1/libraries", Ct)).Dispose();

        using (var forbidden = await reader.GetAsync("/api/stripwolf/v1/admin/access-attempts", Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        }
        using var response = await admin.GetAsync("/api/stripwolf/v1/admin/access-attempts?days=1", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var list = await TestServer.JsonAsync(response);
        Assert.True(list["enabled"]!.GetValue<bool>());
        Assert.Equal(30, list["retentionDays"]!.GetValue<int>());
        var address = Assert.Single(list["addresses"]!.AsArray())!;
        Assert.Equal(4, address["requests"]!.GetValue<long>());
        Assert.Equal(2, address["failedSignIns"]!.GetValue<long>());
        // /wp-login.php too: unknown files need a sign-in like every path but the client's
        Assert.Equal(4, address["denied"]!.GetValue<long>());
        Assert.Equal("root@example.com", address["account"]!.GetValue<string>());
        Assert.Equal("Go-http-client/1.1", address["userAgent"]!.GetValue<string>());
        // the test host's requests all come from the same (unknown) address, which also signed in
        Assert.True(address["signedIn"]!.GetValue<bool>());
        var paths = address["paths"]!.AsArray().Select(path => path!["method"]!.GetValue<string>() + " " + path["path"]!.GetValue<string>()).ToList();
        Assert.Contains("GET /wp-login.php", paths);
        Assert.Contains("GET /api/v1/users/me", paths);

        using (var bad = await admin.GetAsync("/api/stripwolf/v1/admin/access-attempts?days=0", Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        }
    }

    [Fact]
    public async Task The_setting_turns_the_log_off()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using (var saved = await admin.PutAsJsonAsync("/api/stripwolf/v1/admin/settings",
            new { values = new Dictionary<string, string> { ["AccessLog:Enabled"] = "false" }, reset = Array.Empty<string>() }, Ct))
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        }
        (await admin.DeleteAsync("/api/stripwolf/v1/admin/access-attempts", Ct)).Dispose();
        using var anonymous = server.Anonymous();
        (await anonymous.GetAsync("/wp-login.php", Ct)).Dispose();

        var list = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/access-attempts", Ct));
        Assert.False(list["enabled"]!.GetValue<bool>());
        Assert.Empty(list["addresses"]!.AsArray());
    }
}
