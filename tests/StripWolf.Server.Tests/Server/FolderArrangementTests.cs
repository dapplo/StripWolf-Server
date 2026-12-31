using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Domain;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>Moving the files of a library into a structure, and back (docs/folder-structure.md, "Arranging the files")</summary>
public sealed class FolderArrangementTests : IDisposable
{
    private const string Base = "/api/stripwolf/v1";
    private readonly TestServer _server = new();
    private HttpClient _admin = null!;
    private string _libraryId = "";
    private int _files;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Url => $"{Base}/admin/libraries/{_libraryId}/arrangement";

    private string Root => _server.LibraryPath;

    public void Dispose()
    {
        _admin?.Dispose();
        _server.Dispose();
    }

    private async Task StartAsync(bool writable = true)
    {
        Comic("Lanfeust/Lanfeust 01.cbz");
        Comic("Lanfeust/Lanfeust 02.cbz");
        Comic("Arleston, Christophe/Lanfeust/Lanfeust 10.cbz");
        Comic("Marvel/X-Men/X-Men 01.cbz", "<Writer>Chris Claremont</Writer>");
        Comic("Marvel/X-Men/X-Men 02.cbz");
        Comic("Green Lantern/v2/001-050/Green Lantern 001.cbz");
        Comic("Green Lantern/v2/051-100/Green Lantern 051.cbz");
        Comic("Saga/Saga 01.cbz");
        Comic("Saga 02.cbz");
        File.WriteAllText(Path.Combine(Root, "Marvel/X-Men/notes.txt"), "beside the books");
        _admin = _server.WithApiKey(await UploadServer.ClaimAndKeyAsync(_server));
        using var created = await _admin.PostAsJsonAsync($"{Base}/admin/libraries",
            new { name = "Comics", root = Root, writable, importBarcodeIsbn = false, watchForChanges = false }, Ct);
        _libraryId = (await TestServer.JsonAsync(created))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(_server);
        await RulesAsync(new() { ["Arleston, Christophe"] = "AUTHOR", ["Green Lantern/v2"] = "SERIES" });
    }

