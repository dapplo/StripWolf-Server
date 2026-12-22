using Microsoft.Extensions.DependencyInjection;
using System.IO.Compression;
using System.Net;
using System.Text.Json.Nodes;
using StripWolf.Server.Files.Archives;
using StripWolf.Server.Domain;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// Solid RAR and 7z archives (docs/architecture.md, "Solid archives"): detected at analysis (<c>media.solid</c>), converted to CBZ by
/// the conversion pipeline of PDFs and EPUBs (ahead of time into the cache, or as a superseding book of a writable target), pages
/// served from the CBZ, the library option <c>convertSolidArchives</c>, failures and retry.
/// </summary>
public class SolidArchiveServerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The sample comic's pages in page order</summary>
    private static readonly string[] SamplePages = ["page1.jpg", "page2.png", "page3-4.jpg", "page10.jpg"];

    /// <summary>A checked-in archive of Core/Fixtures</summary>
    private static string Fixture(string name, [System.Runtime.CompilerServices.CallerFilePath] string callerFile = "") =>
        Path.Combine(Path.GetDirectoryName(callerFile)!, "..", "Core", "Fixtures", name);

    private static TestServer Server(bool convertOnScan = true)
    {
        var server = new TestServer();
        server.Settings["StripWolf:ConvertOnScan"] = convertOnScan ? "true" : "false";
        return server;
    }

    /// <summary>Solid/Solid RAR.cbr (RAR5), Solid/Solid 7z.cb7, Solid/Plain.cbr (not solid)</summary>
    private static void WriteSolidSeries(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "Solid"));
        File.Copy(Fixture("comic_solid.cbr"), Path.Combine(root, "Solid", "Solid RAR.cbr"));
        File.Copy(Fixture("comic_solid.cb7"), Path.Combine(root, "Solid", "Solid 7z.cb7"));
        File.Copy(Fixture("comic.cbr"), Path.Combine(root, "Solid", "Plain.cbr"));
    }

    private static string ConvertedFolder(TestServer server) => Path.Combine(server.DataPath, "cache", "converted");

    private static List<string> CachedCbzs(TestServer server) =>
        Directory.Exists(ConvertedFolder(server)) ? Directory.GetFiles(ConvertedFolder(server), "*.cbz").Select(path => Path.GetFileName(path)!).Order().ToList() : [];

    private static async Task<JsonNode> LibraryAsync(HttpClient admin, object body)
    {
        using var response = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", body, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await TestServer.JsonAsync(response);
    }

    private static async Task<Dictionary<string, JsonNode>> BooksAsync(HttpClient client, string libraryId) =>
        (await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/books?library_id={libraryId}&unpaged=true", Ct)))["content"]!.AsArray()
            .ToDictionary(book => book!["name"]!.GetValue<string>(), book => book!);

    private static async Task<string> StateAsync(HttpClient client, string bookId) =>
        (await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/books/{bookId}/conversion", Ct)))["state"]!.GetValue<string>();

    private static async Task<byte[]> PageAsync(HttpClient client, string bookId, int page)
    {
        using var response = await client.GetAsync($"/api/stripwolf/v1/books/{bookId}/pages/{page}", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsByteArrayAsync(Ct);
    }

    /// <summary>The sample comic's entries as stored in a fixture</summary>
    private static Dictionary<string, byte[]> Entries(string fixture)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using var archive = BookArchive.Open(Fixture(fixture));
        archive.ReadEntries(_ => true, (entry, stream) =>
        {
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            result[entry.Name] = buffer.ToArray();
        });
        return result;
    }

    private static async Task AssertPagesAsync(HttpClient client, string bookId, string fixture)
    {
        var expected = Entries(fixture);
        for (var i = 0; i < SamplePages.Length; i++)
        {
            Assert.Equal(expected[SamplePages[i]], await PageAsync(client, bookId, i + 1));
        }
    }

    /// <summary>Overwrites a file with zeros, keeping its size and modification time, so the server still takes it for the analyzed file</summary>
    private static void Wipe(string path)
    {
        var time = File.GetLastWriteTimeUtc(path);
        File.WriteAllBytes(path, new byte[new FileInfo(path).Length]);
        File.SetLastWriteTimeUtc(path, time);
    }

    private static async Task<byte[]> BytesAsync(Stream stream)
    {
        await using (stream)
        {
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, Ct);
            return buffer.ToArray();
        }
    }

    [Fact]
    public async Task A_search_fetches_the_pages_of_a_solid_archive_in_one_pass_for_the_front_and_one_for_the_back()
    {
        using var server = Server(convertOnScan: false);
        WriteSolidSeries(server.LibraryPath);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var library = await LibraryAsync(admin, new { name = "Comics", root = server.LibraryPath, convertSolidArchives = false, importBarcodeIsbn = false });
        await DocumentTests.SettleAsync(server);
        var books = await BooksAsync(admin, library["id"]!.GetValue<string>());
        var finder = server.Services.GetRequiredService<PageReader>();
        var reader = server.Services.GetRequiredService<PageFiles>();
        var repository = server.Services.GetRequiredService<IBookRepository>();

        foreach (var name in (string[])["Solid RAR", "Solid 7z"])
        {
            var book = await finder.ResolveAsync(books[name]["id"]!.GetValue<string>(), LibraryAccess.System, Ct);
            var pages = (await repository.GetPageInfosAsync(book.Info.Id, LibraryAccess.System, Ct))!;
            Assert.Equal(4, pages.Count);
            var expected = new List<byte[]>();
            foreach (var page in pages)
            {
                expected.Add(await BytesAsync(await reader.ReadEntryAsync(book, page, Ct)));
            }

            // pages 1 and 2 are the front group, page 4 the back group; page 3 is not wanted
            await using var ahead = reader.Ahead(book, [pages[0], pages[1], pages[3]]);
            Assert.NotNull(ahead);
            Assert.Equal(expected[1], await BytesAsync((await ahead.TakeAsync(pages[1], Ct))!));
            Assert.Equal(expected[0], await BytesAsync((await ahead.TakeAsync(pages[0], Ct))!));
            Assert.Equal(1, ahead.Passes);
            // a page is handed out once; a page that was not wanted is not held: both are read the usual way
            Assert.Null(await ahead.TakeAsync(pages[0], Ct));
            Assert.Null(await ahead.TakeAsync(pages[2], Ct));
            Assert.Equal(1, ahead.Passes);
            Assert.Equal(expected[2], await BytesAsync(await reader.ReadPageAsync(book, pages[2], Ct, ahead)));
            Assert.Equal(expected[3], await BytesAsync(await reader.ReadPageAsync(book, pages[3], Ct, ahead)));
            Assert.Equal(2, ahead.Passes);
            // one page alone is not worth a holder
            Assert.Null(reader.Ahead(book, [pages[3]]));
        }

        // an archive whose pages can be opened one by one needs none
        var plain = await finder.ResolveAsync(books["Plain"]["id"]!.GetValue<string>(), LibraryAccess.System, Ct);
        Assert.Null(reader.Ahead(plain, (await repository.GetPageInfosAsync(plain.Info.Id, LibraryAccess.System, Ct))!));
    }

    [Theory]
    [InlineData(new[] { 1, 2, 3, 4 }, 4, 0)]
    [InlineData(new[] { 1, 2, 3, 13, 47, 48, 49, 50 }, 4, 4)]
    [InlineData(new[] { 1, 2, 3, 50 }, 3, 1)]
    [InlineData(new[] { 1, 3, 5 }, 1, 2)]
    [InlineData(new[] { 7 }, 1, 0)]
    [InlineData(new int[0], 0, 0)]
    public void Wanted_pages_are_split_at_their_widest_gap(int[] numbers, int front, int back)
    {
        var groups = PagesAhead.Groups([.. numbers.Select(number => new BookPageInfo(number, $"{number}.jpg", "image/jpeg", null, null, null))]);
        Assert.Equal((front, back), (groups[0].Count, groups.Length > 1 ? groups[1].Count : 0));
    }

    [Fact]
    public async Task Solid_archives_are_detected_and_converted_ahead_of_time_into_the_cache()
    {
        using var server = Server();
        WriteSolidSeries(server.LibraryPath);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var library = await LibraryAsync(admin, new { name = "Comics", root = server.LibraryPath });
        Assert.True(library["convertSolidArchives"]!.GetValue<bool>(), "solid archives are converted by default");
        var libraryId = library["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);

        var books = await BooksAsync(admin, libraryId);
        Assert.Equal(["Plain", "Solid 7z", "Solid RAR"], books.Keys.Order());
        Assert.True(books["Solid RAR"]["media"]!["solid"]!.GetValue<bool>());
        Assert.True(books["Solid 7z"]["media"]!["solid"]!.GetValue<bool>());
        Assert.False(books["Plain"]["media"]!["solid"]!.GetValue<bool>());
        var rar = books["Solid RAR"]["id"]!.GetValue<string>();
        var sevenZip = books["Solid 7z"]["id"]!.GetValue<string>();
        var plain = books["Plain"]["id"]!.GetValue<string>();

        // both solid books are in the cache (pinned), the plain CBR is not converted
        var cached = CachedCbzs(server);
        Assert.Equal(2, cached.Count);
        Assert.All(cached, name => Assert.EndsWith(".pinned.cbz", name, StringComparison.Ordinal));
        Assert.Contains(cached, name => name.StartsWith(rar + "-", StringComparison.Ordinal));
        Assert.Contains(cached, name => name.StartsWith(sevenZip + "-", StringComparison.Ordinal));
        Assert.Equal("ready", await StateAsync(admin, rar));
        Assert.Equal("ready", await StateAsync(admin, sevenZip));
        Assert.Equal("unsupported", await StateAsync(admin, plain));

        // the CBZ holds the original page images byte for byte in page order and the archive's ComicInfo.xml
        var cbzPath = Path.Combine(ConvertedFolder(server), cached.Single(name => name.StartsWith(sevenZip + "-", StringComparison.Ordinal)));
        using (var zip = ZipFile.OpenRead(cbzPath))
        {
            Assert.Equal(["0001.jpg", "0002.png", "0003.jpg", "0004.jpg", "ComicInfo.xml", "notes.txt"], zip.Entries.Select(entry => entry.FullName));
            using var comicInfo = zip.GetEntry("ComicInfo.xml")!.Open();
            using var buffer = new MemoryStream();
            comicInfo.CopyTo(buffer);
            Assert.Equal(Entries("comic_solid.cb7")["ComicInfo.xml"], buffer.ToArray());
        }

        // pages are the original bytes, and they come from the CBZ: wiping the originals (same size and time) changes nothing
        Wipe(Path.Combine(server.LibraryPath, "Solid", "Solid RAR.cbr"));
        Wipe(Path.Combine(server.LibraryPath, "Solid", "Solid 7z.cb7"));
        await AssertPagesAsync(admin, rar, "comic_solid.cbr");
        await AssertPagesAsync(admin, sevenZip, "comic_solid.cb7");
        using (var thumbnail = await admin.GetAsync($"/api/stripwolf/v1/books/{sevenZip}/pages/3/thumbnail", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, thumbnail.StatusCode);
        }
        // the CBZ download needs no waiting
        using (var download = await admin.GetAsync($"/api/stripwolf/v1/books/{rar}/file?format=cbz", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        }

        var overview = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/conversions", Ct));
        Assert.Equal(0, overview["waiting"]!.GetValue<int>());
        Assert.Empty(overview["failures"]!.AsArray());
        Assert.True(overview["pinnedBytes"]!.GetValue<long>() > 0);
    }

    [Fact]
    public async Task With_the_option_off_solid_archives_are_read_as_before_and_converted_only_on_request()
    {
        using var server = Server();
        WriteSolidSeries(server.LibraryPath);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var libraryId = (await LibraryAsync(admin, new { name = "Comics", root = server.LibraryPath, convertSolidArchives = false }))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);
        Assert.False((await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}", Ct)))["convertSolidArchives"]!.GetValue<bool>());
        Assert.Empty(CachedCbzs(server));

        // reading works from the solid archive itself (and does not queue a conversion)
        var sevenZip = (await BooksAsync(admin, libraryId))["Solid 7z"]["id"]!.GetValue<string>();
        await AssertPagesAsync(admin, sevenZip, "comic_solid.cb7");
        await DocumentTests.SettleAsync(server);
        Assert.Equal("none", await StateAsync(admin, sevenZip));
        Assert.Empty(CachedCbzs(server));

        // an explicit request converts it
        using (var start = await admin.PostAsync($"/api/stripwolf/v1/books/{sevenZip}/conversion", null, Ct))
        {
            Assert.True(start.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.OK, start.StatusCode.ToString());
        }
        await DocumentTests.SettleAsync(server);
        Assert.Equal("ready", await StateAsync(admin, sevenZip));
        Assert.Single(CachedCbzs(server));
        await AssertPagesAsync(admin, sevenZip, "comic_solid.cb7");

        // switching the option on converts the rest after the scan the change starts
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}", new { convertSolidArchives = true }, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        Assert.Equal(2, CachedCbzs(server).Count);
    }

    [Fact]
    public async Task Reading_a_solid_archive_converts_it_when_nothing_converted_it_after_the_scan()
    {
        using var server = Server(convertOnScan: false);
        WriteSolidSeries(server.LibraryPath);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var libraryId = (await LibraryAsync(admin, new { name = "Comics", root = server.LibraryPath }))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);
        Assert.Empty(CachedCbzs(server));

        var rar = (await BooksAsync(admin, libraryId))["Solid RAR"]["id"]!.GetValue<string>();
        Assert.Equal(Entries("comic_solid.cbr")["page1.jpg"], await PageAsync(admin, rar, 1));
        await DocumentTests.SettleAsync(server);
        Assert.Equal("ready", await StateAsync(admin, rar));
        Assert.Single(CachedCbzs(server));
        await AssertPagesAsync(admin, rar, "comic_solid.cbr");
    }

    [Fact]
    public async Task A_solid_archive_is_converted_into_the_write_folder_and_its_book_reads_from_the_cbz()
    {
        using var server = Server();
        WriteSolidSeries(server.LibraryPath);
        var key = await UploadServer.ClaimAndKeyAsync(server);
        using var admin = server.WithApiKey(key);
        var writePath = Path.Combine(server.Root, "extra");
        // first without solid archives, so the reader can make progress and edit metadata that must stay with the book
        var source = (await LibraryAsync(admin, new { name = "Source", root = server.LibraryPath, writePath, convertSolidArchives = false }))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);
        Assert.Empty(Directory.GetFiles(writePath, "*.cbz", SearchOption.AllDirectories));
        var original = (await BooksAsync(admin, source))["Solid 7z"]["id"]!.GetValue<string>();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{original}/read-progress", new { page = 3 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{original}/metadata", new { title = "Edited Title", titleLock = true, isbn = "9780306406157", isbnLock = true }, Ct)).StatusCode);

        // a half-written CBZ left by a killed server goes with the next pass; a young one may be a conversion in progress
        var leftovers = Directory.CreateDirectory(Path.Combine(writePath, ".stripwolf-converted", "Solid")).FullName;
        var oldLeftover = Path.Combine(leftovers, ".old" + ConversionService.WritingSuffix);
        var youngLeftover = Path.Combine(leftovers, ".young" + ConversionService.WritingSuffix);
        File.WriteAllText(oldLeftover, "half");
        File.WriteAllText(youngLeftover, "half");
        File.SetLastWriteTimeUtc(oldLeftover, DateTime.UtcNow - ConversionService.WritingLeftoverAge - TimeSpan.FromHours(1));

        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{source}", new { convertSolidArchives = true }, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);

        // each CBZ was written next to where it is stored and renamed (nothing left of it under its hidden name, nothing in DataPath's
        // temp folder, which may be on another volume)
        Assert.Equal([youngLeftover], Directory.GetFiles(writePath, "*" + ConversionService.WritingSuffix, SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(server.Services.GetRequiredService<ServerPaths>().ConversionTempPath));
        var stored = Path.Combine(writePath, ".stripwolf-converted", "Solid");
        Assert.Equal(["Solid 7z.cb7.cbz", "Solid RAR.cbr.cbz"], Directory.GetFiles(writePath, "*.cbz", SearchOption.AllDirectories).Select(Path.GetFileName).Order());
        Assert.Empty(CachedCbzs(server)); // stored in the write folder, not in the cache
        // the books stay as they were (never changed, nothing hidden), with their progress and edited metadata
        var books = await BooksAsync(admin, source);
        Assert.Equal(["Plain", "Solid 7z", "Solid RAR"], books.Keys.Order());
        var book = books["Solid 7z"];
        Assert.Equal(original, book["id"]!.GetValue<string>());
        Assert.Equal("Edited Title", book["metadata"]!["title"]!.GetValue<string>());
        Assert.Equal(3, book["readProgress"]!["page"]!.GetValue<int>());
        Assert.True(File.Exists(Path.Combine(server.LibraryPath, "Solid", "Solid 7z.cb7")));
        var state = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{original}/file-state", Ct));
        Assert.True(state["converted"]!.GetValue<bool>());
        Assert.Equal("ready", await StateAsync(admin, original));
        // the pages come from the stored CBZ: they are still served when the archive itself is unreadable
        await AssertPagesAsync(admin, original, "comic_solid.cb7");
        Wipe(Path.Combine(server.LibraryPath, "Solid", "Solid 7z.cb7"));
        await AssertPagesAsync(admin, original, "comic_solid.cb7");
        // one book, one ISBN: no duplicate of itself
        var groups = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/duplicates", Ct)))["content"]!.AsArray();
        Assert.DoesNotContain(groups, g => g!["reason"]!.GetValue<string>() == "ISBN");

        // a changed source is converted again into the same file, for the same book
        var cbzFile = Path.Combine(stored, "Solid RAR.cbr.cbz");
        var before = File.GetLastWriteTimeUtc(cbzFile);
        var sourceFile = Path.Combine(server.LibraryPath, "Solid", "Solid RAR.cbr");
        File.SetLastWriteTimeUtc(sourceFile, File.GetLastWriteTimeUtc(sourceFile).AddMinutes(1));
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{source}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        Assert.NotEqual(before, File.GetLastWriteTimeUtc(cbzFile));
        Assert.Equal(books["Solid RAR"]["id"]!.GetValue<string>(), (await BooksAsync(admin, source))["Solid RAR"]["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_failed_conversion_is_listed_with_its_reason_and_can_be_retried()
    {
        using var server = Server(convertOnScan: false);
        WriteSolidSeries(server.LibraryPath);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var libraryId = (await LibraryAsync(admin, new { name = "Comics", root = server.LibraryPath, convertSolidArchives = false }))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);
        var rar = (await BooksAsync(admin, libraryId))["Solid RAR"]["id"]!.GetValue<string>();

        // damage the compressed data in place (same size and time: the server still takes it for the analyzed file)
        var path = Path.Combine(server.LibraryPath, "Solid", "Solid RAR.cbr");
        var good = File.ReadAllBytes(path);
        var time = File.GetLastWriteTimeUtc(path);
        var bad = good.ToArray();
        for (var i = bad.Length / 2; i < bad.Length / 2 + 2000; i++)
        {
            bad[i] ^= 0x5A;
        }
        File.WriteAllBytes(path, bad);
        File.SetLastWriteTimeUtc(path, time);

        (await admin.PostAsync($"/api/stripwolf/v1/books/{rar}/conversion", null, Ct)).Dispose();
        await DocumentTests.SettleAsync(server);
        var status = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{rar}/conversion", Ct));
        Assert.Equal("failed", status["state"]!.GetValue<string>());
        Assert.False(string.IsNullOrWhiteSpace(status["error"]!.GetValue<string>()));
        Assert.Empty(CachedCbzs(server));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(server.DataPath, "cache", "tmp")));
        var failure = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/conversions", Ct)))["failures"]!.AsArray().Single()!;
        Assert.Equal((rar, "SOLID_RAR"), (failure["bookId"]!.GetValue<string>(), failure["source"]!.GetValue<string>()));
        Assert.False(string.IsNullOrWhiteSpace(failure["reason"]!.GetValue<string>()));
        // it is a failure of its library only, and waits for the admin there
        Assert.Single((await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/conversions?library_id={libraryId}", Ct)))["failures"]!.AsArray());
        Assert.Empty((await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/conversions?library_id=other", Ct)))["failures"]!.AsArray());
        var attention = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/libraries/attention", Ct));
        Assert.Equal((1, 1), (attention["all"]!["conversions"]!.GetValue<int>(), attention["libraries"]![libraryId]!["conversions"]!.GetValue<int>()));
        // the book stays as it was
        Assert.Equal("READY", (await BooksAsync(admin, libraryId))["Solid RAR"]["media"]!["status"]!.GetValue<string>());

        // repaired: "retry" converts it
        File.WriteAllBytes(path, good);
        File.SetLastWriteTimeUtc(path, time);
        using (var retry = await admin.PostAsync($"/api/stripwolf/v1/admin/conversions/{rar}", null, Ct))
        {
            Assert.True(retry.IsSuccessStatusCode, retry.StatusCode.ToString());
        }
        await DocumentTests.SettleAsync(server);
        Assert.Equal("ready", await StateAsync(admin, rar));
        Assert.Empty((await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/conversions", Ct)))["failures"]!.AsArray());
        await AssertPagesAsync(admin, rar, "comic_solid.cbr");
    }

    [Fact]
    public async Task Encrypted_archives_are_not_converted()
    {
        using var server = Server();
        File.Copy(Fixture("rar4-encrypted.rar"), Path.Combine(server.LibraryPath, "Locked RAR.cbr"));
        File.Copy(Fixture("7zip-encrypted.7z"), Path.Combine(server.LibraryPath, "Locked 7z.cb7"));
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var libraryId = (await LibraryAsync(admin, new { name = "Comics", root = server.LibraryPath }))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);

        var books = await BooksAsync(admin, libraryId);
        Assert.Equal(2, books.Count);
        foreach (var book in books.Values)
        {
            Assert.Equal("UNSUPPORTED", book["media"]!["status"]!.GetValue<string>());
            Assert.Equal("unsupported", await StateAsync(admin, book["id"]!.GetValue<string>()));
        }
        Assert.Empty(CachedCbzs(server));
    }
}
