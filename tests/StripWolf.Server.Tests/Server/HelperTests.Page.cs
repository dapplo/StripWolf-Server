using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StripWolf.Server.Application.Helpers;
using StripWolf.Server.HelperMode;
using StripWolf.Server.Remotes;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>The choice on the first page, and the helper with its page in the browser</summary>
public partial class HelperTests
{
    private const string Mode = "/api/stripwolf/v1/helper-mode";

    /// <summary>Notes the restart instead of stopping the test server</summary>
    private sealed class NoRestart(IHostApplicationLifetime lifetime) : ServerRestart(lifetime)
    {
        public int Requests;

        public override void Request(TimeSpan delay) => Requests++;
    }

    /// <summary>The program as a helper of <paramref name="server"/>, on the data folder of a server</summary>
    private static async Task<WebApplication> PageAsync(string data, TestServer? server)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ApplicationName = "StripWolf.Server", EnvironmentName = "Development" });
        builder.Configuration.AddInMemoryCollection([new("StripWolf:DataPath", data), new("Logging:LogLevel:Default", "Warning")]);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IHostLifetime, NoLifetime>();
        var choice = HelperPageHost.Choice(builder);
        Assert.True(choice.IsHelper);
        var app = HelperPageHost.Build(builder, choice, services =>
        {
            services.AddSingleton(new RemoteTransport(new Recorder(server?.Server.CreateHandler(), [])));
            services.AddSingleton<ServerRestart, NoRestart>();
        });
        await app.StartAsync(Ct);
        return app;
    }

    private sealed class NoLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static HttpClient Browser(WebApplication app)
    {
        var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
        return client;
    }

    private static async Task<JsonNode> SendAsync(HttpClient client, HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, Mode + path) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await client.SendAsync(request, Ct);
        return await TestServer.JsonAsync(response);
    }

    private static async Task<JsonNode> StatusAsync(HttpClient client) => (await SendAsync(client, HttpMethod.Get, ""))["helper"]!;

    [Fact]
    public async Task A_new_server_can_become_a_helper_until_it_has_an_admin()
    {
        using var server = new TestServer { ExtraServices = services => services.AddSingleton<ServerRestart, NoRestart>() };
        using var client = server.Anonymous();
        var restart = (NoRestart)server.Services.GetRequiredService<ServerRestart>();
        var choice = server.Services.GetRequiredService<HelperChoice>();
        async Task<bool> CanChooseAsync()
        {
            var state = await SendAsync(client, HttpMethod.Get, "");
            Assert.False(state["active"]!.GetValue<bool>());
            return state["canChoose"]!.GetValue<bool>();
        }
        async Task<HttpStatusCode> ChooseAsync(bool fromClient = true, string? host = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Mode);
            request.Headers.Host = host;
            if (fromClient)
            {
                request.Headers.Add("X-Requested-With", "XMLHttpRequest");
            }
            using var response = await client.SendAsync(request, Ct);
            return response.StatusCode;
        }

        Assert.True(await CanChooseAsync());
        // a form of another site, and another computer's name for this one
        Assert.Equal(HttpStatusCode.Forbidden, await ChooseAsync(fromClient: false));
        Assert.Equal(HttpStatusCode.Forbidden, await ChooseAsync(host: "nas:25600"));
        Assert.False(choice.IsHelper);

        Assert.Equal(HttpStatusCode.Accepted, await ChooseAsync());
        Assert.True(choice.IsHelper);
        Assert.Equal(1, restart.Requests);

        choice.BeServer();
        await UploadServer.ClaimAndKeyAsync(server);
        Assert.False(await CanChooseAsync());
        Assert.Equal(HttpStatusCode.Forbidden, await ChooseAsync());
        Assert.False(choice.IsHelper);
        Assert.Equal(1, restart.Requests);
    }

    [Theory]
    [InlineData("127.0.0.1", "localhost:25600", null, true)]
    [InlineData("::1", "[::1]:25600", null, true)]
    [InlineData("::ffff:127.0.0.1", "127.0.0.1:25600", null, true)]
    [InlineData("192.168.1.20", "localhost:25600", null, false)]
    [InlineData("127.0.0.1", "evil.example:25600", null, false)]
    [InlineData("127.0.0.1", "localhost", "192.168.1.20", false)]
    public void Only_requests_of_this_computer_are_local(string address, string host, string? forwarded, bool local)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(address);
        context.Request.Host = new HostString(host);
        if (forwarded is not null)
        {
            context.Request.Headers["X-Forwarded-For"] = forwarded;
        }
        Assert.Equal(local, StripWolf.Server.Web.Security.LocalRequests.IsLocal(context));
    }

    [Fact]
    public async Task The_page_of_a_helper_is_for_its_own_computer()
    {
        using var data = new TempFolder();
        new HelperChoice(new StripWolfOptions { DataPath = data.Path }).BeHelper();
        await using var app = await PageAsync(data.Path, null);
        using var client = app.GetTestClient();
        async Task<HttpResponseMessage> GetAsync(string path, string? host = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Host = host;
            return await client.SendAsync(request, Ct);
        }

        using var page = await GetAsync(HelperPageHost.Page);
        Assert.True(page.StatusCode == HttpStatusCode.OK, page.Headers.Location?.ToString());
        Assert.Contains("_framework/blazor", await page.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.True(page.Headers.Contains("Content-Security-Policy"));
        // the pages of a server lead to it
        using var other = await GetAsync("/claim");
        Assert.Equal((HttpStatusCode.Found, HelperPageHost.Page), (other.StatusCode, other.Headers.Location?.OriginalString));
        using var api = await GetAsync("/api/stripwolf/v1/libraries");
        Assert.Equal(HttpStatusCode.NotFound, api.StatusCode);

        foreach (var path in new[] { HelperPageHost.Page, Mode, "/css/app.css" })
        {
            using var elsewhere = await GetAsync(path, "nas:25600");
            Assert.Equal(HttpStatusCode.Forbidden, elsewhere.StatusCode);
        }
        using var form = await client.PostAsync(Mode + "/pair", new StringContent("""{"server":"http://evil","code":"1"}""", Encoding.UTF8, "text/plain"), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, form.StatusCode);

        // nothing to do without a server
        using var browser = Browser(app);
        Assert.Equal("PAIR", (await StatusAsync(browser))["step"]!.GetValue<string>());
        using var early = await browser.PostAsync(Mode + "/pause", null, Ct);
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        Assert.Equal("ADDRESS", (await SendAsync(browser, HttpMethod.Post, "/pair", new { server = "no address", code = "1" }))["helper"]!["problem"]!.GetValue<string>());
        Assert.Equal("UNREACHABLE", (await SendAsync(browser, HttpMethod.Post, "/pair", new { server = "localhost", code = "1" }))["helper"]!["problem"]!.GetValue<string>());
        await app.StopAsync(Ct);
    }

    [Fact]
    public async Task A_helper_is_set_up_and_controlled_on_its_page()
    {
        using var setup = await Setup.CreateAsync();
        using var data = new TempFolder();
        var choice = new HelperChoice(new StripWolfOptions { DataPath = data.Path });
        choice.BeHelper();
        var root = setup.Server.LibraryPath;
        string Phase(JsonNode status) => status["phase"]!.GetValue<string>();

        var app = await PageAsync(data.Path, setup.Server);
        using (var browser = Browser(app))
        {
            var refused = (await SendAsync(browser, HttpMethod.Post, "/pair", new { server = "localhost", code = "2222-2222" }))["helper"]!;
            Assert.Equal(("PAIR", "CODE"), (refused["step"]!.GetValue<string>(), refused["problem"]!.GetValue<string>()));
            var paired = (await SendAsync(browser, HttpMethod.Post, "/pair", new { server = "localhost", code = await setup.CodeAsync(), name = "Tower" }))["helper"]!;
            Assert.Equal(("FOLDERS", null), (paired["step"]!.GetValue<string>(), paired["problem"]));
            Assert.Equal("Tower", (await setup.HelpersAsync())[0]!["name"]!.GetValue<string>());

            var folder = Assert.Single((await SendAsync(browser, HttpMethod.Get, "/folders")).AsArray())!;
            Assert.Equal(("Comics", root, ""), (folder["library"]!.GetValue<string>(), folder["server"]!.GetValue<string>(), folder["local"]!.GetValue<string>()));
            // a folder that is not there is not taken
            var wrong = (await SendAsync(browser, HttpMethod.Put, "/folders", new[] { new { library = "Comics", server = root, local = "/no/such/folder", found = true } }))[0]!;
            Assert.False(wrong["found"]!.GetValue<bool>());
            Assert.Equal("FOLDERS", (await StatusAsync(browser))["step"]!.GetValue<string>());
            // nor one that is there with other files in it
            var other = (await SendAsync(browser, HttpMethod.Put, "/folders", new[] { new { library = "Comics", server = root, local = data.Path, found = true } }))[0]!;
            Assert.Equal((false, true), (other["found"]!.GetValue<bool>(), other["other"]!.GetValue<bool>()));
            Assert.Equal("FOLDERS", (await StatusAsync(browser))["step"]!.GetValue<string>());
            var right = (await SendAsync(browser, HttpMethod.Put, "/folders", new[] { new { library = "Comics", server = root, local = $"\"{root}\"", found = false } }))[0]!;
            Assert.True(right["found"]!.GetValue<bool>());

            await UntilAsync(async () => (await StatusAsync(browser))["books"]!.GetValue<int>() == 3);
            // the helper counts a book when it is searched, the server knows the code once the result is sent
            await UntilAsync(async () => (await setup.IsbnsAsync())["Bars 1"] == (BarcodeIsbn, "BARCODE"));
            await UntilAsync(async () => Phase(await StatusAsync(browser)) == "WAITING");

            // where the pages came from, what the time went into, and the books with what was found
            var working = await StatusAsync(browser);
            Assert.True(working["bytes"]!.GetValue<long>() > 0);
            Assert.Equal(0, working["bytesFromServer"]!.GetValue<long>());
            Assert.InRange(working["readingShare"]!.GetValue<double>(), 0, 1);
            var last = working["last"]!.AsArray().Select(book => (File: book!["file"]!.GetValue<string>(), Code: book["code"]?.GetValue<string>())).ToList();
            Assert.Equal(3, last.Count);
            Assert.Contains(last, book => book.File.StartsWith("Bars 1.", StringComparison.Ordinal) && book.Code == BarcodeIsbn);
            Assert.Single(last, book => book.Code is null);

            // the searches side by side (none has a book now), and the books per minute
            Assert.NotEmpty(working["searches"]!.AsArray());
            Assert.All(working["searches"]!.AsArray(), search => Assert.Equal("IDLE", search!["step"]!.GetValue<string>()));
            Assert.Equal((3, 2), (working["minutes"]!.AsArray().Sum(minute => minute!["books"]!.GetValue<int>()), working["minutes"]!.AsArray().Sum(minute => minute!["codes"]!.GetValue<int>())));

            Assert.Equal(working["bytes"]!.GetValue<long>(), working["minutes"]!.AsArray().Sum(minute => minute!["bytes"]!.GetValue<long>()));

            // what was done stays shown when the work starts over
            var fast = (await SendAsync(browser, HttpMethod.Put, "/speed", new { speed = "FAST" }))["helper"]!;
            Assert.Equal(("FAST", 3, 2), (fast["speed"]!.GetValue<string>(), fast["books"]!.GetValue<int>(), fast["codes"]!.GetValue<int>()));
            Assert.Equal(3, fast["last"]!.AsArray().Count);
            Assert.Equal("PAUSED", Phase((await SendAsync(browser, HttpMethod.Post, "/pause"))["helper"]!));

            // a pause of the server is told apart from having nothing to do
            var background = setup.Server.Services.GetRequiredService<BackgroundPause>();
            await background.PauseAsync(Ct);
            await SendAsync(browser, HttpMethod.Post, "/resume");
            await UntilAsync(async () => Phase(await StatusAsync(browser)) == "SERVER_PAUSED");
            await background.ResumeAsync(Ct);
            await SendAsync(browser, HttpMethod.Post, "/pause");
            Assert.NotEqual("PAUSED", Phase((await SendAsync(browser, HttpMethod.Post, "/resume"))["helper"]!));
        }
        await app.StopAsync(Ct);
        await app.DisposeAsync();

        // the next start goes on by itself
        app = await PageAsync(data.Path, setup.Server);
        using (var browser = Browser(app))
        {
            await UntilAsync(async () => Phase(await StatusAsync(browser)) == "WAITING");
            Assert.Equal("FAST", (await StatusAsync(browser))["speed"]!.GetValue<string>());

            // removed on the server: it asks for a new code, and knows the folders still
            (await setup.AdminClient.DeleteAsync($"{Admin}/{(await setup.HelpersAsync())[0]!["id"]!.GetValue<string>()}", Ct)).EnsureSuccessStatusCode();
            await SendAsync(browser, HttpMethod.Post, "/pause");
            await SendAsync(browser, HttpMethod.Post, "/resume");
            await UntilAsync(async () => (await StatusAsync(browser))["problem"]?.GetValue<string>() == "REMOVED");
            var again = (await SendAsync(browser, HttpMethod.Post, "/pair", new { server = "localhost", code = await setup.CodeAsync() }))["helper"]!;
            Assert.Equal("RUN", again["step"]!.GetValue<string>());

            // it stops for good: the server forgets it, and the program is a server again
            using var left = await browser.DeleteAsync(Mode, Ct);
            Assert.Equal(HttpStatusCode.NoContent, left.StatusCode);
            Assert.Empty(await setup.HelpersAsync());
            Assert.False(choice.IsHelper);
            Assert.Null(new HelperSettingsFile(choice.Folder).Load());
            Assert.Equal(1, ((NoRestart)app.Services.GetRequiredService<ServerRestart>()).Requests);
        }
        await app.StopAsync(Ct);
        await app.DisposeAsync();
    }
}
