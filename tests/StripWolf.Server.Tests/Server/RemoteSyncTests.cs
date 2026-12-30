using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Application.RemoteSync;
using StripWolf.Server.Domain;
using StripWolf.Server.Tests.Core;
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
            await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/users", new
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
            await TestServer.JsonAsync(await admin.PutAsJsonAsync("/api/stripwolf/v1/admin/remotes/settings",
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
        var library = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Local", root = local.LibraryPath, writePath }, Ct));
        return (local, admin, library["id"]!.GetValue<string>(), writePath);
    }

    internal static async Task<JsonNode> RunAsync(HttpClient admin, string remoteId, bool dryRun = false)
    {
        var started = await TestServer.JsonAsync(await admin.PostAsJsonAsync($"/api/stripwolf/v1/admin/remotes/{remoteId}/run", new { dryRun }, Ct));
        var runId = started["id"]!.GetValue<long>();
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            var detail = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/remotes/runs/{runId}", Ct));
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
    public async Task A_remote_whose_list_never_ends_is_given_up_and_overlong_values_are_cut()
    {
        using var transport = new RemoteTransport(new EndlessKomga());
        var client = new RemoteServerClient(transport);
        var endpoint = new RemoteEndpoint("KOMGA", RemoteUrl, "key");
        var books = new List<Domain.RemoteBook>();
        var failure = await Assert.ThrowsAsync<RemoteException>(async () =>
        {
            await foreach (var book in client.BooksAsync(endpoint, ["L"], Ct))
            {
                books.Add(book);
            }
        });
        Assert.Equal(RemoteErrors.BadAnswer, failure.Code);
        // one usable book per page; the one with an overlong id is left out
        Assert.Equal(RemoteServerClient.MaxPagesPerList, books.Count);
        Assert.Equal(RemoteServerClient.MaxTextLength, books[0].SeriesTitle.Length);
        Assert.Equal("", books[0].Isbn);
    }

    private sealed class EndlessKomga : HttpMessageHandler
    {
        private static readonly string Page = "{\"last\":false,\"content\":["
            + "{\"id\":\"B1\",\"seriesId\":\"S1\",\"libraryId\":\"L\",\"name\":\"One\",\"url\":\"/c/S/One.cbz\",\"sizeBytes\":10,\"seriesTitle\":\"" + new string('t', 5000)
            + "\",\"metadata\":{\"isbn\":\"<script>alert(1)</script>\"}},"
            + "{\"id\":\"" + new string('i', 200) + "\",\"seriesId\":\"S1\",\"libraryId\":\"L\",\"name\":\"Two\",\"url\":\"/c/S/Two.cbz\",\"sizeBytes\":10}]}";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Page, System.Text.Encoding.UTF8, "application/json") });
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
            var test = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/remotes/test",
                new { kind = "KOMGA", url = RemoteUrl, apiKey = remote.Server.AdminKey }, Ct));
            Assert.False(test["ok"]!.GetValue<bool>());
            Assert.Equal("IS_STRIPWOLF", test["error"]!.GetValue<string>());

            var asStripWolf = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/remotes/test",
                new { kind = "STRIPWOLF", url = RemoteUrl, apiKey = remote.SyncKey }, Ct));
            Assert.True(asStripWolf["ok"]!.GetValue<bool>());
            Assert.Empty(asStripWolf["libraries"]!.AsArray());

            using var reader = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/remotes/test", new { kind = "STRIPWOLF", url = RemoteUrl, apiKey = remote.Server.ReaderKey }, Ct);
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
            (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
            await local.WaitForIdleAsync();

            var created = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/remotes", new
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
            var series = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/remotes/{remoteId}/series?search=alpha", Ct));
            var alpha = Assert.Single(series["content"]!.AsArray())!;
            Assert.False(alpha["excluded"]!.GetValue<bool>());
            await TestServer.JsonAsync(await admin.PostAsJsonAsync($"/api/stripwolf/v1/admin/remotes/{remoteId}/exclusions", new
            {
                series = new[] { new { seriesId = alpha["id"]!.GetValue<string>(), title = "Alpha", libraryId = alpha["libraryId"]!.GetValue<string>() } },
            }, Ct));
            var run = await RunAsync(admin, remoteId);
            Assert.Equal("DONE", run["run"]!["state"]!.GetValue<string>());
            Assert.Equal(2, run["run"]!["booksExcluded"]!.GetValue<int>());
            Assert.Equal(1, run["run"]!["booksMissing"]!.GetValue<int>());
            Assert.Equal(1, run["run"]!["booksCopied"]!.GetValue<int>());
            Assert.True(run["run"]!["bytesCopied"]!.GetValue<long>() > 0);
            // a remote one-shot gets a series folder of its own, never the write folder's root
            Assert.True(File.Exists(Path.Combine(writePath, "Lonely", "Lonely.cbz")));
            Assert.False(Directory.Exists(Path.Combine(writePath, "Alpha")));
            var copied = Assert.Single(run["books"]!.AsArray())!;
            Assert.Equal("COPIED", copied["result"]!.GetValue<string>());
            Assert.NotNull(copied["localBookId"]);

            // include Alpha again: the next run copies only Alpha, into its series folder
            using (await admin.PostAsJsonAsync($"/api/stripwolf/v1/admin/remotes/{remoteId}/exclusions/delete", new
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

            var runs = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/remotes/runs?remoteId={remoteId}", Ct));
            Assert.Equal(4, runs["content"]!.AsArray().Count);
            var overview = Assert.Single((await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/remotes", Ct))).AsArray())!;
            Assert.Equal(third["run"]!["id"]!.GetValue<long>(), overview["lastRun"]!["id"]!.GetValue<long>());
        }
    }

    [Fact]
    public async Task A_run_waits_while_background_work_is_paused()
    {
        await using var remote = new Remote();
        await remote.StartAsync();
        await remote.ShareAsync(remote.Server.LibraryId);
        var (local, admin, libraryId, _) = await LocalAsync(remote);
        using (local)
        using (admin)
        {
            await local.WaitForIdleAsync();
            var created = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/remotes", new
            {
                name = "Friend", kind = "STRIPWOLF", url = RemoteUrl, apiKey = remote.SyncKey, libraryId, scheduleHours = 0,
            }, Ct));
            var remoteId = created["id"]!.GetValue<string>();
            (await admin.PostAsync("/api/stripwolf/v1/admin/tasks/pause", null, Ct)).EnsureSuccessStatusCode();
            var started = await TestServer.JsonAsync(await admin.PostAsJsonAsync($"/api/stripwolf/v1/admin/remotes/{remoteId}/run", new { dryRun = true }, Ct));
            var runId = started["id"]!.GetValue<long>();
            var deadline = DateTime.UtcNow.AddSeconds(30);
            JsonNode run;
            while ((run = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/remotes/runs/{runId}", Ct)))["run"]!)["waitingFor"] is null)
            {
                Assert.True(DateTime.UtcNow < deadline, "the run did not wait");
                await Task.Delay(50, Ct);
            }
            Assert.Equal("QUEUED", run["state"]!.GetValue<string>());
            Assert.Equal("PAUSED", run["waitingFor"]!.GetValue<string>());
            Assert.Null(run["startedDate"]);
            Assert.Equal(0, run["booksSeen"]!.GetValue<int>());

            (await admin.PostAsync("/api/stripwolf/v1/admin/tasks/resume", null, Ct)).EnsureSuccessStatusCode();
            deadline = DateTime.UtcNow.AddSeconds(60);
            while ((run = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/remotes/runs/{runId}", Ct)))["run"]!)["state"]!.GetValue<string>() is "QUEUED" or "RUNNING")
            {
                Assert.True(DateTime.UtcNow < deadline, "the run did not end");
                await Task.Delay(100, Ct);
            }
            Assert.Equal("DONE", run["state"]!.GetValue<string>());
            Assert.Null(run["waitingFor"]);
            Assert.True(run["booksSeen"]!.GetValue<int>() > 0);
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
            var created = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/remotes", new
            {
                name = "Friend", kind = "STRIPWOLF", url = RemoteUrl, apiKey = "0123456789abcdef", libraryId, scheduleHours = 0,
            }, Ct));
            var remoteId = created["id"]!.GetValue<string>();
            Assert.Null(created["nextRun"]);
            var run = await RunAsync(admin, remoteId);
            Assert.Equal("FAILED", run["run"]!["state"]!.GetValue<string>());
            Assert.StartsWith("UNAUTHORIZED", run["run"]!["error"]!.GetValue<string>());

            // a new key fixes it; nothing is shared, so nothing is seen
            await TestServer.JsonAsync(await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/remotes/{remoteId}", new
            {
                name = "Friend", kind = "STRIPWOLF", url = RemoteUrl, apiKey = remote.SyncKey, libraryId, scheduleHours = 0,
            }, Ct));
            var empty = await RunAsync(admin, remoteId);
            Assert.Equal("DONE", empty["run"]!["state"]!.GetValue<string>());
            Assert.Equal(0, empty["run"]!["booksSeen"]!.GetValue<int>());
        }
    }

    [Fact]
    public async Task Libraries_are_mapped_labels_skip_and_tag_and_unclear_series_wait_for_a_decision()
    {
        await using var remote = new Remote();
        await remote.StartAsync();
        await remote.ShareAsync(remote.Server.LibraryId, remote.Server.OtherLibraryId);
        using (var remoteAdmin = remote.Server.Admin())
        {
            // the remote's Beta carries a label the local admin skips
            var beta = (await TestServer.JsonAsync(await remoteAdmin.GetAsync($"/api/stripwolf/v1/series?library_id={remote.Server.LibraryId}&search=beta", Ct)))["content"]![0]!["id"]!.GetValue<string>();
            (await remoteAdmin.PatchAsJsonAsync($"/api/stripwolf/v1/series/{beta}/metadata", new { sharingLabels = new[] { "Kids" } }, Ct)).EnsureSuccessStatusCode();
        }
        var (local, admin, libraryId, writePath) = await LocalAsync(remote);
        using (local)
        using (admin)
        {
            // "Local" already has a Gamma series (another file); a second local library "Andere" takes the remote's "Other"
            Directory.CreateDirectory(Path.Combine(local.LibraryPath, "Gamma"));
            CoreTestFiles.WriteZip(Path.Combine(local.LibraryPath, "Gamma", "Gamma 2.cbz"), [("1.jpg", CoreTestFiles.Jpeg(310, 450))]);
            (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
            await local.WaitForIdleAsync();
            var otherRoot = Path.Combine(local.Root, "andere");
            var otherWrite = Path.Combine(local.Root, "andere-write");
            Directory.CreateDirectory(otherRoot);
            Directory.CreateDirectory(otherWrite);
            var otherId = (await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Andere", root = otherRoot, writePath = otherWrite }, Ct)))["id"]!.GetValue<string>();

            var created = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/remotes", new
            {
                name = "Friend",
                kind = "STRIPWOLF",
                url = RemoteUrl,
                apiKey = remote.SyncKey,
                libraryId = (string?)null,
                scheduleHours = 0,
                libraries = new[]
                {
                    new { remoteLibraryId = remote.Server.LibraryId, name = "Comics", localLibraryId = (string?)libraryId },
                    new { remoteLibraryId = remote.Server.OtherLibraryId, name = "Other", localLibraryId = (string?)otherId },
                },
                skipLabels = new[] { " KIDS " },
                tagLabel = "From Friend",
            }, Ct));
            var remoteId = created["id"]!.GetValue<string>();
            Assert.Null(created["libraryId"]);
            Assert.Equal(["kids"], created["skipLabels"]!.AsArray().Select(label => label!.GetValue<string>()));
            Assert.Equal("from friend", created["tagLabel"]!.GetValue<string>());
            Assert.Equal(2, created["libraries"]!.AsArray().Count);

            var run = await RunAsync(admin, remoteId);
            Assert.Equal("DONE", run["run"]!["state"]!.GetValue<string>());
            Assert.Equal(5, run["run"]!["booksSeen"]!.GetValue<int>());
            Assert.Equal(1, run["run"]!["booksExcluded"]!.GetValue<int>());
            Assert.Equal(3, run["run"]!["booksCopied"]!.GetValue<int>());
            Assert.Equal(1, run["run"]!["booksWaiting"]!.GetValue<int>());
            Assert.Equal(1, run["run"]!["seriesWaiting"]!.GetValue<int>());
            Assert.True(File.Exists(Path.Combine(writePath, "Alpha", "Alpha 001.cbz")));
            Assert.False(Directory.Exists(Path.Combine(writePath, "Beta")));
            Assert.False(Directory.EnumerateFiles(otherWrite, "*", SearchOption.AllDirectories).Any());

            // the new Alpha series got the label; the remote's Gamma waits: "Local" has a Gamma, the mapped "Andere" has none
            var alphaId = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series?library_id={libraryId}&search=alpha", Ct)))["content"]![0]!["id"]!.GetValue<string>();
            var alpha = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series/{alphaId}", Ct));
            Assert.Contains("from friend", alpha["metadata"]!["sharingLabels"]!.AsArray().Select(label => label!.GetValue<string>()));
            var review = Assert.Single((await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/remotes/{remoteId}/review", Ct))).AsArray())!;
            Assert.Equal("OTHER_LIBRARY", review["reason"]!.GetValue<string>());
            Assert.Equal(otherId, review["targetLibraryId"]!.GetValue<string>());
            var candidate = Assert.Single(review["candidates"]!.AsArray())!;
            Assert.Equal(libraryId, candidate["libraryId"]!.GetValue<string>());
            Assert.True(candidate["writable"]!.GetValue<bool>());
            Assert.Equal(candidate["id"]!.GetValue<string>(), review["suggestedSeriesId"]!.GetValue<string>());
            var overview = Assert.Single((await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/remotes", Ct))).AsArray())!;
            Assert.Equal(1, overview["waiting"]!.GetValue<int>());

            // the admin keeps it apart: a new series in "Andere"; the next run copies it there and remembers the choice
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/stripwolf/v1/admin/remotes/{remoteId}/review", new
            {
                decisions = new[] { new { seriesId = "unknown", action = "APPROVE", localSeriesId = (string?)null, localLibraryId = (string?)null } },
            }, Ct)).StatusCode);
            var left = await TestServer.JsonAsync(await admin.PostAsJsonAsync($"/api/stripwolf/v1/admin/remotes/{remoteId}/review", new
            {
                decisions = new[] { new { seriesId = review["seriesId"]!.GetValue<string>(), action = "LIBRARY", localSeriesId = (string?)null, localLibraryId = (string?)otherId } },
            }, Ct));
            Assert.Empty(left.AsArray());
            var second = await RunAsync(admin, remoteId);
            Assert.Equal(1, second["run"]!["booksCopied"]!.GetValue<int>());
            Assert.Equal(0, second["run"]!["booksWaiting"]!.GetValue<int>());
            Assert.True(File.Exists(Path.Combine(otherWrite, "Gamma", "Gamma 1.cbz")));
            var placements = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/remotes/{remoteId}/placements", Ct))).AsArray();
            Assert.Contains(placements, placement => placement!["localLibraryName"]!.GetValue<string>() == "Andere" && !placement["automatic"]!.GetValue<bool>());
            Assert.Contains(placements, placement => placement!["localSeriesId"]?.GetValue<string>() == alphaId && placement["automatic"]!.GetValue<bool>());

            // a library the remote adds later is not synced until it is mapped, and the report says so
            var newRoot = Path.Combine(remote.Server.Root, "neu");
            Directory.CreateDirectory(Path.Combine(newRoot, "Delta"));
            CoreTestFiles.WriteZip(Path.Combine(newRoot, "Delta", "Delta 1.cbz"), [("1.jpg", CoreTestFiles.Jpeg(320, 450))]);
            using (var remoteAdmin = remote.Server.Admin())
            {
                var neu = (await TestServer.JsonAsync(await remoteAdmin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Neu", root = newRoot }, Ct)))["id"]!.GetValue<string>();
                await remote.Server.WaitForIdleAsync();
                await remote.ShareAsync(remote.Server.LibraryId, remote.Server.OtherLibraryId, neu);
            }
            var third = await RunAsync(admin, remoteId);
            Assert.Equal(["Neu"], third["run"]!["newLibraries"]!.AsArray().Select(name => name!.GetValue<string>()));
            Assert.Equal(0, third["run"]!["booksCopied"]!.GetValue<int>());
            var libraries = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/remotes/{remoteId}/libraries", Ct))).AsArray();
            Assert.True(libraries.Single(library => library!["name"]!.GetValue<string>() == "Neu")!["isNew"]!.GetValue<bool>());
            Assert.False(libraries.Single(library => library!["name"]!.GetValue<string>() == "Comics")!["isNew"]!.GetValue<bool>());
        }
    }

    [Fact]
    public void Libraries_are_suggested_by_name_or_language()
    {
        IReadOnlyList<(string Id, string Name)> targets = [("nl", "Nederlands"), ("en", "English comics"), ("de", "Deutsch"), ("mix", "Comics")];
        Assert.Equal("nl", RemoteSyncMatching.SuggestLibrary("Dutch", targets));
        Assert.Equal("nl", RemoteSyncMatching.SuggestLibrary("nederlands", targets));
        Assert.Equal("en", RemoteSyncMatching.SuggestLibrary("Engels", targets));
        Assert.Equal("de", RemoteSyncMatching.SuggestLibrary("Comics (Deutsch)", targets));
        Assert.Equal("mix", RemoteSyncMatching.SuggestLibrary("comics", targets));
        Assert.Null(RemoteSyncMatching.SuggestLibrary("Manga", targets));
        // a name of two languages fits none
        Assert.Null(RemoteSyncMatching.SuggestLibrary("Deutsch English", targets));
        Assert.Equal(RemoteSyncMatching.Key("Asterix"), RemoteSyncMatching.Key("ASTÉRIX (ic) 1-12"));
    }

    [Fact]
    public void Series_are_placed_by_name_and_unclear_ones_wait()
    {
        var mapped = new Library { Id = "L1", Name = "Dutch", Root = "/l1", WritePath = "/w1" };
        var other = new Library { Id = "L2", Name = "English", Root = "/l2", WritePath = "/w2" };
        var readOnly = new Library { Id = "L3", Name = "Old", Root = "/l3" };
        var libraries = new[] { mapped, other, readOnly }.ToDictionary(library => library.Id);
        LocalSeriesEntry[] series =
        [
            new("s1", "L1", "Suske en Wiske", "Suske en Wiske", "/l1/Suske en Wiske"),
            new("s2", "L2", "Asterix", "Asterix", "/l2/Asterix"),
            new("s3", "L1", "Lucky Luke", "Lucky Luke", "/l1/Lucky Luke"),
            new("s4", "L2", "Lucky Luke", "Lucky Luke", "/l2/Lucky Luke"),
            new("s5", "L3", "Tintin", "Tintin", "/l3/Tintin"),
            new("s6", "L2", "Tintin", "Tintin", "/l2/Tintin"),
        ];
        static RemoteBook Book(string series, string title) => new($"b-{series}", series, "R1", title, title, "x.cbz", 10, "", "", false);

        var placer = new RemoteSyncService.Placer(new RemoteServer(), libraries, series, []);
        // the same name in the mapped library: join it; no such name anywhere: a new series in the mapped library
        Assert.Equal("/l1/Suske en Wiske", placer.Place(Book("r1", "SUSKE EN WISKE"), mapped)!.SeriesUrl);
        var fresh = placer.Place(Book("r2", "Nieuw"), mapped)!;
        Assert.Equal(("L1", null, "Nieuw"), (fresh.Library.Id, fresh.SeriesUrl, fresh.Folder));
        // the mapped library wins over another library
        Assert.Equal("/l1/Lucky Luke", placer.Place(Book("r3", "Lucky Luke"), mapped)!.SeriesUrl);
        // only in another library: waits, with that series suggested; two other libraries (one read-only): waits, nothing suggested
        Assert.Null(placer.Place(Book("r4", "Asterix"), mapped));
        Assert.Null(placer.Place(Book("r4", "Asterix"), mapped));
        Assert.Null(placer.Place(Book("r5", "Tintin"), mapped));
        var reviews = placer.Reviews.ToDictionary(review => review.SeriesId);
        Assert.Equal((SyncReviewReasons.OtherLibrary, "s2", 2), (reviews["r4"].Reason, reviews["r4"].SuggestedSeriesId, reviews["r4"].Books));
        Assert.Equal((SyncReviewReasons.Several, (string?)null), (reviews["r5"].Reason, reviews["r5"].SuggestedSeriesId));

        // keep in target: other libraries are never looked at
        var keep = new RemoteSyncService.Placer(new RemoteServer { KeepInTarget = true }, libraries, series, []);
        Assert.Equal(("L1", null), (keep.Place(Book("r4", "Asterix"), mapped)!.Library.Id, keep.Place(Book("r4", "Asterix"), mapped)!.SeriesUrl));
        Assert.Empty(keep.Reviews);
        // ask about everything: even a clear one waits; a remembered placement does not
        var placements = new Dictionary<string, SyncPlacement> { ["r1"] = new("r1", "Suske", null, "L2", false, null, "English", default) };
        var ask = new RemoteSyncService.Placer(new RemoteServer { ReviewAll = true }, libraries, series, placements);
        Assert.Null(ask.Place(Book("r2", "Nieuw"), mapped));
        Assert.Equal(SyncReviewReasons.AskAll, Assert.Single(ask.Reviews).Reason);
        Assert.Equal("L2", ask.Place(Book("r1", "SUSKE EN WISKE"), mapped)!.Library.Id);
        // one-shots never wait
        Assert.NotNull(ask.Place(Book("r9", "Oneshot") with { Oneshot = true }, mapped));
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
