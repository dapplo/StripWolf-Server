using StripWolf.Server.Application.Persistence;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// Filling empty metadata from online catalogues by ISBN (library option lookupIsbnMetadata, docs/isbn-lookup.md), against fake
/// catalogues that answer like the DNB, Open Library and Google Books
/// </summary>
public class IsbnLookupServerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Known = BookLookupParserTests.Isbn; // all three catalogues know it
    private const string OnlyGoogle = "9783958391024"; // only Google Books knows it
    private const string Unknown = "9783958391031"; // nobody knows it

    /// <summary>The fake network: answers per host and ISBN, and the requests it saw</summary>
    private sealed class FakeCatalogues : HttpMessageHandler
    {
        public ConcurrentQueue<Uri> Requests { get; } = new();

        public HttpStatusCode? DnbStatus { get; set; }

        public HttpStatusCode? GoogleStatus { get; set; }

        /// <summary>The body of <see cref="GoogleStatus"/>'s answer</summary>
        public string? GoogleErrorBody { get; set; }

        /// <summary>The DNB record has no summary (most don't), so the next catalogues are asked for one</summary>
        public bool DnbWithoutSummary { get; set; }

        public bool OpenLibraryKnowsNothing { get; set; }

        /// <summary>The DNB moves its SRU service: the first request is redirected to another path of the same host</summary>
        public bool DnbMoved { get; set; }

        /// <summary>Google Books (as a tampered answer would) redirects to this address</summary>
        public string? GoogleRedirect { get; set; }

        /// <summary>The DNB answers this late (a slow or rate-limited catalogue)</summary>
        public TimeSpan DnbDelay { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Requests.Enqueue(uri);
            if (uri.Host == "services.dnb.de" && DnbDelay > TimeSpan.Zero)
            {
                await Task.Delay(DnbDelay, cancellationToken);
            }
            return await Answer(request, uri);
        }

        private Task<HttpResponseMessage> Answer(HttpRequestMessage request, Uri uri)
        {
            Assert.StartsWith("StripWolf-Server/", request.Headers.UserAgent.ToString());
            var query = Uri.UnescapeDataString(uri.Query);
            string body;
            switch (uri.Host)
            {
                case "services.dnb.de":
                    if (DnbMoved && uri.AbsolutePath != "/sru/moved")
                    {
                        var moved = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
                        moved.Headers.Location = new Uri("/sru/moved" + uri.Query, UriKind.Relative);
                        return Task.FromResult(moved);
                    }
                    if (DnbStatus is { } status)
                    {
                        return Task.FromResult(new HttpResponseMessage(status));
                    }
                    body = query.Contains(Known, StringComparison.Ordinal)
                        ? DnbWithoutSummary
                            ? string.Join('\n', BookLookupParserTests.DnbAnswer().Split('\n').Where(line => !line.Contains("tag=\"520\"", StringComparison.Ordinal)))
                            : BookLookupParserTests.DnbAnswer()
                        : """<searchRetrieveResponse xmlns="http://www.loc.gov/zing/srw/"><numberOfRecords>0</numberOfRecords></searchRetrieveResponse>""";
                    break;
                case "catalogue.bnf.fr":
                    body = query.Contains(NationalLibraryParserTests.FrenchIsbn, StringComparison.Ordinal)
                        ? NationalLibraryParserTests.BnfAnswer()
                        : """<srw:searchRetrieveResponse xmlns:srw="http://www.loc.gov/zing/srw/"><srw:numberOfRecords>0</srw:numberOfRecords></srw:searchRetrieveResponse>""";
                    break;
                case "lx2.loc.gov":
                    body = query.Contains(NationalLibraryParserTests.EnglishIsbn, StringComparison.Ordinal)
                        ? NationalLibraryParserTests.LocAnswer()
                        : """<zs:searchRetrieveResponse xmlns:zs="http://www.loc.gov/zing/srw/"><zs:numberOfRecords>0</zs:numberOfRecords></zs:searchRetrieveResponse>""";
                    break;
                case "openlibrary.org":
                    body = query.Contains(Known, StringComparison.Ordinal) && !OpenLibraryKnowsNothing ? BookLookupParserTests.OpenLibraryAnswer() : "{}";
                    break;
                case "data.bibliotheken.nl":
                    Assert.Equal("application/sparql-results+json", request.Headers.Accept.ToString());
                    body = query.Contains(NationalLibraryParserTests.DutchIsbn, StringComparison.Ordinal)
                        ? NationalLibraryParserTests.KbAnswer()
                        : """{"head": {"vars": []}, "results": {"bindings": []}}""";
                    break;
                case "www.googleapis.com":
                    if (GoogleRedirect is { } redirect)
                    {
                        var found = new HttpResponseMessage(HttpStatusCode.Found);
                        found.Headers.Location = new Uri(redirect);
                        return Task.FromResult(found);
                    }
                    if (GoogleStatus is { } googleStatus)
                    {
                        return Task.FromResult(new HttpResponseMessage(googleStatus)
                        {
                            Content = new StringContent(GoogleErrorBody ?? "", Encoding.UTF8, "application/json"),
                        });
                    }
                    body = query.Contains(Known, StringComparison.Ordinal) ? BookLookupParserTests.GoogleBooksAnswer()
                        : query.Contains(OnlyGoogle, StringComparison.Ordinal) ? BookLookupParserTests.GoogleBooksAnswer(OnlyGoogle)
                        : """{"kind": "books#volumes", "totalItems": 0}""";
                    break;
                default:
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body.TrimStart(), Encoding.UTF8) });
        }

        public int Count(string host, string isbn) => Requests.Count(r => r.Host == host && Uri.UnescapeDataString(r.Query).Contains(isbn, StringComparison.Ordinal));
    }

    /// <summary>A comic with a ComicInfo.xml that holds the ISBN and optionally a title and summary</summary>
    private static void WriteComic(string path, string isbn, string? title = null, string? summary = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var info = new StringBuilder("<?xml version=\"1.0\"?><ComicInfo>");
        if (title is not null) info.Append("<Title>").Append(title).Append("</Title>");
        if (summary is not null) info.Append("<Summary>").Append(summary).Append("</Summary>");
        info.Append("<GTIN>").Append(isbn).Append("</GTIN></ComicInfo>");
        CoreTestFiles.WriteZip(path, [("01.jpg", CoreTestFiles.Jpeg(200, 300)), ("02.jpg", CoreTestFiles.Jpeg(200, 300)), ("ComicInfo.xml", Encoding.UTF8.GetBytes(info.ToString()))]);
    }

    private static async Task<Dictionary<string, JsonNode>> BooksAsync(HttpClient client) =>
        (await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray()
            .ToDictionary(book => book!["name"]!.GetValue<string>(), book => book!);

    private static async Task<JsonNode> SeriesAsync(HttpClient client, string seriesId) =>
        await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/series/{seriesId}", Ct));

    private static TestServer Server(FakeCatalogues fake)
    {
        var server = new TestServer();
        server.Settings["StripWolf:IsbnLookup:RequestIntervalMilliseconds"] = "0";
        server.ExtraServices = services =>
        {
            services.AddSingleton(new StripWolf.Server.Catalogues.CatalogueTransport(fake));
        };
        return server;
    }

    [Fact]
    public async Task Books_for_another_catalogue_do_not_wait_for_a_slow_one()
    {
        // three German books (DNB first, answering slowly) and a Dutch one (KB first): the KB is asked at once, beside the DNB
        var fake = new FakeCatalogues { DnbDelay = TimeSpan.FromMilliseconds(700) };
        using var server = Server(fake);
        WriteComic(Path.Combine(server.LibraryPath, "Drachenritter", "Drachenritter 01.cbz"), Known);
        WriteComic(Path.Combine(server.LibraryPath, "Drachenritter", "Drachenritter 02.cbz"), OnlyGoogle);
        WriteComic(Path.Combine(server.LibraryPath, "Drachenritter", "Drachenritter 03.cbz"), Unknown);
        WriteComic(Path.Combine(server.LibraryPath, "Suske", "Suske 350.cbz"), NationalLibraryParserTests.DutchIsbn);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using (var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Comics", root = server.LibraryPath, importBarcodeIsbn = false, lookupIsbnMetadata = true }, Ct))
        {
            created.EnsureSuccessStatusCode();
        }
        await DocumentTests.SettleAsync(server);

        var hosts = fake.Requests.Select(uri => uri.Host).ToList();
        Assert.Equal(3, hosts.Count(host => host == "services.dnb.de"));
        // with one book at a time, the Dutch book would wait behind 0 to 3 slow DNB books; side by side it is among the first two
        Assert.InRange(hosts.FindIndex(host => host == "data.bibliotheken.nl"), 0, 1);
        var books = await BooksAsync(admin);
        Assert.Equal("De gezanten van Ghana", books["Suske 350"]["metadata"]!["title"]!.GetValue<string>());
        Assert.Equal("Jaina", books["Drachenritter 01"]["metadata"]!["title"]!.GetValue<string>());
    }

    [Fact]
    public async Task Empty_fields_are_filled_from_the_catalogues_and_file_values_win()
    {
        var fake = new FakeCatalogues();
        using var server = Server(fake);
        var series = Path.Combine(server.LibraryPath, "Drachenritter");
        WriteComic(Path.Combine(series, "Drachenritter 01.cbz"), Known);
        WriteComic(Path.Combine(series, "Drachenritter 02.cbz"), OnlyGoogle, title: "Mein Titel", summary: "Eigene Zusammenfassung");
        WriteComic(Path.Combine(series, "Drachenritter 03.cbz"), Unknown);
        // a title and number read from the file name stay (the same ISBN as 01: answered from the cache)
        WriteComic(Path.Combine(series, "Drachenritter 04 - Eigener Name.cbz"), Known);
        // the same ISBN in another library (off): never looked up there; then switched on, answered from the cache
        WriteComic(Path.Combine(server.OtherLibraryPath, "Kopien", "Drachenritter Kopie.cbz"), Known);

        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using (var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Comics", root = server.LibraryPath, importBarcodeIsbn = false, lookupIsbnMetadata = true }, Ct))
        {
            Assert.True((await TestServer.JsonAsync(created))["lookupIsbnMetadata"]!.GetValue<bool>());
        }
        string other;
        using (var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Other", root = server.OtherLibraryPath, importBarcodeIsbn = false }, Ct))
        {
            var library = await TestServer.JsonAsync(created);
            Assert.False(library["lookupIsbnMetadata"]!.GetValue<bool>());
            other = library["id"]!.GetValue<string>();
        }
        await DocumentTests.SettleAsync(server);

        var books = await BooksAsync(admin);
        // 1: everything empty was filled; the title was the file name
        var first = books["Drachenritter 01"]["metadata"]!;
        Assert.Equal("Jaina", first["title"]!.GetValue<string>());
        Assert.False(first["titleLock"]!.GetValue<bool>());
        Assert.Equal("Die Drachenritterinnen ziehen aus.", first["summary"]!.GetValue<string>());
        Assert.Equal("2019-01-01", first["releaseDate"]!.GetValue<string>());
        Assert.Equal("1", first["number"]!.GetValue<string>());
        Assert.Equal(["Jean-Luc Istin/writer", "Ange/penciller", "Tanja Müller/translator"],
            first["authors"]!.AsArray().Select(a => a!["name"]!.GetValue<string>() + "/" + a["role"]!.GetValue<string>()));
        Assert.Equal(["https://d-nb.info/1234567890"], first["links"]!.AsArray().Select(l => l!["url"]!.GetValue<string>()));
        Assert.Equal("Deutsche Nationalbibliothek", first["links"]![0]!["label"]!.GetValue<string>());
        // 2: ComicInfo's title and summary stay, the rest comes from Google Books
        var second = books["Drachenritter 02"]["metadata"]!;
        Assert.Equal("Mein Titel", second["title"]!.GetValue<string>());
        Assert.Equal("Eigene Zusammenfassung", second["summary"]!.GetValue<string>());
        Assert.Equal("2019-03-27", second["releaseDate"]!.GetValue<string>());
        // 4: the file name's title and number stay, the rest is filled
        var fourth = books["Drachenritter 04 - Eigener Name"]["metadata"]!;
        Assert.Equal("Eigener Name", fourth["title"]!.GetValue<string>());
        Assert.Equal("4", fourth["number"]!.GetValue<string>());
        Assert.Equal("Die Drachenritterinnen ziehen aus.", fourth["summary"]!.GetValue<string>());
        // 3: nobody knows it
        Assert.Equal("Drachenritter 03", books["Drachenritter 03"]["metadata"]!["title"]!.GetValue<string>());
        // the series got publisher and language
        var seriesMetadata = (await SeriesAsync(admin, books["Drachenritter 01"]["seriesId"]!.GetValue<string>()))["metadata"]!;
        Assert.Equal("Splitter", seriesMetadata["publisher"]!.GetValue<string>());
        Assert.Equal("de", seriesMetadata["language"]!.GetValue<string>());
        // the other library was not looked up
        Assert.Equal("Drachenritter Kopie", books["Drachenritter Kopie"]["metadata"]!["title"]!.GetValue<string>());

        // each catalogue was asked at most once per ISBN; the DNB record had every value, so the others were not asked for it
        Assert.Equal(1, fake.Count("services.dnb.de", Known));
        Assert.Equal(0, fake.Count("openlibrary.org", Known));
        Assert.Equal(0, fake.Count("www.googleapis.com", Known));
        Assert.Equal(1, fake.Count("openlibrary.org", OnlyGoogle));
        Assert.Equal(1, fake.Count("www.googleapis.com", OnlyGoogle));
        Assert.Equal(1, fake.Count("services.dnb.de", Unknown));
        Assert.Equal(1, fake.Count("www.googleapis.com", Unknown));
        var asked = fake.Requests.Count;

        // a rescan and another run ask nobody again
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{books["Drachenritter 01"]["libraryId"]!.GetValue<string>()}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        Assert.Equal(asked, fake.Requests.Count);

        // switched on in the other library: filled from the cache
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{other}", new { lookupIsbnMetadata = true }, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        books = await BooksAsync(admin);
        Assert.Equal("Jaina", books["Drachenritter Kopie"]["metadata"]!["title"]!.GetValue<string>());
        Assert.Equal(asked, fake.Requests.Count);

        // an edit wins: a locked summary stays empty, and asking again by hand changes nothing
        var firstId = books["Drachenritter 01"]["id"]!.GetValue<string>();
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{firstId}/metadata", new { summary = "", summaryLock = true, title = "Eigener", titleLock = true }, Ct))
            .EnsureSuccessStatusCode();
        var result = await TestServer.JsonAsync(await admin.PostAsync($"/api/stripwolf/v1/books/{firstId}/isbn-lookup", null, Ct));
        Assert.Equal("APPLIED", result["result"]!.GetValue<string>());
        Assert.Empty(result["fields"]!.AsArray());
        Assert.Equal(["DNB"], result["sources"]!.AsArray().Select(s => s!.GetValue<string>()));
        var metadata = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{firstId}", Ct)))["metadata"]!;
        Assert.Equal("", metadata["summary"]!.GetValue<string>());
        Assert.Equal("Eigener", metadata["title"]!.GetValue<string>());

        var unknownId = books["Drachenritter 03"]["id"]!.GetValue<string>();
        Assert.Equal("NONE", (await TestServer.JsonAsync(await admin.PostAsync($"/api/stripwolf/v1/books/{unknownId}/isbn-lookup", null, Ct)))["result"]!.GetValue<string>());

        // the capabilities name the feature; the stats count nothing pending
        var capabilities = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/capabilities", Ct));
        Assert.Contains("isbnLookup", capabilities["features"]!.AsArray().Select(f => f!.GetValue<string>()));
        var stats = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/libraries/stats", Ct))).AsArray();
        Assert.All(stats, s => Assert.Equal(0, s!["booksIsbnLookupPendingCount"]!.GetValue<int>()));
    }

    [Fact]
    public async Task Each_isbn_asks_the_national_library_of_its_country()
    {
        var fake = new FakeCatalogues();
        using var server = Server(fake);
        // the Dutch group asks only Google Books here (configured), the others keep their built-in lists
        server.Settings["StripWolf:IsbnLookup:SourcesByGroup:97890:0"] = "GOOGLEBOOKS";
        const string dutch = "9789024566211";
        WriteComic(Path.Combine(server.LibraryPath, "Dragonniers", "Dragonniers 01.cbz"), NationalLibraryParserTests.FrenchIsbn);
        WriteComic(Path.Combine(server.LibraryPath, "Saga", "Saga 01.cbz"), NationalLibraryParserTests.EnglishIsbn);
        WriteComic(Path.Combine(server.LibraryPath, "Suske", "Suske 01.cbz"), dutch);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using (var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Comics", root = server.LibraryPath, importBarcodeIsbn = false, lookupIsbnMetadata = true }, Ct))
        {
            created.EnsureSuccessStatusCode();
        }
        await DocumentTests.SettleAsync(server);

        var books = await BooksAsync(admin);
        var french = books["Dragonniers 01"]["metadata"]!;
        Assert.Equal("Jaïna", french["title"]!.GetValue<string>());
        Assert.Equal("Les dragonnières partent en chasse.", french["summary"]!.GetValue<string>());
        Assert.Equal(["Jean-Luc Istin/writer", "Ange/penciller"],
            french["authors"]!.AsArray().Select(a => a!["name"]!.GetValue<string>() + "/" + a["role"]!.GetValue<string>()));
        Assert.Equal("Bibliothèque nationale de France", french["links"]![0]!["label"]!.GetValue<string>());
        var english = books["Saga 01"]["metadata"]!;
        Assert.Equal("Saga 1", english["title"]!.GetValue<string>());
        Assert.Equal("Library of Congress", english["links"]![0]!["label"]!.GetValue<string>());
        Assert.Equal("https://lccn.loc.gov/2012277012", english["links"]![0]!["url"]!.GetValue<string>());

        // nobody asked the DNB; the BnF only about the French ISBN, the LoC only about the English one
        Assert.DoesNotContain(fake.Requests, r => r.Host == "services.dnb.de");
        Assert.Equal(1, fake.Requests.Count(r => r.Host == "catalogue.bnf.fr"));
        Assert.Equal(1, fake.Count("catalogue.bnf.fr", NationalLibraryParserTests.FrenchIsbn));
        Assert.Equal(1, fake.Requests.Count(r => r.Host == "lx2.loc.gov"));
        Assert.Equal(1, fake.Count("lx2.loc.gov", NationalLibraryParserTests.EnglishIsbn));
        // the Dutch ISBN went to Google Books alone
        Assert.Equal(1, fake.Count("www.googleapis.com", dutch));
        Assert.Equal(0, fake.Count("openlibrary.org", dutch));
    }

    [Theory]
    [InlineData("http://192.168.1.1/admin")]
    [InlineData("https://evil.example/books")]
    [InlineData("http://www.googleapis.com/books/v1/volumes")]
    public async Task Redirects_stay_on_the_catalogue_host(string googleRedirect)
    {
        var fake = new FakeCatalogues { DnbMoved = true, DnbWithoutSummary = true, OpenLibraryKnowsNothing = true, GoogleRedirect = googleRedirect };
        using var server = Server(fake);
        WriteComic(Path.Combine(server.LibraryPath, "Drachenritter", "Drachenritter 01.cbz"), Known);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using (var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Comics", root = server.LibraryPath, importBarcodeIsbn = false, lookupIsbnMetadata = true }, Ct))
        {
            created.EnsureSuccessStatusCode();
        }
        await DocumentTests.SettleAsync(server);

        // the DNB's redirect within its own host is followed
        var books = await BooksAsync(admin);
        Assert.Equal("Jaina", books["Drachenritter 01"]["metadata"]!["title"]!.GetValue<string>());
        Assert.Contains(fake.Requests, r => r.Host == "services.dnb.de" && r.AbsolutePath == "/sru/moved");
        // Google's to another host (or down to plain HTTP) is not: no request ever goes there
        Assert.All(fake.Requests, r => Assert.Contains(r.Host, new[] { "services.dnb.de", "openlibrary.org", "www.googleapis.com" }));
        Assert.DoesNotContain(fake.Requests, r => r.Scheme == "http");
        var catalogues = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/isbn-lookup/catalogues", Ct))).AsArray()
            .ToDictionary(c => c!["source"]!.GetValue<string>(), c => c!);
        Assert.Equal("redirected to another host", catalogues["GOOGLEBOOKS"]["lastProblem"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_rate_limited_google_keeps_what_the_dnb_found_and_the_sources_are_shown()
    {
        // as on a NAS without a Google Books key: Google's anonymous daily quota is used up (its real answer, shortened)
        var fake = new FakeCatalogues
        {
            GoogleStatus = HttpStatusCode.TooManyRequests,
            GoogleErrorBody = """{"error": {"code": 429, "message": "Quota exceeded for quota metric 'Queries' and limit 'Queries per day' of service 'books.googleapis.com' for consumer 'project_number:1'.", "status": "RESOURCE_EXHAUSTED"}}""",
            DnbWithoutSummary = true,
            OpenLibraryKnowsNothing = true,
        };
        using var server = Server(fake);
        WriteComic(Path.Combine(server.LibraryPath, "Drachenritter", "Drachenritter 01.cbz"), Known);
        WriteComic(Path.Combine(server.LibraryPath, "Suske", "Suske 350.cbz"), NationalLibraryParserTests.DutchIsbn);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using (var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Comics", root = server.LibraryPath, importBarcodeIsbn = false, lookupIsbnMetadata = true }, Ct))
        {
            created.EnsureSuccessStatusCode();
        }
        await DocumentTests.SettleAsync(server);

        var books = await BooksAsync(admin);
        // the DNB's details are filled although Google Books (asked for a summary) asked us to wait
        Assert.Equal("Jaina", books["Drachenritter 01"]["metadata"]!["title"]!.GetValue<string>());
        var dutch = books["Suske 350"]["metadata"]!;
        Assert.Equal("De gezanten van Ghana", dutch["title"]!.GetValue<string>());
        Assert.Equal("KB, nationale bibliotheek", dutch["links"]![0]!["label"]!.GetValue<string>());

        // where each value came from, and that the book is tried again for the rest
        var lookup = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{books["Suske 350"]["id"]!.GetValue<string>()}/isbn-lookup", Ct));
        Assert.Equal(NationalLibraryParserTests.DutchIsbn, lookup["isbn"]!.GetValue<string>());
        var fields = lookup["fields"]!.AsArray().ToDictionary(f => f!["field"]!.GetValue<string>(), f => string.Join("+", f!["sources"]!.AsArray().Select(s => s!.GetValue<string>())));
        Assert.Equal("KB", fields["title"]);
        Assert.Equal("KB", fields["summary"]);
        Assert.Equal("KB", fields["authors"]);
        Assert.Equal("APPLIED", lookup["result"]!.GetValue<string>());
        // "Fill in by ISBN" again finds everything there already, and still remembers where the values came from
        var suskeId = books["Suske 350"]["id"]!.GetValue<string>();
        var again = await TestServer.JsonAsync(await admin.PostAsync($"/api/stripwolf/v1/books/{suskeId}/isbn-lookup", null, Ct));
        Assert.Empty(again["fields"]!.AsArray());
        var kept = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{suskeId}/isbn-lookup", Ct));
        Assert.Equal(lookup["fields"]!.ToJsonString(), kept["fields"]!.ToJsonString());
        // the DNB book: Google Books could not be asked, so it is tried again later
        var dnbLookup = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{books["Drachenritter 01"]["id"]!.GetValue<string>()}/isbn-lookup", Ct));
        Assert.Equal("PARTIAL", dnbLookup["result"]!.GetValue<string>());
        var dnbFields = dnbLookup["fields"]!.AsArray().ToDictionary(f => f!["field"]!.GetValue<string>(), f => f!["sources"]![0]!.GetValue<string>());
        Assert.Equal("DNB", dnbFields["title"]);
        Assert.False(dnbFields.ContainsKey("summary"));
        // and which catalogue could not be asked, why and until when: a daily quota is not asked again for hours
        var unavailable = Assert.Single(dnbLookup["unavailable"]!.AsArray())!;
        Assert.Equal("GOOGLEBOOKS", unavailable["source"]!.GetValue<string>());
        Assert.Equal("RATE_LIMITED", unavailable["reason"]!.GetValue<string>());
        Assert.Equal("daily quota used up", unavailable["problem"]!.GetValue<string>());
        Assert.True(unavailable["until"]!.GetValue<DateTimeOffset>() > DateTimeOffset.UtcNow.AddHours(5));
        Assert.Empty(lookup["unavailable"]!.AsArray());

        // the catalogues' health
        var catalogues = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/isbn-lookup/catalogues", Ct))).AsArray()
            .ToDictionary(c => c!["source"]!.GetValue<string>(), c => c!);
        Assert.Equal("OK", catalogues["DNB"]["status"]!.GetValue<string>());
        Assert.Equal(1, catalogues["DNB"]["found"]!.GetValue<int>());
        Assert.Equal(["978-3"], catalogues["DNB"]["prefixes"]!.AsArray().Select(p => p!.GetValue<string>()));
        Assert.Equal("OK", catalogues["KB"]["status"]!.GetValue<string>());
        Assert.Equal("NOT_ASKED", catalogues["BNF"]["status"]!.GetValue<string>());
        Assert.Contains("*", catalogues["GOOGLEBOOKS"]["prefixes"]!.AsArray().Select(p => p!.GetValue<string>()));
        Assert.Equal("RATE_LIMITED", catalogues["GOOGLEBOOKS"]["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_refused_google_key_stops_asking_google_until_another_key_is_entered()
    {
        // as on Robin's NAS: a Google Books API key that Google does not accept (its real answer, shortened); every book used to
        // ask Google again and count a failure ("HTTP 400")
        var fake = new FakeCatalogues
        {
            GoogleStatus = HttpStatusCode.BadRequest,
            GoogleErrorBody = """{"error": {"code": 400, "message": "API key not valid. Please pass a valid API key.", "errors": [{"message": "API key not valid. Please pass a valid API key.", "domain": "global", "reason": "badRequest"}], "status": "INVALID_ARGUMENT", "details": [{"@type": "type.googleapis.com/google.rpc.ErrorInfo", "reason": "API_KEY_INVALID", "domain": "googleapis.com", "metadata": {"service": "books.googleapis.com"}}]}}""",
            // so that both books need Google (for a summary)
            DnbWithoutSummary = true,
            OpenLibraryKnowsNothing = true,
        };
        using var server = Server(fake);
        server.Settings["StripWolf:IsbnLookup:GoogleBooksApiKey"] = "wrong-key";
        WriteComic(Path.Combine(server.LibraryPath, "Reihe", "Reihe 1.cbz"), Known);
        WriteComic(Path.Combine(server.LibraryPath, "Reihe", "Reihe 2.cbz"), OnlyGoogle);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using (var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Comics", root = server.LibraryPath, importBarcodeIsbn = false, lookupIsbnMetadata = true }, Ct))
        {
            created.EnsureSuccessStatusCode();
        }
        await DocumentTests.SettleAsync(server);

        // one refused request, then Google is not asked again; the DNB's details are filled meanwhile
        Assert.Equal(1, fake.Requests.Count(r => r.Host == "www.googleapis.com"));
        var books = await BooksAsync(admin);
        Assert.Equal("Jaina", books["Reihe 1"]["metadata"]!["title"]!.GetValue<string>());
        var google = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/isbn-lookup/catalogues", Ct))).AsArray()
            .Single(c => c!["source"]!.GetValue<string>() == "GOOGLEBOOKS")!;
        Assert.Equal("RATE_LIMITED", google["status"]!.GetValue<string>());
        Assert.Equal(0, google["failed"]!.GetValue<int>());
        Assert.Equal(StripWolf.Server.Catalogues.CatalogueClient.GoogleKeyRefused, google["lastProblem"]!.GetValue<string>());
        // both book pages say why Google was not asked, also the one that met the block without asking
        foreach (var name in new[] { "Reihe 1", "Reihe 2" })
        {
            var lookup = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{books[name]["id"]!.GetValue<string>()}/isbn-lookup", Ct));
            var unavailable = Assert.Single(lookup["unavailable"]!.AsArray())!;
            Assert.Equal("GOOGLEBOOKS", unavailable["source"]!.GetValue<string>());
            Assert.Equal("RATE_LIMITED", unavailable["reason"]!.GetValue<string>());
            Assert.Equal(StripWolf.Server.Catalogues.CatalogueClient.GoogleKeyRefused, unavailable["problem"]!.GetValue<string>());
        }

        // another key ends the block at once
        fake.GoogleStatus = null;
        using (var saved = await admin.PutAsJsonAsync("/api/stripwolf/v1/admin/settings",
            new { values = new Dictionary<string, string> { ["IsbnLookup:GoogleBooksApiKey"] = "right-key" } }, Ct))
        {
            saved.EnsureSuccessStatusCode();
        }
        var again = await TestServer.JsonAsync(await admin.PostAsync($"/api/stripwolf/v1/books/{books["Reihe 2"]["id"]!.GetValue<string>()}/isbn-lookup", null, Ct));
        Assert.Empty(again["unavailable"]!.AsArray());
        var asked = fake.Requests.Last(r => r.Host == "www.googleapis.com");
        Assert.Contains("key=right-key", asked.Query, StringComparison.Ordinal);
        var filled = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{books["Reihe 2"]["id"]!.GetValue<string>()}/isbn-lookup", Ct));
        Assert.Equal("APPLIED", filled["result"]!.GetValue<string>());
        Assert.Contains(filled["fields"]!.AsArray(), f => f!["sources"]!.AsArray().Any(source => source!.GetValue<string>() == "GOOGLEBOOKS"));
    }

    [Fact]
    public async Task A_rate_limited_catalogue_leaves_the_books_for_later()
    {
        var fake = new FakeCatalogues { DnbStatus = HttpStatusCode.TooManyRequests };
        using var server = Server(fake);
        WriteComic(Path.Combine(server.LibraryPath, "Reihe", "Reihe 1.cbz"), Known);
        WriteComic(Path.Combine(server.LibraryPath, "Reihe", "Reihe 2.cbz"), OnlyGoogle);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using (var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Comics", root = server.LibraryPath, importBarcodeIsbn = false, lookupIsbnMetadata = true }, Ct))
        {
            created.EnsureSuccessStatusCode();
        }
        await DocumentTests.SettleAsync(server);

        // the DNB was asked once, then not again (Retry-After); what Open Library and Google Books knew is filled already, and both
        // books are tried again later for the rest
        Assert.Equal(1, fake.Requests.Count(r => r.Host == "services.dnb.de"));
        var books = await BooksAsync(admin);
        Assert.Equal("Die Legende der Drachenritter", books["Reihe 1"]["metadata"]!["title"]!.GetValue<string>());
        var rows = await server.Services.GetRequiredService<StripWolf.Server.Persistence.Database>().ReadAsync(session =>
        {
            var command = session.Command("SELECT result FROM book_isbn_lookup ORDER BY book_id");
            var list = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(reader.GetString(0));
            }
            return list;
        }, Ct);
        Assert.Equal([IsbnLookupResults.Partial, IsbnLookupResults.Partial], rows);
        // the book page says it was the DNB, which asked to wait (a short wait: no daily quota)
        var lookup = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{books["Reihe 1"]["id"]!.GetValue<string>()}/isbn-lookup", Ct));
        var unavailable = Assert.Single(lookup["unavailable"]!.AsArray())!;
        Assert.Equal("DNB", unavailable["source"]!.GetValue<string>());
        Assert.Equal("RATE_LIMITED", unavailable["reason"]!.GetValue<string>());
        Assert.True(unavailable["until"]!.GetValue<DateTimeOffset>() < DateTimeOffset.UtcNow.AddHours(1));
        // the answers of the others are cached meanwhile
        Assert.NotNull(await server.Services.GetRequiredService<IIsbnLookupRepository>().GetCachedAsync(Known, "OPENLIBRARY", Ct));
    }

    [Fact]
    public async Task Of_several_isbns_on_the_page_the_best_known_fitting_one_becomes_the_books()
    {
        var fake = new FakeCatalogues();
        using var server = Server(fake);
        var series = Path.Combine(server.LibraryPath, "Drachenritter");
        // no ISBN in the files; different pictures, so different files
        Directory.CreateDirectory(series);
        CoreTestFiles.WriteZip(Path.Combine(series, "Drachenritter 01.cbz"), [("01.jpg", CoreTestFiles.Jpeg(200, 300)), ("02.jpg", CoreTestFiles.Jpeg(200, 300))]);
        CoreTestFiles.WriteZip(Path.Combine(series, "Drachenritter 02.cbz"), [("01.jpg", CoreTestFiles.Jpeg(210, 300)), ("02.jpg", CoreTestFiles.Jpeg(210, 300))]);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath, importBarcodeIsbn = false }, Ct))
            .EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        var books = await BooksAsync(admin);
        var first = books["Drachenritter 01"]["id"]!.GetValue<string>();
        var second = books["Drachenritter 02"]["id"]!.GetValue<string>();

        // as the OCR stores a digital album's imprint: the print edition first (only Google knows it), then the PDF's (every
        // catalogue knows it, as volume 1)
        var database = server.Services.GetRequiredService<StripWolf.Server.Persistence.Database>();
        await database.WriteAsync(session =>
        {
            foreach (var id in new[] { first, second })
            {
                session.Command($"UPDATE book_metadata SET isbn = '{OnlyGoogle}', isbn_source = 'OCR' WHERE book_id = '{id}'").ExecuteNonQuery();
                session.Command($"INSERT INTO book_isbn (book_id, source, isbn, position) VALUES ('{id}', 'OCR', '{OnlyGoogle}', 0), ('{id}', 'OCR', '{Known}', 1)")
                    .ExecuteNonQuery();
            }
        }, Ct);
        var book = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{first}", Ct));
        Assert.Equal([Known], book["metadata"]!["otherIsbns"]!.AsArray().Select(isbn => isbn!.GetValue<string>()));

        // volume 1: the other ISBN gives more and fits, so it becomes the book's ISBN, and its details are filled
        var result = await TestServer.JsonAsync(await admin.PostAsync($"/api/stripwolf/v1/books/{first}/isbn-lookup", null, Ct));
        Assert.Equal("APPLIED", result["result"]!.GetValue<string>());
        Assert.Contains("DNB", result["sources"]!.AsArray().Select(source => source!.GetValue<string>()));
        book = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{first}", Ct));
        Assert.Equal((Known, "OCR"), (book["metadata"]!["isbn"]!.GetValue<string>(), book["metadata"]!["isbnSource"]!.GetValue<string>()));
        Assert.Equal([OnlyGoogle], book["metadata"]!["otherIsbns"]!.AsArray().Select(isbn => isbn!.GetValue<string>()));
        Assert.Equal("Jaina", book["metadata"]!["title"]!.GetValue<string>());

        // volume 2: the record of the other ISBN is volume 1, so it does not fit; the book keeps its ISBN
        await admin.PostAsync($"/api/stripwolf/v1/books/{second}/isbn-lookup", null, Ct);
        book = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{second}", Ct));
        Assert.Equal(OnlyGoogle, book["metadata"]!["isbn"]!.GetValue<string>());

        // the duplicates match the other ISBNs too, and say which copy has the group's ISBN only beside its own
        var groups = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/duplicates?unpaged=true", Ct)))["content"]!.AsArray();
        var known = groups.Single(group => group!["key"]!.GetValue<string>() == Known)!;
        Assert.Equal("ISBN", known["reason"]!.GetValue<string>());
        var marked = known["books"]!.AsArray().ToDictionary(b => b!["id"]!.GetValue<string>(), b => b!["otherIsbn"]!.GetValue<bool>());
        Assert.Equal((false, true), (marked[first], marked[second]));
        // an upload with the print ISBN would duplicate both
        var check = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/uploads/check", new { isbn = OnlyGoogle }, Ct));
        Assert.Equal(2, check["duplicates"]!.AsArray().Count);
    }
}
