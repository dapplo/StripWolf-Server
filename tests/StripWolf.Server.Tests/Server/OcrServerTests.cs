using StripWolf.Server.Persistence.Sql;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using StripWolf.Server.Application.Identification;
using StripWolf.Server.Persistence;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// The OCR search of imprint pages (library option importOcrIsbn, docs/ocr.md) on a server of its own, with the generated imprint
/// page of Core/Fixtures/imprint.jpg
/// </summary>
public class OcrServerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Isbn = "9783161484100";

    private static byte[] Imprint() => File.ReadAllBytes(OcrTests.ImprintFixture());

    /// <summary>A page with panels (grey shapes in frames), JPEG</summary>
    private static byte[] PanelPage()
    {
        var panels = OcrTests.Panels(800, 1120);
        using var image = Image.LoadPixelData<L8>(panels.Pixels, panels.Width, panels.Height);
        using var stream = new MemoryStream();
        image.SaveAsJpeg(stream);
        return stream.ToArray();
    }

    /// <summary>
    /// A dark blue front cover with a low strip of bars: no barcode can be read or located on it, but there may be one
    /// (<see cref="BarcodeBox.MayShow"/>), so the OCR reads the cover
    /// </summary>
    private static byte[] FrontCover()
    {
        using var image = Image.Load<Rgb24>(CoreTestFiles.Jpeg(800, 1120, new Rgba32(40, 90, 160)));
        for (var y = 960; y < 992; y++)
        {
            for (var x = 64; x < 256; x++)
            {
                image[x, y] = x % 8 < 4 ? new Rgb24(20, 20, 20) : new Rgb24(230, 230, 230);
            }
        }
        using var stream = new MemoryStream();
        image.SaveAsJpeg(stream);
        return stream.ToArray();
    }

    /// <summary>A comic: cover, panels, the given inner pages, more panels, back cover</summary>
    private static void WriteComic(string path, params byte[][] inner)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var entries = new List<(string, byte[])>
        {
            ("01.jpg", FrontCover()),
            ("02.jpg", PanelPage()),
        };
        for (var i = 0; i < inner.Length; i++)
        {
            entries.Add(($"{3 + i:00}.jpg", inner[i]));
        }
        entries.Add(("80.jpg", PanelPage()));
        entries.Add(("99.jpg", CoreTestFiles.Jpeg(800, 1120, new Rgba32(160, 90, 40))));
        CoreTestFiles.WriteZip(path, entries);
    }

    private static async Task<Dictionary<string, JsonNode>> BooksAsync(HttpClient client) =>
        (await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray()
            .ToDictionary(book => book!["name"]!.GetValue<string>(), book => book!);

    private static (string Isbn, string? Source) IsbnOf(JsonNode book) =>
        (book["metadata"]!["isbn"]!.GetValue<string>(), book["metadata"]!["isbnSource"]?.GetValue<string>());

    [Fact]
    public async Task Imprint_pages_fill_missing_isbns_after_the_barcode_search()
    {
        using var server = new TestServer();
        var harbor = Path.Combine(server.LibraryPath, "Harbor");
        WriteComic(Path.Combine(harbor, "Harbor 1.cbz"), PanelPage(), Imprint());
        WriteComic(Path.Combine(harbor, "Harbor 2.cbz"), PanelPage());

        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var capabilities = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/capabilities", Ct));
        Assert.Contains(StripWolfFeatures.OcrIsbn, capabilities["features"]!.AsArray().Select(feature => feature!.GetValue<string>()));
        using var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct);
        var library = await TestServer.JsonAsync(created);
        // off by default: it costs processor time
        Assert.False(library["importOcrIsbn"]!.GetValue<bool>());
        var libraryId = library["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);
        var books = await BooksAsync(admin);
        Assert.Equal(("", null), IsbnOf(books["Harbor 1"]));

        // switched on: after the barcode search (on by default), the imprint pages are read in the background
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}", new { importOcrIsbn = true }, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);

        books = await BooksAsync(admin);
        Assert.Equal((Isbn, "OCR"), IsbnOf(books["Harbor 1"]));
        Assert.Equal(("", null), IsbnOf(books["Harbor 2"]));
        var ocr = server.Services.GetRequiredService<IOcrRepository>();
        var first = await ocr.GetAsync(books["Harbor 1"]["id"]!.GetValue<string>(), Ct);
        Assert.NotNull(first);
        Assert.Equal((OcrResults.Found, Isbn, 4, "ISBN: 978-3-16-148410-0", 1), (first.Result, first.Isbn, first.Page, first.Line, first.Pages));
        var second = await ocr.GetAsync(books["Harbor 2"]["id"]!.GetValue<string>(), Ct);
        Assert.Equal(OcrResults.NoTextPage, second?.Result);
        Assert.Empty(await PendingAsync(ocr, libraryId));
        // the archives opened for the search were not kept in the readers' cache
        Assert.Equal(0, server.Services.GetRequiredService<ArchiveCache>().Count);

        var stats = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/libraries/stats", Ct))).AsArray()
            .Single(s => s!["libraryId"]!.GetValue<string>() == libraryId)!;
        Assert.Equal(1, stats["booksIsbnOcrCount"]!.GetValue<int>());
        Assert.Equal(0, stats["booksIsbnUserCount"]!.GetValue<int>());
        Assert.Equal(0, stats["booksOcrPendingCount"]!.GetValue<int>());
        // where it was found, for the page order (fixed until enough finds)
        var order = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/ocr/page-order", Ct))).AsArray()
            .Single(o => o!["libraryId"]!.GetValue<string>() == libraryId)!;
        Assert.Equal(1, order["finds"]!.GetValue<int>());
        Assert.False(order["learned"]!.GetValue<bool>());
        Assert.Equal(("FRONT", 4, 1), (order["slots"]![0]!["side"]!.GetValue<string>(), order["slots"]![0]!["offset"]!.GetValue<int>(),
            order["slots"]![0]!["count"]!.GetValue<int>()));
        // what the searches cost, per result: every searched book is in exactly one row, a find read at least one text page
        var times = order["times"]!.AsArray();
        var foundTimes = times.Single(time => time!["result"]!.GetValue<string>() == "FOUND")!;
        Assert.Equal(1, foundTimes["books"]!.GetValue<int>());
        Assert.InRange(foundTimes["textPages"]!.GetValue<int>(), 1, 3);
        Assert.True(foundTimes["seconds"]!.GetValue<double>() > 0);
        Assert.Equal((await ocr.CountAsync(libraryId, ImprintPages.Version, ComicBarcodes.Version, Ct)).Done, times.Sum(time => time!["books"]!.GetValue<int>()));
        var search = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/books/list?unpaged=true",
            JsonNode.Parse("""{"condition":{"isbnSource":{"operator":"is","value":"OCR"}}}"""), Ct));
        Assert.Equal(["Harbor 1"], search["content"]!.AsArray().Select(book => book!["name"]!.GetValue<string>()));

        // an unchanged book is not read again
        server.Services.GetRequiredService<TaskQueue>().Enqueue(new ReadIsbnTextTask(libraryId));
        await server.WaitForIdleAsync();
        Assert.Equal(second!.ScannedDate, (await ocr.GetAsync(books["Harbor 2"]["id"]!.GetValue<string>(), Ct))!.ScannedDate);
    }

    [Fact]
    public async Task Books_in_the_write_folder_are_read_too()
    {
        // uploads and converted CBZs sit in the library's write folder, beside its root (Robin's NAS: /comics/... and /library/...)
        using var server = new TestServer();
        var writePath = Path.Combine(server.Root, "written");
        WriteComic(Path.Combine(server.LibraryPath, "Harbor", "Harbor 1.cbz"), PanelPage());
        WriteComic(Path.Combine(writePath, "Harbor", "Harbor 2.cbz"), PanelPage(), Imprint());

        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Comics", root = server.LibraryPath, writePath, convertToCbz = false, importOcrIsbn = true }, Ct);
        var libraryId = (await TestServer.JsonAsync(created))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);

        var books = await BooksAsync(admin);
        Assert.Equal((Isbn, "OCR"), IsbnOf(books["Harbor 2"]));
        var ocr = server.Services.GetRequiredService<IOcrRepository>();
        Assert.Equal(OcrResults.NoTextPage, (await ocr.GetAsync(books["Harbor 1"]["id"]!.GetValue<string>(), Ct))?.Result);
        // nothing is left "still to read" on the library card
        Assert.Empty(await PendingAsync(ocr, libraryId));
        var stats = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/libraries/stats", Ct))).AsArray()
            .Single(s => s!["libraryId"]!.GetValue<string>() == libraryId)!;
        Assert.Equal(0, stats["booksOcrPendingCount"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_barcode_that_cannot_be_read_is_read_as_text_from_close_up()
    {
        using var server = new TestServer();
        // Robin's Echo 03 (2026-12-22): the bars of the front cover's UPC are broken in the scan, its digits are not
        var cover = OcrTests.OnPage("broken-upc.png", 1280, 2006, 8, 1524);
        using var image = Image.LoadPixelData<L8>(cover.Pixels, cover.Width, cover.Height);
        using var page = new MemoryStream();
        image.SaveAsJpeg(page, new SixLabors.ImageSharp.Formats.Jpeg.JpegEncoder { Quality = 92 });
        var folder = Path.Combine(server.LibraryPath, "Echo");
        Directory.CreateDirectory(folder);
        CoreTestFiles.WriteZip(Path.Combine(folder, "Echo 03.cbz"), [("01.jpg", page.ToArray()), ("02.jpg", PanelPage()), ("03.jpg", PanelPage()), ("04.jpg", PanelPage())]);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Comics", root = server.LibraryPath, importBarcodeIsbn = true, importOcrIsbn = true }, Ct);
        var libraryId = (await TestServer.JsonAsync(created))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);

        var bookId = (await BooksAsync(admin))["Echo 03"]["id"]!.GetValue<string>();
        var file = await FileStateAsync(server, bookId);
        var barcodes = server.Services.GetRequiredService<IBarcodeRepository>();
        Assert.Null(await barcodes.GetFoundAsync(bookId, Ct));
        Assert.Equal(1, await barcodes.GetUnreadPageAsync(bookId, file.Size, file.Modified, Ct));
        var ocr = server.Services.GetRequiredService<IOcrRepository>();
        var state = await ocr.GetAsync(bookId, Ct);
        Assert.Equal(("0893171002030", 1), (state!.Code, state.CodePage));

        // a barcode once read stays when a later search of the same file finds none
        var version = ComicBarcodes.Version;
        await barcodes.SaveAsync(bookId, file.Size, file.Modified, version - 1, BarcodeResults.Found, "0893171002030", 1, null, cancellationToken: Ct);
        // a UPC without the add-on that names the issue, by the reader that often missed it: read once more
        Assert.Equal([bookId], await barcodes.ListPendingAsync(libraryId, version, Ct));
        await barcodes.SaveAsync(bookId, file.Size, file.Modified, version, BarcodeResults.None, null, 4, null, cancellationToken: Ct);
        Assert.Equal(("0893171002030", 1), await barcodes.GetFoundAsync(bookId, Ct));
        Assert.Empty(await barcodes.ListPendingAsync(libraryId, version, Ct));
    }

    [Fact]
    public async Task Books_are_read_only_after_their_barcode_search()
    {
        using var server = new TestServer();
        WriteComic(Path.Combine(server.LibraryPath, "Harbor", "Harbor 1.cbz"), Imprint());
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Comics", root = server.LibraryPath, importBarcodeIsbn = true, importOcrIsbn = true }, Ct);
        var libraryId = (await TestServer.JsonAsync(created))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);
        var ocr = server.Services.GetRequiredService<IOcrRepository>();
        Assert.Empty(await PendingAsync(ocr, libraryId));

        // a book whose barcode search is not done (stored for another file state) waits for it
        var database = server.Services.GetRequiredService<Database>();
        var bookId = (await BooksAsync(admin))["Harbor 1"]["id"]!.GetValue<string>();
        await database.WriteAsync(session =>
        {
            session.Command("DELETE FROM book_ocr").ExecuteNonQuery();
            session.Command("UPDATE book_metadata SET isbn = '', isbn_source = ''").ExecuteNonQuery();
            return session.Command("UPDATE book_barcode SET file_size = file_size + 1").ExecuteNonQuery();
        }, Ct);
        Assert.Empty(await PendingAsync(ocr, libraryId));
        // nor one searched without success by an older barcode reader: the barcode retry comes first
        await database.WriteAsync(session => session.Command(
            "UPDATE book_barcode SET file_size = file_size - 1, result = 'NONE', reader_version = reader_version - 1").ExecuteNonQuery(), Ct);
        Assert.Empty(await PendingAsync(ocr, libraryId));
        var barcodes = server.Services.GetRequiredService<IBarcodeRepository>();
        Assert.Equal([bookId], await barcodes.ListPendingAsync(libraryId, ComicBarcodes.Version, Ct));
        await database.WriteAsync(session => session.Command("UPDATE book_barcode SET reader_version = reader_version + 1").ExecuteNonQuery(), Ct);
        Assert.Empty(await barcodes.ListPendingAsync(libraryId, ComicBarcodes.Version, Ct));
        Assert.Equal([bookId], await PendingAsync(ocr, libraryId));
        await database.WriteAsync(session => session.Command(
            "UPDATE media_page SET width = 1920, height = 1080 WHERE number = (SELECT MAX(number) FROM media_page)").ExecuteNonQuery(), Ct);
        // an OCR search by an earlier version stays good only for a book that ends with its back cover
        await database.WriteAsync(session => session.Command($"""
            INSERT INTO book_ocr (book_id, file_size, file_last_modified, reader_version, result, pages, seconds, scanned_date)
            SELECT id, file_size, file_last_modified, {ImprintPages.AddedPagesVersion - 1}, 'NONE', 1, 1, '2026-12-18T00:00:00Z' FROM book WHERE id = '{bookId}'
            """).ExecuteNonQuery(), Ct);
        Assert.Equal([bookId], await PendingAsync(ocr, libraryId));
        await database.WriteAsync(session => session.Command("UPDATE media_page SET width = 800, height = 1120").ExecuteNonQuery(), Ct);
        Assert.Empty(await PendingAsync(ocr, libraryId));
        // and only when the barcode search saw no barcode it could not read
        await database.WriteAsync(session => session.Command("UPDATE book_barcode SET unread_page = 1").ExecuteNonQuery(), Ct);
        Assert.Equal([bookId], await PendingAsync(ocr, libraryId));
        await database.WriteAsync(session => session.Command("UPDATE book_barcode SET unread_page = NULL").ExecuteNonQuery(), Ct);
        Assert.Equal((1, 0), Counts(await ocr.CountAsync(libraryId, ImprintPages.Version, ComicBarcodes.Version, Ct)));
        await database.WriteAsync(session => session.Command("DELETE FROM book_ocr").ExecuteNonQuery(), Ct);
        Assert.Equal([bookId], await PendingAsync(ocr, libraryId));
        Assert.Equal((0, 1), Counts(await ocr.CountAsync(libraryId, ImprintPages.Version, ComicBarcodes.Version, Ct)));

        // a book with a UPC from its barcode is a US issue without an ISBN: skipped, and not counted at all
        await database.WriteAsync(session => session.Command(
            $"INSERT INTO book_gtin (book_id, source, gtin) VALUES ('{bookId}', 'BARCODE', '0759606042029+00111')").ExecuteNonQuery(), Ct);
        Assert.Empty(await PendingAsync(ocr, libraryId));
        Assert.Empty(await ocr.CountPendingAsync(ImprintPages.Version, ComicBarcodes.Version, Ct));
        Assert.Equal((0, 0), Counts(await ocr.CountAsync(libraryId, ImprintPages.Version, ComicBarcodes.Version, Ct)));
        // so is one a German kiosk issue's press code with its issue add-on names ("4192225109951 10"): its barcode identifies it
        await database.WriteAsync(session => session.Command("UPDATE book_gtin SET gtin = '4192225109951+10'").ExecuteNonQuery(), Ct);
        Assert.Empty(await PendingAsync(ocr, libraryId));
        Assert.Equal((0, 0), Counts(await ocr.CountAsync(libraryId, ImprintPages.Version, ComicBarcodes.Version, Ct)));
        // without a code that names it (a press code without its add-on is not kept in book_gtin) the book is read
        await database.WriteAsync(session => session.Command("DELETE FROM book_gtin").ExecuteNonQuery(), Ct);
        Assert.Equal([bookId], await PendingAsync(ocr, libraryId));
        await database.WriteAsync(session => session.Command(
            $"INSERT INTO book_gtin (book_id, source, gtin) VALUES ('{bookId}', 'BARCODE', '0759606042029+00111')").ExecuteNonQuery(), Ct);

        // a UPC the OCR read itself counts as found: a newer reader does not read the book again, it stays searched
        await database.WriteAsync(session =>
        {
            session.Command("UPDATE book_gtin SET source = 'OCR', gtin = '0759606042029+00111'").ExecuteNonQuery();
            return session.Command($"""
                INSERT INTO book_ocr (book_id, file_size, file_last_modified, reader_version, result, pages, seconds, scanned_date, code, code_page)
                SELECT id, file_size, file_last_modified, {ImprintPages.Version - 1}, 'NO_TEXT_PAGE', 1, 1, '2026-12-18T00:00:00Z', '0759606042029 00111', 1
                FROM book WHERE id = '{bookId}'
                """).ExecuteNonQuery();
        }, Ct);
        Assert.Empty(await PendingAsync(ocr, libraryId));
        Assert.Equal((1, 0), Counts(await ocr.CountAsync(libraryId, ImprintPages.Version, ComicBarcodes.Version, Ct)));
        // but its file changed: read again (the UPC may be gone)
        await database.WriteAsync(session => session.Command("UPDATE book_ocr SET file_size = file_size + 1").ExecuteNonQuery(), Ct);
        Assert.Equal([bookId], await PendingAsync(ocr, libraryId));
        Assert.Equal((0, 1), Counts(await ocr.CountAsync(libraryId, ImprintPages.Version, ComicBarcodes.Version, Ct)));
    }

    [Fact]
    public async Task The_book_page_shows_a_books_search_and_reads_it_again()
    {
        using var server = new TestServer();
        var harbor = Path.Combine(server.LibraryPath, "Harbor");
        WriteComic(Path.Combine(harbor, "Harbor 1.cbz"), PanelPage(), Imprint());
        WriteComic(Path.Combine(harbor, "Harbor 2.cbz"), PanelPage());
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Comics", root = server.LibraryPath, importOcrIsbn = true }, Ct);
        var libraryId = (await TestServer.JsonAsync(created))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);
        var books = await BooksAsync(admin);
        string found = books["Harbor 1"]["id"]!.GetValue<string>(), none = books["Harbor 2"]["id"]!.GetValue<string>();

        // the find: where, and the pages read (the likely ones first, the search stops at the ISBN)
        var first = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/books/{found}/ocr", Ct));
        Assert.Equal(("FOUND", Isbn, 4, true, ImprintPages.Version), (first["result"]!.GetValue<string>(), first["isbn"]!.GetValue<string>(),
            first["page"]!.GetValue<int>(), first["current"]!.GetValue<bool>(), first["readerVersion"]!.GetValue<int>()));
        Assert.Equal([4], first["readPages"]!.AsArray().Select(page => page!.GetValue<int>()));
        Assert.Empty(first["failedPages"]!.AsArray());
        // its ISBN came from the OCR: a search would not replace it, so it is not read again
        Assert.False(first["canReadAgain"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync($"/api/stripwolf/v1/admin/books/{found}/ocr", null, Ct)).StatusCode);

        // no text page: only the back cover (and the front cover, for a barcode number) were read
        var second = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/books/{none}/ocr", Ct));
        Assert.Equal("NO_TEXT_PAGE", second["result"]!.GetValue<string>());
        Assert.Contains(5, second["readPages"]!.AsArray().Select(page => page!.GetValue<int>()));
        Assert.True(second["canReadAgain"]!.GetValue<bool>());
        var scanned = second["scannedDate"]!.GetValue<DateTime>();

        // read again: forgotten, queued and read once more
        using (var again = await admin.PostAsync($"/api/stripwolf/v1/admin/books/{none}/ocr", null, Ct))
        {
            Assert.Equal(HttpStatusCode.Accepted, again.StatusCode);
        }
        // read at once, on the quick lane: the book page shows it waiting or being read (or already done), never an empty row
        using (var reading = await admin.GetAsync($"/api/stripwolf/v1/admin/books/{none}/ocr", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, reading.StatusCode);
            var state = await TestServer.JsonAsync(reading);
            Assert.True(state["reading"]?.GetValue<string>() is "QUEUED" or "RUNNING" || state["result"] is not null);
        }
        await DocumentTests.SettleAsync(server);
        var reread = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/books/{none}/ocr", Ct));
        Assert.Equal("NO_TEXT_PAGE", reread["result"]!.GetValue<string>());
        Assert.True(reread["scannedDate"]!.GetValue<DateTime>() >= scanned);
        Assert.Null(reread["reading"]);
        Assert.Empty(await PendingAsync(server.Services.GetRequiredService<IOcrRepository>(), libraryId));

        // a forgotten search (an older server's "Read again" only queued the library's search): the row still offers to read it
        await server.Services.GetRequiredService<IOcrRepository>().ForgetAsync(none, Ct);
        var forgotten = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/books/{none}/ocr", Ct));
        Assert.Null(forgotten["result"]);
        Assert.Null(forgotten["reading"]);
        Assert.True(forgotten["canReadAgain"]!.GetValue<bool>());
        (await admin.PostAsync($"/api/stripwolf/v1/admin/books/{none}/ocr", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        Assert.Equal("NO_TEXT_PAGE", (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/books/{none}/ocr", Ct)))["result"]!.GetValue<string>());

        // an older search of a book without an ISBN is not current: it is read again by the newer one
        await server.Services.GetRequiredService<Database>().WriteAsync(session =>
            session.Command($"UPDATE book_ocr SET reader_version = reader_version - 3 WHERE book_id = '{none}'").ExecuteNonQuery(), Ct);
        Assert.False((await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/books/{none}/ocr", Ct)))["current"]!.GetValue<bool>());

        // a library that does not search with OCR: nothing to read again
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}", new { importOcrIsbn = false }, Ct)).EnsureSuccessStatusCode();
        Assert.False((await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/books/{none}/ocr", Ct)))["canReadAgain"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync($"/api/stripwolf/v1/admin/books/{none}/ocr", null, Ct)).StatusCode);
        // never searched, and books the caller cannot see: 404
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/stripwolf/v1/admin/books/nothing/ocr", Ct)).StatusCode);
    }

    [Fact]
    public async Task Waiting_books_are_listed_by_series_with_whether_the_series_has_a_code()
    {
        using var server = new TestServer();
        foreach (var series in (string[])["Harbor", "Quay"])
        {
            for (var number = 1; number <= 3; number++)
            {
                WriteComic(Path.Combine(server.LibraryPath, series, $"{series} {number}.cbz"), PanelPage());
            }
        }
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct);
        var libraryId = (await TestServer.JsonAsync(created))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);
        var books = await BooksAsync(admin);
        string Id(string name) => books[name]["id"]!.GetValue<string>();
        string Series(string name) => books[name]["seriesId"]!.GetValue<string>();
        // an ISBN someone entered is a code of the series, a guess from a title search is not
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{Id("Harbor 2")}/metadata", new { isbn = Isbn }, Ct)).EnsureSuccessStatusCode();
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{Id("Quay 1")}/metadata", new { isbn = "9789002242052", isbnSource = "MATCHED" }, Ct)).EnsureSuccessStatusCode();

        var pending = await server.Services.GetRequiredService<IOcrRepository>().ListPendingAsync(libraryId, ImprintPages.Version, ComicBarcodes.Version, Ct);

        var expected = new List<PendingBook>
        {
            new(Id("Harbor 1"), Series("Harbor 1"), true), new(Id("Harbor 3"), Series("Harbor 1"), true),
            new(Id("Quay 1"), Series("Quay 1"), false), new(Id("Quay 2"), Series("Quay 1"), false), new(Id("Quay 3"), Series("Quay 1"), false),
        };
        Assert.Equal(expected.OrderBy(book => book.SeriesId, StringComparer.Ordinal), pending);
    }

    private static async Task<List<string>> PendingAsync(IOcrRepository ocr, string libraryId) =>
        [.. (await ocr.ListPendingAsync(libraryId, ImprintPages.Version, ComicBarcodes.Version, Ct)).Select(book => book.Id)];

    private static (int Done, int Pending) Counts(IsbnSearchCounts counts) => (counts.Done, counts.Pending);

    /// <summary>
    /// A text recognition that "reads" the numbers of a UPC box on the dark blue front cover of <see cref="WriteComic"/> (mean grey
    /// about 83) and nothing elsewhere: the server's part of the UPC search without the models
    /// </summary>
    private sealed class UpcOnFrontCover(params string[] lines) : ITextRecognition, ITextReader
    {
        public int FrontCovers;

        public string[] Lines { get; set; } = lines;

        public string? UnavailableReason => null;

        public ITextReader Load() => this;

        public List<TextLine> Read(LuminanceImage page, out PageTextTimes times, CancellationToken cancellationToken = default)
        {
            times = default;
            var mean = page.Pixels.AsSpan(0, page.Width * page.Height).ToArray().Average(pixel => pixel);
            if (mean is < 70 or > 95)
            {
                return [];
            }
            Interlocked.Increment(ref FrontCovers);
            return [.. Lines.Select((text, index) => new TextLine(new TextBox(10, 10 + 30 * index, 200, 35 + 30 * index, 1), text, 1))];
        }

        public void Dispose()
        {
        }
    }

    /// <summary>
    /// A text recognition whose readers note how many of them read a front cover at the same moment, and whether one reader was ever
    /// used by two books at once; the first <see cref="Expected"/> readers wait for each other, so books read side by side are seen
    /// side by side whatever the machine's speed
    /// </summary>
    private sealed class SideBySide : ITextRecognition
    {
        private readonly ManualResetEventSlim _together = new();
        private int _reading;

        public int Expected = 1;
        public int Loaded;
        public int Most;
        public int SharedReaders;
        public int FrontCovers;

        public string? UnavailableReason => null;

        public ITextReader Load()
        {
            Interlocked.Increment(ref Loaded);
            return new Reader(this);
        }

        private sealed class Reader(SideBySide owner) : ITextReader
        {
            private int _busy;

            public List<TextLine> Read(LuminanceImage page, out PageTextTimes times, CancellationToken cancellationToken = default)
            {
                times = default;
                var mean = page.Pixels.AsSpan(0, page.Width * page.Height).ToArray().Average(pixel => pixel);
                if (mean is < 70 or > 95)
                {
                    return [];
                }
                if (Interlocked.Exchange(ref _busy, 1) == 1)
                {
                    Interlocked.Increment(ref owner.SharedReaders);
                }
                var reading = Interlocked.Increment(ref owner._reading);
                InterlockedMax(ref owner.Most, reading);
                if (reading >= owner.Expected)
                {
                    owner._together.Set();
                }
                // not for ever: a run that reads one book at a time fails the test's counts instead of hanging
                owner._together.Wait(TimeSpan.FromSeconds(20), cancellationToken);
                Interlocked.Increment(ref owner.FrontCovers);
                Interlocked.Decrement(ref owner._reading);
                Volatile.Write(ref _busy, 0);
                return [];
            }

            public void Dispose()
            {
            }
        }

        private static void InterlockedMax(ref int target, int value)
        {
            int seen;
            while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
            {
            }
        }
    }

    [Fact]
    public async Task An_identification_test_reads_by_ocr_again_without_touching_what_is_stored()
    {
        var recognition = new UpcOnFrontCover("DIRECT EDITION", "00111>", "7 59606 04202 9");
        using var server = new TestServer { ExtraServices = services => services.AddSingleton<ITextRecognition>(recognition) };
        for (var number = 1; number <= 5; number++)
        {
            WriteComic(Path.Combine(server.LibraryPath, "Spider", $"Spider {number}.cbz"), PanelPage());
        }
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Comics", root = server.LibraryPath, importBarcodeIsbn = true, importOcrIsbn = true }, Ct);
        var libraryId = (await TestServer.JsonAsync(created))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);
        var ocr = server.Services.GetRequiredService<IOcrRepository>();
        var bookId = (await BooksAsync(admin))["Spider 1"]["id"]!.GetValue<string>();
        var stored = await ocr.GetAsync(bookId, Ct);
        var before = recognition.FrontCovers;
        Assert.Equal(5, before);

        (await admin.PostAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/identification-test", new { sampleSize = 5 }, Ct)).EnsureSuccessStatusCode();
        var test = await BarcodeServerTests.IdentificationTestAsync(admin, libraryId);
        Assert.Equal(("DONE", true, 5), (test["state"]!.GetValue<string>(), test["ocr"]!.GetValue<bool>(), test["sampleBooks"]!.GetValue<int>()));
        var runs = test["runs"]!.AsArray();
        // every run read every front cover again from the file (what the searches kept does not count in a test), and found the UPCs
        Assert.Equal(before + 5 * runs.Count, recognition.FrontCovers);
        foreach (var run in runs)
        {
            Assert.Equal(5, run!["found"]!.GetValue<int>());
            Assert.InRange(run["ocrWorkers"]!.GetValue<int>(), 1, run["workers"]!.GetValue<int>());
            Assert.True(run["ocrSeconds"]!.GetValue<double>() > 0);
        }
        // the stored search is what it was
        var after = await ocr.GetAsync(bookId, Ct);
        Assert.Equal((stored!.Result, stored.Code, stored.Seconds, stored.ScannedDate), (after!.Result, after.Code, after.Seconds, after.ScannedDate));
        var counts = await ocr.CountAsync(libraryId, ImprintPages.Version, ComicBarcodes.Version, Ct);
        Assert.Equal((5, 0, 5), (counts.Done, counts.Found, counts.Upcs));
    }

    [Fact]
    public async Task Books_are_read_side_by_side_each_with_a_reader_of_its_own()
    {
        var recognition = new SideBySide();
        using var server = new TestServer { ExtraServices = services => services.AddSingleton<ITextRecognition>(recognition) };
        server.Settings["StripWolf:IdentificationSpeed"] = "fast";
        const int books = 6;
        for (var number = 1; number <= books; number++)
        {
            WriteComic(Path.Combine(server.LibraryPath, "Harbor", $"Harbor {number}.cbz"), PanelPage());
        }
        // what this machine gives the fastest speed: all processors but one, at least two when it has two
        var workers = server.Services.GetRequiredService<StripWolf.Server.Application.Identification.IdentificationWorkers>();
        Assert.Equal(StripWolf.Server.Application.Identification.IdentificationWorkers.For("FAST", Environment.ProcessorCount), workers.Books);
        recognition.Expected = Math.Min(workers.OcrBooks, books);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Comics", root = server.LibraryPath, importBarcodeIsbn = true, importOcrIsbn = true }, Ct);
        var libraryId = (await TestServer.JsonAsync(created))["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);

        // every book searched once (no barcode, so its front cover was read as a whole), as many at the same moment as the setting
        // allows, by as many readers, and no reader by two books at once
        var ocr = server.Services.GetRequiredService<IOcrRepository>();
        var counts = await ocr.CountAsync(libraryId, ImprintPages.Version, ComicBarcodes.Version, Ct);
        Assert.Equal((books, 0), (counts.Done, counts.Pending));
        Assert.Equal(books, recognition.FrontCovers);
        Assert.Equal(recognition.Expected, recognition.Most);
        Assert.Equal(recognition.Expected, recognition.Loaded);
        Assert.Equal(0, recognition.SharedReaders);
        // and every barcode search too
        var barcodes = await server.Services.GetRequiredService<IBarcodeRepository>().CountAsync(libraryId, ComicBarcodes.Version, Ct);
        Assert.Equal((books, 0), (barcodes.Done, barcodes.Pending));
    }

    [Fact]
    public async Task A_front_cover_without_anything_like_a_barcode_is_not_read()
    {
        var recognition = new UpcOnFrontCover("DIRECT EDITION", "00111>", "7 59606 04202 9");
        using var server = new TestServer { ExtraServices = services => services.AddSingleton<ITextRecognition>(recognition) };
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Spider"));
        CoreTestFiles.WriteZip(Path.Combine(server.LibraryPath, "Spider", "Spider 1.cbz"),
        [
            ("01.jpg", CoreTestFiles.Jpeg(800, 1120, new Rgba32(40, 90, 160))),
            ("02.jpg", PanelPage()),
            ("99.jpg", CoreTestFiles.Jpeg(800, 1120, new Rgba32(160, 90, 40))),
        ]);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Comics", root = server.LibraryPath, importBarcodeIsbn = true, importOcrIsbn = true }, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);

        var bookId = (await BooksAsync(admin))["Spider 1"]["id"]!.GetValue<string>();
        var state = await server.Services.GetRequiredService<IOcrRepository>().GetAsync(bookId, Ct);
        Assert.Equal((OcrResults.NoTextPage, null), (state!.Result, state.Code));
        Assert.Equal(0, recognition.FrontCovers);
    }

    [Fact]
    public async Task A_upc_read_on_the_front_cover_is_a_gtin_for_duplicates_and_the_lookup()
    {
        var recognition = new UpcOnFrontCover("DIRECT EDITION", "00111>", "7 59606 04202 9");
        using var server = new TestServer { ExtraServices = services => services.AddSingleton<ITextRecognition>(recognition) };
        WriteComic(Path.Combine(server.LibraryPath, "Spider", "Spider 1.cbz"), PanelPage());
        WriteComic(Path.Combine(server.OtherLibraryPath, "Spider 1 (scan).cbz"), PanelPage(), PanelPage());
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Comics", root = server.LibraryPath, importBarcodeIsbn = true, importOcrIsbn = true }, Ct);
        var libraryId = (await TestServer.JsonAsync(created))["id"]!.GetValue<string>();
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Other", root = server.OtherLibraryPath, importBarcodeIsbn = true, importOcrIsbn = true }, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);

        var books = await BooksAsync(admin);
        var bookId = books["Spider 1"]["id"]!.GetValue<string>();
        // no ISBN, but the UPC with its add-on: the barcode search read no barcode, so the front cover was read as a whole
        Assert.Equal(("", null), IsbnOf(books["Spider 1"]));
        var ocr = server.Services.GetRequiredService<IOcrRepository>();
        var state = await ocr.GetAsync(bookId, Ct);
        Assert.Equal((OcrResults.NoTextPage, "0759606042029 00111", 1), (state!.Result, state.Code, state.CodePage));
        var barcode = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/books/{bookId}/barcode", Ct));
        Assert.Equal(("0759606042029 00111", 1, "UPC", "OCR"), (barcode["code"]!.GetValue<string>(), barcode["page"]!.GetValue<int>(),
            barcode["prefix"]!.GetValue<string>(), barcode["source"]!.GetValue<string>()));
        // a UPC like a barcode's: "Find books" lists it, the lookup would ask Metron, the duplicates group both copies
        var search = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/books/list?unpaged=true",
            JsonNode.Parse("""{"condition":{"upc":{"operator":"isNotNull"}}}"""), Ct));
        Assert.Equal(2, search["content"]!.AsArray().Count);
        var duplicates = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/duplicates", Ct));
        var group = duplicates["content"]!.AsArray().Single()!;
        Assert.Equal(("GTIN", "0759606042029+00111"), (group["reason"]!.GetValue<string>(), group["key"]!.GetValue<string>()));
        Assert.Contains("\"OCR\"", group.ToJsonString());
        // counted: the library's search and what it cost
        var counts = await ocr.CountAsync(libraryId, ImprintPages.Version, ComicBarcodes.Version, Ct);
        Assert.Equal((1, 0, 1), (counts.Done, counts.Found, counts.Upcs));
        var order = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/ocr/page-order", Ct))).AsArray()
            .Single(o => o!["libraryId"]!.GetValue<string>() == libraryId)!;
        Assert.Equal(1, order["times"]!.AsArray().Single(time => time!["result"]!.GetValue<string>() == "NO_TEXT_PAGE")!["upcs"]!.GetValue<int>());
        Assert.Equal(["0759606042029"], await ocr.KnownUpcsAsync(libraryId, Ct));

        // what the search read is kept per page: both covers, and the two inner pages the text page test turned down
        var stateOfFile = await FileStateAsync(server, bookId);
        var kept = await ocr.GetPagesAsync(bookId, stateOfFile.Size, stateOfFile.Modified, ImprintPages.ReadVersion, TextPage.Version, Ct);
        Assert.Equal(["DIRECT EDITION", "00111>", "7 59606 04202 9"], kept[1].Lines);
        Assert.Empty(kept[kept.Keys.Max()].Lines!);
        Assert.Contains(kept.Values, page => page.Lines is null && page.Version == TextPage.Version);
        // pages read by another read version, or turned down by another text page test, do not count
        Assert.Empty(await ocr.GetPagesAsync(bookId, stateOfFile.Size, stateOfFile.Modified, ImprintPages.ReadVersion + 1, TextPage.Version + 1, Ct));

        // a book an older version searched without an ISBN is searched again, from what was kept: no page is read a second time
        var database = server.Services.GetRequiredService<Database>();
        await database.WriteAsync(session => session.Command(
            $"UPDATE book_ocr SET reader_version = {ImprintPages.AddedPagesVersion - 2}, result = 'NONE', pages = 2, seconds = 5, code = NULL, code_page = NULL WHERE book_id = '{bookId}'")
            .ExecuteNonQuery(), Ct);
        await database.WriteAsync(session => session.Command("DELETE FROM book_gtin WHERE source = 'OCR'").ExecuteNonQuery(), Ct);
        var before = recognition.FrontCovers;
        server.Services.GetRequiredService<TaskQueue>().Enqueue(new ReadIsbnTextTask(libraryId));
        await server.WaitForIdleAsync();
        state = await ocr.GetAsync(bookId, Ct);
        Assert.Equal(("0759606042029 00111", ImprintPages.Version), (state!.Code, state.ReaderVersion));
        Assert.Equal(before, recognition.FrontCovers);
        // what the book cost stays counted: the earlier searches' time and this one's
        Assert.True(state.Seconds >= 5);
        // "Read again" on the book page forgets what was kept and reads the file
        (await admin.PostAsync($"/api/stripwolf/v1/admin/books/{bookId}/ocr", null, Ct)).EnsureSuccessStatusCode();
        await server.WaitForIdleAsync();
        Assert.Equal(before + 1, recognition.FrontCovers);
        Assert.Equal("0759606042029 00111", (await ocr.GetAsync(bookId, Ct))!.Code);

        // the file changes and has no UPC any more: the OCR's GTIN goes
        recognition.Lines = ["DIRECT EDITION"];
        WriteComic(Path.Combine(server.LibraryPath, "Spider", "Spider 1.cbz"), PanelPage(), PanelPage(), PanelPage());
        File.SetLastWriteTimeUtc(Path.Combine(server.LibraryPath, "Spider", "Spider 1.cbz"), DateTime.UtcNow.AddMinutes(1));
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        Assert.Null((await ocr.GetAsync(bookId, Ct))?.Code);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/stripwolf/v1/admin/books/{bookId}/barcode", Ct)).StatusCode);
        // and the pages kept are those of the new file only (it has one page more)
        var file = await FileStateAsync(server, bookId);
        var after = await ocr.GetPagesAsync(bookId, file.Size, file.Modified, ImprintPages.ReadVersion, TextPage.Version, Ct);
        Assert.Equal(["DIRECT EDITION"], after[1].Lines);
        Assert.Equal(7, after.Keys.Max());
    }

    /// <summary>The file state the book's searches are stored for</summary>
    private static Task<(long Size, DateTime Modified)> FileStateAsync(TestServer server, string bookId) =>
        server.Services.GetRequiredService<Database>().ReadAsync(session =>
        {
            var command = session.Command("SELECT file_size, file_last_modified FROM book WHERE id = $b");
            command.P("$b", bookId);
            using var reader = command.ExecuteReader();
            reader.Read();
            return (reader.GetInt64(0), Db.ParseTs(reader.GetString(1)));
        }, Ct);

    [Fact]
    public async Task Without_models_ocr_is_not_offered()
    {
        using var server = new TestServer();
        server.Settings["StripWolf:Ocr:ModelPath"] = Path.Combine(server.Root, "no-models");
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var capabilities = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/capabilities", Ct));
        Assert.DoesNotContain(StripWolfFeatures.OcrIsbn, capabilities["features"]!.AsArray().Select(feature => feature!.GetValue<string>()));
        Assert.Contains("missing", server.Services.GetRequiredService<ITextRecognition>().UnavailableReason);
    }
}
