using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using StripWolf.Server.Tests.Core;
using StripWolf.Server.Tests.Core.Naming;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// Books without ComicInfo.xml: series title, book titles and numbers come from the file names (docs/file-names.md), with Robin's
/// folder of "Die Schiffbrüchigen von Ythaq" in two naming styles
/// </summary>
public class FileNamingTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Robins_Ythaq_folder_is_named_and_sorted_by_number()
    {
        using var server = new TestServer();
        var folder = Path.Combine(server.LibraryPath, "Comic  die.schiffbruechigen.von.ythaq");
        Directory.CreateDirectory(folder);
        foreach (var name in BookNameParserTests.Ythaq)
        {
            var entries = new List<(string, byte[])> { ("1.jpg", CoreTestFiles.Jpeg(30, 45)) };
            if (name.Contains(".03--", StringComparison.Ordinal))
            {
                // ComicInfo wins over the file name
                entries.Add(("ComicInfo.xml", Encoding.UTF8.GetBytes(
                    "<?xml version=\"1.0\"?><ComicInfo><Title>Seufzer der Sterne</Title><Number>3</Number></ComicInfo>")));
            }
            CoreTestFiles.WriteZip(Path.Combine(folder, name + ".cbz"), entries);
        }

        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var libraryId = (await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/libraries", new { name = "Deutsch", root = server.LibraryPath }, Ct)))["id"]!
            .GetValue<string>();
        await server.WaitForIdleAsync();

        var series = Assert.Single((await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/series?unpaged=true", Ct)))["content"]!.AsArray())!;
        Assert.Equal("Comic  die.schiffbruechigen.von.ythaq", series["name"]!.GetValue<string>());
        Assert.Equal("Die Schiffbrüchigen von Ythaq", series["metadata"]!["title"]!.GetValue<string>());

        var books = await BooksAsync(admin, series["id"]!.GetValue<string>());
        Assert.Equal(Enumerable.Range(1, 12), books.Select(book => book!["number"]!.GetValue<int>()));
        Assert.Equal(Enumerable.Range(1, 12).Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            books.Select(book => book!["metadata"]!["number"]!.GetValue<string>()));
        Assert.Equal("Terra incognita", Title(books[0]));
        Assert.Equal("Seufzer der Sterne", Title(books[2]));
        Assert.Equal("Nehorf-capitol transit", Title(books[9]));
        Assert.Equal("Die Schlüssel des Nichts", Title(books[11]));
        Assert.Equal("die.schiffbruechigen.von.ythaq.01--terra.incognita.(splitter.2006)", books[0]!["name"]!.GetValue<string>());

        // a locked title stays when the rules change
        var locked = books[1]!["id"]!.GetValue<string>();
        using (var patch = await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{locked}/metadata", new { title = "Mine", titleLock = true }, Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode);
        }

        // English only: "ue" no longer matches "ü", so the series takes the spelling of the other eleven files
        using (var patch = await admin.PatchAsJsonAsync($"/api/stripwolf/v1/libraries/{libraryId}", new { namingLanguages = new[] { "en" } }, Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode);
        }
        await server.WaitForIdleAsync();
        var library = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/libraries/{libraryId}", Ct));
        Assert.Equal(["en"], library["namingLanguages"]!.AsArray().Select(code => code!.GetValue<string>()));
        var renamed = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series/{series["id"]!.GetValue<string>()}", Ct));
        Assert.Equal("Die schiffbruechigen von ythaq", renamed["metadata"]!["title"]!.GetValue<string>());
        books = await BooksAsync(admin, series["id"]!.GetValue<string>());
        Assert.Equal("Mine", Title(books[1]));
        Assert.Equal("Seufzer der Sterne", Title(books[2]));

        // only known languages
        using var bad = await admin.PatchAsJsonAsync($"/api/stripwolf/v1/libraries/{libraryId}", new { namingLanguages = new[] { "xx" } }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    private static string Title(JsonNode? book) => book!["metadata"]!["title"]!.GetValue<string>();

    private static async Task<JsonArray> BooksAsync(HttpClient admin, string seriesId) =>
        (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series/{seriesId}/books?unpaged=true&sort=metadata.numberSort,asc", Ct)))["content"]!.AsArray();
}
