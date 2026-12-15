using System.Net;
using System.Text.Json.Nodes;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary><c>GET /api/stripwolf/v1/admin/tasks/progress</c> and the event <c>StripWolfScanProgress</c></summary>
public sealed class TaskProgressTests(ScannedServer server) : IClassFixture<ScannedServer>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Only_admins_see_the_progress()
    {
        using var anonymous = server.Anonymous();
        using (var response = await anonymous.GetAsync("/api/stripwolf/v1/admin/tasks/progress", Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        using var reader = server.Reader();
        using (var response = await reader.GetAsync("/api/stripwolf/v1/admin/tasks/progress", Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [Fact]
    public async Task Only_admins_pause_and_resume()
    {
        using var reader = server.Reader();
        foreach (var action in new[] { "pause", "resume" })
        {
            using var response = await reader.PostAsync($"/api/stripwolf/v1/admin/tasks/{action}", null, Ct);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        using var admin = server.Admin();
        var progress = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/tasks/progress", Ct));
        Assert.Null(progress["backgroundPausedSince"]);
    }

    [Fact]
    public async Task A_finished_deep_scan_reports_its_counts()
    {
        using var admin = server.Admin();
        await server.WaitForIdleAsync();
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{server.OtherLibraryId}/scan?deep=true", null, Ct)).EnsureSuccessStatusCode();
        await server.WaitForIdleAsync();

        using var response = await admin.GetAsync("/api/stripwolf/v1/admin/tasks/progress", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var body = await TestServer.JsonAsync(response);
        Assert.Equal(0, body["tasksPending"]!.GetValue<int>());
        Assert.NotNull(body["conversionsWaiting"]);
        var scans = body["scans"]!.AsArray();
        // the startup scan of "Comics" and the deep scan of "Other", both ended
        Assert.Contains(scans, scan => scan!["libraryId"]!.GetValue<string>() == server.LibraryId);
        var other = scans.Single(scan => scan!["libraryId"]!.GetValue<string>() == server.OtherLibraryId)!;
        Assert.Equal("DEEP_SCAN", other["kind"]!.GetValue<string>());
        Assert.Equal("DONE", other["phase"]!.GetValue<string>());
        Assert.False(other["running"]!.GetValue<bool>());

        var books = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books?library_id={server.OtherLibraryId}&size=500", Ct)))["totalElements"]!.GetValue<int>();
        Assert.True(books > 0);
        Assert.Equal(books, other["filesFound"]!.GetValue<int>());
        Assert.Equal(books, other["filesCompared"]!.GetValue<int>());
        // deep: every book analyzed again, nothing new
        Assert.Equal(books, other["booksTotal"]!.GetValue<int>());
        Assert.Equal(books, other["booksDone"]!.GetValue<int>());
        Assert.Equal(0, other["booksAdded"]!.GetValue<int>());
        Assert.True(other["bytesDone"]!.GetValue<long>() > 0);
        Assert.NotNull(other["endedAt"]!.GetValue<string>());
        Assert.Null(other["etaSeconds"]);
        Assert.False(other["throttled"]!.GetValue<bool>());
    }

    [Fact]
    public async Task The_event_stream_reports_a_scan_until_it_ends()
    {
        using var admin = server.Admin();
        await server.WaitForIdleAsync();
        using var response = await admin.GetAsync("/api/stripwolf/v1/events", HttpCompletionOption.ResponseHeadersRead, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(Ct));

        CoreTestFiles.WriteZip(Path.Combine(server.LibraryPath, "Alpha", "Alpha 009.cbz"), [("1.jpg", CoreTestFiles.Jpeg(300, 450))]);
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{server.LibraryId}/scan", null, Ct)).EnsureSuccessStatusCode();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        string? name = null;
        var phases = new List<string>();
        JsonNode? last = null;
        while (last is null)
        {
            var line = await reader.ReadLineAsync(cts.Token) ?? throw new EndOfStreamException();
            if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                name = line["event:".Length..];
            }
            else if (line.StartsWith("data:", StringComparison.Ordinal) && name == "StripWolfScanProgress")
            {
                var data = JsonNode.Parse(line["data:".Length..])!;
                if (data["libraryId"]!.GetValue<string>() != server.LibraryId)
                {
                    continue;
                }
                phases.Add(data["phase"]!.GetValue<string>());
                if (!data["running"]!.GetValue<bool>())
                {
                    last = data;
                }
            }
        }
        Assert.Equal("DONE", last["phase"]!.GetValue<string>());
        Assert.Equal(1, last["booksAdded"]!.GetValue<int>());
        Assert.Equal(1, last["booksTotal"]!.GetValue<int>());
        Assert.Equal(1, last["booksDone"]!.GetValue<int>());
    }
}