    private void Comic(string path, string comicInfo = "")
    {
        var file = Path.Combine(Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var number = ++_files;
        var entries = new List<(string, byte[])> { ("01.jpg", CoreTestFiles.Jpeg(300, 450 + number)) };
        if (comicInfo.Length > 0)
        {
            entries.Add(("ComicInfo.xml", System.Text.Encoding.UTF8.GetBytes($"<?xml version=\"1.0\"?><ComicInfo>{comicInfo}</ComicInfo>")));
        }
        CoreTestFiles.WriteZip(file, entries);
        File.SetLastWriteTimeUtc(file, new DateTime(2024, 1, 1, 0, 0, number, DateTimeKind.Utc));
    }

    private async Task RulesAsync(Dictionary<string, string> marks, Dictionary<int, string[]>? levels = null)
    {
        using var saved = await _admin.PutAsJsonAsync($"{Base}/admin/libraries/{_libraryId}/folder-rules", new { levels = levels ?? [], marks }, Ct);
        Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
        await DocumentTests.SettleAsync(_server);
    }

    private async Task<string> MarksAsync() =>
        (await TestServer.JsonAsync(await _admin.GetAsync($"{Base}/admin/libraries/{_libraryId}/folder-rules", Ct)))["rules"]!["marks"]!.ToJsonString();

    private async Task<JsonNode> PlanAsync(string target) => await TestServer.JsonAsync(await _admin.GetAsync($"{Url}/plan?target={target}", Ct));

    private static string Moves(JsonNode plan) =>
        string.Join(" | ", plan["moves"]!.AsArray().Select(move => $"{move!["from"]} > {move["to"]} {move["books"]}{(move["joins"] is null ? "" : " joins")}"));

    private async Task<HttpStatusCode> PostAsync(string url, object? body = null)
    {
        using var response = await _admin.PostAsJsonAsync(url, body ?? new { }, Ct);
        await DocumentTests.SettleAsync(_server);
        return response.StatusCode;
    }

    private async Task<HttpStatusCode> ApproveAsync(string target, params string[] leaveOut) =>
        await PostAsync(Url, new { target, token = (await PlanAsync(target))["token"]!.GetValue<string>(), leaveOut });

    private async Task<JsonNode> RunAsync() => (await TestServer.JsonAsync(await _admin.GetAsync(Url, Ct)))["runs"]![0]!;

    private async Task ScanAsync()
    {
        (await _admin.PostAsync($"{Base}/admin/libraries/{_libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(_server);
    }

    private List<string> FilesOnDisk() => Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(Root, file)).Order(StringComparer.Ordinal).ToList();

    /// <summary>Everything a user sees of the books: id, path, series id and title, read page</summary>
    private async Task<Dictionary<string, (string Path, string Series, string Title, int Page)>> BooksAsync() =>
        (await TestServer.JsonAsync(await _admin.GetAsync($"{Base}/books?unpaged=true", Ct)))["content"]!.AsArray().Where(book => !book!["deleted"]!.GetValue<bool>())
            .ToDictionary(book => book!["id"]!.GetValue<string>(), book => (Path.GetRelativePath(Root, book!["url"]!.GetValue<string>()), book["seriesId"]!.GetValue<string>(),
                book["seriesTitle"]!.GetValue<string>(), book["readProgress"]?["page"]?.GetValue<int>() ?? 0));

    private async Task<string> IdOfAsync(string path) => (await BooksAsync()).Single(book => book.Value.Path == path).Key;

    private async Task ReadAsync(string id) => (await _admin.PatchAsJsonAsync($"{Base}/books/{id}/read-progress", new { completed = true }, Ct)).EnsureSuccessStatusCode();

    [Fact]
    public async Task A_series_whose_parts_are_told_by_their_depth_stays_one_in_its_new_place()
    {
        await StartAsync();
        // three levels: group / series / part; two levels: group / series
        await RulesAsync([], new() { [3] = ["GROUP", "SERIES"] });
        var before = await BooksAsync();
        Assert.Contains("Green Lantern/v2 > Green Lantern - V2 2", Moves(await PlanAsync("SERIES")), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Accepted, await ApproveAsync("SERIES"));
        await ScanAsync();
        var after = await BooksAsync();
        var parts = after.Where(book => book.Value.Path.StartsWith("Green Lantern - V2/", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, parts.Count);
        Assert.All(parts, book => Assert.Equal(before[book.Key].Series, book.Value.Series));
        Assert.Contains("\"Green Lantern - V2\":\"SERIES\"", await MarksAsync(), StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.Accepted, await PostAsync($"{Url}/{(await RunAsync())["id"]}/undo"));
        Assert.Equal("{}", await MarksAsync());
        Assert.Equal(before[parts[0].Key], (await BooksAsync())[parts[0].Key]);
    }

    [Fact]
    public async Task Approved_series_move_with_everything_known_about_them_and_come_back()
    {
        await StartAsync();
        var disk = FilesOnDisk();
        var marks = await MarksAsync();
        // "Saga 02" lies loose in the root and was put in its series
        var before = await BooksAsync();
        var (lanfeust, xmen, saga) = (await IdOfAsync("Arleston, Christophe/Lanfeust/Lanfeust 10.cbz"), await IdOfAsync("Marvel/X-Men/X-Men 01.cbz"), await IdOfAsync("Saga 02.cbz"));
        var sagaSeries = before[await IdOfAsync("Saga/Saga 01.cbz")].Series;
        Assert.Equal(HttpStatusCode.OK, await PostAsync($"{Base}/admin/books/move", new { bookIds = new[] { saga }, seriesId = sagaSeries }));
        foreach (var id in new[] { lanfeust, xmen, saga })
        {
            await ReadAsync(id);
        }
        (await _admin.PatchAsJsonAsync($"{Base}/series/{before[xmen].Series}/metadata", new { title = "The X-Men", titleLock = true }, Ct)).EnsureSuccessStatusCode();
        before = await BooksAsync();

        var plan = await PlanAsync("SERIES");
        Assert.Equal("Arleston, Christophe/Lanfeust > Lanfeust 1 joins | Green Lantern/v2 > Green Lantern - V2 2 | Marvel/X-Men > X-Men 2 | Saga > Saga 1", Moves(plan));
        Assert.Equal(HttpStatusCode.Conflict, await PostAsync(Url, new { target = "SERIES", token = "another" }));
        Assert.Equal(disk, FilesOnDisk());
        Assert.Equal(HttpStatusCode.Accepted, await ApproveAsync("SERIES"));

        string[] moved = ["Green Lantern - V2/001-050/Green Lantern 001.cbz", "Green Lantern - V2/051-100/Green Lantern 051.cbz", "Lanfeust/Lanfeust 01.cbz",
            "Lanfeust/Lanfeust 02.cbz", "Lanfeust/Lanfeust 10.cbz", "Saga/Saga 01.cbz", "Saga/Saga 02.cbz", "X-Men/X-Men 01.cbz", "X-Men/X-Men 02.cbz", "X-Men/notes.txt"];
        Assert.Equal(moved.Order(StringComparer.Ordinal), FilesOnDisk());
        Assert.False(Directory.Exists(Path.Combine(Root, "Marvel")));
        await CheckMovedAsync();
        // a scan has nothing to add
        await ScanAsync();
        await CheckMovedAsync();
        Assert.Equal("", Moves(await PlanAsync("SERIES")));
        Assert.Contains("\"Green Lantern - V2\":\"SERIES\"", await MarksAsync(), StringComparison.Ordinal);
        // the author folder is gone, but not the writer it gave the book
        var book = await TestServer.JsonAsync(await _admin.GetAsync($"{Base}/books/{lanfeust}", Ct));
        Assert.Equal("Christophe Arleston", book["metadata"]!["authors"]![0]!["name"]!.GetValue<string>());

        var run = await RunAsync();
        Assert.Equal((4, 4, true), (run["series"]!.GetValue<int>(), run["moved"]!.GetValue<int>(), run["canUndo"]!.GetValue<bool>()));
        Assert.Equal(HttpStatusCode.Accepted, await PostAsync($"{Url}/{run["id"]}/undo"));
        Assert.Equal(disk, FilesOnDisk());
        Assert.Equal(marks, await MarksAsync());
        await ScanAsync();
        var after = await BooksAsync();
        Assert.Equal(before.Keys.Order(StringComparer.Ordinal), after.Keys.Order(StringComparer.Ordinal));
        Assert.All(before, entry => Assert.Equal((entry.Value.Path, entry.Value.Page), (after[entry.Key].Path, after[entry.Key].Page)));
        // only the series that had gone into another one is a new one
        Assert.All(before.Where(entry => entry.Key != lanfeust), entry => Assert.Equal(entry.Value, after[entry.Key]));
        Assert.NotEqual(after[await IdOfAsync("Lanfeust/Lanfeust 01.cbz")].Series, after[lanfeust].Series);
        run = await RunAsync();
        Assert.Equal((0, 4, false), (run["moved"]!.GetValue<int>(), run["undone"]!.GetValue<int>(), run["canUndo"]!.GetValue<bool>()));

        async Task CheckMovedAsync()
        {
            var now = await BooksAsync();
            Assert.Equal(before.Keys.Order(StringComparer.Ordinal), now.Keys.Order(StringComparer.Ordinal));
            Assert.All(before, entry => Assert.Equal((entry.Value.Page, true), (now[entry.Key].Page, File.Exists(Path.Combine(Root, now[entry.Key].Path)))));
            Assert.Equal(("X-Men/X-Men 01.cbz", before[xmen].Series, "The X-Men"), (now[xmen].Path, now[xmen].Series, now[xmen].Title));
            Assert.Equal(("Saga/Saga 02.cbz", sagaSeries), (now[saga].Path, now[saga].Series));
            Assert.Equal(now[await IdOfAsync("Lanfeust/Lanfeust 01.cbz")].Series, now[lanfeust].Series);
            Assert.Equal(4, now.Values.Select(entry => entry.Series).Distinct().Count());
        }
    }

    [Fact]
    public async Task A_run_the_server_was_killed_in_is_finished_by_the_next_scan()
    {
        await StartAsync();
        var before = await BooksAsync();
        var arrangements = _server.Services.GetRequiredService<IFolderArrangementRepository>();
        MovedFile File_(string name) => new($"Marvel/X-Men/{name}", $"X-Men/{name}", before.Single(book => book.Value.Path == $"Marvel/X-Men/{name}").Key);
        var (first, second) = (File_("X-Men 01.cbz"), File_("X-Men 02.cbz"));
        await arrangements.CreateAsync(_libraryId, FolderTarget.Series,
            [new SeriesMove(0, before[first.BookId!].Series, "X-Men", "Marvel/X-Men", "X-Men", SeriesMoveStates.Moving, [first, second])], Ct);
        Directory.CreateDirectory(Path.Combine(Root, "X-Men"));
        File.Move(Path.Combine(Root, first.Source), Path.Combine(Root, first.Target));

        await ScanAsync();

        var after = await BooksAsync();
        Assert.Equal(before.Count, after.Count);
        Assert.Equal((first.Target, second.Target), (after[first.BookId!].Path, after[second.BookId!].Path));
        Assert.Equal(before[first.BookId!].Series, after[first.BookId!].Series);
        Assert.Equal(before[first.BookId!].Series, after[second.BookId!].Series);
        Assert.Equal(1, (await RunAsync())["moved"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_series_whose_new_place_is_taken_on_the_disk_stays_whole()
    {
        await StartAsync();
        // not known to the library: it came after the last scan
        Comic("X-Men/X-Men 02.cbz");
        var left = (await PlanAsync("SERIES"))["moves"]!.AsArray().Single(move => move!["from"]!.GetValue<string>().StartsWith("Green", StringComparison.Ordinal))!["seriesId"]!.GetValue<string>();
        Assert.Equal(HttpStatusCode.Accepted, await ApproveAsync("SERIES", left));
        Assert.True(File.Exists(Path.Combine(Root, "Marvel/X-Men/X-Men 01.cbz")));
        Assert.True(File.Exists(Path.Combine(Root, "Marvel/X-Men/X-Men 02.cbz")));
        Assert.True(File.Exists(Path.Combine(Root, "Green Lantern/v2/001-050/Green Lantern 001.cbz")));
        Assert.True(File.Exists(Path.Combine(Root, "Lanfeust/Lanfeust 10.cbz")));
        var run = await RunAsync();
        Assert.Equal((2, 1), (run["series"]!.GetValue<int>(), run["moved"]!.GetValue<int>()));
        Assert.Equal("NAME_TAKEN", run["problems"]![0]!["problem"]!.GetValue<string>());
    }

    [Fact]
    public async Task New_series_follow_the_structure_by_author()
    {
        await StartAsync();
        using (var saved = await _admin.PutAsJsonAsync(Url, new { target = "AUTHOR_SERIES" }, Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
        }
        // the top folders cannot be a series each now
        using (var refused = await _admin.PutAsJsonAsync($"{Base}/admin/libraries/{_libraryId}/folder-rules", new { levels = new Dictionary<int, string[]> { [2] = ["SERIES"] }, marks = new { } }, Ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        }
        async Task<string> StoreAsync(string series, string writer)
        {
            var file = Path.Combine(_server.Root, "incoming.cbz");
            CoreTestFiles.WriteZip(file, [("01.jpg", CoreTestFiles.Jpeg(300, 700 + ++_files)),
                ("ComicInfo.xml", System.Text.Encoding.UTF8.GetBytes($"<?xml version=\"1.0\"?><ComicInfo>{writer}</ComicInfo>"))]);
            var library = await _server.Services.GetRequiredService<ILibraryRepository>().GetAsync(_libraryId, LibraryAccess.All, Ct);
            var stored = await _server.Services.GetRequiredService<UploadService>().StoreSyncedAsync(library!, series, null, series + " 7.cbz", file, new FileInfo(file).Length, null, Ct);
            await DocumentTests.SettleAsync(_server);
            return (await BooksAsync())[stored.BookId].Path;
        }

        Assert.Equal("Arleston, Christophe/Ythaq/Ythaq 7.cbz", await StoreAsync("Ythaq", "<Writer>Christophe Arleston</Writer>"));
        Assert.Equal("Jean Van Hamme/XIII/XIII 7.cbz", await StoreAsync("XIII", "<Writer>Jean Van Hamme</Writer>"));
        Assert.Equal("Nobody/Nobody 7.cbz", await StoreAsync("Nobody", ""));
        // a series that is there keeps its folder
        Assert.Equal("Saga/Saga 7.cbz", await StoreAsync("Saga", "<Writer>Brian K. Vaughan</Writer>"));
        Assert.Contains("Marvel/X-Men > Chris Claremont/X-Men 2", Moves(await PlanAsync("AUTHOR_SERIES")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_read_only_library_is_never_arranged()
    {
        await StartAsync(writable: false);
        var disk = FilesOnDisk();
        Assert.False((await TestServer.JsonAsync(await _admin.GetAsync(Url, Ct)))["writable"]!.GetValue<bool>());
        using var plan = await _admin.GetAsync($"{Url}/plan?target=SERIES", Ct);
        Assert.Equal(HttpStatusCode.Conflict, plan.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, await PostAsync(Url, new { target = "SERIES", token = "x" }));
        using var wrong = await _admin.PutAsJsonAsync(Url, new { target = "ELSEWHERE" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal(disk, FilesOnDisk());
    }
}
