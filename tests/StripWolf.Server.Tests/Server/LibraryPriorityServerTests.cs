using StripWolf.Server.Domain;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;

namespace StripWolf.Server.Tests.Server;

/// <summary>The library field backgroundPriority in the admin API, and the priorities the task queue orders by</summary>
public sealed class LibraryPriorityServerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_admin_api_keeps_the_priority_and_the_queue_knows_it()
    {
        using var server = new TestServer();
        using var client = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using (var invalid = await client.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath, backgroundPriority = 2 }, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
        var library = await TestServer.JsonAsync(await client.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Comics", root = server.LibraryPath, backgroundPriority = -1 }, Ct));
        var id = library["id"]!.GetValue<string>();
        Assert.Equal(-1, library["backgroundPriority"]!.GetValue<int>());
        var priorities = server.Services.GetRequiredService<LibraryPriorities>();
        Assert.Equal(LibraryPriority.Low, priorities.Of(id));
        await server.WaitForIdleAsync();

        (await client.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{id}", new { backgroundPriority = 1 }, Ct)).EnsureSuccessStatusCode();
        using (var bad = await client.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{id}", new { backgroundPriority = -5 }, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        }
        library = await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/admin/libraries/{id}", Ct));
        Assert.Equal(1, library["backgroundPriority"]!.GetValue<int>());
        Assert.Equal(LibraryPriority.High, priorities.Of(id));
        // the Komga API stays Komga's: no StripWolf field
        var komga = await TestServer.JsonAsync(await client.GetAsync($"/api/v1/libraries/{id}", Ct));
        Assert.Null(komga["backgroundPriority"]);
        await server.WaitForIdleAsync();

        (await client.DeleteAsync($"/api/v1/libraries/{id}", Ct)).EnsureSuccessStatusCode();
        Assert.Equal(LibraryPriority.Normal, priorities.Of(id));
    }
}
