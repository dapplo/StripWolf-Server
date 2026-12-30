using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using StripWolf.Server.Application.Helpers;
using StripWolf.Server.Application.Identification;
using StripWolf.Server.Domain;
using StripWolf.Server.HelperMode;
using StripWolf.Server.Remotes;
using StripWolf.Server.Tests.Core;
using StripWolf.Server.Tests.Shared;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// The helpers (docs/helpers.md): a server that hands out its barcode and text searches, and the helper program itself working for
/// it. The server is too hot for its own searches in most tests, so every result is a helper's.
/// </summary>
public partial class HelperTests
{
    private const string Admin = "/api/stripwolf/v1/admin/helpers";
    private const string Work = HelperProtocol.Path + "/work";
    private const string Isbn = "9783161484100";

    private static readonly string BarcodeIsbn = TestBarcodes.WithCheckDigit("978355171234");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Sensors : ITemperatureSensors
    {
        public double Celsius { get; set; } = 40;

        public IReadOnlyList<TemperatureSensor> Read() => [new("hwmon:coretemp/temp1", "coretemp", "Package id 0", Celsius, 105, 105, true)];

        public double? ShutdownCelsius() => 95;
    }

    /// <summary>A server with scanned comics whose own searches wait: <c>Bars 1</c> (a barcode), <c>Imprint 1</c> (an ISBN in its text) and <c>Plain 1</c> (nothing)</summary>
    private sealed class Setup : IDisposable
    {
        private readonly Sensors _sensors = new();

        public TestServer Server { get; }

        public HttpClient AdminClient { get; private set; } = null!;

        public string LibraryId { get; private set; } = "";

        public Dictionary<string, string> Books { get; } = [];

        public HelperDesk Desk => Server.Services.GetRequiredService<HelperDesk>();

        public MonotonicClock? Clock { get; }

        private Setup(MonotonicClock? clock)
        {
            Clock = clock;
            Server = new TestServer
            {
                ExtraServices = services =>
                {
                    services.AddSingleton<ITemperatureSensors>(_sensors);
                    if (clock is not null)
                    {
                        // only the desk: the rest of the server runs on real time
                        services.AddSingleton(provider => ActivatorUtilities.CreateInstance<HelperDesk>(provider, clock, new SharedSearches(clock)));
                    }
                },
            };
            Server.Settings["StripWolf:HeatGuard"] = "true";
            // the tests' own requests are no reader the helpers make way for
            Server.Settings["StripWolf:InteractiveQuietMilliseconds"] = "0";
        }

        public static async Task<Setup> CreateAsync(MonotonicClock? clock = null, bool replace = false)
        {
            var setup = new Setup(clock);
            if (replace)
            {
                setup.Server.Settings["StripWolf:HelpersReplaceServer"] = "true";
            }
            var root = setup.Server.LibraryPath;
            WriteComic(Path.Combine(root, "Bars", "Bars 1.cbz"), CoreTestFiles.Jpeg(800, 1120), TestBarcodes.BackCover(BarcodeIsbn, 1000, 1500, moduleWidth: 3, seed: 1));
            WriteComic(Path.Combine(root, "Imprint", "Imprint 1.cbz"), File.ReadAllBytes(OcrTests.ImprintFixture()), CoreTestFiles.Jpeg(800, 1120, new Rgba32(160, 90, 40)));
            WriteComic(Path.Combine(root, "Plain", "Plain 1.cbz"), CoreTestFiles.Jpeg(800, 1120), CoreTestFiles.Jpeg(800, 1120, new Rgba32(160, 90, 40)));
            var admin = setup.AdminClient = setup.Server.WithApiKey(await UploadServer.ClaimAndKeyAsync(setup.Server));
            using var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root, importBarcodeIsbn = false }, Ct);
            setup.LibraryId = (await TestServer.JsonAsync(created))["id"]!.GetValue<string>();
            await DocumentTests.SettleAsync(setup.Server);
            foreach (var book in await setup.BooksAsync())
            {
                setup.Books[book!["name"]!.GetValue<string>()] = book["id"]!.GetValue<string>();
            }
            Assert.Equal(3, setup.Books.Count);
            setup.Heat(90);
            (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{setup.LibraryId}", new { importBarcodeIsbn = true, importOcrIsbn = true }, Ct)).EnsureSuccessStatusCode();
            return setup;
        }

