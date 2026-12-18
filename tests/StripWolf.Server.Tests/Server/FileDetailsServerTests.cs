using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Application.Scanning;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>Writing the details of books into their files (docs/comicinfo.md, "Writing details into the files")</summary>
public class FileDetailsServerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ComicInfo? ComicInfoOf(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.Entries.SingleOrDefault(e => e.FullName == "ComicInfo.xml");
        if (entry is null)
        {
            return null;
        }
        using var stream = entry.Open();
        return ComicInfoParser.Parse(stream);
    }

    /// <summary>Every entry but the ComicInfo.xml, with its raw (compressed) bytes and CRC</summary>
    private static List<(string Name, uint Crc, long Compressed)> PagesOf(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return zip.Entries.Where(e => e.FullName != "ComicInfo.xml").Select(e => (e.FullName, e.Crc32, e.CompressedLength)).ToList();
    }

    private static async Task<(TestServer Server, HttpClient Admin, string LibraryId, Dictionary<string, string> Books)> StartAsync(bool writable,
        bool writeDetails = false)
    {
        var server = new TestServer();
        var folder = Path.Combine(server.LibraryPath, "Green Lantern");
        Directory.CreateDirectory(folder);
        CoreTestFiles.WriteZip(Path.Combine(folder, "Green Lantern 001.cbz"), [("001.jpg", CoreTestFiles.Jpeg(30, 45)), ("002.jpg", CoreTestFiles.Jpeg(30, 45))]);
        CoreTestFiles.WriteZip(Path.Combine(folder, "Green Lantern 002.cbz"), [("001.jpg", CoreTestFiles.Jpeg(31, 45)), ("ComicInfo.xml",
            "<?xml version=\"1.0\"?><ComicInfo><Title>Own Title</Title><Series>Green Lantern</Series><Number>2</Number><Notes>Kept as it is</Notes></ComicInfo>"u8.ToArray())]);
        var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using (var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Comics", root = server.LibraryPath, writable, writeDetailsToFiles = writeDetails }, Ct))
        {
            created.EnsureSuccessStatusCode();
        }
        await server.WaitForIdleAsync();
        var libraryId = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/libraries", Ct))).AsArray().Single()!["id"]!.GetValue<string>();
        var books = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray()
            .ToDictionary(book => book!["name"]!.GetValue<string>(), book => book!["id"]!.GetValue<string>());
        return (server, admin, libraryId, books);
    }

    private static async Task<JsonNode> StateAsync(HttpClient admin, string bookId) =>
        await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/books/{bookId}/file-details", Ct));

    private static async Task<JsonNode> BookAsync(HttpClient admin, string bookId) =>
        await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{bookId}", Ct));

    [Fact]
    public async Task A_book_s_details_go_into_its_CBZ_and_it_stays_the_same_book()
    {
        var (server, admin, libraryId, books) = await StartAsync(writable: true);
        using (server)
        using (admin)
        {
            var id = books["Green Lantern 002"];
            var path = Path.Combine(server.LibraryPath, "Green Lantern", "Green Lantern 002.cbz");
            var pages = PagesOf(path);
            var before = await BookAsync(admin, id);
            var hash = before["fileHash"]!.GetValue<string>();
            Assert.Matches("^[0-9a-f]{32}$", hash);
            using (var progress = await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{id}/read-progress", new { page = 1 }, Ct))
            {
                Assert.Equal(HttpStatusCode.NoContent, progress.StatusCode);
            }

            // nothing the file lacks yet: its own title is kept, the number and series are what it says
            var state = await StateAsync(admin, id);
            Assert.Equal("WRITABLE", state["state"]!.GetValue<string>());
            Assert.Empty(state["changes"]!.AsArray());
            Assert.Null(state["writtenDate"]);

            using (var patch = await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{id}/metadata", new
            {
                summary = "Hal Jordan is back.", authors = new[] { new { name = "Geoff Johns", role = "writer" } }, authorsLock = true,
            }, Ct))
            {
                Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode);
            }
            state = await StateAsync(admin, id);
            Assert.Equal(["Summary", "Writer", "Penciller", "Inker", "Colorist", "Letterer", "CoverArtist", "Editor", "Translator"],
                state["changes"]!.AsArray().Select(change => change!.GetValue<string>()));

            using (var written = await admin.PostAsync($"/api/stripwolf/v1/admin/books/{id}/file-details", null, Ct))
            {
                Assert.Equal(HttpStatusCode.OK, written.StatusCode);
                var body = await TestServer.JsonAsync(written);
                Assert.Equal("WRITABLE", body["state"]!.GetValue<string>());
                Assert.Contains("Summary", body["changes"]!.AsArray().Select(change => change!.GetValue<string>()));
                Assert.NotNull(body["writtenDate"]);
            }
            var info = ComicInfoOf(path)!;
            Assert.Equal("Hal Jordan is back.", info.Summary);
            Assert.Equal("Geoff Johns", info.Writer);
            Assert.Equal("Own Title", info.Title);
            Assert.Equal("Kept as it is", info.Notes);
            Assert.Equal(pages, PagesOf(path));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, ".*"));
            Assert.Empty((await StateAsync(admin, id))["changes"]!.AsArray());

            // the same book with the same hash in both APIs (clients see no replaced file), with the file's new size
            await server.WaitForIdleAsync();
            var after = await BookAsync(admin, id);
            Assert.Equal(hash, after["fileHash"]!.GetValue<string>());
            Assert.Equal(new FileInfo(path).Length, after["sizeBytes"]!.GetValue<long>());
            Assert.Equal(hash, (await TestServer.JsonAsync(await admin.GetAsync($"/api/v1/books/{id}", Ct)))["fileHash"]!.GetValue<string>());
            Assert.Equal(1, after["readProgress"]!["page"]!.GetValue<int>());

            // a scan sees no changed file; a new analysis reads the written file's hash and keeps the book's
            using (var scan = await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct))
            {
                Assert.Equal(HttpStatusCode.Accepted, scan.StatusCode);
            }
            await server.WaitForIdleAsync();
            using (var analyze = await admin.PostAsync($"/api/stripwolf/v1/admin/books/{id}/analyze", null, Ct))
            {
                Assert.Equal(HttpStatusCode.Accepted, analyze.StatusCode);
            }
            await server.WaitForIdleAsync();
            Assert.Equal(2, (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray().Count);
            after = await BookAsync(admin, id);
            Assert.Equal(hash, after["fileHash"]!.GetValue<string>());
            Assert.Equal("Hal Jordan is back.", after["metadata"]!["summary"]!.GetValue<string>());

            // a file someone else puts there is a replaced file: it gets its own hash
            CoreTestFiles.WriteZip(path, [("001.jpg", CoreTestFiles.Jpeg(40, 45))]);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
            using (var scan = await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct))
            {
                Assert.Equal(HttpStatusCode.Accepted, scan.StatusCode);
            }
            await server.WaitForIdleAsync();
            var replaced = (await BookAsync(admin, id))["fileHash"]!.GetValue<string>();
            Assert.Matches("^[0-9a-f]{32}$", replaced);
            Assert.NotEqual(hash, replaced);
        }
    }

    [Fact]
    public async Task A_read_only_library_s_files_are_never_written()
    {
        var (server, admin, _, books) = await StartAsync(writable: false);
        using (server)
        using (admin)
        {
            var id = books["Green Lantern 001"];
            var path = Path.Combine(server.LibraryPath, "Green Lantern", "Green Lantern 001.cbz");
            var original = await File.ReadAllBytesAsync(path, Ct);
            (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{id}/metadata", new { summary = "Something", summaryLock = true }, Ct)).EnsureSuccessStatusCode();
            var state = await StateAsync(admin, id);
            Assert.Equal("READ_ONLY", state["state"]!.GetValue<string>());
            Assert.Contains("Summary", state["changes"]!.AsArray().Select(change => change!.GetValue<string>()));
            using (var refused = await admin.PostAsync($"/api/stripwolf/v1/admin/books/{id}/file-details", null, Ct))
            {
                Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            }
            Assert.Equal(original, await File.ReadAllBytesAsync(path, Ct));

            // a reader may not ask
            (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/users", new { email = "reader@example.com", password = "user-password-1" }, Ct)).EnsureSuccessStatusCode();
            using var reader = server.WithBasic("reader@example.com", "user-password-1");
            Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync($"/api/stripwolf/v1/admin/books/{id}/file-details", Ct)).StatusCode);
        }
    }

    [Fact]
    public async Task A_series_writes_every_book_and_the_library_option_writes_what_changed()
    {
        var (server, admin, libraryId, books) = await StartAsync(writable: true, writeDetails: true);
        using (server)
        using (admin)
        {
            var folder = Path.Combine(server.LibraryPath, "Green Lantern");
            var seriesId = (await BookAsync(admin, books["Green Lantern 001"]))["seriesId"]!.GetValue<string>();
            (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/series/{seriesId}/metadata", new { publisher = "DC Comics" }, Ct)).EnsureSuccessStatusCode();
            using (var queued = await admin.PostAsync($"/api/stripwolf/v1/admin/series/{seriesId}/file-details", null, Ct))
            {
                Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
            }
            await server.WaitForIdleAsync();
            Assert.Equal("DC Comics", ComicInfoOf(Path.Combine(folder, "Green Lantern 001.cbz"))!.Publisher);
            Assert.Equal("DC Comics", ComicInfoOf(Path.Combine(folder, "Green Lantern 002.cbz"))!.Publisher);
            Assert.Equal("Own Title", ComicInfoOf(Path.Combine(folder, "Green Lantern 002.cbz"))!.Title);

            // the library option: a changed book is written by the next run, the others are not touched again
            var untouched = File.GetLastWriteTimeUtc(Path.Combine(folder, "Green Lantern 002.cbz"));
            (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{books["Green Lantern 001"]}/metadata", new { summary = "Number one", summaryLock = true }, Ct))
                .EnsureSuccessStatusCode();
            server.Services.GetRequiredService<TaskQueue>().Enqueue(new WriteDetailsTask(libraryId));
            await server.WaitForIdleAsync();
            Assert.Equal("Number one", ComicInfoOf(Path.Combine(folder, "Green Lantern 001.cbz"))!.Summary);
            Assert.Equal(untouched, File.GetLastWriteTimeUtc(Path.Combine(folder, "Green Lantern 002.cbz")));
            Assert.Equal(2, (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray().Count);
        }
    }
}
