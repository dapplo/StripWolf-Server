using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary><c>GET /api/stripwolf/v1/events</c> end to end: authentication, events after a scan, filtering by library access</summary>
public sealed class EventStreamTests(ScannedServer server) : IClassFixture<ScannedServer>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>An open event stream</summary>
    private sealed class Stream(HttpResponseMessage response, StreamReader reader) : IDisposable
    {
        public HttpResponseMessage Response { get; } = response;

        public List<(string Name, JsonNode Data)> Seen { get; } = [];

        /// <summary>The next event (comments skipped)</summary>
        public async Task<(string Name, JsonNode Data)> NextAsync(TimeSpan timeout)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            cts.CancelAfter(timeout);
            string? name = null;
            while (true)
            {
                var line = await reader.ReadLineAsync(cts.Token) ?? throw new EndOfStreamException();
                if (line.StartsWith("event:", StringComparison.Ordinal))
                {
                    name = line["event:".Length..];
                }
                else if (line.StartsWith("data:", StringComparison.Ordinal) && name is not null)
                {
                    var e = (name, JsonNode.Parse(line["data:".Length..])!);
                    Seen.Add(e);
                    return e;
                }
            }
        }

        /// <summary>Reads events until one matches</summary>
        public async Task<JsonNode> WaitForAsync(string name, Func<JsonNode, bool>? match = null)
        {
            while (true)
            {
                var (n, data) = await NextAsync(TimeSpan.FromSeconds(30));
                if (n == name && (match?.Invoke(data) ?? true))
                {
                    return data;
                }
            }
        }

        public void Dispose()
        {
            reader.Dispose();
            Response.Dispose();
        }
    }

    private static async Task<Stream> OpenAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/stripwolf/v1/events", HttpCompletionOption.ResponseHeadersRead, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        return new Stream(response, new StreamReader(await response.Content.ReadAsStreamAsync(Ct)));
    }

    [Fact]
    public async Task The_stream_requires_authentication()
    {
        using var anonymous = server.Anonymous();
        using var response = await anonymous.GetAsync("/api/stripwolf/v1/events", HttpCompletionOption.ResponseHeadersRead, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_scan_is_pushed_to_the_users_who_can_see_it()
    {
        using var adminClient = server.Admin();
        using var readerClient = server.Reader();
        using var admin = await OpenAsync(adminClient);
        using var reader = await OpenAsync(readerClient);

        // admins get the task queue status at once
        var (first, status) = await admin.NextAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("TaskQueueStatus", first);
        Assert.NotNull(status["countByType"]);

        // a new book in "Comics" (which the reader cannot see)
        CoreTestFiles.WriteZip(Path.Combine(server.LibraryPath, "Alpha", "Alpha 003.cbz"), [("1.jpg", CoreTestFiles.Jpeg(300, 450))]);
        (await adminClient.PostAsync($"/api/stripwolf/v1/libraries/{server.LibraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
        var added = await admin.WaitForAsync("BookAdded", data => data["libraryId"]!.GetValue<string>() == server.LibraryId);
        var book = await TestServer.JsonAsync(await adminClient.GetAsync($"/api/stripwolf/v1/books/{added["bookId"]!.GetValue<string>()}", Ct));
        Assert.Equal("Alpha 003", book["name"]!.GetValue<string>());
        Assert.Equal(added["seriesId"]!.GetValue<string>(), book["seriesId"]!.GetValue<string>());
        await server.WaitForIdleAsync();

        // the reader's own progress in "Other" reaches the reader; nothing about "Comics" did
        var gamma = (await TestServer.JsonAsync(await readerClient.GetAsync("/api/stripwolf/v1/books", Ct)))["content"]![0]!["id"]!.GetValue<string>();
        using (var progress = await readerClient.PatchAsJsonAsync($"/api/stripwolf/v1/books/{gamma}/read-progress", new { page = 1 }, Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, progress.StatusCode);
        }
        var own = await reader.WaitForAsync("ReadProgressChanged");
        Assert.Equal(gamma, own["bookId"]!.GetValue<string>());
        Assert.Equal(server.ReaderId, own["userId"]!.GetValue<string>());
        Assert.All(reader.Seen, e => Assert.DoesNotContain(server.LibraryId, e.Data.ToJsonString(), StringComparison.Ordinal));
        Assert.DoesNotContain(reader.Seen, e => e.Name == "TaskQueueStatus");
    }

    [Fact]
    public async Task Editing_a_user_ends_their_streams()
    {
        using var readerClient = server.Reader();
        using var reader = await OpenAsync(readerClient);
        using var adminClient = server.Admin();
        // an admin edit of the user (here: unchanged roles) expires their streams
        using (var update = await adminClient.PatchAsJsonAsync($"/api/stripwolf/v1/users/{server.ReaderId}", new { roles = new[] { "PAGE_STREAMING" } }, Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, update.StatusCode);
        }
        var expired = await reader.WaitForAsync("SessionExpired");
        Assert.Equal(server.ReaderId, expired["userId"]!.GetValue<string>());
        await Assert.ThrowsAsync<EndOfStreamException>(() => reader.NextAsync(TimeSpan.FromSeconds(10)));
    }
}

