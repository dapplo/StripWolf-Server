using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Application.Imports;
using StripWolf.Server.Application.RemoteSync;
using StripWolf.Server.Domain;
using StripWolf.Server.Remotes;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// Remote servers kept in one place (the sync is a choice per server) and imports of books picked on a remote (docs/imports.md,
/// "Import from a remote server"): the clients list a series' books and covers, the picked books are downloaded into the import folder
/// and imported from there, and books this server has are marked.
/// </summary>
public sealed class RemoteImportTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Base = "/api/stripwolf/v1";
    private const string RemoteUrl = "http://remote.example";
    private const string SyncEmail = "sync@example.com";
    private const string SyncPassword = "sync-password-1";

    /// <summary>A remote StripWolf Server with a SERVER_SYNC user's key and "Comics" shared (Alpha 1-2, Beta 1, Lonely)</summary>
    private static async Task<(ScannedServer Remote, string SyncKey)> RemoteAsync()
    {
        var remote = new ScannedServer();
        await remote.InitializeAsync();
        using var admin = remote.Admin();
        await TestServer.JsonAsync(await admin.PostAsJsonAsync($"{Base}/admin/users", new
        {
            email = SyncEmail,
            password = SyncPassword,
            roles = new[] { "SERVER_SYNC" },
            sharedLibraries = new { all = true, libraryIds = Array.Empty<string>() },
        }, Ct));
        using var basic = remote.WithBasic(SyncEmail, SyncPassword);
        var key = (await TestServer.JsonAsync(await basic.PostAsJsonAsync($"{Base}/users/me/api-keys", new { comment = "sync" }, Ct)))["key"]!.GetValue<string>();
        await TestServer.JsonAsync(await admin.PutAsJsonAsync($"{Base}/admin/remotes/settings",
            new { downloadBytesPerSecond = 0, uploadBytesPerSecond = 0, sharedLibraryIds = new[] { remote.LibraryId } }, Ct));
        return (remote, key);
    }

    /// <summary>A local server reaching <paramref name="remote"/>, with library "Local" (a write folder and an import folder)</summary>
    private static async Task<(TestServer Server, HttpClient Admin, string LibraryId, string ImportPath)> LocalAsync(ScannedServer remote, Action<string>? before = null)
    {
        var local = new TestServer { ExtraServices = services => services.AddSingleton(new RemoteTransport(remote.Server.CreateHandler())) };
        local.Settings["StripWolf:ImportSettleSeconds"] = "0";
        before?.Invoke(local.LibraryPath);
        using (var anonymous = local.Anonymous())
        using (var claim = new HttpRequestMessage(HttpMethod.Post, $"{Base}/claim"))
        {
            claim.Headers.Add("X-Komga-Email", TestServer.AdminEmail);
            claim.Headers.Add("X-Komga-Password", TestServer.AdminPassword);
            (await anonymous.SendAsync(claim, Ct)).EnsureSuccessStatusCode();
        }
        var admin = local.WithBasic(TestServer.AdminEmail, TestServer.AdminPassword);
        var writePath = Path.Combine(local.Root, "write");
        Directory.CreateDirectory(writePath);
        var library = await TestServer.JsonAsync(await admin.PostAsJsonAsync($"{Base}/admin/libraries", new { name = "Local", root = local.LibraryPath, writePath }, Ct));
        var libraryId = library["id"]!.GetValue<string>();
        (await admin.PostAsync($"{Base}/admin/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await local.WaitForIdleAsync();
        // the test drives the rounds itself (ImportService.RunOnceAsync): the server's own loop, which saving the folder wakes, would run beside it
        await local.Services.GetRequiredService<ImportService>().StopAsync(Ct);
        var importPath = Path.Combine(local.Root, "inbox");
        await TestServer.JsonAsync(await admin.PutAsJsonAsync($"{Base}/admin/imports/folders/{libraryId}", new { path = importPath, mode = "WHEN_SURE" }, Ct));
        return (local, admin, libraryId, importPath);
    }

    [Fact]
    public async Task The_clients_list_the_books_of_a_series_and_read_covers()
    {
        var (remote, syncKey) = await RemoteAsync();
        await using var _ = remote;
        using var transport = new RemoteTransport(remote.Server.CreateHandler());
        var client = new RemoteServerClient(transport);
        var alphaId = (await remote.SeriesAsync("Alpha Saga"))["id"]!.GetValue<string>();

        // Komga's API (here the remote's own Komga API): numbers and titles from the book metadata, in number order
        var komga = new RemoteEndpoint(RemoteKinds.Komga, RemoteUrl, remote.AdminKey);
        var books = await client.SeriesBooksAsync(komga, alphaId, Ct);
        Assert.Equal(["Alpha 001.cbz", "Alpha 002.cbz"], books.Select(book => book.FileName));
        Assert.Equal(["1", "2"], books.Select(book => book.Number));
        Assert.Equal("Chapter 1", books[0].Title);
        Assert.Equal("Alpha", books[0].Folder);
        var cover = await client.ThumbnailAsync(komga, series: true, alphaId, Ct);
        Assert.NotNull(cover);
        Assert.StartsWith("image/", cover.ContentType, StringComparison.Ordinal);
        Assert.NotEmpty(cover.Bytes);

        // the sync source API: only this series, only shared libraries, covers too
        var stripWolf = new RemoteEndpoint(RemoteKinds.StripWolf, RemoteUrl, syncKey);
        var shared = await client.SeriesBooksAsync(stripWolf, alphaId, Ct);
        Assert.Equal(["Alpha 001.cbz", "Alpha 002.cbz"], shared.Select(book => book.FileName));
        Assert.All(shared, book => Assert.Equal(32, book.Hash.Length));
        Assert.NotNull(await client.ThumbnailAsync(stripWolf, series: false, shared[0].Id, Ct));
        Assert.NotNull(await client.ThumbnailAsync(stripWolf, series: true, alphaId, Ct));
        var gamma = (await remote.SeriesAsync("Gamma"))["id"]!.GetValue<string>();
        Assert.Empty(await client.SeriesBooksAsync(stripWolf, gamma, Ct));
        // not shared: no cover either
        Assert.Null(await client.ThumbnailAsync(stripWolf, series: true, gamma, Ct));
    }

    [Fact]
    public async Task Remote_servers_are_kept_in_one_place_and_syncing_is_a_choice()
    {
        var (remote, syncKey) = await RemoteAsync();
        await using var _ = remote;
        var (local, admin, _, _) = await LocalAsync(remote);
        await using var __ = local;
        using var ___ = admin;

        var created = await TestServer.JsonAsync(await admin.PostAsJsonAsync($"{Base}/admin/remote-servers",
            new { name = "Friend", kind = "STRIPWOLF", url = RemoteUrl + "/", apiKey = syncKey, sync = false }, Ct));
        var id = created["id"]!.GetValue<string>();
        Assert.False(created["sync"]!.GetValue<bool>());
        Assert.Equal(RemoteUrl, created["url"]!.GetValue<string>());
        Assert.Equal(syncKey[^4..], created["keyHint"]!.GetValue<string>());
        var database = await File.ReadAllBytesAsync(Directory.GetFiles(local.DataPath, "*.db").Single(), Ct);
        Assert.DoesNotContain(syncKey, System.Text.Encoding.UTF8.GetString(database));

        // not on the Sync page, and no run
        Assert.Empty((await TestServer.JsonAsync(await admin.GetAsync($"{Base}/admin/remotes", Ct))).AsArray());
        using (var refused = await admin.PostAsJsonAsync($"{Base}/admin/remotes/{id}/run", new { dryRun = true }, Ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        }
        Assert.Single((await TestServer.JsonAsync(await admin.GetAsync($"{Base}/admin/remote-servers", Ct))).AsArray());

        // its libraries and series through this server
        var libraries = (await TestServer.JsonAsync(await admin.GetAsync($"{Base}/admin/remote-servers/{id}/libraries", Ct))).AsArray();
        Assert.Equal("Comics", Assert.Single(libraries)!["name"]!.GetValue<string>());
        var series = await TestServer.JsonAsync(await admin.GetAsync($"{Base}/admin/remote-servers/{id}/series?search=alpha", Ct));
        Assert.Equal("Alpha Saga", Assert.Single(series["content"]!.AsArray())!["title"]!.GetValue<string>());

        // turned on (the key stays), it is on the Sync page; a change from the Sync page keeps it syncing
        var changed = await TestServer.JsonAsync(await admin.PatchAsJsonAsync($"{Base}/admin/remote-servers/{id}",
            new { name = "Friend's server", kind = "STRIPWOLF", url = RemoteUrl, sync = true }, Ct));
        Assert.True(changed["sync"]!.GetValue<bool>());
        Assert.Equal(syncKey[^4..], changed["keyHint"]!.GetValue<string>());
        var synced = Assert.Single((await TestServer.JsonAsync(await admin.GetAsync($"{Base}/admin/remotes", Ct))).AsArray())!;
        Assert.Equal("Friend's server", synced["name"]!.GetValue<string>());
        await TestServer.JsonAsync(await admin.PatchAsJsonAsync($"{Base}/admin/remotes/{id}",
            new { name = "Friend", kind = "STRIPWOLF", url = RemoteUrl, scheduleHours = 0 }, Ct));
        Assert.True((await TestServer.JsonAsync(await admin.GetAsync($"{Base}/admin/remote-servers/{id}", Ct)))["sync"]!.GetValue<bool>());

        (await admin.DeleteAsync($"{Base}/admin/remote-servers/{id}", Ct)).EnsureSuccessStatusCode();
        Assert.Empty((await TestServer.JsonAsync(await admin.GetAsync($"{Base}/admin/remote-servers", Ct))).AsArray());
    }

    [Fact]
    public async Task Picked_books_are_downloaded_into_the_import_folder_and_imported_from_there()
    {
        var (remote, syncKey) = await RemoteAsync();
        await using var _ = remote;
        // this server has Beta 01 already (the same file)
        var (local, admin, libraryId, importPath) = await LocalAsync(remote, root =>
        {
            Directory.CreateDirectory(Path.Combine(root, "Beta"));
            File.Copy(Path.Combine(remote.LibraryPath, "Beta", "Beta 01.cbz"), Path.Combine(root, "Beta", "Beta 01.cbz"));
        });
        await using var __ = local;
        using var ___ = admin;
        var id = (await TestServer.JsonAsync(await admin.PostAsJsonAsync($"{Base}/admin/remote-servers",
            new { name = "Friend", kind = "STRIPWOLF", url = RemoteUrl, apiKey = syncKey, sync = false }, Ct)))["id"]!.GetValue<string>();

        var targets = (await TestServer.JsonAsync(await admin.GetAsync($"{Base}/admin/imports/remote/targets", Ct))).AsArray();
        Assert.Equal(libraryId, Assert.Single(targets)!["libraryId"]!.GetValue<string>());

        var beta = Assert.Single((await TestServer.JsonAsync(await admin.GetAsync($"{Base}/admin/remote-servers/{id}/series?search=beta", Ct)))["content"]!.AsArray())!;
        var betaBooks = (await TestServer.JsonAsync(await admin.GetAsync($"{Base}/admin/remote-servers/{id}/series/{beta["id"]}/books", Ct))).AsArray();
        Assert.Equal("IN_LIBRARY", Assert.Single(betaBooks)!["status"]!.GetValue<string>());
        var alpha = Assert.Single((await TestServer.JsonAsync(await admin.GetAsync($"{Base}/admin/remote-servers/{id}/series?search=alpha", Ct)))["content"]!.AsArray())!;
        var seriesId = alpha["id"]!.GetValue<string>();
        var books = (await TestServer.JsonAsync(await admin.GetAsync($"{Base}/admin/remote-servers/{id}/series/{seriesId}/books", Ct))).AsArray();
        Assert.Equal(2, books.Count);
        var missing = books.Single(book => book!["fileName"]!.GetValue<string>() == "Alpha 002.cbz")!;
        Assert.Equal("NEW", missing["status"]!.GetValue<string>());
        using (var cover = await admin.GetAsync($"{Base}/admin/remote-servers/{id}/books/{missing["id"]}/thumbnail", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, cover.StatusCode);
            Assert.StartsWith("image/", cover.Content.Headers.ContentType!.MediaType, StringComparison.Ordinal);
        }

        // only books of that series count; the browser sends ids, never names or sizes
        var picked = (await TestServer.JsonAsync(await admin.PostAsJsonAsync($"{Base}/admin/imports/remote",
            new { remoteId = id, libraryId, seriesId, bookIds = new[] { missing["id"]!.GetValue<string>(), "not-in-the-series" } }, Ct))).AsArray();
        Assert.Equal("QUEUED", Assert.Single(picked)!["state"]!.GetValue<string>());

        JsonNode download;
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            download = Assert.Single((await TestServer.JsonAsync(await admin.GetAsync($"{Base}/admin/imports/remote", Ct))).AsArray())!;
            if (download["state"]!.GetValue<string>() is not ("QUEUED" or "DOWNLOADING"))
            {
                break;
            }
            Assert.True(DateTime.UtcNow < deadline, "the download did not end");
            await Task.Delay(100, Ct);
        }
        Assert.Equal("DOWNLOADED", download["state"]!.GetValue<string>());
        Assert.Equal("Alpha/Alpha 002.cbz", download["path"]!.GetValue<string>());
        Assert.Empty(Directory.EnumerateFiles(importPath, "*.part", SearchOption.AllDirectories));

        // from here it is an import like any other
        await local.Services.GetRequiredService<ImportService>().RunOnceAsync(Ct);
        await local.WaitForIdleAsync();
        var items = (await TestServer.JsonAsync(await admin.GetAsync($"{Base}/admin/imports", Ct))).AsArray();
        var item = Assert.Single(items)!;
        Assert.Equal("Alpha/Alpha 002.cbz", item["path"]!.GetValue<string>());
        Assert.NotEqual("FAILED", item["state"]!.GetValue<string>());

        // a pick can be forgotten; the downloaded file stays in the import folder
        (await admin.DeleteAsync($"{Base}/admin/imports/remote/{download["id"]}", Ct)).EnsureSuccessStatusCode();
        Assert.Empty((await TestServer.JsonAsync(await admin.GetAsync($"{Base}/admin/imports/remote", Ct))).AsArray());
    }

    [Fact]
    public async Task A_book_here_in_another_file_is_shown_and_a_sync_does_not_copy_it()
    {
        var (remote, syncKey) = await RemoteAsync();
        await using var _ = remote;
        // the same comic as the remote's "Beta 01.cbz", another file under another ending
        var (local, admin, libraryId, _) = await LocalAsync(remote, root =>
        {
            Directory.CreateDirectory(Path.Combine(root, "Beta"));
            CoreTestFiles.WriteZip(Path.Combine(root, "Beta", "Beta 01.zip"), [("1.jpg", CoreTestFiles.Jpeg(210, 310)), ("2.jpg", CoreTestFiles.Jpeg(220, 320))]);
        });
        await using var __ = local;
        using var ___ = admin;
        var id = (await TestServer.JsonAsync(await admin.PostAsJsonAsync($"{Base}/admin/remotes",
            new { name = "Friend", kind = "STRIPWOLF", url = RemoteUrl, apiKey = syncKey, libraryId, scheduleHours = 0 }, Ct)))["id"]!.GetValue<string>();

        var beta = Assert.Single((await TestServer.JsonAsync(await admin.GetAsync($"{Base}/admin/remote-servers/{id}/series?search=beta", Ct)))["content"]!.AsArray())!;
        var book = Assert.Single((await TestServer.JsonAsync(await admin.GetAsync($"{Base}/admin/remote-servers/{id}/series/{beta["id"]}/books", Ct))).AsArray())!;
        Assert.Equal("SAME_NAME", book["status"]!.GetValue<string>());
        Assert.Equal("Beta 01.zip", book["local"]!["fileName"]!.GetValue<string>());
        Assert.Equal(libraryId, book["local"]!["libraryId"]!.GetValue<string>());
        var localId = book["local"]!["id"]!.GetValue<string>();
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"{Base}/books/{localId}", Ct)).StatusCode);

        // the sync's check lists it as here
        var run = await TestServer.JsonAsync(await admin.PostAsJsonAsync($"{Base}/admin/remotes/{id}/run", new { dryRun = true }, Ct));
        JsonNode detail;
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            detail = await TestServer.JsonAsync(await admin.GetAsync($"{Base}/admin/remotes/runs/{run["id"]}", Ct));
            if (detail["run"]!["state"]!.GetValue<string>() is not ("QUEUED" or "RUNNING"))
            {
                break;
            }
            Assert.True(DateTime.UtcNow < deadline, "the run did not end");
            await Task.Delay(100, Ct);
        }
        Assert.Equal("DONE", detail["run"]!["state"]!.GetValue<string>());
        Assert.Equal(1, detail["run"]!["booksPresent"]!.GetValue<int>());
        var same = Assert.Single(detail["books"]!.AsArray(), entry => entry!["result"]!.GetValue<string>() == "SAME_NAME")!;
        Assert.Equal(("Beta 01.cbz", localId), (same["name"]!.GetValue<string>(), same["localBookId"]!.GetValue<string>()));
        Assert.DoesNotContain(detail["books"]!.AsArray(), entry => entry!["result"]!.GetValue<string>() == "MISSING" && entry["name"]!.GetValue<string>() == "Beta 01.cbz");
    }

    [Fact]
    public async Task Picks_are_counted_and_listed_by_state_with_the_failed_ones_first()
    {
        var (remote, syncKey) = await RemoteAsync();
        await using var _ = remote;
        var (local, admin, libraryId, _) = await LocalAsync(remote);
        await using var __ = local;
        using var ___ = admin;
        var id = (await TestServer.JsonAsync(await admin.PostAsJsonAsync($"{Base}/admin/remote-servers",
            new { name = "Friend", kind = "STRIPWOLF", url = RemoteUrl, apiKey = syncKey, sync = false }, Ct)))["id"]!.GetValue<string>();
        // the worker is stopped: the picks keep the states given here
        await local.Services.GetRequiredService<RemoteImportService>().StopAsync(Ct);
        var repository = local.Services.GetRequiredService<StripWolf.Server.Application.Persistence.IRemoteImportRepository>();
        string[] states = ["DOWNLOADED", "QUEUED", "FAILED", "DOWNLOADED", "QUEUED", "DOWNLOADING"];
        await repository.AddAsync(states.Select((state, index) => new RemoteImport
        {
            RemoteId = id,
            RemoteBookId = $"b{index}",
            LibraryId = libraryId,
            Series = "Alpha",
            FileName = $"{index}.cbz",
            State = state,
        }).ToList(), Ct);

        async Task<string> Names(string query) => string.Join(' ', (await TestServer.JsonAsync(await admin.GetAsync($"{Base}/admin/imports/remote{query}", Ct))).AsArray()
            .Select(import => import!["fileName"]!.GetValue<string>()[..1]));
        Assert.Equal("2 5 1 4 3 0", await Names(""));
        Assert.Equal("2 5", await Names("?state=FAILED,DOWNLOADING,QUEUED&size=2"));
        Assert.Equal("3 0", await Names($"?state=DOWNLOADED&libraryId={libraryId}"));
        Assert.Equal("", await Names("?libraryId=other"));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync($"{Base}/admin/imports/remote?state=GONE", Ct)).StatusCode);

        var counts = await TestServer.JsonAsync(await admin.GetAsync($"{Base}/admin/imports/remote/counts?libraryId={libraryId}", Ct));
        Assert.Equal((1, 1, 2, 2, 0), (counts["failed"]!.GetValue<int>(), counts["downloading"]!.GetValue<int>(), counts["queued"]!.GetValue<int>(),
            counts["downloaded"]!.GetValue<int>(), counts["toDecide"]!.GetValue<int>()));
        Assert.Equal(0, (await TestServer.JsonAsync(await admin.GetAsync($"{Base}/admin/imports/remote/counts?libraryId=other", Ct)))["failed"]!.GetValue<int>());
        // a failed one waits for an admin
        var attention = await TestServer.JsonAsync(await admin.GetAsync($"{Base}/admin/libraries/attention", Ct));
        Assert.Equal(1, attention["all"]!["remoteImports"]!.GetValue<int>());
        Assert.Equal(1, attention["libraries"]![libraryId]!["remoteImports"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_library_without_an_import_folder_takes_no_picks()
    {
        var (remote, syncKey) = await RemoteAsync();
        await using var _ = remote;
        var (local, admin, libraryId, _) = await LocalAsync(remote);
        await using var __ = local;
        using var ___ = admin;
        (await admin.DeleteAsync($"{Base}/admin/imports/folders/{libraryId}", Ct)).EnsureSuccessStatusCode();
        var id = (await TestServer.JsonAsync(await admin.PostAsJsonAsync($"{Base}/admin/remote-servers",
            new { name = "Friend", kind = "STRIPWOLF", url = RemoteUrl, apiKey = syncKey, sync = false }, Ct)))["id"]!.GetValue<string>();
        Assert.Empty((await TestServer.JsonAsync(await admin.GetAsync($"{Base}/admin/imports/remote/targets", Ct))).AsArray());
        using var refused = await admin.PostAsJsonAsync($"{Base}/admin/imports/remote", new { remoteId = id, libraryId, seriesId = "x", bookIds = new[] { "y" } }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
    }

    [Fact]
    public void A_picked_book_goes_into_a_folder_named_after_its_series_under_a_free_name()
    {
        var root = Path.Combine(Path.GetTempPath(), "stripwolf-remote-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var folder = new ImportFolder { LibraryId = "L", Path = root };
            var book = new RemoteImport { Series = "Tintin: Cigars", FileName = "Tintin 04.cbz" };
            var byTitle = RemoteImportService.FreePath(folder, book);
            Assert.StartsWith("Tintin", byTitle, StringComparison.Ordinal);
            Assert.EndsWith("/Tintin 04.cbz", byTitle, StringComparison.Ordinal);
            Assert.DoesNotContain(":", byTitle, StringComparison.Ordinal);
            // the remote's folder name wins over the title; a one-shot stays at the top
            Assert.Equal("Tintin/Tintin 04.cbz", RemoteImportService.FreePath(folder, book with { Folder = "Tintin" }));
            Assert.Equal("Tintin 04.cbz", RemoteImportService.FreePath(folder, book with { Oneshot = true, Folder = "Tintin" }));
            // a name that is taken (or being downloaded) gets a number
            Directory.CreateDirectory(Path.Combine(root, "Tintin"));
            File.WriteAllText(Path.Combine(root, "Tintin", "Tintin 04.cbz"), "x");
            File.WriteAllText(Path.Combine(root, "Tintin", "Tintin 04 (2).cbz.part"), "x");
            Assert.Equal("Tintin/Tintin 04 (3).cbz", RemoteImportService.FreePath(folder, book with { Folder = "Tintin" }));
            // never out of the import folder, never a file that is no book
            Assert.DoesNotContain("..", RemoteImportService.FreePath(folder, book with { Folder = "..", FileName = "../../evil.cbz" }), StringComparison.Ordinal);
            Assert.Throws<ServiceException>(() => RemoteImportService.FreePath(folder, book with { FileName = "notes.txt" }));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