        public void Heat(double celsius)
        {
            _sensors.Celsius = celsius;
            for (var reading = 0; reading < TemperatureGuard.CoolReadings; reading++)
            {
                Server.Services.GetRequiredService<TemperatureGuard>().CheckAndApply();
            }
        }

        public async Task<JsonArray> BooksAsync() =>
            (await TestServer.JsonAsync(await AdminClient.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray();

        /// <summary>The ISBN and its source per book</summary>
        public async Task<Dictionary<string, (string Isbn, string? Source)>> IsbnsAsync() =>
            (await BooksAsync()).ToDictionary(book => book!["name"]!.GetValue<string>(),
                book => (book!["metadata"]!["isbn"]!.GetValue<string>(), book["metadata"]!["isbnSource"]?.GetValue<string>()));

        /// <summary>The barcode search of the book has a result</summary>
        public async Task<bool> SearchedAsync(string bookId) =>
            !(await Server.Services.GetRequiredService<IBarcodeRepository>().ListPendingAsync(LibraryId, Versions.Barcode, Ct)).Contains(bookId);

        public async Task<JsonArray> HelpersAsync() => (await TestServer.JsonAsync(await AdminClient.GetAsync(Admin, Ct))).AsArray();

        public async Task<string> CodeAsync() => (await TestServer.JsonAsync(await AdminClient.PostAsync(Admin + "/code", null, Ct)))["code"]!.GetValue<string>();

        /// <summary>A paired helper's client</summary>
        public async Task<HttpClient> PairAsync(string name = "Tower")
        {
            using var anonymous = Server.Anonymous();
            var answer = await TestServer.JsonAsync(await anonymous.PostAsJsonAsync(HelperProtocol.Path + "/pair", new { code = await CodeAsync(), name }, Ct));
            return Client(answer["key"]!.GetValue<string>());
        }

        public HttpClient Client(string key)
        {
            var client = Server.Anonymous();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
            return client;
        }

        public HelperVersions Versions => HelperVersions.Of(Server.Services.GetRequiredService<BarcodeSearch>().Version);

        public async Task<HelperWorkAnswer> WorkAsync(HttpClient helper, int wanted, string[]? holding = null, HelperResult[]? results = null, HelperVersions? versions = null)
        {
            using var response = await helper.PostAsync(Work, JsonContent.Create(
                new HelperWorkRequest(versions ?? Versions, "1.2.3", true, wanted, holding, null, results), HelperJsonContext.Default.HelperWorkRequest), Ct);
            Assert.True(response.IsSuccessStatusCode, response.StatusCode.ToString());
            return (await response.Content.ReadFromJsonAsync(HelperJsonContext.Default.HelperWorkAnswer, Ct))!;
        }

        public void Dispose()
        {
            AdminClient?.Dispose();
            Server.Dispose();
        }
    }

    private static void WriteComic(string path, byte[] inner, byte[] back)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        CoreTestFiles.WriteZip(path,
        [
            ("01.jpg", CoreTestFiles.Jpeg(800, 1120, new Rgba32(40, 90, 160))),
            ("02.jpg", CoreTestFiles.Jpeg(800, 1120)),
            ("03.jpg", inner),
            ("04.jpg", CoreTestFiles.Jpeg(800, 1120)),
            ("05.jpg", back),
        ]);
    }

    /// <summary>A result without a code</summary>
    private static HelperResult Nothing(string bookId, HelperVersions versions) => new(bookId, new BarcodeValue(versions.Barcode, BarcodeResults.None, null, 5));

