using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using StripWolf.Server.Persistence;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// Damaged pages (docs/architecture.md, "Damaged pages"): the search that finds one goes on, the book is listed for the admin, and
/// "Check again" takes it off the list only once every page can be read
/// </summary>
public class DamagedPageTests
{
    private const string Admin = "/api/stripwolf/v1/admin";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A JPEG of noise, far larger than the start of a page the analysis reads</summary>
    private static byte[] Page(int seed)
    {
        var random = new Random(seed);
        using var image = new Image<Rgb24>(400, 600);
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                image[x, y] = new Rgb24((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
            }
        }
        using var bytes = new MemoryStream();
        image.SaveAsJpeg(bytes);
        return bytes.ToArray();
    }

    /// <summary>The page the books share</summary>
    private static readonly byte[] Shared = Page(1);

    private static async Task<JsonArray> ListAsync(HttpClient admin) =>
        (await TestServer.JsonAsync(await admin.GetAsync($"{Admin}/ignored?reason=DAMAGED_PAGES", Ct)))["content"]!.AsArray();

    private static async Task CheckAgainAsync(TestServer server, HttpClient admin, string id)
    {
        Assert.Equal(1, (await TestServer.JsonAsync(await admin.PostAsync($"{Admin}/ignored/{id}/check-again", null, Ct)))["queued"]!.GetValue<int>());
        await DocumentTests.SettleAsync(server);
    }

    private static Task<List<string>> HashedAsync(TestServer server) =>
        server.Services.GetRequiredService<Database>().ReadAsync(session =>
        {
            var command = session.Command("SELECT b.name FROM media_page mp JOIN book b ON b.book_key = mp.book_key WHERE mp.file_hash <> '' ORDER BY b.name");
            using var reader = command.ExecuteReader();
            var names = new List<string>();
            while (reader.Read())
            {
                names.Add(reader.GetString(0));
            }
            return names;
        }, Ct);

    [Fact]
    public async Task A_damaged_page_costs_only_itself_and_is_listed_until_the_file_is_repaired()
    {
        using var server = new TestServer();
        List<(string, byte[])> pages = [("1.jpg", Page(2)), ("2.jpg", Shared), ("3.jpg", Page(3))];
        var folder = Path.Combine(server.LibraryPath, "Crisis");
        Directory.CreateDirectory(folder);
        var damaged = Path.Combine(folder, "Crisis 02.cbr");
        CoreTestFiles.WriteRar(damaged, pages, damaged: "2.jpg");
        foreach (var (name, color) in new[] { ("Crisis 01.cbz", 10), ("Crisis 03.cbz", 60), ("Crisis 04.cbz", 110) })
        {
            CoreTestFiles.WriteZip(Path.Combine(folder, name), [("1.jpg", CoreTestFiles.Jpeg(400, 600, new Rgba32((byte)color, 90, 160))), ("2.jpg", Shared)]);
        }

        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        (await admin.PostAsJsonAsync($"{Admin}/libraries", new { name = "Comics", root = server.LibraryPath, hashPages = true, importBarcodeIsbn = false }, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);

        // the search for repeated pages went past the damaged page
        Assert.Equal(["Crisis 01", "Crisis 03", "Crisis 04"], await HashedAsync(server));

        // the book is listed with the page and what is wrong, stays in the catalogue and counts as a problem
        var file = Assert.Single(await ListAsync(admin))!;
        Assert.Equal("Crisis/Crisis 02.cbr", file["path"]!.GetValue<string>());
        Assert.Equal("READY", file["mediaStatus"]!.GetValue<string>());
        Assert.True(file["inCatalogue"]!.GetValue<bool>());
        Assert.StartsWith("Damaged pages: page 2 (2.jpg: ", file["detail"]!.GetValue<string>(), StringComparison.Ordinal);
        var summary = await TestServer.JsonAsync(await admin.GetAsync($"{Admin}/ignored/summary", Ct));
        Assert.Equal((1, 1), (summary["failed"]!.GetValue<int>(), summary["reasons"]!["DAMAGED_PAGES"]!.GetValue<int>()));

        // read again without a repair: still damaged, although the analysis itself sees nothing wrong
        var id = file["id"]!.GetValue<string>();
        await CheckAgainAsync(server, admin, id);
        Assert.Single(await ListAsync(admin));

        // repaired in place: gone from the list, and the page can be read
        CoreTestFiles.WriteRar(damaged, pages);
        await CheckAgainAsync(server, admin, id);
        Assert.Empty(await ListAsync(admin));
        Assert.Equal(Shared, await admin.GetByteArrayAsync($"/api/stripwolf/v1/books/{id}/pages/2", Ct));
    }

    [Fact]
    public async Task Damage_is_recorded_when_someone_reads_the_page_the_cover_is_made_from_it_or_the_file_is_cut_off()
    {
        using var server = new TestServer();
        foreach (var (series, page) in new[] { ("Reader", "2.jpg"), ("Cover", "1.jpg") })
        {
            Directory.CreateDirectory(Path.Combine(server.LibraryPath, series));
            CoreTestFiles.WriteRar(Path.Combine(server.LibraryPath, series, $"{series} 01.cbr"), [("1.jpg", Page(4)), ("2.jpg", Shared)], damaged: page);
        }
        // an interrupted copy: the file ends inside its last page
        var cut = Path.Combine(server.LibraryPath, "Cut", "Cut 01.cbr");
        Directory.CreateDirectory(Path.GetDirectoryName(cut)!);
        CoreTestFiles.WriteRar(cut, [("1.jpg", Page(5)), ("2.jpg", Page(6)), ("3.jpg", Page(7))]);
        using (var file = File.OpenWrite(cut))
        {
            file.SetLength(file.Length - 1000);
        }

        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        (await admin.PostAsJsonAsync($"{Admin}/libraries", new { name = "Comics", root = server.LibraryPath, importBarcodeIsbn = false }, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        var listed = (await ListAsync(admin)).ToDictionary(file => file!["path"]!.GetValue<string>(), file => file!["detail"]!.GetValue<string>());
        Assert.Equal(["Cover/Cover 01.cbr", "Cut/Cut 01.cbr"], listed.Keys);
        Assert.Contains("page 1 (1.jpg: ", listed["Cover/Cover 01.cbr"], StringComparison.Ordinal);
        Assert.Contains("ends early", listed["Cut/Cut 01.cbr"], StringComparison.Ordinal);

        var books = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray();
        var id = books.Single(book => book!["name"]!.GetValue<string>() == "Reader 01")!["id"]!.GetValue<string>();
        try
        {
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/stripwolf/v1/books/{id}/pages/2", Ct)).StatusCode);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or OperationCanceledException)
        {
            // the answer had started when the damage showed
        }
        Assert.Equal(["Cover/Cover 01.cbr", "Cut/Cut 01.cbr", "Reader/Reader 01.cbr"], (await ListAsync(admin)).Select(file => file!["path"]!.GetValue<string>()));
    }
}
