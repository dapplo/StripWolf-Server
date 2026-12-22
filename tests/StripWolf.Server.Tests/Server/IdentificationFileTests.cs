using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Application.Identification;
using StripWolf.Server.Application.Imaging;
using StripWolf.Server.Persistence;
using StripWolf.Server.Persistence.Sql;
using StripWolf.Server.Tests.Core;
using StripWolf.Server.Tests.Shared;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// Identification files (docs/identification-file.md): <c>GET admin/identification-file/download</c> writes what the searches found per
/// book file, <c>POST admin/identification-file</c> stores such a file, and books with the same file hash take the results over
/// instead of being read
/// </summary>
public class IdentificationFileTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string IsbnA = TestBarcodes.WithCheckDigit("978355171234");
    private static readonly string IsbnB = TestBarcodes.WithCheckDigit("978123456789");
    private static readonly string IsbnC = TestBarcodes.WithCheckDigit("979100000001");

    private const string Url = "/api/stripwolf/v1/admin/identification-file";

    /// <summary>A comic: front cover, an inner page and a back cover (with a barcode when <paramref name="code"/> is given)</summary>
    private static void WriteComic(string path, string? code, int color)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        CoreTestFiles.WriteZip(path,
        [
            ("01.jpg", CoreTestFiles.Jpeg(400, 600, new SixLabors.ImageSharp.PixelFormats.Rgba32((byte)color, 90, 160))),
            ("02.jpg", CoreTestFiles.Jpeg(400, 600)),
            ("99.jpg", TestBarcodes.BackCover(code, 1000, 1500, moduleWidth: 3, seed: color)),
        ]);
    }

    private static async Task<string> LibraryAsync(HttpClient admin, string root, bool barcodes, bool ocr = false)
    {
        using var response = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Comics", root, importBarcodeIsbn = barcodes, importOcrIsbn = ocr }, Ct);
        return (await TestServer.JsonAsync(response))["id"]!.GetValue<string>();
    }

    private static async Task<Dictionary<string, JsonNode>> BooksAsync(HttpClient client) =>
        (await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray()
            .ToDictionary(book => book!["name"]!.GetValue<string>(), book => book!);

    private static (string Isbn, string? Source) Isbn(JsonNode book) =>
        (book["metadata"]!["isbn"]!.GetValue<string>(), book["metadata"]!["isbnSource"]?.GetValue<string>());

    /// <summary>The lines of a gzip-compressed identification file</summary>
    private static List<JsonNode> Lines(byte[] file)
    {
        using var gzip = new GZipStream(new MemoryStream(file), CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        return [.. reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonNode.Parse(line)!)];
    }

    private static byte[] Gzip(IEnumerable<string> lines)
    {
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Fastest))
        {
            gzip.Write(Encoding.UTF8.GetBytes(string.Join('\n', lines) + "\n"));
        }
        return packed.ToArray();
    }

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient admin, byte[] file)
    {
        using var content = new ByteArrayContent(file);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/gzip");
        return await admin.PostAsync(Url, content, Ct);
    }

    private const string Header = """{"format":"stripwolf-identification","version":1,"hash":"xxh128","created":"2026-12-21T10:00:00Z"}""";

    [Fact]
    public async Task A_download_holds_the_barcodes_found_per_file_and_the_catalogue_answers()
    {
        using var server = new TestServer();
        WriteComic(Path.Combine(server.LibraryPath, "Saga", "Saga 1.cbz"), IsbnA, 10);
        WriteComic(Path.Combine(server.LibraryPath, "Saga", "Saga 2.cbz"), null, 20);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        await LibraryAsync(admin, server.LibraryPath, barcodes: true);
        await DocumentTests.SettleAsync(server);
        var books = await BooksAsync(admin);
        Assert.Equal((IsbnA, "BARCODE"), Isbn(books["Saga 1"]));
        await server.Services.GetRequiredService<IIsbnLookupRepository>().CacheAsync(IsbnA, "DNB", IsbnLookupResults.Found, """{"source":"DNB","title":"Saga"}""", Ct);
        await server.Services.GetRequiredService<IIsbnLookupRepository>().CacheAsync(IsbnB, "DNB", IsbnLookupResults.Failed, null, Ct);

        using var response = await admin.GetAsync(Url + "/download", Ct);
        response.EnsureSuccessStatusCode();
        Assert.Equal("application/gzip", response.Content.Headers.ContentType?.MediaType);
        Assert.EndsWith(".jsonl.gz", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        var lines = Lines(await response.Content.ReadAsByteArrayAsync(Ct));

        Assert.Equal("stripwolf-identification", lines[0]["format"]!.GetValue<string>());
        Assert.Equal(1, lines[0]["version"]!.GetValue<int>());
        Assert.Equal("xxh128", lines[0]["hash"]!.GetValue<string>());
        var files = lines.Where(line => line["file"] is not null).ToDictionary(line => line["file"]!.GetValue<string>());
        Assert.Equal(2, files.Count);
        var found = files[books["Saga 1"]["fileHash"]!.GetValue<string>()]["barcode"]!;
        Assert.Equal(("FOUND", IsbnA, 3), (found["result"]!.GetValue<string>(), found["code"]!.GetValue<string>(), found["page"]!.GetValue<int>()));
        var none = files[books["Saga 2"]["fileHash"]!.GetValue<string>()]["barcode"]!;
        Assert.Equal("NONE", none["result"]!.GetValue<string>());
        Assert.Null(none["code"]);
        // the found answer goes with it, the failed one does not
        var lookup = Assert.Single(lines, line => line["lookup"] is not null)["lookup"]!;
        Assert.Equal((IsbnA, "DNB", "FOUND"), (lookup["code"]!.GetValue<string>(), lookup["source"]!.GetValue<string>(), lookup["result"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Copies_of_a_file_do_not_end_the_download_early()
    {
        using var server = new TestServer();
        for (var number = 1; number <= 3; number++)
        {
            var path = Path.Combine(server.LibraryPath, "Saga", $"Saga {number}.cbz");
            WriteComic(path, null, 10 * number);
            File.Copy(path, Path.Combine(server.LibraryPath, "Saga", $"Saga {number} (copy).cbz"));
        }
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        await LibraryAsync(admin, server.LibraryPath, barcodes: true);
        await DocumentTests.SettleAsync(server);

        // read two books at a time: every batch is a file and its copy, so one entry
        using var file = new MemoryStream();
        var files = await server.Services.GetRequiredService<KnownIdentificationService>().ExportAsync(file, 2, Ct);

        Assert.Equal(3, files);
        Assert.Equal(3, Lines(file.ToArray()).Count(line => line["file"] is not null));
    }

    [Fact]
    public async Task Books_with_a_known_file_take_the_results_over_without_reading_it()
    {
        using var server = new TestServer();
        // no barcode on any page: an ISBN can only come from the uploaded file
        WriteComic(Path.Combine(server.LibraryPath, "Saga", "Saga 1.cbz"), null, 10);
        WriteComic(Path.Combine(server.LibraryPath, "Saga", "Saga 2.cbz"), null, 20);
        WriteComic(Path.Combine(server.LibraryPath, "Saga", "Saga 3.cbz"), null, 30);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var libraryId = await LibraryAsync(admin, server.LibraryPath, barcodes: false);
        await DocumentTests.SettleAsync(server);
        var books = await BooksAsync(admin);
        string Hash(string name) => books[name]["fileHash"]!.GetValue<string>();
        var barcodeVersion = server.Services.GetRequiredService<IBarcodeReader>().Version;

        var file = Gzip(
        [
            Header,
            // Saga 1: the barcode search found an ISBN
            $$$"""{"file":"{{{Hash("Saga 1")}}}","barcode":{"version":{{{barcodeVersion}}},"result":"FOUND","code":"{{{IsbnA}}}","page":3}}""",
            // Saga 2: no barcode, the OCR read the ISBN on page 2 (kept lines) and a second one; page 1 was no text page
            $$$"""
              {"file":"{{{Hash("Saga 2")}}}","barcode":{"version":{{{barcodeVersion}}},"result":"NONE","page":3},"ocr":{"version":{{{ImprintPages.Version}}},"result":"FOUND","isbn":"{{{IsbnB}}}","isbns":["{{{IsbnB}}}","{{{IsbnC}}}"],"page":2,"line":"ISBN {{{IsbnB}}}","pages":1,"seconds":2.5,"readPages":[2,3],"kept":[{"page":1,"version":{{{TextPage.Version}}}},{"page":2,"version":{{{ImprintPages.ReadVersion}}},"lines":["Printed in Belgium","ISBN {{{IsbnB}}}"]}]}}
              """,
            // a file this server does not have
            $$$"""{"file":"{{{new string('a', 32)}}}","barcode":{"version":{{{barcodeVersion}}},"result":"FOUND","code":"{{{IsbnC}}}","page":3}}""",
            // not valid: skipped
            """{"file":"not-a-hash","barcode":{"version":1,"result":"FOUND","code":"123","page":1}}""",
            $$$"""{"file":"{{{Hash("Saga 3")}}}","barcode":{"version":1,"result":"FOUND","code":"12345","page":3}}""",
            "this is no JSON",
            $$$"""{"lookup":{"code":"{{{IsbnA}}}","source":"DNB","result":"FOUND","record":"{\"source\":\"DNB\",\"title\":\"Saga One\"}","date":"2026-12-20T08:00:00Z"}}""",
        ]);
        using (var upload = await UploadAsync(admin, file))
        {
            var result = await TestServer.JsonAsync(upload);
            Assert.Equal(3, result["files"]!.GetValue<int>());
            Assert.Equal(1, result["lookups"]!.GetValue<int>());
            Assert.Equal(3, result["skipped"]!.GetValue<int>());
            // taken over at once, although the library searches nothing itself
            Assert.Equal(2, result["books"]!.GetValue<int>());
        }
        var status = await TestServer.JsonAsync(await admin.GetAsync(Url, Ct));
        Assert.Equal((3, 3, 1, 2), (status["files"]!.GetValue<int>(), status["withBarcode"]!.GetValue<int>(), status["withOcr"]!.GetValue<int>(),
            status["matchingBooks"]!.GetValue<int>()));
        Assert.NotNull(status["lastUpload"]);
        Assert.Equal((IsbnA, "BARCODE"), Isbn((await BooksAsync(admin))["Saga 1"]));

        // switched on: the other book is searched (and has no barcode); the results taken over stay
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}", new { importBarcodeIsbn = true, importOcrIsbn = true }, Ct))
            .EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        books = await BooksAsync(admin);
        Assert.Equal((IsbnA, "BARCODE"), Isbn(books["Saga 1"]));
        Assert.Equal((IsbnB, "OCR"), Isbn(books["Saga 2"]));
        Assert.Equal(("", null), Isbn(books["Saga 3"]));

        var ocr = server.Services.GetRequiredService<IOcrRepository>();
        var saga2 = books["Saga 2"]["id"]!.GetValue<string>();
        var state = await ocr.GetAsync(saga2, Ct);
        Assert.Equal((OcrResults.Found, IsbnB, 2, 1, 2.5), (state!.Result, state.Isbn, state.Page, state.Pages, state.Seconds));
        Assert.Equal([2, 3], state.ReadPages);
        var database = server.Services.GetRequiredService<Database>();
        var otherIsbns = await database.ReadAsync(session =>
        {
            var command = session.Command("SELECT isbn FROM book_isbn WHERE book_id = $b AND source = 'OCR' ORDER BY position");
            command.P("$b", saga2);
            using var reader = command.ExecuteReader();
            var list = new List<string>();
            while (reader.Read())
            {
                list.Add(reader.GetString(0));
            }
            return list;
        }, Ct);
        Assert.Equal([IsbnB, IsbnC], otherIsbns);
        var saga2Info = await server.Services.GetRequiredService<IBookRepository>().GetFileInfoAsync(saga2, StripWolf.Server.Domain.LibraryAccess.System, Ct);
        var kept = await ocr.GetPagesAsync(saga2, saga2Info!.FileSize, saga2Info.FileLastModified, ImprintPages.ReadVersion, TextPage.Version, Ct);
        Assert.Null(kept[1].Lines);
        Assert.Equal(["Printed in Belgium", "ISBN " + IsbnB], kept[2].Lines);
        // the catalogue answer is in the cache
        var cached = await server.Services.GetRequiredService<IIsbnLookupRepository>().GetCachedAsync(IsbnA, "DNB", Ct);
        Assert.Equal(IsbnLookupResults.Found, cached?.Result);

        // a download of this server holds what it took over, so the file can go on to the next server
        using (var response = await admin.GetAsync(Url + "/download", Ct))
        {
            var lines = Lines(await response.Content.ReadAsByteArrayAsync(Ct));
            var again = lines.Single(line => line["file"]?.GetValue<string>() == Hash("Saga 2"))["ocr"]!;
            Assert.Equal(IsbnB, again["isbn"]!.GetValue<string>());
            Assert.Equal([IsbnB, IsbnC], again["isbns"]!.AsArray().Select(isbn => isbn!.GetValue<string>()));
            Assert.Equal(2, again["kept"]!.AsArray().Count);
        }

        // forgotten: the results stay with the books
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(Url, Ct)).StatusCode);
        status = await TestServer.JsonAsync(await admin.GetAsync(Url, Ct));
        Assert.Equal(0, status["files"]!.GetValue<int>());
        Assert.Equal((IsbnA, "BARCODE"), Isbn((await BooksAsync(admin))["Saga 1"]));
    }

    [Fact]
    public async Task Results_of_the_server_s_own_search_win_and_uploads_take_effect_at_once()
    {
        using var server = new TestServer();
        WriteComic(Path.Combine(server.LibraryPath, "Saga", "Saga 1.cbz"), IsbnA, 10);
        WriteComic(Path.Combine(server.LibraryPath, "Saga", "Saga 2.cbz"), null, 20);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        await LibraryAsync(admin, server.LibraryPath, barcodes: true);
        await DocumentTests.SettleAsync(server);
        var books = await BooksAsync(admin);
        var barcodeVersion = server.Services.GetRequiredService<IBarcodeReader>().Version;
        // the server's own result for Saga 2 is forgotten: it takes the upload's over at once
        var database = server.Services.GetRequiredService<Database>();
        await database.WriteAsync(session =>
        {
            session.Command("DELETE FROM book_barcode WHERE book_id = $b").P("$b", books["Saga 2"]["id"]!.GetValue<string>()).ExecuteNonQuery();
        }, Ct);

        var file = Gzip(
        [
            Header,
            $$$"""{"file":"{{{books["Saga 1"]["fileHash"]!.GetValue<string>()}}}","barcode":{"version":{{{barcodeVersion}}},"result":"FOUND","code":"{{{IsbnC}}}","page":3}}""",
            $$$"""{"file":"{{{books["Saga 2"]["fileHash"]!.GetValue<string>()}}}","barcode":{"version":{{{barcodeVersion}}},"result":"FOUND","code":"{{{IsbnB}}}","page":3}}""",
        ]);
        using (var upload = await UploadAsync(admin, file))
        {
            Assert.Equal(1, (await TestServer.JsonAsync(upload))["books"]!.GetValue<int>());
        }
        books = await BooksAsync(admin);
        Assert.Equal((IsbnA, "BARCODE"), Isbn(books["Saga 1"]));
        Assert.Equal((IsbnB, "BARCODE"), Isbn(books["Saga 2"]));
    }

    [Fact]
    public async Task Books_scanned_after_the_upload_take_their_results_over()
    {
        using var server = new TestServer();
        var path = Path.Combine(server.LibraryPath, "Saga", "Saga 1.cbz");
        WriteComic(path, null, 10);
        var hash = StripWolf.Archives.FileHashes.ComputeXxh128(path, Ct);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var barcodeVersion = server.Services.GetRequiredService<IBarcodeReader>().Version;
        using (var upload = await UploadAsync(admin, Gzip([Header, $$$"""{"file":"{{{hash}}}","barcode":{"version":{{{barcodeVersion}}},"result":"FOUND","code":"{{{IsbnA}}}","page":3}}"""])))
        {
            Assert.Equal(1, (await TestServer.JsonAsync(upload))["files"]!.GetValue<int>());
        }
        // a library made afterwards, which does not search for barcodes: its scan finds the file, the book takes the result over
        await LibraryAsync(admin, server.LibraryPath, barcodes: false);
        await DocumentTests.SettleAsync(server);
        Assert.Equal((IsbnA, "BARCODE"), Isbn((await BooksAsync(admin))["Saga 1"]));
    }

    [Fact]
    public async Task Files_that_are_no_identification_files_are_refused()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using (var plain = await UploadAsync(admin, Encoding.UTF8.GetBytes(Header)))
        {
            Assert.Equal(HttpStatusCode.BadRequest, plain.StatusCode);
        }
        using (var other = await UploadAsync(admin, Gzip(["""{"format":"something-else","version":1}"""])))
        {
            Assert.Equal(HttpStatusCode.BadRequest, other.StatusCode);
        }
        using (var newer = await UploadAsync(admin, Gzip(["""{"format":"stripwolf-identification","version":2,"hash":"xxh128"}"""])))
        {
            Assert.Equal(HttpStatusCode.BadRequest, newer.StatusCode);
        }
        using (var empty = await UploadAsync(admin, Gzip([Header])))
        {
            Assert.Equal(0, (await TestServer.JsonAsync(empty))["files"]!.GetValue<int>());
        }
        // admins only
        using var anonymous = server.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Url + "/download", Ct)).StatusCode);
    }

    [Fact]
    public void A_record_keeps_every_value_through_packing()
    {
        var known = new KnownIdentification(new string('0', 31) + "f",
            new KnownBarcode(4, BarcodeResults.Found, "0761568123452 00111", 52),
            new KnownOcr(6, new OcrScan(OcrResults.Found, IsbnA, 3, "ISBN " + IsbnA, 2, 3.25, "0761568123452 00111", 1)
            {
                Isbns = [IsbnA, IsbnB],
                ReadPages = [3, 4, 1],
                FailedPages = [5],
                PageTexts = [new OcrPageText(3, 1, ["a", "b"]), new OcrPageText(4, 1, null), new OcrPageText(6, 1, [])],
            }));
        var back = IdentificationFile.Unpack(IdentificationFile.Pack(known))!;
        Assert.Equal(known.FileHash, back.FileHash);
        Assert.Equal(known.Barcode, back.Barcode);
        var (scan, again) = (known.Ocr!.Scan, back.Ocr!.Scan);
        Assert.Equal(6, back.Ocr.ReaderVersion);
        Assert.Equal((scan.Result, scan.Isbn, scan.Page, scan.Line, scan.Pages, scan.Seconds, scan.Code, scan.CodePage),
            (again.Result, again.Isbn, again.Page, again.Line, again.Pages, again.Seconds, again.Code, again.CodePage));
        Assert.Equal(scan.Isbns, again.Isbns);
        Assert.Equal(scan.ReadPages, again.ReadPages);
        Assert.Equal(scan.FailedPages, again.FailedPages);
        Assert.Equal(3, again.PageTexts.Count);
        Assert.Equal(["a", "b"], again.PageTexts[0].Lines);
        Assert.Null(again.PageTexts[1].Lines);
        Assert.Empty(again.PageTexts[2].Lines!);
    }
}
