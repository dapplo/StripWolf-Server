using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Domain;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>Describing the folders of a library, and the scans that follow it (docs/folder-structure.md)</summary>
public sealed class FolderStructureTests : IDisposable
{
    private const string Base = "/api/stripwolf/v1";
    private readonly TestServer _server = new();
    private HttpClient _admin = null!;
    private string _libraryId = "";
    private int _files;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Rules => $"{Base}/admin/libraries/{_libraryId}/folder-rules";

    public void Dispose()
    {
        _admin?.Dispose();
        _server.Dispose();
    }

    private async Task StartAsync(string? writePath = null)
    {
        Write("Garth Ennis/303/303 01.cbz");
        Write("Garth Ennis/The Boys/The Boys 01.cbz", "<Writer>Darick Robertson</Writer>");
        Write("Garth Ennis/The Boys/The Boys 02.cbz");
        Write("Green Lantern/v2/001-050/Green Lantern 001.cbz");
        Write("Green Lantern/v2/001-050/Green Lantern 002.cbz");
        Write("Green Lantern/v2/051-100/Green Lantern 051.cbz");
        Write("Green Lantern/Annuals/Annual 1.cbz");
        Write("Saga/Saga 01.cbz");
        _admin = _server.WithApiKey(await UploadServer.ClaimAndKeyAsync(_server));
        using var created = await _admin.PostAsJsonAsync($"{Base}/admin/libraries",
            new { name = "Comics", root = _server.LibraryPath, writePath, importBarcodeIsbn = false, watchForChanges = false }, Ct);
        _libraryId = (await TestServer.JsonAsync(created))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(_server);
    }

