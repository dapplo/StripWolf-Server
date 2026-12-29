using System.Net;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json.Nodes;
using StripWolf.Server.Tests.Core;
using StripWolf.Server.Tests.Shared;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// Library "Mixed": <c>Comics/Comic 1.cbz</c> and the text PDF <c>Comics/Notes.pdf</c> (one series), <c>Novels/Novel.epub</c> and
/// <c>Novels/Essay.pdf</c> (a series of text books only), <c>Shapes/Shapes.pdf</c> (unclassified), <c>Broken.cbz</c> (unreadable);
/// library "Other": Gamma plus the text EPUB one-shot <c>Other Novel.epub</c>. A reader who sees everything, a reader who sees
/// only "Other", and an admin restricted to "Other".
/// </summary>
public sealed class IgnoredServer : TestServer, IAsyncLifetime
{
    public string AdminKey { get; private set; } = "";
    public string ReaderKey { get; private set; } = "";
    public string NarrowAdminKey { get; private set; } = "";
    public string MixedId { get; private set; } = "";
    public string OtherId { get; private set; } = "";

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(LibraryPath, "Comics"));
        Directory.CreateDirectory(Path.Combine(LibraryPath, "Novels"));
        Directory.CreateDirectory(Path.Combine(LibraryPath, "Shapes"));
        CoreTestFiles.WriteZip(Path.Combine(LibraryPath, "Comics", "Comic 1.cbz"), [("1.jpg", CoreTestFiles.Jpeg(300, 450)), ("2.jpg", CoreTestFiles.Jpeg(300, 450))]);
        File.WriteAllBytes(Path.Combine(LibraryPath, "Comics", "Notes.pdf"), TestPdf.Text(2, title: "Notes"));
        File.WriteAllBytes(Path.Combine(LibraryPath, "Novels", "Novel.epub"), TestEpub.Novel(2));
        File.WriteAllBytes(Path.Combine(LibraryPath, "Novels", "Essay.pdf"), TestPdf.Text(2));
        File.WriteAllBytes(Path.Combine(LibraryPath, "Shapes", "Shapes.pdf"), TestPdf.Vector(2, 50));
        File.WriteAllBytes(Path.Combine(LibraryPath, "Broken.cbz"), [.. Enumerable.Range(0, 300).Select(i => (byte)(i * 7))]);
        TestComics.WriteOtherLibrary(OtherLibraryPath);
        File.WriteAllBytes(Path.Combine(OtherLibraryPath, "Other Novel.epub"), TestEpub.Novel(1, title: "Other Novel"));

        AdminKey = await UploadServer.ClaimAndKeyAsync(this);
        using var admin = WithApiKey(AdminKey);
        MixedId = (await JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Mixed", root = LibraryPath })))["id"]!.GetValue<string>();
        OtherId = (await JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Other", root = OtherLibraryPath })))["id"]!.GetValue<string>();
        ReaderKey = await DocumentTests.UserAsync(this, admin, "reader@example.com", ["PAGE_STREAMING", "FILE_DOWNLOAD"], null);
        NarrowAdminKey = await DocumentTests.UserAsync(this, admin, "narrow-admin@example.com", ["ADMIN"], [OtherId]);
        await DocumentTests.SettleAsync(this);
    }

    public HttpClient Admin() => WithApiKey(AdminKey);
}

