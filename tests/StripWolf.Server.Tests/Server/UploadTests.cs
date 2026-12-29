using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;
using StripWolf.Server.Files.Hashing;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// The upload scenario: library "Comics" (read-only, the generated comics), "Uploads" (writable, created by the server), and users:
/// the admin, two uploaders (UPLOAD and BOOK_REPLACE) who see everything, an uploader without BOOK_REPLACE, a reader without UPLOAD,
/// and an uploader who cannot see "Uploads".
/// Chunks are 64 KiB so small files need several.
/// </summary>
public sealed class UploadServer : TestServer, IAsyncLifetime
{
    public const int Chunk = 64 * 1024;

    public UploadServer()
    {
        ConfigureUploads(this);
    }

    public static void ConfigureUploads(TestServer server)
    {
        server.Settings["StripWolf:UploadChunkBytes"] = Chunk.ToString(System.Globalization.CultureInfo.InvariantCulture);
        server.Settings["StripWolf:UploadReserveBytes"] = "0";
        server.Settings["StripWolf:UploadMaxBytes"] = (20 * 1024 * 1024).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public string AdminKey { get; private set; } = "";
    public string UploaderKey { get; private set; } = "";
    public string UploaderId { get; private set; } = "";
    public string Uploader2Key { get; private set; } = "";
    public string PlainUploaderKey { get; private set; } = "";
    public string ReaderKey { get; private set; } = "";
    public string NarrowKey { get; private set; } = "";
    public string ComicsId { get; private set; } = "";
    public string UploadsId { get; private set; } = "";
    public string UploadsPath => Path.Combine(Root, "uploads-library");

    public async ValueTask InitializeAsync()
    {
        TestComics.WriteLibrary(LibraryPath);
        AdminKey = await ClaimAndKeyAsync(this);
        using var admin = WithApiKey(AdminKey);
        ComicsId = (await JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = LibraryPath })))["id"]!.GetValue<string>();
        // A writable library whose folder does not exist yet: the server creates it
        UploadsId = (await JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Uploads", root = UploadsPath, writable = true })))["id"]!.GetValue<string>();

        (UploaderKey, UploaderId) = await UserAsync(admin, "uploader@example.com", ["UPLOAD", "PAGE_STREAMING", "BOOK_REPLACE"], null);
        (Uploader2Key, _) = await UserAsync(admin, "uploader2@example.com", ["UPLOAD", "BOOK_REPLACE"], null);
        (PlainUploaderKey, _) = await UserAsync(admin, "plain-uploader@example.com", ["UPLOAD"], null);
        (ReaderKey, _) = await UserAsync(admin, "reader@example.com", ["PAGE_STREAMING"], null);
        (NarrowKey, _) = await UserAsync(admin, "narrow@example.com", ["UPLOAD"], [ComicsId]);
        await WaitForIdleAsync();
    }

    public static async Task<string> ClaimAndKeyAsync(TestServer server)
    {
        using var anonymous = server.Anonymous();
        using (var claim = new HttpRequestMessage(HttpMethod.Post, "/api/stripwolf/v1/claim"))
        {
            claim.Headers.Add("X-Komga-Email", AdminEmail);
            claim.Headers.Add("X-Komga-Password", AdminPassword);
            (await anonymous.SendAsync(claim)).EnsureSuccessStatusCode();
        }
        using var basic = server.WithBasic(AdminEmail, AdminPassword);
        return (await JsonAsync(await basic.PostAsJsonAsync("/api/stripwolf/v1/users/me/api-keys", new { comment = "admin" })))["key"]!.GetValue<string>();
    }

    public async Task<(string Key, string Id)> UserAsync(HttpClient admin, string email, string[] roles, string[]? libraries)
    {
        var id = (await JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/users", new
        {
            email,
            password = "user-password-1",
            roles,
            sharedLibraries = new { all = libraries is null, libraryIds = libraries ?? [] },
        })))["id"]!.GetValue<string>();
        using var basic = WithBasic(email, "user-password-1");
        var key = (await JsonAsync(await basic.PostAsJsonAsync("/api/stripwolf/v1/users/me/api-keys", new { comment = "key" })))["key"]!.GetValue<string>();
        return (key, id);
    }

    public HttpClient Admin() => WithApiKey(AdminKey);

    public HttpClient Uploader() => WithApiKey(UploaderKey);
}

/// <summary>Resumable uploads, replacing, superseding and deleting files (docs/stripwolf-api.md, "Uploads")</summary>
public class UploadTests(UploadServer server) : IClassFixture<UploadServer>
{
    private const string Base = "/api/stripwolf/v1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---------- helpers ----------

    /// <summary>A CBZ of noisy PNG pages (so it does not compress and needs several chunks)</summary>
    public static byte[] Cbz(int pages, int seed = 1, int size = 96)
    {
        var random = new Random(seed);
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (var page = 1; page <= pages; page++)
            {
                using var image = new Image<Rgba32>(size, size);
                for (var y = 0; y < size; y++)
                {
                    for (var x = 0; x < size; x++)
                    {
                        image[x, y] = new Rgba32((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
                    }
                }
                using var png = new MemoryStream();
                image.Save(png, new PngEncoder());
                var entry = zip.CreateEntry($"{page:000}.png", CompressionLevel.NoCompression);
                // a fixed time: the same pages and seed always give the same bytes (the tests compare files built at different
                // moments, and ZIP stores the time in 2 s steps)
                entry.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var stream = entry.Open();
                stream.Write(png.ToArray());
            }
        }
        return buffer.ToArray();
    }

    private static string Fixture(string name, [CallerFilePath] string callerFile = "") =>
        Path.Combine(Path.GetDirectoryName(callerFile)!, "..", "Core", "Fixtures", name);

    private static string Hash(byte[] data) => FileHasher.ComputeXxh128(data);

    private static async Task<HttpResponseMessage> StartAsync(HttpClient client, object body) => await client.PostAsJsonAsync($"{Base}/uploads", body, Ct);

    private static async Task<JsonNode> StartOkAsync(HttpClient client, object body)
    {
        using var response = await StartAsync(client, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("0", response.Headers.GetValues(UploadService.OffsetHeader).Single());
        return await TestServer.JsonAsync(response);
    }

    private static async Task<HttpResponseMessage> PatchAsync(HttpClient client, string id, long offset, ReadOnlyMemory<byte> data)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, $"{Base}/uploads/{id}?offset={offset}") { Content = new ByteArrayContent(data.ToArray()) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return await client.SendAsync(request, Ct);
    }

    private static async Task SendAllAsync(HttpClient client, string id, byte[] data, long from = 0)
    {
        for (var offset = from; offset < data.Length; offset += UploadServer.Chunk)
        {
            var count = (int)Math.Min(UploadServer.Chunk, data.Length - offset);
            using var response = await PatchAsync(client, id, offset, data.AsMemory((int)offset, count));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal((offset + count).ToString(System.Globalization.CultureInfo.InvariantCulture), response.Headers.GetValues(UploadService.OffsetHeader).Single());
        }
    }

    private static Task<HttpResponseMessage> CompleteAsync(HttpClient client, string id) => client.PostAsync($"{Base}/uploads/{id}/complete", null, Ct);

    /// <summary>Uploads a whole file and returns the status and body of complete</summary>
    private static async Task<(HttpStatusCode Status, JsonNode? Body)> UploadAsync(HttpClient client, object start, byte[] data)
    {
        var session = await StartOkAsync(client, start);
        var id = session["id"]!.GetValue<string>();
        await SendAllAsync(client, id, data);
        using var response = await CompleteAsync(client, id);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length > 0 ? JsonNode.Parse(text) : null);
    }

