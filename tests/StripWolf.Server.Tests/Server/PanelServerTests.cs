using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Application.Panels;
using StripWolf.Server.Application.Scanning;
using StripWolf.Server.Persistence;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// Panels through the server (docs/panels.md): the frames of a comic's ACBF document become the panels of its pages, readable with
/// <c>GET books/{id}/panels</c> and searchable, also for books analyzed before panels were kept
/// </summary>
public class PanelServerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A CBZ of three 200 x 100 pages with ComicInfo.xml and an ACBF document that frames the first two</summary>
    private static void WriteFramedComic(string path)
    {
        const string acbf = """
            <ACBF xmlns="http://www.acbf.info/xml/acbf/1.1">
              <meta-data><book-info><book-title>From ACBF</book-title><coverpage><image href="a.jpg"/></coverpage></book-info></meta-data>
              <body>
                <page><image href="b.jpg"/><frame points="0,0 100,0 100,100 0,100"/><frame points="100,0 200,0 200,100 120,100"/></page>
                <page><image href="c.jpg"/></page>
              </body>
            </ACBF>
            """;
        const string comicInfo = """<?xml version="1.0"?><ComicInfo><Title>From ComicInfo</Title></ComicInfo>""";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        CoreTestFiles.WriteZip(path,
        [
            ("a.jpg", CoreTestFiles.Jpeg(200, 100)),
            ("b.jpg", CoreTestFiles.Jpeg(200, 100)),
            ("c.jpg", CoreTestFiles.Jpeg(200, 100)),
            ("ComicInfo.xml", Encoding.UTF8.GetBytes(comicInfo)),
            ("book.acbf", Encoding.UTF8.GetBytes(acbf)),
        ]);
    }

    private static async Task<(TestServer Server, HttpClient Admin, Dictionary<string, string> Books)> StartAsync(bool writable = false)
    {
        var server = new TestServer();
        WriteFramedComic(Path.Combine(server.LibraryPath, "Series", "Framed.cbz"));
        CoreTestFiles.WriteZip(Path.Combine(server.LibraryPath, "Series", "Plain.cbz"), [("01.jpg", CoreTestFiles.Jpeg(20, 30))]);
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Wolf"));
        File.WriteAllText(Path.Combine(server.LibraryPath, "Wolf", "Wolf 7.acbf"), AcbfTests.Standalone(CoreTestFiles.Jpeg(30, 45), CoreTestFiles.Jpeg(60, 45), CoreTestFiles.Png(30, 40)));
        var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath, writable }, Ct);
        Assert.True(created.IsSuccessStatusCode, created.StatusCode.ToString());
        await DocumentTests.SettleAsync(server);
        var books = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray()
            .ToDictionary(book => book!["name"]!.GetValue<string>(), book => book!["id"]!.GetValue<string>());
        return (server, admin, books);
    }

    private static async Task<JsonArray> PagesAsync(HttpClient client, string bookId)
    {
        using var response = await client.GetAsync($"/api/stripwolf/v1/books/{bookId}/panels", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await TestServer.JsonAsync(response);
        Assert.Equal(bookId, body["bookId"]!.GetValue<string>());
        return body["pages"]!.AsArray();
    }

    private static async Task<List<string>> SearchAsync(HttpClient client, string value)
    {
        using var content = new StringContent("{\"condition\":{\"panels\":{\"operator\":\"is\",\"value\":\"" + value + "\"}}}", Encoding.UTF8, "application/json");
        using var response = await client.PostAsync("/api/stripwolf/v1/books/list?unpaged=true", content, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await TestServer.JsonAsync(response))["content"]!.AsArray().Select(book => book!["name"]!.GetValue<string>()).Order(StringComparer.Ordinal).ToList();
    }

    private static void AssertFramedPanels(JsonArray pages)
    {
        // the ACBF cover (a.jpg) is page 1 and has no frames; b.jpg is page 2
        var page = Assert.Single(pages)!;
        Assert.Equal(2, page["number"]!.GetValue<int>());
        Assert.Equal("ACBF", page["source"]!.GetValue<string>());
        Assert.True(page["reviewed"]!.GetValue<bool>());
        var panels = page["panels"]!.AsArray();
        Assert.Equal(2, panels.Count);
        Assert.Equal(0, panels[0]!["x"]!.GetValue<double>());
        Assert.Equal(0.5, panels[0]!["width"]!.GetValue<double>());
        Assert.Equal(1, panels[0]!["height"]!.GetValue<double>());
        Assert.Null(panels[0]!["points"]);
        Assert.Equal(0.5, panels[1]!["x"]!.GetValue<double>());
        Assert.Equal(4, panels[1]!["points"]!.AsArray().Count);
        Assert.Equal(0.6, panels[1]!["points"]![3]!["x"]!.GetValue<double>(), 6);
    }

    [Fact]
    public async Task Acbf_frames_are_the_panels_of_the_pages_also_next_to_comicinfo()
    {
        var (server, admin, books) = await StartAsync();
        using (server)
        using (admin)
        {
            AssertFramedPanels(await PagesAsync(admin, books["Framed"]));
            Assert.Empty(await PagesAsync(admin, books["Plain"]));
            // the standalone document frames its cover (one panel) and its first page (p1.jpg, two)
            var wolf = await PagesAsync(admin, books["Wolf 7"]);
            Assert.Equal([1, 2], wolf.Select(page => page!["number"]!.GetValue<int>()));
            Assert.Equal([1, 2], wolf.Select(page => page!["panels"]!.AsArray().Count));

            Assert.Equal(["Framed", "Wolf 7"], await SearchAsync(admin, "ACBF"));
            Assert.Equal(["Plain"], await SearchAsync(admin, "NONE"));
            Assert.Empty(await SearchAsync(admin, "COMPLETE"));

            using var missing = await admin.GetAsync("/api/stripwolf/v1/books/nope/panels", Ct);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
    }

    [Fact]
    public async Task Books_analyzed_before_panels_were_kept_get_them_from_the_panel_task()
    {
        var (server, admin, books) = await StartAsync();
        using (server)
        using (admin)
        {
            var database = server.Services.GetRequiredService<Database>();
            await database.WriteAsync(session => session.Exec("DELETE FROM page_panel; UPDATE media SET panels_read = 0;"), Ct);
            Assert.Empty(await PagesAsync(admin, books["Framed"]));

            var library = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/libraries", Ct))).AsArray().Single()!["id"]!.GetValue<string>();
            // the catch-up is shown on the library's progress while it runs (a large library takes hours) and gone afterwards
            var tracker = server.Services.GetRequiredService<ScanProgressTracker>();
            var seen = new List<(string? Task, int Done, int? Total)>();
            void Note()
            {
                if (tracker.Find(library)?.Snapshot() is { } info)
                {
                    lock (seen)
                    {
                        seen.Add((info.Maintenance, info.MaintenanceDone, info.MaintenanceTotal));
                    }
                }
            }
            tracker.Changed += Note;
            await server.Services.GetRequiredService<PanelService>().RunAsync(library, Ct);
            tracker.Changed -= Note;
            var total = await database.ReadAsync(session => session.Command("SELECT COUNT(*) FROM media WHERE status = 'READY'").ExecuteScalar(), Ct);
            Assert.Contains(("PANELS", 0, (int?)Convert.ToInt32(total)), seen);
            Assert.Contains(("PANELS", Convert.ToInt32(total), (int?)Convert.ToInt32(total)), seen);
            Assert.Null(tracker.Find(library)!.Snapshot().Maintenance);

            AssertFramedPanels(await PagesAsync(admin, books["Framed"]));
            Assert.Equal(2, (await PagesAsync(admin, books["Wolf 7"])).Count);
            var unread = await database.ReadAsync(session => session.Command("SELECT COUNT(*) FROM media WHERE panels_read = 0").ExecuteScalar(), Ct);
            Assert.Equal(0L, unread);
        }
    }

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, string bookId, int number, object body) =>
        client.PutAsJsonAsync($"/api/stripwolf/v1/books/{bookId}/panels/{number}", body, Ct);

    [Fact]
    public async Task A_person_with_the_right_saves_the_panels_of_a_page()
    {
        var (server, admin, books) = await StartAsync();
        using (server)
        using (admin)
        {
            var framed = books["Framed"];
            using var reader = server.WithApiKey(await DocumentTests.UserAsync(server, admin, "reader@example.com", ["PAGE_STREAMING"], null));
            using var editor = server.WithApiKey(await DocumentTests.UserAsync(server, admin, "editor@example.com", ["PAGE_STREAMING", "PANEL_EDIT"], null));
            using var elsewhere = server.WithApiKey(await DocumentTests.UserAsync(server, admin, "other@example.com", ["PANEL_EDIT"], ["nope"]));
            var body = new
            {
                reviewed = false,
                panels = new object[]
                {
                    new { x = 0.5, y = 0, width = 0.5, height = 0.5 },
                    new { x = -0.005, y = 0.5, width = 1.005, height = 0.5, points = new[] { new { x = 0.0, y = 0.5 }, new { x = 1.0, y = 0.6 }, new { x = 1.0, y = 1.0 }, new { x = 0.0, y = 1.0 } } },
                },
            };

            // the right is needed, and the book must be visible to the user
            using (var forbidden = await PutAsync(reader, framed, 3, body))
            {
                Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            }
            using (var hidden = await PutAsync(elsewhere, framed, 3, body))
            {
                Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
            }
            using (var noPage = await PutAsync(editor, framed, 4, body))
            {
                Assert.Equal(HttpStatusCode.NotFound, noPage.StatusCode);
            }

            // saved as EDITED, clamped to the page, in the order sent; not checked yet (the reader leaves such pages whole)
            using (var saved = await PutAsync(editor, framed, 3, body))
            {
                Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
                var page = await TestServer.JsonAsync(saved);
                Assert.Equal("EDITED", page["source"]!.GetValue<string>());
                Assert.False(page["reviewed"]!.GetValue<bool>());
                Assert.Equal(0, page["panels"]![1]!["x"]!.GetValue<double>());
                Assert.Equal(1, page["panels"]![1]!["width"]!.GetValue<double>());
                Assert.Equal(4, page["panels"]![1]!["points"]!.AsArray().Count);
            }
            var pages = await PagesAsync(reader, framed);
            Assert.Equal([(2, true), (3, false)], pages.Select(p => (p!["number"]!.GetValue<int>(), p["reviewed"]!.GetValue<bool>())));
            Assert.Contains("Framed", await SearchAsync(admin, "REVIEWED"));

            // checked: listed; an edit of the ACBF page replaces its panels; a checked page without panels is listed with none
            (await PutAsync(editor, framed, 3, new { reviewed = true, panels = body.panels })).EnsureSuccessStatusCode();
            (await PutAsync(editor, framed, 2, new { reviewed = true, panels = new[] { new { x = 0, y = 0, width = 1, height = 1 } } })).EnsureSuccessStatusCode();
            (await PutAsync(admin, framed, 1, new { reviewed = true, panels = Array.Empty<object>() })).EnsureSuccessStatusCode();
            pages = await PagesAsync(reader, framed);
            Assert.Equal([(1, "EDITED", 0), (2, "EDITED", 1), (3, "EDITED", 2)],
                pages.Select(p => (p!["number"]!.GetValue<int>(), p["source"]!.GetValue<string>(), p["panels"]!.AsArray().Count)));
            Assert.Equal(["Framed"], await SearchAsync(admin, "COMPLETE"));
            Assert.DoesNotContain("Framed", await SearchAsync(admin, "ACBF"));

            // a re-analysis keeps the person's panels over the file's frames
            (await admin.PostAsync($"/api/stripwolf/v1/admin/books/{framed}/analyze", null, Ct)).EnsureSuccessStatusCode();
            await DocumentTests.SettleAsync(server);
            Assert.Equal(["EDITED", "EDITED", "EDITED"], (await PagesAsync(reader, framed)).Select(p => p!["source"]!.GetValue<string>()));

            // nothing and not checked: the page has no panels again
            (await PutAsync(editor, framed, 3, new { reviewed = false, panels = Array.Empty<object>() })).EnsureSuccessStatusCode();
            Assert.Equal([1, 2], (await PagesAsync(reader, framed)).Select(p => p!["number"]!.GetValue<int>()));
        }
    }

    private static async Task<string> FileStateAsync(HttpClient client, string bookId)
    {
        using var response = await client.GetAsync($"/api/stripwolf/v1/books/{bookId}/panels/file", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await TestServer.JsonAsync(response))["state"]!.GetValue<string>();
    }

    [Fact]
    public async Task Panels_are_saved_into_the_file_of_a_cbz_in_a_writable_library_only()
    {
        var (server, admin, books) = await StartAsync();
        using (server)
        using (admin)
        {
            Assert.Equal("READ_ONLY", await FileStateAsync(admin, books["Framed"]));
            using var refused = await admin.PostAsync($"/api/stripwolf/v1/books/{books["Framed"]}/panels/file", null, Ct);
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            using var reader = server.WithApiKey(await DocumentTests.UserAsync(server, admin, "reader@example.com", ["PAGE_STREAMING"], null));
            using var forbidden = await reader.PostAsync($"/api/stripwolf/v1/books/{books["Framed"]}/panels/file", null, Ct);
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        }

        (server, admin, books) = await StartAsync(writable: true);
        using (server)
        using (admin)
        {
            var framed = books["Framed"];
            var plain = books["Plain"];
            var path = Path.Combine(server.LibraryPath, "Series", "Framed.cbz");
            Assert.Equal("WRITABLE", await FileStateAsync(admin, framed));
            Assert.Equal("FORMAT", await FileStateAsync(admin, books["Wolf 7"]));
            using (var nothing = await admin.PostAsync($"/api/stripwolf/v1/books/{plain}/panels/file", null, Ct))
            {
                Assert.Equal(HttpStatusCode.Conflict, nothing.StatusCode);
            }

            // page 2 (the ACBF page) gets no panels, page 3 one panel; the cover is not checked and keeps what the file has
            (await PutAsync(admin, framed, 2, new { reviewed = true, panels = Array.Empty<object>() })).EnsureSuccessStatusCode();
            (await PutAsync(admin, framed, 3, new { reviewed = true, panels = new[] { new { x = 0.5, y = 0, width = 0.5, height = 1 } } })).EnsureSuccessStatusCode();
            var hash = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{framed}", Ct)))["fileHash"]?.GetValue<string>();
            using (var saved = await admin.PostAsync($"/api/stripwolf/v1/books/{framed}/panels/file", null, Ct))
            {
                Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
                var body = await TestServer.JsonAsync(saved);
                Assert.Equal("book.acbf", body["document"]!.GetValue<string>());
                Assert.False(body["created"]!.GetValue<bool>());
                Assert.Equal(2, body["pages"]!.GetValue<int>());
            }
            using (var zip = System.IO.Compression.ZipFile.OpenRead(path))
            using (var stream = zip.GetEntry("book.acbf")!.Open())
            {
                var document = StripWolf.Formats.Metadata.AcbfParser.Parse(stream)!;
                Assert.Equal("From ACBF", document.ToComicInfo().Title);
                Assert.Equal([0, 0, 1], document.Pages.Select(page => page.FrameCount));
                Assert.Equal(new StripWolf.Formats.Metadata.AcbfPoint(100, 0), document.Pages[2].Frames[0].Points[0]);
                Assert.Equal(5, zip.Entries.Count);
            }
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, ".*"));

            // the book stays the same book: the person's panels stay, its hash too (clients see no replaced file), its size is the new file's
            await DocumentTests.SettleAsync(server);
            Assert.Equal([(2, "EDITED", 0), (3, "EDITED", 1)],
                (await PagesAsync(admin, framed)).Select(p => (p!["number"]!.GetValue<int>(), p["source"]!.GetValue<string>(), p["panels"]!.AsArray().Count)));
            var rewritten = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{framed}", Ct));
            Assert.Equal(hash, rewritten["fileHash"]?.GetValue<string>());
            Assert.Equal(new FileInfo(path).Length, rewritten["sizeBytes"]!.GetValue<long>());

            // a CBZ without ACBF gets a document of only panels: its metadata stays the file name's
            (await PutAsync(admin, plain, 1, new { reviewed = true, panels = new[] { new { x = 0, y = 0, width = 1, height = 0.5 } } })).EnsureSuccessStatusCode();
            using (var created = await admin.PostAsync($"/api/stripwolf/v1/books/{plain}/panels/file", null, Ct))
            {
                Assert.Equal(HttpStatusCode.OK, created.StatusCode);
                Assert.True((await TestServer.JsonAsync(created))["created"]!.GetValue<bool>());
            }
            await DocumentTests.SettleAsync(server);
            var book = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{plain}", Ct));
            Assert.Equal("Plain", book["metadata"]!["title"]!.GetValue<string>());
            Assert.Empty(book["metadata"]!["authors"]!.AsArray());
            Assert.Equal(1, book["media"]!["pagesCount"]!.GetValue<int>());
            Assert.Equal("EDITED", (await PagesAsync(admin, plain)).Single()!["source"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task Panels_of_other_formats_go_into_the_cbz_the_library_keeps_in_its_write_folder()
    {
        using var server = new TestServer();
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Saga"));
        var pdfPath = Path.Combine(server.LibraryPath, "Saga", "Saga 1.pdf");
        File.WriteAllBytes(pdfPath, DocumentServer.ComicPdf());
        File.WriteAllBytes(Path.Combine(server.LibraryPath, "Saga", "Saga 2.epub"), DocumentServer.ComicEpub());
        var pdfBytes = File.ReadAllBytes(pdfPath);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var writePath = Path.Combine(server.Root, "extra");
        using (var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Saga", root = server.LibraryPath, writePath, convertToCbz = true }, Ct))
        {
            Assert.True(created.IsSuccessStatusCode, created.StatusCode.ToString());
        }
        await DocumentTests.SettleAsync(server);
        var books = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray()
            .ToDictionary(book => book!["name"]!.GetValue<string>(), book => book!["id"]!.GetValue<string>());
        var folder = Path.Combine(writePath, ".stripwolf-converted", "Saga");
        var panel = new[] { new { x = 0.5, y = 0, width = 0.5, height = 1 } };

        static StripWolf.Formats.Metadata.AcbfDocument Document(string cbz)
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(cbz);
            using var stream = zip.GetEntry("book.acbf")!.Open();
            return StripWolf.Formats.Metadata.AcbfParser.Parse(stream)!;
        }

        // a stored CBZ: the panels go into it, the PDF stays as it is
        var pdf = books["Saga 1"];
        Assert.Equal("CONVERTED", await FileStateAsync(admin, pdf));
        (await PutAsync(admin, pdf, 1, new { reviewed = true, panels = panel })).EnsureSuccessStatusCode();
        using (var saved = await admin.PostAsync($"/api/stripwolf/v1/books/{pdf}/panels/file", null, Ct))
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            var body = await TestServer.JsonAsync(saved);
            Assert.Equal("CONVERTED", body["state"]!.GetValue<string>());
            Assert.True(body["created"]!.GetValue<bool>());
            Assert.Equal(1, body["pages"]!.GetValue<int>());
        }
        var document = Document(Path.Combine(folder, "Saga 1.pdf.cbz"));
        Assert.Equal("0001.jpg", document.Pages[0].ImageHref);
        Assert.True(Assert.Single(document.Pages[0].Frames).Points[0].X > 0);
        Assert.Equal(pdfBytes, File.ReadAllBytes(pdfPath));
        Assert.Single(await PagesAsync(admin, pdf));

        // no stored CBZ yet: saving converts first, and the conversion writes the panels
        var epub = books["Saga 2"];
        File.Delete(Path.Combine(folder, "Saga 2.epub.cbz"));
        Assert.Equal("CONVERT", await FileStateAsync(admin, epub));
        (await PutAsync(admin, epub, 1, new { reviewed = true, panels = panel })).EnsureSuccessStatusCode();
        using (var started = await admin.PostAsync($"/api/stripwolf/v1/books/{epub}/panels/file", null, Ct))
        {
            Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
            Assert.Equal("CONVERTING", (await TestServer.JsonAsync(started))["state"]!.GetValue<string>());
        }
        await DocumentTests.SettleAsync(server);
        Assert.Single(Document(Path.Combine(folder, "Saga 2.epub.cbz")).Pages[0].Frames);
        Assert.Equal("CONVERTED", await FileStateAsync(admin, epub));
    }

    private static async Task<JsonArray> PageListAsync(HttpClient client, string bookId) =>
        (await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/books/{bookId}/pages", Ct))).AsArray();

    [Fact]
    public async Task Page_types_set_in_the_editor_win_over_comicinfo_and_go_into_the_file()
    {
        var (server, admin, books) = await StartAsync(writable: true);
        using (server)
        using (admin)
        {
            var framed = books["Framed"];
            using var reader = server.WithApiKey(await DocumentTests.UserAsync(server, admin, "reader@example.com", ["PAGE_STREAMING"], null));
            using (var forbidden = await reader.PutAsJsonAsync($"/api/stripwolf/v1/books/{framed}/pages/3/type", new { type = "BackCover", doublePage = false }, Ct))
            {
                Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            }
            using (var invalid = await admin.PutAsJsonAsync($"/api/stripwolf/v1/books/{framed}/pages/3/type", new { type = "Cover", doublePage = false }, Ct))
            {
                Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            }
            using (var noPage = await admin.PutAsJsonAsync($"/api/stripwolf/v1/books/{framed}/pages/9/type", new { type = "Story", doublePage = false }, Ct))
            {
                Assert.Equal(HttpStatusCode.NotFound, noPage.StatusCode);
            }
            using (var saved = await admin.PutAsJsonAsync($"/api/stripwolf/v1/books/{framed}/pages/3/type", new { type = "backcover", doublePage = true }, Ct))
            {
                Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
            }
            var page = (await PageListAsync(admin, framed))[2]!;
            Assert.Equal(("BackCover", true), (page["type"]!.GetValue<string>(), page["doublePage"]!.GetValue<bool>()));

            // a new analysis reads ComicInfo again; the person's type stays
            (await admin.PostAsync($"/api/stripwolf/v1/admin/books/{framed}/analyze", null, Ct)).EnsureSuccessStatusCode();
            await DocumentTests.SettleAsync(server);
            Assert.Equal("BackCover", (await PageListAsync(admin, framed))[2]!["type"]!.GetValue<string>());

            // saving into the file writes it into ComicInfo.xml (Image 2), next to the ACBF panels
            using (var written = await admin.PostAsync($"/api/stripwolf/v1/books/{framed}/panels/file", null, Ct))
            {
                Assert.Equal(HttpStatusCode.OK, written.StatusCode);
                Assert.Equal(1, (await TestServer.JsonAsync(written))["pageTypes"]!.GetValue<int>());
            }
            using (var zip = System.IO.Compression.ZipFile.OpenRead(Path.Combine(server.LibraryPath, "Series", "Framed.cbz")))
            using (var stream = zip.GetEntry("ComicInfo.xml")!.Open())
            {
                var info = StripWolf.Formats.Metadata.ComicInfoParser.Parse(stream)!;
                Assert.Equal("From ComicInfo", info.Title);
                Assert.Equal((2, "BackCover", true), (info.Pages.Single().Image!.Value, info.Pages.Single().Type, info.Pages.Single().DoublePage));
            }
            await DocumentTests.SettleAsync(server);

            // none again
            (await admin.PutAsJsonAsync($"/api/stripwolf/v1/books/{framed}/pages/3/type", new { type = (string?)null, doublePage = false }, Ct)).EnsureSuccessStatusCode();
            Assert.Null((await PageListAsync(admin, framed))[2]!["type"]?.GetValue<string>());
        }
    }

    [Theory]
    [InlineData("""{"reviewed":true,"panels":[{"x":0.5,"y":0.5,"width":0.001,"height":0.5}]}""")]
    [InlineData("""{"reviewed":true,"panels":[{"x":1.5,"y":0,"width":0.2,"height":0.5}]}""")]
    [InlineData("""{"reviewed":true,"panels":[{"x":0,"y":0,"width":0.5,"height":0.5,"points":[{"x":2,"y":0},{"x":0,"y":0},{"x":0,"y":1}]}]}""")]
    [InlineData("""{"reviewed":true,"panels":[null]}""")]
    [InlineData("""not json""")]
    public async Task Invalid_panels_are_refused(string json)
    {
        var (server, admin, books) = await StartAsync();
        using (server)
        using (admin)
        {
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await admin.PutAsync($"/api/stripwolf/v1/books/{books["Framed"]}/panels/2", content, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("ACBF", (await PagesAsync(admin, books["Framed"])).Single()!["source"]!.GetValue<string>());
        }
    }
}