/// <summary>Text books are kept out of the catalogue and listed for admins (docs/stripwolf-api.md, "Ignored files")</summary>
public class IgnoredFileTests(IgnoredServer server) : IClassFixture<IgnoredServer>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonNode> Json(HttpClient client, string url) => await TestServer.JsonAsync(await client.GetAsync(url, Ct));

    private static List<string> Strings(JsonNode? array, string property) =>
        array!.AsArray().Select(item => item![property]!.GetValue<string>()).Order(StringComparer.Ordinal).ToList();

    /// <summary>The ignored files list entries (all reasons) by path</summary>
    private async Task<Dictionary<string, JsonNode>> ListAsync(HttpClient client, string query = "")
    {
        var page = await Json(client, "/api/stripwolf/v1/admin/ignored?size=100" + query);
        return page["content"]!.AsArray().ToDictionary(item => item!["path"]!.GetValue<string>(), item => item!);
    }

    private async Task<string> IdOfAsync(string path) => (await ListAsync(server.Admin()))[path]["id"]!.GetValue<string>();

    [Fact]
    public async Task Text_books_are_not_in_any_list_search_or_count()
    {
        using var admin = server.Admin();
        using var reader = server.WithApiKey(server.ReaderKey);
        foreach (var client in new[] { admin, reader })
        {
            Assert.Equal(["Broken", "Comics", "Gamma", "Shapes"], Strings((await Json(client, "/api/stripwolf/v1/series?unpaged=true"))["content"], "name"));
            Assert.Equal(["Broken", "Comic 1", "Gamma 1", "Shapes"], Strings((await Json(client, "/api/stripwolf/v1/books?unpaged=true"))["content"], "name"));
            Assert.Equal(["Broken", "Comic 1", "Gamma 1", "Shapes"], Strings((await Json(client, "/api/stripwolf/v1/books/latest?size=50"))["content"], "name"));
            Assert.Equal(["Broken", "Comics", "Gamma", "Shapes"], Strings((await Json(client, "/api/stripwolf/v1/series/latest?size=50"))["content"], "name"));
            Assert.Equal(["Broken", "Comics", "Gamma", "Shapes"], Strings((await Json(client, "/api/stripwolf/v1/series/new?size=50"))["content"], "name"));
            using (var search = await client.PostAsJsonAsync("/api/stripwolf/v1/books/list", new { fullTextSearch = "novel" }, Ct))
            {
                Assert.Empty((await TestServer.JsonAsync(search))["content"]!.AsArray());
            }
            using (var search = await client.PostAsJsonAsync("/api/stripwolf/v1/series/list", new { fullTextSearch = "novels" }, Ct))
            {
                Assert.Empty((await TestServer.JsonAsync(search))["content"]!.AsArray());
            }
            // the series of a comic and a text book counts only the comic
            var comics = (await Json(client, "/api/stripwolf/v1/series?unpaged=true"))["content"]!.AsArray().Single(s => s!["name"]!.GetValue<string>() == "Comics")!;
            Assert.Equal(1, comics["booksCount"]!.GetValue<int>());
            Assert.Equal(["Comic 1"], Strings((await Json(client, $"/api/stripwolf/v1/series/{comics["id"]}/books"))["content"], "name"));
            // the compact rows and the sync full pass
            using (var rows = await client.PostAsJsonAsync("/api/stripwolf/v1/series/list/rows?sort=metadata.titleSort,asc",
                new { condition = new { libraryId = new { @operator = "is", value = server.MixedId } } }, Ct))
            {
                Assert.Equal(["Broken", "Comics", "Shapes"], Strings((await TestServer.JsonAsync(rows))["rows"], "title"));
            }
            var sync = await Json(client, "/api/stripwolf/v1/sync?limit=5000");
            Assert.Equal(["Broken", "Comic 1", "Gamma 1", "Shapes"], Strings(sync["books"], "name"));
            Assert.Equal(["Broken", "Comics", "Gamma", "Shapes"], Strings(sync["series"], "name"));
        }
    }

    [Fact]
    public async Task An_ignored_book_is_a_404_for_readers_but_opens_for_admins()
    {
        var notes = await IdOfAsync("Comics/Notes.pdf");
        using var reader = server.WithApiKey(server.ReaderKey);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/stripwolf/v1/books/{notes}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/stripwolf/v1/books/{notes}/file", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/stripwolf/v1/books/{notes}/thumbnail", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/stripwolf/v1/books/{notes}/pages/1", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.PatchAsJsonAsync($"/api/stripwolf/v1/books/{notes}/read-progress", new { page = 1 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/stripwolf/v1/books/{notes}/conversion", Ct)).StatusCode);

        using var admin = server.Admin();
        var book = await Json(admin, $"/api/stripwolf/v1/books/{notes}");
        Assert.Equal("TEXT", book["media"]!["contentKind"]!.GetValue<string>());
        using var file = await admin.GetAsync($"/api/stripwolf/v1/books/{notes}/file", Ct);
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal("application/pdf", file.Content.Headers.ContentType!.MediaType);
        // ... but not in the admin's lists
        Assert.DoesNotContain(notes, Strings((await Json(admin, "/api/stripwolf/v1/books?unpaged=true"))["content"], "id"));
    }

    [Fact]
    public async Task Listed_files_with_pages_carry_their_page_count_and_cover_so_an_admin_can_look_at_them()
    {
        using var admin = server.Admin();
        var list = await ListAsync(admin);
        // an unclassified PDF and text books kept out of the catalogue (one in a series of text books only, kept out too): all have
        // pages the admin can page through
        foreach (var path in new[] { "Shapes/Shapes.pdf", "Comics/Notes.pdf", "Novels/Essay.pdf" })
        {
            var file = list[path];
            // at least the 2 pages they were written with (another test of this class rewrites Essay.pdf with 3)
            var pagesCount = file["pagesCount"]!.GetValue<int>();
            Assert.True(pagesCount >= 2, $"{path}: {pagesCount} pages");
            var thumbnailId = file["thumbnailId"]?.GetValue<string>();
            Assert.False(string.IsNullOrEmpty(thumbnailId), path);
            var id = file["id"]!.GetValue<string>();
            using var cover = await admin.GetAsync($"/api/stripwolf/v1/books/{id}/thumbnail?v={thumbnailId}", Ct);
            Assert.Equal(HttpStatusCode.OK, cover.StatusCode);
            // everything the browser's book page and reader ask for
            Assert.Equal(pagesCount, (await Json(admin, $"/api/stripwolf/v1/books/{id}/pages")).AsArray().Count);
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/stripwolf/v1/books/{id}", Ct)).StatusCode);
            using var page = await admin.GetAsync($"/api/stripwolf/v1/books/{id}/pages/1", Ct);
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            using var pageThumbnail = await admin.GetAsync($"/api/stripwolf/v1/books/{id}/pages/1/thumbnail", Ct);
            Assert.Equal(HttpStatusCode.OK, pageThumbnail.StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/stripwolf/v1/books/{id}/panels", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/stripwolf/v1/books/{id}/readlists", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{id}/read-progress", new { page = 2 }, Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/stripwolf/v1/books/{id}/read-progress", Ct)).StatusCode);
        }
        // readers still get nothing of the text book kept out of the catalogue
        using var reader = server.WithApiKey(server.ReaderKey);
        var notes = list["Comics/Notes.pdf"]["id"]!.GetValue<string>();
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/stripwolf/v1/books/{notes}/pages", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/stripwolf/v1/books/{notes}/pages/1/thumbnail", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/stripwolf/v1/books/{notes}/panels", Ct)).StatusCode);
        // an unreadable file has nothing to look at (only its download)
        Assert.Equal(0, list["Broken.cbz"]["pagesCount"]!.GetValue<int>());
        Assert.Null(list["Broken.cbz"]["thumbnailId"]?.GetValue<string>());
    }

    [Fact]
    public async Task Read_lists_collections_and_on_deck_leave_ignored_files_out()
    {
        using var admin = server.Admin();
        var notes = await IdOfAsync("Comics/Notes.pdf");
        var comicsSeries = (await Json(admin, "/api/stripwolf/v1/series?unpaged=true"))["content"]!.AsArray().Single(s => s!["name"]!.GetValue<string>() == "Comics")!;
        var comic = (await Json(admin, $"/api/stripwolf/v1/series/{comicsSeries["id"]}/books"))["content"]![0]!["id"]!.GetValue<string>();
        var novels = (await Json(admin, $"/api/stripwolf/v1/books/{await IdOfAsync("Novels/Novel.epub")}"))["seriesId"]!.GetValue<string>();

        var list = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/readlists", new { name = "Mixed list", summary = "", ordered = true, bookIds = new[] { comic, notes } }, Ct));
        list = await Json(admin, $"/api/stripwolf/v1/readlists/{list["id"]}");
        Assert.Equal([comic], list["bookIds"]!.AsArray().Select(id => id!.GetValue<string>()));
        Assert.False(list["filtered"]!.GetValue<bool>());
        Assert.Equal(["Comic 1"], Strings((await Json(admin, $"/api/stripwolf/v1/readlists/{list["id"]}/books"))["content"], "name"));

        var collection = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/collections", new { name = "Mixed shelf", ordered = false, seriesIds = new[] { comicsSeries["id"]!.GetValue<string>(), novels } }, Ct));
        collection = await Json(admin, $"/api/stripwolf/v1/collections/{collection["id"]}");
        Assert.Equal([comicsSeries["id"]!.GetValue<string>()], collection["seriesIds"]!.AsArray().Select(id => id!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/stripwolf/v1/series/{novels}", Ct)).StatusCode);

        // reading the comic completes the series: the text book is not "next" on deck
        using var reader = server.WithApiKey(server.ReaderKey);
        (await reader.PatchAsJsonAsync($"/api/stripwolf/v1/books/{comic}/read-progress", new { completed = true }, Ct)).EnsureSuccessStatusCode();
        Assert.Empty((await Json(reader, "/api/stripwolf/v1/books/ondeck"))["content"]!.AsArray());
        var series = await Json(reader, $"/api/stripwolf/v1/series/{comicsSeries["id"]}");
        Assert.Equal((1, 1), (series["booksReadCount"]!.GetValue<int>(), series["booksCount"]!.GetValue<int>()));
        (await reader.DeleteAsync($"/api/stripwolf/v1/books/{comic}/read-progress", Ct)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task The_list_pages_filters_and_searches()
    {
        using var admin = server.Admin();
        var all = await ListAsync(admin);
        Assert.Equal(TestServerPaths(["Broken.cbz", "Comics/Notes.pdf", "Novels/Essay.pdf", "Novels/Novel.epub", "Other Novel.epub", "Shapes/Shapes.pdf"]), all.Keys.Order(StringComparer.Ordinal).ToList());
        Assert.Equal(("TEXT_BOOK", "PDF", false), (all["Comics/Notes.pdf"]["reason"]!.GetValue<string>(), all["Comics/Notes.pdf"]["format"]!.GetValue<string>(), all["Comics/Notes.pdf"]["inCatalogue"]!.GetValue<bool>()));
        Assert.Equal(("TEXT_BOOK", "EPUB", "Mixed"), (all["Novels/Novel.epub"]["reason"]!.GetValue<string>(), all["Novels/Novel.epub"]["format"]!.GetValue<string>(), all["Novels/Novel.epub"]["libraryName"]!.GetValue<string>()));
        Assert.Equal(("NEEDS_A_LOOK", true, "UNKNOWN"), (all["Shapes/Shapes.pdf"]["reason"]!.GetValue<string>(), all["Shapes/Shapes.pdf"]["inCatalogue"]!.GetValue<bool>(), all["Shapes/Shapes.pdf"]["contentKind"]!.GetValue<string>()));
        // the pages the classification looked at say why: vector drawings (no pictures, no text) and text pages; none for an EPUB
        var shapes = all["Shapes/Shapes.pdf"]["samples"]!.AsArray();
        Assert.NotEmpty(shapes);
        Assert.All(shapes, sample => Assert.Equal(("UNKNOWN", 0, 0), (sample!["kind"]!.GetValue<string>(), sample["pictures"]!.GetValue<int>(), sample["letters"]!.GetValue<int>())));
        Assert.Equal(1, shapes[0]!["page"]!.GetValue<int>());
        Assert.All(all["Comics/Notes.pdf"]["samples"]!.AsArray(), sample => Assert.Equal("TEXT", sample!["kind"]!.GetValue<string>()));
        Assert.Null(all["Novels/Novel.epub"]["samples"]);
        Assert.Contains(all["Broken.cbz"]["reason"]!.GetValue<string>(), new[] { "UNREADABLE", "UNSUPPORTED" });
        Assert.True(all["Broken.cbz"]["inCatalogue"]!.GetValue<bool>());
        // the stored detail says what exactly was wrong, not only the media comment's code
        Assert.EndsWith(": The content is not a supported book format.", all["Broken.cbz"]["detail"]!.GetValue<string>());
        Assert.True(all["Comics/Notes.pdf"]["size"]!.GetValue<long>() > 0);
        Assert.True(all["Comics/Notes.pdf"]["lastSeen"]!.GetValue<DateTime>() >= all["Comics/Notes.pdf"]["firstSeen"]!.GetValue<DateTime>());

        var first = await Json(admin, "/api/stripwolf/v1/admin/ignored?size=4&page=0");
        var second = await Json(admin, "/api/stripwolf/v1/admin/ignored?size=4&page=1");
        Assert.Equal((6, 2, 4, 2), (first["totalElements"]!.GetValue<int>(), first["totalPages"]!.GetValue<int>(), first["content"]!.AsArray().Count, second["content"]!.AsArray().Count));
        Assert.Equal(["Comics/Notes.pdf", "Novels/Essay.pdf", "Novels/Novel.epub", "Other Novel.epub"], (await ListAsync(admin, "&reason=TEXT_BOOK")).Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["Shapes/Shapes.pdf"], (await ListAsync(admin, "&reason=NEEDS_A_LOOK")).Keys);
        Assert.Equal(["Other Novel.epub"], (await ListAsync(admin, $"&library_id={server.OtherId}")).Keys);
        Assert.Equal(["Novels/Novel.epub", "Other Novel.epub"], (await ListAsync(admin, "&search=NOVEL.")).Keys.Order(StringComparer.Ordinal));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/stripwolf/v1/admin/ignored?reason=NOPE", Ct)).StatusCode);

        var summary = await Json(admin, "/api/stripwolf/v1/admin/ignored/summary");
        Assert.Equal((4, 1, 1), (summary["ignored"]!.GetValue<int>(), summary["needsALook"]!.GetValue<int>(), summary["failed"]!.GetValue<int>()));
        Assert.Equal(4, summary["reasons"]!["TEXT_BOOK"]!.GetValue<int>());
    }

    [Fact]
    public async Task Check_again_of_one_file_runs_at_once_also_while_paused_and_shows_the_time_it_ran()
    {
        using var admin = server.Admin();
        var broken = (await ListAsync(admin))["Broken.cbz"];
        var id = broken["id"]!.GetValue<string>();
        var readBefore = broken["lastRead"]!.GetValue<DateTime>();
        Assert.True(readBefore > default(DateTime));
        Assert.Null(broken["check"]);

        // a person asked for this one file: it runs on the quick lane, ahead of background work and through an admin's pause
        var pause = server.Services.GetRequiredService<BackgroundPause>();
        var queue = server.Services.GetRequiredService<TaskQueue>();
        await pause.PauseAsync(Ct);
        try
        {
            // times are sent to the second: let the check run in a later one
            await Task.Delay(TimeSpan.FromSeconds(1.1), Ct);
            Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync($"/api/stripwolf/v1/admin/books/{id}/analyze", null, Ct)).StatusCode);
            Assert.NotEqual("PAUSED", (await ListAsync(admin))["Broken.cbz"]["check"]?.GetValue<string>());
            // it runs while paused (background work it queues afterwards waits for the resume): no check waits any more, the file
            // is still broken and its read time moved on
            var key = AnalyzeSeriesTask.BookKey(id);
            for (var i = 0; i < 300 && (queue.IsQueued(key) || queue.IsRunning(key)); i++)
            {
                await Task.Delay(100, Ct);
            }
            var after = (await ListAsync(admin))["Broken.cbz"];
            Assert.Null(after["check"]);
            Assert.Contains(after["reason"]!.GetValue<string>(), new[] { "UNREADABLE", "UNSUPPORTED" });
            Assert.True(after["lastRead"]!.GetValue<DateTime>() > readBefore);
        }
        finally
        {
            await pause.ResumeAsync(Ct);
        }
    }

    [Fact]
    public async Task Check_all_again_queues_the_files_the_server_sorted_by_itself_with_the_list_filters()
    {
        using var admin = server.Admin();
        var all = await ListAsync(admin);
        var pause = server.Services.GetRequiredService<BackgroundPause>();
        var queue = server.Services.GetRequiredService<TaskQueue>();
        var rechecks = server.Services.GetRequiredService<FileRechecks>();
        await pause.PauseAsync(Ct);
        try
        {
            // text books (kept out of the catalogue, so POST books/{id}/analyze does not reach them) and the PDF that needs a look
            var text = await TestServer.JsonAsync(await admin.PostAsync("/api/stripwolf/v1/admin/ignored/check-again?reason=TEXT_BOOK", null, Ct));
            Assert.Equal((4, 0), (text["queued"]!.GetValue<int>(), text["reconverting"]!.GetValue<int>()));
            var shapes = await TestServer.JsonAsync(await admin.PostAsync($"/api/stripwolf/v1/admin/ignored/check-again?reason=NEEDS_A_LOOK&library_id={server.MixedId}&search=shapes", null, Ct));
            Assert.Equal(1, shapes["queued"]!.GetValue<int>());
            foreach (var path in new[] { "Comics/Notes.pdf", "Novels/Essay.pdf", "Novels/Novel.epub", "Other Novel.epub", "Shapes/Shapes.pdf" })
            {
                Assert.False(rechecks.IsReading(all[path]["id"]!.GetValue<string>()));
            }
            // one task per library for all its files, not one per file (the first may be held by the pause already when the second
            // press queues its own, which then finds nothing left)
            Assert.DoesNotContain(queue.Snapshot(), task => task is AnalyzeSeriesTask);
            Assert.All(queue.Snapshot().OfType<CheckFilesAgainTask>().GroupBy(task => task.LibraryId), tasks => Assert.InRange(tasks.Count(), 1, 2));
            Assert.Equal("PAUSED", (await ListAsync(admin))["Comics/Notes.pdf"]["check"]!.GetValue<string>());
            // nothing to do for an admin's decisions; one file alone works for a text book too
            var decided = await TestServer.JsonAsync(await admin.PostAsync("/api/stripwolf/v1/admin/ignored/check-again?reason=IGNORED_BY_ADMIN", null, Ct));
            Assert.Equal(0, decided["queued"]!.GetValue<int>());
            var one = await TestServer.JsonAsync(await admin.PostAsync($"/api/stripwolf/v1/admin/ignored/{all["Novels/Essay.pdf"]["id"]!.GetValue<string>()}/check-again", null, Ct));
            Assert.Equal(1, one["queued"]!.GetValue<int>());
            // that one runs at once, although the list waits for the paused background work
            Assert.Null(rechecks.IsReading(all["Novels/Essay.pdf"]["id"]!.GetValue<string>()));
            Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync("/api/stripwolf/v1/admin/ignored/nope/check-again", null, Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync("/api/stripwolf/v1/admin/ignored/check-again?reason=NOPE", null, Ct)).StatusCode);
            using var reader = server.WithApiKey(server.ReaderKey);
            Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync("/api/stripwolf/v1/admin/ignored/check-again", null, Ct)).StatusCode);
            // an admin restricted to "Other" reaches only its files
            using var narrow = server.WithApiKey(server.NarrowAdminKey);
            Assert.Equal(1, (await TestServer.JsonAsync(await narrow.PostAsync("/api/stripwolf/v1/admin/ignored/check-again", null, Ct)))["queued"]!.GetValue<int>());
            Assert.Equal(HttpStatusCode.NotFound, (await narrow.PostAsync($"/api/stripwolf/v1/admin/ignored/{all["Novels/Essay.pdf"]["id"]!.GetValue<string>()}/check-again", null, Ct)).StatusCode);
        }
        finally
        {
            await pause.ResumeAsync(Ct);
        }
        await DocumentTests.SettleAsync(server);
        // read again with the same rules: the same list
        Assert.Equal(all.Keys.Order(StringComparer.Ordinal), (await ListAsync(admin)).Keys.Order(StringComparer.Ordinal));
        Assert.Null((await ListAsync(admin))["Comics/Notes.pdf"]["check"]);
    }

    [Fact]
    public async Task Checking_a_pdf_again_makes_its_stored_cbz_again()
    {
        using var other = new TestServer();
        using var admin = other.WithApiKey(await UploadServer.ClaimAndKeyAsync(other));
        Directory.CreateDirectory(Path.Combine(other.LibraryPath, "Shapes"));
        File.WriteAllBytes(Path.Combine(other.LibraryPath, "Shapes", "Shapes.pdf"), TestPdf.Vector(2, 50));
        var writePath = Path.Combine(other.Root, "extra");
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Shapes", root = other.LibraryPath, convertToCbz = true, writePath }, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(other);
        var cbz = Path.Combine(writePath, ".stripwolf-converted", "Shapes", "Shapes.cbz");
        Assert.True(File.Exists(cbz));
        var made = DateTime.UtcNow.AddHours(-1);
        File.SetLastWriteTimeUtc(cbz, made);

        var result = await TestServer.JsonAsync(await admin.PostAsync("/api/stripwolf/v1/admin/ignored/check-again", null, Ct));
        Assert.Equal((1, 1), (result["queued"]!.GetValue<int>(), result["reconverting"]!.GetValue<int>()));
        await DocumentTests.SettleAsync(other);
        Assert.True(File.GetLastWriteTimeUtc(cbz) > made.AddMinutes(30));
        // recorded for the file as it is now: the book is presented as its CBZ again
        var id = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/ignored", Ct)))["content"]![0]!["id"]!.GetValue<string>();
        var book = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{id}", Ct));
        Assert.Equal("application/zip", book["media"]!["mediaType"]!.GetValue<string>());
    }

    [Fact]
    public async Task Check_state_is_queued_while_waiting_and_running_while_taken()
    {
        var queue = new TaskQueue(Microsoft.Extensions.Logging.Abstractions.NullLogger<TaskQueue>.Instance);
        var key = AnalyzeSeriesTask.BookKey("b1");
        Assert.False(queue.IsQueued(key) || queue.IsRunning(key));
        Assert.True(queue.Enqueue(new AnalyzeSeriesTask("l", "s", "b1")));
        Assert.False(queue.Enqueue(new AnalyzeSeriesTask("l", "s", "b1")));
        Assert.True(queue.IsQueued(key));
        var task = await queue.DequeueAsync(Ct);
        Assert.True(queue.IsRunning(key));
        Assert.False(queue.IsQueued(key));
        queue.Done(task);
        Assert.False(queue.IsRunning(key));
    }

    private static List<string> TestServerPaths(string[] paths) => [.. paths.Order(StringComparer.Ordinal)];

    [Fact]
    public async Task Only_admins_use_the_list_and_restricted_admins_see_their_libraries()
    {
        var notes = await IdOfAsync("Comics/Notes.pdf");
        using var reader = server.WithApiKey(server.ReaderKey);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/stripwolf/v1/admin/ignored", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/stripwolf/v1/admin/ignored/summary", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync($"/api/stripwolf/v1/admin/ignored/{notes}/include", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync($"/api/stripwolf/v1/admin/books/{notes}/ignore", null, Ct)).StatusCode);
        using var anonymous = server.Anonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/stripwolf/v1/admin/ignored", Ct)).StatusCode);

        using var narrow = server.WithApiKey(server.NarrowAdminKey);
        Assert.Equal(["Other Novel.epub"], (await ListAsync(narrow)).Keys);
        Assert.Equal(HttpStatusCode.NotFound, (await narrow.PostAsync($"/api/stripwolf/v1/admin/ignored/{notes}/include", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await narrow.GetAsync($"/api/stripwolf/v1/books/{notes}", Ct)).StatusCode);
        Assert.Equal(0, (await Json(narrow, "/api/stripwolf/v1/admin/ignored/summary"))["needsALook"]!.GetValue<int>());
    }

    [Fact]
    public async Task Include_and_ignore_overrides_survive_rescans_file_changes_and_new_book_rows()
    {
        using var admin = server.Admin();
        var essayPath = Path.Combine(server.LibraryPath, "Novels", "Essay.pdf");
        var essay = await IdOfAsync("Novels/Essay.pdf");
        var cursor = (await Json(admin, "/api/stripwolf/v1/sync?limit=5000"))["cursor"]!.GetValue<long>();

        (await admin.PostAsync($"/api/stripwolf/v1/admin/ignored/{essay}/include", null, Ct)).EnsureSuccessStatusCode();
        Assert.Contains("Essay", Strings((await Json(admin, "/api/stripwolf/v1/books?unpaged=true"))["content"], "name"));
        Assert.Contains("Novels", Strings((await Json(admin, "/api/stripwolf/v1/series?unpaged=true"))["content"], "name"));
        Assert.Equal(("INCLUDED", "INCLUDE", true), ((await ListAsync(admin))["Novels/Essay.pdf"]["reason"]!.GetValue<string>(),
            (await ListAsync(admin))["Novels/Essay.pdf"]["override"]!.GetValue<string>(), (await ListAsync(admin))["Novels/Essay.pdf"]["inCatalogue"]!.GetValue<bool>()));
        var changes = await Json(admin, $"/api/stripwolf/v1/sync?since={cursor}&limit=5000");
        Assert.Contains(essay, Strings(changes["books"], "id"));
        Assert.Contains("Novels", Strings(changes["series"], "name"));
        cursor = changes["cursor"]!.GetValue<long>();

        // a deep rescan and a changed file keep the decision
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{server.MixedId}/scan?deep=true", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        File.WriteAllBytes(essayPath, TestPdf.Text(3, title: "Longer essay"));
        File.SetLastWriteTimeUtc(essayPath, DateTime.UtcNow.AddMinutes(2));
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{server.MixedId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        var reanalyzed = await Json(admin, $"/api/stripwolf/v1/books/{essay}");
        Assert.Equal(3, reanalyzed["media"]!["pagesCount"]!.GetValue<int>());
        Assert.Contains(essay, Strings((await Json(admin, "/api/stripwolf/v1/books?unpaged=true"))["content"], "id"));

        // the book row is recreated (file gone, trash emptied, file back): the decision is keyed by the path
        var aside = Path.Combine(server.Root, "Essay.pdf");
        File.Move(essayPath, aside);
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{server.MixedId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{server.MixedId}/empty-trash", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        File.Move(aside, essayPath);
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{server.MixedId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        var recreated = (await ListAsync(admin))["Novels/Essay.pdf"];
        Assert.NotEqual(essay, recreated["id"]!.GetValue<string>());
        Assert.Equal("INCLUDED", recreated["reason"]!.GetValue<string>());
        essay = recreated["id"]!.GetValue<string>();

        // undo: back on the list, and sync clients drop it (and the series that holds only text books again)
        (await admin.DeleteAsync($"/api/stripwolf/v1/admin/ignored/{essay}/include", Ct)).EnsureSuccessStatusCode();
        Assert.Equal("TEXT_BOOK", (await ListAsync(admin))["Novels/Essay.pdf"]["reason"]!.GetValue<string>());
        Assert.DoesNotContain("Essay", Strings((await Json(admin, "/api/stripwolf/v1/books?unpaged=true"))["content"], "name"));
        changes = await Json(admin, $"/api/stripwolf/v1/sync?since={cursor}&limit=5000");
        Assert.Contains(essay, changes["deleted"]!["books"]!.AsArray().Select(id => id!.GetValue<string>()));
        Assert.Contains(reanalyzed["seriesId"]!.GetValue<string>(), changes["deleted"]!["series"]!.AsArray().Select(id => id!.GetValue<string>()));

        // "ignore this book" for a comic, kept by a rescan, then undone
        var shapes = await IdOfAsync("Shapes/Shapes.pdf");
        (await admin.PostAsync($"/api/stripwolf/v1/admin/books/{shapes}/ignore", null, Ct)).EnsureSuccessStatusCode();
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{server.MixedId}/scan?deep=true", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        Assert.Equal(("IGNORED_BY_ADMIN", "IGNORE"), ((await ListAsync(admin))["Shapes/Shapes.pdf"]["reason"]!.GetValue<string>(), (await ListAsync(admin))["Shapes/Shapes.pdf"]["override"]!.GetValue<string>()));
        Assert.DoesNotContain("Shapes", Strings((await Json(admin, "/api/stripwolf/v1/series?unpaged=true"))["content"], "name"));
        (await admin.DeleteAsync($"/api/stripwolf/v1/admin/books/{shapes}/ignore", Ct)).EnsureSuccessStatusCode();
        Assert.Equal("NEEDS_A_LOOK", (await ListAsync(admin))["Shapes/Shapes.pdf"]["reason"]!.GetValue<string>());
        Assert.Contains("Shapes", Strings((await Json(admin, "/api/stripwolf/v1/series?unpaged=true"))["content"], "name"));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync("/api/stripwolf/v1/admin/books/0000000000000/ignore", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task Include_text_books_lists_them_like_before()
    {
        using var admin = server.Admin();
        using var reader = server.WithApiKey(server.ReaderKey);
        Assert.False((await Json(admin, $"/api/stripwolf/v1/admin/libraries/{server.OtherId}"))["includeTextBooks"]!.GetValue<bool>());
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{server.OtherId}", new { includeTextBooks = true }, Ct)).EnsureSuccessStatusCode();
        try
        {
            var books = (await Json(reader, $"/api/stripwolf/v1/books?library_id={server.OtherId}&unpaged=true"))["content"]!.AsArray();
            var novel = books.Single(book => book!["name"]!.GetValue<string>() == "Other Novel")!;
            Assert.Equal(("UNSUPPORTED", "TEXT"), (novel["media"]!["status"]!.GetValue<string>(), novel["media"]!["contentKind"]!.GetValue<string>()));
            Assert.DoesNotContain("Other Novel.epub", (await ListAsync(admin)).Keys);
        }
        finally
        {
            (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{server.OtherId}", new { includeTextBooks = false }, Ct)).EnsureSuccessStatusCode();
            await DocumentTests.SettleAsync(server);
        }
        Assert.Equal(["Gamma 1"], Strings((await Json(reader, $"/api/stripwolf/v1/books?library_id={server.OtherId}&unpaged=true"))["content"], "name"));
    }
}