    private void Write(string path, string comicInfo = "", string? root = null)
    {
        var file = Path.Combine(root ?? _server.LibraryPath, path);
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

    private async Task SaveAsync(string top, params (string Folder, string Kind)[] marks)
    {
        using var saved = await _admin.PutAsJsonAsync(Rules, Body(top, marks), Ct);
        Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
        await DocumentTests.SettleAsync(_server);
    }

    /// <param name="levels">What the levels of the folders two and three levels deep stand for: "AUTHOR/SERIES,GROUP/AUTHOR/SERIES"</param>
    private static object Body(string levels, params (string Folder, string Kind)[] marks) =>
        new { levels = levels.Length == 0 ? [] : levels.Split(',').Select((level, at) => (level, at)).ToDictionary(level => level.at + 2, level => level.level.Split('/')), marks = marks.ToDictionary(mark => mark.Folder, mark => mark.Kind) };

    private async Task<List<JsonNode>> SeriesAsync(object? condition = null) =>
        (await TestServer.JsonAsync(await _admin.PostAsJsonAsync($"{Base}/series/list?unpaged=true", new { condition = condition ?? new { deleted = new { @operator = "isFalse" } } }, Ct)))["content"]!
            .AsArray().Select(series => series!).ToList();

    private static string Title(JsonNode node) => node["metadata"]!["title"]!.GetValue<string>();

    private async Task<string> TitlesAsync() =>
        string.Join(" | ", (await SeriesAsync()).Select(series => $"{Title(series)} {series["booksCount"]}").Order(StringComparer.Ordinal));

    private async Task<SortedDictionary<string, string>> BookIdsAsync() =>
        new((await TestServer.JsonAsync(await _admin.GetAsync($"{Base}/books?unpaged=true", Ct)))["content"]!.AsArray().Where(book => !book!["deleted"]!.GetValue<bool>())
            .ToDictionary(book => book!["name"]!.GetValue<string>(), book => book!["id"]!.GetValue<string>()), StringComparer.Ordinal);

    private async Task<List<string>> BooksOfWriterAsync(string name) =>
        (await TestServer.JsonAsync(await _admin.PostAsJsonAsync($"{Base}/books/list?unpaged=true",
            new { condition = new { author = new { @operator = "is", value = new { name, role = "writer" } } } }, Ct)))["content"]!
            .AsArray().Select(book => book!["name"]!.GetValue<string>()).Order(StringComparer.Ordinal).ToList();

    [Fact]
    public async Task A_folder_marked_as_a_series_holds_the_books_of_its_sub_folders_and_gives_them_back()
    {
        await StartAsync();
        Assert.Equal("Garth Ennis: 303 1 | Green Lantern v2: 001-050 2 | Green Lantern v2: 051-100 1 | Green Lantern: Annuals 1 | Saga 1 | The Boys 2", await TitlesAsync());
        var before = (await SeriesAsync()).Single(series => series["booksCount"]!.GetValue<int>() == 2 && Title(series).StartsWith("Green", StringComparison.Ordinal));
        var books = await BookIdsAsync();
        using var read = await _admin.PatchAsJsonAsync($"{Base}/books/{books["Green Lantern 051"]}/read-progress", new { completed = true }, Ct);
        read.EnsureSuccessStatusCode();

        await SaveAsync("", ("Green Lantern/v2", "SERIES"));
        Assert.Equal("Garth Ennis: 303 1 | Green Lantern: Annuals 1 | Green Lantern: V2 3 | Saga 1 | The Boys 2", await TitlesAsync());
        var merged = (await SeriesAsync()).Single(series => series["booksCount"]!.GetValue<int>() == 3);
        // the folder with the most books hands its series on, with everything a user did with it
        Assert.Equal(before["id"]!.GetValue<string>(), merged["id"]!.GetValue<string>());
        // every book stays the same book, with its progress
        Assert.Equal(books, await BookIdsAsync());
        Assert.Equal(1, merged["booksReadCount"]!.GetValue<int>());

        // another scan, and one of a single changed sub-folder, keep the books of the others
        (await _admin.PostAsync($"{Base}/admin/libraries/{_libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(_server);
        Write("Green Lantern/v2/051-100/Green Lantern 052.cbz");
        await _server.Services.GetRequiredService<LibraryScanner>().ScanChangesAsync(_libraryId,
            [Path.Combine(_server.LibraryPath, "Green Lantern/v2/051-100/Green Lantern 052.cbz")], Ct);
        await DocumentTests.SettleAsync(_server);
        Assert.Contains("Green Lantern: V2 4", await TitlesAsync(), StringComparison.Ordinal);

        await SaveAsync("");
        Assert.Equal("Garth Ennis: 303 1 | Green Lantern v2: 001-050 2 | Green Lantern v2: 051-100 2 | Green Lantern: Annuals 1 | Saga 1 | The Boys 2", await TitlesAsync());
    }

    [Fact]
    public async Task Sub_folders_in_the_write_folder_join_the_series_too()
    {
        var write = Path.Combine(_server.Root, "write");
        Write("Green Lantern/v2/101-150/Green Lantern 101.cbz", root: write);
        await StartAsync(write);
        await SaveAsync("", ("Green Lantern/v2", "SERIES"));
        Assert.Contains("Green Lantern: V2 4", await TitlesAsync(), StringComparison.Ordinal);

        // the same after a scan of one changed folder, and of one file (an upload)
        Write("Green Lantern/v2/051-100/Green Lantern 052.cbz");
        var added = Path.Combine(_server.LibraryPath, "Green Lantern/v2/051-100/Green Lantern 052.cbz");
        await _server.Services.GetRequiredService<LibraryScanner>().ScanChangesAsync(_libraryId, [added], Ct);
        await DocumentTests.SettleAsync(_server);
        Assert.Contains("Green Lantern: V2 5", await TitlesAsync(), StringComparison.Ordinal);
        var library = await _server.Services.GetRequiredService<ILibraryRepository>().GetAsync(_libraryId, LibraryAccess.All, Ct);
        await _server.Services.GetRequiredService<SeriesScanner>().ScanFileAsync(library!, added, Ct);
        Assert.Contains("Green Lantern: V2 5", await TitlesAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_a_level_stands_for_can_differ_by_depth()
    {
        Write("Vertigo/Garth Ennis/Preacher/Preacher 01.cbz");
        await StartAsync();
        var books = await BookIdsAsync();
        // 1 level: series; 2 levels: author/series; 3 levels: group/author/series, but Green Lantern is no author's
        await SaveAsync("AUTHOR/SERIES,GROUP/AUTHOR/SERIES", ("Green Lantern", "GROUP"));
        Assert.Equal(["303 01", "Preacher 01", "The Boys 02"], await BooksOfWriterAsync("Garth Ennis"));
        Assert.Equal("303 1 | Green Lantern v2: 001-050 2 | Green Lantern v2: 051-100 1 | Green Lantern: Annuals 1 | Preacher 1 | Saga 1 | The Boys 2", await TitlesAsync());
        var folders = (JsonArray)await TestServer.JsonAsync(await _admin.GetAsync($"{Base}/libraries/{_libraryId}/series-folders", Ct));
        Assert.Equal(["Garth Ennis", "Vertigo/Garth Ennis"], folders.Where(folder => folder!["author"] is not null).Select(folder => folder!["path"]!.GetValue<string>()));

        // the three-level folders are parts of one series, the two-level ones still series of their own
        await SaveAsync("AUTHOR/SERIES,GROUP/SERIES");
        Assert.Equal("303 1 | Annuals 1 | Garth Ennis 1 | Green Lantern: V2 3 | Saga 1 | The Boys 2", await TitlesAsync());
        Assert.Equal(books, await BookIdsAsync());
        // a scan of one changed folder keeps the others
        Write("Green Lantern/v2/051-100/Green Lantern 052.cbz");
        await _server.Services.GetRequiredService<LibraryScanner>().ScanChangesAsync(_libraryId, [Path.Combine(_server.LibraryPath, "Green Lantern/v2/051-100/Green Lantern 052.cbz")], Ct);
        await DocumentTests.SettleAsync(_server);
        Assert.Equal("303 1 | Annuals 1 | Garth Ennis 1 | Green Lantern: V2 4 | Saga 1 | The Boys 2", await TitlesAsync());
    }

    [Fact]
    public async Task An_author_folder_is_the_writer_of_books_without_one()
    {
        await StartAsync();
        Assert.Empty(await BooksOfWriterAsync("Garth Ennis"));
        await SaveAsync("", ("Garth Ennis", "AUTHOR"));

        // the file's own writer stays
        Assert.Equal(["303 01", "The Boys 02"], await BooksOfWriterAsync("Garth Ennis"));
        Assert.Equal(["The Boys 01"], await BooksOfWriterAsync("Darick Robertson"));
        var series = (await SeriesAsync()).Single(series => Title(series) == "303");
        Assert.Equal("Garth Ennis", series["booksMetadata"]!["authors"]!.AsArray().Single()!["name"]!.GetValue<string>());
        var found = await TestServer.JsonAsync(await _admin.PostAsJsonAsync($"{Base}/books/list", new { fullTextSearch = "Ennis" }, Ct));
        Assert.Equal(2, found["totalElements"]!.GetValue<int>());

        await SaveAsync("");
        Assert.Empty(await BooksOfWriterAsync("Garth Ennis"));
        found = await TestServer.JsonAsync(await _admin.PostAsJsonAsync($"{Base}/books/list", new { fullTextSearch = "Ennis" }, Ct));
        Assert.Equal(0, found["totalElements"]!.GetValue<int>());
    }

    [Fact]
    public async Task The_preview_says_what_changes_and_changes_nothing()
    {
        await StartAsync();
        var overview = await TestServer.JsonAsync(await _admin.GetAsync(Rules, Ct));
        Assert.Empty(overview["rules"]!["levels"]!.AsObject());
        Assert.Equal(["1 1 1 Saga", "2 3 4 Garth Ennis/The Boys", "3 2 3 Green Lantern/v2/001-050"],
            overview["depths"]!.AsArray().Select(depth => $"{depth!["depth"]} {depth["folders"]} {depth["books"]} {depth["example"]}"));
        Assert.Equal(["Garth Ennis 2 3", "Green Lantern 3 4", "Green Lantern/v2 2 3"], overview["folders"]!.AsArray().Select(folder => $"{folder!["path"]} {folder["folders"]} {folder["books"]}"));

        var titles = await TitlesAsync();
        var preview = await TestServer.JsonAsync(await _admin.PostAsJsonAsync(Rules + "/preview", Body("", ("Garth Ennis", "AUTHOR"), ("Green Lantern/v2", "SERIES")), Ct));
        Assert.Equal(6, preview["seriesBefore"]!.GetValue<int>());
        Assert.Equal(5, preview["seriesAfter"]!.GetValue<int>());
        var merged = preview["merged"]!.AsArray().Single()!;
        Assert.Equal("Green Lantern/v2 Green Lantern: V2 2 3", $"{merged["path"]} {merged["title"]} {merged["folders"]} {merged["books"]}");
        var retitled = preview["retitled"]!.AsArray().Single()!;
        Assert.Equal("Garth Ennis: 303 > 303", $"{retitled["before"]} > {retitled["after"]}");
        var author = preview["authors"]!.AsArray().Single()!;
        Assert.Equal("Garth Ennis 2", $"{author["name"]} {author["series"]}");
        await DocumentTests.SettleAsync(_server);
        Assert.Equal(titles, await TitlesAsync());

        // stored as described
        await SaveAsync("AUTHOR/SERIES", ("Green Lantern", "GROUP"));
        overview = await TestServer.JsonAsync(await _admin.GetAsync(Rules, Ct));
        Assert.Equal("""{"2":["AUTHOR","SERIES"]}""", overview["rules"]!["levels"]!.ToJsonString());
        Assert.Equal("GROUP", overview["rules"]!["marks"]!["Green Lantern"]!.GetValue<string>());
    }

    [Fact]
    public async Task Bad_descriptions_and_other_users_are_refused()
    {
        await StartAsync();
        foreach (var body in new[] { Body("PUBLISHER/SERIES"), Body("AUTHOR"), Body("SERIES/GROUP"), Body("", ("../other", "SERIES")), Body("", ("Saga", "series")) })
        {
            using var refused = await _admin.PutAsJsonAsync(Rules, body, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }
        using var unknown = await _admin.GetAsync($"{Base}/admin/libraries/nope/folder-rules", Ct);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        using var anonymous = _server.Anonymous();
        using var denied = await anonymous.GetAsync(Rules, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
    }

    [Fact]
    public async Task Series_are_browsed_by_folder()
    {
        await StartAsync();
        await SaveAsync("", ("Garth Ennis", "AUTHOR"));
        var folders = (JsonArray)await TestServer.JsonAsync(await _admin.GetAsync($"{Base}/libraries/{_libraryId}/series-folders", Ct));
        Assert.Equal([" 1 ", "Garth Ennis 2 Garth Ennis", "Green Lantern 1 ", "Green Lantern/v2 2 "], folders.Select(folder => $"{folder!["path"]} {folder["seriesCount"]} {folder["author"]}"));

        async Task<List<string>> In(string folder) => (await SeriesAsync(new { folder = new { @operator = "is", value = folder } })).Select(Title).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["Saga"], await In(""));
        Assert.Equal(["303", "The Boys"], await In("Garth Ennis"));
        Assert.Equal(["Green Lantern: Annuals"], await In("Green Lantern"));

        // Komga does not have it
        using var komga = await _admin.PostAsJsonAsync("/api/v1/series/list", new { condition = new { folder = new { @operator = "is", value = "" } } }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, komga.StatusCode);
    }
}
