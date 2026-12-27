using System.Net;
using System.Text.Json.Nodes;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>The bookmark endpoints (docs/stripwolf-api.md, "Page bookmarks")</summary>
public class PageBookmarkServerTests
{
    private const string Api = "/api/stripwolf/v1/";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonNode> JsonAsync(HttpClient client, string path) => await TestServer.JsonAsync(await client.GetAsync(Api + path, Ct));

    [Fact]
    public async Task A_reader_sets_annotates_lists_and_removes_their_own_bookmarks()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var folder = Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Harbor")).FullName;
        var page = CoreTestFiles.Jpeg(300, 450, new SixLabors.ImageSharp.PixelFormats.Rgba32(20, 90, 160));
        CoreTestFiles.WriteZip(Path.Combine(folder, "Harbor 1.cbz"), [("01.jpg", page), ("02.jpg", page), ("03.jpg", page)]);
        await TestServer.JsonAsync(await admin.PostAsJsonAsync(Api + "admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct));
        await DocumentTests.SettleAsync(server);
        using var reader = server.WithApiKey(await DocumentTests.UserAsync(server, admin, "reader@example.com", ["PAGE_STREAMING"], null));
        var book = (await JsonAsync(reader, "books"))["content"]![0]!["id"]!.GetValue<string>();
        var bookmarks = $"books/{book}/bookmarks";
        Assert.Contains("pageBookmarks", (await JsonAsync(reader, "capabilities"))["features"]!.AsArray().Select(f => f!.GetValue<string>()));
        Assert.Empty((await JsonAsync(reader, bookmarks)).AsArray());

        var set = await TestServer.JsonAsync(await reader.PutAsJsonAsync(Api + bookmarks + "/2", new { }, Ct));
        Assert.Equal((2, ""), (set["page"]!.GetValue<int>(), set["note"]!.GetValue<string>()));
        var noted = await TestServer.JsonAsync(await reader.PutAsJsonAsync(Api + bookmarks + "/2", new { note = "  the storm " }, Ct));
        Assert.Equal("the storm", noted["note"]!.GetValue<string>());
        Assert.Equal(set["created"]!.GetValue<DateTimeOffset>(), noted["created"]!.GetValue<DateTimeOffset>());

        // a batch of offline changes: an old one loses against the bookmark of today
        var batch = await TestServer.JsonAsync(await reader.PutAsJsonAsync(Api + "bookmarks", new
        {
            items = new object[]
            {
                new { bookId = book, page = 2, timestamp = "2020-01-01T00:00:00Z", deleted = true },
                new { bookId = book, page = 3, timestamp = "2020-01-01T00:00:00.123Z", note = "end" },
                new { bookId = book, page = 4, timestamp = "2020-01-01T00:00:00Z" },
                new { bookId = "missing", page = 1, timestamp = "2020-01-01T00:00:00Z" },
            },
        }, Ct));
        Assert.Equal(["stale", "applied", "invalid", "notFound"], batch["results"]!.AsArray().Select(r => r!["status"]!.GetValue<string>()));
        Assert.Equal("the storm", batch["results"]![0]!["current"]!["note"]!.GetValue<string>());
        Assert.Equal(123, batch["results"]![1]!["current"]!["lastModified"]!.GetValue<DateTimeOffset>().Millisecond);

        var all = await JsonAsync(reader, "bookmarks");
        var entry = Assert.Single(all["content"]!.AsArray())!;
        Assert.Equal(book, entry["book"]!["id"]!.GetValue<string>());
        Assert.Equal([2, 3], entry["bookmarks"]!.AsArray().Select(b => b!["page"]!.GetValue<int>()));
        Assert.Equal(0, (await JsonAsync(admin, "bookmarks"))["totalElements"]!.GetValue<int>());

        Assert.Equal(HttpStatusCode.NoContent, (await reader.DeleteAsync(Api + bookmarks + "/2", Ct)).StatusCode);
        Assert.Equal(3, Assert.Single((await JsonAsync(reader, bookmarks)).AsArray())!["page"]!.GetValue<int>());

        Assert.Equal(HttpStatusCode.BadRequest, (await reader.PutAsJsonAsync(Api + bookmarks + "/9", new { }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await reader.PutAsJsonAsync(Api + bookmarks + "/1", new { note = new string('x', 501) }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync(Api + "books/missing/bookmarks", Ct)).StatusCode);
        using var anonymous = server.Anonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Api + bookmarks, Ct)).StatusCode);
    }
}
