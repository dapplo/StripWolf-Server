using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>Moving books to another series without touching their files, and scans that keep it so (docs/loose-books.md)</summary>
public sealed class BookMoveTests : IDisposable
{
    private const string Base = "/api/stripwolf/v1";
    private readonly TestServer _server = new();
    private HttpClient _admin = null!;
    private string _libraryId = "";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Root => _server.LibraryPath;

    public void Dispose()
    {
        _admin?.Dispose();
        _server.Dispose();
    }

    /// <summary>Two series: "Asterix" with 1, 2 and the stray "Lucky Luke 03", "Lucky Luke" with 1 and 2</summary>
    private async Task StartAsync(string? writePath = null)
    {
        Write("Asterix/Asterix 01.cbz", 10);
        Write("Asterix/Asterix 02.cbz", 20);
        Write("Asterix/Lucky Luke 03.cbz", 30);
        Write("Lucky Luke/Lucky Luke 01.cbz", 40);
        Write("Lucky Luke/Lucky Luke 02.cbz", 50);
        _admin = _server.WithApiKey(await UploadServer.ClaimAndKeyAsync(_server));
        using var created = await _admin.PostAsJsonAsync($"{Base}/admin/libraries", new { name = "Comics", root = Root, writePath, importBarcodeIsbn = false }, Ct);
        _libraryId = (await TestServer.JsonAsync(created))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(_server);
    }

