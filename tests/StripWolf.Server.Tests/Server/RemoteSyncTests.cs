using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Application.RemoteSync;
using StripWolf.Server.Remotes;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// Syncing books from another server (docs/remote-sync.md): the sync source API of the remote (role, shared libraries, ranges), the
/// Komga client against the Komga API, and whole runs between two servers (dry run, copy, nothing twice, exclusions, the refusal of a
/// StripWolf Server added as Komga).
/// </summary>
public sealed class RemoteSyncTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string RemoteUrl = "http://remote.example";
    private const string SyncEmail = "sync@example.com";
    private const string SyncPassword = "sync-password-1";

    /// <summary>A remote with a SERVER_SYNC user (all libraries) and only "Comics" shared</summary>
    private sealed class Remote : IAsyncDisposable
    {
        public ScannedServer Server { get; } = new();
        public string SyncKey { get; private set; } = "";

        public async Task StartAsync()
        {
            await Server.InitializeAsync();
            using var admin = Server.Admin();
            await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/users", new
            {
                email = SyncEmail,
                password = SyncPassword,
                roles = new[] { "SERVER_SYNC" },
                sharedLibraries = new { all = true, libraryIds = Array.Empty<string>() },
            }, Ct));
            using var basic = Server.WithBasic(SyncEmail, SyncPassword);
            SyncKey = (await TestServer.JsonAsync(await basic.PostAsJsonAsync("/api/stripwolf/v1/users/me/api-keys", new { comment = "sync" }, Ct)))["key"]!.GetValue<string>();
        }

        public async Task ShareAsync(params string[] libraryIds)
        {
            using var admin = Server.Admin();
            await TestServer.JsonAsync(await admin.PutAsJsonAsync("/api/stripwolf/v1/remotes/settings",
                new { downloadBytesPerSecond = 0, uploadBytesPerSecond = 0, sharedLibraryIds = libraryIds }, Ct));
        }

        public HttpClient Sync() => Server.WithApiKey(SyncKey);

        public ValueTask DisposeAsync() => Server.DisposeAsync();
    }

    /// <summary>A local server whose remote requests go to <paramref name="remote"/>, with library "Local" and a write folder</summary>
    private static async Task<(TestServer Server, HttpClient Admin, string LibraryId, string WritePath)> LocalAsync(Remote remote)
    {
        var local = new TestServer { ExtraServices = services => services.AddSingleton(new RemoteTransport(remote.Server.Server.CreateHandler())) };
        using (var anonymous = local.Anonymous())
        using (var claim = new HttpRequestMessage(HttpMethod.Post, "/api/stripwolf/v1/claim"))
        {
            claim.Headers.Add("X-Komga-Email", TestServer.AdminEmail);
            claim.Headers.Add("X-Komga-Password", TestServer.AdminPassword);
            (await anonymous.SendAsync(claim, Ct)).EnsureSuccessStatusCode();
        }
        var admin = local.WithBasic(TestServer.AdminEmail, TestServer.AdminPassword);
        var writePath = Path.Combine(local.Root, "write");
        Directory.CreateDirectory(writePath);
        var library = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/libraries", new { name = "Local", root = local.LibraryPath, writePath }, Ct));
        return (local, admin, library["id"]!.GetValue<string>(), writePath);
    }

    private static async Task<JsonNode> RunAsync(HttpClient admin, string remoteId, bool dryRun = false)
    {
        var started = await TestServer.JsonAsync(await admin.PostAsJsonAsync($"/api/stripwolf/v1/remotes/{remoteId}/run", new { dryRun }, Ct));
        var runId = started["id"]!.GetValue<long>();
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            var detail = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/remotes/runs/{runId}", Ct));
            var state = detail["run"]!["state"]!.GetValue<string>();
            if (state is not "QUEUED" and not "RUNNING")
            {
                return detail;
            }
            Assert.True(DateTime.UtcNow < deadline, "the run did not end");
            await Task.Delay(100, Ct);
        }
    }

    [Fact]
    public async Task Sync_source_needs_the_role_and_offers_only_shared_libraries()
    {
        await using var remote = new Remote();
        await remote.StartAsync();

        using (var reader = remote.Server.Reader())
        using (var refused = await reader.GetAsync("/api/stripwolf/v1/sync-source", Ct))
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }
        using var sync = remote.Sync();
        Assert.Empty((await TestServer.JsonAsync(await sync.GetAsync("/api/stripwolf/v1/sync-source", Ct)))["libraries"]!.AsArray());
        Assert.Empty((await TestServer.JsonAsync(await sync.GetAsync("/api/stripwolf/v1/sync-source/books", Ct)))["content"]!.AsArray());

        await remote.ShareAsync(remote.Server.LibraryId);
        var overview = await TestServer.JsonAsync(await sync.GetAsync("/api/stripwolf/v1/sync-source", Ct));
        Assert.Equal("StripWolf", overview["server"]!.GetValue<string>());
        var library = Assert.Single(overview["libraries"]!.AsArray())!;
        Assert.Equal(remote.Server.LibraryId, library["id"]!.GetValue<string>());
        Assert.Equal(4, library["books"]!.GetValue<int>());

        var books = (await TestServer.JsonAsync(await sync.GetAsync("/api/stripwolf/v1/sync-source/books?size=3", Ct)));
        Assert.Equal(3, books["content"]!.AsArray().Count);
        var next = books["next"]!.GetValue<string>();
        var rest = await TestServer.JsonAsync(await sync.GetAsync($"/api/stripwolf/v1/sync-source/books?size=3&after={next}", Ct));
        var all = books["content"]!.AsArray().Concat(rest["content"]!.AsArray()).Select(book => book!).ToList();
        Assert.Equal(4, all.Count);
        Assert.Null(rest["next"]);
        // folder names only, never server paths
        Assert.All(all, book => Assert.DoesNotContain("/", book["folder"]!.GetValue<string>()));
        Assert.Contains(all, book => book["folder"]!.GetValue<string>() == "Alpha" && book["fileName"]!.GetValue<string>() == "Alpha 001.cbz");
        Assert.Contains(all, book => book["oneshot"]!.GetValue<bool>() && book["folder"]!.GetValue<string>() == "");

        var alpha = all.First(book => book["fileName"]!.GetValue<string>() == "Alpha 001.cbz");
        var bytes = await File.ReadAllBytesAsync(Path.Combine(remote.Server.LibraryPath, "Alpha", "Alpha 001.cbz"), Ct);
        Assert.Equal(bytes, await sync.GetByteArrayAsync($"/api/stripwolf/v1/sync-source/books/{alpha["id"]}/file", Ct));
        using (var request = new HttpRequestMessage(HttpMethod.Get, $"/api/stripwolf/v1/sync-source/books/{alpha["id"]}/file"))
        {
            request.Headers.Range = new RangeHeaderValue(100, null);
            using var partial = await sync.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
            Assert.Equal(bytes[100..], await partial.Content.ReadAsByteArrayAsync(Ct));
        }

        // a book of the library that is not shared is not there, even by id
        var gamma = (await remote.Server.BooksOfAsync((await remote.Server.SeriesAsync("Gamma"))["id"]!.GetValue<string>()))[0]!["id"]!.GetValue<string>();
        using var hidden = await sync.GetAsync($"/api/stripwolf/v1/sync-source/books/{gamma}/file", Ct);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
    }

    [Fact]
    public async Task Komga_client_reads_the_komga_api()
    {
        await using var remote = new Remote();
        await remote.StartAsync();
        using var transport = new RemoteTransport(remote.Server.Server.CreateHandler());
        var client = new RemoteServerClient(transport);
        var endpoint = new RemoteEndpoint("KOMGA", RemoteUrl, remote.Server.AdminKey);

        Assert.True(await client.IsStripWolfAsync(endpoint, Ct));
        var libraries = await client.LibrariesAsync(endpoint, Ct);
        Assert.Equal(["Comics", "Other"], libraries.Select(library => library.Name).Order());
        var comics = libraries.Single(library => library.Name == "Comics").Id;
        var books = new List<Domain.RemoteBook>();
        await foreach (var book in client.BooksAsync(endpoint, [comics], Ct))
        {
            books.Add(book);
        }
        Assert.Equal(4, books.Count);
        var alpha = books.Single(book => book.FileName == "Alpha 001.cbz");
        // an admin sees full paths in Komga, so the series folder is known
        Assert.Equal("Alpha", alpha.Folder);
        Assert.Equal(32, alpha.Hash.Length);
        var series = await client.SeriesAsync(endpoint, comics, "alp", null, Ct);
        Assert.Equal("Alpha Saga", Assert.Single(series.Content).Title);

        using var download = await client.OpenFileAsync(endpoint, alpha.Id, 10, Ct);
        using var copy = new MemoryStream();
        await download.Content.CopyToAsync(copy, Ct);
        var bytes = await File.ReadAllBytesAsync(Path.Combine(remote.Server.LibraryPath, "Alpha", "Alpha 001.cbz"), Ct);
        Assert.Equal(download.Offset == 10 ? bytes[10..] : bytes, copy.ToArray());
    }

    [Fact]
    public async Task A_stripwolf_server_cannot_be_synced_as_komga()
    {
        await using var remote = new Remote();
        await remote.StartAsync();
        var (local, admin, _, _) = await LocalAsync(remote);
        using (local)
        using (admin)
        {
            var test = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/remotes/test",
                new { kind = "KOMGA", url = RemoteUrl, apiKey = remote.Server.AdminKey }, Ct));
            Assert.False(test["ok"]!.GetValue<bool>());
            Assert.Equal("IS_STRIPWOLF", test["error"]!.GetValue<string>());

            var asStripWolf = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/remotes/test",
                new { kind = "STRIPWOLF", url = RemoteUrl, apiKey = remote.SyncKey }, Ct));
            Assert.True(asStripWolf["ok"]!.GetValue<bool>());
            Assert.Empty(asStripWolf["libraries"]!.AsArray());

            using var reader = await admin.PostAsJsonAsync("/api/stripwolf/v1/remotes/test", new { kind = "STRIPWOLF", url = RemoteUrl, apiKey = remote.Server.ReaderKey }, Ct);
            Assert.Equal("FORBIDDEN", (await TestServer.JsonAsync(reader))["error"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task A_sync_copies_what_is_missing_once_and_skips_excluded_series()
    {
        await using var remote = new Remote();
        await remote.StartAsync();
        await remote.ShareAsync(remote.Server.LibraryId);
        // the local server already has Beta 01 (the same file)
        var (local, admin, libraryId, writePath) = await LocalAsync(remote);
        using (local)
        using (admin)
        {
            Directory.CreateDirectory(Path.Combine(local.LibraryPath, "Beta"));
            File.Copy(Path.Combine(remote.Server.LibraryPath, "Beta", "Beta 01.cbz"), Path.Combine(local.LibraryPath, "Beta", "Beta 01.cbz"));
            (await admin.PostAsync($"/api/stripwolf/v1/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
            await local.WaitForIdleAsync();

            var created = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/remotes", new
            {
                name = "Friend",
                kind = "STRIPWOLF",
                url = RemoteUrl + "/",
                apiKey = remote.SyncKey,
                libraryId,
                scheduleHours = 24,
            }, Ct));
            var remoteId = created["id"]!.GetValue<string>();
            Assert.Equal(RemoteUrl, created["url"]!.GetValue<string>());
            Assert.Equal(remote.SyncKey[^4..], created["keyHint"]!.GetValue<string>());
            Assert.NotNull(created["nextRun"]);
            // the key is stored sealed, never in plain text
            var database = await File.ReadAllBytesAsync(Directory.GetFiles(local.DataPath, "*.db").Single(), Ct);
            Assert.DoesNotContain(remote.SyncKey, System.Text.Encoding.UTF8.GetString(database));

            // a dry run copies nothing
            var dry = await RunAsync(admin, remoteId, dryRun: true);
            Assert.Equal("DONE", dry["run"]!["state"]!.GetValue<string>());
            Assert.Equal(4, dry["run"]!["booksSeen"]!.GetValue<int>());
            Assert.Equal(1, dry["run"]!["booksPresent"]!.GetValue<int>());
            Assert.Equal(3, dry["run"]!["booksMissing"]!.GetValue<int>());
            Assert.Equal(0, dry["run"]!["booksCopied"]!.GetValue<int>());
            Assert.Equal(3, dry["books"]!.AsArray().Count(book => book!["result"]!.GetValue<string>() == "MISSING"));
            Assert.False(Directory.EnumerateFiles(writePath, "*.cbz", SearchOption.AllDirectories).Any());

            // exclude Alpha (remembered), then sync for real
            var series = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/remotes/{remoteId}/series?search=alpha", Ct));
            var alpha = Assert.Single(series["content"]!.AsArray())!;
            Assert.False(alpha["excluded"]!.GetValue<bool>());
            await TestServer.JsonAsync(await admin.PostAsJsonAsync($"/api/stripwolf/v1/remotes/{remoteId}/exclusions", new
            {
                series = new[] { new { seriesId = alpha["id"]!.GetValue<string>(), title = "Alpha", libraryId = alpha["libraryId"]!.GetValue<string>() } },
            }, Ct));
            var run = await RunAsync(admin, remoteId);
            Assert.Equal("DONE", run["run"]!["state"]!.GetValue<string>());
            Assert.Equal(2, run["run"]!["booksExcluded"]!.GetValue<int>());
            Assert.Equal(1, run["run"]!["booksMissing"]!.GetValue<int>());
            Assert.Equal(1, run["run"]!["booksCopied"]!.GetValue<int>());
            Assert.True(run["run"]!["bytesCopied"]!.GetValue<long>() > 0);
            Assert.True(File.Exists(Path.Combine(writePath, "Lonely.cbz")));
            Assert.False(Directory.Exists(Path.Combine(writePath, "Alpha")));
            var copied = Assert.Single(run["books"]!.AsArray())!;
            Assert.Equal("COPIED", copied["result"]!.GetValue<string>());
            Assert.NotNull(copied["localBookId"]);

            // include Alpha again: the next run copies only Alpha, into its series folder
            using (await admin.PostAsJsonAsync($"/api/stripwolf/v1/remotes/{remoteId}/exclusions/delete", new
            {
                series = new[] { new { seriesId = alpha["id"]!.GetValue<string>(), title = "", libraryId = "" } },
            }, Ct))
            {
            }
            var second = await RunAsync(admin, remoteId);
            Assert.Equal(2, second["run"]!["booksCopied"]!.GetValue<int>());
            Assert.True(File.Exists(Path.Combine(writePath, "Alpha", "Alpha 001.cbz")));
            Assert.True(File.Exists(Path.Combine(writePath, "Alpha", "Alpha 002.cbz")));

            // nothing left to copy, also after deleting a copied file (copied books are never copied again)
            File.Delete(Path.Combine(writePath, "Lonely.cbz"));
            var third = await RunAsync(admin, remoteId);
            Assert.Equal(0, third["run"]!["booksCopied"]!.GetValue<int>());
            Assert.Equal(4, third["run"]!["booksPresent"]!.GetValue<int>());

            var runs = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/remotes/runs?remoteId={remoteId}", Ct));
            Assert.Equal(4, runs["content"]!.AsArray().Count);
            var overview = Assert.Single((await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/remotes", Ct))).AsArray())!;
            Assert.Equal(third["run"]!["id"]!.GetValue<long>(), overview["lastRun"]!["id"]!.GetValue<long>());
        }
    }

    [Fact]
    public async Task A_remote_without_shared_libraries_or_with_a_wrong_key_is_reported()
    {
        await using var remote = new Remote();
        await remote.StartAsync();
        var (local, admin, libraryId, _) = await LocalAsync(remote);
        using (local)
        using (admin)
        {
            var created = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/remotes", new
            {
                name = "Friend", kind = "STRIPWOLF", url = RemoteUrl, apiKey = "0123456789abcdef", libraryId, scheduleHours = 0,
            }, Ct));
            var remoteId = created["id"]!.GetValue<string>();
            Assert.Null(created["nextRun"]);
            var run = await RunAsync(admin, remoteId);
            Assert.Equal("FAILED", run["run"]!["state"]!.GetValue<string>());
            Assert.StartsWith("UNAUTHORIZED", run["run"]!["error"]!.GetValue<string>());

            // a new key fixes it; nothing is shared, so nothing is seen
            await TestServer.JsonAsync(await admin.PatchAsJsonAsync($"/api/stripwolf/v1/remotes/{remoteId}", new
            {
                name = "Friend", kind = "STRIPWOLF", url = RemoteUrl, apiKey = remote.SyncKey, libraryId, scheduleHours = 0,
            }, Ct));
            var empty = await RunAsync(admin, remoteId);
            Assert.Equal("DONE", empty["run"]!["state"]!.GetValue<string>());
            Assert.Equal(0, empty["run"]!["booksSeen"]!.GetValue<int>());
        }
    }

    [Fact]
    public async Task Bandwidth_limiter_holds_the_speed()
    {
        var limiter = new BandwidthLimiter(TimeProvider.System) { BytesPerSecond = 1024 * 1024 };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        // the first second's worth passes at once, the next 1.5 MiB take about 1.5 s
        for (var i = 0; i < 40; i++)
        {
            await limiter.WaitAsync(64 * 1024, Ct);
        }
        Assert.InRange(watch.Elapsed.TotalSeconds, 1.2, 4);
        limiter.BytesPerSecond = 0;
        watch.Restart();
        await limiter.WaitAsync(100 * 1024 * 1024, Ct);
        Assert.True(watch.Elapsed.TotalSeconds < 0.5);
    }
}
