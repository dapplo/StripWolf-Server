using System.IO.Compression;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using SixLabors.ImageSharp;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>"Make smaller" of oversized books (docs/architecture.md, "Smaller copies")</summary>
public class SmallerCopyServerTests
{
    private const string Admin = "/api/stripwolf/v1/admin";
    private const string Books = "/api/stripwolf/v1/books";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly byte[][] Pages = [.. Enumerable.Range(1, 3).Select(seed => CoreTestFiles.OversizedJpeg(400, 600, seed))];

    private static readonly byte[] Png = CoreTestFiles.Png(40, 60);

    private static List<(string, byte[])> Entries() => [("Scan 01.jpg", Pages[0]), ("Scan 02.jpg", Pages[1]), ("Scan 03.png", Png), ("Scan 04.jpg", Pages[2])];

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

        public async Task<JsonNode> SmallerAsync(string id) => await TestServer.JsonAsync(await Client.GetAsync($"{Admin}/books/{id}/smaller", Ct));

        public async Task<string> SmallerStateAsync(string id) => (await SmallerAsync(id))["state"]!.GetValue<string>();

        public async Task<JsonNode> BookAsync(string id) => await TestServer.JsonAsync(await Client.GetAsync($"{Books}/{id}", Ct));

        public async Task<Dictionary<string, string>> IdsAsync() =>
            (await TestServer.JsonAsync(await Client.GetAsync($"{Books}?library_id={LibraryId}&unpaged=true", Ct)))["content"]!.AsArray()
                .ToDictionary(book => book!["name"]!.GetValue<string>(), book => book!["id"]!.GetValue<string>());

        public async Task<byte[]> PageAsync(string id, int page)
        {
            using var response = await Client.GetAsync($"{Books}/{id}/pages/{page}", Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadAsByteArrayAsync(Ct);
        }

        public async Task MakeSmallerAsync(string id)
        {
            using var started = await Client.PostAsync($"{Admin}/books/{id}/smaller", null, Ct);
            Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
            await DocumentTests.SettleAsync(Server);
            Assert.Equal("READY", await SmallerStateAsync(id));
        }
    }

    /// <summary>A library with the oversized "Aldebaran 1.cbr" and "Aldebaran 2.cbz", and "Aldebaran 3.cbz" of ordinary size</summary>
    private static async Task<Setup> StartAsync(bool writable = false, bool convertToCbz = true)
    {
        var server = new TestServer();
        var series = Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Aldebaran")).FullName;
        CoreTestFiles.WriteRar(Path.Combine(series, "Aldebaran 1.cbr"), Entries());
        CoreTestFiles.WriteZip(Path.Combine(series, "Aldebaran 2.cbz"), Entries());
        CoreTestFiles.WriteZip(Path.Combine(series, "Aldebaran 3.cbz"), [("01.jpg", CoreTestFiles.Jpeg(400, 600)), ("02.jpg", CoreTestFiles.Jpeg(400, 600))]);
        var client = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        server.Services.GetRequiredService<SmallerCopyService>().WorthwhileBytes = 1000;
        var write = Path.Combine(server.Root, "write");
        var library = await TestServer.JsonAsync(await client.PostAsJsonAsync($"{Admin}/libraries",
            new { name = "Comics", root = server.LibraryPath, writable, writePath = writable ? null : write, convertToCbz }, Ct));
        await DocumentTests.SettleAsync(server);
        return new Setup(server, client, library["id"]!.GetValue<string>(), writable ? server.LibraryPath : write);
    }