    [Fact]
    public async Task A_replacement_goes_to_the_series_its_original_was_moved_to_and_moves_with_it()
    {
        await server.WaitForIdleAsync();
        using var client = server.WithApiKey(server.AdminKey);
        var original = await UploadOkAsync(client, "Move From", "Stray.cbz", Cbz(2, seed: 901));
        await UploadOkAsync(client, "Move From", "Stays.cbz", Cbz(2, seed: 902));
        var target = await UploadOkAsync(client, "Move To", "One.cbz", Cbz(2, seed: 903));
        var from = original["seriesId"]!.GetValue<string>();
        var to = target["seriesId"]!.GetValue<string>();
        var originalId = original["id"]!.GetValue<string>();
        (await client.PostAsJsonAsync("/api/stripwolf/v1/admin/books/move", new { bookIds = new[] { originalId }, seriesId = to }, Ct)).EnsureSuccessStatusCode();

        var better = await UploadOkAsync(client, null, "Better.cbz", Cbz(3, seed: 904), replaces: originalId);
        Assert.Equal(to, better["seriesId"]!.GetValue<string>());

        // moved on, the hidden original goes along
        (await client.PostAsJsonAsync("/api/stripwolf/v1/admin/books/move", new { bookIds = new[] { better["id"]!.GetValue<string>() }, seriesId = from }, Ct)).EnsureSuccessStatusCode();
        foreach (var id in new[] { originalId, better["id"]!.GetValue<string>() })
        {
            Assert.Equal(from, (await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/books/{id}", Ct)))["seriesId"]!.GetValue<string>());
        }

        // no hidden original stays behind for the other tests
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(client.DeleteAsync($"{Base}/books/{better["id"]!.GetValue<string>()}", Ct)));
        Assert.Equal(from, (await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/books/{originalId}", Ct)))["seriesId"]!.GetValue<string>());
    }

    private async Task<JsonNode> UploadOkAsync(HttpClient client, string? series, string fileName, byte[] data, string? replaces = null, string? libraryId = null)
    {
        var (status, body) = await UploadAsync(client, new { libraryId = libraryId ?? (replaces is null ? server.UploadsId : null), series, fileName, size = data.Length, xxh128 = Hash(data), replacesBookId = replaces }, data);
        Assert.True(status is HttpStatusCode.Created or HttpStatusCode.OK, $"{status} {body}");
        return body!;
    }

    private static async Task<HttpStatusCode> StatusOfAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        return response.StatusCode;
    }

    private async Task<JsonNode> BookAsync(string id)
    {
        using var admin = server.Admin();
        return await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{id}", Ct));
    }

    private async Task<JsonNode> SeriesNamedAsync(string libraryId, string name)
    {
        using var admin = server.Admin();
        var page = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series?library_id={libraryId}&unpaged=true", Ct));
        return page["content"]!.AsArray().First(series => series!["name"]!.GetValue<string>() == name)!;
    }

    private async Task<List<string>> BookIdsOfSeriesAsync(HttpClient client, string seriesId)
    {
        var page = await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/series/{seriesId}/books?unpaged=true", Ct));
        return page["content"]!.AsArray().Select(book => book!["id"]!.GetValue<string>()).ToList();
    }

    private static async Task<long> CursorAsync(HttpClient client)
    {
        var page = await TestServer.JsonAsync(await client.GetAsync($"{Base}/sync?limit=5000", Ct));
        var cursor = page["cursor"]!.GetValue<long>();
        while (page["hasMore"]!.GetValue<bool>())
        {
            page = await TestServer.JsonAsync(await client.GetAsync($"{Base}/sync?limit=5000&continuation={page["continuation"]!.GetValue<string>()}", Ct));
        }
        return cursor;
    }

    private static async Task<JsonNode> ChangesAsync(HttpClient client, long since) =>
        await TestServer.JsonAsync(await client.GetAsync($"{Base}/sync?since={since}&limit=5000", Ct));

    private static List<string> Ids(JsonNode? array) => array!.AsArray().Select(node => node is JsonObject o ? o["id"]!.GetValue<string>() : node!.GetValue<string>()).ToList();

    // ---------- tests ----------

    [Fact]
    public async Task Chunked_upload_with_resume_and_hostile_names()
    {
        using var client = server.Uploader();
        var data = Cbz(3, seed: 10, size: 160);
        Assert.True(data.Length > 2 * UploadServer.Chunk);
        var session = await StartOkAsync(client, new { libraryId = server.UploadsId, series = "../../Hostile/My  Series.", fileName = "..\\..\\My Book.cbr", size = data.Length, xxh128 = Hash(data) });
        var id = session["id"]!.GetValue<string>();
        Assert.Equal("My Series", session["series"]!.GetValue<string>());
        Assert.Equal("My Book", session["fileName"]!.GetValue<string>());
        Assert.Equal(UploadServer.Chunk, session["chunkSize"]!.GetValue<int>());
        Assert.Equal(0, session["offset"]!.GetValue<long>());

        // The temp file is private and outside every library
        var temp = Path.Combine(server.DataPath, "uploads", id + ".part");
        Assert.True(File.Exists(temp));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(temp));
        }

        using (var first = await PatchAsync(client, id, 0, data.AsMemory(0, UploadServer.Chunk)))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }
        // A wrong offset (a lost response, a second tab): 409 and the offset to resume from
        using (var wrong = await PatchAsync(client, id, 0, data.AsMemory(0, UploadServer.Chunk)))
        {
            Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);
            Assert.Equal(UploadServer.Chunk.ToString(System.Globalization.CultureInfo.InvariantCulture), wrong.Headers.GetValues(UploadService.OffsetHeader).Single());
            Assert.Equal(409, (await TestServer.JsonAsync(new HttpResponseMessage(HttpStatusCode.OK) { Content = wrong.Content }))["status"]!.GetValue<int>());
        }
        using (var ahead = await PatchAsync(client, id, 3 * UploadServer.Chunk, data.AsMemory(0, 10)))
        {
            Assert.Equal(HttpStatusCode.Conflict, ahead.StatusCode);
        }
        // Resume: HEAD tells the offset
        using (var head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, $"{Base}/uploads/{id}"), Ct))
        {
            Assert.Equal(HttpStatusCode.OK, head.StatusCode);
            Assert.Equal(UploadServer.Chunk.ToString(System.Globalization.CultureInfo.InvariantCulture), head.Headers.GetValues(UploadService.OffsetHeader).Single());
        }
        var state = await TestServer.JsonAsync(await client.GetAsync($"{Base}/uploads/{id}", Ct));
        Assert.Equal(UploadServer.Chunk, state["offset"]!.GetValue<long>());
        // Completing too early is refused and keeps the session
        using (var early = await CompleteAsync(client, id))
        {
            Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        }
        // Chunks must be octet streams with an offset
        using (var noOffset = await client.PatchAsync($"{Base}/uploads/{id}", new ByteArrayContent([1]) { Headers = { ContentType = new MediaTypeHeaderValue("application/octet-stream") } }, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, noOffset.StatusCode);
        }
        using (var json = await client.PatchAsync($"{Base}/uploads/{id}?offset={UploadServer.Chunk}", JsonContent.Create(new { a = 1 }), Ct))
        {
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, json.StatusCode);
        }
        // Another user's session does not exist for them
        using (var other = server.WithApiKey(server.Uploader2Key))
        {
            Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(other.GetAsync($"{Base}/uploads/{id}", Ct)));
            Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(PatchAsync(other, id, UploadServer.Chunk, data.AsMemory(UploadServer.Chunk, 10))));
            Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(CompleteAsync(other, id)));
        }

        await SendAllAsync(client, id, data, UploadServer.Chunk);
        using var complete = await CompleteAsync(client, id);
        Assert.Equal(HttpStatusCode.Created, complete.StatusCode);
        var book = await TestServer.JsonAsync(complete);
        var bookId = book["id"]!.GetValue<string>();
        Assert.Equal($"/api/stripwolf/v1/books/{bookId}", complete.Headers.Location!.ToString());
        Assert.Equal("My Book.cbz", book["url"]!.GetValue<string>()); // non-admins see the file name only

        var stored = Path.Combine(server.UploadsPath, "My Series", "My Book.cbz");
        Assert.Equal(data, await File.ReadAllBytesAsync(stored, Ct));
        Assert.False(File.Exists(temp));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(client.GetAsync($"{Base}/uploads/{id}", Ct)));

        await server.WaitForIdleAsync();
        var analyzed = await BookAsync(bookId);
        Assert.Equal("READY", analyzed["media"]!["status"]!.GetValue<string>());
        Assert.Equal(3, analyzed["media"]!["pagesCount"]!.GetValue<int>());
        Assert.Equal(stored, analyzed["url"]!.GetValue<string>());
        var file = await TestServer.JsonAsync(await client.GetAsync($"{Base}/books/{bookId}/file-state", Ct));
        Assert.Equal(server.UploaderId, file["uploadedBy"]!.GetValue<string>());
        Assert.True(file["writable"]!.GetValue<bool>());
        Assert.True(file["canDelete"]!.GetValue<bool>());

        // The folder list offers the new series
        var folders = await TestServer.JsonAsync(await client.GetAsync($"{Base}/libraries/{server.UploadsId}/folders", Ct));
        Assert.Contains("My Series", folders["folders"]!.AsArray().Select(name => name!.GetValue<string>()));

        // The same name again: refused before any byte is sent
        using var again = await StartAsync(client, new { libraryId = server.UploadsId, series = "My Series", fileName = "My Book.cbz", size = data.Length });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Size_and_hash_are_verified()
    {
        using var client = server.Uploader();
        var data = Cbz(2, seed: 20);

        Assert.Equal(HttpStatusCode.BadRequest, await StatusOfAsync(StartAsync(client, new { libraryId = server.UploadsId, fileName = "x.cbz" })));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusOfAsync(StartAsync(client, new { libraryId = server.UploadsId, fileName = "x.cbz", size = 0 })));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusOfAsync(StartAsync(client, new { libraryId = server.UploadsId, fileName = "", size = 10 })));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusOfAsync(StartAsync(client, new { libraryId = server.UploadsId, fileName = "x.cbz", size = 10, xxh128 = "NOT-HEX" })));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await StatusOfAsync(StartAsync(client, new { libraryId = server.UploadsId, fileName = "x.cbz", size = 20L * 1024 * 1024 + 1 })));

        // A wrong hash: 422 and the session is gone
        var session = await StartOkAsync(client, new { libraryId = server.UploadsId, series = "Hashes", fileName = "bad.cbz", size = data.Length, xxh128 = new string('0', 32) });
        var id = session["id"]!.GetValue<string>();
        await SendAllAsync(client, id, data);
        using (var complete = await CompleteAsync(client, id))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, complete.StatusCode);
            Assert.Contains("XXH128", await complete.Content.ReadAsStringAsync(Ct));
        }
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(client.GetAsync($"{Base}/uploads/{id}", Ct)));
        Assert.False(File.Exists(Path.Combine(server.UploadsPath, "Hashes", "bad.cbz")));

        // More bytes than declared: 413, nothing of that chunk is kept
        session = await StartOkAsync(client, new { libraryId = server.UploadsId, series = "Hashes", fileName = "short.cbz", size = 100 });
        id = session["id"]!.GetValue<string>();
        using (var tooMuch = await PatchAsync(client, id, 0, data.AsMemory(0, 101)))
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooMuch.StatusCode);
            Assert.Equal("0", tooMuch.Headers.GetValues(UploadService.OffsetHeader).Single());
        }
        // A chunk over the chunk size
        var big = await StartOkAsync(client, new { libraryId = server.UploadsId, series = "Hashes", fileName = "big.cbz", size = 3 * UploadServer.Chunk });
        using (var oversized = await PatchAsync(client, big["id"]!.GetValue<string>(), 0, new byte[UploadServer.Chunk + 1]))
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);
        }
        Assert.Equal(0, (await TestServer.JsonAsync(await client.GetAsync($"{Base}/uploads/{big["id"]!.GetValue<string>()}", Ct)))["offset"]!.GetValue<long>());
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(client.DeleteAsync($"{Base}/uploads/{big["id"]!.GetValue<string>()}", Ct)));

        // Fewer bytes than declared cannot be completed
        await SendAllAsync(client, id, data.AsSpan(0, 60).ToArray());
        using (var incomplete = await CompleteAsync(client, id))
        {
            Assert.Equal(HttpStatusCode.Conflict, incomplete.StatusCode);
            Assert.Equal("60", incomplete.Headers.GetValues(UploadService.OffsetHeader).Single());
        }
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(client.DeleteAsync($"{Base}/uploads/{id}", Ct)));
        Assert.False(File.Exists(Path.Combine(server.DataPath, "uploads", id + ".part")));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(client.DeleteAsync($"{Base}/uploads/{id}", Ct)));
    }

    [Fact]
    public async Task The_content_decides_not_the_name()
    {
        using var client = server.Uploader();
        async Task<HttpStatusCode> Upload(string name, byte[] data, string series = "Checks")
        {
            var (status, _) = await UploadAsync(client, new { libraryId = server.UploadsId, series, fileName = name, size = data.Length }, data);
            return status;
        }

        var exe = new byte[4096];
        "MZ"u8.CopyTo(exe);
        new Random(1).NextBytes(exe.AsSpan(2));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, await Upload("setup.cbz", exe));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, await Upload("page.cbz", Encoding.UTF8.GetBytes("<!DOCTYPE html><html><script>alert(1)</script></html>")));

        // A zip bomb: one real page and 100 MB of zeros that compress to almost nothing
        using (var buffer = new MemoryStream())
        {
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                using (var page = zip.CreateEntry("001.jpg").Open())
                {
                    page.Write(CoreTestFiles.Jpeg(50, 50));
                }
                using var padding = zip.CreateEntry("data.bin", CompressionLevel.SmallestSize).Open();
                var zeros = new byte[1024 * 1024];
                for (var i = 0; i < 100; i++)
                {
                    padding.Write(zeros);
                }
            }
            var bomb = buffer.ToArray();
            var (bombStatus, bombBody) = await UploadAsync(client, new { libraryId = server.UploadsId, series = "Checks", fileName = "bomb.cbz", size = bomb.Length }, bomb);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, bombStatus);
            Assert.Contains("decompression bomb", bombBody!["message"]!.GetValue<string>());
        }

        // Encrypted archives (a 7z named .cbz, a RAR named .cbr)
        var encrypted = await File.ReadAllBytesAsync(Fixture("7zip-encrypted.7z"), Ct);
        var (encryptedStatus, encryptedBody) = await UploadAsync(client, new { libraryId = server.UploadsId, series = "Checks", fileName = "secret.cbz", size = encrypted.Length }, encrypted);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, encryptedStatus);
        Assert.Contains("Encrypted", encryptedBody!["message"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await Upload("secret.cbr", await File.ReadAllBytesAsync(Fixture("rar4-encrypted.rar"), Ct)));

        // A ZIP without images
        using (var buffer = new MemoryStream())
        {
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            using (var text = zip.CreateEntry("readme.txt").Open())
            {
                text.Write("no pages"u8);
            }
            Assert.Equal(HttpStatusCode.UnprocessableEntity, await Upload("empty.cbz", buffer.ToArray()));
        }

        // Nothing of the refused files reached the library
        Assert.False(Directory.Exists(Path.Combine(server.UploadsPath, "Checks")));

        // A PDF named .cbz is stored as what it is: a download-only .pdf
        var pdf = Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj << /Type /Catalog >> endobj\ntrailer << /Root 1 0 R >>\n%%EOF\n");
        var (status, book) = await UploadAsync(client, new { libraryId = server.UploadsId, series = "Checks", fileName = "manual.cbz", size = pdf.Length }, pdf);
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal("manual.pdf", book!["url"]!.GetValue<string>());
        Assert.True(File.Exists(Path.Combine(server.UploadsPath, "Checks", "manual.pdf")));
        Assert.False(File.Exists(Path.Combine(server.UploadsPath, "Checks", "manual.cbz")));
        await server.WaitForIdleAsync();
        Assert.Equal("application/pdf", (await BookAsync(book["id"]!.GetValue<string>()))["media"]!["mediaType"]!.GetValue<string>());
    }

    [Fact]
    public async Task Refusals_by_role_access_and_library()
    {
        var data = Cbz(1, seed: 30);
        object Body(string? library) => new { libraryId = library, series = "Refused", fileName = "x.cbz", size = data.Length };

        using (var reader = server.WithApiKey(server.ReaderKey))
        {
            Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(StartAsync(reader, Body(server.UploadsId))));
            Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(reader.GetAsync($"{Base}/libraries/{server.UploadsId}/folders", Ct)));
            var capabilities = await TestServer.JsonAsync(await reader.GetAsync($"{Base}/capabilities", Ct));
            Assert.Empty(capabilities["uploads"]!["libraryIds"]!.AsArray());
        }
        using (var narrow = server.WithApiKey(server.NarrowKey))
        {
            // A library the user cannot see does not exist for them
            Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(StartAsync(narrow, Body(server.UploadsId))));
            Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(narrow.GetAsync($"{Base}/libraries/{server.UploadsId}/folders", Ct)));
        }
        using var client = server.Uploader();
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(StartAsync(client, Body(server.ComicsId))));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(StartAsync(client, Body("0NOPE0000NOPE"))));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(StartAsync(client, Body(null))));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(StartAsync(client, Body("../etc"))));
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOfAsync(server.Anonymous().PostAsJsonAsync($"{Base}/uploads", Body(server.UploadsId), Ct)));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(client.GetAsync($"{Base}/uploads/..%2F..%2Fsecret.key", Ct)));

        var capabilitiesOk = await TestServer.JsonAsync(await client.GetAsync($"{Base}/capabilities", Ct));
        Assert.Equal([server.UploadsId], capabilitiesOk["uploads"]!["libraryIds"]!.AsArray().Select(id => id!.GetValue<string>()));

        // At most 3 open sessions per user
        var ids = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            ids.Add((await StartOkAsync(client, new { libraryId = server.UploadsId, series = "Limit", fileName = $"l{i}.cbz", size = 10 }))["id"]!.GetValue<string>());
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, await StatusOfAsync(StartAsync(client, new { libraryId = server.UploadsId, series = "Limit", fileName = "l4.cbz", size = 10 })));
        foreach (var id in ids)
        {
            Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(client.DeleteAsync($"{Base}/uploads/{id}", Ct)));
        }

        // A file that appears between start and complete is never overwritten
        var a = await StartOkAsync(client, new { libraryId = server.UploadsId, series = "Race", fileName = "same.cbz", size = data.Length });
        var other = Cbz(1, seed: 31);
        var b = await StartOkAsync(client, new { libraryId = server.UploadsId, series = "Race", fileName = "same.cbz", size = other.Length });
        await SendAllAsync(client, a["id"]!.GetValue<string>(), data);
        await SendAllAsync(client, b["id"]!.GetValue<string>(), other);
        Assert.Equal(HttpStatusCode.Created, await StatusOfAsync(CompleteAsync(client, a["id"]!.GetValue<string>())));
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(CompleteAsync(client, b["id"]!.GetValue<string>())));
        Assert.Equal(data, await File.ReadAllBytesAsync(Path.Combine(server.UploadsPath, "Race", "same.cbz"), Ct));
    }

    [Fact]
    public async Task Replacing_a_book_of_a_writable_library_hides_it_and_never_touches_its_file()
    {
        using var owner = server.Uploader();
        var first = await UploadOkAsync(owner, "Replace Me", "Issue 1.cbz", Cbz(4, seed: 40));
        var second = await UploadOkAsync(owner, "Replace Me", "Issue 2.cbz", Cbz(1, seed: 43));
        var a = first["id"]!.GetValue<string>();
        var issue2 = second["id"]!.GetValue<string>();
        var seriesId = first["seriesId"]!.GetValue<string>();
        var folder = Path.Combine(server.UploadsPath, "Replace Me");
        var aPath = Path.Combine(folder, "Issue 1.cbz");
        var aBytes = await File.ReadAllBytesAsync(aPath, Ct);
        await server.WaitForIdleAsync();

        // What the replacement must take over: a user's progress, an edited title and tags, a read list position
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(owner.PatchAsJsonAsync($"/api/stripwolf/v1/books/{a}/read-progress", new { page = 3 }, Ct)));
        using var admin = server.Admin();
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{a}/metadata",
            new { title = "Edited Title", titleLock = true, tags = new[] { "edited" }, tagsLock = true }, Ct)));
        var readList = (await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/readlists",
            new { name = "Replace Me List", bookIds = new[] { issue2, a } }, Ct)))["id"]!.GetValue<string>();

        // Another user with BOOK_REPLACE (not the uploader) may replace it: it never changes the file
        using var other = server.WithApiKey(server.Uploader2Key);
        var state = await TestServer.JsonAsync(await other.GetAsync($"{Base}/books/{a}/file-state", Ct));
        Assert.True(state["canReplace"]!.GetValue<bool>());
        Assert.False(state["canDelete"]!.GetValue<bool>());

        // No library, no series: the original's library and folder; its own name is taken, so the new file gets a free one
        var (status, body) = await UploadAsync(other, new { replacesBookId = a, fileName = "Issue 1.cbz", size = Cbz(2, seed: 41).Length }, Cbz(2, seed: 41));
        Assert.Equal(HttpStatusCode.Created, status);
        var b = body!["id"]!.GetValue<string>();
        Assert.NotEqual(a, b);
        Assert.Equal(seriesId, body["seriesId"]!.GetValue<string>());
        Assert.Equal(aBytes, await File.ReadAllBytesAsync(aPath, Ct));
        Assert.Equal(Cbz(2, seed: 41), await File.ReadAllBytesAsync(Path.Combine(folder, "Issue 1 (2).cbz"), Ct));
        await server.WaitForIdleAsync();

        // The replacement takes the original's place; the original is hidden but answers by id
        Assert.Equal([b, issue2], await BookIdsOfSeriesAsync(owner, seriesId));
        Assert.Equal(2, (await SeriesNamedAsync(server.UploadsId, "Replace Me"))["booksCount"]!.GetValue<int>());
        var replacement = await TestServer.JsonAsync(await owner.GetAsync($"/api/stripwolf/v1/books/{b}", Ct));
        Assert.Equal("Edited Title", replacement["metadata"]!["title"]!.GetValue<string>());
        Assert.True(replacement["metadata"]!["titleLock"]!.GetValue<bool>());
        Assert.Equal(["edited"], replacement["metadata"]!["tags"]!.AsArray().Select(t => t!.GetValue<string>()));
        Assert.Equal("1", replacement["metadata"]!["number"]!.GetValue<string>());
        Assert.Equal(1, replacement["metadata"]!["numberSort"]!.GetValue<double>());
        Assert.Equal("2", (await BookAsync(issue2))["metadata"]!["number"]!.GetValue<string>());
        // 3 of 4 pages read; the new file has 2: clamped, not completed
        Assert.Equal(2, replacement["readProgress"]!["page"]!.GetValue<int>());
        Assert.False(replacement["readProgress"]!["completed"]!.GetValue<bool>());
        var listBooks = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/readlists/{readList}/books?unpaged=true", Ct));
        Assert.Equal([issue2, b], Ids(listBooks["content"]));
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(owner.GetAsync($"/api/stripwolf/v1/books/{a}", Ct)));
        Assert.Equal(b, (await TestServer.JsonAsync(await owner.GetAsync($"{Base}/books/{a}/file-state", Ct)))["supersededBy"]!.GetValue<string>());
        Assert.Equal(a, (await TestServer.JsonAsync(await owner.GetAsync($"{Base}/books/{b}/file-state", Ct)))["supersedes"]!.GetValue<string>());
        Assert.Contains(a, Ids((await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/books?superseded=true&unpaged=true", Ct)))["content"]));
        // The hidden book is replaced through its replacement
        Assert.False((await TestServer.JsonAsync(await owner.GetAsync($"{Base}/books/{a}/file-state", Ct)))["canReplace"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(StartAsync(owner, new { replacesBookId = a, fileName = "x.cbz", size = 10 })));

        // A chain: B replaced by C hides both A and B
        var c = (await UploadOkAsync(owner, null, "Issue 1.cbz", Cbz(3, seed: 44), replaces: b))["id"]!.GetValue<string>();
        Assert.True(File.Exists(Path.Combine(folder, "Issue 1 (3).cbz")));
        await server.WaitForIdleAsync();
        Assert.Equal([c, issue2], await BookIdsOfSeriesAsync(owner, seriesId));
        Assert.Equal("Edited Title", (await BookAsync(c))["metadata"]!["title"]!.GetValue<string>());
        Assert.Equal(2, (await TestServer.JsonAsync(await owner.GetAsync($"/api/stripwolf/v1/books/{c}", Ct)))["readProgress"]!["page"]!.GetValue<int>());
        Assert.Equal([issue2, c], Ids((await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/readlists/{readList}/books?unpaged=true", Ct)))["content"]));
        var hidden = Ids((await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/books?superseded=true&unpaged=true", Ct)))["content"]);
        Assert.Contains(a, hidden);
        Assert.Contains(b, hidden);

        // Deleting the newest brings back the one it replaced (B), the first stays hidden
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(owner.DeleteAsync($"{Base}/books/{c}", Ct)));
        Assert.Equal([b, issue2], await BookIdsOfSeriesAsync(owner, seriesId));

        // An admin deletes a hidden middle book: its replacement now replaces the first one, which stays hidden
        var d = (await UploadOkAsync(owner, null, "Issue 1.cbz", Cbz(2, seed: 45), replaces: b))["id"]!.GetValue<string>();
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(admin.DeleteAsync($"{Base}/books/{b}", Ct)));
        Assert.Equal([d, issue2], await BookIdsOfSeriesAsync(owner, seriesId));
        Assert.Equal(a, (await TestServer.JsonAsync(await owner.GetAsync($"{Base}/books/{d}/file-state", Ct)))["supersedes"]!.GetValue<string>());

        // Deleting the last replacement brings the first book back, at its place; its file was never touched
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(owner.DeleteAsync($"{Base}/books/{d}", Ct)));
        Assert.Equal([a, issue2], await BookIdsOfSeriesAsync(owner, seriesId));
        Assert.Equal("1", (await BookAsync(a))["metadata"]!["number"]!.GetValue<string>());
        Assert.Equal(aBytes, await File.ReadAllBytesAsync(aPath, Ct));
        Assert.Equal(["Issue 1.cbz", "Issue 2.cbz"], Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));

        // A rescan keeps everything
        Assert.Equal(HttpStatusCode.Accepted, await StatusOfAsync(admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{server.UploadsId}/scan", null, Ct)));
        await server.WaitForIdleAsync();
        Assert.Equal([a, issue2], await BookIdsOfSeriesAsync(owner, seriesId));
    }

    [Fact]
    public async Task A_same_named_file_is_never_a_replacement()
    {
        using var client = server.Uploader();
        var data = Cbz(2, seed: 130);
        var first = await UploadOkAsync(client, "Same Name", "Vol 1.cbz", data);
        var id = first["id"]!.GetValue<string>();
        var path = Path.Combine(server.UploadsPath, "Same Name", "Vol 1.cbz");

        // The same name in the same series folder: refused, nothing hidden or overwritten
        var again = Cbz(3, seed: 131);
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(StartAsync(client, new { libraryId = server.UploadsId, series = "Same Name", fileName = "Vol 1.cbz", size = again.Length })));
        using (var form = new MultipartFormDataContent { { new StringContent("Same Name"), "series" }, { new ByteArrayContent(again), "file", "Vol 1.cbz" } })
        {
            Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(client.PostAsync($"{Base}/libraries/{server.UploadsId}/books", form, Ct)));
        }
        Assert.Equal(data, await File.ReadAllBytesAsync(path, Ct));

        // The same name in another folder is simply another book
        var elsewhere = await UploadOkAsync(client, "Other Folder", "Vol 1.cbz", again);
        var otherId = elsewhere["id"]!.GetValue<string>();
        Assert.NotEqual(id, otherId);
        Assert.Equal([id], await BookIdsOfSeriesAsync(client, first["seriesId"]!.GetValue<string>()));
        Assert.Equal([otherId], await BookIdsOfSeriesAsync(client, elsewhere["seriesId"]!.GetValue<string>()));
        foreach (var book in new[] { id, otherId })
        {
            var state = await TestServer.JsonAsync(await client.GetAsync($"{Base}/books/{book}/file-state", Ct));
            Assert.Null(state["supersedes"]);
            Assert.Null(state["supersededBy"]);
        }

        // A file named like a book of the read-only library, in a folder named like its series: the original stays listed
        var alphaId = (await SeriesNamedAsync(server.ComicsId, "Alpha"))["id"]!.GetValue<string>();
        using var admin = server.Admin();
        var originals = await BookIdsOfSeriesAsync(admin, alphaId);
        var originalName = Path.GetFileName((await BookAsync(originals[^1]))["url"]!.GetValue<string>());
        var lookalike = await UploadOkAsync(client, "Alpha", originalName, Cbz(1, seed: 132));
        Assert.Equal(originals, await BookIdsOfSeriesAsync(admin, alphaId));
        Assert.Null((await TestServer.JsonAsync(await client.GetAsync($"{Base}/books/{lookalike["id"]!.GetValue<string>()}/file-state", Ct)))["supersedes"]);
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(client.DeleteAsync($"{Base}/books/{lookalike["id"]!.GetValue<string>()}", Ct)));
    }

    [Fact]
    public async Task Superseding_a_book_of_a_read_only_library_hides_the_original_until_the_replacement_is_deleted()
    {
        var alpha = await SeriesNamedAsync(server.ComicsId, "Alpha");
        var alphaId = alpha["id"]!.GetValue<string>();
        using var admin = server.Admin();
        var originals = await BookIdsOfSeriesAsync(admin, alphaId);
        var originalId = originals[0];
        var originalPath = (await BookAsync(originalId))["url"]!.GetValue<string>();
        var originalBytes = await File.ReadAllBytesAsync(originalPath, Ct);

        using var client = server.Uploader();
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(client.PatchAsJsonAsync($"/api/stripwolf/v1/books/{originalId}/read-progress", new { page = 2 }, Ct)));
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(client.PutAsJsonAsync("/api/stripwolf/v1/reading-marks", new { items = new[] { new { mark = "wantToRead", set = true, bookId = originalId } } }, Ct)));
        var cursor = await CursorAsync(client);

        // A read-only original needs a writable target library
        Assert.Equal(HttpStatusCode.BadRequest, await StatusOfAsync(StartAsync(client, new { replacesBookId = originalId, fileName = "a.cbz", size = 10 })));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(StartAsync(client, new { libraryId = server.UploadsId, replacesBookId = "0NOPE0000NOPE", fileName = "a.cbz", size = 10 })));

        (await client.PutAsJsonAsync($"/api/stripwolf/v1/books/{originalId}/bookmarks/3", new { note = "end" }, Ct)).EnsureSuccessStatusCode();

        // Same page count (3): the progress carries over completely; no series given: the original's folder name
        var replacement = await UploadOkAsync(client, null, "Alpha 001 (fixed).cbz", Cbz(3, seed: 50), replaces: originalId, libraryId: server.UploadsId);
        var replacementId = replacement["id"]!.GetValue<string>();
        Assert.NotEqual(originalId, replacementId);
        Assert.True(File.Exists(Path.Combine(server.UploadsPath, "Alpha", "Alpha 001 (fixed).cbz")));
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(originalPath, Ct));
        Assert.Equal(2, replacement["readProgress"]!["page"]!.GetValue<int>());
        // what the reader marked and read goes along too
        var newId = replacement["id"]!.GetValue<string>();
        Assert.Equal(newId, (await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/reading-marks", Ct)))[0]!["bookId"]!.GetValue<string>());
        Assert.Equal(newId, (await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/reading-history", Ct)))["content"]![0]!["book"]!["id"]!.GetValue<string>());
        var carried = await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/books/{replacement["id"]!.GetValue<string>()}/bookmarks", Ct));
        Assert.Equal("end", Assert.Single(carried.AsArray())!["note"]!.GetValue<string>());

        // A second replacement of the same original is refused (replace the replacement instead)
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(StartAsync(client, new { libraryId = server.UploadsId, replacesBookId = originalId, fileName = "b.cbz", size = 10 })));

        // Hidden from lists, search, on-deck and sync; still reachable by id
        Assert.DoesNotContain(originalId, await BookIdsOfSeriesAsync(client, alphaId));
        Assert.DoesNotContain(originalId, Ids((await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]));
        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(client.GetAsync($"/api/stripwolf/v1/books/{originalId}", Ct)));
        Assert.Equal(1, (await SeriesNamedAsync(server.ComicsId, "Alpha"))["booksCount"]!.GetValue<int>());
        var superseded = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/books?superseded=true&unpaged=true", Ct));
        Assert.Equal([originalId], Ids(superseded["content"]));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(client.GetAsync("/api/stripwolf/v1/books?superseded=true", Ct)));
        var changes = await ChangesAsync(client, cursor);
        Assert.Contains(originalId, Ids(changes["deleted"]!["books"]));
        Assert.Contains(replacementId, Ids(changes["books"]));
        Assert.DoesNotContain(originalId, Ids(changes["books"]));
        var full = await TestServer.JsonAsync(await client.GetAsync($"{Base}/sync?limit=5000", Ct));
        Assert.DoesNotContain(originalId, Ids(full["books"]));

        // The links, both ways
        var originalFile = await TestServer.JsonAsync(await client.GetAsync($"{Base}/books/{originalId}/file-state", Ct));
        Assert.Equal(replacementId, originalFile["supersededBy"]!.GetValue<string>());
        Assert.False(originalFile["writable"]!.GetValue<bool>());
        Assert.False(originalFile["canDelete"]!.GetValue<bool>());
        Assert.False(originalFile["canReplace"]!.GetValue<bool>());
        Assert.Equal(originalId, (await TestServer.JsonAsync(await client.GetAsync($"{Base}/books/{replacementId}/file-state", Ct)))["supersedes"]!.GetValue<string>());

        // A user who cannot see the writable library keeps seeing the original
        using (var narrow = server.WithApiKey(server.NarrowKey))
        {
            Assert.Contains(originalId, await BookIdsOfSeriesAsync(narrow, alphaId));
        }

        // Rescans of both libraries change nothing
        Assert.Equal(HttpStatusCode.Accepted, await StatusOfAsync(admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{server.ComicsId}/scan", null, Ct)));
        Assert.Equal(HttpStatusCode.Accepted, await StatusOfAsync(admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{server.UploadsId}/scan", null, Ct)));
        await server.WaitForIdleAsync();
        Assert.DoesNotContain(originalId, await BookIdsOfSeriesAsync(client, alphaId));

        // Deleting the replacement brings the original back (and its file stays untouched)
        cursor = await CursorAsync(client);
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(client.DeleteAsync($"{Base}/books/{replacementId}", Ct)));
        Assert.False(Directory.Exists(Path.Combine(server.UploadsPath, "Alpha")));
        Assert.Contains(originalId, await BookIdsOfSeriesAsync(client, alphaId));
        Assert.Equal(2, (await SeriesNamedAsync(server.ComicsId, "Alpha"))["booksCount"]!.GetValue<int>());
        changes = await ChangesAsync(client, cursor);
        Assert.Contains(replacementId, Ids(changes["deleted"]!["books"]));
        Assert.Contains(originalId, Ids(changes["books"]));
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(originalPath, Ct));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(client.GetAsync($"/api/stripwolf/v1/books/{replacementId}", Ct)));
    }

    [Fact]
    public async Task Superseding_with_another_page_count_clamps_the_page()
    {
        var beta = await SeriesNamedAsync(server.ComicsId, "Beta");
        using var admin = server.Admin();
        var originalId = (await BookIdsOfSeriesAsync(admin, beta["id"]!.GetValue<string>()))[0];
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{originalId}/read-progress", new { completed = true }, Ct)));
        using var client = server.Uploader();
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(client.PatchAsJsonAsync($"/api/stripwolf/v1/books/{originalId}/read-progress", new { page = 1 }, Ct)));

        // The admin uploads (admins have the upload right implicitly)
        var replacement = await UploadOkAsync(admin, "Beta Fixed", "Beta 01.cbz", Cbz(3, seed: 60), replaces: originalId, libraryId: server.UploadsId);
        var replacementId = replacement["id"]!.GetValue<string>();
        Assert.True(replacement["readProgress"]!["completed"]!.GetValue<bool>());
        Assert.Equal(3, replacement["readProgress"]!["page"]!.GetValue<int>());
        // The uploader was on page 1 of a 2-page book: page 1 of the 3-page book, not completed
        var progress = (await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/books/{replacementId}", Ct)))["readProgress"]!;
        Assert.Equal(1, progress["page"]!.GetValue<int>());
        Assert.False(progress["completed"]!.GetValue<bool>());

        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(admin.DeleteAsync($"{Base}/books/{replacementId}", Ct)));
    }

    [Fact]
    public async Task Delete_rules()
    {
        using var client = server.Uploader();
        var book = await UploadOkAsync(client, "Deletable", "One.cbz", Cbz(1, seed: 70));
        var id = book["id"]!.GetValue<string>();
        var keep = await UploadOkAsync(client, "Deletable", "Two.cbz", Cbz(1, seed: 71));

        var readOnlyBook = (await BookIdsOfSeriesAsync(client, (await SeriesNamedAsync(server.ComicsId, "Alpha"))["id"]!.GetValue<string>())).Last();
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(client.DeleteAsync($"{Base}/books/{readOnlyBook}", Ct)));
        using (var admin = server.Admin())
        {
            Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(admin.DeleteAsync($"{Base}/books/{readOnlyBook}", Ct)));
        }
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(client.DeleteAsync($"{Base}/books/0NOPE0000NOPE", Ct)));
        using (var reader = server.WithApiKey(server.ReaderKey))
        {
            Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(reader.DeleteAsync($"{Base}/books/{id}", Ct)));
        }
        using (var narrow = server.WithApiKey(server.NarrowKey))
        {
            Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(narrow.DeleteAsync($"{Base}/books/{id}", Ct)));
        }
        using (var other = server.WithApiKey(server.Uploader2Key))
        {
            Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(other.DeleteAsync($"{Base}/books/{id}", Ct)));
        }
        // Komga's file deletion stays unimplemented
        Assert.NotEqual(HttpStatusCode.NoContent, await StatusOfAsync(client.DeleteAsync($"/api/stripwolf/v1/books/{id}/file", Ct)));

        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(client.DeleteAsync($"{Base}/books/{id}", Ct)));
        Assert.False(File.Exists(Path.Combine(server.UploadsPath, "Deletable", "One.cbz")));
        Assert.True(File.Exists(Path.Combine(server.UploadsPath, "Deletable", "Two.cbz")));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(client.GetAsync($"/api/stripwolf/v1/books/{id}", Ct)));

        // Admins may delete anyone's upload
        using (var admin = server.Admin())
        {
            Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(admin.DeleteAsync($"{Base}/books/{keep["id"]!.GetValue<string>()}", Ct)));
        }
        Assert.False(Directory.Exists(Path.Combine(server.UploadsPath, "Deletable")));
    }

    [Fact]
    public async Task The_check_finds_the_same_file_isbn_or_barcode_before_an_upload()
    {
        using var client = server.Uploader();
        var path = Path.Combine(server.Root, "check.cbz");
        CoreTestFiles.WriteZip(path, [
            ("01.jpg", CoreTestFiles.Jpeg(300, 450)),
            ("ComicInfo.xml", Encoding.UTF8.GetBytes("<ComicInfo><Series>Checked</Series><Number>1</Number><GTIN>978-90-7654-321-5</GTIN></ComicInfo>")),
        ]);
        var data = await File.ReadAllBytesAsync(path, Ct);
        var hash = Hash(data);

        async Task<JsonArray> CheckAsync(HttpClient caller, object body)
        {
            using var response = await caller.PostAsJsonAsync($"{Base}/uploads/check", body, Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
            Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            return (await TestServer.JsonAsync(response))["duplicates"]!.AsArray();
        }
        static List<string> Reasons(JsonNode entry) => entry["reasons"]!.AsArray().Select(reason => reason!.GetValue<string>()).ToList();

        Assert.Empty(await CheckAsync(client, new { xxh128 = hash, isbn = "9789076543215" }));

        var book = await UploadOkAsync(client, "Checked", "Checked 01.cbz", data);
        var bookId = book["id"]!.GetValue<string>();
        await server.WaitForIdleAsync();

        // the same file
        var byFile = Assert.Single(await CheckAsync(client, new { xxh128 = hash.ToUpperInvariant() }));
        Assert.Equal(["FILE"], Reasons(byFile!));
        Assert.Equal(bookId, byFile!["book"]!["id"]!.GetValue<string>());
        Assert.Equal("Checked", byFile["book"]!["seriesTitle"]!.GetValue<string>());
        // the same ISBN, written as ISBN-10, or as the barcode number
        Assert.Equal(["ISBN"], Reasons((await CheckAsync(client, new { isbn = "90-7654-321-6", xxh128 = Hash([1, 2, 3]) })).Single()!));
        Assert.Equal(["ISBN"], Reasons((await CheckAsync(client, new { gtin = "9789076543215" })).Single()!));
        // both: one entry with both reasons, the file first
        Assert.Equal(["FILE", "ISBN"], Reasons((await CheckAsync(client, new { xxh128 = hash, isbn = "9789076543215" })).Single()!));
        // nothing usable, or nothing known
        Assert.Empty(await CheckAsync(client, new { xxh128 = "not a hash", isbn = "9789076543216", gtin = "12345" }));
        Assert.Empty(await CheckAsync(client, new { isbn = "9789076543994" }));
        // only books the caller sees count, and the check needs the UPLOAD role
        using (var narrow = server.WithApiKey(server.NarrowKey))
        {
            Assert.Empty(await CheckAsync(narrow, new { xxh128 = hash, isbn = "9789076543215" }));
        }
        using (var reader = server.WithApiKey(server.ReaderKey))
        {
            Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(reader.PostAsJsonAsync($"{Base}/uploads/check", new { xxh128 = hash }, Ct)));
        }
        // a deleted book is no longer a duplicate
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(client.DeleteAsync($"{Base}/books/{bookId}", Ct)));
        Assert.Empty(await CheckAsync(client, new { xxh128 = hash, isbn = "9789076543215" }));

        // filed automatically, the server fills in the ComicInfo.xml (its page count), so the stored file differs from the uploaded
        // one: the book is still found by the hash of the file the client has
        var autoPath = Path.Combine(server.Root, "check-auto.cbz");
        CoreTestFiles.WriteZip(autoPath, [
            ("01.jpg", CoreTestFiles.Jpeg(310, 450)),
            ("ComicInfo.xml", Encoding.UTF8.GetBytes("<ComicInfo><Series>Checked Auto</Series><Number>2</Number></ComicInfo>")),
        ]);
        var autoData = await File.ReadAllBytesAsync(autoPath, Ct);
        var autoBook = await UploadOkAsync(client, null, "Checked Auto 02.cbz", autoData);
        await server.WaitForIdleAsync();
        Assert.NotEqual(Hash(autoData), (await BookAsync(autoBook["id"]!.GetValue<string>()))["fileHash"]!.GetValue<string>());
        var byReceived = Assert.Single(await CheckAsync(client, new { xxh128 = Hash(autoData) }));
        Assert.Equal(["FILE"], Reasons(byReceived!));
        Assert.Equal(autoBook["id"]!.GetValue<string>(), byReceived!["book"]!["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Multipart_upload()
    {
        using var client = server.Uploader();
        var data = Cbz(2, seed: 80);
        MultipartFormDataContent Form(string? series, byte[]? file, string name = "../Direct.cbz")
        {
            var form = new MultipartFormDataContent();
            if (series is not null)
            {
                form.Add(new StringContent(series), "series");
            }
            if (file is not null)
            {
                form.Add(new ByteArrayContent(file), "file", name);
            }
            return form;
        }

        using (var response = await client.PostAsync($"{Base}/libraries/{server.UploadsId}/books", Form("Direct Series", data), Ct))
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var book = await TestServer.JsonAsync(response);
            Assert.Equal("Direct.cbz", book["url"]!.GetValue<string>());
        }
        Assert.Equal(data, await File.ReadAllBytesAsync(Path.Combine(server.UploadsPath, "Direct Series", "Direct.cbz"), Ct));
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(client.PostAsync($"{Base}/libraries/{server.UploadsId}/books", Form("Direct Series", data), Ct)));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusOfAsync(client.PostAsync($"{Base}/libraries/{server.UploadsId}/books", Form("Direct Series", null), Ct)));
        Assert.Equal(HttpStatusCode.Conflict, await StatusOfAsync(client.PostAsync($"{Base}/libraries/{server.ComicsId}/books", Form("X", data), Ct)));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, await StatusOfAsync(client.PostAsync($"{Base}/libraries/{server.UploadsId}/books", Form("X", "MZ not a comic"u8.ToArray(), "x.cbz"), Ct)));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, await StatusOfAsync(client.PostAsync($"{Base}/libraries/{server.UploadsId}/books", new ByteArrayContent(data), Ct)));
        using (var reader = server.WithApiKey(server.ReaderKey))
        {
            Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(reader.PostAsync($"{Base}/libraries/{server.UploadsId}/books", Form("X", data), Ct)));
        }
        // Larger than the limit: refused from Content-Length, before reading the body
        using (var huge = new HttpRequestMessage(HttpMethod.Post, $"{Base}/libraries/{server.UploadsId}/books"))
        {
            var form = Form("X", new byte[1024]);
            huge.Content = form;
            await form.LoadIntoBufferAsync(Ct);
            form.Headers.ContentLength = 21L * 1024 * 1024;
            using var response = await client.SendAsync(huge, Ct);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        }
        // No temp file is left over
        Assert.Empty(Directory.GetFiles(Path.Combine(server.DataPath, "uploads"), "direct-*"));
    }

    [Fact]
    public async Task Replacing_a_book_needs_the_book_replace_role()
    {
        // The plain uploader (UPLOAD only) may upload new books ...
        using var plain = server.WithApiKey(server.PlainUploaderKey);
        var own = await UploadOkAsync(plain, "Plain Uploads", "Mine.cbz", Cbz(2, seed: 110));
        var ownId = own["id"]!.GetValue<string>();
        var alpha = await SeriesNamedAsync(server.ComicsId, "Alpha");
        using var admin = server.Admin();
        var originalId = (await BookIdsOfSeriesAsync(admin, alpha["id"]!.GetValue<string>()))[0];
        var data = Cbz(2, seed: 111);

        // ... but neither replace its own upload in place nor supersede a book of a read-only library: 403 with Komga's error body
        foreach (var (replaces, libraryId) in new[] { (ownId, (string?)null), (originalId, server.UploadsId) })
        {
            using var response = await StartAsync(plain, new { libraryId, replacesBookId = replaces, fileName = "x.cbz", size = data.Length });
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            var error = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!;
            Assert.Equal(403, error["status"]!.GetValue<int>());
            Assert.Contains("BOOK_REPLACE", error["message"]!.GetValue<string>());
        }
        // An unknown book answers 403 too (the role is checked before the book is looked up)
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(StartAsync(plain, new { libraryId = server.UploadsId, replacesBookId = "0NOPE0000NOPE", fileName = "x.cbz", size = 10 })));

        // The multipart path refuses it the same way, and nothing is stored
        foreach (var replaces in new[] { ownId, originalId })
        {
            using var form = new MultipartFormDataContent { { new StringContent(replaces), "replacesBookId" }, { new ByteArrayContent(data), "file", "x.cbz" } };
            using var response = await plain.PostAsync($"{Base}/libraries/{server.UploadsId}/books", form, Ct);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Contains("BOOK_REPLACE", JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!["message"]!.GetValue<string>());
        }
        Assert.Empty(Directory.GetFiles(Path.Combine(server.DataPath, "uploads"), "direct-*"));
        Assert.Single(Directory.GetFiles(Path.Combine(server.UploadsPath, "Plain Uploads")));
        Assert.False(Directory.Exists(Path.Combine(server.UploadsPath, "Alpha")));
        Assert.Contains(originalId, await BookIdsOfSeriesAsync(admin, alpha["id"]!.GetValue<string>()));

        // The file state does not offer it; deleting the own upload stays allowed
        foreach (var id in new[] { ownId, originalId })
        {
            Assert.False((await TestServer.JsonAsync(await plain.GetAsync($"{Base}/books/{id}/file-state", Ct)))["canReplace"]!.GetValue<bool>());
        }
        Assert.True((await TestServer.JsonAsync(await plain.GetAsync($"{Base}/books/{ownId}/file-state", Ct)))["canDelete"]!.GetValue<bool>());
        Assert.True((await TestServer.JsonAsync(await admin.GetAsync($"{Base}/books/{ownId}/file-state", Ct)))["canReplace"]!.GetValue<bool>());

        // BOOK_REPLACE without UPLOAD is not enough either
        var (replaceOnlyKey, _) = await server.UserAsync(admin, "replace-only@example.com", ["BOOK_REPLACE"], null);
        using (var replaceOnly = server.WithApiKey(replaceOnlyKey))
        {
            Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(StartAsync(replaceOnly, new { libraryId = server.UploadsId, replacesBookId = originalId, fileName = "x.cbz", size = 10 })));
            Assert.False((await TestServer.JsonAsync(await replaceOnly.GetAsync($"{Base}/books/{originalId}/file-state", Ct)))["canReplace"]!.GetValue<bool>());
        }
    }

    [Fact]
    public async Task The_book_replace_role_is_checked_again_at_completion()
    {
        using var admin = server.Admin();
        var (key, userId) = await server.UserAsync(admin, "revoked-replacer@example.com", ["UPLOAD", "BOOK_REPLACE"], null);
        using var client = server.WithApiKey(key);
        var book = await UploadOkAsync(client, "Revoked", "Issue 1.cbz", Cbz(2, seed: 120));
        var id = book["id"]!.GetValue<string>();
        var original = await File.ReadAllBytesAsync(Path.Combine(server.UploadsPath, "Revoked", "Issue 1.cbz"), Ct);
        Assert.True((await TestServer.JsonAsync(await client.GetAsync($"{Base}/books/{id}/file-state", Ct)))["canReplace"]!.GetValue<bool>());

        var data = Cbz(3, seed: 121);
        var session = await StartOkAsync(client, new { replacesBookId = id, fileName = "x.cbz", size = data.Length });
        var sessionId = session["id"]!.GetValue<string>();
        await SendAllAsync(client, sessionId, data);

        // The admin takes the right away while the upload runs: complete refuses it and ends the session
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/users/{userId}", new { roles = new[] { "UPLOAD" } }, Ct)));
        using (var response = await CompleteAsync(client, sessionId))
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Contains("BOOK_REPLACE", JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!["message"]!.GetValue<string>());
        }
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(client.GetAsync($"{Base}/uploads/{sessionId}", Ct)));
        Assert.Equal(original, await File.ReadAllBytesAsync(Path.Combine(server.UploadsPath, "Revoked", "Issue 1.cbz"), Ct));
        Assert.False((await TestServer.JsonAsync(await client.GetAsync($"{Base}/books/{id}/file-state", Ct)))["canReplace"]!.GetValue<bool>());
    }

    [Fact]
    public async Task New_users_do_not_get_the_book_replace_role_and_it_round_trips()
    {
        using var admin = server.Admin();
        static List<string> Roles(JsonNode user) => user["roles"]!.AsArray().Select(role => role!.GetValue<string>()).ToList();

        // Not granted when roles are omitted, nor with UPLOAD alone
        var bare = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/users", new { email = "bare@example.com", password = "user-password-1" }, Ct));
        Assert.DoesNotContain("BOOK_REPLACE", Roles(bare));
        var uploader = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/users", new { email = "roundtrip@example.com", password = "user-password-1", roles = new[] { "UPLOAD" } }, Ct));
        Assert.Equal(["UPLOAD", "USER"], Roles(uploader).Order());
        var id = uploader["id"]!.GetValue<string>();

        // Granted and taken away through the user API (case-insensitive like the other roles)
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/users/{id}", new { roles = new[] { "UPLOAD", "book_replace" } }, Ct)));
        var users = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/users", Ct))).AsArray();
        Assert.Equal(["BOOK_REPLACE", "UPLOAD", "USER"], Roles(users.Single(user => user!["id"]!.GetValue<string>() == id)!).Order());
        using (var basic = server.WithBasic("roundtrip@example.com", "user-password-1"))
        {
            Assert.Contains("BOOK_REPLACE", Roles(await TestServer.JsonAsync(await basic.GetAsync("/api/stripwolf/v1/users/me", Ct))));
        }
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/users/{id}", new { roles = new[] { "UPLOAD" } }, Ct)));
        users = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/users", Ct))).AsArray();
        Assert.DoesNotContain("BOOK_REPLACE", Roles(users.Single(user => user!["id"]!.GetValue<string>() == id)!));

        // Created with it
        var granted = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/users", new { email = "granted@example.com", password = "user-password-1", roles = new[] { "UPLOAD", "BOOK_REPLACE" } }, Ct));
        Assert.Contains("BOOK_REPLACE", Roles(granted));
    }

    [Fact]
    public async Task Cookie_requests_need_the_csrf_header()
    {
        using var signIn = server.WithBasic(TestServer.AdminEmail, TestServer.AdminPassword);
        signIn.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
        using var me = await signIn.GetAsync("/api/stripwolf/v1/users/me", Ct);
        var cookie = me.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        using var browser = server.Anonymous();
        browser.DefaultRequestHeaders.Add("Cookie", cookie);
        var data = Cbz(1, seed: 90);
        var body = new { libraryId = server.UploadsId, series = "Csrf", fileName = "c.cbz", size = data.Length };
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOfAsync(browser.PostAsJsonAsync($"{Base}/uploads", body, Ct)));
        browser.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
        var session = await StartOkAsync(browser, body);
        Assert.Equal(HttpStatusCode.NoContent, await StatusOfAsync(browser.DeleteAsync($"{Base}/uploads/{session["id"]!.GetValue<string>()}", Ct)));
    }

    [Fact]
    public async Task Writable_library_roots_are_validated()
    {
        using var admin = server.Admin();
        // A read-only library needs an existing folder; a writable one may create it when the parent exists
        Assert.Equal(HttpStatusCode.BadRequest, await StatusOfAsync(admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Missing", root = Path.Combine(server.Root, "missing") }, Ct)));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusOfAsync(admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Deep", root = Path.Combine(server.Root, "no", "parent"), writable = true }, Ct)));
        Assert.False(Directory.Exists(Path.Combine(server.Root, "no")));
        // Inside the data folder: never
        Assert.Equal(HttpStatusCode.BadRequest, await StatusOfAsync(admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Data", root = Path.Combine(server.DataPath, "library"), writable = true }, Ct)));
        Assert.False(Directory.Exists(Path.Combine(server.DataPath, "library")));

        var library = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/libraries/{server.UploadsId}", Ct));
        Assert.True(library["writable"]!.GetValue<bool>());
        Assert.False((await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/libraries/{server.ComicsId}", Ct)))["writable"]!.GetValue<bool>());

        if (!OperatingSystem.IsWindows() && Environment.UserName != "root")
        {
            var locked = Path.Combine(server.Root, "locked");
            Directory.CreateDirectory(locked);
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            Assert.Equal(HttpStatusCode.BadRequest, await StatusOfAsync(admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Locked", root = locked, writable = true }, Ct)));
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}

/// <summary>Upload tests that need a server of their own (expiry, restart, a full disk)</summary>
public class UploadLifecycleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(string Key, string LibraryId)> SetUpAsync(TestServer server)
    {
        var key = await UploadServer.ClaimAndKeyAsync(server);
        using var admin = server.WithApiKey(key);
        var library = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Uploads", root = Path.Combine(server.Root, "uploads-library"), writable = true }, Ct));
        return (key, library["id"]!.GetValue<string>());
    }

    private static async Task<HttpResponseMessage> PatchAsync(HttpClient client, string id, long offset, byte[] data)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/stripwolf/v1/uploads/{id}?offset={offset}") { Content = new ByteArrayContent(data) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return await client.SendAsync(request, Ct);
    }

    /// <summary>Uploads a small file in one go; the status and body of complete</summary>
    private static async Task<(HttpStatusCode Status, JsonNode? Body)> UploadSmallAsync(HttpClient client, object start, byte[] data)
    {
        var session = await TestServer.JsonAsync(await client.PostAsJsonAsync("/api/stripwolf/v1/uploads", start, Ct));
        var id = session["id"]!.GetValue<string>();
        for (var offset = 0; offset < data.Length; offset += UploadServer.Chunk)
        {
            (await PatchAsync(client, id, offset, data[offset..Math.Min(data.Length, offset + UploadServer.Chunk)])).EnsureSuccessStatusCode();
        }
        using var complete = await client.PostAsync($"/api/stripwolf/v1/uploads/{id}/complete", null, Ct);
        var text = await complete.Content.ReadAsStringAsync(Ct);
        return (complete.StatusCode, text.Length > 0 ? JsonNode.Parse(text) : null);
    }

    [Fact]
    public async Task Uploads_into_a_read_only_library_land_in_its_write_folder_and_join_its_series()
    {
        using var server = new TestServer();
        UploadServer.ConfigureUploads(server);
        var nested = Path.Combine(server.LibraryPath, "Publisher", "Saga");
        Directory.CreateDirectory(nested);
        CoreTestFiles.WriteZip(Path.Combine(nested, "Saga 1.cbz"), [("01.jpg", CoreTestFiles.Jpeg(300, 450))]);
        var key = await UploadServer.ClaimAndKeyAsync(server);
        using var admin = server.WithApiKey(key);
        var writePath = Path.Combine(server.Root, "extra");
        var libraryId = (await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath, writePath, convertToCbz = false }, Ct)))["id"]!
            .GetValue<string>();
        await server.WaitForIdleAsync();
        Assert.Contains(libraryId, (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/capabilities", Ct)))["uploads"]!["libraryIds"]!.AsArray()
            .Select(id => id!.GetValue<string>()));
        async Task<(string Id, List<string> Books)> SeriesAsync(string name)
        {
            var page = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series?library_id={libraryId}&unpaged=true", Ct));
            var series = page["content"]!.AsArray().Single(series => series!["name"]!.GetValue<string>() == name)!;
            var id = series["id"]!.GetValue<string>();
            var books = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series/{id}/books?unpaged=true", Ct));
            return (id, books["content"]!.AsArray().Select(book => book!["name"]!.GetValue<string>()).Order().ToList());
        }
        var (sagaId, sagaBooks) = await SeriesAsync("Saga");
        async Task AssertSagaAsync(string[] expected)
        {
            var (id, books) = await SeriesAsync("Saga");
            Assert.Equal(sagaId, id);
            Assert.Equal(expected, books);
        }
        Assert.Equal(["Saga 1"], sagaBooks);
        var original = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series/{sagaId}/books", Ct)))["content"]![0]!["id"]!.GetValue<string>();

        // an upload into the existing series goes to the same place in the write folder and joins that series
        var data = UploadTests.Cbz(2, seed: 300);
        var (status, body) = await UploadSmallAsync(admin, new { libraryId, series = "Saga", fileName = "Saga 2.cbz", size = data.Length }, data);
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal(data, await File.ReadAllBytesAsync(Path.Combine(writePath, "Publisher", "Saga", "Saga 2.cbz"), Ct));
        Assert.False(File.Exists(Path.Combine(nested, "Saga 2.cbz")));
        var uploaded = body!["id"]!.GetValue<string>();
        await AssertSagaAsync(["Saga 1", "Saga 2"]);
        // a new series is a folder of its own there
        var fresh = UploadTests.Cbz(2, seed: 301);
        (status, body) = await UploadSmallAsync(admin, new { libraryId, series = "Fresh", fileName = "Fresh 1.cbz", size = fresh.Length }, fresh);
        Assert.True(status == HttpStatusCode.Created, body?.ToJsonString());
        Assert.True(File.Exists(Path.Combine(writePath, "Fresh", "Fresh 1.cbz")));
        Assert.Equal(["Fresh 1"], (await SeriesAsync("Fresh")).Books);
        // an upload without a series is placed automatically (never in the write folder's root): the series its file name starts
        // with is joined, named like the import folder names books; a book the server cannot place is a one-shot in a folder of
        // its own (the library has no one-shots folder)
        var second = UploadTests.Cbz(2, seed: 302);
        (status, body) = await UploadSmallAsync(admin, new { libraryId, fileName = "Fresh 2.cbz", size = second.Length }, second);
        Assert.True(status == HttpStatusCode.Created, body?.ToJsonString());
        Assert.True(File.Exists(Path.Combine(writePath, "Fresh", "Fresh 02.cbz")));
        var lonely = UploadTests.Cbz(2, seed: 303);
        (status, body) = await UploadSmallAsync(admin, new { libraryId, fileName = "Lonely Tale.cbz", size = lonely.Length }, lonely);
        Assert.True(status == HttpStatusCode.Created, body?.ToJsonString());
        Assert.True(File.Exists(Path.Combine(writePath, "Lonely Tale", "Lonely Tale.cbz")));
        Assert.Empty(Directory.GetFiles(writePath));
        Assert.Equal(["Fresh 02", "Fresh 1"], (await SeriesAsync("Fresh")).Books);

        // a full scan keeps both halves of the series together, with the same books
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await server.WaitForIdleAsync();
        await AssertSagaAsync(["Saga 1", "Saga 2"]);
        Assert.Equal(["Fresh 02", "Fresh 1"], (await SeriesAsync("Fresh")).Books);
        Assert.Equal(uploaded, (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{uploaded}", Ct)))["id"]!.GetValue<string>());

        // only files in the write folder can be deleted; the root is never touched
        var state = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{uploaded}/file-state", Ct));
        Assert.True(state["writable"]!.GetValue<bool>() && state["canDelete"]!.GetValue<bool>());
        var originalState = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{original}/file-state", Ct));
        Assert.False(originalState["writable"]!.GetValue<bool>() || originalState["canDelete"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/stripwolf/v1/books/{original}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/stripwolf/v1/books/{uploaded}", Ct)).StatusCode);
        Assert.False(File.Exists(Path.Combine(writePath, "Publisher", "Saga", "Saga 2.cbz")));
        Assert.True(File.Exists(Path.Combine(nested, "Saga 1.cbz")));
        await AssertSagaAsync(["Saga 1"]);

        // a replacement of a book of the read-only library goes into the same library by default, next to its series
        (status, body) = await UploadSmallAsync(admin, new { replacesBookId = original, fileName = "Saga 1.cbz", size = data.Length }, data);
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.True(File.Exists(Path.Combine(writePath, "Publisher", "Saga", "Saga 1.cbz")));
        await AssertSagaAsync(["Saga 1"]); // the replacement takes the original's place
        Assert.NotEqual(original, body!["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Many_stored_books_wait_as_one_analysis_of_their_library()
    {
        using var server = new TestServer();
        UploadServer.ConfigureUploads(server);
        Directory.CreateDirectory(server.LibraryPath);
        var key = await UploadServer.ClaimAndKeyAsync(server);
        using var admin = server.WithApiKey(key);
        var libraryId = (await TestServer.JsonAsync(await admin.PostAsJsonAsync($"/api/stripwolf/v1/admin/libraries",
            new { name = "Comics", root = server.LibraryPath, writePath = Path.Combine(server.Root, "extra"), convertToCbz = false }, Ct)))["id"]!.GetValue<string>();
        await server.WaitForIdleAsync();
        async Task<int> HistoryAsync() => (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan-history", Ct))).AsArray().Count;
        var history = await HistoryAsync();
        (await admin.PostAsync($"/api/stripwolf/v1/admin/tasks/pause", null, Ct)).EnsureSuccessStatusCode();

        for (var i = 1; i <= 5; i++)
        {
            var data = UploadTests.Cbz(1, seed: 700 + i);
            var (status, body) = await UploadSmallAsync(admin, new { libraryId, fileName = $"Many {i}.cbz", size = data.Length }, data);
            Assert.True(status == HttpStatusCode.Created, body?.ToJsonString());
        }

        // the worker holds the first one for the resume, at most one more waits for the books stored since
        var tasks = server.Services.GetRequiredService<StripWolf.Server.Application.Scanning.TaskQueue>().Snapshot();
        Assert.InRange(tasks.Count(task => task == new StripWolf.Server.Application.Scanning.AnalyzePendingTask(libraryId)), 1, 2);
        Assert.DoesNotContain(tasks, task => task is StripWolf.Server.Application.Scanning.AnalyzeSeriesTask);

        (await admin.PostAsync($"/api/stripwolf/v1/admin/tasks/resume", null, Ct)).EnsureSuccessStatusCode();
        await server.WaitForIdleAsync();
        var books = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray();
        Assert.Equal(5, books.Count);
        Assert.All(books, book => Assert.Equal("READY", book!["media"]!["status"]!.GetValue<string>()));
        Assert.Equal(history, await HistoryAsync());
    }

    [Fact]
    public async Task Uploads_are_placed_automatically_into_a_series_or_as_one_shots_or_where_told()
    {
        using var server = new TestServer();
        UploadServer.ConfigureUploads(server);
        var nested = Path.Combine(server.LibraryPath, "Publisher", "Saga");
        Directory.CreateDirectory(nested);
        CoreTestFiles.WriteZip(Path.Combine(nested, "Saga 1.cbz"), [("01.jpg", CoreTestFiles.Jpeg(300, 450))]);
        var key = await UploadServer.ClaimAndKeyAsync(server);
        using var admin = server.WithApiKey(key);
        var writePath = Path.Combine(server.Root, "extra");
        var libraryId = (await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath, writePath, convertToCbz = false }, Ct)))["id"]!
            .GetValue<string>();
        await server.WaitForIdleAsync();

        // AUTO (the default without a series): the ComicInfo.xml names the existing series, whatever the file is called; the file
        // is named like the import folder names books
        var withComicInfo = Path.Combine(server.Root, "ci.cbz");
        CoreTestFiles.WriteZip(withComicInfo, [
            ("01.jpg", CoreTestFiles.Jpeg(300, 450)),
            ("ComicInfo.xml", System.Text.Encoding.UTF8.GetBytes("<ComicInfo><Series>Saga</Series><Number>3</Number><Title>The Return</Title></ComicInfo>")),
        ]);
        var data = await File.ReadAllBytesAsync(withComicInfo, Ct);
        var session = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/uploads", new { libraryId, fileName = "download-0042.cbz", size = data.Length }, Ct));
        Assert.Equal("AUTO", session["placement"]!.GetValue<string>());
        await admin.DeleteAsync($"/api/stripwolf/v1/uploads/{session["id"]!.GetValue<string>()}", Ct);
        var (status, body) = await UploadSmallAsync(admin, new { libraryId, fileName = "download-0042.cbz", size = data.Length }, data);
        Assert.True(status == HttpStatusCode.Created, body?.ToJsonString());
        Assert.True(File.Exists(Path.Combine(writePath, "Publisher", "Saga", "Saga 03 - The Return.cbz")));

        // AUTO for a book the server cannot place: a one-shot, in the library's one-shots folder once it has one
        var unknown = UploadTests.Cbz(2, seed: 401);
        (status, body) = await UploadSmallAsync(admin, new { libraryId, placement = "AUTO", fileName = "mystery.cbz", size = unknown.Length }, unknown);
        Assert.True(status == HttpStatusCode.Created, body?.ToJsonString());
        Assert.True(File.Exists(Path.Combine(writePath, "mystery", "mystery.cbz")));
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}", new { oneshotsDirectory = "_oneshots" }, Ct)).EnsureSuccessStatusCode();
        await server.WaitForIdleAsync();
        var another = UploadTests.Cbz(2, seed: 402);
        (status, body) = await UploadSmallAsync(admin, new { libraryId, fileName = "riddle.cbz", size = another.Length }, another);
        Assert.True(status == HttpStatusCode.Created, body?.ToJsonString());
        Assert.True(File.Exists(Path.Combine(writePath, "_oneshots", "riddle.cbz")));

        // ONESHOT: even a name that matches a series stays a one-shot, with its name
        var lone = UploadTests.Cbz(2, seed: 403);
        (status, body) = await UploadSmallAsync(admin, new { libraryId, placement = "ONESHOT", series = "Saga", fileName = "Saga 4.cbz", size = lone.Length }, lone);
        Assert.True(status == HttpStatusCode.Created, body?.ToJsonString());
        Assert.True(File.Exists(Path.Combine(writePath, "_oneshots", "Saga 4.cbz")));

        // SERIES: where told, with the file's own name
        var told = UploadTests.Cbz(2, seed: 404);
        (status, body) = await UploadSmallAsync(admin, new { libraryId, placement = "SERIES", series = "Elsewhere", fileName = "Saga 5.cbz", size = told.Length }, told);
        Assert.True(status == HttpStatusCode.Created, body?.ToJsonString());
        Assert.True(File.Exists(Path.Combine(writePath, "Elsewhere", "Saga 5.cbz")));

        // SERIES needs a series; unknown placements are refused
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/stripwolf/v1/uploads", new { libraryId, placement = "SERIES", fileName = "x.cbz", size = 10 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/stripwolf/v1/uploads", new { libraryId, placement = "SOMEWHERE", fileName = "x.cbz", size = 10 }, Ct)).StatusCode);
        Assert.Empty(Directory.GetFiles(writePath));
    }

    [Fact]
    public async Task A_detected_upload_is_converted_identified_and_filed_in_the_background()
    {
        using var server = new TestServer();
        UploadServer.ConfigureUploads(server);
        var nested = Path.Combine(server.LibraryPath, "Saga");
        Directory.CreateDirectory(nested);
        CoreTestFiles.WriteZip(Path.Combine(nested, "Saga 1.cbz"), [("01.jpg", CoreTestFiles.Jpeg(300, 450))]);
        var key = await UploadServer.ClaimAndKeyAsync(server);
        using var admin = server.WithApiKey(key);
        var writePath = Path.Combine(server.Root, "extra");
        var libraryId = (await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath, writePath, convertToCbz = true }, Ct)))["id"]!
            .GetValue<string>();
        await server.WaitForIdleAsync();

        var pdf = StripWolf.Server.Tests.Core.PdfServiceTests.ComicPdf(3);
        var session = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/uploads", new { libraryId, fileName = "saga 2.pdf", size = pdf.Length }, Ct));
        var id = session["id"]!.GetValue<string>();
        Assert.Equal("UPLOADING", session["state"]!.GetValue<string>());
        (await PatchAsync(admin, id, 0, pdf)).EnsureSuccessStatusCode();

        using var complete = await admin.PostAsync($"/api/stripwolf/v1/uploads/{id}/complete?background=true", null, Ct);
        Assert.Equal(HttpStatusCode.Accepted, complete.StatusCode);
        Assert.Equal("CHECKING", JsonNode.Parse(await complete.Content.ReadAsStringAsync(Ct))!["state"]!.GetValue<string>());
        JsonNode status;
        var waited = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            await Task.Delay(100, Ct);
            status = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/uploads/{id}", Ct));
        }
        while (status["state"]!.GetValue<string>() == "CHECKING" && waited.Elapsed < TimeSpan.FromSeconds(30));

        Assert.True(status["state"]!.GetValue<string>() == "STORED", status.ToJsonString());
        // only the CBZ is stored, in the series it belongs to, named like an import, with what was found in its ComicInfo.xml
        var placed = Path.Combine(writePath, "Saga", "Saga 02.cbz");
        Assert.True(File.Exists(placed), string.Join(", ", Directory.GetFiles(writePath, "*", SearchOption.AllDirectories)));
        Assert.False(File.Exists(Path.Combine(writePath, "Saga", "Saga 02.pdf")));
        using (var zip = System.IO.Compression.ZipFile.OpenRead(placed))
        using (var reader = new StreamReader(zip.GetEntry("ComicInfo.xml")!.Open()))
        {
            var comicInfo = await reader.ReadToEndAsync(Ct);
            Assert.Contains("<Series>Saga</Series>", comicInfo, StringComparison.Ordinal);
            Assert.Contains("<Number>2</Number>", comicInfo, StringComparison.Ordinal);
            Assert.Contains("<PageCount>3</PageCount>", comicInfo, StringComparison.Ordinal);
        }
        var book = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{status["bookId"]!.GetValue<string>()}", Ct));
        Assert.Equal("Saga", book["seriesTitle"]!.GetValue<string>());
        Assert.Empty(Directory.GetFiles(Path.Combine(server.DataPath, "uploads")));
    }

    [Fact]
    public async Task A_session_survives_a_restart()
    {
        var data = UploadTests.Cbz(3, seed: 100);
        string id, key, libraryId;
        var first = new TestServer();
        UploadServer.ConfigureUploads(first);
        (key, libraryId) = await SetUpAsync(first);
        using (var client = first.WithApiKey(key))
        {
            var session = await TestServer.JsonAsync(await client.PostAsJsonAsync("/api/stripwolf/v1/uploads", new { libraryId, series = "Restart", fileName = "r.cbz", size = data.Length }, Ct));
            id = session["id"]!.GetValue<string>();
            (await PatchAsync(client, id, 0, data[..UploadServer.Chunk])).EnsureSuccessStatusCode();
        }
        await first.WaitForIdleAsync();
        using var second = await first.RestartAsync();
        using var resumed = second.WithApiKey(key);
        var state = await TestServer.JsonAsync(await resumed.GetAsync($"/api/stripwolf/v1/uploads/{id}", Ct));
        Assert.Equal(UploadServer.Chunk, state["offset"]!.GetValue<long>());
        for (var offset = UploadServer.Chunk; offset < data.Length; offset += UploadServer.Chunk)
        {
            (await PatchAsync(resumed, id, offset, data[offset..Math.Min(data.Length, offset + UploadServer.Chunk)])).EnsureSuccessStatusCode();
        }
        using var complete = await resumed.PostAsync($"/api/stripwolf/v1/uploads/{id}/complete", null, Ct);
        Assert.Equal(HttpStatusCode.Created, complete.StatusCode);
        Assert.Equal(data, await File.ReadAllBytesAsync(Path.Combine(second.Root, "uploads-library", "Restart", "r.cbz"), Ct));
    }

    [Fact]
    public async Task Idle_sessions_expire_and_orphans_are_swept()
    {
        using var server = new TestServer();
        UploadServer.ConfigureUploads(server);
        server.Settings["StripWolf:UploadIdleHours"] = "0.0003"; // about one second
        var (key, libraryId) = await SetUpAsync(server);
        using var client = server.WithApiKey(key);
        var session = await TestServer.JsonAsync(await client.PostAsJsonAsync("/api/stripwolf/v1/uploads", new { libraryId, fileName = "e.cbz", size = 100 }, Ct));
        var id = session["id"]!.GetValue<string>();
        var temp = Path.Combine(server.DataPath, "uploads", id + ".part");
        var orphan = Path.Combine(server.DataPath, "uploads", "direct-0123.part");
        await File.WriteAllTextAsync(orphan, "left by a crash", Ct);
        File.SetLastWriteTimeUtc(orphan, DateTime.UtcNow.AddHours(-2));
        Assert.True(File.Exists(temp));

        await Task.Delay(TimeSpan.FromSeconds(1.5), Ct);
        await server.Services.GetRequiredService<UploadService>().SweepAsync(startup: false, Ct);
        Assert.False(File.Exists(temp));
        Assert.False(File.Exists(orphan));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/stripwolf/v1/uploads/{id}", Ct)).StatusCode);
    }

    [Fact]
    public async Task No_upload_without_free_space()
    {
        using var server = new TestServer();
        UploadServer.ConfigureUploads(server);
        server.Settings["StripWolf:UploadReserveBytes"] = (1L << 60).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var (key, libraryId) = await SetUpAsync(server);
        using var client = server.WithApiKey(key);
        using var response = await client.PostAsJsonAsync("/api/stripwolf/v1/uploads", new { libraryId, fileName = "s.cbz", size = 100 }, Ct);
        Assert.Equal(HttpStatusCode.InsufficientStorage, response.StatusCode);
        Assert.Empty(Directory.GetFiles(Path.Combine(server.DataPath, "uploads")));
    }
}
