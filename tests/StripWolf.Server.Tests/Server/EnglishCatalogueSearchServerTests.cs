using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// "Fetch details" for English books (docs/isbn-lookup.md): single issues found in Metron by series and number, collected editions in
/// the Library of Congress by title, the details of a picked Metron issue by its id; against fake catalogues shaped like the real ones
/// </summary>
public class EnglishCatalogueSearchServerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeCatalogues : HttpMessageHandler
    {
        public ConcurrentQueue<Uri> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Requests.Enqueue(uri);
            var query = Uri.UnescapeDataString(uri.Query);
            string? body = (uri.Host, uri.AbsolutePath) switch
            {
                ("metron.cloud", "/api/issue/") when query.Contains("series_name=moon knight&number=1", StringComparison.Ordinal) =>
                    request.Headers.Authorization?.ToString() == "Bearer metron-token" ? MetronParserTests.SearchAnswer() : null,
                ("metron.cloud", "/api/issue/") => MetronParserTests.ListAnswer(null),
                ("metron.cloud", "/api/issue/113906/") => MetronParserTests.IssueAnswer(),
                ("lx2.loc.gov", _) when query.Contains("dc.title=", StringComparison.Ordinal) =>
                    """<?xml version="1.0"?><zs:searchRetrieveResponse xmlns:zs="http://www.loc.gov/zing/srw/"><zs:numberOfRecords>0</zs:numberOfRecords><zs:records/></zs:searchRetrieveResponse>""",
                _ => null,
            };
            return Task.FromResult(body is null ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body.TrimStart(), Encoding.UTF8) });
        }
    }

    private static async Task<(TestServer Server, HttpClient Admin, string BookId)> StartAsync(FakeCatalogues fake, bool metron)
    {
        var server = new TestServer();
        server.Settings["StripWolf:IsbnLookup:RequestIntervalMilliseconds"] = "0";
        if (metron)
        {
            server.Settings["StripWolf:IsbnLookup:MetronApiToken"] = "metron-token";
        }
        server.ExtraServices = services => services.AddSingleton(new StripWolf.Server.Catalogues.CatalogueTransport(fake));
        var path = Path.Combine(server.LibraryPath, "Moon Knight", "Moon Knight 001.cbz");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        CoreTestFiles.WriteZip(path, [("01.jpg", CoreTestFiles.Jpeg(200, 300)), ("02.jpg", CoreTestFiles.Jpeg(200, 300))]);
        var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "English", root = server.LibraryPath, importBarcodeIsbn = false, namingLanguages = new[] { "en" } }, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        var book = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]![0]!;
        return (server, admin, book["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task An_english_issue_is_found_in_metron_and_its_details_are_loaded_when_picked()
    {
        var fake = new FakeCatalogues();
        var (server, admin, id) = await StartAsync(fake, metron: true);
        using var _ = server;
        using var __ = admin;

        var search = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{id}/catalogue-search", Ct));
        Assert.Equal(["METRON", "LOC"], search["catalogues"]!.AsArray().Select(c => c!.GetValue<string>()));
        Assert.Empty(search["unavailable"]!.AsArray());
        var first = search["candidates"]![0]!;
        Assert.Equal("METRON", first["catalogue"]!.GetValue<string>());
        Assert.Equal("113906", first["recordId"]!.GetValue<string>());
        Assert.Equal("", first["isbn"]!.GetValue<string>());
        Assert.Equal("Moon Knight (2021)", first["series"]!.GetValue<string>());
        // the other number is no candidate
        Assert.DoesNotContain(search["candidates"]!.AsArray(), c => c!["recordId"]?.GetValue<string>() == "113907");
        // the Library of Congress was asked by the series' words (the book has no title of its own)
        Assert.Contains(fake.Requests, u => u.Host == "lx2.loc.gov" && Uri.UnescapeDataString(u.Query).Contains("dc.title=knight and dc.title=moon", StringComparison.Ordinal));

        var details = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/catalogue-records/METRON/113906", Ct));
        Assert.True(details["found"]!.GetValue<bool>());
        Assert.Equal("", details["isbn"]!.GetValue<string>());
        Assert.Equal("The Midnight Mission; Bonus Story", details["title"]!.GetValue<string>());
        Assert.Equal("METRON", details["fieldSources"]!["title"]!.GetValue<string>());
        Assert.Contains(details["links"]!.AsArray(), l => l!["url"]!.GetValue<string>() == "https://metron.cloud/issue/moon-knight-2021-1/");
        Assert.Contains("Jed MacKay/writer", details["authors"]!.AsArray().Select(a => a!["name"]!.GetValue<string>() + "/" + a["role"]!.GetValue<string>()));
        // an unknown issue, another catalogue, an id that is no number
        Assert.False((await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/catalogue-records/METRON/999", Ct)))["found"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/stripwolf/v1/catalogue-records/DNB/1", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/stripwolf/v1/catalogue-records/METRON/1x", Ct)).StatusCode);
    }

    [Fact]
    public async Task Without_a_metron_account_only_the_library_of_congress_is_searched()
    {
        var fake = new FakeCatalogues();
        var (server, admin, id) = await StartAsync(fake, metron: false);
        using var _ = server;
        using var __ = admin;

        var search = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{id}/catalogue-search", Ct));
        Assert.Equal(["LOC"], search["catalogues"]!.AsArray().Select(c => c!.GetValue<string>()));
        Assert.Empty(search["candidates"]!.AsArray());
        Assert.DoesNotContain(fake.Requests, u => u.Host == "metron.cloud");
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/stripwolf/v1/catalogue-records/METRON/113906", Ct)).StatusCode);
        Assert.DoesNotContain(fake.Requests, u => u.Host == "metron.cloud");
    }
}
