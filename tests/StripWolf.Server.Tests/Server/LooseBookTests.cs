using System.Net;
using System.Text.Json.Nodes;
using StripWolf.Server.Tests.Core;
using StripWolf.Server.Tests.Shared;

namespace StripWolf.Server.Tests.Server;

/// <summary>Loose books: suggestions, joining them to a series without touching the file, scans keeping the join, taking them out again (docs/loose-books.md)</summary>
public class LooseBookTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void WriteComic(string path, int color)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        CoreTestFiles.WriteZip(path, [("01.jpg", CoreTestFiles.Jpeg(300, 450, new SixLabors.ImageSharp.PixelFormats.Rgba32((byte)color, 90, 160)))]);
    }

    private static async Task<JsonObject> LooseAsync(HttpClient client, string libraryId) =>
        (await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/admin/loose-books?library_id={libraryId}", Ct))).AsObject();

    private static JsonNode Book(JsonObject loose, string name) =>
        loose["books"]!.AsArray().Single(book => book!["name"]!.GetValue<string>() == name)!;

    private static async Task<string> SeriesOfAsync(HttpClient client, string bookId) =>
        (await TestServer.JsonAsync(await client.GetAsync($"/api/v1/books/{bookId}", Ct)))["seriesId"]!.GetValue<string>();

    private static async Task<int> BooksCountAsync(HttpClient client, string seriesId) =>
        (await TestServer.JsonAsync(await client.GetAsync($"/api/v1/series/{seriesId}", Ct)))["booksCount"]!.GetValue<int>();

    [Fact]
    public async Task A_loose_book_joins_its_series_keeps_its_id_and_can_be_taken_out_again()
    {
        using var server = new TestServer();
        var root = server.LibraryPath;
        WriteComic(Path.Combine(root, "Tamara", "Tamara - 01 - Het Begin.cbz"), 10);
        WriteComic(Path.Combine(root, "Tamara", "Tamara - 02 - Vriendinnen.cbz"), 20);
        WriteComic(Path.Combine(root, "Lucky Luke", "Lucky Luke 01.cbz"), 30);
        var loosePath = Path.Combine(root, "Tamara - 07 - De Eerste Keer!.cbz");
        WriteComic(loosePath, 70);
        WriteComic(Path.Combine(root, "Tamara - 02 - Nog een keer.cbz"), 21); // number 2 is taken
        File.Copy(Path.Combine(root, "Tamara", "Tamara - 01 - Het Begin.cbz"), Path.Combine(root, "Tamara 1 copy.cbz")); // the same file
        WriteComic(Path.Combine(root, "Something Else.cbz"), 90); // a series the library does not have
        var written = File.GetLastWriteTimeUtc(loosePath);

        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using (var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root, importBarcodeIsbn = false }, Ct))
        {
            var libraryId = (await TestServer.JsonAsync(created))["id"]!.GetValue<string>();
            await DocumentTests.SettleAsync(server);

            var loose = await LooseAsync(admin, libraryId);
            Assert.Equal(4, loose["books"]!.AsArray().Count);
            Assert.Equal(1, loose["sure"]!.GetValue<int>());

            var sure = Book(loose, "Tamara - 07 - De Eerste Keer!");
            Assert.True(sure["sure"]!.GetValue<bool>());
            Assert.Equal("Tamara", sure["suggestedSeriesTitle"]!.GetValue<string>());
            Assert.Equal(["FILE_NAME"], sure["sources"]!.AsArray().Select(source => source!.GetValue<string>()));
            Assert.Equal("Tamara - 07 - De Eerste Keer!.cbz", sure["path"]!.GetValue<string>());
            var bookId = sure["bookId"]!.GetValue<string>();
            var tamaraId = sure["suggestedSeriesId"]!.GetValue<string>();

            var taken = Book(loose, "Tamara - 02 - Nog een keer");
            Assert.False(taken["sure"]!.GetValue<bool>());
            Assert.Equal("NUMBER_TAKEN", taken["reason"]!.GetValue<string>());
            Assert.Equal(tamaraId, taken["suggestedSeriesId"]!.GetValue<string>());

            var copy = Book(loose, "Tamara 1 copy");
            Assert.Equal("SAME_FILE", copy["reason"]!.GetValue<string>());
            Assert.Equal("Tamara - 01 - Het Begin", copy["twin"]!["name"]!.GetValue<string>());
            Assert.Equal(tamaraId, copy["twin"]!["seriesId"]!.GetValue<string>());

            var other = Book(loose, "Something Else");
            Assert.False(other["sure"]!.GetValue<bool>());
            Assert.Null(other["suggestedSeriesId"]?.GetValue<string>());

            // admins only
            using var reader = server.WithApiKey(await DocumentTests.UserAsync(server, admin, "reader@example.com", ["PAGE_STREAMING"], [libraryId]));
            Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync($"/api/stripwolf/v1/admin/loose-books?library_id={libraryId}", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync($"/api/stripwolf/v1/admin/loose-books/join-sure?library_id={libraryId}", null, Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/stripwolf/v1/admin/loose-books", Ct)).StatusCode);

            // join every sure one: the book is in Tamara with its id, the file is untouched
            using (var joined = await admin.PostAsync($"/api/stripwolf/v1/admin/loose-books/join-sure?library_id={libraryId}", null, Ct))
            {
                Assert.Equal(1, (await TestServer.JsonAsync(joined))["joined"]!.GetValue<int>());
            }
            Assert.Equal(tamaraId, await SeriesOfAsync(admin, bookId));
            Assert.Equal(3, await BooksCountAsync(admin, tamaraId));
            Assert.True(File.Exists(loosePath));
            Assert.Equal(written, File.GetLastWriteTimeUtc(loosePath));
            loose = await LooseAsync(admin, libraryId);
            Assert.Equal(3, loose["books"]!.AsArray().Count);
            var joins = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/loose-books/joins?library_id={libraryId}", Ct))).AsArray();
            var join = Assert.Single(joins)!;
            Assert.Equal(bookId, join["bookId"]!.GetValue<string>());
            Assert.Equal(tamaraId, join["seriesId"]!.GetValue<string>());
            Assert.Equal(loosePath, join["path"]!.GetValue<string>());

            // a full scan keeps it there
            (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
            await DocumentTests.SettleAsync(server);
            Assert.Equal(tamaraId, await SeriesOfAsync(admin, bookId));
            Assert.Equal(3, await BooksCountAsync(admin, tamaraId));
            Assert.Equal(3, (await LooseAsync(admin, libraryId))["books"]!.AsArray().Count);

            // join another one by hand, to the series the admin picked
            var takenId = taken["bookId"]!.GetValue<string>();
            using (var byHand = await admin.PostAsJsonAsync($"/api/stripwolf/v1/admin/loose-books/join?library_id={libraryId}",
                new { joins = new[] { new { bookId = takenId, seriesId = tamaraId }, new { bookId = "nope", seriesId = tamaraId } } }, Ct))
            {
                var result = await TestServer.JsonAsync(byHand);
                Assert.Equal(1, result["joined"]!.GetValue<int>());
                Assert.Equal(1, result["skipped"]!.GetValue<int>());
            }
            Assert.Equal(tamaraId, await SeriesOfAsync(admin, takenId));
            Assert.Equal(4, await BooksCountAsync(admin, tamaraId));

            // take the first one out again: a one-shot with the same id
            var path = Uri.EscapeDataString(loosePath);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/stripwolf/v1/admin/loose-books/joins?library_id={libraryId}&path={path}", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/stripwolf/v1/admin/loose-books/joins?library_id={libraryId}&path={path}", Ct)).StatusCode);
            Assert.NotEqual(tamaraId, await SeriesOfAsync(admin, bookId));
            Assert.Equal(3, await BooksCountAsync(admin, tamaraId));
            Assert.Contains(bookId, (await LooseAsync(admin, libraryId))["books"]!.AsArray().Select(book => book!["bookId"]!.GetValue<string>()));

            (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
            await DocumentTests.SettleAsync(server);
            Assert.NotEqual(tamaraId, await SeriesOfAsync(admin, bookId));
            Assert.Equal(tamaraId, await SeriesOfAsync(admin, takenId));
        }
    }
}
