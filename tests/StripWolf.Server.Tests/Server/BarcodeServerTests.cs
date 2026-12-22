using StripWolf.Server.Persistence.Sql;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using StripWolf.Server.Persistence;
using StripWolf.Server.Tests.Core;
using StripWolf.Server.Tests.Shared;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// The barcode scan of last pages (library option importBarcodeIsbn, docs/architecture.md "Barcodes") and the duplicates
/// (<c>GET /api/stripwolf/v1/admin/duplicates</c>), on a server of their own with generated back covers (tests/Shared/TestBarcodes.cs)
/// </summary>
public class BarcodeServerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string IsbnA = TestBarcodes.WithCheckDigit("978355171234");
    private static readonly string IsbnB = TestBarcodes.WithCheckDigit("978123456789");
    private static readonly string IsbnC = TestBarcodes.WithCheckDigit("979100000001");
    private static readonly string IsbnD = TestBarcodes.WithCheckDigit("978000000009");
    private const string UserIsbn = "9780306406157";

    private static byte[] BackCover(string? code, int seed = 1) => TestBarcodes.BackCover(code, 1000, 1500, moduleWidth: 3, seed: seed);

    /// <summary>
    /// A comic: the front cover (plain unless <paramref name="frontCover"/>), a plain page, the optional inner page 3
    /// (<paramref name="indicia"/>), an optional page 4 after a plain page 3 (<paramref name="beforeLast"/>: not a page the search
    /// reads), and the back cover last; optionally with a ComicInfo.xml GTIN
    /// </summary>
    private static void WriteComic(string path, byte[] lastPage, string? gtin = null, byte[]? beforeLast = null, int color = 0, byte[]? frontCover = null,
        byte[]? indicia = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var entries = new List<(string, byte[])>
        {
            ("01.jpg", frontCover ?? CoreTestFiles.Jpeg(400, 600, new SixLabors.ImageSharp.PixelFormats.Rgba32((byte)(40 + color), 90, 160))),
            ("02.jpg", CoreTestFiles.Jpeg(400, 600)),
        };
        if (indicia is not null)
        {
            entries.Add(("03.jpg", indicia));
        }
        else if (beforeLast is not null)
        {
            entries.Add(("03.jpg", CoreTestFiles.Jpeg(400, 600)));
        }
        if (beforeLast is not null)
        {
            entries.Add(("04.jpg", beforeLast));
        }
        entries.Add(("99.jpg", lastPage));
        if (gtin is not null)
        {
            entries.Add(("ComicInfo.xml", Encoding.UTF8.GetBytes($"<?xml version=\"1.0\"?><ComicInfo><Title>{Path.GetFileNameWithoutExtension(path)}</Title><GTIN>{gtin}</GTIN></ComicInfo>")));
        }
        CoreTestFiles.WriteZip(path, entries);
    }

    private static async Task<string> LibraryAsync(HttpClient admin, string name, string root, bool barcodes)
    {
        using var response = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name, root, importBarcodeIsbn = barcodes }, Ct);
        var library = await TestServer.JsonAsync(response);
        Assert.Equal(barcodes, library["importBarcodeIsbn"]!.GetValue<bool>());
        return library["id"]!.GetValue<string>();
    }

    private static async Task<Dictionary<string, JsonNode>> BooksAsync(HttpClient client) =>
        (await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray()
            .ToDictionary(book => book!["name"]!.GetValue<string>(), book => book!);

    private static (string Isbn, string? Source, bool Locked) Isbn(JsonNode book) =>
        (book["metadata"]!["isbn"]!.GetValue<string>(), book["metadata"]!["isbnSource"]?.GetValue<string>(), book["metadata"]!["isbnLock"]!.GetValue<bool>());

    private static async Task<JsonNode> StatsAsync(HttpClient client, string libraryId) =>
        (await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/admin/libraries/stats", Ct))).AsArray().Single(s => s!["libraryId"]!.GetValue<string>() == libraryId)!;

    private static async Task<JsonNode> DuplicatesAsync(HttpClient client, string query = "") =>
        await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/admin/duplicates" + query, Ct));

    [Fact]
    public async Task Back_cover_barcodes_fill_missing_isbns_and_duplicates_are_grouped()
    {
        using var server = new TestServer();
        var saga = Path.Combine(server.LibraryPath, "Saga");
        WriteComic(Path.Combine(saga, "Saga 1.cbz"), BackCover(IsbnA));
        WriteComic(Path.Combine(saga, "Saga 2.cbz"), BackCover(IsbnA, seed: 2), gtin: IsbnB, color: 20); // ComicInfo wins: not scanned
        WriteComic(Path.Combine(saga, "Saga 3.cbz"), BackCover(null, seed: 3), beforeLast: BackCover(IsbnA, seed: 4), color: 40); // not a page searched
        WriteComic(Path.Combine(saga, "Saga 4.cbz"), BackCover(IsbnC, seed: 5), color: 60); // ISBN locked empty by the user
        WriteComic(Path.Combine(saga, "Saga 5.cbz"), BackCover(IsbnD, seed: 6), color: 80); // ISBN edited by the user
        var copies = Path.Combine(server.OtherLibraryPath, "Copies");
        Directory.CreateDirectory(copies);
        File.Copy(Path.Combine(saga, "Saga 1.cbz"), Path.Combine(copies, "Saga 1 copy.cbz"));
        WriteComic(Path.Combine(copies, "Saga One.cbz"), BackCover(null, seed: 7), gtin: "978-3-551-71234-" + IsbnA[12], color: 100);

        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var comics = await LibraryAsync(admin, "Comics", server.LibraryPath, barcodes: false);
        var other = await LibraryAsync(admin, "Other", server.OtherLibraryPath, barcodes: false);
        await DocumentTests.SettleAsync(server);
        var books = await BooksAsync(admin);
        Assert.Equal(7, books.Count);
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{books["Saga 4"]["id"]}/metadata", new { isbnLock = true }, Ct)).EnsureSuccessStatusCode();
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{books["Saga 5"]["id"]}/metadata", new { isbn = UserIsbn }, Ct)).EnsureSuccessStatusCode();

        // the option is off: nothing was read
        books = await BooksAsync(admin);
        Assert.Equal(("", null, false), Isbn(books["Saga 1"]));
        Assert.Equal((IsbnB, "COMICINFO", false), Isbn(books["Saga 2"]));
        Assert.Equal((UserIsbn, "USER", false), Isbn(books["Saga 5"]));
        Assert.Equal(0, (await StatsAsync(admin, comics))["booksBarcodePendingCount"]!.GetValue<int>());

        // switched on: the books without an ISBN are read in the background
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{comics}", new { importBarcodeIsbn = true }, Ct)).EnsureSuccessStatusCode();
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{other}", new { importBarcodeIsbn = true }, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);

        books = await BooksAsync(admin);
        Assert.Equal((IsbnA, "BARCODE", false), Isbn(books["Saga 1"]));
        Assert.Equal((IsbnB, "COMICINFO", false), Isbn(books["Saga 2"]));
        Assert.Equal(("", null, false), Isbn(books["Saga 3"]));
        Assert.Equal(("", null, true), Isbn(books["Saga 4"]));
        Assert.Equal((UserIsbn, "USER", false), Isbn(books["Saga 5"]));
        Assert.Equal((IsbnA, "BARCODE", false), Isbn(books["Saga 1 copy"]));
        Assert.Equal((IsbnA, "COMICINFO", false), Isbn(books["Saga One"]));
        // the archives opened for the search were not kept in the readers' cache
        Assert.Equal(0, server.Services.GetRequiredService<ArchiveCache>().Count);

        // only the books without any ISBN were read, each once, only the covers and pages 2 and 3
        var repository = server.Services.GetRequiredService<IBarcodeRepository>();
        var database = server.Services.GetRequiredService<Database>();
        var rows = await database.ReadAsync(session =>
        {
            var command = session.Command("SELECT b.name, bc.result, bc.code, bc.page FROM book_barcode bc JOIN book b ON b.id = bc.book_id ORDER BY b.name");
            using var reader = command.ExecuteReader();
            var list = new List<(string, string, string?, int)>();
            while (reader.Read())
            {
                list.Add((reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetInt32(3)));
            }
            return list;
        }, Ct);
        Assert.Equal([("Saga 1", "FOUND", IsbnA, 3), ("Saga 1 copy", "FOUND", IsbnA, 3), ("Saga 3", "NONE", null, 5)], rows);
        Assert.Empty(await repository.ListPendingAsync(comics, ComicBarcodes.Version, Ct));
        // a better reader reads again what was not found, never what was
        Assert.Equal([books["Saga 3"]["id"]!.GetValue<string>()], await repository.ListPendingAsync(comics, ComicBarcodes.Version + 1, Ct));

        // the barcodes are counted with the library's last task (like its conversions, also after it ended)
        var progress = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/tasks/progress", Ct)))["scans"]!.AsArray()
            .Single(scan => scan!["libraryId"]!.GetValue<string>() == comics)!;
        Assert.NotEqual(ScanKinds.Barcodes, progress["kind"]!.GetValue<string>());
        Assert.Equal(2, progress["barcodesTotal"]!.GetValue<int>());
        Assert.Equal(2, progress["barcodesDone"]!.GetValue<int>());
        Assert.Equal(1, progress["barcodesFound"]!.GetValue<int>());

        // the library card's counts
        var stats = await StatsAsync(admin, comics);
        Assert.Equal(1, stats["booksIsbnComicInfoCount"]!.GetValue<int>());
        Assert.Equal(1, stats["booksIsbnBarcodeCount"]!.GetValue<int>());
        Assert.Equal(1, stats["booksIsbnUserCount"]!.GetValue<int>());
        Assert.Equal(2, stats["booksWithoutIsbnCount"]!.GetValue<int>());
        Assert.Equal(0, stats["booksBarcodePendingCount"]!.GetValue<int>());
        Assert.Equal(2, stats["duplicateGroupsCount"]!.GetValue<int>());

        // duplicates: the identical copy (by hash), and the three books with ISBN A (two different files)
        var duplicates = await DuplicatesAsync(admin);
        Assert.Equal(2, duplicates["totalElements"]!.GetValue<int>());
        var groups = duplicates["content"]!.AsArray();
        Assert.Equal("FILE", groups[0]!["reason"]!.GetValue<string>());
        Assert.Equal(books["Saga 1"]["fileHash"]!.GetValue<string>(), groups[0]!["key"]!.GetValue<string>());
        Assert.Equal(["Saga 1", "Saga 1 copy"], groups[0]!["books"]!.AsArray().Select(b => Path.GetFileNameWithoutExtension(b!["path"]!.GetValue<string>())).Order());
        var copy = groups[0]!["books"]!.AsArray().Single(b => b!["libraryId"]!.GetValue<string>() == other)!;
        Assert.Equal("Other", copy["libraryName"]!.GetValue<string>());
        Assert.Equal("Copies/Saga 1 copy.cbz", copy["path"]!.GetValue<string>());
        Assert.Equal("CBZ", copy["format"]!.GetValue<string>());
        Assert.Equal(3, copy["pagesCount"]!.GetValue<int>());
        Assert.Equal("ISBN", groups[1]!["reason"]!.GetValue<string>());
        Assert.Equal(IsbnA, groups[1]!["key"]!.GetValue<string>());
        Assert.Equal(3, groups[1]!["books"]!.AsArray().Count);
        Assert.Equal(1, (await DuplicatesAsync(admin, "?reason=ISBN"))["totalElements"]!.GetValue<int>());
        Assert.Equal(2, (await DuplicatesAsync(admin, $"?library_id={other}"))["totalElements"]!.GetValue<int>());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/stripwolf/v1/admin/duplicates?reason=NAME", Ct)).StatusCode);

        // the duplicates and the library totals are the admin API's: a reader gets 403
        using var narrow = server.WithApiKey(await DocumentTests.UserAsync(server, admin, "narrow@example.com", ["PAGE_STREAMING"], [other]));
        Assert.Equal(HttpStatusCode.Forbidden, (await narrow.GetAsync("/api/stripwolf/v1/admin/duplicates", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await narrow.GetAsync("/api/stripwolf/v1/admin/libraries/stats", Ct)).StatusCode);

        // search by ISBN, typed with hyphens
        var found = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books?search=978-3-551-71234-{IsbnA[12]}&unpaged=true", Ct)))["content"]!.AsArray();
        Assert.Equal(["Saga 1", "Saga 1 copy", "Saga One"], found.Select(b => b!["name"]!.GetValue<string>()).Order());
    }

    [Fact]
    public async Task The_front_cover_and_the_indicia_pages_are_searched_when_the_back_cover_has_no_barcode()
    {
        using var server = new TestServer();
        var upc = TestBarcodes.WithCheckDigit("075960604202"); // a US comic's UPC (EAN-13 with a leading 0)
        var us = Path.Combine(server.LibraryPath, "US");
        WriteComic(Path.Combine(us, "Front.cbz"), BackCover(null, seed: 1), frontCover: BackCover(upc, seed: 2));
        WriteComic(Path.Combine(us, "Indicia.cbz"), BackCover(null, seed: 3), indicia: BackCover(IsbnA, seed: 4), color: 20);
        WriteComic(Path.Combine(us, "Both.cbz"), BackCover(IsbnB, seed: 5), frontCover: BackCover(upc, seed: 6), color: 40);
        WriteComic(Path.Combine(us, "Searched before.cbz"), BackCover(IsbnC, seed: 7), color: 60);

        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var libraryId = await LibraryAsync(admin, "US", server.LibraryPath, barcodes: false);
        await DocumentTests.SettleAsync(server);
        // "Searched before": its back cover was searched without success by the reader that read only back covers; the new reader
        // reads only its front pages (the stored result says its back cover has none, so its ISBN C is not found: that proves it)
        var database = server.Services.GetRequiredService<Database>();
        await database.WriteAsync(session =>
        {
            var command = session.Command("""
                INSERT INTO book_barcode (book_id, file_size, file_last_modified, reader_version, result, code, page, scanned_date)
                SELECT id, file_size, file_last_modified, $v, 'NONE', NULL, 3, '2026-12-16T00:00:00Z' FROM book WHERE name = 'Searched before'
                """);
            command.P("$v", BarcodePages.BackCoverOnlyVersion);
            return command.ExecuteNonQuery();
        }, Ct);
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}", new { importBarcodeIsbn = true }, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);

        var books = await BooksAsync(admin);
        Assert.Equal(("", null, false), Isbn(books["Front"]));
        Assert.Equal((IsbnA, "BARCODE", false), Isbn(books["Indicia"]));
        Assert.Equal((IsbnB, "BARCODE", false), Isbn(books["Both"]));
        Assert.Equal(("", null, false), Isbn(books["Searched before"]));
        var rows = await database.ReadAsync(session =>
        {
            var command = session.Command("SELECT b.name, bc.result, bc.code, bc.page, bc.reader_version FROM book_barcode bc JOIN book b ON b.id = bc.book_id ORDER BY b.name");
            using var reader = command.ExecuteReader();
            var list = new List<(string, string, string?, int, int)>();
            while (reader.Read())
            {
                list.Add((reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetInt32(3), reader.GetInt32(4)));
            }
            return list;
        }, Ct);
        var version = ComicBarcodes.Version;
        Assert.Equal([("Both", "FOUND", IsbnB, 3, version), ("Front", "FOUND", upc, 1, version), ("Indicia", "FOUND", IsbnA, 3, version),
            ("Searched before", "NONE", null, 3, version)], rows);
        Assert.Equal(0, server.Services.GetRequiredService<ArchiveCache>().Count);
    }

    [Fact]
    public async Task The_back_cover_is_read_when_a_scanner_added_a_page_after_it()
    {
        using var server = new TestServer();
        // Robin's Cyann 1 (2026-12-22): a landscape picture after the back cover with the barcode
        WriteComic(Path.Combine(server.LibraryPath, "Cyann", "Cyann 1.cbz"), CoreTestFiles.Jpeg(960, 540), beforeLast: BackCover(IsbnA));

        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        await LibraryAsync(admin, "Cyann", server.LibraryPath, barcodes: true);
        await DocumentTests.SettleAsync(server);

        Assert.Equal((IsbnA, "BARCODE", false), Isbn((await BooksAsync(admin))["Cyann 1"]));
    }

    [Fact]
    public async Task Books_with_the_same_non_isbn_barcode_number_are_grouped()
    {
        using var server = new TestServer();
        var ean = TestBarcodes.WithCheckDigit("871234567890"); // a Dutch EAN of one album, not an ISBN
        var issn = TestBarcodes.WithCheckDigit("977123456700"); // a magazine's ISSN: the same on every issue
        var album = Path.Combine(server.LibraryPath, "Album");
        WriteComic(Path.Combine(album, "Album 1.cbz"), BackCover(null, seed: 1), gtin: ean[..4] + " " + ean[4..]);
        WriteComic(Path.Combine(album, "Album 1 scan.cbz"), BackCover(ean, seed: 2), color: 20); // found by the barcode scan
        WriteComic(Path.Combine(album, "Album 1 other.cbz"), BackCover(ean, seed: 3), gtin: ean, color: 30); // ComicInfo, not scanned
        var magazine = Path.Combine(server.LibraryPath, "Magazine");
        WriteComic(Path.Combine(magazine, "Magazine 1.cbz"), BackCover(issn, seed: 4), color: 40);
        WriteComic(Path.Combine(magazine, "Magazine 2.cbz"), BackCover(issn, seed: 5), color: 50);

        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var comics = await LibraryAsync(admin, "Comics", server.LibraryPath, barcodes: true);
        await DocumentTests.SettleAsync(server);

        // no ISBN anywhere: the barcode numbers are not ISBNs
        var books = await BooksAsync(admin);
        Assert.All(books.Values, book => Assert.Equal("", Isbn(book).Isbn));

        // one group: the album's three files; the magazine issues share their ISSN, which never groups
        var duplicates = await DuplicatesAsync(admin);
        var group = Assert.Single(duplicates["content"]!.AsArray())!;
        Assert.Equal(StripWolf.Server.Contracts.Admin.DuplicateReasons.Gtin, group["reason"]!.GetValue<string>());
        Assert.Equal(ean, group["key"]!.GetValue<string>());
        var sources = group["books"]!.AsArray().ToDictionary(b => Path.GetFileNameWithoutExtension(b!["path"]!.GetValue<string>()), b => b!["gtinSource"]!.GetValue<string>());
        Assert.Equal(new Dictionary<string, string> { ["Album 1"] = "COMICINFO", ["Album 1 scan"] = "BARCODE", ["Album 1 other"] = "COMICINFO" }, sources);
        Assert.Equal(1, (await DuplicatesAsync(admin, "?reason=GTIN"))["totalElements"]!.GetValue<int>());
        Assert.Equal(0, (await DuplicatesAsync(admin, "?reason=ISBN"))["totalElements"]!.GetValue<int>());
        Assert.Equal(1, (await StatsAsync(admin, comics))["duplicateGroupsCount"]!.GetValue<int>());

        // the choice and the cleanup list work as for the other reasons
        var kept = books["Album 1"]["id"]!.GetValue<string>();
        (await admin.PutAsJsonAsync("/api/stripwolf/v1/admin/duplicates/choice", new { reason = "GTIN", key = ean, keptBookId = kept }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(kept, (await DuplicatesAsync(admin))["content"]![0]!["keptBookId"]!.GetValue<string>());
        var cleanup = await (await admin.GetAsync("/api/stripwolf/v1/admin/duplicates/cleanup?format=txt", Ct)).Content.ReadAsStringAsync(Ct);
        Assert.Equal(["Album 1 other.cbz", "Album 1 scan.cbz"], cleanup.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => !line.StartsWith('#')).Select(line => Path.GetFileName(line.Trim())).Order());

        // a changed ComicInfo GTIN leaves the group
        File.Delete(Path.Combine(album, "Album 1 other.cbz"));
        WriteComic(Path.Combine(album, "Album 1 other.cbz"), BackCover(ean, seed: 3), gtin: TestBarcodes.WithCheckDigit("871234567891"), color: 31);
        (await admin.PostAsync($"/api/v1/libraries/{comics}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        group = Assert.Single((await DuplicatesAsync(admin))["content"]!.AsArray())!;
        Assert.Equal(["Album 1", "Album 1 scan"], group["books"]!.AsArray().Select(b => Path.GetFileNameWithoutExtension(b!["path"]!.GetValue<string>())).Order());
    }

    [Fact]
    public async Task A_rescan_keeps_the_barcode_counts_of_moved_books_and_follows_added_and_deleted_ones()
    {
        using var server = new TestServer();
        var saga = Path.Combine(server.LibraryPath, "Saga");
        WriteComic(Path.Combine(saga, "Saga 1.cbz"), BackCover(IsbnA));
        WriteComic(Path.Combine(saga, "Saga 2.cbz"), BackCover(null, seed: 2), color: 20);
        WriteComic(Path.Combine(saga, "Saga 3.cbz"), BackCover(IsbnB, seed: 3), color: 40);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var libraryId = await LibraryAsync(admin, "Comics", server.LibraryPath, barcodes: true);
        await DocumentTests.SettleAsync(server);

        async Task<(int Total, int Done, int Found)> CountsAsync()
        {
            var scan = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/tasks/progress", Ct)))["scans"]!.AsArray()
                .Single(scan => scan!["libraryId"]!.GetValue<string>() == libraryId)!;
            return (scan["barcodesTotal"]!.GetValue<int>(), scan["barcodesDone"]!.GetValue<int>(), scan["barcodesFound"]!.GetValue<int>());
        }
        Assert.Equal((3, 3, 2), await CountsAsync());
        var before = await BooksAsync(admin);

        // moved into another series folder and renamed: the same books, nothing is read again, the counts stay
        var moved = Path.Combine(server.LibraryPath, "Saga (c)");
        Directory.Move(saga, moved);
        File.Move(Path.Combine(moved, "Saga 2.cbz"), Path.Combine(moved, "Saga 02.cbz"));
        var scanned = await RowsAsync();
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        var books = await BooksAsync(admin);
        Assert.Equal(before["Saga 2"]["id"]!.GetValue<string>(), books["Saga 02"]["id"]!.GetValue<string>());
        Assert.Equal((IsbnA, "BARCODE", false), Isbn(books["Saga 1"]));
        Assert.Equal(scanned, await RowsAsync());
        Assert.Equal((3, 3, 2), await CountsAsync());

        // one deleted, one added: the deleted one leaves the counts, the added one is read and joins them
        File.Delete(Path.Combine(moved, "Saga 3.cbz"));
        WriteComic(Path.Combine(moved, "Saga 4.cbz"), BackCover(IsbnC, seed: 4), color: 60);
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        Assert.Equal((IsbnC, "BARCODE", false), Isbn((await BooksAsync(admin))["Saga 4"]));
        Assert.Equal((3, 3, 2), await CountsAsync());

        // only deleted: nothing to read, still counted again
        File.Delete(Path.Combine(moved, "Saga 4.cbz"));
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        Assert.Equal((2, 2, 1), await CountsAsync());

        async Task<List<(string, string)>> RowsAsync() => await server.Services.GetRequiredService<Database>().ReadAsync(session =>
        {
            var command = session.Command("SELECT book_id, scanned_date FROM book_barcode ORDER BY book_id");
            using var reader = command.ExecuteReader();
            var list = new List<(string, string)>();
            while (reader.Read())
            {
                list.Add((reader.GetString(0), reader.GetString(1)));
            }
            return list;
        }, Ct);
    }

    [Fact]
    public async Task Reading_barcodes_resumes_after_a_cancel_and_gives_way_to_other_tasks()
    {
        using var server = new TestServer();
        for (var i = 1; i <= 3; i++)
        {
            WriteComic(Path.Combine(server.LibraryPath, "Run", $"Run {i}.cbz"), BackCover(TestBarcodes.WithCheckDigit($"97812345000{i}"), seed: i), color: i * 10);
        }
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var libraryId = await LibraryAsync(admin, "Run", server.LibraryPath, barcodes: false);
        await DocumentTests.SettleAsync(server);
        // switched on without queuing the task: the test runs it
        await server.Services.GetRequiredService<ILibraryRepository>().UpdateAsync(libraryId, new StripWolf.Server.Domain.LibraryUpdate { ImportBarcodeIsbn = true }, Ct);
        var repository = server.Services.GetRequiredService<IBarcodeRepository>();
        Assert.Equal(3, (await repository.ListPendingAsync(libraryId, ComicBarcodes.Version, Ct)).Count);

        // another task waits: the run gives way at once and queues itself again
        var queue = new TaskQueue(NullLogger<TaskQueue>.Instance);
        queue.Enqueue(new ScanLibraryTask("other"));
        var yielding = ActivatorUtilities.CreateInstance<BarcodeService>(server.Services, queue,
            ActivatorUtilities.CreateInstance<StripWolf.Server.Application.Identification.BookSearchRunner>(server.Services, queue));
        await yielding.RunAsync(libraryId, Ct);
        Assert.Equal(3, (await repository.ListPendingAsync(libraryId, ComicBarcodes.Version, Ct)).Count);
        Assert.Equal(1, queue.CountByType().GetValueOrDefault("ReadBarcodes"));
        Assert.Equal(1, queue.CountByType().GetValueOrDefault("ScanLibrary"));

        // cancelled after the first book: that book keeps its result, the others are read by the next run
        var service = server.Services.GetRequiredService<BarcodeService>();
        var tracker = server.Services.GetRequiredService<ScanProgressTracker>();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        void OnChanged()
        {
            if (tracker.Find(libraryId)?.Snapshot().BarcodesDone >= 1)
            {
                cancel.Cancel();
            }
        }
        tracker.Changed += OnChanged;
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RunAsync(libraryId, cancel.Token));
        }
        finally
        {
            tracker.Changed -= OnChanged;
        }
        var left = (await repository.ListPendingAsync(libraryId, ComicBarcodes.Version, Ct)).Count;
        Assert.InRange(left, 1, 2);

        await service.RunAsync(libraryId, Ct);
        Assert.Empty(await repository.ListPendingAsync(libraryId, ComicBarcodes.Version, Ct));
        var books = await BooksAsync(admin);
        for (var i = 1; i <= 3; i++)
        {
            Assert.Equal((TestBarcodes.WithCheckDigit($"97812345000{i}"), "BARCODE", false), Isbn(books[$"Run {i}"]));
        }
    }

    /// <summary>Waits for the library's identification test to end and returns it</summary>
    internal static async Task<JsonNode> IdentificationTestAsync(HttpClient admin, string libraryId)
    {
        for (var i = 0; i < 600; i++)
        {
            var test = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/identification-test", Ct));
            if (test["state"]!.GetValue<string>() is not ("QUEUED" or "RUNNING"))
            {
                return test;
            }
            await Task.Delay(100, Ct);
        }
        throw new TimeoutException("The identification test did not end");
    }

    [Fact]
    public async Task An_identification_test_measures_every_speed_and_stores_nothing()
    {
        using var server = new TestServer();
        for (var i = 1; i <= 7; i++)
        {
            // every second book has a barcode on its back cover
            WriteComic(Path.Combine(server.LibraryPath, "Run", $"Run {i}.cbz"), BackCover(i % 2 == 0 ? TestBarcodes.WithCheckDigit($"97812345000{i}") : null, seed: i), color: i * 10);
        }
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var libraryId = await LibraryAsync(admin, "Run", server.LibraryPath, barcodes: false);
        await DocumentTests.SettleAsync(server);
        var url = $"/api/stripwolf/v1/admin/libraries/{libraryId}/identification-test";

        // none yet; admins only; the sample size has limits
        Assert.Equal(HttpStatusCode.NoContent, (await admin.GetAsync(url, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/stripwolf/v1/admin/libraries/nothing/identification-test", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync(url, Ct)).StatusCode);
        using (var anonymous = server.Anonymous())
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync(url, null, Ct)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(url, new { sampleSize = 4 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync(url, new { sampleSize = 501 }, Ct)).StatusCode);

        using var started = await admin.PostAsJsonAsync(url, new { sampleSize = 6 }, Ct);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        Assert.Equal(("QUIET", false), ((await TestServer.JsonAsync(started))["currentSpeed"]!.GetValue<string>(), (await TestServer.JsonAsync(await admin.GetAsync(url, Ct)))["currentReadAhead"]!.GetValue<bool>()));
        var test = await IdentificationTestAsync(admin, libraryId);
        Assert.Equal(("DONE", 6, 6, false, OperatingSystem.IsLinux()), (test["state"]!.GetValue<string>(), test["sampleSize"]!.GetValue<int>(),
            test["sampleBooks"]!.GetValue<int>(), test["ocr"]!.GetValue<bool>(), test["readAheadSupported"]!.GetValue<bool>()));

        // one run per speed that differs on this machine, slowest first, and one with read-ahead where it can be measured
        var levels = StripWolf.Server.Application.Identification.IdentificationTestPlan.Levels(Environment.ProcessorCount);
        var runs = test["runs"]!.AsArray();
        Assert.Equal(levels.Count + (OperatingSystem.IsLinux() ? 1 : 0), runs.Count);
        for (var i = 0; i < levels.Count; i++)
        {
            Assert.Equal((levels[i].Speed, levels[i].Workers, 0, false, 6), (runs[i]!["speed"]!.GetValue<string>(), runs[i]!["workers"]!.GetValue<int>(),
                runs[i]!["ocrWorkers"]!.GetValue<int>(), runs[i]!["readAhead"]!.GetValue<bool>(), runs[i]!["books"]!.GetValue<int>()));
        }
        foreach (var run in runs)
        {
            // the sample is every n-th of the 7 books by path, so 3 of its 6 have a barcode: found in every run alike
            Assert.Equal(3, run!["found"]!.GetValue<int>());
            Assert.True(run["barcodeSeconds"]!.GetValue<double>() > 0);
            Assert.True(run["booksPerMinute"]!.GetValue<double>() > 0);
            Assert.True(run["peakMemoryBytes"]!.GetValue<long>() > 0);
            Assert.Equal(0, run["ocrSeconds"]!.GetValue<double>());
        }
        if (OperatingSystem.IsLinux())
        {
            Assert.True(runs[^1]!["readAhead"]!.GetValue<bool>());
        }
        Assert.Contains(test["recommendedSpeed"]!.GetValue<string>(), levels.Select(level => level.Speed));
        Assert.NotNull(test["recommendedReadAhead"]);

        // nothing stored: no book was searched as far as the library knows, no book got an ISBN, and the setting is what it was
        var repository = server.Services.GetRequiredService<IBarcodeRepository>();
        Assert.Equal(0, (await repository.CountAsync(libraryId, ComicBarcodes.Version, Ct)).Done);
        Assert.All((await BooksAsync(admin)).Values, book => Assert.Equal("", Isbn(book).Isbn));
        Assert.Equal("QUIET", server.Services.GetRequiredService<StripWolfOptions>().IdentificationSpeed);
        Assert.Equal(1,
            server.Services.GetRequiredService<StripWolf.Server.Application.Identification.IdentificationWorkers>().Books);

        // a second test replaces the first; a queued or running one can be cancelled
        using var again = await admin.PostAsync(url, null, Ct);
        Assert.Equal(HttpStatusCode.Accepted, again.StatusCode);
        Assert.NotEqual(test["id"]!.GetValue<string>(), (await TestServer.JsonAsync(again))["id"]!.GetValue<string>());
        var cancelled = await admin.DeleteAsync(url, Ct);
        Assert.Contains(cancelled.StatusCode, new[] { HttpStatusCode.NoContent, HttpStatusCode.NotFound });
        Assert.Contains((await IdentificationTestAsync(admin, libraryId))["state"]!.GetValue<string>(), new[] { "CANCELLED", "DONE" });
    }

    [Fact]
    public async Task Barcodes_are_read_after_the_conversions_and_from_pdfs_too()
    {
        using var server = new TestServer();
        server.Settings["StripWolf:ConvertOnScan"] = "true";
        server.Settings["StripWolf:PdfRenderLongEdge"] = "1000";
        var saga = Path.Combine(server.LibraryPath, "Docs");
        Directory.CreateDirectory(saga);
        File.WriteAllBytes(Path.Combine(saga, "Album.pdf"), TestPdf.Images(
            [(CoreTestFiles.Jpeg(600, 900), 600, 900), (CoreTestFiles.Jpeg(600, 900, new SixLabors.ImageSharp.PixelFormats.Rgba32(20, 200, 40)), 600, 900), (BackCover(IsbnA), 1000, 1500)]));
        WriteComic(Path.Combine(saga, "Comic.cbz"), BackCover(IsbnB, seed: 9));

        // conversions and barcode reads seen at the same time would be a failure
        var conversions = server.Services.GetRequiredService<ConversionService>();
        var tracker = server.Services.GetRequiredService<ScanProgressTracker>();
        var overlaps = 0;
        var lastDone = 0;
        void OnChanged()
        {
            foreach (var progress in tracker.List())
            {
                var done = progress.Snapshot().BarcodesDone;
                if (done > Volatile.Read(ref lastDone))
                {
                    Volatile.Write(ref lastDone, done);
                    if (conversions.QueueCounts() is not (0, false))
                    {
                        Interlocked.Increment(ref overlaps);
                    }
                }
            }
        }
        tracker.Changed += OnChanged;
        try
        {
            using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
            // the option's default, as Komga's: on
            using (var response = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Docs", root = server.LibraryPath }, Ct))
            {
                Assert.True((await TestServer.JsonAsync(response))["importBarcodeIsbn"]!.GetValue<bool>());
            }
            await DocumentTests.SettleAsync(server);

            var books = await BooksAsync(admin);
            Assert.Equal((IsbnA, "BARCODE", false), Isbn(books["Album"]));
            Assert.Equal((IsbnB, "BARCODE", false), Isbn(books["Comic"]));
            Assert.Equal(0, overlaps);
            Assert.Equal(2, lastDone);
        }
        finally
        {
            tracker.Changed -= OnChanged;
        }
    }
}