    [Theory]
    [InlineData("Aldebaran 1", "Aldebaran 1.cbr")]
    [InlineData("Aldebaran 2", "Aldebaran 2.cbz")]
    public async Task An_oversized_book_is_read_from_its_smaller_copy_until_it_goes_back_to_the_original(string name, string fileName)
    {
        using var setup = await StartAsync();
        var id = (await setup.IdsAsync())[name];
        var original = Path.Combine(setup.Series, fileName);
        var bytes = await File.ReadAllBytesAsync(original, Ct);

        var offer = await setup.SmallerAsync(id);
        Assert.Equal("AVAILABLE", offer["state"]!.GetValue<string>());
        Assert.Equal(bytes.Length, offer["originalBytes"]!.GetValue<long>());
        Assert.InRange(offer["smallerBytes"]!.GetValue<long>(), 1000, bytes.Length / 2);
        Assert.Equal(4, offer["pagesTotal"]!.GetValue<int>());
        Assert.False(offer["canDeleteOriginal"]!.GetValue<bool>());
        string etag;
        using (var response = await setup.Client.GetAsync($"{Books}/{id}/pages/1", Ct))
        {
            etag = response.Headers.ETag!.Tag;
        }

        await setup.MakeSmallerAsync(id);

        // the pages have the same size in pixels and far fewer bytes; the PNG is untouched, and so is the original
        for (var page = 1; page <= 4; page++)
        {
            var (before, after) = (Entries()[page - 1].Item2, await setup.PageAsync(id, page));
            Assert.Equal(Image.Identify(before).Size, Image.Identify(after).Size);
            if (page == 3)
            {
                Assert.Equal(before, after);
            }
            else
            {
                Assert.InRange(after.Length, 1, before.Length * 0.6);
            }
        }
        Assert.Equal(bytes, await File.ReadAllBytesAsync(original, Ct));
        // a browser that kept the original's page asks again and gets the new one
        using (var again = new HttpRequestMessage(HttpMethod.Get, $"{Books}/{id}/pages/1"))
        {
            again.Headers.TryAddWithoutValidation("If-None-Match", etag);
            using var response = await setup.Client.SendAsync(again, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        var cbz = Path.Combine(setup.Stored, name + ".cbz");
        using (var zip = ZipFile.OpenRead(cbz))
        {
            Assert.Equal(["0001.jpg", "0002.jpg", "0003.png", "0004.jpg", "ComicInfo.xml"], zip.Entries.Select(entry => entry.FullName));
        }
        var size = new FileInfo(cbz).Length;
        var book = await setup.BookAsync(id);
        Assert.Equal(size, book["sizeBytes"]!.GetValue<long>());
        Assert.Equal(bytes.Length, book["original"]!["sizeBytes"]!.GetValue<long>());
        var ready = await setup.SmallerAsync(id);
        Assert.Equal((size, (long)bytes.Length), (ready["smallerBytes"]!.GetValue<long>(), ready["originalBytes"]!.GetValue<long>()));
        // both downloads are there
        Assert.True((await setup.Client.GetByteArrayAsync($"{Books}/{id}/file?format=cbz", Ct)).Length < bytes.Length / 2);
        Assert.Equal(bytes, await setup.Client.GetByteArrayAsync($"{Books}/{id}/file?rendition=original", Ct));
        // another scan keeps it, and the server cannot delete an original it only reads
        await setup.ScanAsync();
        Assert.Equal("READY", await setup.SmallerStateAsync(id));
        using (var keep = await setup.Client.PostAsync($"{Admin}/books/{id}/smaller/keep", null, Ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, keep.StatusCode);
        }
        Assert.True(File.Exists(original));

        using (var back = await setup.Client.DeleteAsync($"{Admin}/books/{id}/smaller", Ct))
        {
            Assert.Equal("AVAILABLE", (await TestServer.JsonAsync(back))["state"]!.GetValue<string>());
        }
        Assert.False(File.Exists(cbz));
        Assert.Equal(Pages[0], await setup.PageAsync(id, 1));
        Assert.Equal(bytes.Length, (await setup.BookAsync(id))["sizeBytes"]!.GetValue<long>());
    }

    [Theory]
    [InlineData("Aldebaran 1")]
    [InlineData("Aldebaran 2")]
    public async Task The_pages_of_the_original_can_still_be_read_beside_the_smaller_copy(string name)
    {
        using var setup = await StartAsync();
        var id = (await setup.IdsAsync())[name];
        // without a smaller copy both are the same page
        using (var before = await setup.Client.GetAsync($"{Books}/{id}/pages/1?rendition=original", Ct))
        {
            Assert.Equal(Pages[0], await before.Content.ReadAsByteArrayAsync(Ct));
        }
        await setup.MakeSmallerAsync(id);

        using var smaller = await setup.Client.GetAsync($"{Books}/{id}/pages/4", Ct);
        using var original = await setup.Client.GetAsync($"{Books}/{id}/pages/4?rendition=original", Ct);
        Assert.Equal(Pages[2], await original.Content.ReadAsByteArrayAsync(Ct));
        Assert.True((await smaller.Content.ReadAsByteArrayAsync(Ct)).Length < Pages[2].Length);
        Assert.NotEqual(smaller.Headers.ETag, original.Headers.ETag);
        // reading the original changes nothing about the copy
        Assert.Equal("READY", await setup.SmallerStateAsync(id));
        using var unknown = await setup.Client.GetAsync($"{Books}/{id}/pages/1?rendition=cbz", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task The_smaller_copy_takes_the_place_of_an_original_that_was_deleted_by_hand()
    {
        using var setup = await StartAsync();
        var id = (await setup.IdsAsync())["Aldebaran 1"];
        var seriesId = (await setup.BookAsync(id))["seriesId"]!.GetValue<string>();
        (await setup.Client.PatchAsJsonAsync($"{Books}/{id}/read-progress", new { page = 2 }, Ct)).EnsureSuccessStatusCode();
        await setup.MakeSmallerAsync(id);
        var hash = (await setup.BookAsync(id))["fileHash"]!.GetValue<string>();
        var smaller = await setup.PageAsync(id, 1);

        File.Delete(Path.Combine(setup.Series, "Aldebaran 1.cbr"));
        await setup.ScanAsync();

        var place = Path.Combine(setup.Write, "Aldebaran", "Aldebaran 1.cbz");
        Assert.True(File.Exists(place));
        Assert.False(File.Exists(Path.Combine(setup.Stored, "Aldebaran 1.cbz")));
        Assert.Equal(id, (await setup.IdsAsync())["Aldebaran 1"]);
        var book = await setup.BookAsync(id);
        Assert.Equal(place, book["url"]!.GetValue<string>());
        Assert.Equal(seriesId, book["seriesId"]!.GetValue<string>());
        Assert.False(book["deleted"]!.GetValue<bool>());
        Assert.Equal("READY", book["media"]!["status"]!.GetValue<string>());
        Assert.Equal(4, book["media"]!["pagesCount"]!.GetValue<int>());
        Assert.Equal(hash, book["fileHash"]!.GetValue<string>());
        Assert.Equal(2, book["readProgress"]!["page"]!.GetValue<int>());
        Assert.Null(book["original"]);
        Assert.Equal(smaller, await setup.PageAsync(id, 1));
        Assert.Equal("NONE", await setup.SmallerStateAsync(id));
        await setup.ScanAsync();
        Assert.Equal(3, (await setup.IdsAsync()).Count);
        Assert.Equal(place, (await setup.BookAsync(id))["url"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_move_the_server_could_not_note_is_finished_by_the_next_scan()
    {
        using var setup = await StartAsync();
        var id = (await setup.IdsAsync())["Aldebaran 1"];
        await setup.MakeSmallerAsync(id);
        var place = Path.Combine(Directory.CreateDirectory(Path.Combine(setup.Write, "Aldebaran")).FullName, "Aldebaran 1.cbz");
        File.Delete(Path.Combine(setup.Series, "Aldebaran 1.cbr"));
        File.Move(Path.Combine(setup.Stored, "Aldebaran 1.cbz"), place);

        await setup.ScanAsync();

        Assert.Equal(id, (await setup.IdsAsync())["Aldebaran 1"]);
        Assert.Equal(place, (await setup.BookAsync(id))["url"]!.GetValue<string>());
        Assert.Equal(3, (await setup.IdsAsync()).Count);
    }

    [Theory]
    [InlineData("Aldebaran 1", "Aldebaran 1.cbr")]
    [InlineData("Aldebaran 2", "Aldebaran 2.cbz")]
    public async Task An_admin_deletes_the_original_where_the_server_may(string name, string fileName)
    {
        using var setup = await StartAsync(writable: true, convertToCbz: false);
        var id = (await setup.IdsAsync())[name];
        await setup.MakeSmallerAsync(id);
        Assert.True((await setup.SmallerAsync(id))["canDeleteOriginal"]!.GetValue<bool>());
        // marked while the smaller copy is in use: stays on its page
        (await setup.Client.PutAsJsonAsync($"{Books}/{id}/pages/2/type", new { type = "Advertisement", doublePage = false }, Ct)).EnsureSuccessStatusCode();

        using (var keep = await setup.Client.PostAsync($"{Admin}/books/{id}/smaller/keep", null, Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, keep.StatusCode);
        }
        await DocumentTests.SettleAsync(setup.Server);

        Assert.Equal([name + ".cbz"], Directory.GetFiles(setup.Series, name + ".*").Select(Path.GetFileName));
        Assert.Equal(id, (await setup.IdsAsync())[name]);
        var book = await setup.BookAsync(id);
        Assert.Equal(Path.Combine(setup.Series, name + ".cbz"), book["url"]!.GetValue<string>());
        Assert.Equal("READY", book["media"]!["status"]!.GetValue<string>());
        Assert.Equal(4, book["media"]!["pagesCount"]!.GetValue<int>());
        var pages = (await TestServer.JsonAsync(await setup.Client.GetAsync($"{Books}/{id}/pages", Ct))).AsArray();
        Assert.Equal("Advertisement", pages[1]!["type"]!.GetValue<string>());
        Assert.False(File.Exists(Path.Combine(setup.Stored, name + ".cbz")));
        Assert.NotEqual(fileName, name);
    }

    [Fact]
    public async Task A_changed_original_drops_its_smaller_copy_and_a_moved_one_keeps_it()
    {
        using var setup = await StartAsync();
        var ids = await setup.IdsAsync();
        foreach (var name in new[] { "Aldebaran 1", "Aldebaran 2" })
        {
            await setup.MakeSmallerAsync(ids[name]);
        }
        CoreTestFiles.WriteRar(Path.Combine(setup.Series, "Aldebaran 1.cbr"), Entries().Take(2));
        var moved = Path.Combine(Directory.CreateDirectory(Path.Combine(setup.Server.LibraryPath, "Betelgeuse")).FullName, "Aldebaran 2.cbz");
        File.Move(Path.Combine(setup.Series, "Aldebaran 2.cbz"), moved);

        await setup.ScanAsync();

        Assert.Equal(Pages[0], await setup.PageAsync(ids["Aldebaran 1"], 1));
        Assert.Equal("AVAILABLE", await setup.SmallerStateAsync(ids["Aldebaran 1"]));
        Assert.False(File.Exists(Path.Combine(setup.Stored, "Aldebaran 1.cbz")));
        Assert.Equal("READY", await setup.SmallerStateAsync(ids["Aldebaran 2"]));
        Assert.Equal(moved, (await setup.BookAsync(ids["Aldebaran 2"]))["url"]!.GetValue<string>());
    }

    [Fact]
    public async Task Nothing_is_offered_for_an_ordinary_book_and_only_admins_may_ask()
    {
        using var setup = await StartAsync();
        var ids = await setup.IdsAsync();
        Assert.Equal("NONE", await setup.SmallerStateAsync(ids["Aldebaran 3"]));
        using (var start = await setup.Client.PostAsync($"{Admin}/books/{ids["Aldebaran 3"]}/smaller", null, Ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, start.StatusCode);
        }
        using (var unknown = await setup.Client.GetAsync($"{Admin}/books/nothing/smaller", Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        }
        using var reader = setup.Server.WithApiKey(await DocumentTests.UserAsync(setup.Server, setup.Client, "reader@example.org", ["PAGE_STREAMING", "FILE_DOWNLOAD"], null));
        using var refused = await reader.PostAsync($"{Admin}/books/{ids["Aldebaran 1"]}/smaller", null, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
    }
}
