using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// "Fetch details" over the API (docs/stripwolf-api.md, "ISBN lookup"): searching a book's album by title in the KB (fake
/// network answering with the KB's real answers), the details of a picked ISBN, and saving the pick with ISBN source MATCHED
/// </summary>
public class CatalogueSearchServerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeKb : HttpMessageHandler
    {
        public ConcurrentQueue<Uri> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Requests.Enqueue(uri);
            var query = Uri.UnescapeDataString(uri.Query);
            string body;
            switch (uri.Host)
            {
                case "jsru.kb.nl":
                    Assert.Contains("dc.title all \"bloempot stalen\"", query);
                    body = await File.ReadAllTextAsync(CatalogueSearchTests.Fixture("kb-sru-stalen-bloempot.xml"), cancellationToken);
                    break;
                case "data.bibliotheken.nl" when query.Contains("FILTER(CONTAINS", StringComparison.Ordinal):
                    Assert.Contains("\"bloempot\"", query);
                    body = await File.ReadAllTextAsync(CatalogueSearchTests.Fixture("kb-ld-stalen-bloempot.json"), cancellationToken);
                    break;
                case "data.bibliotheken.nl":
                    body = query.Contains(NationalLibraryParserTests.DutchIsbn, StringComparison.Ordinal)
                        ? NationalLibraryParserTests.KbAnswer()
                        : """{"head": {"vars": []}, "results": {"bindings": []}}""";
                    break;
                default:
                    // the other catalogues of the Dutch ISBN group know nothing
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8) };
        }
    }

    [Fact]
    public async Task A_book_is_found_by_title_and_the_picked_isbn_is_saved_as_matched()
    {
        var fake = new FakeKb();
        using var server = new TestServer();
        server.Settings["StripWolf:IsbnLookup:RequestIntervalMilliseconds"] = "0";
        server.ExtraServices = services => services.AddSingleton(new StripWolf.Server.Catalogues.CatalogueTransport(fake));
        var path = Path.Combine(server.LibraryPath, "Suske en Wiske", "Suske en Wiske 145 - De stalen bloempot.cbz");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        CoreTestFiles.WriteZip(path, [("01.jpg", CoreTestFiles.Jpeg(200, 300)), ("02.jpg", CoreTestFiles.Jpeg(200, 300))]);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Nederlands", root = server.LibraryPath, importBarcodeIsbn = false, namingLanguages = new[] { "nl" } }, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        var book = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]![0]!;
        var id = book["id"]!.GetValue<string>();

        // the book's own title, series and number; only the Dutch catalogue (by the library's language)
        var search = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{id}/catalogue-search", Ct));
        Assert.Equal("De stalen bloempot", search["query"]!["title"]!.GetValue<string>());
        Assert.Equal("Suske en Wiske", search["query"]!["series"]!.GetValue<string>());
        Assert.Equal("145", search["query"]!["number"]!.GetValue<string>());
        Assert.Equal(["KB"], search["catalogues"]!.AsArray().Select(c => c!.GetValue<string>()));
        Assert.Empty(search["unavailable"]!.AsArray());
        var first = search["candidates"]![0]!;
        Assert.Equal("145", first["number"]!.GetValue<string>());
        Assert.Equal("KB", first["catalogue"]!.GetValue<string>());
        Assert.Contains(search["candidates"]!.AsArray(), c => c!["isbn"]!.GetValue<string>() == "9789002242052");
        Assert.True(search["candidates"]!.AsArray().Count <= 8);
        // the book was not changed
        var metadata = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{id}", Ct)))["metadata"]!;
        Assert.Equal("", metadata["isbn"]!.GetValue<string>());

        // a search with the person's own words
        var own = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{id}/catalogue-search?title={Uri.EscapeDataString("Stalen bloempot")}&series=&number=", Ct));
        Assert.Equal("Stalen bloempot", own["query"]!["title"]!.GetValue<string>());
        Assert.Null(own["query"]!["number"]);

        // the details of an ISBN, without changing a book
        var details = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/isbn-lookup/{NationalLibraryParserTests.DutchIsbn}", Ct));
        Assert.True(details["found"]!.GetValue<bool>());
        Assert.Equal("De gezanten van Ghana", details["title"]!.GetValue<string>());
        Assert.Equal("KB", details["fieldSources"]!["title"]!.GetValue<string>());
        Assert.NotEmpty(details["links"]!.AsArray());
        Assert.False((await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/isbn-lookup/9789002242052", Ct)))["found"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/stripwolf/v1/isbn-lookup/12345", Ct)).StatusCode);

        // the pick is saved as an edit with the weaker source; other sources are refused
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{id}/metadata", new { isbn = "9789002242052", isbnSource = "BARCODE" }, Ct)).StatusCode);
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{id}/metadata", new { isbn = "9789002242052", isbnSource = "MATCHED" }, Ct)).EnsureSuccessStatusCode();
        metadata = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{id}", Ct)))["metadata"]!;
        Assert.Equal("9789002242052", metadata["isbn"]!.GetValue<string>());
        Assert.Equal("MATCHED", metadata["isbnSource"]!.GetValue<string>());
        // the same ISBN typed again keeps its source; another one typed is the user's
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{id}/metadata", new { isbn = "9789002242052", isbnLock = true }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("MATCHED", (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{id}", Ct)))["metadata"]!["isbnSource"]!.GetValue<string>());
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{id}/metadata", new { isbn = "9789002124594" }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal("USER", (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{id}", Ct)))["metadata"]!["isbnSource"]!.GetValue<string>());

        // the search by ISBN source finds picked ISBNs
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{id}/metadata", new { isbn = "9789002242052", isbnSource = "MATCHED" }, Ct)).EnsureSuccessStatusCode();
        var found = await TestServer.JsonAsync(await admin.PostAsync("/api/stripwolf/v1/books/list",
            new StringContent("""{"condition":{"isbnSource":{"operator":"is","value":"MATCHED"}}}""", Encoding.UTF8, "application/json"), Ct));
        Assert.Equal(1, found["totalElements"]!.GetValue<int>());
    }

    [Fact]
    public async Task Readers_cannot_search_catalogues()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/users", new { email = "reader@example.org", password = "reader-password-1", roles = new[] { "PAGE_STREAMING" } }, Ct))
            .EnsureSuccessStatusCode();
        using var reader = server.WithBasic("reader@example.org", "reader-password-1");
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/stripwolf/v1/books/x/catalogue-search", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/stripwolf/v1/isbn-lookup/9789002242052", Ct)).StatusCode);
    }
}