    [Fact]
    public async Task Pairing_gives_a_key_that_opens_the_helper_endpoints_and_nothing_else()
    {
        using var setup = await Setup.CreateAsync();
        using var anonymous = setup.Server.Anonymous();
        var code = await setup.CodeAsync();
        async Task<HttpResponseMessage> PairAsync(string? with, string? name = "Tower\n") =>
            await anonymous.PostAsJsonAsync(HelperProtocol.Path + "/pair", new { code = with, name }, Ct);

        using (var wrong = await PairAsync("2222-2222"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        }
        var answer = await TestServer.JsonAsync(await PairAsync(code.ToLowerInvariant()));
        // good once
        using (var again = await PairAsync(code))
        {
            Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        }
        using var helper = setup.Client(answer["key"]!.GetValue<string>());
        var folders = await TestServer.JsonAsync(await helper.GetAsync(HelperProtocol.Path + "/folders", Ct));
        Assert.Equal(("Comics", setup.Server.LibraryPath), (folders["folders"]![0]!["library"]!.GetValue<string>(), folders["folders"]![0]!["path"]!.GetValue<string>()));
        // with files to know the folder by
        Assert.Equal(["Bars 1.cbz", "Imprint 1.cbz", "Plain 1.cbz"], folders["folders"]![0]!["samples"]!.AsArray().Select(file => Path.GetFileName(file!["path"]!.GetValue<string>())).Order(StringComparer.Ordinal));

        foreach (var url in new[] { "/api/stripwolf/v1/books", Admin, "/api/v1/libraries", $"/api/stripwolf/v1/books/{setup.Books["Bars 1"]}/file" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await helper.GetAsync(url, Ct)).StatusCode);
        }
        // and no user's sign-in opens a helper's endpoints
        Assert.Equal(HttpStatusCode.Unauthorized, (await setup.AdminClient.GetAsync(HelperProtocol.Path + "/folders", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(Work, new { }, Ct)).StatusCode);

        var listed = Assert.Single(await setup.HelpersAsync())!;
        Assert.Equal(("Tower", "AWAY"), (listed["name"]!.GetValue<string>(), listed["state"]!.GetValue<string>()));
        Assert.Null(listed["key"]);
    }

    [Fact]
    public async Task An_API_key_cannot_make_a_code_and_only_admins_see_the_helpers()
    {
        using var server = new TestServer();
        using var key = server.WithApiKeyOnly(await UploadServer.ClaimAndKeyAsync(server));
        Assert.Equal(HttpStatusCode.Forbidden, (await key.PostAsync(Admin + "/code", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await key.GetAsync(Admin, Ct)).StatusCode);
        using var anonymous = server.Anonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Admin, Ct)).StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_helper_program_searches_the_books_of_a_server_that_rests(bool mounted)
    {
        using var setup = await Setup.CreateAsync();
        var root = setup.Server.LibraryPath;
        var requests = new List<string>();
        using var data = new TempFolder();
        var store = new HelperSettingsFile(data.Path);
        await using var provider = Helper(setup.Server, requests);
        Assert.True(HelperArguments.TryParse(["--server", "localhost", "--code", await setup.CodeAsync(), "--name", "Tower", "--map", $"{root}={(mounted ? root : "")}"],
            out var arguments, out var error), error);
        var server = provider.GetRequiredService<IHelperServer>();
        var settings = await new HelperSetup(server, store, arguments, null, TextWriter.Null).GetOrPairAsync(Ct);
        Assert.NotNull(settings);
        // the next start needs no option
        Assert.True(HelperArguments.TryParse([], out var none, out _));
        var stored = await new HelperSetup(server, store, none, null, TextWriter.Null).GetOrPairAsync(Ct);
        Assert.Equal((settings.Server, settings.Key), (stored!.Server, stored.Key));
        Assert.Equal(settings.Folders, stored.Folders);

        var worker = provider.GetRequiredService<HelperWorker>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var running = worker.RunAsync(new HelperConnection(settings.Server, settings.Key), new HelperFolderMap(settings.Folders), stop.Token);
        await UntilAsync(async () => (await setup.HelpersAsync())[0]!["books"]!.GetValue<long>() == 3);
        await stop.CancelAsync();
        await running;

        var isbns = await setup.IsbnsAsync();
        Assert.Equal((BarcodeIsbn, "BARCODE"), isbns["Bars 1"]);
        Assert.Equal((Isbn, "OCR"), isbns["Imprint 1"]);
        Assert.Equal(("", null), isbns["Plain 1"]);
        var ocr = setup.Server.Services.GetRequiredService<IOcrRepository>();
        Assert.Equal((OcrResults.Found, 3), await ocr.GetAsync(setup.Books["Imprint 1"], Ct) is { } read ? (read.Result, read.Page) : default);
        Assert.NotNull(await ocr.GetAsync(setup.Books["Plain 1"], Ct));
        // nothing is left for the server
        Assert.Equal(0, (await ocr.CountAsync(setup.LibraryId, ImprintPages.Version, setup.Versions.Barcode, Ct)).Pending);
        var helper = (await setup.HelpersAsync())[0]!;
        Assert.Equal((3, 2, 0), (helper["books"]!.GetValue<int>(), helper["codes"]!.GetValue<int>(), helper["holding"]!.GetValue<int>()));
        Assert.Empty(helper["libraryIds"]!.AsArray());
        Assert.Equal((3, 2, 0), (worker.Progress.Books, worker.Progress.Codes, worker.Progress.LeftToServer));
        // a page is fetched once for both searches, or not at all with the folder mounted
        var pages = requests.Where(request => request.Contains("/pages/", StringComparison.Ordinal)).ToList();
        Assert.Equal(pages.Count, pages.Distinct().Count());
        Assert.Equal(mounted, pages.Count == 0);
        var reading = worker.Progress.Reading;
        Assert.True(reading.Bytes > 0);
        Assert.Equal(mounted ? 0 : reading.Bytes, reading.FromServer);
        Assert.InRange(reading.Time, TimeSpan.Zero, worker.Progress.Time);
    }

    [Fact]
    public async Task Books_are_lent_and_come_back_when_the_helper_does_not_hold_them_or_stops_reporting()
    {
        var clock = new MonotonicClock();
        using var setup = await Setup.CreateAsync(clock);
        using var first = await setup.PairAsync("First");
        using var second = await setup.PairAsync("Second");

        var lent = await setup.WorkAsync(first, 2);
        Assert.Equal(2, lent.Books.Length);
        Assert.All(lent.Books, book => Assert.True(book.Barcode && book.Text));
        Assert.Equal(setup.LibraryId, Assert.Single(lent.Libraries).Id);
        string[] ids = [.. lent.Books.Select(book => book.Id)];
        // nobody else gets them
        var rest = Assert.Single((await setup.WorkAsync(second, 10)).Books);
        Assert.DoesNotContain(rest.Id, ids);
        Assert.Equal("WORKING", (await setup.HelpersAsync())[0]!["state"]!.GetValue<string>());
        // and the admin sees which library they are from
        Assert.Equal([setup.LibraryId], (await setup.HelpersAsync())[0]!["libraryIds"]!.AsArray().Select(id => id!.GetValue<string>()));

        // for the helper's page: how much waits, the books lent included
        Assert.Null(lent.Waiting);
        await setup.Desk.TidyAsync(Ct);
        var waiting = Assert.Single((await setup.WorkAsync(second, 0, [rest.Id])).Waiting!);
        Assert.Equal((setup.LibraryId, "Comics", 3, 0), (waiting.Id, waiting.Name, waiting.Barcodes, waiting.Texts));

        // the pages of its books, and of no other
        Assert.Equal(HttpStatusCode.OK, (await first.GetAsync($"{HelperProtocol.Path}/books/{ids[0]}/pages/1", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await first.GetAsync($"{HelperProtocol.Path}/books/{ids[0]}/pages/6", Ct)).StatusCode);
        // its archive is opened once for all of them
        var archives = setup.Server.Services.GetRequiredService<ArchiveCache>();
        Assert.Equal(1, archives.Count);
        Assert.Equal(HttpStatusCode.NotFound, (await first.GetAsync($"{HelperProtocol.Path}/books/{rest.Id}/pages/1", Ct)).StatusCode);

        // given up: the other one gets it, with its own still held
        Assert.Empty((await setup.WorkAsync(first, 0, [ids[0]])).Taken);
        Assert.Equal(1, archives.Count);
        Assert.Equal(ids[1], Assert.Single((await setup.WorkAsync(second, 10, [rest.Id])).Books).Id);

        // the first stops reporting, the second does not
        clock.Advance(TimeSpan.FromMinutes(2));
        await setup.WorkAsync(second, 0, [rest.Id, ids[1]]);
        clock.Advance(TimeSpan.FromMinutes(2));
        await setup.Desk.TidyAsync(Ct);
        Assert.Equal("AWAY", (await setup.HelpersAsync()).Single(helper => helper!["name"]!.GetValue<string>() == "First")!["state"]!.GetValue<string>());
        Assert.Equal(0, archives.Count);
        Assert.Equal(ids[0], Assert.Single((await setup.WorkAsync(second, 10, [rest.Id, ids[1]])).Books).Id);

        // back again: it learns that the book is not its own, and its late result is not taken
        var late = await setup.WorkAsync(first, 0, [ids[0]], [Nothing(ids[0], setup.Versions)]);
        Assert.Equal([ids[0]], late.Taken);
        Assert.False(await setup.SearchedAsync(ids[0]));
        await setup.WorkAsync(second, 0, [rest.Id, ids[1]], [Nothing(ids[0], setup.Versions)]);
        Assert.True(await setup.SearchedAsync(ids[0]));
    }

    [Fact]
    public async Task A_helper_with_other_versions_gets_no_books()
    {
        using var setup = await Setup.CreateAsync();
        using var helper = await setup.PairAsync();
        var held = await setup.WorkAsync(helper, 1);
        var answer = await setup.WorkAsync(helper, 5, [held.Books[0].Id], [Nothing(held.Books[0].Id, setup.Versions)], setup.Versions with { Text = 1 });
        Assert.Equal(HelperRefusals.Version, answer.Refused);
        Assert.Empty(answer.Books);
        Assert.Equal(setup.Versions, answer.Versions);
        // nor are its results taken
        Assert.False(await setup.SearchedAsync(held.Books[0].Id));
        var listed = Assert.Single(await setup.HelpersAsync())!;
        Assert.Equal(("OTHER_VERSION", "1.2.3", "HELPER"), (listed["state"]!.GetValue<string>(), listed["version"]!.GetValue<string>(), listed["outdated"]!.GetValue<string>()));
        // a newer one: the server is to be updated
        await setup.WorkAsync(helper, 5, versions: setup.Versions with { Barcode = 1000 });
        Assert.Equal("SERVER", Assert.Single(await setup.HelpersAsync())!["outdated"]!.GetValue<string>());
        // updated: it works
        Assert.Equal(3, (await setup.WorkAsync(helper, 5)).Books.Length);
    }

    [Fact]
    public async Task A_removed_helper_is_out_at_once_and_the_server_searches_its_books()
    {
        using var setup = await Setup.CreateAsync();
        using var helper = await setup.PairAsync();
        Assert.Equal(3, (await setup.WorkAsync(helper, 10)).Books.Length);
        var id = Assert.Single(await setup.HelpersAsync())!["id"]!.GetValue<string>();
        Assert.Equal(HttpStatusCode.NoContent, (await setup.AdminClient.DeleteAsync($"{Admin}/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await setup.AdminClient.DeleteAsync($"{Admin}/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await helper.PostAsJsonAsync(Work, new { }, Ct)).StatusCode);

        setup.Heat(40);
        await setup.Desk.TidyAsync(Ct);
        await setup.Server.WaitForIdleAsync();
        await setup.Server.WaitForIdleAsync();
        var isbns = await setup.IsbnsAsync();
        Assert.Equal((BarcodeIsbn, "BARCODE"), isbns["Bars 1"]);
        Assert.Equal((Isbn, "OCR"), isbns["Imprint 1"]);
    }

    [Fact]
    public async Task What_a_helper_cannot_read_or_sends_wrongly_is_left_to_the_server()
    {
        using var setup = await Setup.CreateAsync();
        using var helper = await setup.PairAsync();
        var ids = (await setup.WorkAsync(helper, 10)).Books.Select(book => book.Id).ToList();
        var bars = setup.Books["Bars 1"];
        var other = ids.First(id => id != bars);
        await setup.WorkAsync(helper, 0, [.. ids.Where(id => id != bars && id != other)],
        [
            new HelperResult(bars, Unreadable: true),
            new HelperResult(other, new BarcodeValue(setup.Versions.Barcode, "FOUND", "no code at all", 1)),
            new HelperResult("unknown", Unreadable: true),
        ]);
        // it does not get them again
        Assert.Empty((await setup.WorkAsync(helper, 10, [.. ids.Where(id => id != bars && id != other)])).Books);
        Assert.False(await setup.SearchedAsync(other));
        setup.Heat(40);
        await setup.Desk.TidyAsync(Ct);
        await setup.Server.WaitForIdleAsync();
        Assert.Equal((BarcodeIsbn, "BARCODE"), (await setup.IsbnsAsync())["Bars 1"]);
    }

    [Fact]
    public async Task The_servers_own_searches_rest_while_a_helper_has_books_when_set()
    {
        using var setup = await Setup.CreateAsync(replace: true);
        using var helper = await setup.PairAsync();
        var held = Assert.Single((await setup.WorkAsync(helper, 1)).Books);
        setup.Heat(40);
        await setup.Server.WaitForIdleAsync();
        foreach (var book in setup.Books.Values)
        {
            Assert.False(await setup.SearchedAsync(book));
        }
        // it stops: the server goes on, with its book too
        await setup.WorkAsync(helper, 0, []);
        await setup.Desk.TidyAsync(Ct);
        await setup.Server.WaitForIdleAsync();
        await setup.Server.WaitForIdleAsync();
        Assert.True(await setup.SearchedAsync(held.Id));
        Assert.Equal((Isbn, "OCR"), (await setup.IsbnsAsync())["Imprint 1"]);
    }

    [Fact]
    public async Task A_paused_server_hands_out_nothing()
    {
        using var setup = await Setup.CreateAsync();
        using var helper = await setup.PairAsync();
        await setup.Server.Services.GetRequiredService<BackgroundPause>().PauseAsync(Ct);
        var answer = await setup.WorkAsync(helper, 5);
        Assert.Empty(answer.Books);
        Assert.True(answer.WaitSeconds > 0);
        Assert.True(answer.Paused);
        Assert.Equal("WAITING", Assert.Single(await setup.HelpersAsync())!["state"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_searches_say_that_they_wait_for_the_conversions()
    {
        using var setup = await Setup.CreateAsync();
        using var helper = await setup.PairAsync();
        var services = setup.Server.Services;
        // a conversion that stays in the queue
        await services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<ConversionWorker>().Single().StopAsync(Ct);
        services.GetRequiredService<ConversionQueue>().AddForLibrary(setup.LibraryId, [setup.Books["Plain 1"]], null);
        setup.Heat(40);
        var answer = await setup.WorkAsync(helper, 5);
        Assert.Empty(answer.Books);
        Assert.True(answer.Converting);
        var state = Assert.Single(await setup.HelpersAsync())!;
        Assert.Equal(("WAITING", "CONVERSIONS"), (state["state"]!.GetValue<string>(), state["waitingFor"]!.GetValue<string>()));

        // the server's own search holds its worker, but is not shown as if it worked
        JsonNode? search = null;
        for (var tries = 0; tries < 100 && search is null; tries++)
        {
            await Task.Delay(50, Ct);
            var progress = await TestServer.JsonAsync(await setup.AdminClient.GetAsync("/api/stripwolf/v1/admin/tasks/progress?libraries=true", Ct));
            search = progress["tasks"]!.AsArray().FirstOrDefault(task => task!["type"]!.GetValue<string>() == "ReadBarcodes" && task["running"]!.GetValue<bool>());
        }
        Assert.Equal("CONVERSIONS", search?["waitingFor"]?.GetValue<string>());
        Assert.False(await setup.SearchedAsync(setup.Books["Bars 1"]));
    }

    [Fact]
    public async Task While_someone_reads_a_helper_gets_one_book_at_a_time()
    {
        using var setup = await Setup.CreateAsync();
        using var helper = await setup.PairAsync();
        setup.Server.Services.GetRequiredService<StripWolfOptions>().InteractiveQuietMilliseconds = 60_000;
        await setup.BooksAsync();
        var answer = await setup.WorkAsync(helper, 3);
        Assert.Single(answer.Books);
        Assert.True(answer.WaitSeconds > 0);
    }

    [Fact]
    public async Task Bad_bodies_are_refused()
    {
        using var setup = await Setup.CreateAsync();
        using var helper = await setup.PairAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await helper.PostAsync(Work, new StringContent("{"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await helper.PostAsync(Work, new StringContent("null"), Ct)).StatusCode);
        // no versions at all: another program
        using var empty = await helper.PostAsync(Work, new StringContent("{}"), Ct);
        Assert.Equal(HelperRefusals.Version, (await TestServer.JsonAsync(empty))["refused"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_helper_that_was_removed_ends_and_one_whose_server_is_away_waits()
    {
        using var setup = await Setup.CreateAsync();
        await using var provider = Helper(setup.Server, []);
        var worker = provider.GetRequiredService<HelperWorker>();
        var refused = await Assert.ThrowsAsync<HelperServerException>(() => worker.RunAsync(new HelperConnection("http://localhost", "wrong"), new HelperFolderMap([]), Ct));
        Assert.Equal(HelperServerProblem.NotAllowed, refused.Problem);

        await using var lost = Helper(null, []);
        worker = lost.GetRequiredService<HelperWorker>();
        var away = new TaskCompletionSource();
        worker.PhaseChanged += (phase, _) =>
        {
            if (phase == HelperPhase.Unreachable)
            {
                away.TrySetResult();
            }
        };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var running = worker.RunAsync(new HelperConnection("http://localhost", "key"), new HelperFolderMap([]), stop.Token);
        await away.Task.WaitAsync(TimeSpan.FromSeconds(20), Ct);
        await stop.CancelAsync();
        await running;
    }

    [Theory]
    [InlineData("--map", "/comics")]
    [InlineData("--speed", "WARP")]
    [InlineData("--server")]
    [InlineData("--what")]
    public void Wrong_options_are_explained(params string[] args)
    {
        Assert.False(HelperArguments.TryParse(args, out _, out var error));
        Assert.NotEmpty(error);
    }

    [Fact]
    public async Task The_setup_asks_for_what_it_does_not_know()
    {
        using var setup = await Setup.CreateAsync();
        await using var provider = Helper(setup.Server, []);
        using var data = new TempFolder();
        var store = new HelperSettingsFile(data.Path);
        Assert.True(HelperArguments.TryParse([], out var none, out _));
        var server = provider.GetRequiredService<IHelperServer>();
        // nobody to ask
        Assert.Null(await new HelperSetup(server, store, none, null, TextWriter.Null).GetOrPairAsync(Ct));

        var code = await setup.CodeAsync();
        var output = new StringWriter();
        var answers = new StringReader(string.Join('\n', "not an address at all", "localhost", "2222-2222", code, "/no/such/folder", $"\"{setup.Server.LibraryPath}\""));
        var settings = await new HelperSetup(server, store, none, answers, output).GetOrPairAsync(Ct);
        Assert.Equal([new HelperFolderPair(setup.Server.LibraryPath, setup.Server.LibraryPath)], settings!.Folders);
        Assert.Contains("There is no folder /no/such/folder here.", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("The code is invalid or has expired.", output.ToString(), StringComparison.Ordinal);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(data.Path, HelperSettingsFile.FileName)));
        }
    }

    /// <summary>The helper program's own services, talking to the test server (null: to nobody)</summary>
    private static ServiceProvider Helper(TestServer? server, List<string> requests)
    {
        var options = new StripWolfOptions { IdentificationSpeed = SearchSpeeds.Balanced };
        var services = HelperHost.Services(options, LogLevel.Warning);
        services.AddSingleton(new RemoteTransport(new Recorder(server?.Server.CreateHandler(), requests)));
        return services.BuildServiceProvider();
    }

    private sealed class Recorder(HttpMessageHandler? inner, List<string> requests) : DelegatingHandler(inner ?? new HttpClientHandler())
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (inner is null)
            {
                throw new HttpRequestException("Connection refused");
            }
            lock (requests)
            {
                requests.Add(request.RequestUri!.AbsolutePath);
            }
            return base.SendAsync(request, cancellationToken);
        }
    }

    private static async Task UntilAsync(Func<Task<bool>> reached)
    {
        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (!await reached())
        {
            Assert.True(DateTime.UtcNow < deadline, "Not reached in time");
            await Task.Delay(100, Ct);
        }
    }
}
