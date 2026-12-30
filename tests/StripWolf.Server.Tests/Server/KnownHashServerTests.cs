using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Archives;
using StripWolf.Server.Remotes;
using StripWolf.Server.Tests.Core;
using StripWolf.Server.Tests.Shared;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// The checksums a book is known by (docs/data-layer.md, "Checksums of a book"): every version its file had and every download of another
/// one, in the upload check, in what other servers get, and through copies whose file time changed
/// </summary>
public sealed class KnownHashServerTests
{
    private const string Api = "/api/stripwolf/v1";
    private const string Admin = Api + "/admin";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string HashOf(string path) => FileHashes.ComputeXxh128(path, Ct);

    private static async Task<(TestServer Server, HttpClient Client, string LibraryId)> StartAsync(Action<string> writeFiles, bool writable = false,
        Action<IServiceCollection>? services = null)
    {
        var server = new TestServer { ExtraServices = services };
        writeFiles(Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Aldebaran")).FullName);
        var client = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        SmallerCopyServerTests.OfferSmallBooks(server);
        var library = await TestServer.JsonAsync(await client.PostAsJsonAsync($"{Admin}/libraries",
            new { name = "Comics", root = server.LibraryPath, writable, writePath = Path.Combine(server.Root, "write"), convertToCbz = true }, Ct));
        await DocumentTests.SettleAsync(server);
        var id = library["id"]!.GetValue<string>();
        await TestServer.JsonAsync(await client.PutAsJsonAsync($"{Admin}/remotes/settings",
            new { downloadBytesPerSecond = 0, uploadBytesPerSecond = 0, sharedLibraryIds = new[] { id } }, Ct));
        return (server, client, id);
    }

    private static async Task<JsonNode> BookAsync(HttpClient client) =>
        (await TestServer.JsonAsync(await client.GetAsync($"{Api}/books?unpaged=true", Ct)))["content"]!.AsArray().Single()!;

    private static async Task<bool> KnownAsync(HttpClient client, string hash) =>
        (await TestServer.JsonAsync(await client.PostAsJsonAsync($"{Api}/uploads/check", new { xxh128 = hash }, Ct)))["duplicates"]!.AsArray().Count == 1;

    private static async Task<(string Hash, List<string> Known)> SharedAsync(HttpClient client)
    {
        var book = (await TestServer.JsonAsync(await client.GetAsync($"{Api}/sync-source/books", Ct)))["content"]!.AsArray().Single()!;
        return (book["hash"]!.GetValue<string>(), book["knownHashes"]!.AsArray().Select(hash => hash!.GetValue<string>()).ToList());
    }

    /// <summary>Downloads a book and answers with the checksum of what arrived, once the server has noted it</summary>
    private static async Task<string> DownloadAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var hash = FileHashes.ComputeXxh128(await response.Content.ReadAsByteArrayAsync(Ct));
        for (var tries = 0; tries < 100 && !await KnownAsync(client, hash); tries++)
        {
            // noted after the response
            await Task.Delay(50, Ct);
        }
        return hash;
    }

