using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// "Find in catalogue" for a series (docs/isbn-lookup.md): Metron's volumes by the series name, the books lined up with a volume's
/// issues, matching them, the details filled in, new books matched by themselves; against a fake Metron shaped like the real one
/// </summary>
public class SeriesMatchServerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeMetron : HttpMessageHandler
    {
        public ConcurrentQueue<Uri> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Requests.Enqueue(uri);
            var query = Uri.UnescapeDataString(uri.Query);
            if (uri.Host == "static.metron.cloud")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(CoreTestFiles.Jpeg(300, 450)) });
            }
            var signedIn = request.Headers.Authorization?.ToString() == "Bearer metron-token";
            string? body = (uri.Host, uri.AbsolutePath) switch
            {
                _ when !signedIn => null,
                ("metron.cloud", "/api/series/") when query == "?name=moon knight" => """
                    {"count": 2, "next": null, "previous": null, "results": [
                      {"id": 1450, "series": "Moon Knight (2016)", "year_began": 2016, "year_end": 2018, "volume": 8, "issue_count": 14,
                       "publisher": {"id": 1, "name": "Marvel"}, "series_type": {"id": 1, "name": "Single Issue"}},
                      {"id": 2894, "series": "Moon Knight (2021)", "year_began": 2021, "year_end": 2023, "volume": 10, "issue_count": 30,
                       "publisher": {"id": 1, "name": "Marvel"}, "series_type": {"id": 1, "name": "Single Issue"}}]}
                    """,
                // two pages of issues: 1 and 2, then 3
                ("metron.cloud", "/api/issue/") when query == "?series_id=2894" => IssueLineUpTests.IssueListAnswer("https://metron.cloud/api/issue/?series_id=2894&page=2", 1, 2),
                ("metron.cloud", "/api/issue/") when query == "?series_id=2894&page=2" => IssueLineUpTests.IssueListAnswer(null, 3, 1),
                ("metron.cloud", "/api/issue/113906/") => MetronParserTests.IssueAnswer(),
                ("metron.cloud", "/api/issue/113907/") => MetronParserTests.IssueAnswer().Replace("\"number\": \"1\"", "\"number\": \"2\"", StringComparison.Ordinal)
                    .Replace("The Midnight Mission", "Second Story", StringComparison.Ordinal),
                ("metron.cloud", "/api/issue/113908/") => MetronParserTests.IssueAnswer().Replace("\"number\": \"1\"", "\"number\": \"3\"", StringComparison.Ordinal)
                    .Replace("The Midnight Mission", "Third Story", StringComparison.Ordinal),
                _ => null,
            };
            return Task.FromResult(body is null ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body.TrimStart(), Encoding.UTF8) });
        }
    }

    private static void WriteBook(TestServer server, string name)
    {
        var path = Path.Combine(server.LibraryPath, "Moon Knight (2021)", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        CoreTestFiles.WriteZip(path, [("01.jpg", CoreTestFiles.Jpeg(200, 300)), ("02.jpg", CoreTestFiles.Jpeg(200, 300))]);
    }

    private static async Task<(TestServer Server, HttpClient Admin, string LibraryId, string SeriesId)> StartAsync(FakeMetron fake, bool metron = true)
    {
        var server = new TestServer();
        server.Settings["StripWolf:IsbnLookup:RequestIntervalMilliseconds"] = "0";
        if (metron)
        {
            server.Settings["StripWolf:IsbnLookup:MetronApiToken"] = "metron-token";
        }
        server.ExtraServices = services => services.AddSingleton(new StripWolf.Catalogues.CatalogueTransport(fake));
        WriteBook(server, "Moon Knight 001.cbz");
        WriteBook(server, "Moon Knight 002.cbz");
        WriteBook(server, "Moon Knight 099.cbz");
        var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var library = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "English", root = server.LibraryPath, importBarcodeIsbn = false, namingLanguages = new[] { "en" } }, Ct));
        await DocumentTests.SettleAsync(server);
        var series = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/series?unpaged=true", Ct)))["content"]![0]!;
        return (server, admin, library["id"]!.GetValue<string>(), series["id"]!.GetValue<string>());
    }

    private static async Task<JsonNode> BookAsync(HttpClient admin, string bookId) =>
        await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{bookId}", Ct));

    private static async Task WaitUntilAsync(Func<Task<bool>> condition, string what)
    {
        for (var i = 0; i < 300; i++)
        {
            if (await condition())
            {
                return;
            }
            await Task.Delay(100, Ct);
        }
        Assert.Fail("Timed out waiting for " + what);
    }

    [Fact]
    public async Task A_series_is_matched_to_a_metron_volume_after_an_overview_and_its_books_get_the_issues_details()
    {
        var fake = new FakeMetron();
        var (server, admin, libraryId, seriesId) = await StartAsync(fake);
        using var _ = server;
        using var __ = admin;
        var prefix = $"/api/stripwolf/v1/admin/series/{seriesId}/catalogue-match";

        // the series title's year picks the volume that began then
        var volumes = await TestServer.JsonAsync(await admin.GetAsync(prefix + "/volumes", Ct));
        Assert.True(volumes["canSearch"]!.GetValue<bool>());
        Assert.Equal("Moon Knight", volumes["name"]!.GetValue<string>());
        Assert.Equal(2021, volumes["year"]!.GetValue<int>());
        Assert.Equal("2894", volumes["suggestedId"]!.GetValue<string>());
        Assert.Equal("2894", volumes["volumes"]![0]!["id"]!.GetValue<string>());
        Assert.Null(volumes["matched"]);
        // an English series has no title review: it is matched by volume
        Assert.Empty((await TestServer.JsonAsync(await admin.GetAsync(prefix + "/titles", Ct)))["catalogues"]!.AsArray());

        // the overview: the volume's issues in two requests, each book beside its issue; nothing changes
        var preview = await TestServer.JsonAsync(await admin.GetAsync(prefix + "/issues?catalogue=METRON&volume_id=2894", Ct));
        Assert.Equal(3, preview["issueCount"]!.GetValue<int>());
        var rows = preview["books"]!.AsArray();
        Assert.Equal(3, rows.Count);
        var first = rows.Single(r => r!["number"]!.GetValue<string>() == "1")!;
        Assert.Equal("113906", first["issue"]!["id"]!.GetValue<string>());
        Assert.True(first["ticked"]!.GetValue<bool>());
        Assert.Contains("summary", first["fills"]!.AsArray().Select(f => f!.GetValue<string>()));
        Assert.Contains("authors", first["fills"]!.AsArray().Select(f => f!.GetValue<string>()));
        var unplaced = rows.Single(r => r!["number"]!.GetValue<string>() == "99")!;
        Assert.Null(unplaced["issue"]);
        Assert.Equal("NO_ISSUE", unplaced["reason"]!.GetValue<string>());
        Assert.False(unplaced["ticked"]!.GetValue<bool>());
        Assert.Equal(["3"], preview["missing"]!.AsArray().Select(i => i!["number"]!.GetValue<string>()));
        Assert.Contains(fake.Requests, u => u.Query == "?series_id=2894&page=2");
        var firstId = first["bookId"]!.GetValue<string>();
        Assert.Equal("", (await BookAsync(admin, firstId))["metadata"]!["summary"]!.GetValue<string>());

        // the issue's cover through the server, small; another host is refused
        var cover = await admin.GetAsync("/api/stripwolf/v1/admin/catalogue-covers?url=" + Uri.EscapeDataString(first["issue"]!["imageUrl"]!.GetValue<string>()), Ct);
        Assert.Equal(HttpStatusCode.OK, cover.StatusCode);
        Assert.Equal("image/jpeg", cover.Content.Headers.ContentType!.MediaType);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/stripwolf/v1/admin/catalogue-covers?url=" + Uri.EscapeDataString("https://evil.example/a.jpg"), Ct)).StatusCode);
        Assert.DoesNotContain(fake.Requests, u => u.Host == "evil.example");

        // apply: book 1 matched, book 2 left out
        var second = rows.Single(r => r!["number"]!.GetValue<string>() == "2")!;
        var apply = await admin.PostAsJsonAsync(prefix, new
        {
            volume = volumes["volumes"]![0],
            books = new object[]
            {
                new { bookId = firstId, issueId = "113906" },
                new { bookId = second["bookId"]!.GetValue<string>(), issueId = (string?)null },
                new { bookId = unplaced["bookId"]!.GetValue<string>(), issueId = (string?)null },
            },
        }, Ct);
        var result = await TestServer.JsonAsync(apply);
        Assert.Equal(1, result["matched"]!.GetValue<int>());
        Assert.Equal(1, result["pending"]!.GetValue<int>());
        Assert.Equal(2, result["skipped"]!.GetValue<int>());
        await WaitUntilAsync(async () => (await BookAsync(admin, firstId))["metadata"]!["summary"]!.GetValue<string>().Length > 0, "the details of issue 1");
        var book = (await BookAsync(admin, firstId))["metadata"]!;
        Assert.Equal("The Midnight Mission; Bonus Story", book["title"]!.GetValue<string>());
        Assert.Contains("Jed MacKay", book["authors"]!.AsArray().Select(a => a!["name"]!.GetValue<string>()));
        Assert.Contains(book["links"]!.AsArray(), l => l!["url"]!.GetValue<string>() == "https://metron.cloud/issue/moon-knight-2021-1/");
        // the book left out got nothing
        Assert.Equal("", (await BookAsync(admin, second["bookId"]!.GetValue<string>()))["metadata"]!["summary"]!.GetValue<string>());

        // the series remembers its volume; the overview shows the states, the skipped book unticked
        Assert.Equal("2894", (await TestServer.JsonAsync(await admin.GetAsync(prefix + "/volumes", Ct)))["matched"]!["volumeId"]!.GetValue<string>());
        await WaitUntilAsync(async () => (await TestServer.JsonAsync(await admin.GetAsync(prefix + "/issues?catalogue=METRON&volume_id=2894", Ct)))["books"]!.AsArray()
            .Single(r => r!["bookId"]!.GetValue<string>() == firstId)!["current"]!["state"]!.GetValue<string>() == "APPLIED", "the applied state");
        var again = (await TestServer.JsonAsync(await admin.GetAsync(prefix + "/issues?catalogue=METRON&volume_id=2894", Ct)))["books"]!.AsArray();
        Assert.False(again.Single(r => r!["bookId"]!.GetValue<string>() == second["bookId"]!.GetValue<string>())!["ticked"]!.GetValue<bool>());

        // the volume's issues are kept: the series page names the missing ones without asking Metron
        var missing = $"/api/stripwolf/v1/admin/missing-books/{seriesId}";
        var lists = fake.Requests.Count(u => u.AbsolutePath == "/api/issue/");
        var catalogue = (await TestServer.JsonAsync(await admin.GetAsync(missing, Ct)))["catalogue"]!;
        Assert.Equal(("Moon Knight", 2021, 3), (catalogue["volumeName"]!.GetValue<string>(), catalogue["yearBegan"]!.GetValue<int>(), catalogue["issueCount"]!.GetValue<int>()));
        Assert.NotNull(catalogue["checkedDate"]);
        Assert.Equal(["3"], catalogue["missing"]!.AsArray().Select(i => i!["number"]!.GetValue<string>()));
        Assert.Empty(catalogue["announced"]!.AsArray());
        Assert.Equal(lists, fake.Requests.Count(u => u.AbsolutePath == "/api/issue/"));
        (await admin.PutAsJsonAsync(missing, new { complete = false, ignored = new[] { 3 } }, Ct)).EnsureSuccessStatusCode();
        Assert.Empty((await TestServer.JsonAsync(await admin.GetAsync(missing, Ct)))["catalogue"]!["missing"]!.AsArray());
        (await admin.PutAsJsonAsync(missing, new { complete = false }, Ct)).EnsureSuccessStatusCode();

        // a new book of the series is matched by its number by itself
        var detailRequests = fake.Requests.Count(u => u.AbsolutePath == "/api/issue/113908/");
        WriteBook(server, "Moon Knight 003.cbz");
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        var third = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series/{seriesId}/books?unpaged=true", Ct)))["content"]!.AsArray()
            .Single(b => b!["metadata"]!["number"]!.GetValue<string>() == "3")!["id"]!.GetValue<string>();
        await WaitUntilAsync(async () => (await BookAsync(admin, third))["metadata"]!["title"]!.GetValue<string>() == "Third Story; Bonus Story", "the new book's details");
        Assert.True(fake.Requests.Count(u => u.AbsolutePath == "/api/issue/113908/") > detailRequests);
        Assert.Empty((await TestServer.JsonAsync(await admin.GetAsync(missing, Ct)))["catalogue"]!["missing"]!.AsArray());
        // the skipped book stayed unmatched
        Assert.Equal("", (await BookAsync(admin, second["bookId"]!.GetValue<string>()))["metadata"]!["summary"]!.GetValue<string>());

        // forgetting the match keeps what was filled in
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(prefix, Ct)).StatusCode);
        Assert.Null((await TestServer.JsonAsync(await admin.GetAsync(prefix + "/volumes", Ct)))["matched"]);
        Assert.Null((await TestServer.JsonAsync(await admin.GetAsync(missing, Ct)))["catalogue"]);
        Assert.Equal("Third Story; Bonus Story", (await BookAsync(admin, third))["metadata"]!["title"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync(prefix, Ct)).StatusCode);
    }

    [Fact]
    public async Task Without_a_metron_account_nothing_is_asked_and_bad_requests_are_refused()
    {
        var fake = new FakeMetron();
        var (server, admin, _, seriesId) = await StartAsync(fake, metron: false);
        using var _s = server;
        using var _a = admin;
        var prefix = $"/api/stripwolf/v1/admin/series/{seriesId}/catalogue-match";

        var volumes = await TestServer.JsonAsync(await admin.GetAsync(prefix + "/volumes?catalogue=METRON", Ct));
        Assert.False(volumes["canSearch"]!.GetValue<bool>());
        Assert.Empty(volumes["volumes"]!.AsArray());
        Assert.Empty(fake.Requests);
        // the Grand Comics Database answers without an account too
        Assert.Equal(["GCD"], volumes["catalogues"]!.AsArray().Select(c => c!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync(prefix + "/volumes?catalogue=DNB", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync(prefix + "/issues?volume_id=12", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync(prefix + "/issues?catalogue=METRON&volume_id=12x", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/stripwolf/v1/admin/series/nope/catalogue-match/volumes", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(prefix, new
        {
            volume = new { catalogue = "DNB", id = "1", name = "x", yearBegan = (int?)null, yearEnd = (int?)null, issueCount = 1, publisher = (string?)null, type = (string?)null },
            books = new[] { new { bookId = "a", issueId = "1" } },
        }, Ct)).StatusCode);
        // only admins
        using var user = server.Anonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, (await user.GetAsync(prefix + "/volumes", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_dutch_series_shows_the_title_searchs_unsure_albums_and_takes_the_ticked_ones()
    {
        var server = new TestServer();
        using var _s = server;
        var path = Path.Combine(server.LibraryPath, "Suske en Wiske", "Suske en Wiske 001 - Op het eiland Amoras.cbz");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        CoreTestFiles.WriteZip(path, [("01.jpg", CoreTestFiles.Jpeg(200, 300)), ("02.jpg", CoreTestFiles.Jpeg(200, 300))]);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Nederlands", root = server.LibraryPath, importBarcodeIsbn = false, namingLanguages = new[] { "nl" } }, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        var seriesId = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/series?unpaged=true", Ct)))["content"]![0]!["id"]!.GetValue<string>();
        var bookId = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]![0]!["id"]!.GetValue<string>();
        var prefix = $"/api/stripwolf/v1/admin/series/{seriesId}/catalogue-match/titles";

        // not searched yet
        var review = await TestServer.JsonAsync(await admin.GetAsync(prefix, Ct));
        Assert.Equal(["KB"], review["catalogues"]!.AsArray().Select(c => c!.GetValue<string>()));
        Assert.Null(review["books"]![0]!["result"]);

        // the background search found an album, not sure enough to take it
        await server.Services.GetRequiredService<StripWolf.Server.Application.Persistence.ITitleMatchRepository>()
            .RecordAsync(bookId, "NONE", "9789002123450", 12.5, Ct);
        var row = (await TestServer.JsonAsync(await admin.GetAsync(prefix, Ct)))["books"]![0]!;
        Assert.Equal("NONE", row["result"]!.GetValue<string>());
        Assert.Equal("9789002123450", row["candidateIsbn"]!.GetValue<string>());
        Assert.Equal(12.5, row["score"]!.GetValue<double>());
        Assert.Equal("", row["isbn"]!.GetValue<string>());

        var result = await TestServer.JsonAsync(await admin.PostAsJsonAsync(prefix, new { books = new[] { new { bookId, isbn = "9789002123450" } } }, Ct));
        Assert.Equal(1, result["applied"]!.GetValue<int>());
        var book = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{bookId}", Ct)))["metadata"]!;
        Assert.Equal("9789002123450", book["isbn"]!.GetValue<string>());
        Assert.Equal("MATCHED", book["isbnSource"]!.GetValue<string>());
        // a book with an ISBN keeps it
        Assert.Equal(0, (await TestServer.JsonAsync(await admin.PostAsJsonAsync(prefix, new { books = new[] { new { bookId, isbn = "9789002123467" } } }, Ct)))["applied"]!.GetValue<int>());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(prefix, new { books = Array.Empty<object>() }, Ct)).StatusCode);
    }
}
