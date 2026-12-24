using System.Net;
using System.Text.Json.Nodes;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>The recently added and updated lists and an admin's clearing of them (docs/stripwolf-api.md, "Recent lists")</summary>
public class RecentListsTests
{
    private const string Admin = "/api/stripwolf/v1/admin/server/recent-lists";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonNode> JsonAsync(HttpClient client, string path) => await TestServer.JsonAsync(await client.GetAsync(path, Ct));

    private static async Task<long> CountAsync(HttpClient client, string path) => (await JsonAsync(client, path))["totalElements"]!.GetValue<long>();

    private static void WriteComic(TestServer server, string series, byte color)
    {
        var folder = Directory.CreateDirectory(Path.Combine(server.LibraryPath, series)).FullName;
        CoreTestFiles.WriteZip(Path.Combine(folder, Path.GetFileName(series) + " 1.cbz"), [("01.jpg", CoreTestFiles.Jpeg(300, 450, new SixLabors.ImageSharp.PixelFormats.Rgba32(color, 90, 160)))]);
    }

    [Fact]
    public async Task Clearing_empties_the_lists_until_something_is_added_and_restoring_brings_them_back()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        WriteComic(server, "Old", 10);
        var created = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct));
        var library = created["id"]!.GetValue<string>();
        await DocumentTests.SettleAsync(server);
        Assert.Null((await JsonAsync(admin, Admin))["cleared"]);
        Assert.Equal(1, await CountAsync(admin, "/api/stripwolf/v1/books/new"));
        Assert.Equal(1, await CountAsync(admin, "/api/stripwolf/v1/series/new"));

        var cleared = await TestServer.JsonAsync(await admin.PostAsync(Admin + "/clear", null, Ct));
        Assert.NotNull(cleared["cleared"]);
        Assert.NotNull((await JsonAsync(admin, Admin))["cleared"]);
        foreach (var list in new[] { "books/new", "series/new", "series/updated" })
        {
            Assert.Equal(0, await CountAsync(admin, "/api/stripwolf/v1/" + list));
        }
        // nothing is gone, and Komga's lists stay Komga's
        Assert.Equal(1, await CountAsync(admin, "/api/stripwolf/v1/books"));
        Assert.Equal(1, await CountAsync(admin, "/api/stripwolf/v1/books/latest"));
        Assert.Equal(1, await CountAsync(admin, "/api/v1/series/new"));

        WriteComic(server, "New", 200);
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{library}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        var books = await JsonAsync(admin, "/api/stripwolf/v1/books/new");
        Assert.Equal("New 1", Assert.Single(books["content"]!.AsArray())!["name"]!.GetValue<string>());
        var series = await JsonAsync(admin, "/api/stripwolf/v1/series/new");
        Assert.Equal("New", Assert.Single(series["content"]!.AsArray())!["name"]!.GetValue<string>());

        Assert.Null((await TestServer.JsonAsync(await admin.PostAsync(Admin + "/restore", null, Ct)))["cleared"]);
        var all = await JsonAsync(admin, "/api/stripwolf/v1/books/new");
        Assert.Equal(["New 1", "Old 1"], all["content"]!.AsArray().Select(book => book!["name"]!.GetValue<string>()));
    }

    [Fact]
    public async Task The_lists_of_the_home_page_can_be_narrowed_to_some_libraries()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var ids = new Dictionary<string, string>();
        foreach (var name in new[] { "Dutch", "French", "German" })
        {
            WriteComic(server, Path.Combine(name, name + " series"), 10);
            var created = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name, root = Path.Combine(server.LibraryPath, name) }, Ct));
            ids[name] = created["id"]!.GetValue<string>();
        }
        await DocumentTests.SettleAsync(server);

        foreach (var list in new[] { "books/new", "series/new" })
        {
            Assert.Equal(3, await CountAsync(admin, "/api/stripwolf/v1/" + list));
            Assert.Equal(1, await CountAsync(admin, $"/api/stripwolf/v1/{list}?library_id={ids["Dutch"]}"));
            Assert.Equal(2, await CountAsync(admin, $"/api/stripwolf/v1/{list}?library_id={ids["Dutch"]}&library_id={ids["German"]}"));
        }
    }

    [Fact]
    public async Task Each_user_marks_the_lists_as_seen_for_themselves()
    {
        const string Recent = "/api/stripwolf/v1/recent";
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        WriteComic(server, "Old", 10);
        var created = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct));
        await DocumentTests.SettleAsync(server);
        using var reader = server.WithApiKey(await DocumentTests.UserAsync(server, admin, "reader@example.com", ["PAGE_STREAMING"], null));

        var before = await JsonAsync(reader, Recent);
        Assert.Null(before["since"]);
        Assert.Null(before["seen"]);

        // a book that comes after the lists were loaded stays new
        WriteComic(server, "New", 200);
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{created["id"]!.GetValue<string>()}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        var marked = await TestServer.JsonAsync(await reader.PutAsJsonAsync(Recent + "/seen", new { until = before["now"]!.GetValue<string>() }, Ct));
        Assert.NotNull(marked["seen"]);
        Assert.Equal(marked["seen"]!.GetValue<string>(), marked["since"]!.GetValue<string>());
        var books = await JsonAsync(reader, "/api/stripwolf/v1/books/new");
        Assert.Equal("New 1", Assert.Single(books["content"]!.AsArray())!["name"]!.GetValue<string>());
        Assert.Equal(1, await CountAsync(reader, "/api/stripwolf/v1/series/new"));
        Assert.Equal(2, await CountAsync(admin, "/api/stripwolf/v1/books/new"));

        // a time in the future counts as now
        var future = await TestServer.JsonAsync(await reader.PutAsJsonAsync(Recent + "/seen", new { until = "2999-01-01T00:00:00Z" }, Ct));
        Assert.True(future["seen"]!.GetValue<DateTimeOffset>() <= DateTimeOffset.UtcNow.AddMinutes(1));
        Assert.Equal(0, await CountAsync(reader, "/api/stripwolf/v1/books/new"));

        Assert.Null((await TestServer.JsonAsync(await reader.DeleteAsync(Recent + "/seen", Ct)))["since"]);
        Assert.Equal(2, await CountAsync(reader, "/api/stripwolf/v1/books/new"));

        // an admin's later clearing for everyone counts for this user too
        await admin.PostAsync(Admin + "/clear", null, Ct);
        Assert.NotNull((await JsonAsync(reader, Recent))["since"]);
        Assert.Equal(0, await CountAsync(reader, "/api/stripwolf/v1/books/new"));

        using var anonymous = server.Anonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Recent, Ct)).StatusCode);
    }

    [Fact]
    public async Task Only_admins_may_clear_them()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using var reader = server.WithApiKey(await DocumentTests.UserAsync(server, admin, "reader@example.com", ["PAGE_STREAMING"], null));
        using var look = await reader.GetAsync(Admin, Ct);
        using var clear = await reader.PostAsync(Admin + "/clear", null, Ct);
        using var restore = await reader.PostAsync(Admin + "/restore", null, Ct);
        Assert.All([look, clear, restore], response => Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode));
        Assert.Null((await JsonAsync(admin, Admin))["cleared"]);
    }
}
