using System.Net;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Application.Identification;
using StripWolf.Server.Domain;

namespace StripWolf.Server.Tests.Server;

/// <summary>The rules for creating, changing and deleting a library</summary>
public sealed class LibraryAdministrationTests
{
    private const string Api = "/api/stripwolf/v1/admin/libraries";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Deleting_a_library_also_ends_and_forgets_its_tests()
    {
        using var server = new TestServer();
        using var client = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var id = await CreateAsync(client, server);
        await server.WaitForIdleAsync();
        var library = await server.Services.GetRequiredService<ILibraryRepository>().GetAsync(id, LibraryAccess.All, Ct);
        var scanTests = server.Services.GetRequiredService<ScanTestService>();
        var identificationTests = server.Services.GetRequiredService<IdentificationTestService>();
        // paused: the tests stay queued
        await server.Services.GetRequiredService<BackgroundPause>().PauseAsync(Ct);
        Assert.NotNull(scanTests.Start(library!, 5));
        Assert.NotNull(identificationTests.Start(library!, 5));

        using (var deleted = await client.DeleteAsync($"{Api}/{id}", Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        Assert.Null(scanTests.Get(id));
        Assert.Null(identificationTests.Get(id));
        using var again = await client.DeleteAsync($"{Api}/{id}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
    }

    [Fact]
    public async Task A_name_is_required_and_trimmed()
    {
        using var server = new TestServer();
        using var client = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using (var nameless = await client.PostAsJsonAsync(Api, new { name = " ", root = server.LibraryPath }, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, nameless.StatusCode);
        }
        var id = await CreateAsync(client, server);

        using (var nameless = await client.PatchAsJsonAsync($"{Api}/{id}", new { name = "" }, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, nameless.StatusCode);
        }
        using (var renamed = await client.PatchAsJsonAsync($"{Api}/{id}", new { name = " Strips " }, Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, renamed.StatusCode);
        }
        var library = await TestServer.JsonAsync(await client.GetAsync($"{Api}/{id}", Ct));
        Assert.Equal("Strips", library["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_read_only_library_without_a_write_folder_cannot_convert()
    {
        using var server = new TestServer();
        using var client = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using (var refused = await client.PostAsJsonAsync(Api, new { name = "Comics", root = server.LibraryPath, convertToCbz = true }, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }
        var id = await CreateAsync(client, server);
        using var change = await client.PatchAsJsonAsync($"{Api}/{id}", new { convertToCbz = true }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, change.StatusCode);
    }

    private static async Task<string> CreateAsync(HttpClient client, TestServer server) =>
        (await TestServer.JsonAsync(await client.PostAsJsonAsync(Api, new { name = " Comics ", root = server.LibraryPath }, Ct)))["id"]!.GetValue<string>();
}
