using StripWolf.Server.Application.Persistence;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using StripWolf.Server.Application.Ocr;
using StripWolf.Server.Imaging;
using StripWolf.Server.Ocr;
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

    /// <summary>A comic: cover, panels, the given inner pages, more panels, back cover</summary>
    private static void WriteComic(string path, params byte[][] inner)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var entries = new List<(string, byte[])>
        {
            ("01.jpg", CoreTestFiles.Jpeg(800, 1120, new Rgba32(40, 90, 160))),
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
        Assert.Empty(await ocr.ListPendingAsync(libraryId, ImprintPages.Version, BackCoverBarcode.Version, Ct));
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
        Assert.Equal((await ocr.CountAsync(libraryId, ImprintPages.Version, BackCoverBarcode.Version, Ct)).Done, times.Sum(time => time!["books"]!.GetValue<int>()));
        var search = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/books/list?unpaged=true",
            JsonNode.Parse("""{"condition":{"isbnSource":{"operator":"is","value":"OCR"}}}"""), Ct));
        Assert.Equal(["Harbor 1"], search["content"]!.AsArray().Select(book => book!["name"]!.GetValue<string>()));

        // an unchanged book is not read again
        server.Services.GetRequiredService<TaskQueue>().Enqueue(new ReadIsbnTextTask(libraryId));
        await server.WaitForIdleAsync();
        Assert.Equal(second!.ScannedDate, (await ocr.GetAsync(books["Harbor 2"]["id"]!.GetValue<string>(), Ct))!.ScannedDate);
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
        Assert.Empty(await ocr.ListPendingAsync(libraryId, ImprintPages.Version, BackCoverBarcode.Version, Ct));

        // a book whose barcode search is not done (stored for another file state) waits for it
        var database = server.Services.GetRequiredService<Database>();
        var bookId = (await BooksAsync(admin))["Harbor 1"]["id"]!.GetValue<string>();
        await database.WriteAsync(session =>
        {
            session.Command("DELETE FROM book_ocr").ExecuteNonQuery();
            session.Command("UPDATE book_metadata SET isbn = '', isbn_source = ''").ExecuteNonQuery();
            return session.Command("UPDATE book_barcode SET file_size = file_size + 1").ExecuteNonQuery();
        }, Ct);
        Assert.Empty(await ocr.ListPendingAsync(libraryId, ImprintPages.Version, BackCoverBarcode.Version, Ct));
        // nor one searched without success by an older barcode reader: the barcode retry comes first
        await database.WriteAsync(session => session.Command(
            "UPDATE book_barcode SET file_size = file_size - 1, result = 'NONE', reader_version = reader_version - 1").ExecuteNonQuery(), Ct);
        Assert.Empty(await ocr.ListPendingAsync(libraryId, ImprintPages.Version, BackCoverBarcode.Version, Ct));
        await database.WriteAsync(session => session.Command("UPDATE book_barcode SET reader_version = reader_version + 1").ExecuteNonQuery(), Ct);
        Assert.Equal([bookId], await ocr.ListPendingAsync(libraryId, ImprintPages.Version, BackCoverBarcode.Version, Ct));
    }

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
