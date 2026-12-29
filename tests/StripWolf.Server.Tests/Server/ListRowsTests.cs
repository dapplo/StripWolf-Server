using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace StripWolf.Server.Tests.Server;

/// <summary>The compact form of the series and book lists (docs/stripwolf-api.md, "List rows")</summary>
public class ListRowsTests(ScannedServer server) : IClassFixture<ScannedServer>
{
    private const string Api = "/api/stripwolf/v1/";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonNode> SendAsync(HttpClient client, string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), Api + path);
        if (method == "POST")
        {
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        }
        return await TestServer.JsonAsync(await client.SendAsync(request, Ct));
    }

    private static async Task DoneAsync(Task<HttpResponseMessage> request) => Assert.Equal(HttpStatusCode.NoContent, (await request).StatusCode);

    private static JsonObject BookRow(JsonNode book) => new()
    {
        ["id"] = book["id"]!.DeepClone(),
        ["seriesId"] = book["seriesId"]!.DeepClone(),
        ["seriesTitle"] = book["seriesTitle"]!.DeepClone(),
        ["number"] = book["metadata"]!["number"]!.DeepClone(),
        ["title"] = book["metadata"]!["title"]!.DeepClone(),
        ["pages"] = book["media"]!["pagesCount"]!.DeepClone(),
        ["readPage"] = book["readProgress"]?["page"]!.DeepClone(),
        ["completed"] = book["readProgress"]?["completed"]!.DeepClone() ?? false,
        ["coverETag"] = book["thumbnailId"]?.DeepClone(),
    };

    private static JsonObject SeriesRow(JsonNode series) => new()
    {
        ["id"] = series["id"]!.DeepClone(),
        ["title"] = series["metadata"]!["title"]!.DeepClone(),
        ["titleSort"] = series["metadata"]!["titleSort"]!.DeepClone(),
        ["books"] = series["booksCount"]!.DeepClone(),
        ["read"] = series["booksReadCount"]!.DeepClone(),
        ["inProgress"] = series["booksInProgressCount"]!.DeepClone(),
        ["lastModified"] = series["lastModified"]!.DeepClone(),
        ["coverETag"] = series["thumbnailId"]?.DeepClone(),
        ["oneshot"] = series["oneshot"]!.DeepClone(),
    };

    private static JsonObject WantedRow(JsonNode entry) => new()
    {
        ["book"] = entry["book"] is { } book ? BookRow(book) : null,
        ["series"] = entry["series"] is { } series ? SeriesRow(series) : null,
        ["added"] = entry["added"]!.DeepClone(),
    };

    [Fact]
    public async Task Every_list_has_the_same_items_in_the_same_order_as_rows()
    {
        // the admin sees every series; one is needed to keep reading and another for the next book
        using var admin = server.Admin();
        var series = (await SendAsync(admin, "GET", "series?unpaged=true"))["content"]!.AsArray();
        var books = (await SendAsync(admin, "GET", "books?unpaged=true"))["content"]!.AsArray();
        var seriesIds = series.Select(one => one!["id"]!.GetValue<string>()).ToArray();
        var bookIds = books.Select(book => book!["id"]!.GetValue<string>()).ToArray();
        var list = (await TestServer.JsonAsync(await admin.PostAsJsonAsync(Api + "readlists", new { name = "Rows", ordered = true, bookIds = bookIds.Reverse() }, Ct)))["id"];
        var collection = (await TestServer.JsonAsync(await admin.PostAsJsonAsync(Api + "collections", new { name = "Rows", ordered = true, seriesIds = seriesIds.Reverse() }, Ct)))["id"];
        var shelf = (await TestServer.JsonAsync(await admin.PostAsJsonAsync(Api + "admin/shelves", new { name = "Rows", labelsAny = new[] { "rows" } }, Ct)))["id"];
        await DoneAsync(admin.PostAsJsonAsync(Api + $"admin/shelves/{shelf}/series", new { seriesIds }, Ct));
        // one book in progress, the first book of another series read, and something to read next
        await DoneAsync(admin.PatchAsJsonAsync(Api + $"books/{bookIds[0]}/read-progress", new { page = 1, completed = false }, Ct));
        var other = books.First(book => book!["seriesId"]!.GetValue<string>() != books[0]!["seriesId"]!.GetValue<string>())!["id"];
        await DoneAsync(admin.PatchAsJsonAsync(Api + $"books/{other}/read-progress", new { completed = true }, Ct));
        await TestServer.JsonAsync(await admin.PutAsJsonAsync(Api + "reading-marks", new
        {
            items = new object[] { new { mark = "wantToRead", set = true, bookId = bookIds[^1] }, new { mark = "wantToRead", set = true, seriesId = seriesIds[0] } },
        }, Ct));

        foreach (var (method, path, row) in new (string, string, Func<JsonNode, JsonObject>)[]
        {
            ("POST", "books/list", BookRow),
            ("GET", "books/new", BookRow),
            ("GET", "books/keep-reading", BookRow),
            ("GET", "books/ondeck", BookRow),
            ("GET", $"readlists/{list}/books", BookRow),
            ("POST", "series/list", SeriesRow),
            ("GET", "series/new", SeriesRow),
            ("GET", "series/updated", SeriesRow),
            ("GET", $"collections/{collection}/series", SeriesRow),
            ("GET", $"shelves/{shelf}/series", SeriesRow),
            ("GET", "want-to-read", WantedRow),
        })
        {
            var full = await SendAsync(admin, method, path + "?size=500");
            var rows = await SendAsync(admin, method, path + "/rows?size=500");
            Assert.True(full["content"]!.AsArray().Count > 0 || path == "books/ondeck", path + " is empty");
            var expected = new JsonArray([.. full["content"]!.AsArray().Select(item => row(item!))]);
            Assert.True(JsonNode.DeepEquals(expected, rows["rows"]), $"{path}: {rows["rows"]} is not {expected}");
            Assert.Equal(full["totalElements"]!.GetValue<long>(), rows["total"]!.GetValue<long>());
            Assert.False(rows["hasMore"]!.GetValue<bool>());

            // page by page, with and without the total
            var count = expected.Count;
            foreach (var total in new[] { true, false })
            {
                for (var page = 0; page <= count; page++)
                {
                    var one = await SendAsync(admin, method, $"{path}/rows?size=1&page={page}" + (total ? "" : "&total=false"));
                    Assert.Equal(page < count ? 1 : 0, one["rows"]!.AsArray().Count);
                    Assert.Equal(page < count - 1, one["hasMore"]!.GetValue<bool>());
                    if (total)
                    {
                        Assert.Equal(count, one["total"]!.GetValue<long>());
                    }
                }
            }
        }

        // not counted when the caller does not want it
        Assert.Null((await SendAsync(admin, "POST", "books/list/rows?total=false"))["total"]);
        Assert.Null((await SendAsync(admin, "GET", "series/new/rows?total=false"))["total"]);
    }

    [Fact]
    public async Task The_cover_tag_of_a_row_is_the_etag_of_the_cover()
    {
        using var admin = server.Admin();
        foreach (var (list, covers) in new[] { ("series/new/rows", "series"), ("books/new/rows", "books") })
        {
            var row = (await SendAsync(admin, "GET", list))["rows"]!.AsArray().First(one => one!["coverETag"] is not null)!;
            using var cover = await admin.GetAsync(Api + $"{covers}/{row["id"]}/thumbnail", Ct);
            Assert.Equal($"\"{row["coverETag"]}\"", cover.Headers.ETag!.Tag);
        }
    }

    [Fact]
    public async Task Rows_follow_the_same_rules_as_the_lists()
    {
        using var reader = server.Reader();
        using var anonymous = server.Anonymous();
        foreach (var path in new[] { "collections/none/series/rows", "readlists/none/books/rows", "shelves/none/series/rows" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync(Api + path, Ct)).StatusCode);
        }
        foreach (var path in new[] { "books/new/rows", "books/ondeck/rows", "series/updated/rows", "want-to-read/rows" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Api + path, Ct)).StatusCode);
        }
    }
}
