using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Remotes;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// Missing books (docs/missing-books.md): the gaps of the local series, the look-up on a remote StripWolf Server and on the same server
/// through its Komga API, the decisions of an admin and the retrieval into the import folder
/// </summary>
public sealed class MissingBooksServerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Base = "/api/stripwolf/v1";
    private const string Missing = Base + "/admin/missing-books";

    /// <summary>Books of a series; the sizes differ per server, so no book is the same file</summary>
    private static void WriteSeries(string root, string folder, int width, params string[] files)
    {
        Directory.CreateDirectory(Path.Combine(root, folder));
        for (var i = 0; i < files.Length; i++)
        {
            CoreTestFiles.WriteZip(Path.Combine(root, folder, files[i]), [("1.jpg", CoreTestFiles.Jpeg(width + i, 300))]);
        }
    }

    private static async Task<(TestServer Server, HttpClient Admin, string LibraryId)> ServerAsync(Action<string> write, HttpMessageHandler? remote = null)
    {
        var server = new TestServer();
        if (remote is not null)
        {
            server.ExtraServices = services => services.AddSingleton(new RemoteTransport(remote));
        }
        write(server.LibraryPath);
        var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var writePath = Path.Combine(server.Root, "write");
        Directory.CreateDirectory(writePath);
        var library = await TestServer.JsonAsync(await admin.PostAsJsonAsync($"{Base}/admin/libraries", new { name = "Comics", root = server.LibraryPath, writePath }, Ct));
        await server.WaitForIdleAsync();
        return (server, admin, library["id"]!.GetValue<string>());
    }

    private static async Task<JsonNode> ListAsync(HttpClient admin, string query = "") => await TestServer.JsonAsync(await admin.GetAsync(Missing + query, Ct));

    private static int[] Numbers(JsonNode? array, string? property = null) =>
        array!.AsArray().Select(item => (property is null ? item : item![property])!.GetValue<int>()).ToArray();

    /// <summary>Waits until the look-up in the background has reached every series</summary>
    private static async Task<JsonNode> LookedUpAsync(HttpClient admin)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            var list = await ListAsync(admin);
            if (list["toCheck"]!.GetValue<int>() == 0 && !list["series"]!.AsArray().Any(series => series!["checking"]!.GetValue<bool>()))
            {
                return list;
            }
            Assert.True(DateTime.UtcNow < deadline, "the look-up did not end: " + list.ToJsonString());
            await Task.Delay(100, Ct);
        }
    }

    [Fact]
    public async Task Gaps_are_listed_and_an_admin_decides_about_them()
    {
        var (server, admin, libraryId) = await ServerAsync(root =>
        {
            WriteSeries(root, "Bakelandt", 200, "Bakelandt - 01 - Een.cbz", "Bakelandt - 02 - Twee.cbz", "Bakelandt - 05 - Vijf.cbz", "Bakelandt - S01 - Extra.cbz");
            WriteSeries(root, "Whole", 200, "Whole 01.cbz", "Whole 02.cbz");
            WriteSeries(root, "Reading order", 200, "Alpha 001.cbz", "Beta 200.cbz", "Gamma 703.cbz");
        });
        await using var _ = server;
        using var __ = admin;

        var list = await ListAsync(admin);
        var series = Assert.Single(list["series"]!.AsArray())!;
        // the special has no number of its own: its position in the series does not count
        Assert.Equal(("Bakelandt", 1, 5, 4), (series["title"]!.GetValue<string>(), series["first"]!.GetValue<int>(), series["last"]!.GetValue<int>(), series["books"]!.GetValue<int>()));
        Assert.Equal([3, 4], Numbers(series["missing"]));
        Assert.Empty(list["remotes"]!.AsArray());
        var id = series["seriesId"]!.GetValue<string>();
        Assert.Single((await ListAsync(admin, "?library_id=" + libraryId))["series"]!.AsArray());

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"{Missing}/{id}", new { complete = false, ignored = new[] { 4, 4 } }, Ct)).StatusCode);
        series = Assert.Single((await ListAsync(admin))["series"]!.AsArray())!;
        Assert.Equal([3], Numbers(series["missing"]));
        Assert.Equal([4], Numbers(series["ignored"]));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"{Missing}/{id}", new { complete = true }, Ct)).StatusCode);
        series = Assert.Single((await ListAsync(admin))["series"]!.AsArray())!;
        Assert.True(series["complete"]!.GetValue<bool>());
        Assert.Empty(series["missing"]!.AsArray());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"{Missing}/{id}", new { complete = false }, Ct)).StatusCode);
        list = await ListAsync(admin);
        Assert.Equal([3, 4], Numbers(list["series"]![0]!["missing"]));

        // the series page's part: one series, also one without gaps or whose numbers do not run on
        var titles = (await TestServer.JsonAsync(await admin.GetAsync($"{Base}/series?unpaged=true", Ct)))["content"]!.AsArray()
            .ToDictionary(item => item!["metadata"]!["title"]!.GetValue<string>(), item => item!["id"]!.GetValue<string>());
        var one = await TestServer.JsonAsync(await admin.GetAsync($"{Missing}/{id}", Ct));
        Assert.Equal([3, 4], Numbers(one["numbers"]!["missing"]));
        Assert.False(one["complete"]!.GetValue<bool>());
        Assert.Null(one["catalogue"]);
        var whole = await TestServer.JsonAsync(await admin.GetAsync($"{Missing}/{titles["Whole"]}", Ct));
        Assert.Empty(whole["numbers"]!["missing"]!.AsArray());
        Assert.Equal(2, whole["numbers"]!["last"]!.GetValue<int>());
        Assert.Null((await TestServer.JsonAsync(await admin.GetAsync($"{Missing}/{titles["Reading order"]}", Ct)))["numbers"]);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"{Missing}/{titles["Whole"]}", new { complete = true }, Ct)).StatusCode);
        Assert.True((await TestServer.JsonAsync(await admin.GetAsync($"{Missing}/{titles["Whole"]}", Ct)))["complete"]!.GetValue<bool>());
        Assert.Single((await ListAsync(admin))["series"]!.AsArray());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"{Missing}/nope", Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"{Missing}/{id}", new { complete = false, ignored = new[] { 0 } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync($"{Missing}/nope", new { complete = true }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"{Missing}/nope/check", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync(Missing + "?library_id=nope", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"{Missing}/{id}/retrieve", new { books = Array.Empty<object>() }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Missing_books_are_found_on_a_remote_and_retrieved_into_the_import_folder()
    {
        var (remote, remoteAdmin, remoteLibrary) = await ServerAsync(root =>
        {
            // 3 is missing here; 6 is newer; 20 a jump; "Extra" stands at a position, not at a number; 2 is here in another file
            WriteSeries(root, "De Bakelandt", 400, "Bakelandt - 02 - Twee.cbz", "Bakelandt - 03 - Drie.cbz", "Bakelandt - 06 - Zes.cbz", "Bakelandt - 20 - Later.cbz",
                "Bakelandt - Extra.cbz");
            WriteSeries(root, "Bakelandt Integraal", 500, "Bakelandt Integraal - 04 - Bundel.cbz");
        });
        await using var _ = remote;
        using var __ = remoteAdmin;
        await TestServer.JsonAsync(await remoteAdmin.PutAsJsonAsync($"{Base}/admin/remotes/settings",
            new { downloadBytesPerSecond = 0, uploadBytesPerSecond = 0, sharedLibraryIds = new[] { remoteLibrary } }, Ct));
        await TestServer.JsonAsync(await remoteAdmin.PostAsJsonAsync($"{Base}/admin/users",
            new { email = "sync@example.com", password = "sync-password-1", roles = new[] { "SERVER_SYNC" }, sharedLibraries = new { all = true, libraryIds = Array.Empty<string>() } }, Ct));
        using var basic = remote.WithBasic("sync@example.com", "sync-password-1");
        var syncKey = (await TestServer.JsonAsync(await basic.PostAsJsonAsync($"{Base}/users/me/api-keys", new { comment = "sync" }, Ct)))["key"]!.GetValue<string>();

        var (local, admin, libraryId) = await ServerAsync(
            root => WriteSeries(root, "Bakelandt, De", 200, "Bakelandt - 01 - Een.cbz", "Bakelandt - 02 - Twee.cbz", "Bakelandt - 05 - Vijf.cbz"), remote.Server.CreateHandler());
        await using var ___ = local;
        using var ____ = admin;

        // a new remote server is looked at by itself
        var remoteId = (await TestServer.JsonAsync(await admin.PostAsJsonAsync($"{Base}/admin/remote-servers",
            new { name = "Friend", kind = "STRIPWOLF", url = "http://remote.example", apiKey = syncKey, sync = false }, Ct)))["id"]!.GetValue<string>();
        var list = await LookedUpAsync(admin);
        Assert.Null(Assert.Single(list["remotes"]!.AsArray())!["problem"]);
        var series = Assert.Single(list["series"]!.AsArray())!;
        Assert.Equal([3, 4], Numbers(series["missing"]));
        Assert.Equal([3, 6], Numbers(series["found"], "number"));
        Assert.NotNull(series["checkedDate"]);
        Assert.Null(series["error"]);
        var id = series["seriesId"]!.GetValue<string>();
        var book = series["found"]![0]!;
        Assert.Equal((remoteId, "Bakelandt - 03 - Drie.cbz"), (book["remoteId"]!.GetValue<string>(), book["fileName"]!.GetValue<string>()));
        Assert.Equal("Comics", book["remoteLibrary"]!.GetValue<string>());
        var body = new { books = new[] { new { remoteId, bookId = book["bookId"]!.GetValue<string>() } } };

        // retrieving needs an import folder
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"{Missing}/{id}/retrieve", body, Ct)).StatusCode);
        var importPath = Path.Combine(local.Root, "inbox");
        await TestServer.JsonAsync(await admin.PutAsJsonAsync($"{Base}/admin/imports/folders/{libraryId}", new { path = importPath, mode = "WHEN_SURE" }, Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsJsonAsync($"{Missing}/{id}/retrieve", new { books = new[] { new { remoteId, bookId = "nope" } } }, Ct)).StatusCode);
        var added = Assert.Single((await TestServer.JsonAsync(await admin.PostAsJsonAsync($"{Missing}/{id}/retrieve", body, Ct))).AsArray())!;
        // the series here gives the folder its name, so the import finds it
        Assert.Equal(series["title"]!.GetValue<string>(), added["series"]!.GetValue<string>());

        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!File.Exists(Path.Combine(importPath, series["title"]!.GetValue<string>(), "Bakelandt - 03 - Drie.cbz")))
        {
            Assert.True(DateTime.UtcNow < deadline, "the download did not end");
            await Task.Delay(100, Ct);
        }

        // once the book is in the library the gap is closed
        WriteSeries(local.LibraryPath, "Bakelandt, De", 400, "Bakelandt - 03 - Drie.cbz");
        (await admin.PostAsync($"{Base}/admin/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await local.WaitForIdleAsync();
        series = Assert.Single((await ListAsync(admin))["series"]!.AsArray())!;
        Assert.Equal([4], Numbers(series["missing"]));
        Assert.Equal([6], Numbers(series["found"], "number"));

        // "Check now" sees what came to the remote since
        WriteSeries(remote.LibraryPath, "De Bakelandt", 600, "Bakelandt - 04 - Vier.cbz");
        (await remoteAdmin.PostAsync($"{Base}/admin/libraries/{remoteLibrary}/scan", null, Ct)).EnsureSuccessStatusCode();
        await remote.WaitForIdleAsync();
        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync($"{Missing}/{id}/check", null, Ct)).StatusCode);
        await local.WaitForIdleAsync();
        list = await LookedUpAsync(admin);
        Assert.Equal([4, 6], Numbers(list["series"]![0]!["found"], "number"));

        // the series page's part says the same
        var one = await TestServer.JsonAsync(await admin.GetAsync($"{Missing}/{id}", Ct));
        Assert.Equal([4, 6], Numbers(one["numbers"]!["found"], "number"));
        Assert.Equal("Friend", one["remotes"]![0]!["name"]!.GetValue<string>());

        // with 4 here too nothing is missing: a look-up someone asks for still finds the newer book, and the list keeps the series for it
        WriteSeries(local.LibraryPath, "Bakelandt, De", 600, "Bakelandt - 04 - Vier.cbz");
        (await admin.PostAsync($"{Base}/admin/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await local.WaitForIdleAsync();
        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync($"{Missing}/{id}/check", null, Ct)).StatusCode);
        await local.WaitForIdleAsync();
        list = await LookedUpAsync(admin);
        Assert.Empty(list["series"]![0]!["missing"]!.AsArray());
        Assert.Equal([6], Numbers(list["series"]![0]!["found"], "number"));

        // the remote's books go with it
        (await admin.DeleteAsync($"{Base}/admin/remote-servers/{remoteId}", Ct)).EnsureSuccessStatusCode();
        Assert.Empty((await ListAsync(admin))["series"]!.AsArray());
        Assert.Empty((await TestServer.JsonAsync(await admin.GetAsync($"{Missing}/{id}", Ct)))["numbers"]!["found"]!.AsArray());
    }

    [Fact]
    public async Task A_remote_that_does_not_answer_is_named_and_the_series_stays_due()
    {
        var (server, admin, _) = await ServerAsync(root => WriteSeries(root, "Turbo", 200, "Turbo 01.cbz", "Turbo 02.cbz", "Turbo 04.cbz"), new Unreachable());
        await using var _ = server;
        using var __ = admin;
        await TestServer.JsonAsync(await admin.PostAsJsonAsync($"{Base}/admin/remote-servers",
            new { name = "Friend", kind = "KOMGA", url = "http://remote.example", apiKey = "key", sync = false }, Ct));
        await server.WaitForIdleAsync();
        var list = await ListAsync(admin);
        Assert.NotNull(Assert.Single(list["remotes"]!.AsArray())!["problem"]);
        Assert.Equal(1, list["toCheck"]!.GetValue<int>());
        Assert.Null(list["series"]![0]!["checkedDate"]);
    }

    private sealed class Unreachable : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => throw new HttpRequestException("no route to host");
    }
}
