using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// The background title search (library option matchIsbnByTitle, docs/isbn-lookup.md, "Matching by title"): a sure match of the KB's
/// real answers becomes the book's ISBN with source MATCHED after the barcode search; a book without a title of its own is not
/// searched; an ISBN a person removed is not set again; a refusal slows the search down
/// </summary>
public class TitleMatchServerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeKb : HttpMessageHandler
    {
        public ConcurrentQueue<Uri> Searches { get; } = new();

        public HttpStatusCode? Refuse { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var query = Uri.UnescapeDataString(uri.Query);
            var search = uri.Host == "jsru.kb.nl" || query.Contains("FILTER(CONTAINS", StringComparison.Ordinal);
            if (search)
            {
                Searches.Enqueue(uri);
            }
            if (search && Refuse is { } status)
            {
                var refused = new HttpResponseMessage(status);
                refused.Headers.Add("Retry-After", "120");
                return refused;
            }
            string body;
            switch (uri.Host)
            {
                case "jsru.kb.nl" when query.Contains("bloempot", StringComparison.Ordinal):
                    body = await File.ReadAllTextAsync(CatalogueSearchTests.Fixture("kb-sru-stalen-bloempot.xml"), cancellationToken);
                    break;
                case "data.bibliotheken.nl" when search && query.Contains("\"bloempot\"", StringComparison.Ordinal):
                    body = await File.ReadAllTextAsync(CatalogueSearchTests.Fixture("kb-ld-stalen-bloempot.json"), cancellationToken);
                    break;
                case "data.bibliotheken.nl":
                    body = """{"head": {"vars": []}, "results": {"bindings": []}}""";
                    break;
                default:
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8) };
        }
    }

    private static async Task<(HttpClient Admin, string Titled, string Untitled)> SetUpAsync(TestServer server, FakeKb fake, bool option = true)
    {
        server.Settings["StripWolf:IsbnLookup:RequestIntervalMilliseconds"] = "0";
        server.Settings["StripWolf:IsbnLookup:TitleMatchIntervalSeconds"] = "1";
        server.ExtraServices = services => services.AddSingleton(new StripWolf.Server.Catalogues.CatalogueTransport(fake));
        var folder = Path.Combine(server.LibraryPath, "Suske en Wiske");
        Directory.CreateDirectory(folder);
        CoreTestFiles.WriteZip(Path.Combine(folder, "Suske en Wiske 145 - De stalen bloempot.cbz"), [("01.jpg", CoreTestFiles.Jpeg(200, 300)), ("02.jpg", CoreTestFiles.Jpeg(200, 300))]);
        CoreTestFiles.WriteZip(Path.Combine(folder, "Suske en Wiske 146.cbz"), [("01.jpg", CoreTestFiles.Jpeg(200, 300)), ("02.jpg", CoreTestFiles.Jpeg(200, 300))]);
        var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        // barcodes on (the default): the title search waits for the barcode search, which finds nothing on these pages
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Nederlands", root = server.LibraryPath, namingLanguages = new[] { "nl" }, matchIsbnByTitle = option }, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        var books = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray();
        string Id(string name) => books.Single(b => b!["name"]!.GetValue<string>().Contains(name, StringComparison.Ordinal))!["id"]!.GetValue<string>();
        return (admin, Id("bloempot"), Id("146"));
    }

    private static async Task<(string Isbn, string Source)> IsbnAsync(HttpClient admin, string id)
    {
        var metadata = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{id}", Ct)))["metadata"]!;
        return (metadata["isbn"]!.GetValue<string>(), metadata["isbnSource"]?.GetValue<string>() ?? "");
    }

    /// <summary>Runs the search until no book waits (each run makes one search, at most one a second here)</summary>
    private static async Task RunAsync(TestServer server, string libraryId)
    {
        var service = server.Services.GetRequiredService<TitleMatchService>();
        for (var i = 0; i < 4; i++)
        {
            await service.RunAsync(libraryId, Ct);
            await Task.Delay(1100, Ct);
        }
    }

    [Fact]
    public async Task A_sure_match_becomes_the_isbn_of_a_book_and_a_removed_one_stays_removed()
    {
        var fake = new FakeKb();
        using var server = new TestServer();
        var (admin, titled, untitled) = await SetUpAsync(server, fake);
        using var _ = admin;
        var libraryId = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/libraries", Ct)))[0]!["id"]!.GetValue<string>();
        await RunAsync(server, libraryId);

        var (isbn, source) = await IsbnAsync(admin, titled);
        Assert.Equal("MATCHED", source);
        Assert.StartsWith("97890", isbn);
        // the book without a title of its own ("Suske en Wiske 146") was not searched: every search was for the bloempot
        Assert.Equal("", (await IsbnAsync(admin, untitled)).Isbn);
        Assert.NotEmpty(fake.Searches);
        Assert.All(fake.Searches, uri => Assert.Contains("bloempot", Uri.UnescapeDataString(uri.Query)));

        // a person removes the ISBN: the title search does not set it again
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{titled}/metadata", new { isbn = "" }, Ct)).EnsureSuccessStatusCode();
        var searches = fake.Searches.Count;
        await RunAsync(server, libraryId);
        Assert.Equal("", (await IsbnAsync(admin, titled)).Isbn);
        Assert.Equal(searches, fake.Searches.Count);
    }

    [Fact]
    public async Task Nothing_is_searched_without_the_option()
    {
        var fake = new FakeKb();
        using var server = new TestServer();
        var (admin, titled, _) = await SetUpAsync(server, fake, option: false);
        using var _admin = admin;
        var libraryId = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/libraries", Ct)))[0]!["id"]!.GetValue<string>();
        await server.Services.GetRequiredService<TitleMatchService>().RunAsync(libraryId, Ct);
        Assert.Empty(fake.Searches);
        Assert.Equal("", (await IsbnAsync(admin, titled)).Isbn);
    }

    [Fact]
    public async Task A_refusal_slows_the_search_down_and_is_tried_again_later()
    {
        var fake = new FakeKb { Refuse = HttpStatusCode.TooManyRequests };
        using var server = new TestServer();
        var (admin, titled, _) = await SetUpAsync(server, fake);
        using var _admin = admin;
        var libraryId = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/libraries", Ct)))[0]!["id"]!.GetValue<string>();
        var service = server.Services.GetRequiredService<TitleMatchService>();
        await service.RunAsync(libraryId, Ct);

        Assert.Equal("", (await IsbnAsync(admin, titled)).Isbn);
        var pace = server.Services.GetRequiredService<TitleMatchPace>();
        Assert.True(pace.Spacing("KB") >= TimeSpan.FromSeconds(2), pace.Spacing("KB").ToString());
        // the catalogue is blocked for its Retry-After: the next search waits for the block's end plus the doubled spacing
        Assert.True(pace.NextAt("KB", null) > DateTimeOffset.UtcNow + TimeSpan.FromSeconds(100));
        var searches = fake.Searches.Count;
        fake.Refuse = null;
        await service.RunAsync(libraryId, Ct);
        Assert.Equal(searches, fake.Searches.Count);
    }
}
