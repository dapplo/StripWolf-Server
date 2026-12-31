using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>Moving the books in a write folder into the library's root (docs/architecture.md, "Moving books into the root")</summary>
public class WriteFolderMoveTests
{
    private const string Admin = "/api/stripwolf/v1/admin";
    private const string Books = "/api/stripwolf/v1/books";
    private static readonly DateTime FileTime = new DateTime(2020, 5, 17, 10, 20, 30, DateTimeKind.Utc).AddTicks(1234567);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Setup(TestServer Server, HttpClient Client, string LibraryId, string Write) : IDisposable
    {
        public string Root => Server.LibraryPath;

        public void Dispose()
        {
            Client.Dispose();
            Server.Dispose();
        }

        public async Task ScanAsync()
        {
            (await Client.PostAsync($"{Admin}/libraries/{LibraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
            await DocumentTests.SettleAsync(Server);
        }

        public async Task MakeWritableAsync()
        {
            (await Client.PatchAsJsonAsync($"{Admin}/libraries/{LibraryId}", new { writable = true }, Ct)).EnsureSuccessStatusCode();
            await DocumentTests.SettleAsync(Server);
        }

        public async Task<JsonNode?> WaitingAsync() =>
            (await TestServer.JsonAsync(await Client.GetAsync($"{Admin}/libraries/write-folder?library_id={LibraryId}", Ct))).AsArray().SingleOrDefault();

        /// <summary>The number on the tab</summary>
        public async Task<int> AttentionAsync() =>
            (await TestServer.JsonAsync(await Client.GetAsync($"{Admin}/libraries/attention", Ct)))["libraries"]![LibraryId]!["files"]!.GetValue<int>();

        public async Task<HttpStatusCode> MoveAsync()
        {
            using var response = await Client.PostAsync($"{Admin}/libraries/{LibraryId}/write-folder/move", null, Ct);
            await DocumentTests.SettleAsync(Server);
            return response.StatusCode;
        }

        public async Task<JsonNode> BookAsync(string id) => await TestServer.JsonAsync(await Client.GetAsync($"{Books}/{id}", Ct));

        /// <summary>The books of the library: file name with its folder, and the id</summary>
        public async Task<Dictionary<string, string>> IdsAsync() =>
            (await TestServer.JsonAsync(await Client.GetAsync($"{Books}?library_id={LibraryId}&unpaged=true", Ct)))["content"]!.AsArray()
                .ToDictionary(book => book!["url"]!.GetValue<string>(), book => book!["id"]!.GetValue<string>());

        public IWriteFolderRepository Moves => Server.Services.GetRequiredService<IWriteFolderRepository>();
    }

    private static void Comic(string path, byte color)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        CoreTestFiles.WriteZip(path, [("01.jpg", CoreTestFiles.Jpeg(300, 450, new SixLabors.ImageSharp.PixelFormats.Rgba32(color, 20, 30))), ("02.jpg", CoreTestFiles.Jpeg(300, 450))]);
        File.SetLastWriteTimeUtc(path, FileTime.AddDays(color));
    }

    /// <summary>
    /// A read-only library with "Alpha 1" and "Alpha 2" in its root; in its write folder "Alpha 3", a PDF of a series of its own
    /// (converted), a one-shot, and another "Alpha 2"
    /// </summary>
    private static async Task<Setup> StartAsync()
    {
        var server = new TestServer();
        var write = Path.Combine(server.Root, "write");
        Comic(Path.Combine(server.LibraryPath, "Alpha", "Alpha 1.cbz"), 1);
        Comic(Path.Combine(server.LibraryPath, "Alpha", "Alpha 2.cbz"), 2);
        Comic(Path.Combine(write, "Alpha", "Alpha 3.cbz"), 3);
        Comic(Path.Combine(write, "Alpha", "Alpha 2.cbz"), 4);
        Comic(Path.Combine(write, "_oneshots", "Alone.cbz"), 5);
        Directory.CreateDirectory(Path.Combine(write, "Sub", "Beta"));
        File.WriteAllBytes(Path.Combine(write, "Sub", "Beta", "Beta 1.pdf"), DocumentServer.ComicPdf());
        var client = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var library = await TestServer.JsonAsync(await client.PostAsJsonAsync($"{Admin}/libraries",
            new { name = "Comics", root = server.LibraryPath, writePath = write, convertToCbz = true, oneshotsDirectory = "_oneshots" }, Ct));
        await DocumentTests.SettleAsync(server);
        return new Setup(server, client, library["id"]!.GetValue<string>(), write);
    }

    [Fact]
    public async Task Books_move_to_the_same_folder_of_a_writable_library_and_stay_the_same_books()
    {
        using var setup = await StartAsync();
        string[] moving = [Path.Combine("Alpha", "Alpha 3.cbz"), Path.Combine("Sub", "Beta", "Beta 1.pdf"), Path.Combine("_oneshots", "Alone.cbz")];
        var ids = await setup.IdsAsync();
        Assert.Equal(6, ids.Count);
        foreach (var file in moving)
        {
            (await setup.Client.PatchAsJsonAsync($"{Books}/{ids[Path.Combine(setup.Write, file)]}/read-progress", new { page = 1 }, Ct)).EnsureSuccessStatusCode();
        }
        var before = new Dictionary<string, JsonNode>();
        foreach (var id in ids.Values)
        {
            before[id] = await setup.BookAsync(id);
        }

        // read-only: shown, but nothing waits for a decision and nothing may move
        Assert.Equal(4, (await setup.WaitingAsync())!["books"]!.GetValue<int>());
        Assert.Equal(0, await setup.AttentionAsync());
        Assert.Equal(HttpStatusCode.Conflict, await setup.MoveAsync());

        await setup.MakeWritableAsync();
        var waiting = await setup.WaitingAsync();
        Assert.Equal(4, await setup.AttentionAsync());
        Assert.Equal((4, false), (waiting!["books"]!.GetValue<int>(), waiting["running"]!.GetValue<bool>()));
        Assert.Equal(ids.Keys.Where(url => url.StartsWith(setup.Write, StringComparison.Ordinal)).Sum(url => new FileInfo(url).Length), waiting["bytes"]!.GetValue<long>());
        Assert.Equal(HttpStatusCode.Accepted, await setup.MoveAsync());

        async Task CheckAsync()
        {
            var expected = ids.ToDictionary(book => moving.FirstOrDefault(file => book.Key == Path.Combine(setup.Write, file)) is { } file ? Path.Combine(setup.Root, file) : book.Key, book => book.Value);
            Assert.Equal(expected.OrderBy(book => book.Key, StringComparer.Ordinal), (await setup.IdsAsync()).OrderBy(book => book.Key, StringComparer.Ordinal));
            foreach (var (url, id) in expected)
            {
                var book = await setup.BookAsync(id);
                foreach (var field in new[] { "seriesId", "fileHash", "sizeBytes", "fileLastModified", "media", "metadata", "readProgress" })
                {
                    Assert.Equal(before[id][field]?.ToJsonString(), book[field]?.ToJsonString());
                }
                Assert.True(File.Exists(url));
                using var page = await setup.Client.GetAsync($"{Books}/{id}/pages/1", Ct);
                Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            }
            Assert.All(moving, file => Assert.False(File.Exists(Path.Combine(setup.Write, file))));
            // the folder it left empty is gone, the converted file of the PDF is still its own
            Assert.False(Directory.Exists(Path.Combine(setup.Write, "Sub")));
            Assert.True(File.Exists(Path.Combine(setup.Write, ".stripwolf-converted", "Sub", "Beta", "Beta 1.cbz")));
            Assert.Empty(Directory.EnumerateFiles(setup.Root, ".*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }));
            Assert.Empty(await setup.Moves.ListMovesAsync(setup.LibraryId, Ct));
        }

        await CheckAsync();
        // the library has an "Alpha 2.cbz" already: neither file is touched
        Assert.Equal(FileTime.AddDays(2), File.GetLastWriteTimeUtc(Path.Combine(setup.Root, "Alpha", "Alpha 2.cbz")));
        Assert.Equal(1, (await setup.WaitingAsync())!["books"]!.GetValue<int>());
        await setup.ScanAsync();
        await CheckAsync();
    }

    [Fact]
    public async Task A_move_the_server_was_killed_in_is_finished_by_the_next_scan()
    {
        using var setup = await StartAsync();
        await setup.MakeWritableAsync();
        var ids = await setup.IdsAsync();
        WriteFolderMove Move(params string[] file) => new(Path.Combine([setup.Write, .. file]), Path.Combine([setup.Root, .. file]));
        // copied, its source not deleted yet; and one whose source is gone, but the book was not moved yet
        var copied = Move("Alpha", "Alpha 3.cbz");
        File.Copy(copied.Source, copied.Target);
        File.SetLastWriteTimeUtc(copied.Target, File.GetLastWriteTimeUtc(copied.Source));
        var deleted = Move("_oneshots", "Alone.cbz");
        Directory.CreateDirectory(Path.GetDirectoryName(deleted.Target)!);
        File.Move(deleted.Source, deleted.Target);
        // one that was still being copied, and one whose name belongs to another file
        var started = Move("Sub", "Beta", "Beta 1.pdf");
        var other = Move("Alpha", "Alpha 2.cbz");
        foreach (var move in new[] { copied, deleted, started, other })
        {
            await setup.Moves.StartMoveAsync(setup.LibraryId, move, Ct);
        }

        await setup.ScanAsync();

        var after = await setup.IdsAsync();
        Assert.Equal(ids.Count, after.Count);
        Assert.Equal(ids[copied.Source], after[copied.Target]);
        Assert.Equal(ids[deleted.Source], after[deleted.Target]);
        Assert.Equal(ids[started.Source], after[started.Source]);
        Assert.Equal(ids[other.Source], after[other.Source]);
        Assert.Equal(ids[other.Target], after[other.Target]);
        Assert.False(File.Exists(copied.Source));
        Assert.Empty(await setup.Moves.ListMovesAsync(setup.LibraryId, Ct));
    }

    [Fact]
    public async Task A_file_that_changed_since_the_last_scan_stays()
    {
        using var setup = await StartAsync();
        await setup.MakeWritableAsync();
        var changed = Path.Combine(setup.Write, "Alpha", "Alpha 3.cbz");
        Comic(changed, 77);

        Assert.Equal(HttpStatusCode.Accepted, await setup.MoveAsync());

        Assert.True(File.Exists(changed));
        Assert.False(File.Exists(Path.Combine(setup.Root, "Alpha", "Alpha 3.cbz")));
        Assert.True(File.Exists(Path.Combine(setup.Root, "_oneshots", "Alone.cbz")));
    }
}
