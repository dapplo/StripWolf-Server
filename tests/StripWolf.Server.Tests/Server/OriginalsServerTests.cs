using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>Replacing the originals of converted books (docs/architecture.md, "Replacing the originals")</summary>
public class OriginalsServerTests
{
    private const string Admin = "/api/stripwolf/v1/admin";
    private const string Books = "/api/stripwolf/v1/books";
    private const string Originals = Admin + "/conversions/originals";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Setup(TestServer Server, HttpClient Client, string LibraryId, string Write) : IDisposable
    {
        public string Series => Path.Combine(Server.LibraryPath, "Aldebaran");

        public string Stored => Path.Combine(Write, ".stripwolf-converted", "Aldebaran");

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

        public async Task MakeWritableAsync() =>
            (await Client.PatchAsJsonAsync($"{Admin}/libraries/{LibraryId}", new { writable = true }, Ct)).EnsureSuccessStatusCode();

        public async Task<JsonNode?> OriginalsAsync() =>
            (await TestServer.JsonAsync(await Client.GetAsync($"{Originals}?library_id={LibraryId}", Ct))).AsArray().SingleOrDefault();

        public async Task<HttpStatusCode> ReplaceAsync()
        {
            using var response = await Client.PostAsync($"{Originals}/{LibraryId}/replace", null, Ct);
            await DocumentTests.SettleAsync(Server);
            return response.StatusCode;
        }

        public async Task<JsonNode> BookAsync(string id) => await TestServer.JsonAsync(await Client.GetAsync($"{Books}/{id}", Ct));

        public async Task<Dictionary<string, string>> IdsAsync() =>
            (await TestServer.JsonAsync(await Client.GetAsync($"{Books}?library_id={LibraryId}&unpaged=true", Ct)))["content"]!.AsArray()
                .ToDictionary(book => book!["name"]!.GetValue<string>(), book => book!["id"]!.GetValue<string>());

        /// <summary>The books the search finds whose original was replaced</summary>
        public Task<List<string>> ReplacedAsync() => FindAsync(new { originalReplaced = new { @operator = "isTrue" } });

        /// <summary>The books the search finds of which the server made a CBZ, or made none</summary>
        public Task<List<string>> ConvertedAsync(bool converted = true) => FindAsync(new { converted = new { @operator = converted ? "isTrue" : "isFalse" } });

        private async Task<List<string>> FindAsync(object condition)
        {
            using var response = await Client.PostAsJsonAsync($"{Books}/list?sort=metadata.title,asc",
                new { condition }, Ct);
            return (await TestServer.JsonAsync(response))["content"]!.AsArray().Select(book => book!["name"]!.GetValue<string>()).Order().ToList();
        }

        public async Task<byte[]> PageAsync(string id, int page)
        {
            using var response = await Client.GetAsync($"{Books}/{id}/pages/{page}", Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadAsByteArrayAsync(Ct);
        }
    }

    /// <summary>A read-only library with a write folder: a PDF (converted), an oversized CBR (made smaller) and an ordinary CBZ</summary>
    private static async Task<Setup> StartAsync()
    {
        var server = new TestServer();
        var series = Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Aldebaran")).FullName;
        File.WriteAllBytes(Path.Combine(series, "Aldebaran 1.pdf"), DocumentServer.ComicPdf());
        CoreTestFiles.WriteRar(Path.Combine(series, "Aldebaran 2.cbr"),
            [("a.jpg", CoreTestFiles.OversizedJpeg(400, 600, 1)), ("b.jpg", CoreTestFiles.OversizedJpeg(400, 600, 2))]);
        CoreTestFiles.WriteZip(Path.Combine(series, "Aldebaran 3.cbz"), [("01.jpg", CoreTestFiles.Jpeg(400, 600)), ("02.jpg", CoreTestFiles.Jpeg(400, 600))]);
        var client = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        SmallerCopyServerTests.OfferSmallBooks(server);
        var write = Path.Combine(server.Root, "write");
        var library = await TestServer.JsonAsync(await client.PostAsJsonAsync($"{Admin}/libraries",
            new { name = "Comics", root = server.LibraryPath, writePath = write, convertToCbz = true }, Ct));
        await DocumentTests.SettleAsync(server);
        var setup = new Setup(server, client, library["id"]!.GetValue<string>(), write);
        (await client.PostAsync($"{Admin}/books/{(await setup.IdsAsync())["Aldebaran 2"]}/smaller", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        return setup;
    }

    [Fact]
    public async Task Converted_books_take_the_place_of_their_originals_once_the_library_is_writable()
    {
        using var setup = await StartAsync();
        var ids = await setup.IdsAsync();
        string[] converted = ["Aldebaran 1", "Aldebaran 2"];
        (await setup.Client.PatchAsJsonAsync($"{Books}/{ids["Aldebaran 1"]}/read-progress", new { page = 2 }, Ct)).EnsureSuccessStatusCode();
        var before = new Dictionary<string, (JsonNode Book, byte[] Page)>();
        foreach (var name in converted)
        {
            before[name] = (await setup.BookAsync(ids[name]), await setup.PageAsync(ids[name], 1));
        }

        // read-only: nothing may go
        var readOnly = await setup.OriginalsAsync();
        Assert.Equal((0, 2), (readOnly!["books"]!.GetValue<int>(), readOnly["readOnlyBooks"]!.GetValue<int>()));
        Assert.Equal(HttpStatusCode.Conflict, await setup.ReplaceAsync());
        Assert.True(File.Exists(Path.Combine(setup.Series, "Aldebaran 1.pdf")));

        await setup.MakeWritableAsync();
        await DocumentTests.SettleAsync(setup.Server);
        var originals = await setup.OriginalsAsync();
        Assert.Equal((2, 1, 0), (originals!["books"]!.GetValue<int>(), originals["smallerCopies"]!.GetValue<int>(), originals["readOnlyBooks"]!.GetValue<int>()));
        Assert.Equal(new[] { "Aldebaran 1.pdf", "Aldebaran 2.cbr" }.Sum(file => new FileInfo(Path.Combine(setup.Series, file)).Length), originals["originalBytes"]!.GetValue<long>());
        Assert.Empty(await setup.ReplacedAsync());
        Assert.Equal(converted, await setup.ConvertedAsync());
        Assert.Equal(HttpStatusCode.Accepted, await setup.ReplaceAsync());

        async Task CheckAsync()
        {
            Assert.Equal(converted, await setup.ReplacedAsync());
            Assert.Equal(converted, await setup.ConvertedAsync());
            Assert.Equal(["Aldebaran 3"], await setup.ConvertedAsync(false));
            Assert.Equal(["Aldebaran 1.cbz", "Aldebaran 2.cbz", "Aldebaran 3.cbz"], Directory.GetFiles(setup.Series).Select(Path.GetFileName).Order());
            Assert.Empty(Directory.Exists(setup.Stored) ? Directory.GetFiles(setup.Stored) : []);
            Assert.Equal(ids, await setup.IdsAsync());
            foreach (var name in converted)
            {
                var book = await setup.BookAsync(ids[name]);
                Assert.Equal(Path.Combine(setup.Series, name + ".cbz"), book["url"]!.GetValue<string>());
                Assert.Equal("READY", book["media"]!["status"]!.GetValue<string>());
                Assert.Equal(before[name].Book["media"]!["pagesCount"]!.GetValue<int>(), book["media"]!["pagesCount"]!.GetValue<int>());
                Assert.Equal(before[name].Book["fileHash"]!.GetValue<string>(), book["fileHash"]!.GetValue<string>());
                Assert.Equal(before[name].Book["seriesId"]!.GetValue<string>(), book["seriesId"]!.GetValue<string>());
                Assert.Equal(before[name].Book["metadata"]!["title"]!.GetValue<string>(), book["metadata"]!["title"]!.GetValue<string>());
                Assert.Null(book["original"]);
                Assert.Equal(before[name].Page, await setup.PageAsync(ids[name], 1));
            }
            Assert.Equal(2, (await setup.BookAsync(ids["Aldebaran 1"]))["readProgress"]!["page"]!.GetValue<int>());
            Assert.Null(await setup.OriginalsAsync());
        }
        await CheckAsync();
        await setup.ScanAsync();
        await CheckAsync();
    }

    [Fact]
    public async Task Books_replaced_before_it_was_noted_are_found_by_their_conversion()
    {
        using var setup = await StartAsync();
        await setup.MakeWritableAsync();
        Assert.Equal(HttpStatusCode.Accepted, await setup.ReplaceAsync());
        var database = setup.Server.Services.GetRequiredService<StripWolf.Server.Persistence.Database>();
        await database.WriteAsync(session =>
        {
            session.Exec("ALTER TABLE book_file_write DROP COLUMN original_replaced_date;");
            StripWolf.Server.Persistence.Migrations.M0001Initial.PatchPreRelease(session);
            StripWolf.Server.Persistence.Migrations.M0001Initial.PatchPreRelease(session);
            return true;
        }, Ct);
        // the smaller copy of a CBR is not told from one of a CBZ
        Assert.Equal(["Aldebaran 1"], await setup.ReplacedAsync());
    }

    [Fact]
    public async Task An_original_in_the_write_folder_is_replaced_there_and_a_one_shot_keeps_its_series()
    {
        using var server = new TestServer();
        var write = Path.Combine(server.Root, "write");
        var uploaded = Directory.CreateDirectory(Path.Combine(write, "Uploaded")).FullName;
        var oneshots = Directory.CreateDirectory(Path.Combine(write, "_oneshots")).FullName;
        File.WriteAllBytes(Path.Combine(uploaded, "Uploaded 1.pdf"), DocumentServer.ComicPdf());
        File.WriteAllBytes(Path.Combine(oneshots, "Alone.pdf"), DocumentServer.ComicPdf());
        using var client = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var library = await TestServer.JsonAsync(await client.PostAsJsonAsync($"{Admin}/libraries",
            new { name = "Comics", root = server.LibraryPath, writePath = write, convertToCbz = true, oneshotsDirectory = "_oneshots" }, Ct));
        await DocumentTests.SettleAsync(server);
        using var setup = new Setup(server, client, library["id"]!.GetValue<string>(), write);
        var ids = await setup.IdsAsync();
        var series = (await setup.BookAsync(ids["Alone"]))["seriesId"]!.GetValue<string>();

        Assert.Equal(2, (await setup.OriginalsAsync())!["books"]!.GetValue<int>());
        Assert.Equal(HttpStatusCode.Accepted, await setup.ReplaceAsync());
        await setup.ScanAsync();

        Assert.Equal(ids, await setup.IdsAsync());
        Assert.Equal(Path.Combine(uploaded, "Uploaded 1.cbz"), (await setup.BookAsync(ids["Uploaded 1"]))["url"]!.GetValue<string>());
        var alone = await setup.BookAsync(ids["Alone"]);
        Assert.Equal(Path.Combine(oneshots, "Alone.cbz"), alone["url"]!.GetValue<string>());
        Assert.Equal(series, alone["seriesId"]!.GetValue<string>());
        Assert.Equal("READY", alone["media"]!["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task An_original_stays_when_its_converted_file_is_damaged_or_it_changed()
    {
        using var setup = await StartAsync();
        await setup.MakeWritableAsync();
        await DocumentTests.SettleAsync(setup.Server);
        var stored = Path.Combine(setup.Stored, "Aldebaran 1.cbz");
        var bytes = File.ReadAllBytes(stored);
        bytes[bytes.Length / 3] ^= 0xff;
        File.WriteAllBytes(stored, bytes);
        var changed = Path.Combine(setup.Series, "Aldebaran 2.cbr");
        File.SetLastWriteTimeUtc(changed, DateTime.UtcNow.AddMinutes(-10));

        Assert.Equal(HttpStatusCode.Accepted, await setup.ReplaceAsync());

        Assert.True(File.Exists(Path.Combine(setup.Series, "Aldebaran 1.pdf")));
        Assert.True(File.Exists(changed));
        Assert.Equal(["Aldebaran 1.pdf", "Aldebaran 2.cbr", "Aldebaran 3.cbz"], Directory.GetFiles(setup.Series).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task A_replacement_the_server_was_stopped_in_is_finished_by_the_next_scan()
    {
        using var setup = await StartAsync();
        await setup.MakeWritableAsync();
        await DocumentTests.SettleAsync(setup.Server);
        var ids = await setup.IdsAsync();
        var pdf = Path.Combine(setup.Series, "Aldebaran 1.pdf");
        var place = Path.Combine(setup.Series, "Aldebaran 1.cbz");

        // killed after the copy got its name, before the book was noted and the stored file deleted
        await setup.Server.Services.GetRequiredService<IConversionRepository>().SetReplacesAsync(ids["Aldebaran 1"], true, Ct);
        File.Delete(pdf);
        File.Copy(Path.Combine(setup.Stored, "Aldebaran 1.cbz"), place);
        await setup.ScanAsync();
        await setup.ScanAsync();

        Assert.Equal(ids, await setup.IdsAsync());
        Assert.Equal(place, (await setup.BookAsync(ids["Aldebaran 1"]))["url"]!.GetValue<string>());
        Assert.False(File.Exists(Path.Combine(setup.Stored, "Aldebaran 1.cbz")));
    }
}
