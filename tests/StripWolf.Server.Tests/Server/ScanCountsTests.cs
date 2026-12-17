using System.Net;
using System.Text.Json.Nodes;
using StripWolf.Server.Tests.Shared;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// The conversion and ignored-file counts of the admin's library list (docs/stripwolf-api.md, "Task progress"): per scan in
/// <c>ScanProgressDto</c> and the event <c>StripWolfScanProgress</c>, per library with <c>GET tasks/progress?libraries=true</c>
/// </summary>
public class ScanCountsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Fixture(string name, [System.Runtime.CompilerServices.CallerFilePath] string callerFile = "") =>
        Path.Combine(Path.GetDirectoryName(callerFile)!, "..", "Core", "Fixtures", name);

    private static TestServer Server()
    {
        var server = new TestServer();
        server.Settings["StripWolf:ConvertOnScan"] = "true";
        server.Settings["StripWolf:PdfRenderLongEdge"] = "1000";
        return server;
    }

    /// <summary>Saga: a comic PDF, a comic EPUB and a text PDF; Solid: a solid RAR, a solid 7z and a plain RAR</summary>
    private static void WriteBooks(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "Saga"));
        File.WriteAllBytes(Path.Combine(root, "Saga", "Saga 1.pdf"), DocumentServer.ComicPdf());
        File.WriteAllBytes(Path.Combine(root, "Saga", "Saga 2.epub"), DocumentServer.ComicEpub());
        File.WriteAllBytes(Path.Combine(root, "Saga", "Notes.pdf"), TestPdf.Text(2));
        Directory.CreateDirectory(Path.Combine(root, "Solid"));
        File.Copy(Fixture("comic_solid.cbr"), Path.Combine(root, "Solid", "Solid RAR.cbr"));
        File.Copy(Fixture("comic_solid.cb7"), Path.Combine(root, "Solid", "Solid 7z.cb7"));
        File.Copy(Fixture("comic.cbr"), Path.Combine(root, "Solid", "Plain.cbr"));
    }

    private static async Task<JsonNode> LibraryAsync(HttpClient admin, object body)
    {
        using var response = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", body, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await TestServer.JsonAsync(response);
    }

    private static async Task<(JsonNode Scan, JsonNode Library)> CountsAsync(HttpClient admin, string libraryId)
    {
        var body = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/tasks/progress?libraries=true", Ct));
        var scan = body["scans"]!.AsArray().Single(scan => scan!["libraryId"]!.GetValue<string>() == libraryId)!;
        var library = body["libraries"]!.AsArray().Single(library => library!["libraryId"]!.GetValue<string>() == libraryId)!;
        return (scan, library);
    }

    private static (int Waiting, int Running, int Done, int Failed) Conversions(JsonNode scan) =>
        (scan["conversionsWaiting"]!.GetValue<int>(), scan["conversionsRunning"]!.GetValue<int>(), scan["conversionsDone"]!.GetValue<int>(),
            scan["conversionsFailed"]!.GetValue<int>());

    private static (int Waiting, int Running, int Failed, int Convertible, int Converted) LibraryConversions(JsonNode library) =>
        (library["conversionsWaiting"]!.GetValue<int>(), library["conversionsRunning"]!.GetValue<int>(), library["conversionsFailed"]!.GetValue<int>(),
            library["convertible"]!.GetValue<int>(), library["converted"]!.GetValue<int>());

    private static (int Ignored, int NeedsALook, int Failed) Ignored(JsonNode library) =>
        (library["ignored"]!.GetValue<int>(), library["needsALook"]!.GetValue<int>(), library["failed"]!.GetValue<int>());

    [Fact]
    public async Task The_library_counts_are_only_sent_when_asked_for()
    {
        using var server = Server();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        await LibraryAsync(admin, new { name = "Comics", root = server.LibraryPath });
        await DocumentTests.SettleAsync(server);
        var plain = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/tasks/progress", Ct));
        Assert.Null(plain["libraries"]);
        Assert.Null(plain["tasks"]);
        // with the libraries: the queue's tasks too (none once the library settled)
        var full = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/tasks/progress?libraries=true", Ct));
        Assert.Equal(full["tasksPending"]!.GetValue<int>(), full["tasks"]!.AsArray().Count);
        var empty = await CountsAsync(admin, (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/libraries", Ct))).AsArray()[0]!["id"]!.GetValue<string>());
        Assert.Equal((0, 0, 0, 0, 0), LibraryConversions(empty.Library));
        Assert.Equal((0, 0, 0), Ignored(empty.Library));
        Assert.Equal((0, 0, 0, 0), Conversions(empty.Scan));
    }

    [Fact]
    public async Task A_scan_counts_its_conversions_into_the_cache_and_the_ignored_text_book()
    {
        using var server = Server();
        WriteBooks(server.LibraryPath);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        // no writable place: ahead of time into the cache; solid archives not yet
        var libraryId = (await LibraryAsync(admin, new { name = "Comics", root = server.LibraryPath, convertSolidArchives = false }))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);

        var (scan, library) = await CountsAsync(admin, libraryId);
        Assert.Equal("DONE", scan["phase"]!.GetValue<string>());
        Assert.Equal(6, scan["booksDone"]!.GetValue<int>());
        Assert.Equal(1, scan["booksIgnored"]!.GetValue<int>()); // Notes.pdf, a text book
        Assert.Equal((0, 0, 2, 0), Conversions(scan)); // the comic PDF and EPUB
        Assert.Equal((0, 0, 0, 2, 2), LibraryConversions(library));
        Assert.Equal((1, 0, 0), Ignored(library));

        // the RAR damaged (same size and time: not analyzed again), then solid archives on: the scan of the change converts both, one fails
        var path = Path.Combine(server.LibraryPath, "Solid", "Solid RAR.cbr");
        var bytes = File.ReadAllBytes(path);
        var time = File.GetLastWriteTimeUtc(path);
        for (var i = bytes.Length / 2; i < bytes.Length / 2 + 2000; i++)
        {
            bytes[i] ^= 0x5A;
        }
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, time);

        using var events = await admin.GetAsync("/api/stripwolf/v1/events", HttpCompletionOption.ResponseHeadersRead, Ct);
        Assert.Equal(HttpStatusCode.OK, events.StatusCode);
        using var reader = new StreamReader(await events.Content.ReadAsStreamAsync(Ct));
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}", new { convertSolidArchives = true }, Ct)).EnsureSuccessStatusCode();

        // the finished scan is sent again as its conversions go on, until both ended
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct))
        {
            cts.CancelAfter(TimeSpan.FromSeconds(60));
            string? name = null;
            while (true)
            {
                var line = await reader.ReadLineAsync(cts.Token) ?? throw new EndOfStreamException();
                if (line.StartsWith("event:", StringComparison.Ordinal))
                {
                    name = line["event:".Length..];
                    continue;
                }
                if (!line.StartsWith("data:", StringComparison.Ordinal) || name != "StripWolfScanProgress")
                {
                    continue;
                }
                var data = JsonNode.Parse(line["data:".Length..])!;
                if (data["libraryId"]!.GetValue<string>() != libraryId || data["running"]!.GetValue<bool>())
                {
                    continue;
                }
                var (waiting, running, done, failed) = Conversions(data);
                if (done + failed == 2)
                {
                    Assert.Equal((0, 0, 1, 1), (waiting, running, done, failed));
                    break;
                }
            }
        }
        await DocumentTests.SettleAsync(server);

        (scan, library) = await CountsAsync(admin, libraryId);
        Assert.Equal(0, scan["booksDone"]!.GetValue<int>()); // nothing changed on disk
        Assert.Equal(0, scan["booksIgnored"]!.GetValue<int>());
        Assert.Equal((0, 0, 1, 1), Conversions(scan)); // the 7z converted, the RAR failed
        Assert.Equal((0, 0, 1, 4, 3), LibraryConversions(library));
        Assert.Equal((1, 0, 0), Ignored(library));

        // a rescan finds everything converted already (the failed one is remembered for a while)
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        (scan, library) = await CountsAsync(admin, libraryId);
        Assert.Equal((0, 0, 0, 0), Conversions(scan));
        Assert.Equal((0, 0, 1, 4, 3), LibraryConversions(library));
    }

    [Fact]
    public async Task Library_conversions_count_the_cbzs_stored_in_the_write_folder()
    {
        using var server = Server();
        WriteBooks(server.LibraryPath);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var libraryId = (await LibraryAsync(admin, new { name = "Source", root = server.LibraryPath, writePath = Path.Combine(server.Root, "extra") }))["id"]!
            .GetValue<string>();
        await DocumentTests.SettleAsync(server);

        var (scan, library) = await CountsAsync(admin, libraryId);
        Assert.Equal(1, scan["booksIgnored"]!.GetValue<int>());
        // the comic PDF and EPUB and both solid archives, stored in the write folder for their books
        Assert.Equal((0, 0, 4, 0), Conversions(scan));
        Assert.Equal((0, 0, 0, 4, 4), LibraryConversions(library));
        Assert.Equal((1, 0, 0), Ignored(library));
        // the stored CBZs are not books: a rescan finds and converts nothing new
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        (_, library) = await CountsAsync(admin, libraryId);
        Assert.Equal((0, 0, 0, 4, 4), LibraryConversions(library));
    }
}
