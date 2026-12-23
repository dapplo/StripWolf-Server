using System.IO.Hashing;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Persistence;
using StripWolf.Server.Tests.Core;
using SixLabors.ImageSharp.PixelFormats;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// Repeated pages (library option hashPages, docs/architecture.md "Repeated pages"): candidates from the archives' CRC-32, hashes only
/// for them, the admin's decision, readers skipping the page, and Komga's page-hash endpoints
/// </summary>
public class PageHashServerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The scanner's credit page every test comic shares</summary>
    private static readonly byte[] Credits = CoreTestFiles.Jpeg(300, 450, new Rgba32(250, 250, 250));

    /// <summary>A publisher's advert in only two books: below the default of three</summary>
    private static readonly byte[] Advert = CoreTestFiles.Jpeg(300, 450, new Rgba32(10, 200, 10));

    private static string CreditsHash => Convert.ToHexStringLower(XxHash128.Hash(Credits));

    /// <summary>A comic of two story pages of its own colour, with the credit page first or last and the advert when asked</summary>
    private static void WriteComic(string path, int color, bool creditsFirst = true, bool advert = false, bool credits = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var entries = new List<(string, byte[])>
        {
            ("01.jpg", CoreTestFiles.Jpeg(400, 600, new Rgba32((byte)color, 90, 160))),
            ("02.jpg", CoreTestFiles.Jpeg(400, 600, new Rgba32(90, (byte)color, 160))),
        };
        if (credits)
        {
            entries.Add((creditsFirst ? "00.jpg" : "99.jpg", Credits));
        }
        if (advert)
        {
            entries.Add(("50.jpg", Advert));
        }
        CoreTestFiles.WriteZip(path, entries);
    }

    private static async Task<string> LibraryAsync(HttpClient admin, string name, string root, bool hashPages)
    {
        using var response = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name, root, hashPages }, Ct);
        var library = await TestServer.JsonAsync(response);
        Assert.Equal(hashPages, library["hashPages"]!.GetValue<bool>());
        return library["id"]!.GetValue<string>();
    }

    private static async Task<Dictionary<string, string>> BookIdsAsync(HttpClient client) =>
        (await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray()
            .ToDictionary(book => book!["name"]!.GetValue<string>(), book => book!["id"]!.GetValue<string>());

    /// <summary>The page numbers the StripWolf API says to skip</summary>
    private static async Task<int[]> SkippedAsync(HttpClient client, string bookId) =>
        (await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/books/{bookId}/pages", Ct))).AsArray()
            .Where(page => page!["skip"]!.GetValue<bool>()).Select(page => page!["number"]!.GetValue<int>()).ToArray();

    private static Task<List<(string Book, int Number, string Hash, long? Crc)>> PagesAsync(TestServer server) =>
        server.Services.GetRequiredService<Database>().ReadAsync(session =>
        {
            var command = session.Command("SELECT b.name, mp.number, mp.file_hash, mp.crc32 FROM media_page mp JOIN book b ON b.book_key = mp.book_key ORDER BY b.name, mp.number");
            using var reader = command.ExecuteReader();
            var list = new List<(string, int, string, long?)>();
            while (reader.Read())
            {
                list.Add((reader.GetString(0), reader.GetInt32(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetInt64(3)));
            }
            return list;
        }, Ct);

    [Fact]
    public async Task Repeated_pages_are_found_from_checksums_and_skipped_once_marked()
    {
        using var server = new TestServer();
        WriteComic(Path.Combine(server.LibraryPath, "Alpha", "Alpha 1.cbz"), 10, creditsFirst: true, advert: true);
        WriteComic(Path.Combine(server.LibraryPath, "Alpha", "Alpha 2.cbz"), 30, creditsFirst: false, advert: true);
        WriteComic(Path.Combine(server.LibraryPath, "Beta", "Beta 1.cbz"), 50);
        WriteComic(Path.Combine(server.LibraryPath, "Gamma", "Gamma 1.cbz"), 70, creditsFirst: false);
        // an identical copy does not make a page more repeated
        File.Copy(Path.Combine(server.LibraryPath, "Beta", "Beta 1.cbz"), Path.Combine(server.LibraryPath, "Beta", "Beta 1 copy.cbz"));
        // the other library does not look for repeated pages: its books do not count and are never skipped
        WriteComic(Path.Combine(server.OtherLibraryPath, "Delta", "Delta 1.cbz"), 90);
        WriteComic(Path.Combine(server.OtherLibraryPath, "Delta", "Delta 2.cbz"), 110);

        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var comics = await LibraryAsync(admin, "Comics", server.LibraryPath, hashPages: true);
        var other = await LibraryAsync(admin, "Other", server.OtherLibraryPath, hashPages: false);
        await DocumentTests.SettleAsync(server);
        var books = await BookIdsAsync(admin);
        Assert.Equal(7, books.Count);

        // every archive page has its CRC; only the credit pages of the library with the option were hashed (the advert is in two books,
        // the story pages in one; Delta's are not looked at)
        var pages = await PagesAsync(server);
        Assert.All(pages, page => Assert.NotNull(page.Crc));
        Assert.Equal(Crc32.HashToUInt32(Credits), (uint)pages.First(p => p.Book == "Beta 1" && p.Number == 1).Crc!.Value);
        var hashed = pages.Where(p => p.Hash.Length > 0).Select(p => (p.Book, p.Number)).ToList();
        Assert.Equal([("Alpha 1", 1), ("Alpha 2", 4), ("Beta 1", 1), ("Beta 1 copy", 1), ("Gamma 1", 3)], hashed);
        Assert.All(pages.Where(p => p.Hash.Length > 0), page => Assert.Equal(CreditsHash, page.Hash));

        // listed as repeated (five pages in five books of three series, four different files), nothing skipped yet
        var unknown = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/page-hashes/unknown", Ct));
        var item = Assert.Single(unknown["content"]!.AsArray())!;
        Assert.Equal(CreditsHash, item["hash"]!.GetValue<string>());
        Assert.Equal(Credits.Length, item["size"]!.GetValue<long>());
        Assert.Equal(5, item["matchCount"]!.GetValue<int>());
        Assert.Equal(5, item["bookCount"]!.GetValue<int>());
        Assert.Equal(3, item["seriesCount"]!.GetValue<int>());
        Assert.Equal(books["Alpha 1"], item["bookId"]!.GetValue<string>());
        Assert.Equal(1, item["pageNumber"]!.GetValue<int>());
        foreach (var (library, count) in new[] { (comics, 1), (other, 0) })
        {
            Assert.Equal(count, (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/page-hashes/unknown?library_id={library}", Ct)))["totalElements"]!.GetValue<int>());
        }
        var komgaUnknown = await TestServer.JsonAsync(await admin.GetAsync("/api/v1/page-hashes/unknown", Ct));
        var komgaItem = Assert.Single(komgaUnknown["content"]!.AsArray())!.AsObject();
        Assert.Equal(["hash", "size", "matchCount"], komgaItem.Select(p => p.Key));
        Assert.Empty(await SkippedAsync(admin, books["Alpha 1"]));

        // thumbnails of the image (Komga: the known one is a thumbnail, the unknown one the page unless resized)
        using (var thumbnail = await admin.GetAsync($"/api/v1/page-hashes/unknown/{CreditsHash}/thumbnail?resize=300", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, thumbnail.StatusCode);
            Assert.StartsWith("image/", thumbnail.Content.Headers.ContentType!.MediaType);
        }
        using (var page = await admin.GetAsync($"/api/stripwolf/v1/admin/page-hashes/unknown/{CreditsHash}/thumbnail", Ct))
        {
            Assert.Equal(Credits, await page.Content.ReadAsByteArrayAsync(Ct));
        }

        // marked to skip: readers skip it in every book of the library, at its own position; the Komga API lists the pages as they are
        Assert.Equal(HttpStatusCode.Accepted, (await admin.PutAsJsonAsync("/api/v1/page-hashes", new { hash = CreditsHash.ToUpperInvariant(), action = "DELETE_AUTO" }, Ct)).StatusCode);
        Assert.Equal(new[] { 1 }, await SkippedAsync(admin, books["Alpha 1"]));
        Assert.Equal(new[] { 4 }, await SkippedAsync(admin, books["Alpha 2"]));
        Assert.Equal(new[] { 3 }, await SkippedAsync(admin, books["Gamma 1"]));
        Assert.Empty(await SkippedAsync(admin, books["Delta 1"]));
        var komgaPages = (await TestServer.JsonAsync(await admin.GetAsync($"/api/v1/books/{books["Alpha 1"]}/pages", Ct))).AsArray();
        Assert.All(komgaPages, page => Assert.Null(page!["skip"]));
        Assert.Equal(["00.jpg", "01.jpg", "02.jpg", "50.jpg"], komgaPages.Select(page => page!["fileName"]!.GetValue<string>()));
        Assert.Empty((await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/page-hashes/unknown", Ct)))["content"]!.AsArray());

        foreach (var (library, count) in new[] { (comics, 1), (other, 0) })
        {
            Assert.Equal(count, (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/page-hashes?library_id={library}", Ct)))["totalElements"]!.GetValue<int>());
        }

        var known = Assert.Single((await TestServer.JsonAsync(await admin.GetAsync("/api/v1/page-hashes?action=DELETE_AUTO", Ct)))["content"]!.AsArray())!;
        Assert.Equal(CreditsHash, known["hash"]!.GetValue<string>());
        Assert.Equal(5, known["matchCount"]!.GetValue<int>());
        Assert.Equal(0, known["deleteCount"]!.GetValue<int>());
        Assert.Empty((await TestServer.JsonAsync(await admin.GetAsync("/api/v1/page-hashes?action=IGNORE", Ct)))["content"]!.AsArray());
        var matchesPage = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/admin/page-hashes/{CreditsHash}", Ct));
        Assert.Equal(5, matchesPage["totalElements"]!.GetValue<int>());
        Assert.All(matchesPage["content"]!.AsArray(), match => Assert.True(match!["skipped"]!.GetValue<bool>()));
        var komgaMatches = await TestServer.JsonAsync(await admin.GetAsync($"/api/v1/page-hashes/{CreditsHash}", Ct));
        Assert.Equal(["00.jpg", "00.jpg", "00.jpg", "99.jpg", "99.jpg"],
            komgaMatches["content"]!.AsArray().Select(match => match!["fileName"]!.GetValue<string>()).Order(StringComparer.Ordinal));
        using (var thumbnail = await admin.GetAsync($"/api/v1/page-hashes/{CreditsHash}/thumbnail", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, thumbnail.StatusCode);
        }

        // the files are unchanged, and the pages keep their numbers and are still served
        Assert.Equal(4, (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{books["Alpha 1"]}/pages", Ct))).AsArray().Count);
        Assert.Equal(Credits, await admin.GetByteArrayAsync($"/api/stripwolf/v1/books/{books["Alpha 1"]}/pages/1", Ct));

        // a new analysis keeps the hash (same CRC and size): the page stays skipped without being read again
        (await admin.PostAsync($"/api/v1/books/{books["Gamma 1"]}/analyze", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        Assert.Equal(new[] { 3 }, await SkippedAsync(admin, books["Gamma 1"]));

        // a book added later is skipped too once its page is hashed
        WriteComic(Path.Combine(server.LibraryPath, "Epsilon", "Epsilon 1.cbz"), 130);
        (await admin.PostAsync($"/api/v1/libraries/{comics}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        books = await BookIdsAsync(admin);
        Assert.Equal(new[] { 1 }, await SkippedAsync(admin, books["Epsilon 1"]));

        // forgotten: nothing is skipped and the image is listed again
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/stripwolf/v1/admin/page-hashes/{CreditsHash}", Ct)).StatusCode);
        Assert.Empty(await SkippedAsync(admin, books["Alpha 1"]));
        Assert.Single((await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/page-hashes/unknown", Ct)))["content"]!.AsArray());

        // Komga's delete-all never touches a file: the image is skipped instead; delete-match is accepted and does nothing
        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync($"/api/v1/page-hashes/{CreditsHash}/delete-all", null, Ct)).StatusCode);
        Assert.Equal("DELETE_MANUAL", Assert.Single((await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/page-hashes", Ct)))["content"]!.AsArray())!["action"]!.GetValue<string>());
        Assert.Equal(new[] { 1 }, await SkippedAsync(admin, books["Alpha 1"]));
        var length = new FileInfo(Path.Combine(server.LibraryPath, "Alpha", "Alpha 1.cbz")).Length;
        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsJsonAsync($"/api/v1/page-hashes/{CreditsHash}/delete-match",
            new { bookId = books["Alpha 1"], url = "", pageNumber = 1, fileName = "00.jpg", fileSize = Credits.Length, mediaType = "image/jpeg" }, Ct)).StatusCode);
        Assert.Equal(length, new FileInfo(Path.Combine(server.LibraryPath, "Alpha", "Alpha 1.cbz")).Length);

        // IGNORE keeps the page and leaves the list
        (await admin.PutAsJsonAsync("/api/stripwolf/v1/admin/page-hashes", new { hash = CreditsHash, action = "IGNORE" }, Ct)).EnsureSuccessStatusCode();
        Assert.Empty(await SkippedAsync(admin, books["Alpha 1"]));
        Assert.Empty((await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/page-hashes/unknown", Ct)))["content"]!.AsArray());

        // bad input, and admins only
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/v1/page-hashes", new { hash = CreditsHash, action = "DELETE" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/v1/page-hashes", new { hash = "not a hash", action = "IGNORE" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/v1/page-hashes?action=NOPE", Ct)).StatusCode);
        using var reader = server.WithApiKey(await DocumentTests.UserAsync(server, admin, "reader@example.com", ["PAGE_STREAMING"], [comics, other]));
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/v1/page-hashes/unknown", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/stripwolf/v1/admin/page-hashes", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync("/api/stripwolf/v1/admin/page-hashes", new { hash = CreditsHash, action = "IGNORE" }, Ct)).StatusCode);
    }

    /// <summary>The page the book's cover is made from, and whether the thumbnail shows the credit page (nearly white)</summary>
    private static async Task<(int Page, bool Credits)> CoverAsync(HttpClient client, string bookId)
    {
        var page = (await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/books/{bookId}/cover", Ct)))["page"]!.GetValue<int>();
        using var image = SixLabors.ImageSharp.Image.Load<Rgba32>(await client.GetByteArrayAsync($"/api/stripwolf/v1/books/{bookId}/thumbnail", Ct));
        var middle = image[image.Width / 2, image.Height / 2];
        return (page, middle is { R: > 230, G: > 230, B: > 230 });
    }

    [Fact]
    public async Task A_cover_is_not_made_from_a_skipped_page()
    {
        using var server = new TestServer();
        for (var i = 1; i <= 5; i++)
        {
            WriteComic(Path.Combine(server.LibraryPath, "Series", $"Book {i}.cbz"), 20 + i * 20, creditsFirst: i != 5);
        }
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var comics = await LibraryAsync(admin, "Comics", server.LibraryPath, hashPages: true);
        await DocumentTests.SettleAsync(server);
        var books = await BookIdsAsync(admin);
        var thumbnails = server.Services.GetRequiredService<IThumbnailRepository>();
        Assert.Equal((1, true), await CoverAsync(admin, books["Book 1"]));
        async Task<string> ThumbnailIdAsync(string book) =>
            (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{books[book]}", Ct)))["thumbnailId"]!.GetValue<string>();
        var untouched = await ThumbnailIdAsync("Book 5");
        // a person chose the credit page of one book: that stays
        (await admin.PutAsJsonAsync($"/api/stripwolf/v1/books/{books["Book 3"]}/cover", new { page = 1, mode = "WHOLE_PAGE" }, Ct)).EnsureSuccessStatusCode();
        // a cover of an older version: its page was not kept
        await server.Services.GetRequiredService<Database>().WriteAsync(session =>
        {
            session.Exec($"UPDATE thumbnail SET page = NULL WHERE owner_id = '{books["Book 2"]}'");
            return true;
        }, Ct);

        // marked to skip: the covers made from it are made again at once, from the first page readers show; no other cover is
        (await admin.PutAsJsonAsync("/api/stripwolf/v1/admin/page-hashes", new { hash = CreditsHash, action = "DELETE_AUTO" }, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        foreach (var book in new[] { "Book 1", "Book 2", "Book 4" })
        {
            Assert.Equal((2, false), await CoverAsync(admin, books[book]));
        }
        Assert.Equal((1, true), await CoverAsync(admin, books["Book 3"]));
        Assert.Equal(untouched, await ThumbnailIdAsync("Book 5"));
        Assert.Equal(0, await thumbnails.CountOutdatedCoversAsync(comics, null, Ct));

        // a new analysis keeps both, and a book added later gets the right cover once its page is hashed
        (await admin.PostAsync($"/api/v1/books/{books["Book 1"]}/analyze", null, Ct)).EnsureSuccessStatusCode();
        (await admin.PostAsync($"/api/v1/books/{books["Book 3"]}/analyze", null, Ct)).EnsureSuccessStatusCode();
        WriteComic(Path.Combine(server.LibraryPath, "Series", "Book 6.cbz"), 200);
        (await admin.PostAsync($"/api/v1/libraries/{comics}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        books = await BookIdsAsync(admin);
        Assert.Equal((2, false), await CoverAsync(admin, books["Book 1"]));
        Assert.Equal((1, true), await CoverAsync(admin, books["Book 3"]));
        Assert.Equal((2, false), await CoverAsync(admin, books["Book 6"]));

        // no longer skipped: the first page is the cover again
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/stripwolf/v1/admin/page-hashes/{CreditsHash}", Ct)).StatusCode);
        await DocumentTests.SettleAsync(server);
        Assert.Equal((1, true), await CoverAsync(admin, books["Book 1"]));

        // a first page typed Advertisement by a person is not the cover either
        (await admin.PutAsJsonAsync($"/api/stripwolf/v1/books/{books["Book 4"]}/pages/1/type", new { type = "Advertisement", doublePage = false }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal((2, false), await CoverAsync(admin, books["Book 4"]));
    }

    [Fact]
    public async Task Books_analyzed_before_the_checksums_were_stored_get_them_from_the_entry_list()
    {
        using var server = new TestServer();
        for (var i = 0; i < 3; i++)
        {
            WriteComic(Path.Combine(server.LibraryPath, "Series " + i, $"Book {i}.cbz"), 20 + i * 40);
        }
        // a book of nothing but the credit page is read as it is
        CoreTestFiles.WriteZip(Path.Combine(server.LibraryPath, "Series 0", "Only credits.cbz"), [("00.jpg", Credits)]);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var comics = await LibraryAsync(admin, "Comics", server.LibraryPath, hashPages: false);
        await DocumentTests.SettleAsync(server);

        // as a database from before: no CRCs, the books marked as analyzed without them
        var database = server.Services.GetRequiredService<Database>();
        await database.WriteAsync(session =>
        {
            session.Exec("""
                UPDATE media_page SET crc32 = NULL, file_hash = '',
                    file_name = printf('%02d.jpg', CASE (SELECT b.name FROM book b WHERE b.book_key = media_page.book_key) WHEN 'Only credits' THEN 0 ELSE number - 1 END);
                UPDATE media SET page_crcs = 0;
                """);
            return true;
        }, Ct);
        Assert.All(await PagesAsync(server), page => Assert.Null(page.Crc));

        // switched on: the background task reads the entry lists and hashes the repeated page
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{comics}", new { hashPages = true }, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        var pages = await PagesAsync(server);
        Assert.All(pages, page => Assert.NotNull(page.Crc));
        Assert.Equal(4, pages.Count(page => page.Hash == CreditsHash));
        // the names the checksums replaced are gone from the database; the Komga API still tells them, from the files
        Assert.Equal(0L, await database.ReadAsync(session => (long)session.Command("SELECT COUNT(*) FROM media_page WHERE file_name IS NOT NULL").ExecuteScalar()!, Ct));
        Assert.Equal(0, server.Services.GetRequiredService<ArchiveCache>().Count);

        (await admin.PutAsJsonAsync("/api/stripwolf/v1/admin/page-hashes", new { hash = CreditsHash, action = "DELETE_MANUAL" }, Ct)).EnsureSuccessStatusCode();
        var books = await BookIdsAsync(admin);
        Assert.Equal(new[] { 1 }, await SkippedAsync(admin, books["Book 1"]));
        Assert.Empty(await SkippedAsync(admin, books["Only credits"]));
    }
}
