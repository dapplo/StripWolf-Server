using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// The Grand Comics Database (docs/isbn-lookup.md, "Find in catalogue"; docs/missing-books.md, "Issue lists found by themselves"):
/// a Dutch series matched by hand, and its issue list found in the background; against a fake one that answers like comics.org
/// </summary>
public class GcdServerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeGcd : HttpMessageHandler
    {
        public ConcurrentQueue<(Uri Uri, string? Authorization)> Requests { get; } = new();

        public HttpStatusCode? Refuse { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Requests.Enqueue((uri, request.Headers.Authorization?.ToString()));
            if (Refuse is { } status)
            {
                return Task.FromResult(new HttpResponseMessage(status));
            }
            var query = Uri.UnescapeDataString(uri.Query);
            var body = (uri.Host, uri.AbsolutePath) switch
            {
                ("www.comics.org", "/api/v2/series/") when query == "?name=Thorgal&page_size=200&language=nl" => GcdParserTests.SeriesList,
                ("www.comics.org", "/api/v2/series/") => """{"count": 0, "next": null, "results": []}""",
                ("www.comics.org", "/api/v2/issues/") when query == "?series=44029&variant_of=false&page_size=200" => GcdParserTests.IssueList,
                ("www.comics.org", "/api/v2/issues/728349/") => GcdParserTests.Issue,
                _ => null,
            };
            return Task.FromResult(body is null ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body.TrimStart(), Encoding.UTF8, "application/json") });
        }
    }

    private static async Task<(TestServer Server, HttpClient Admin, string SeriesId)> StartAsync(FakeGcd fake, bool account)
    {
        var server = new TestServer();
        server.Settings["StripWolf:IsbnLookup:RequestIntervalMilliseconds"] = "0";
        if (account)
        {
            server.Settings["StripWolf:IsbnLookup:GcdUsername"] = "reader";
            server.Settings["StripWolf:IsbnLookup:GcdPassword"] = "pass:wörd";
        }
        server.ExtraServices = services => services.AddSingleton(new StripWolf.Catalogues.CatalogueTransport(fake));
        foreach (var number in new[] { 1, 3 })
        {
            var path = Path.Combine(server.LibraryPath, "Thorgal", $"Thorgal {number:000}.cbz");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            CoreTestFiles.WriteZip(path, [("01.jpg", CoreTestFiles.Jpeg(200, 300)), ("02.jpg", CoreTestFiles.Jpeg(200, 300 + number))]);
        }
        var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Nederlands", root = server.LibraryPath, importBarcodeIsbn = false, namingLanguages = new[] { "nl" } }, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        var series = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/series?unpaged=true", Ct)))["content"]![0]!;
        return (server, admin, series["id"]!.GetValue<string>());
    }

    private static async Task<JsonNode> UntilAsync(Func<Task<JsonNode?>> read, string what)
    {
        for (var i = 0; i < 300; i++)
        {
            if (await read() is { } found)
            {
                return found;
            }
            await Task.Delay(100, Ct);
        }
        throw new TimeoutException("Timed out waiting for " + what);
    }

    private static async Task<List<JsonNode>> BooksAsync(HttpClient admin, string seriesId) =>
        [.. (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series/{seriesId}/books?unpaged=true", Ct)))["content"]!.AsArray().Select(b => b!)];

    [Fact]
    public async Task A_dutch_series_is_matched_without_an_account_and_shows_what_is_missing()
    {
        var fake = new FakeGcd();
        var (server, admin, seriesId) = await StartAsync(fake, account: false);
        using var _ = server;
        using var __ = admin;
        // without an account the few requests an hour are left to people
        Assert.Empty(fake.Requests);
        var prefix = $"/api/stripwolf/v1/admin/series/{seriesId}/catalogue-match";

        var volumes = await TestServer.JsonAsync(await admin.GetAsync(prefix + "/volumes", Ct));
        Assert.Equal("GCD", volumes["catalogue"]!.GetValue<string>());
        Assert.True(volumes["canSearch"]!.GetValue<bool>());
        var volume = volumes["volumes"]!.AsArray().Single(v => v!["id"]!.GetValue<string>() == "44029")!;
        Assert.Equal(("gelijmd", "nl", "https://www.comics.org/series/44029/"),
            (volume["binding"]!.GetValue<string>(), volume["language"]!.GetValue<string>(), volume["url"]!.GetValue<string>()));

        var preview = await TestServer.JsonAsync(await admin.GetAsync(prefix + "/issues?catalogue=GCD&volume_id=44029", Ct));
        Assert.Equal(["2", "4"], preview["missing"]!.AsArray().Select(i => i!["number"]!.GetValue<string>()));
        var third = preview["books"]!.AsArray().Single(r => r!["number"]!.GetValue<string>() == "3")!;
        Assert.Equal("728349", third["issue"]!["id"]!.GetValue<string>());
        var bookId = third["bookId"]!.GetValue<string>();

        (await admin.PostAsJsonAsync(prefix, new { volume, books = new[] { new { bookId, issueId = "728349" } } }, Ct)).EnsureSuccessStatusCode();
        var book = await UntilAsync(async () => (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{bookId}", Ct)))["metadata"] is { } metadata
            && metadata["title"]!.GetValue<string>() == "Drie grijsaards in het land van Aran" ? metadata : null, "the album's details");
        Assert.Contains("Jean Van Hamme", book["authors"]!.AsArray().Select(a => a!["name"]!.GetValue<string>()));
        Assert.Contains(book["links"]!.AsArray(), l => l!["url"]!.GetValue<string>() == "https://www.comics.org/issue/728349/");
        Assert.Equal("9789064210877", book["isbn"]!.GetValue<string>());

        var catalogue = await UntilAsync(async () => (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/missing-books/{seriesId}", Ct)))["catalogue"] is { } c
            && c["checkedDate"] is not null ? c : null, "the issue list");
        Assert.Equal(["2", "4"], catalogue["missing"]!.AsArray().Select(i => i!["number"]!.GetValue<string>()));
        Assert.False(catalogue["automatic"]!.GetValue<bool>());
        Assert.Equal("https://www.comics.org/series/44029/", catalogue["url"]!.GetValue<string>());
        Assert.All(fake.Requests, r => Assert.Null(r.Authorization));
    }

    [Fact]
    public async Task With_an_account_the_issue_list_is_found_in_the_background_and_the_books_stay_as_they_are()
    {
        var fake = new FakeGcd();
        var (server, admin, seriesId) = await StartAsync(fake, account: true);
        using var _ = server;
        using var __ = admin;
        var missing = $"/api/stripwolf/v1/admin/missing-books/{seriesId}";
        var catalogue = await UntilAsync(async () => (await TestServer.JsonAsync(await admin.GetAsync(missing, Ct)))["catalogue"], "the issue list");
        Assert.True(catalogue["automatic"]!.GetValue<bool>());
        Assert.Equal(("GCD", "44029"), (catalogue["catalogue"]!.GetValue<string>(), catalogue["volumeId"]!.GetValue<string>()));
        Assert.Equal(["2", "4"], catalogue["missing"]!.AsArray().Select(i => i!["number"]!.GetValue<string>()));
        await DocumentTests.SettleAsync(server);
        // one search and one issue list, signed in; no book was asked for or changed
        Assert.Equal(2, fake.Requests.Count);
        var signIn = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("reader:pass:wörd"));
        Assert.All(fake.Requests, r => Assert.Equal(signIn, r.Authorization));
        Assert.All(await BooksAsync(admin, seriesId), b => Assert.Empty(b["metadata"]!["authors"]!.AsArray()));

        // another series after all: forgotten for good
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/stripwolf/v1/admin/series/{seriesId}/catalogue-match", Ct)).StatusCode);
        var libraryId = (await BooksAsync(admin, seriesId))[0]["libraryId"]!.GetValue<string>();
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        Assert.Null((await TestServer.JsonAsync(await admin.GetAsync(missing, Ct)))["catalogue"]);
        Assert.Equal(2, fake.Requests.Count);
    }

    [Fact]
    public async Task Saving_the_account_in_the_settings_starts_the_search_at_once()
    {
        var fake = new FakeGcd();
        var (server, admin, seriesId) = await StartAsync(fake, account: false);
        using var _ = server;
        using var __ = admin;
        Assert.Empty(fake.Requests);
        (await admin.PutAsJsonAsync("/api/stripwolf/v1/admin/settings", new Dictionary<string, object>
        {
            ["values"] = new Dictionary<string, string> { ["IsbnLookup:GcdUsername"] = "reader", ["IsbnLookup:GcdPassword"] = "secret" },
        }, Ct)).EnsureSuccessStatusCode();
        var catalogue = await UntilAsync(async () => (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/missing-books/{seriesId}", Ct)))["catalogue"], "the issue list");
        Assert.True(catalogue["automatic"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, true, "sign-in refused: check the comics.org account")]
    [InlineData(HttpStatusCode.TooManyRequests, false, "hourly limit without an account used up")]
    public async Task A_refusal_says_what_to_do_and_is_not_asked_again(HttpStatusCode status, bool account, string problem)
    {
        var fake = new FakeGcd { Refuse = status };
        var (server, admin, seriesId) = await StartAsync(fake, account);
        using var _ = server;
        using var __ = admin;
        var volumes = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/series/{seriesId}/catalogue-match/volumes", Ct));
        Assert.Equal(problem, volumes["unavailable"]![0]!["problem"]!.GetValue<string>());
        var asked = fake.Requests.Count;
        await admin.GetAsync($"/api/stripwolf/v1/admin/series/{seriesId}/catalogue-match/volumes", Ct);
        Assert.Equal(asked, fake.Requests.Count);
        Assert.Equal(1, asked);
    }
}
