using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;

namespace StripWolf.Server.Tests.Server;

/// <summary>The folder browser of the library editor: <c>POST /api/v1/filesystem</c> and its StripWolf mirror (<c>FolderBrowser</c>)</summary>
public class FolderBrowserTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string ReaderEmail = "reader@example.com";
    private const string ReaderPassword = "reader-password-1";

    private static async Task<HttpClient> AdminAsync(TestServer server, bool withReader = false)
    {
        using var anonymous = server.Anonymous();
        using (var claim = new HttpRequestMessage(HttpMethod.Post, "/api/stripwolf/v1/claim"))
        {
            claim.Headers.Add("X-Komga-Email", TestServer.AdminEmail);
            claim.Headers.Add("X-Komga-Password", TestServer.AdminPassword);
            (await anonymous.SendAsync(claim, Ct)).EnsureSuccessStatusCode();
        }
        var admin = server.WithBasic(TestServer.AdminEmail, TestServer.AdminPassword);
        if (withReader)
        {
            (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/users", new { email = ReaderEmail, password = ReaderPassword, roles = new[] { "PAGE_STREAMING" } }, Ct)).EnsureSuccessStatusCode();
        }
        return admin;
    }

    private static Task<HttpResponseMessage> ListAsync(HttpClient client, string? path, string api = "/api/stripwolf/v1/admin/filesystem", bool showFiles = false) =>
        client.PostAsync(api, path is null ? null : JsonContent.Create(new { path, showFiles }), Ct);

    private static List<string> Names(JsonNode listing, string kind = "directories") =>
        listing[kind]!.AsArray().Select(entry => entry!["name"]!.GetValue<string>()).ToList();

    [Fact]
    public async Task Folders_are_listed_without_hidden_ones_links_out_or_the_data_folder()
    {
        using var server = new TestServer();
        using var admin = await AdminAsync(server);
        Directory.CreateDirectory(Path.Join(server.LibraryPath, "Nederlands"));
        Directory.CreateDirectory(Path.Join(server.LibraryPath, "Deutsch"));
        Directory.CreateDirectory(Path.Join(server.LibraryPath, ".hidden"));
        Directory.CreateDirectory(Path.Join(server.LibraryPath, "@eaDir"));
        await File.WriteAllTextAsync(Path.Join(server.LibraryPath, "a.cbz"), "x", Ct);
        Directory.CreateSymbolicLink(Path.Join(server.LibraryPath, "to-data"), server.DataPath);
        Directory.CreateSymbolicLink(Path.Join(server.LibraryPath, "to-other"), server.OtherLibraryPath);

        // the folder above the library: the data folder is never shown
        var above = await TestServer.JsonAsync(await ListAsync(admin, server.Root));
        Assert.Contains("comics", Names(above));
        Assert.Contains("other", Names(above));
        Assert.DoesNotContain("data", Names(above));
        Assert.Equal(Path.GetDirectoryName(server.Root), above["parent"]!.GetValue<string>());

        var listing = await TestServer.JsonAsync(await ListAsync(admin, server.LibraryPath));
        Assert.Equal(["Deutsch", "Nederlands", "to-other"], Names(listing));
        Assert.Empty(listing["files"]!.AsArray());
        var folder = listing["directories"]![1]!;
        Assert.Equal("directory", folder["type"]!.GetValue<string>());
        Assert.Equal(Path.Join(server.LibraryPath, "Nederlands"), folder["path"]!.GetValue<string>());
        Assert.True(folder["readable"]!.GetValue<bool>());
        Assert.False(listing["truncated"]!.GetValue<bool>());
        Assert.Equal(server.Root, listing["parent"]!.GetValue<string>());

        var withFiles = await TestServer.JsonAsync(await ListAsync(admin, server.LibraryPath, showFiles: true));
        Assert.Equal(["a.cbz"], Names(withFiles, "files"));
        Assert.Equal("file", withFiles["files"]![0]!["type"]!.GetValue<string>());

        // the data folder cannot be listed, not even through a link
        using (var data = await ListAsync(admin, server.DataPath))
        {
            Assert.Equal(HttpStatusCode.BadRequest, data.StatusCode);
        }
        using (var linked = await ListAsync(admin, Path.Join(server.LibraryPath, "to-data")))
        {
            Assert.Equal(HttpStatusCode.BadRequest, linked.StatusCode);
        }
    }

    [Fact]
    public async Task The_komga_endpoint_has_komgas_shape_and_status_codes()
    {
        using var server = new TestServer();
        using var admin = await AdminAsync(server, withReader: true);

        // no body: the file-system roots, without a parent
        using (var top = await admin.PostAsync("/api/v1/filesystem", null, Ct))
        {
            var listing = await TestServer.JsonAsync(top);
            Assert.Null(listing["parent"]);
            Assert.False(listing.AsObject().ContainsKey("parent"));
            Assert.Contains(listing["directories"]!.AsArray(), entry => entry!["path"]!.GetValue<string>() == Path.GetPathRoot(server.Root));
        }

        var komga = await TestServer.JsonAsync(await ListAsync(admin, server.Root, "/api/v1/filesystem"));
        Assert.Equal(["comics", "other"], Names(komga));
        var entry = komga["directories"]![0]!.AsObject();
        Assert.Equal(["type", "name", "path"], entry.Select(property => property.Key).ToList());
        Assert.False(komga.AsObject().ContainsKey("truncated"));

        using (var relative = await admin.PostAsync("/api/v1/filesystem", new StringContent("\".\"", Encoding.UTF8, "application/json"), Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, relative.StatusCode);
        }
        using (var notAbsolute = await ListAsync(admin, "comics", "/api/v1/filesystem"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, notAbsolute.StatusCode);
        }
        using (var missing = await ListAsync(admin, Path.Join(server.Root, "missing"), "/api/v1/filesystem"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        }
        using var reader = server.WithBasic(ReaderEmail, ReaderPassword);
        foreach (var api in new[] { "/api/v1/filesystem", "/api/stripwolf/v1/admin/filesystem" })
        {
            using (var forbidden = await ListAsync(reader, server.Root, api))
            {
                Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            }
            using var anonymous = server.Anonymous();
            using var unauthorized = await ListAsync(anonymous, server.Root, api);
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        }
    }

    [Fact]
    public async Task Configured_library_roots_are_the_top_level_and_the_limit()
    {
        using var server = new TestServer();
        server.Settings["StripWolf:LibraryRoots:0"] = server.LibraryPath;
        using var admin = await AdminAsync(server);
        Directory.CreateDirectory(Path.Join(server.LibraryPath, "Series"));
        Directory.CreateSymbolicLink(Path.Join(server.LibraryPath, "to-other"), server.OtherLibraryPath);

        var top = await TestServer.JsonAsync(await ListAsync(admin, ""));
        Assert.Null(top["parent"]);
        Assert.Equal([server.LibraryPath], top["directories"]!.AsArray().Select(entry => entry!["path"]!.GetValue<string>()).ToList());

        var root = await TestServer.JsonAsync(await ListAsync(admin, server.LibraryPath));
        Assert.Equal("", root["parent"]!.GetValue<string>());
        Assert.Equal(["Series"], Names(root));

        foreach (var outside in new[] { server.OtherLibraryPath, server.Root, Path.Join(server.LibraryPath, "to-other"), Path.Join(server.LibraryPath, "..") })
        {
            using var response = await ListAsync(admin, outside);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [Fact]
    public async Task A_folder_the_server_may_not_read_is_shown_and_named_as_a_permission_problem()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root")
        {
            Assert.Skip("Needs POSIX permissions that apply to the test user (root reads everything)");
        }
        using var server = new TestServer();
        using var admin = await AdminAsync(server);
        var locked = Path.Join(server.LibraryPath, "Nederlands");
        Directory.CreateDirectory(Path.Join(locked, "Inside"));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(locked, UnixFileMode.None);
        }
        try
        {
            var listing = await TestServer.JsonAsync(await ListAsync(admin, server.LibraryPath));
            var entry = listing["directories"]!.AsArray().Single(folder => folder!["name"]!.GetValue<string>() == "Nederlands")!;
            Assert.False(entry["readable"]!.GetValue<bool>());

            foreach (var root in new[] { locked, Path.Join(locked, "Inside") })
            {
                using var create = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Dutch", root }, Ct);
                Assert.Equal(HttpStatusCode.BadRequest, create.StatusCode);
                var message = (await create.Content.ReadFromJsonAsync<JsonNode>(Ct))!["message"]!.GetValue<string>();
                Assert.Contains("not allowed", message);
                Assert.DoesNotContain("does not exist", message);
            }
            using var browse = await ListAsync(admin, locked);
            Assert.Equal(HttpStatusCode.BadRequest, browse.StatusCode);
        }
        finally
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
    }

    [Fact]
    public async Task A_missing_root_still_says_it_does_not_exist()
    {
        using var server = new TestServer();
        using var admin = await AdminAsync(server);
        using var create = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Missing", root = Path.Join(server.Root, "missing") }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, create.StatusCode);
        Assert.Contains("does not exist", (await create.Content.ReadFromJsonAsync<JsonNode>(Ct))!["message"]!.GetValue<string>());
    }
}
