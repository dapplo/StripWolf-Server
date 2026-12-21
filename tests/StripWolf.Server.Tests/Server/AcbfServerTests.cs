using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// ACBF (docs/acbf.md) through the server: a standalone .acbf is a book (scanned like a CBZ, metadata from ACBF, pages decoded from the
/// document, converted to a CBZ in the cache that keeps the frames), and an .acbf inside a CBZ gives metadata and page order.
/// </summary>
public class AcbfServerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<Dictionary<string, JsonNode>> BooksAsync(HttpClient client, string libraryId) =>
        (await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/books?library_id={libraryId}&unpaged=true", Ct)))["content"]!.AsArray()
            .ToDictionary(book => book!["name"]!.GetValue<string>(), book => book!);

    private static async Task<byte[]> PageAsync(HttpClient client, string bookId, int page)
    {
        using var response = await client.GetAsync($"/api/stripwolf/v1/books/{bookId}/pages/{page}", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsByteArrayAsync(Ct);
    }

    private static string ConvertedFolder(TestServer server) => Path.Combine(server.DataPath, "cache", "converted");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_standalone_acbf_is_a_readable_book_converted_into_the_cache(bool convertOnScan)
    {
        using var server = new TestServer();
        server.Settings["StripWolf:ConvertOnScan"] = convertOnScan ? "true" : "false";
        var cover = CoreTestFiles.Jpeg(30, 45);
        var page1 = CoreTestFiles.Jpeg(60, 45);
        var page2 = CoreTestFiles.Png(30, 40);
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Wolf"));
        File.WriteAllText(Path.Combine(server.LibraryPath, "Wolf", "Wolf 7.acbf"), AcbfTests.Standalone(cover, page1, page2));
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct);
        var libraryId = (await TestServer.JsonAsync(created))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);

        var book = (await BooksAsync(admin, libraryId))["Wolf 7"];
        var bookId = book["id"]!.GetValue<string>();
        Assert.Equal("READY", book["media"]!["status"]!.GetValue<string>());
        Assert.Equal("application/x-acbf+xml", book["media"]!["mediaType"]!.GetValue<string>());
        Assert.Equal("DIVINA", book["media"]!["mediaProfile"]!.GetValue<string>());
        Assert.Equal(3, book["media"]!["pagesCount"]!.GetValue<int>());
        Assert.Equal("Der Wolfsstreifen", book["metadata"]!["title"]!.GetValue<string>());
        Assert.Equal("7", book["metadata"]!["number"]!.GetValue<string>());
        Assert.Equal("2024-05-17", book["metadata"]!["releaseDate"]!.GetValue<string>());
        var series = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series/{book["seriesId"]!.GetValue<string>()}", Ct));
        Assert.Equal("Wolf Tales (2)", series["metadata"]!["title"]!.GetValue<string>());

        var pages = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{bookId}/pages?fileNames=true", Ct))).AsArray();
        Assert.Equal(["cover.jpg", "p1.jpg", "p2.png"], pages.Select(page => page!["fileName"]!.GetValue<string>()));
        Assert.Equal(cover, await PageAsync(admin, bookId, 1));
        Assert.Equal(page2, await PageAsync(admin, bookId, 3));

        if (!convertOnScan)
        {
            // reading a page asks for the conversion
            await DocumentTests.SettleAsync(server);
        }
        var state = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{bookId}/conversion", Ct));
        Assert.Equal("ready", state["state"]!.GetValue<string>());
        var cbz = Directory.GetFiles(ConvertedFolder(server), "*.cbz").Single();
        using (var zip = ZipFile.OpenRead(cbz))
        {
            Assert.Equal(["0001.jpg", "0002.jpg", "0003.png", "ComicInfo.xml", "book.acbf"], zip.Entries.Select(entry => entry.FullName));
            using var reader = new StreamReader(zip.GetEntry("book.acbf")!.Open());
            var document = await reader.ReadToEndAsync(Ct);
            Assert.Contains("href=\"0002.jpg\"", document, StringComparison.Ordinal);
            Assert.Contains("<frame points=", document, StringComparison.Ordinal);
        }
        Assert.Equal(page1, await PageAsync(admin, bookId, 2));

        using var download = await admin.GetAsync($"/api/stripwolf/v1/books/{bookId}/file?format=cbz", Ct);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
    }

    [Fact]
    public async Task With_a_write_folder_the_cbz_of_an_acbf_is_stored_there_for_the_same_book()
    {
        using var server = new TestServer();
        server.Settings["StripWolf:ConvertOnScan"] = "true";
        var page1 = CoreTestFiles.Jpeg(60, 45);
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Wolf"));
        File.WriteAllText(Path.Combine(server.LibraryPath, "Wolf", "Wolf 7.acbf"), AcbfTests.Standalone(CoreTestFiles.Jpeg(30, 45), page1, CoreTestFiles.Png(30, 40)));
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var writePath = Path.Combine(server.Root, "extra");
        using var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath, writePath }, Ct);
        var libraryId = (await TestServer.JsonAsync(created))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);

        var books = await BooksAsync(admin, libraryId);
        Assert.Equal(["Wolf 7"], books.Keys);
        var bookId = books["Wolf 7"]["id"]!.GetValue<string>();
        var stored = Path.Combine(writePath, ".stripwolf-converted", "Wolf", "Wolf 7.acbf.cbz");
        Assert.True(File.Exists(stored));
        Assert.Empty(Directory.Exists(ConvertedFolder(server)) ? Directory.GetFiles(ConvertedFolder(server), "*.cbz") : []);
        using (var zip = ZipFile.OpenRead(stored))
        {
            Assert.Contains(zip.Entries, entry => entry.FullName == "book.acbf");
        }
        Assert.Equal("ready", (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{bookId}/conversion", Ct)))["state"]!.GetValue<string>());
        Assert.Equal(page1, await PageAsync(admin, bookId, 2));
    }

    [Fact]
    public async Task An_acbf_inside_a_cbz_gives_the_book_its_metadata_and_page_order()
    {
        using var server = new TestServer();
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Series"));
        var acbf = """
            <ACBF xmlns="http://www.acbf.info/xml/acbf/1.1">
              <meta-data><book-info><book-title>From ACBF</book-title><coverpage><image href="z.jpg"/></coverpage></book-info></meta-data>
              <body><page><title>Begin</title><image href="a.jpg"/></page></body>
            </ACBF>
            """;
        CoreTestFiles.WriteZip(Path.Combine(server.LibraryPath, "Series", "Book.cbz"),
        [
            ("a.jpg", CoreTestFiles.Jpeg(10, 10)),
            ("z.jpg", CoreTestFiles.Jpeg(12, 10)),
            ("book.acbf", Encoding.UTF8.GetBytes(acbf)),
        ]);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct);
        var libraryId = (await TestServer.JsonAsync(created))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);

        var book = (await BooksAsync(admin, libraryId))["Book"];
        var bookId = book["id"]!.GetValue<string>();
        Assert.Equal("From ACBF", book["metadata"]!["title"]!.GetValue<string>());
        var pages = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{bookId}/pages?fileNames=true", Ct))).AsArray();
        Assert.Equal(["z.jpg", "a.jpg"], pages.Select(page => page!["fileName"]!.GetValue<string>()));

        // a metadata refresh reads it again
        using var refresh = await admin.PostAsync($"/api/stripwolf/v1/admin/books/{bookId}/metadata/refresh", null, Ct);
        Assert.True(refresh.IsSuccessStatusCode, refresh.StatusCode.ToString());
        await DocumentTests.SettleAsync(server);
        var again = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{bookId}", Ct));
        Assert.Equal("From ACBF", again["metadata"]!["title"]!.GetValue<string>());
    }
}
