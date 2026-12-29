using System.IO.Compression;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;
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

        /// <summary>Tries out the pages of a book and answers with the offer afterwards</summary>
        public async Task<JsonNode> TryOutAsync(string id)
        {
            using var started = await Client.PostAsync($"{Admin}/books/{id}/smaller/samples", null, Ct);
            Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
            for (var tries = 0; tries < 600; tries++)
            {
                var offer = await SmallerAsync(id);
                if (offer["state"]!.GetValue<string>() != "TRYING")
                {
                    return offer;
                }
                await Task.Delay(50, Ct);
            }
            throw new TimeoutException("The pages were not tried out");
        }

        public async Task MakeSmallerAsync(string id, string? resolution = null)
        {
            using var started = await Client.PostAsync($"{Admin}/books/{id}/smaller" + (resolution is null ? "" : "?resolution=" + resolution), null, Ct);
            Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
            await DocumentTests.SettleAsync(Server);
            Assert.Equal("READY", await SmallerStateAsync(id));
        }
    }

    /// <summary>The test books are a thousand times smaller than the real ones</summary>
    internal static void OfferSmallBooks(TestServer server)
    {
        var smaller = server.Services.GetRequiredService<SmallerCopyService>();
        (smaller.LargeBookBytes, smaller.LargePageBytes, smaller.WorthwhileBytes) = (1000, 1000, 1000);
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
        OfferSmallBooks(server);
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
        Assert.Null(offer["choices"]);
        offer = await setup.TryOutAsync(id);
        var choice = Assert.Single(offer["choices"]!.AsArray())!;
        Assert.Equal(("SAME", true), (choice["resolution"]!.GetValue<string>(), choice["recommended"]!.GetValue<bool>()));
        var expected = choice["bytes"]!.GetValue<long>();
        Assert.InRange(expected, 1000, bytes.Length * 0.6);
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
        Assert.InRange(size, expected * 0.8, expected * 1.2);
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
    public async Task The_smallest_file_also_scales_ordinary_scans_down()
    {
        using var server = new TestServer();
        var series = Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Manga")).FullName;
        var page = CoreTestFiles.OversizedJpeg(2013, 3081);
        CoreTestFiles.WriteZip(Path.Combine(series, "Manga 1.cbz"), [("a.jpg", page), ("b.jpg", page)]);
        using var client = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        OfferSmallBooks(server);
        var library = await TestServer.JsonAsync(await client.PostAsJsonAsync($"{Admin}/libraries",
            new { name = "Manga", root = server.LibraryPath, writable = true, convertToCbz = false }, Ct));
        await DocumentTests.SettleAsync(server);
        using var setup = new Setup(server, client, library["id"]!.GetValue<string>(), server.LibraryPath);
        var id = (await setup.IdsAsync())["Manga 1"];

        var choices = (await setup.TryOutAsync(id))["choices"]!.AsArray();
        Assert.Equal(["SAME", "SMALLEST"], choices.Select(choice => choice!["resolution"]!.GetValue<string>()));

        await setup.MakeSmallerAsync(id, "SMALLEST");
        Assert.Equal((1411, 2160), Dimensions(await setup.PageAsync(id, 1)));
    }

    [Fact]
    public async Task A_manga_of_very_large_pages_keeps_its_colour_cover_and_gets_lighter_pages()
    {
        using var server = new TestServer();
        var series = Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Cuckoos")).FullName;
        var (cover, page) = (CoreTestFiles.OversizedJpeg(1000, 1500), CoreTestFiles.MangaPng(2880, 4608));
        CoreTestFiles.WriteZip(Path.Combine(series, "Cuckoos 1.cbz"), [("a.jpg", cover), ("b.png", page), ("c.png", page)]);
        using var client = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        OfferSmallBooks(server);
        var library = await TestServer.JsonAsync(await client.PostAsJsonAsync($"{Admin}/libraries",
            new { name = "Manga", root = server.LibraryPath, writable = true, convertToCbz = false }, Ct));
        await DocumentTests.SettleAsync(server);
        using var setup = new Setup(server, client, library["id"]!.GetValue<string>(), server.LibraryPath);
        var id = (await setup.IdsAsync())["Cuckoos 1"];
        // written into the copy while it is made: its pages have other names there
        (await client.PutAsJsonAsync($"{Books}/{id}/pages/3/type", new { type = "Advertisement", doublePage = false }, Ct)).EnsureSuccessStatusCode();

        var offer = await setup.TryOutAsync(id);
        var choices = offer["choices"]!.AsArray();
        Assert.Equal("REDUCED", choices[0]!["resolution"]!.GetValue<string>());
        Assert.Equal("SMALLEST", choices[^1]!["resolution"]!.GetValue<string>());
        Assert.Equal([true, .. Enumerable.Repeat(false, choices.Count - 1)], choices.Select(choice => choice!["recommended"]!.GetValue<bool>()));
        Assert.True(choices[^1]!["bytes"]!.GetValue<long>() < choices[0]!["bytes"]!.GetValue<long>());
        Assert.Equal(2, offer["samplePage"]!.GetValue<int>());
        using (var sample = await client.GetAsync($"{Admin}/books/{id}/smaller/samples/REDUCED", Ct))
        {
            Assert.Equal("image/png", sample.Content.Headers.ContentType!.MediaType);
            Assert.Equal((1920, 3072), Dimensions(await sample.Content.ReadAsByteArrayAsync(Ct)));
        }
        using (var smallest = await client.GetAsync($"{Admin}/books/{id}/smaller/samples/SMALLEST", Ct))
        {
            Assert.Equal((1350, 2160), Dimensions(await smallest.Content.ReadAsByteArrayAsync(Ct)));
        }
        // every page tried out can be seen, described as it is sent
        foreach (var choice in choices)
        {
            var samples = choice!["samples"]!.AsArray();
            Assert.Equal([1, 2, 3], samples.Select(tried => tried!["number"]!.GetValue<int>()));
            foreach (var tried in samples)
            {
                var image = await client.GetByteArrayAsync($"{Admin}/books/{id}/smaller/samples/{choice["resolution"]}?page={tried!["number"]}", Ct);
                Assert.Equal(tried["bytes"]!.GetValue<long>(), image.Length);
                Assert.Equal((tried["width"]!.GetValue<int>(), tried["height"]!.GetValue<int>()), Dimensions(image));
            }
        }
        using (var untried = await client.GetAsync($"{Admin}/books/{id}/smaller/samples/REDUCED?page=4", Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, untried.StatusCode);
        }
        foreach (var unknown in new[] { $"{Admin}/books/{id}/smaller/samples/HUGE", $"{Admin}/books/nothing/smaller/samples/REDUCED" })
        {
            using var refused = await client.GetAsync(unknown, Ct);
            Assert.Contains(refused.StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.NotFound });
        }

        await setup.MakeSmallerAsync(id, "REDUCED");

        foreach (var (number, type, size) in new[] { (1, "image/jpeg", (1000, 1500)), (2, "image/png", (1920, 3072)), (3, "image/png", (1920, 3072)) })
        {
            using var response = await client.GetAsync($"{Books}/{id}/pages/{number}", Ct);
            Assert.Equal(type, response.Content.Headers.ContentType!.MediaType);
            Assert.Equal(size, Dimensions(await response.Content.ReadAsByteArrayAsync(Ct)));
        }
        using (var original = await client.GetAsync($"{Books}/{id}/pages/2?rendition=original", Ct))
        {
            Assert.Equal(page, await original.Content.ReadAsByteArrayAsync(Ct));
        }
        // the list describes the original's pages, or on request those of the copy
        foreach (var (query, width, bytes) in new[] { ("", 2880, page.Length), ("?rendition=cbz", 1920, (await setup.PageAsync(id, 3)).Length) })
        {
            var listed = (await TestServer.JsonAsync(await client.GetAsync($"{Books}/{id}/pages{query}", Ct)))[2]!;
            Assert.Equal((width, bytes, "Advertisement"), (listed["width"]!.GetValue<int>(), listed["sizeBytes"]!.GetValue<int>(), listed["type"]!.GetValue<string>()));
            Assert.Equal("", listed["fileName"]!.GetValue<string>());
        }
        using (var unknown = await client.GetAsync($"{Books}/{id}/pages?rendition=original", Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        }

        (await client.PostAsync($"{Admin}/books/{id}/smaller/keep", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);

        var pages = (await TestServer.JsonAsync(await client.GetAsync($"{Books}/{id}/pages", Ct))).AsArray();
        Assert.Equal(["image/jpeg", "image/png", "image/png"], pages.Select(each => each!["mediaType"]!.GetValue<string>()));
        Assert.Equal(1920, pages[2]!["width"]!.GetValue<int>());
        Assert.Equal("Advertisement", pages[2]!["type"]!.GetValue<string>());
        Assert.Equal("NONE", await setup.SmallerStateAsync(id));
    }

    [Fact]
    public async Task A_book_in_printing_inks_says_that_its_copy_has_screen_colours()
    {
        using var setup = await StartAsync();
        using var page = Image.Load<Rgb24>(Pages[0]);
        using var inks = new MemoryStream();
        page.SaveAsJpeg(inks, new JpegEncoder { Quality = 100, ColorType = JpegColorType.Ycck });
        CoreTestFiles.WriteZip(Path.Combine(setup.Series, "Aldebaran 4.cbz"), [("01.jpg", Pages[1]), ("02.jpg", inks.ToArray())]);
        await setup.ScanAsync();
        var ids = await setup.IdsAsync();

        Assert.False(Assert.Single((await setup.TryOutAsync(ids["Aldebaran 2"]))["choices"]!.AsArray())!["screenColours"]!.GetValue<bool>());
        Assert.True(Assert.Single((await setup.TryOutAsync(ids["Aldebaran 4"]))["choices"]!.AsArray())!["screenColours"]!.GetValue<bool>());
        await setup.MakeSmallerAsync(ids["Aldebaran 4"]);

        using var read = Image.Load<Rgb24>(await setup.PageAsync(ids["Aldebaran 4"], 2));
        Assert.Equal(JpegColorType.YCbCrRatio420, read.Metadata.GetJpegMetadata().ColorType);
    }

    [Fact]
    public async Task Coloured_png_pages_become_jpegs_that_are_found_under_their_new_names()
    {
        using var server = new TestServer();
        var series = Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Poster")).FullName;
        byte[] page;
        using (var scan = Image.Load(CoreTestFiles.OversizedJpeg(800, 1200)))
        using (var png = new MemoryStream())
        {
            scan.SaveAsPng(png);
            page = png.ToArray();
        }
        CoreTestFiles.WriteRar(Path.Combine(series, "Poster 1.cbr"), [("a.png", page), ("b.png", page)]);
        using var client = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        OfferSmallBooks(server);
        var library = await TestServer.JsonAsync(await client.PostAsJsonAsync($"{Admin}/libraries",
            new { name = "Posters", root = server.LibraryPath, writePath = Path.Combine(server.Root, "write"), convertToCbz = true }, Ct));
        await DocumentTests.SettleAsync(server);
        using var setup = new Setup(server, client, library["id"]!.GetValue<string>(), Path.Combine(server.Root, "write"));
        var id = (await setup.IdsAsync())["Poster 1"];
        await setup.MakeSmallerAsync(id);

        using (var response = await client.GetAsync($"{Books}/{id}/pages/2", Ct))
        {
            Assert.Equal("image/jpeg", response.Content.Headers.ContentType!.MediaType);
            Assert.True((await response.Content.ReadAsByteArrayAsync(Ct)).Length < page.Length);
        }
        // whoever asks for a PNG gets one, although the page was one before
        using (var converted = await client.GetAsync($"{Books}/{id}/pages/2?convert=png", Ct))
        {
            Assert.Equal("image/png", converted.Content.Headers.ContentType!.MediaType);
            Assert.Equal((800, 1200), Dimensions(await converted.Content.ReadAsByteArrayAsync(Ct)));
        }
        File.Delete(Path.Combine(series, "Poster 1.cbr"));
        await setup.ScanAsync();
        Assert.Equal(id, (await setup.IdsAsync())["Poster 1"]);
        Assert.Equal((800, 1200), Dimensions(await setup.PageAsync(id, 1)));
    }

    [Theory]
    [InlineData(95, true)] // about a quarter less
    [InlineData(91, false)] // hardly anything
    public async Task A_trial_offers_what_it_found_also_when_it_is_less_than_expected(int quality, bool offered)
    {
        using var setup = await StartAsync();
        // coarse grain takes many bytes in any JPEG
        var random = new Random(7);
        using var page = new Image<Rgb24>(400, 600);
        page.ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                foreach (ref var pixel in rows.GetRowSpan(y))
                {
                    var grain = random.Next(-45, 46);
                    pixel = new Rgb24((byte)(130 + grain), (byte)(110 + grain), (byte)(90 + grain));
                }
            }
        });
        using var jpeg = new MemoryStream();
        page.SaveAsJpeg(jpeg, new JpegEncoder { Quality = quality, ColorType = JpegColorType.YCbCrRatio420 });
        CoreTestFiles.WriteZip(Path.Combine(setup.Series, "Aldebaran 4.cbz"), [("01.jpg", jpeg.ToArray()), ("02.jpg", jpeg.ToArray())]);
        await setup.ScanAsync();
        var id = (await setup.IdsAsync())["Aldebaran 4"];

        var offer = await setup.TryOutAsync(id);

        Assert.Equal("AVAILABLE", offer["state"]!.GetValue<string>());
        var choices = offer["choices"]!.AsArray();
        if (!offered)
        {
            Assert.Empty(choices);
            return;
        }
        var share = Assert.Single(choices)!["bytes"]!.GetValue<double>() / offer["originalBytes"]!.GetValue<double>();
        Assert.InRange(share, 0.6, 0.8);
        await setup.MakeSmallerAsync(id);
    }

    [Fact]
    public async Task A_book_of_ordinary_size_is_not_offered_however_many_bytes_its_pages_take()
    {
        using var setup = await StartAsync();
        var id = (await setup.IdsAsync())["Aldebaran 2"];
        var smaller = setup.Server.Services.GetRequiredService<SmallerCopyService>();
        smaller.LargeBookBytes = 300L * 1024 * 1024;
        Assert.Equal("NONE", await setup.SmallerStateAsync(id));
        (smaller.LargeBookBytes, smaller.LargePageBytes) = (1000, 2 * 1024 * 1024);
        Assert.Equal("NONE", await setup.SmallerStateAsync(id));
        using var tried = await setup.Client.PostAsync($"{Admin}/books/{id}/smaller/samples", null, Ct);
        Assert.Equal(HttpStatusCode.Conflict, tried.StatusCode);
    }

    private static (int Width, int Height) Dimensions(byte[] image) => Image.Identify(image) is var info ? (info.Width, info.Height) : default;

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