    private static async Task ScanAsync(TestServer server, HttpClient client, string libraryId)
    {
        (await client.PostAsync($"{Admin}/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
    }

    private static async Task ReplaceOriginalsAsync(TestServer server, HttpClient client, string libraryId)
    {
        using var replaced = await client.PostAsync($"{Admin}/conversions/originals/{libraryId}/replace", null, Ct);
        Assert.Equal(HttpStatusCode.Accepted, replaced.StatusCode);
        await DocumentTests.SettleAsync(server);
    }

    [Fact]
    public async Task Converted_replaced_made_smaller_and_replaced_again_every_version_is_known()
    {
        byte[] pdf = TestPdf.Images([.. Enumerable.Range(1, 3).Select(seed => (CoreTestFiles.OversizedJpeg(400, 600, seed), 400, 600))]);
        var (server, client, libraryId) = await StartAsync(folder => File.WriteAllBytes(Path.Combine(folder, "Aldebaran 1.pdf"), pdf), writable: true);
        using (server)
        using (client)
        {
            var original = FileHashes.ComputeXxh128(pdf);
            var book = await BookAsync(client);
            var id = book["id"]!.GetValue<string>();
            Assert.Equal(original, book["fileHash"]!.GetValue<string>());
            Assert.Equal((original, 0), ((await SharedAsync(client)) is var first ? first.Hash : "", first.Known.Count));

            // the CBZ beside the PDF is unknown until somebody got it
            var stored = Assert.Single(Directory.GetFiles(Path.Combine(server.Root, "write", ".stripwolf-converted", "Aldebaran")));
            Assert.False(await KnownAsync(client, HashOf(stored)));
            // a download with details the CBZ does not have yet is another file than the stored one
            (await client.PatchAsJsonAsync($"{Api}/books/{id}/metadata", new { summary = "Lost in space", summaryLock = true }, Ct)).EnsureSuccessStatusCode();
            var downloaded = await DownloadAsync(client, $"{Api}/books/{id}/file");
            Assert.True(await KnownAsync(client, downloaded));
            Assert.False(await KnownAsync(client, HashOf(stored)));
            // the Komga API sends the stored CBZ as it is
            Assert.Equal(HashOf(stored), await DownloadAsync(client, $"/api/v1/books/{id}/file"));
            Assert.True(await KnownAsync(client, HashOf(stored)));

            await ReplaceOriginalsAsync(server, client, libraryId);
            var file = Path.Combine(server.LibraryPath, "Aldebaran", "Aldebaran 1.cbz");
            var converted = HashOf(file);

            using (var smaller = await client.PostAsync($"{Admin}/books/{id}/smaller", null, Ct))
            {
                Assert.Equal(HttpStatusCode.Accepted, smaller.StatusCode);
            }
            await DocumentTests.SettleAsync(server);
            await ReplaceOriginalsAsync(server, client, libraryId);
            var small = HashOf(file);
            Assert.Equal(4, new[] { original, downloaded, converted, small }.Distinct().Count());

            async Task CheckAsync()
            {
                Assert.Equal(original, (await BookAsync(client))["fileHash"]!.GetValue<string>());
                foreach (var hash in new[] { original, downloaded, converted, small })
                {
                    Assert.True(await KnownAsync(client, hash));
                }
                // another server gets the checksum of the file it will download, and the others to compare
                var shared = await SharedAsync(client);
                Assert.Equal(small, shared.Hash);
                Assert.Equal(new[] { original, downloaded, converted }.Order(), shared.Known.Order());
            }
            await CheckAsync();
            // a copy of the files that got new times: read again, still the same book
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(-3));
            await ScanAsync(server, client, libraryId);
            await CheckAsync();

            // a file of someone else in its place: none of them says anything about it
            CoreTestFiles.WriteZip(file, [("01.jpg", CoreTestFiles.Jpeg(410, 600))]);
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(-2));
            await ScanAsync(server, client, libraryId);
            Assert.Equal(HashOf(file), (await BookAsync(client))["fileHash"]!.GetValue<string>());
            Assert.False(await KnownAsync(client, original));
            Assert.False(await KnownAsync(client, small));
        }
    }

