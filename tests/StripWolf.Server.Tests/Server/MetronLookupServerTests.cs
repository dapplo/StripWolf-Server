using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// Filling the metadata of comics without an ISBN by the UPC of their barcode from Metron (docs/isbn-lookup.md, "UPC lookup"),
/// against a fake Metron
/// </summary>
public class MetronLookupServerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeMetron : HttpMessageHandler
    {
        public ConcurrentQueue<HttpRequestMessage> Requests { get; } = new();

        public HttpStatusCode? Status { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Enqueue(request);
            var uri = request.RequestUri!;
            if (uri.Host != "metron.cloud")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
            Assert.Equal("https", uri.Scheme);
            if (Status is { } status)
            {
                return Task.FromResult(new HttpResponseMessage(status));
            }
            var body = (uri.AbsolutePath, uri.Query) switch
            {
                ("/api/issue/", "?upc=75960609558200111") => MetronParserTests.ListAnswer(),
                // the second cover is not in Metron by its own UPC, but the issue is
                ("/api/issue/", "?upc_starts_with=759606095582001") => MetronParserTests.ListAnswer(),
                ("/api/issue/", _) => MetronParserTests.ListAnswer(null),
                ("/api/issue/113906/", _) => MetronParserTests.IssueAnswer(),
                _ => null,
            };
            return Task.FromResult(body is null ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body.TrimStart(), Encoding.UTF8, "application/json") });
        }
    }

    /// <summary>A comic whose ComicInfo.xml holds a GTIN (a UPC with its add-on, as the barcode search stores it too)</summary>
    private static void WriteComic(string path, string gtin)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var info = $"<?xml version=\"1.0\"?><ComicInfo><GTIN>{gtin}</GTIN></ComicInfo>";
        CoreTestFiles.WriteZip(path, [("01.jpg", CoreTestFiles.Jpeg(200, 300)), ("02.jpg", CoreTestFiles.Jpeg(200, 300)), ("ComicInfo.xml", Encoding.UTF8.GetBytes(info))]);
    }

    private static TestServer Server(FakeMetron fake, bool account, bool token = true, bool password = false)
    {
        var server = new TestServer();
        server.Settings["StripWolf:IsbnLookup:RequestIntervalMilliseconds"] = "0";
        if (account && token)
        {
            server.Settings["StripWolf:IsbnLookup:MetronApiToken"] = "metron-token";
        }
        if (account && password)
        {
            server.Settings["StripWolf:IsbnLookup:MetronUsername"] = "robin";
            server.Settings["StripWolf:IsbnLookup:MetronPassword"] = "secret";
        }
        server.ExtraServices = services => services.AddSingleton(new StripWolf.Server.Catalogues.CatalogueTransport(fake));
        return server;
    }

    private static async Task<HttpClient> StartAsync(TestServer server)
    {
        // Moon Knight 001: the first cover, as Metron knows it; MK 001: another cover of the same issue; Moon Knight 002: an issue Metron lacks
        var series = Path.Combine(server.LibraryPath, "Moon Knight");
        WriteComic(Path.Combine(series, "Moon Knight 001.cbz"), "75960609558200111");
        WriteComic(Path.Combine(server.LibraryPath, "Moon Knight Covers", "MK 001.cbz"), "75960609558200121");
        WriteComic(Path.Combine(series, "Moon Knight 002.cbz"), "75960609558200211");
        var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using (var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "English", root = server.LibraryPath, importBarcodeIsbn = false, lookupIsbnMetadata = true }, Ct))
        {
            created.EnsureSuccessStatusCode();
        }
        await DocumentTests.SettleAsync(server);
        return admin;
    }

    private static async Task<Dictionary<string, JsonNode>> BooksAsync(HttpClient client) =>
        (await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray()
            .ToDictionary(book => book!["name"]!.GetValue<string>(), book => book!);

    [Fact]
    public async Task Comics_without_an_isbn_are_filled_by_their_upc()
    {
        var fake = new FakeMetron();
        // a token wins over user name and password
        using var server = Server(fake, account: true, token: true, password: true);
        using var admin = await StartAsync(server);

        var books = await BooksAsync(admin);
        var first = books["Moon Knight 001"]["metadata"]!;
        Assert.Equal("The Midnight Mission; Bonus Story", first["title"]!.GetValue<string>());
        Assert.Equal("Marc Spector opens the Midnight Mission to help the people of New York.", first["summary"]!.GetValue<string>());
        Assert.Equal("2021-09-01", first["releaseDate"]!.GetValue<string>());
        Assert.Contains("Jed MacKay/writer", first["authors"]!.AsArray().Select(a => a!["name"]!.GetValue<string>() + "/" + a["role"]!.GetValue<string>()));
        Assert.Equal("Metron", first["links"]![0]!["label"]!.GetValue<string>());
        Assert.Equal("https://metron.cloud/issue/moon-knight-2021-1/", first["links"]![0]!["url"]!.GetValue<string>());
        // the other cover: found by the issue's UPC without the cover and printing digits
        Assert.Equal("The Midnight Mission; Bonus Story", books["MK 001"]["metadata"]!["title"]!.GetValue<string>());
        // not in Metron: unchanged
        Assert.Equal("Moon Knight 002", books["Moon Knight 002"]["metadata"]!["title"]!.GetValue<string>());

        // every request signed in with the API token (a Bearer header), over HTTPS, to metron.cloud only
        Assert.All(fake.Requests, r =>
        {
            Assert.Equal("metron.cloud", r.RequestUri!.Host);
            Assert.Equal("Bearer", r.Headers.Authorization!.Scheme);
            Assert.Equal("metron-token", r.Headers.Authorization.Parameter);
        });
        // each code asked once by its UPC; the unknown one also by the issue's prefix
        Assert.Equal(1, fake.Requests.Count(r => r.RequestUri!.Query == "?upc=75960609558200111"));
        Assert.Equal(1, fake.Requests.Count(r => r.RequestUri!.Query == "?upc_starts_with=759606095582002"));

        // the book page shows what came from Metron, by the UPC
        var lookup = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{books["Moon Knight 001"]["id"]!.GetValue<string>()}/isbn-lookup", Ct));
        Assert.Equal(MetronParserTests.UpcKey, lookup["isbn"]!.GetValue<string>());
        Assert.Equal("APPLIED", lookup["result"]!.GetValue<string>());
        var fields = lookup["fields"]!.AsArray().ToDictionary(f => f!["field"]!.GetValue<string>(), f => string.Join("+", f!["sources"]!.AsArray().Select(s => s!.GetValue<string>())));
        Assert.Equal("METRON", fields["title"]);
        Assert.Equal("METRON", fields["authors"]);

        // a rescan asks nobody again; the stats count the UPCs and nothing pending
        var asked = fake.Requests.Count;
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{books["Moon Knight 001"]["libraryId"]!.GetValue<string>()}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        Assert.Equal(asked, fake.Requests.Count);
        var stats = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/libraries/stats", Ct)))[0]!;
        Assert.Equal(3, stats["booksUpcCount"]!.GetValue<int>());
        Assert.Equal(0, stats["booksIsbnLookupPendingCount"]!.GetValue<int>());

        // the catalogue health names Metron and what it is asked about
        var metron = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/isbn-lookup/catalogues", Ct))).AsArray()
            .Single(c => c!["source"]!.GetValue<string>() == "METRON")!;
        Assert.Equal(["UPC"], metron["prefixes"]!.AsArray().Select(p => p!.GetValue<string>()));
        Assert.Equal("OK", metron["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task Without_an_account_metron_is_never_asked_and_the_upcs_wait()
    {
        var fake = new FakeMetron();
        using var server = Server(fake, account: false);
        using var admin = await StartAsync(server);

        Assert.DoesNotContain(fake.Requests, r => r.RequestUri!.Host == "metron.cloud");
        var stats = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/libraries/stats", Ct)))[0]!;
        Assert.Equal(3, stats["booksUpcCount"]!.GetValue<int>());
        // nothing counts as pending while nobody can be asked (they are looked up once an account is entered)
        Assert.Equal(0, stats["booksIsbnLookupPendingCount"]!.GetValue<int>());
        var books = await BooksAsync(admin);
        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.GetAsync($"/api/stripwolf/v1/books/{books["Moon Knight 001"]["id"]!.GetValue<string>()}/isbn-lookup", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_refused_account_stops_asking_and_says_why()
    {
        var fake = new FakeMetron { Status = HttpStatusCode.Unauthorized };
        using var server = Server(fake, account: true);
        using var admin = await StartAsync(server);

        // one refused request, then Metron is not asked again for the other books
        Assert.Single(fake.Requests);
        var metron = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/isbn-lookup/catalogues", Ct))).AsArray()
            .Single(c => c!["source"]!.GetValue<string>() == "METRON")!;
        Assert.Equal("RATE_LIMITED", metron["status"]!.GetValue<string>());
        Assert.Equal(StripWolf.Server.Catalogues.CatalogueClient.MetronSignInRefused, metron["lastProblem"]!.GetValue<string>());
        // the book asked about is tried again later and its page says why not now; the others (Metron is the only catalogue of a
        // UPC) wait unasked for the block to end, when the lookup is planned to go on
        var books = await BooksAsync(admin);
        var asked = 0;
        foreach (var book in books.Values)
        {
            using var response = await admin.GetAsync($"/api/stripwolf/v1/books/{book["id"]!.GetValue<string>()}/isbn-lookup", Ct);
            if (response.StatusCode == HttpStatusCode.NoContent)
            {
                continue;
            }
            var lookup = await TestServer.JsonAsync(response);
            Assert.Equal("FAILED", lookup["result"]!.GetValue<string>());
            Assert.Equal("METRON", lookup["unavailable"]![0]!["source"]!.GetValue<string>());
            asked++;
        }
        Assert.Equal(1, asked);
        var libraryId = books.Values.First()["libraryId"]!.GetValue<string>();
        Assert.NotNull(server.Services.GetRequiredService<PlannedTasks>().PlannedAt(new LookupIsbnTask(libraryId).Key));
    }

    [Fact]
    public async Task Without_a_token_the_user_name_and_password_sign_in()
    {
        var fake = new FakeMetron();
        using var server = Server(fake, account: true, token: false, password: true);
        using var admin = await StartAsync(server);

        var metronRequests = fake.Requests.Where(r => r.RequestUri!.Host == "metron.cloud").ToList();
        Assert.NotEmpty(metronRequests);
        Assert.All(metronRequests, r =>
        {
            Assert.Equal("Basic", r.Headers.Authorization!.Scheme);
            Assert.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes("robin:secret")), r.Headers.Authorization.Parameter);
        });
        var books = await BooksAsync(admin);
        Assert.Equal("The Midnight Mission; Bonus Story", books["Moon Knight 001"]["metadata"]!["title"]!.GetValue<string>());
    }
}
