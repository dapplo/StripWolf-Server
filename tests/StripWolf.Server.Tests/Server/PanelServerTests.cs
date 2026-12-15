using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Application.Panels;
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

    private static async Task<(TestServer Server, HttpClient Admin, Dictionary<string, string> Books)> StartAsync()
    {
        var server = new TestServer();
        WriteFramedComic(Path.Combine(server.LibraryPath, "Series", "Framed.cbz"));
        CoreTestFiles.WriteZip(Path.Combine(server.LibraryPath, "Series", "Plain.cbz"), [("01.jpg", CoreTestFiles.Jpeg(20, 30))]);
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Wolf"));
        File.WriteAllText(Path.Combine(server.LibraryPath, "Wolf", "Wolf 7.acbf"), AcbfTests.Standalone(CoreTestFiles.Jpeg(30, 45), CoreTestFiles.Jpeg(60, 45), CoreTestFiles.Png(30, 40)));
        var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct);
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
            await server.Services.GetRequiredService<PanelService>().RunAsync(library, Ct);

            AssertFramedPanels(await PagesAsync(admin, books["Framed"]));
            Assert.Equal(2, (await PagesAsync(admin, books["Wolf 7"])).Count);
            var unread = await database.ReadAsync(session => session.Command("SELECT COUNT(*) FROM media WHERE panels_read = 0").ExecuteScalar(), Ct);
            Assert.Equal(0L, unread);
        }
    }
}