    private void Write(string path, int color)
    {
        var file = Path.Combine(Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        // different sizes and times, so a renamed file is recognized as in a real library
        CoreTestFiles.WriteZip(file, [("01.jpg", CoreTestFiles.Jpeg(300, 450 + color, new SixLabors.ImageSharp.PixelFormats.Rgba32((byte)color, 90, 160)))]);
        File.SetLastWriteTimeUtc(file, new DateTime(2024, 1, 1, 0, 0, color, DateTimeKind.Utc));
    }

    private async Task<Dictionary<string, JsonNode>> BooksAsync() =>
        (await TestServer.JsonAsync(await _admin.GetAsync($"{Base}/books?unpaged=true", Ct)))["content"]!.AsArray()
            .Where(book => !book!["deleted"]!.GetValue<bool>()).ToDictionary(book => book!["name"]!.GetValue<string>(), book => book!);

    private async Task<Dictionary<string, string>> SeriesAsync() =>
        (await TestServer.JsonAsync(await _admin.GetAsync($"{Base}/series?unpaged=true", Ct)))["content"]!.AsArray()
            .Where(series => !series!["deleted"]!.GetValue<bool>()).ToDictionary(series => series!["name"]!.GetValue<string>(), series => series!["id"]!.GetValue<string>());

    private async Task<JsonNode> MoveAsync(string? seriesId, params string[] bookIds) =>
        await TestServer.JsonAsync(await _admin.PostAsJsonAsync($"{Base}/admin/books/move", new { bookIds, seriesId }, Ct));

    private async Task ScanAsync()
    {
        (await _admin.PostAsync($"{Base}/admin/libraries/{_libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(_server);
    }

    private Task ScanChangesAsync(params string[] paths) =>
        _server.Services.GetRequiredService<LibraryScanner>().ScanChangesAsync(_libraryId, paths.Select(path => Path.Combine(Root, path)).ToList(), Ct);

    /// <summary>The names of the live books by the name of their series</summary>
    private async Task AssertSeriesAsync(params (string Series, string[] Books)[] expected)
    {
        var series = (await SeriesAsync()).ToDictionary(entry => entry.Value, entry => entry.Key);
        var actual = (await BooksAsync()).Values.GroupBy(book => series[book["seriesId"]!.GetValue<string>()])
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => $"{group.Key}: {string.Join(", ", group.Select(book => book["name"]!.GetValue<string>()).Order(StringComparer.Ordinal))}").ToList();
        Assert.Equal(expected.OrderBy(entry => entry.Series, StringComparer.Ordinal).Select(entry => $"{entry.Series}: {string.Join(", ", entry.Books)}"), actual);
        Assert.Equal(expected.Length, series.Count);
    }

    private static string Id(JsonNode node) => node["id"]!.GetValue<string>();

    private async Task<string> MoveStrayAsync()
    {
        var id = Id((await BooksAsync())["Lucky Luke 03"]);
        Assert.Equal(1, (await MoveAsync((await SeriesAsync())["Lucky Luke"], id))["moved"]!.GetValue<int>());
        await AssertMovedAsync();
        return id;
    }

    private Task AssertMovedAsync() => AssertSeriesAsync(("Asterix", ["Asterix 01", "Asterix 02"]), ("Lucky Luke", ["Lucky Luke 01", "Lucky Luke 02", "Lucky Luke 03"]));

    [Fact]
    public async Task A_book_moves_to_another_series_scans_keep_it_there_and_it_can_go_back()
    {
        await StartAsync();
        var file = Path.Combine(Root, "Asterix", "Lucky Luke 03.cbz");
        var written = File.GetLastWriteTimeUtc(file);
        var id = Id((await BooksAsync())["Lucky Luke 03"]);
        (await _admin.PatchAsJsonAsync($"{Base}/books/{id}/read-progress", new { completed = true }, Ct)).EnsureSuccessStatusCode();

        var options = await TestServer.JsonAsync(await _admin.PostAsJsonAsync($"{Base}/admin/books/move/options", new { bookIds = new[] { id } }, Ct));
        Assert.Equal([_libraryId], options["libraryIds"]!.AsArray().Select(library => library!.GetValue<string>()));
        Assert.Equal(["Asterix", "Lucky Luke"], options["series"]!.AsArray().Select(series => series!["folder"]!.GetValue<string>()));
        Assert.Equal(0, options["awayFromFolder"]!.GetValue<int>());

        Assert.Equal(id, await MoveStrayAsync());
        Assert.True(File.Exists(file));
        Assert.Equal(written, File.GetLastWriteTimeUtc(file));
        var book = (await BooksAsync())["Lucky Luke 03"];
        Assert.Equal(id, Id(book));
        Assert.True(book["readProgress"]!["completed"]!.GetValue<bool>());
        Assert.Equal("Lucky Luke", book["seriesTitle"]!.GetValue<string>());
        options = await TestServer.JsonAsync(await _admin.PostAsJsonAsync($"{Base}/admin/books/move/options", new { bookIds = new[] { id } }, Ct));
        Assert.Equal(1, options["awayFromFolder"]!.GetValue<int>());

        await ScanAsync();
        await AssertMovedAsync();
        await ScanChangesAsync("Asterix/Lucky Luke 03.cbz");
        await AssertMovedAsync();
        await ScanChangesAsync("Lucky Luke/Lucky Luke 01.cbz");
        await AssertMovedAsync();

        // back to the series of its folder
        Assert.Equal(1, (await MoveAsync(null, id))["moved"]!.GetValue<int>());
        await AssertSeriesAsync(("Asterix", ["Asterix 01", "Asterix 02", "Lucky Luke 03"]), ("Lucky Luke", ["Lucky Luke 01", "Lucky Luke 02"]));
        Assert.Equal(id, Id((await BooksAsync())["Lucky Luke 03"]));
        await ScanAsync();
        await AssertSeriesAsync(("Asterix", ["Asterix 01", "Asterix 02", "Lucky Luke 03"]), ("Lucky Luke", ["Lucky Luke 01", "Lucky Luke 02"]));
    }

    [Fact]
    public async Task A_series_without_books_goes_and_comes_back_with_them()
    {
        await StartAsync();
        var books = await BooksAsync();
        var ids = new[] { "Asterix 01", "Asterix 02", "Lucky Luke 03" }.Select(name => Id(books[name])).ToArray();
        Assert.Equal(3, (await MoveAsync((await SeriesAsync())["Lucky Luke"], ids))["moved"]!.GetValue<int>());
        (string, string[]) all = ("Lucky Luke", ["Asterix 01", "Asterix 02", "Lucky Luke 01", "Lucky Luke 02", "Lucky Luke 03"]);
        await AssertSeriesAsync(all);
        await ScanAsync();
        await AssertSeriesAsync(all);
        await ScanChangesAsync("Asterix/Asterix 01.cbz");
        await AssertSeriesAsync(all);

        // the target's own files go: the books put there keep it
        File.Delete(Path.Combine(Root, "Lucky Luke", "Lucky Luke 01.cbz"));
        File.Delete(Path.Combine(Root, "Lucky Luke", "Lucky Luke 02.cbz"));
        await ScanAsync();
        await AssertSeriesAsync(("Lucky Luke", ["Asterix 01", "Asterix 02", "Lucky Luke 03"]));

        await MoveAsync(null, ids);
        await AssertSeriesAsync(("Asterix", ["Asterix 01", "Asterix 02", "Lucky Luke 03"]));
        await ScanAsync();
        await AssertSeriesAsync(("Asterix", ["Asterix 01", "Asterix 02", "Lucky Luke 03"]));
        Assert.Equal(ids.Order(StringComparer.Ordinal), (await BooksAsync()).Values.Select(Id).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_move_survives_renamed_folders_and_files(bool changesOnly)
    {
        await StartAsync();
        var id = await MoveStrayAsync();
        var luckyLuke = (await SeriesAsync())["Lucky Luke"];

        // the series' folder: the series itself follows with its id, as without moved books
        Directory.Move(Path.Combine(Root, "Lucky Luke"), Path.Combine(Root, "Lucky Luke (Morris)"));
        await (changesOnly ? ScanChangesAsync("Lucky Luke", "Lucky Luke (Morris)") : ScanAsync());
        await AssertSeriesAsync(("Asterix", ["Asterix 01", "Asterix 02"]), ("Lucky Luke (Morris)", ["Lucky Luke 01", "Lucky Luke 02", "Lucky Luke 03"]));
        Assert.Equal(luckyLuke, (await SeriesAsync())["Lucky Luke (Morris)"]);

        // the folder the file lies in
        Directory.Move(Path.Combine(Root, "Asterix"), Path.Combine(Root, "Asterix (c)"));
        await (changesOnly ? ScanChangesAsync("Asterix", "Asterix (c)") : ScanAsync());
        await AssertSeriesAsync(("Asterix (c)", ["Asterix 01", "Asterix 02"]), ("Lucky Luke (Morris)", ["Lucky Luke 01", "Lucky Luke 02", "Lucky Luke 03"]));

        // the file
        File.Move(Path.Combine(Root, "Asterix (c)", "Lucky Luke 03.cbz"), Path.Combine(Root, "Asterix (c)", "LL 3.cbz"));
        await (changesOnly ? ScanChangesAsync("Asterix (c)/Lucky Luke 03.cbz", "Asterix (c)/LL 3.cbz") : ScanAsync());
        await AssertSeriesAsync(("Asterix (c)", ["Asterix 01", "Asterix 02"]), ("Lucky Luke (Morris)", ["LL 3", "Lucky Luke 01", "Lucky Luke 02"]));
        Assert.Equal(id, Id((await BooksAsync())["LL 3"]));

        // the file goes: seen by a scan of its folder alone too
        File.Delete(Path.Combine(Root, "Asterix (c)", "LL 3.cbz"));
        await (changesOnly ? ScanChangesAsync("Asterix (c)/LL 3.cbz") : ScanAsync());
        await AssertSeriesAsync(("Asterix (c)", ["Asterix 01", "Asterix 02"]), ("Lucky Luke (Morris)", ["Lucky Luke 01", "Lucky Luke 02"]));
    }

    [Fact]
    public async Task Without_its_series_folder_the_book_is_back_where_its_file_lies()
    {
        await StartAsync();
        await MoveStrayAsync();
        Directory.Delete(Path.Combine(Root, "Lucky Luke"), true);
        await ScanAsync();
        await AssertSeriesAsync(("Asterix", ["Asterix 01", "Asterix 02", "Lucky Luke 03"]));
    }

    [Fact]
    public async Task A_missing_write_folder_loses_no_books_when_one_is_moved()
    {
        var write = Path.Combine(_server.Root, "write");
        Directory.CreateDirectory(Path.Combine(write, "Lucky Luke"));
        await StartAsync(write);
        var stored = Path.Combine(write, "Lucky Luke", "Lucky Luke 04.cbz");
        File.Copy(Path.Combine(Root, "Lucky Luke", "Lucky Luke 02.cbz"), stored);
        await ScanAsync();
        Assert.Contains("Lucky Luke 04", (await BooksAsync()).Keys);

        Directory.Move(write, write + "-away");
        await MoveAsync((await SeriesAsync())["Lucky Luke"], Id((await BooksAsync())["Lucky Luke 03"]));
        (string, string[])[] expected = [("Asterix", ["Asterix 01", "Asterix 02"]), ("Lucky Luke", ["Lucky Luke 01", "Lucky Luke 02", "Lucky Luke 03", "Lucky Luke 04"])];
        await AssertSeriesAsync(expected);
        await ScanAsync();
        await AssertSeriesAsync(expected);
        Directory.Move(write + "-away", write);
        await ScanAsync();
        await AssertSeriesAsync(expected);
    }

    [Fact]
    public async Task Only_admins_move_books_and_only_within_a_library()
    {
        await StartAsync();
        var other = Path.Combine(_server.Root, "other");
        Directory.CreateDirectory(Path.Combine(other, "Tintin"));
        File.Copy(Path.Combine(Root, "Asterix", "Asterix 01.cbz"), Path.Combine(other, "Tintin", "Tintin 01.cbz"));
        (await _admin.PostAsJsonAsync($"{Base}/admin/libraries", new { name = "Other", root = other, importBarcodeIsbn = false }, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(_server);
        var books = await BooksAsync();
        var series = await SeriesAsync();
        var (stray, tintin) = (Id(books["Lucky Luke 03"]), Id(books["Tintin 01"]));

        var options = await TestServer.JsonAsync(await _admin.PostAsJsonAsync($"{Base}/admin/books/move/options", new { bookIds = new[] { stray, tintin } }, Ct));
        Assert.Equal(2, options["libraryIds"]!.AsArray().Count);
        Assert.Empty(options["series"]!.AsArray());
        var result = await MoveAsync(series["Lucky Luke"], stray, tintin, "nope");
        Assert.Equal(1, result["moved"]!.GetValue<int>());
        Assert.Equal(2, result["skipped"]!.GetValue<int>());
        Assert.Equal(series["Tintin"], (await BooksAsync())["Tintin 01"]["seriesId"]!.GetValue<string>());

        Assert.Equal(HttpStatusCode.NotFound, (await _admin.PostAsJsonAsync($"{Base}/admin/books/move", new { bookIds = new[] { tintin }, seriesId = series["Asterix"] }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.PostAsJsonAsync($"{Base}/admin/books/move", new { bookIds = Array.Empty<string>() }, Ct)).StatusCode);
        using var reader = _server.WithApiKey(await DocumentTests.UserAsync(_server, _admin, "reader@example.com", ["PAGE_STREAMING"], [_libraryId]));
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync($"{Base}/admin/books/move", new { bookIds = new[] { stray }, seriesId = series["Asterix"] }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync($"{Base}/admin/books/move/options", new { bookIds = new[] { stray } }, Ct)).StatusCode);
    }
}
