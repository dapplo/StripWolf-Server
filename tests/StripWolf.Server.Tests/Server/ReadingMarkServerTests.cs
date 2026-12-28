using System.Net;
using System.Text.Json.Nodes;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>The endpoints of "Want to read and set aside" and "Reading history" (docs/stripwolf-api.md)</summary>
public class ReadingMarkServerTests
{
    private const string Api = "/api/stripwolf/v1/";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonNode> JsonAsync(HttpClient client, string path) => await TestServer.JsonAsync(await client.GetAsync(path.StartsWith('/') ? path : Api + path, Ct));

    [Fact]
    public async Task A_reader_marks_books_and_series_and_sees_what_they_read()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var folder = Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Harbor")).FullName;
        var page = CoreTestFiles.Jpeg(300, 450, new SixLabors.ImageSharp.PixelFormats.Rgba32(20, 90, 160));
        CoreTestFiles.WriteZip(Path.Combine(folder, "Harbor 1.cbz"), [("01.jpg", page), ("02.jpg", page), ("03.jpg", page)]);
        CoreTestFiles.WriteZip(Path.Combine(folder, "Harbor 2.cbz"), [("01.jpg", page), ("02.jpg", page), ("03.jpg", page), ("04.jpg", page)]);
        await TestServer.JsonAsync(await admin.PostAsJsonAsync(Api + "admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct));
        await DocumentTests.SettleAsync(server);
        using var reader = server.WithApiKey(await DocumentTests.UserAsync(server, admin, "reader@example.com", ["PAGE_STREAMING"], null));
        var books = (await JsonAsync(reader, "books"))["content"]!.AsArray();
        var book = books[0]!["id"]!.GetValue<string>();
        var series = books[0]!["seriesId"]!.GetValue<string>();

        async Task<IEnumerable<string>> MarkAsync(params object[] items) =>
            (await TestServer.JsonAsync(await reader.PutAsJsonAsync(Api + "reading-marks", new { items }, Ct)))["results"]!.AsArray().Select(result => result!.GetValue<string>());
        async Task<HttpStatusCode> StatusAsync(object item) => (await reader.PutAsJsonAsync(Api + "reading-marks", new { items = new[] { item } }, Ct)).StatusCode;
        async Task<int> CountAsync(string list) => (await JsonAsync(reader, list))["totalElements"]!.GetValue<int>();

        Assert.Equal(["applied", "applied", "stale", "notFound"], await MarkAsync(
            new { mark = "wantToRead", set = true, bookId = book }, new { mark = "wantToRead", set = true, seriesId = series },
            new { mark = "wantToRead", set = false, bookId = book, timestamp = "2020-01-01T00:00:00Z" }, new { mark = "wantToRead", set = true, bookId = "missing" }));
        Assert.Equal(2, (await JsonAsync(reader, "reading-marks")).AsArray().Count);
        var wanted = (await JsonAsync(reader, "want-to-read"))["content"]!.AsArray();
        Assert.Contains(wanted, entry => entry!["book"]?["id"]?.GetValue<string>() == book);
        Assert.Contains(wanted, entry => entry!["series"]?["id"]?.GetValue<string>() == series);
        Assert.Equal(0, (await JsonAsync(admin, "want-to-read"))["totalElements"]!.GetValue<int>());

        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(new { mark = "setAside", set = true, bookId = book }));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(new { mark = "other", set = true, seriesId = series }));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(new { mark = "wantToRead", set = true }));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusAsync(new { mark = "wantToRead", set = true, bookId = book, seriesId = series }));

        // keep reading and up next without the series that was set aside; Komga's lists know nothing of it
        Assert.Equal(HttpStatusCode.NoContent, (await reader.PatchAsJsonAsync(Api + $"books/{book}/read-progress", new { page = 2 }, Ct)).StatusCode);
        Assert.Equal(1, await CountAsync("books/keep-reading"));
        Assert.Equal(["applied"], await MarkAsync(new { mark = "setAside", set = true, seriesId = series }));
        Assert.Equal(0, await CountAsync("books/keep-reading"));
        Assert.Equal(HttpStatusCode.NoContent, (await reader.PatchAsJsonAsync(Api + $"books/{book}/read-progress", new { page = 3 }, Ct)).StatusCode);
        await MarkAsync(new { mark = "setAside", set = true, seriesId = series });
        Assert.Equal(0, await CountAsync("books/ondeck"));
        Assert.Equal(1, await CountAsync("/api/v1/books/ondeck"));

        var entry = Assert.Single((await JsonAsync(reader, "reading-history"))["content"]!.AsArray())!;
        Assert.Equal((book, 1, 3, true), (entry["book"]!["id"]!.GetValue<string>(), entry["fromPage"]!.GetValue<int>(), entry["toPage"]!.GetValue<int>(), entry["completed"]!.GetValue<bool>()));
        var path = Api + "reading-history/" + entry["id"]!.GetValue<string>();
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await reader.DeleteAsync(path, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await reader.DeleteAsync(Api + "reading-history", Ct)).StatusCode);
        Assert.Equal(0, await CountAsync("reading-history"));

        using var anonymous = server.Anonymous();
        foreach (var url in new[] { "reading-marks", "want-to-read", "reading-history", "books/keep-reading" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Api + url, Ct)).StatusCode);
        }
    }
}
