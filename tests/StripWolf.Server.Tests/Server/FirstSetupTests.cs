using System.Net;
using System.Text.Json.Nodes;

namespace StripWolf.Server.Tests.Server;

/// <summary>The mark that says whether the setup wizard is done (docs/stripwolf-api.md, "Setup wizard")</summary>
public class FirstSetupTests
{
    private const string Setup = "/api/stripwolf/v1/admin/server/setup";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(string? State, string? Step)> GetAsync(HttpClient client) => Read(await TestServer.JsonAsync(await client.GetAsync(Setup, Ct)));

    private static async Task<(string? State, string? Step)> PutAsync(HttpClient client, string state, string? step = null) =>
        Read(await TestServer.JsonAsync(await client.PutAsJsonAsync(Setup, new { state, step }, Ct)));

    private static (string?, string?) Read(JsonNode body) => (body["state"]!.GetValue<string>(), body["step"]?.GetValue<string>());

    [Fact]
    public async Task A_new_server_is_new_until_the_wizard_begins_and_done_once_it_was_finished()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));

        Assert.Equal(("NEW", null), await GetAsync(admin));
        Assert.Equal(("STARTED", "library"), await PutAsync(admin, "STARTED", "library"));
        // a library made by the wizard does not end it
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal(("STARTED", "library"), await GetAsync(admin));
        Assert.Equal(("DONE", null), await PutAsync(admin, "DONE"));
        Assert.Equal(("DONE", null), await GetAsync(admin));
    }

    [Fact]
    public async Task A_server_that_has_libraries_already_needs_no_wizard()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct)).EnsureSuccessStatusCode();

        Assert.Equal(("DONE", null), await GetAsync(admin));
    }

    [Theory]
    [InlineData("NEW", null)]
    [InlineData("STARTED", null)]
    [InlineData("STARTED", "")]
    [InlineData("STARTED", "DONE")]
    [InlineData("STARTED", "a step")]
    public async Task Anything_else_is_refused(string state, string? step)
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync(Setup, new { state, step }, Ct)).StatusCode);
        Assert.Equal(("NEW", null), await GetAsync(admin));
    }

    [Fact]
    public async Task Only_admins_see_it()
    {
        using var server = new TestServer();
        await UploadServer.ClaimAndKeyAsync(server);
        using var nobody = server.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await nobody.GetAsync(Setup, Ct)).StatusCode);
    }
}
