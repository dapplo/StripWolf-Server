using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>A book screen's one answer (docs/stripwolf-api.md, "GET books/{id}/overview") and the compression of answers</summary>
public class BookOverviewTests
{
    private const string Api = "/api/stripwolf/v1/";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonNode> JsonAsync(HttpClient client, string path) => await TestServer.JsonAsync(await client.GetAsync(Api + path, Ct));

    private static string? Text(JsonNode? node) => node?.GetValue<string>();

    [Fact]
    public async Task The_overview_has_what_the_single_endpoints_answer()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var folder = Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Harbor")).FullName;
        var page = CoreTestFiles.Jpeg(300, 450);
        for (var number = 1; number <= 3; number++)
        {
            CoreTestFiles.WriteZip(Path.Combine(folder, $"Harbor {number}.cbz"), [("01.jpg", page), ("02.jpg", page)]);
        }
        await TestServer.JsonAsync(await admin.PostAsJsonAsync(Api + "admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct));
        await DocumentTests.SettleAsync(server);
        using var reader = server.WithApiKey(await DocumentTests.UserAsync(server, admin, "reader@example.com", ["PAGE_STREAMING"], null));
        var books = (await JsonAsync(reader, "books"))["content"]!.AsArray();
        var ids = books.Select(book => Text(book!["id"])!).ToList();
        var series = Text(books[0]!["seriesId"])!;
        var list = Text((await TestServer.JsonAsync(await admin.PostAsJsonAsync(Api + "readlists", new { name = "Backwards", ordered = true, bookIds = new[] { ids[2], ids[1], ids[0] } }, Ct)))["id"])!;
        await TestServer.JsonAsync(await reader.PutAsJsonAsync(Api + $"books/{ids[1]}/bookmarks/2", new { note = "the storm" }, Ct));
        await TestServer.JsonAsync(await reader.PutAsJsonAsync(Api + "reading-marks", new
        {
            items = new object[]
            {
                new { mark = "wantToRead", set = true, bookId = ids[1] },
                new { mark = "wantToRead", set = true, bookId = ids[2] },
                new { mark = "setAside", set = true, seriesId = series },
            },
        }, Ct));

        var overview = await JsonAsync(reader, $"books/{ids[1]}/overview");

        void Same(JsonNode expected, string part) => Assert.True(JsonNode.DeepEquals(expected, overview[part]), $"{part}: {overview[part]} is not {expected}");
        Same(await JsonAsync(reader, $"books/{ids[1]}"), "book");
        Same((await JsonAsync(reader, $"series/{series}"))["metadata"]!, "seriesMetadata");
        Same(await JsonAsync(reader, $"books/{ids[1]}/bookmarks"), "bookmarks");
        Same(await JsonAsync(reader, $"books/{ids[1]}/cover"), "cover");
        Assert.Equal((ids[0], ids[2]), (Text(overview["previousId"]), Text(overview["nextId"])));
        Assert.Equal((list, "Backwards"), (Text(overview["readLists"]![0]!["id"]), Text(overview["readLists"]![0]!["name"])));
        // the marks on this book and its series, not those on other books
        Assert.Equal([ids[1], null], overview["marks"]!.AsArray().Select(mark => Text(mark!["bookId"])).OrderByDescending(id => id));
        Assert.Null(overview["conversion"]); // a CBZ is not converted
        Assert.Null(overview["file"]); // a reader without the UPLOAD role

        var inList = await JsonAsync(reader, $"books/{ids[1]}/overview?readlist_id={list}");
        Assert.Equal((ids[2], ids[0]), (Text(inList["previousId"]), Text(inList["nextId"])));
        var first = await JsonAsync(reader, $"books/{ids[0]}/overview");
        Assert.Null(first["previousId"]);
        Assert.Equal(ids[1], Text(first["nextId"]));

        overview = await JsonAsync(admin, $"books/{ids[1]}/overview");
        Same(await JsonAsync(admin, $"books/{ids[1]}/file-state"), "file");
        Assert.Empty(overview["bookmarks"]!.AsArray()); // another user's
        overview = await JsonAsync(admin, $"admin/books/{ids[1]}/overview");
        Same(await JsonAsync(admin, $"admin/books/{ids[1]}/file-details"), "fileDetails");
        Assert.Null(overview["isbnLookup"]);
        Assert.Null(overview["barcode"]);
    }

    [Fact]
    public async Task The_overview_shows_only_what_the_caller_may_see()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        CoreTestFiles.WriteZip(Path.Combine(Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Harbor")).FullName, "Harbor 1.cbz"), [("01.jpg", CoreTestFiles.Jpeg(300, 450))]);
        await TestServer.JsonAsync(await admin.PostAsJsonAsync(Api + "admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct));
        await DocumentTests.SettleAsync(server);
        using var reader = server.WithApiKey(await DocumentTests.UserAsync(server, admin, "reader@example.com", ["PAGE_STREAMING"], null));
        using var outsider = server.WithApiKey(await DocumentTests.UserAsync(server, admin, "outsider@example.com", ["PAGE_STREAMING"], []));
        using var anonymous = server.CreateClient();
        var book = Text((await JsonAsync(admin, "books"))["content"]![0]!["id"])!;
        async Task<HttpStatusCode> StatusAsync(HttpClient client, string path) => (await client.GetAsync(Api + path, Ct)).StatusCode;

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(reader, $"books/{book}/overview"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(outsider, $"books/{book}/overview"));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(anonymous, $"books/{book}/overview"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(reader, $"admin/books/{book}/overview"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(admin, "books/0000000000000/overview"));
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(admin, "admin/books/0000000000000/overview"));
        // the folder of the file is for admins only
        Assert.Equal("Harbor 1.cbz", Text((await JsonAsync(reader, $"books/{book}/overview"))["book"]!["url"]));
    }

    [Theory]
    [InlineData("br")]
    [InlineData("gzip")]
    public async Task A_list_is_compressed_well_although_it_is_sent_in_pieces(string encoding)
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var library = Text((await TestServer.JsonAsync(await admin.PostAsJsonAsync(Api + "admin/libraries", new { name = "Comics", root = server.LibraryPath, watchForChanges = false }, Ct)))["id"])!;
        await server.WaitForIdleAsync();
        var folder = Path.Combine(server.LibraryPath, "Long Series");
        var books = Enumerable.Range(1, 200).Select(number => new ScannedBook(Path.Combine(folder, $"Long Series {number}.cbz"), $"Long Series {number}", 1000 + number, DateTime.UtcNow)).ToList();
        await server.Services.GetRequiredService<IScanRepository>().ScanSeriesAsync(library, new ScannedSeries(folder, "Long Series", DateTime.UtcNow), books, Ct);

        var plain = await admin.GetByteArrayAsync(Api + "books?unpaged=true", Ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, Api + "books?unpaged=true");
        request.Headers.TryAddWithoutValidation("Accept-Encoding", encoding);
        using var response = await admin.SendAsync(request, Ct);
        var compressed = await response.Content.ReadAsByteArrayAsync(Ct);

        Assert.Equal([encoding], response.Content.Headers.ContentEncoding);
        // the fastest level compresses each piece on its own: about a third or a quarter of the size is left, not a tenth
        Assert.True(compressed.Length * 8 < plain.Length, $"{encoding}: {compressed.Length} of {plain.Length} bytes");
    }
}