    [Fact]
    public async Task A_sync_accepts_a_file_the_other_server_wrote_into_and_keeps_its_checksums()
    {
        var (remote, remoteAdmin, _) = await StartAsync(folder =>
            CoreTestFiles.WriteZip(Path.Combine(folder, "Aldebaran 1.cbz"), [("01.jpg", CoreTestFiles.Jpeg(400, 600))]), writable: true);
        using var remoteDisposed = remote;
        using var remoteClient = remoteAdmin;
        var remoteFile = Path.Combine(remote.LibraryPath, "Aldebaran", "Aldebaran 1.cbz");
        var original = HashOf(remoteFile);
        var firstCopy = await File.ReadAllBytesAsync(remoteFile, Ct);
        var id = (await BookAsync(remoteAdmin))["id"]!.GetValue<string>();
        (await remoteAdmin.PatchAsJsonAsync($"{Api}/books/{id}/metadata", new { summary = "Lost in space", summaryLock = true }, Ct)).EnsureSuccessStatusCode();
        (await remoteAdmin.PostAsync($"{Admin}/books/{id}/file-details", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(remote);
        Assert.NotEqual(original, HashOf(remoteFile));

        var key = (await TestServer.JsonAsync(await remoteAdmin.PostAsJsonAsync($"{Api}/users/me/api-keys", new { comment = "sync" }, Ct)))["key"]!.GetValue<string>();

        async Task<JsonNode> SyncAsync(Action<string> localFiles, Func<HttpClient, Task> check)
        {
            var (local, admin, libraryId) = await StartAsync(localFiles,
                services: services => services.AddSingleton(new RemoteTransport(remote.Server.CreateHandler())));
            using (local)
            using (admin)
            {
                var created = await TestServer.JsonAsync(await admin.PostAsJsonAsync($"{Admin}/remotes",
                    new { name = "Friend", kind = "STRIPWOLF", url = "http://remote.example/", apiKey = key, libraryId, scheduleHours = 0 }, Ct));
                var run = await RemoteSyncTests.RunAsync(admin, created["id"]!.GetValue<string>());
                await DocumentTests.SettleAsync(local);
                await check(admin);
                return run["run"]!;
            }
        }

        // a server without the book copies it, and knows it by the original's checksum too
        var copied = await SyncAsync(_ => { }, async admin =>
        {
            Assert.Equal(HashOf(remoteFile), (await BookAsync(admin))["fileHash"]!.GetValue<string>());
            Assert.True(await KnownAsync(admin, original));
        });
        Assert.Equal((1, 0), (copied["booksCopied"]!.GetValue<int>(), copied["booksFailed"]!.GetValue<int>()));

        // a server that has the first version under another name needs no copy
        var present = await SyncAsync(folder => File.WriteAllBytes(Path.Combine(folder, "Something else.cbz"), firstCopy), _ => Task.CompletedTask);
        Assert.Equal((0, 1), (present["booksCopied"]!.GetValue<int>(), present["booksPresent"]!.GetValue<int>()));
    }

    [Fact]
    public async Task Checksums_of_the_tables_before_are_taken_over()
    {
        var (server, client, _) = await StartAsync(folder =>
            CoreTestFiles.WriteZip(Path.Combine(folder, "Aldebaran 1.cbz"), [("01.jpg", CoreTestFiles.Jpeg(400, 600))]));
        using (server)
        using (client)
        {
            var id = (await BookAsync(client))["id"]!.GetValue<string>();
            string uploaded = new('a', 32), written = new('b', 32);
            var database = server.Services.GetRequiredService<StripWolf.Server.Persistence.Database>();
            await database.WriteAsync(session =>
            {
                session.Exec($"""
                    CREATE TABLE book_received_hash (book_id TEXT PRIMARY KEY NOT NULL REFERENCES book (id) ON DELETE CASCADE, file_hash TEXT NOT NULL) WITHOUT ROWID;
                    INSERT INTO book_received_hash VALUES ('{id}', '{uploaded}');
                    INSERT OR REPLACE INTO book_file_write (book_id, content_hash, written_hash) SELECT id, file_hash, '{written}' FROM book;
                    """);
                StripWolf.Server.Persistence.Migrations.M0001Initial.PatchPreRelease(session);
                StripWolf.Server.Persistence.Migrations.M0001Initial.PatchPreRelease(session);
                return true;
            }, Ct);
            Assert.True(await KnownAsync(client, uploaded));
            Assert.True(await KnownAsync(client, written));
        }
    }
}
