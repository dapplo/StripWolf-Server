using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Persistence;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// Archives that are not solid as CBZ (library option <c>convertArchives</c>, docs/architecture.md, "Other archives"): only into the write
/// folder, the pages unchanged, and the CBZ can replace the original without the book being searched for its ISBN again
/// </summary>
public class ArchiveConversionServerTests
{
    private const string Admin = "/api/stripwolf/v1/admin";
    private const string Books = "/api/stripwolf/v1/books";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly byte[] First = CoreTestFiles.Jpeg(400, 600);
    private static readonly byte[] Second = CoreTestFiles.Jpeg(410, 600);

    /// <summary>Saga/Rar.cbr, Saga/Tar.cbt (both not solid) and Saga/Zip.cbz</summary>
    private static string WriteSeries(TestServer server)
    {
        var series = Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Saga")).FullName;
        (string Name, byte[] Bytes)[] pages = [("a.jpg", First), ("b.jpg", Second)];
        CoreTestFiles.WriteRar(Path.Combine(series, "Rar.cbr"), pages);
        using (var tar = new TarWriter(File.Create(Path.Combine(series, "Tar.cbt"))))
        {
            foreach (var (name, bytes) in pages)
            {
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(bytes) });
            }
        }
        CoreTestFiles.WriteZip(Path.Combine(series, "Zip.cbz"), pages);
        return series;
    }

    private static async Task<string> LibraryAsync(HttpClient client, object body)
    {
        using var response = await client.PostAsJsonAsync(Admin + "/libraries", body, Ct);
        response.EnsureSuccessStatusCode();
        return (await TestServer.JsonAsync(response))["id"]!.GetValue<string>();
    }

    private static async Task<Dictionary<string, JsonNode>> BooksAsync(HttpClient client) =>
        (await TestServer.JsonAsync(await client.GetAsync(Books + "?unpaged=true", Ct)))["content"]!.AsArray()
            .ToDictionary(book => book!["name"]!.GetValue<string>(), book => book!);

    private static async Task<string> StateAsync(HttpClient client, string id) =>
        (await TestServer.JsonAsync(await client.GetAsync($"{Books}/{id}/conversion", Ct)))["state"]!.GetValue<string>();

    private static List<string> Cbzs(string folder) =>
        Directory.Exists(folder) ? Directory.GetFiles(folder, "*.cbz", SearchOption.AllDirectories).Select(file => Path.GetFileName(file)).Order().ToList() : [];

    [Fact]
    public async Task Without_a_write_folder_or_the_option_nothing_is_converted()
    {
        using var server = new TestServer();
        WriteSeries(server);
        using var client = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var library = await LibraryAsync(client, new { name = "Comics", root = server.LibraryPath, convertArchives = true });
        await DocumentTests.SettleAsync(server);
        // not into the cache either: its pages are read as fast from the archive itself
        Assert.Empty(Cbzs(Path.Combine(server.DataPath, "cache", "converted")));
        var rar = (await BooksAsync(client))["Rar"]["id"]!.GetValue<string>();
        Assert.Equal("unsupported", await StateAsync(client, rar));

        var write = Path.Combine(server.Root, "write");
        (await client.PatchAsJsonAsync($"{Admin}/libraries/{library}", new { writePath = write, convertToCbz = true, convertArchives = false }, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        Assert.Empty(Cbzs(write));
    }

    [Fact]
    public async Task Archives_are_stored_as_cbz_and_replace_their_originals_without_a_new_search()
    {
        using var server = new TestServer();
        var series = WriteSeries(server);
        using var client = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var write = Path.Combine(server.Root, "write");
        var library = await LibraryAsync(client, new { name = "Comics", root = server.LibraryPath, writePath = write, convertToCbz = true, importBarcodeIsbn = true });
        await DocumentTests.SettleAsync(server);
        Assert.Empty(Cbzs(write));
        var before = await BooksAsync(client);
        string Id(string name) => before[name]["id"]!.GetValue<string>();

        (await client.PatchAsJsonAsync($"{Admin}/libraries/{library}", new { convertArchives = true }, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);

        Assert.Equal(["Rar.cbz", "Tar.cbz"], Cbzs(write));
        var stored = Path.Combine(write, ".stripwolf-converted", "Saga", "Rar.cbz");
        using (var zip = ZipFile.OpenRead(stored))
        {
            Assert.Equal(["0001.jpg", "0002.jpg", "ComicInfo.xml"], zip.Entries.Select(entry => entry.FullName));
            using var comicInfo = new StreamReader(zip.GetEntry("ComicInfo.xml")!.Open());
            Assert.Contains("from a RAR archive", await comicInfo.ReadToEndAsync(Ct), StringComparison.Ordinal);
        }
        Assert.Equal("ready", await StateAsync(client, Id("Rar")));
        var history = (await TestServer.JsonAsync(await client.GetAsync(Admin + "/conversions/history", Ct)))["content"]!.AsArray();
        Assert.Equal(["RAR", "TAR"], history.Select(entry => entry!["source"]!.GetValue<string>()).Order());
        foreach (var name in new[] { "Rar", "Tar" })
        {
            Assert.Equal(First, await client.GetByteArrayAsync($"{Books}/{Id(name)}/pages/1", Ct));
            Assert.Equal(Second, await client.GetByteArrayAsync($"{Books}/{Id(name)}/pages/2", Ct));
        }

        // a date no search of this run gives: the results below are these, not new ones
        var database = server.Services.GetRequiredService<Database>();
        const string searched = "2026-01-01T00:00:00Z";
        Assert.Equal(3, await database.WriteAsync(session => session.Command($"UPDATE book_barcode SET scanned_date = '{searched}'").ExecuteNonQuery(), Ct));

        (await client.PatchAsJsonAsync($"{Admin}/libraries/{library}", new { writable = true }, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        using (var replace = await client.PostAsync($"{Admin}/conversions/originals/{library}/replace", null, Ct))
        {
            Assert.Equal(HttpStatusCode.Accepted, replace.StatusCode);
        }
        await DocumentTests.SettleAsync(server);
        (await client.PostAsync($"{Admin}/libraries/{library}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);

        Assert.Equal(["Rar.cbz", "Tar.cbz", "Zip.cbz"], Directory.GetFiles(series).Select(Path.GetFileName).Order());
        var after = await BooksAsync(client);
        foreach (var name in new[] { "Rar", "Tar" })
        {
            Assert.Equal(Id(name), after[name]["id"]!.GetValue<string>());
            Assert.Equal(before[name]["fileHash"]!.GetValue<string>(), after[name]["fileHash"]!.GetValue<string>());
            Assert.Equal("READY", after[name]["media"]!["status"]!.GetValue<string>());
            Assert.Equal(First, await client.GetByteArrayAsync($"{Books}/{Id(name)}/pages/1", Ct));
        }
        var kept = await database.ReadAsync(session => session.Command($"""
            SELECT COUNT(*) FROM book b JOIN book_barcode bc ON bc.book_id = b.id
            WHERE bc.scanned_date = '{searched}' AND bc.file_size = b.file_size AND bc.file_last_modified = b.file_last_modified
            """).ExecuteScalar(), Ct);
        Assert.Equal(3L, kept);
    }
}
