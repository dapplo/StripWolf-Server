using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Application.Imports;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// Import folders (docs/imports.md): files put into a library's import folder are identified, placed into its write folder when the
/// server is sure (existing series, or a new one two sources agree on), wait for a decision otherwise, and can be undone, set aside
/// and have their kept originals deleted.
/// </summary>
public sealed class ImportTests
{
    private const string Base = "/api/stripwolf/v1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Setup(TestServer Server, HttpClient Admin, string LibraryId, string WritePath, string ImportPath) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Admin.Dispose();
            await Server.DisposeAsync();
        }
    }

    /// <summary>A server with library "Comics" (Alpha 1-2, Beta 1, Lonely), a write folder and an import folder</summary>
    private static async Task<Setup> StartAsync(string mode = "WHEN_SURE")
    {
        var server = new TestServer();
        server.Settings["StripWolf:ImportSettleSeconds"] = "0";
        // the test drives the rounds itself (ImportService.RunOnceAsync)
        TestComics.WriteLibrary(server.LibraryPath);
        using (var anonymous = server.Anonymous())
        using (var claim = new HttpRequestMessage(HttpMethod.Post, $"{Base}/claim"))
        {
            claim.Headers.Add("X-Komga-Email", TestServer.AdminEmail);
            claim.Headers.Add("X-Komga-Password", TestServer.AdminPassword);
            (await anonymous.SendAsync(claim, Ct)).EnsureSuccessStatusCode();
        }
        var admin = server.WithBasic(TestServer.AdminEmail, TestServer.AdminPassword);
        var writePath = Path.Combine(server.Root, "write");
        var library = await TestServer.JsonAsync(await admin.PostAsJsonAsync($"{Base}/admin/libraries", new { name = "Comics", root = server.LibraryPath, writePath }, Ct));
        var libraryId = library["id"]!.GetValue<string>();
        (await admin.PostAsync($"{Base}/admin/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await server.WaitForIdleAsync();
        var importPath = Path.Combine(server.Root, "import");
        await TestServer.JsonAsync(await admin.PutAsJsonAsync($"{Base}/admin/imports/folders/{libraryId}", new { path = importPath, mode }, Ct));
        return new Setup(server, admin, libraryId, writePath, importPath);
    }

    private static void Put(Setup setup, string relative, byte[] content)
    {
        var path = Path.Combine(setup.ImportPath, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-5));
    }

    private static async Task<JsonArray> RoundAsync(Setup setup, string? state = null)
    {
        await setup.Server.Services.GetRequiredService<ImportService>().RunOnceAsync(Ct);
        await setup.Server.WaitForIdleAsync();
        return (JsonArray)await TestServer.JsonAsync(await setup.Admin.GetAsync($"{Base}/admin/imports?state={state ?? ""}", Ct));
    }

    private static JsonNode Item(JsonArray items, string path) => items.Single(item => item!["path"]!.GetValue<string>() == path)!;

    private static byte[] Comic(int seed, string? comicInfo = null)
    {
        var entries = new List<(string, byte[])>
        {
            ("01.jpg", CoreTestFiles.Jpeg(300, 450, new SixLabors.ImageSharp.PixelFormats.Rgba32((byte)seed, 20, 30))),
            ("02.jpg", CoreTestFiles.Jpeg(300, 450)),
        };
        if (comicInfo is not null)
        {
            entries.Add(("ComicInfo.xml", Encoding.UTF8.GetBytes(comicInfo)));
        }
        var path = Path.GetTempFileName();
        try
        {
            CoreTestFiles.WriteZip(path, [.. entries]);
            return File.ReadAllBytes(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_book_of_an_existing_series_is_placed_and_can_be_undone()
    {
        await using var setup = await StartAsync();
        Put(setup, "alpha.003.cbz", Comic(3));

        var item = Item(await RoundAsync(setup), "alpha.003.cbz");

        Assert.Equal("PLACED", item["state"]!.GetValue<string>());
        // the series' title (from its ComicInfo), in its folder
        var placed = Path.Combine(setup.WritePath, "Alpha", "Alpha Saga 03.cbz");
        Assert.Equal(placed, item["placedPath"]!.GetValue<string>());
        Assert.True(File.Exists(placed));
        Assert.False(File.Exists(Path.Combine(setup.ImportPath, "alpha.003.cbz")));
        Assert.True(File.Exists(Path.Combine(setup.ImportPath, ImportService.ImportedFolderName, "alpha.003.cbz")));
        var bookId = item["bookId"]!.GetValue<string>();
        var book = await TestServer.JsonAsync(await setup.Admin.GetAsync($"{Base}/books/{bookId}", Ct));
        Assert.Equal("Alpha Saga", book["seriesTitle"]!.GetValue<string>());
        var operations = (JsonArray)await TestServer.JsonAsync(await setup.Admin.GetAsync($"{Base}/admin/imports/{item["id"]}/operations", Ct));
        Assert.Equal(["COPY", "MOVE"], operations.Select(operation => operation!["kind"]!.GetValue<string>()));

        var undone = await TestServer.JsonAsync(await setup.Admin.PostAsync($"{Base}/admin/imports/{item["id"]}/undo", null, Ct));

        Assert.Equal("NEEDS_DECISION", undone["state"]!.GetValue<string>());
        Assert.Equal("HELD", undone["reason"]!.GetValue<string>());
        Assert.True(undone["held"]!.GetValue<bool>());
        Assert.False(File.Exists(placed));
        Assert.True(File.Exists(Path.Combine(setup.ImportPath, "alpha.003.cbz")));
        Assert.Equal(HttpStatusCode.NotFound, (await setup.Admin.GetAsync($"{Base}/books/{bookId}", Ct)).StatusCode);

        // a held file stays put on later rounds, until an admin places it
        Assert.Equal("NEEDS_DECISION", Item(await RoundAsync(setup), "alpha.003.cbz")["state"]!.GetValue<string>());
        var again = await TestServer.JsonAsync(await setup.Admin.PostAsJsonAsync($"{Base}/admin/imports/{item["id"]}/place", new { number = "3" }, Ct));
        Assert.Equal("PLACED", again["state"]!.GetValue<string>());
        Assert.True(File.Exists(placed));
    }

    [Fact]
    public async Task A_new_series_needs_two_sources_or_a_decision()
    {
        await using var setup = await StartAsync();
        // the file name alone names a series the library does not have: it waits
        Put(setup, "Gamma Ray 01.cbz", Comic(11));
        // folder and file name agree: a new series folder is made
        Put(setup, "Saga/saga_vol_01.cbz", Comic(12));

        var items = await RoundAsync(setup);

        var gamma = Item(items, "Gamma Ray 01.cbz");
        Assert.Equal("NEEDS_DECISION", gamma["state"]!.GetValue<string>());
        Assert.Equal("ONE_SOURCE", gamma["reason"]!.GetValue<string>());
        Assert.Equal("Gamma Ray", gamma["target"]!["series"]!.GetValue<string>());
        var saga = Item(items, "Saga/saga_vol_01.cbz");
        Assert.Equal("PLACED", saga["state"]!.GetValue<string>());
        Assert.True(File.Exists(Path.Combine(setup.WritePath, "Saga", "Saga 01.cbz")));
        // the emptied folder of the import folder is removed
        Assert.False(Directory.Exists(Path.Combine(setup.ImportPath, "Saga")));

        var placed = await TestServer.JsonAsync(await setup.Admin.PostAsJsonAsync($"{Base}/admin/imports/{gamma["id"]}/place", new { newSeries = "Gamma Ray", title = "Der Anfang" }, Ct));
        Assert.Equal("PLACED", placed["state"]!.GetValue<string>());
        Assert.True(File.Exists(Path.Combine(setup.WritePath, "Gamma Ray", "Gamma Ray 01 - Der Anfang.cbz")));
    }

    [Fact]
    public async Task Duplicates_wait_and_files_can_be_set_aside()
    {
        await using var setup = await StartAsync();
        // the very file the library has
        Put(setup, "copy.cbz", File.ReadAllBytes(Path.Combine(setup.Server.LibraryPath, "Alpha", "Alpha 001.cbz")));
        Put(setup, "broken.cbz", Encoding.UTF8.GetBytes("not a zip at all"));
        Put(setup, "notes.txt", Encoding.UTF8.GetBytes("ignored"));
        Put(setup, "half.cbz.part", Comic(1));

        var items = await RoundAsync(setup);

        Assert.Equal(2, items.Count);
        var copy = Item(items, "copy.cbz");
        Assert.Equal("DUPLICATE", copy["state"]!.GetValue<string>());
        Assert.Equal("SAME_FILE", copy["reason"]!.GetValue<string>());
        Assert.NotNull(copy["duplicateBookId"]);
        var broken = Item(items, "broken.cbz");
        Assert.Equal("FAILED", broken["state"]!.GetValue<string>());

        var discarded = await TestServer.JsonAsync(await setup.Admin.PostAsync($"{Base}/admin/imports/{broken["id"]}/discard", null, Ct));
        Assert.Equal("DISCARDED", discarded["state"]!.GetValue<string>());
        Assert.True(File.Exists(Path.Combine(setup.ImportPath, ImportService.RejectedFolderName, "broken.cbz")));
        Assert.False(File.Exists(Path.Combine(setup.ImportPath, "broken.cbz")));
    }

    [Fact]
    public async Task Ask_mode_waits_and_kept_originals_can_be_deleted_now()
    {
        await using var setup = await StartAsync("ASK");
        Put(setup, "Beta/Beta 2.cbz", Comic(21));

        var item = Item(await RoundAsync(setup), "Beta/Beta 2.cbz");
        Assert.Equal("READY", item["state"]!.GetValue<string>());
        Assert.Equal("ASK_MODE", item["reason"]!.GetValue<string>());

        var placed = await TestServer.JsonAsync(await setup.Admin.PostAsync($"{Base}/admin/imports/{item["id"]}/place", null, Ct));
        Assert.Equal("PLACED", placed["state"]!.GetValue<string>());
        Assert.True(placed["originalKept"]!.GetValue<bool>());
        var folders = (JsonArray)await TestServer.JsonAsync(await setup.Admin.GetAsync($"{Base}/admin/imports/folders", Ct));
        Assert.Equal(1, folders[0]!["originals"]!.GetValue<int>());

        var deleted = await TestServer.JsonAsync(await setup.Admin.PostAsync($"{Base}/admin/imports/originals/delete?libraryId={setup.LibraryId}", null, Ct));

        Assert.Equal(1, deleted["deleted"]!.GetValue<int>());
        Assert.False(Directory.Exists(Path.Combine(setup.ImportPath, ImportService.ImportedFolderName, "Beta")));
        // undo still works: the placed file goes back
        var undone = await TestServer.JsonAsync(await setup.Admin.PostAsync($"{Base}/admin/imports/{item["id"]}/undo", null, Ct));
        Assert.Equal("NEEDS_DECISION", undone["state"]!.GetValue<string>());
        Assert.True(File.Exists(Path.Combine(setup.ImportPath, "Beta", "Beta 2.cbz")));
    }

    [Fact]
    public async Task The_import_folder_may_not_overlap_a_library_and_only_admins_see_it()
    {
        await using var setup = await StartAsync();

        var inside = await setup.Admin.PutAsJsonAsync($"{Base}/admin/imports/folders/{setup.LibraryId}", new { path = Path.Combine(setup.Server.LibraryPath, "inbox") }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, inside.StatusCode);
        var write = await setup.Admin.PutAsJsonAsync($"{Base}/admin/imports/folders/{setup.LibraryId}", new { path = setup.WritePath }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, write.StatusCode);

        using var anonymous = setup.Server.Anonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Base}/admin/imports", Ct)).StatusCode);
    }
}
