using System.Net.Http.Json;
using System.Text.Json.Nodes;
using SixLabors.ImageSharp;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// The cover box (StripWolf:ThumbnailWidth/ThumbnailHeight, default 300 × 300 like Komga) and the regeneration of generated covers
/// after it changed (<c>meta.cover_box</c>, docs/architecture.md "Configuration").
/// </summary>
public class CoverSizeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Covers_fit_300x300_and_are_made_again_when_the_box_changes()
    {
        string key, bookId;
        JsonNode before;
        var first = new TestServer();
        first.Settings["StripWolf:ThumbnailHeight"] = "400";
        TestComics.WriteLibrary(first.LibraryPath);
        using (var admin = first.WithApiKey(key = await UploadServer.ClaimAndKeyAsync(first)))
        {
            var libraryId = (await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/v1/libraries", new { name = "Comics", root = first.LibraryPath }, Ct)))["id"]!.GetValue<string>();
            await first.WaitForIdleAsync();
            var books = (await TestServer.JsonAsync(await admin.GetAsync($"/api/v1/books?library_id={libraryId}&unpaged=true", Ct)))["content"]!.AsArray();
            bookId = books.First(book => book!["media"]!["status"]!.GetValue<string>() == "READY")!["id"]!.GetValue<string>();
            before = Generated(await TestServer.JsonAsync(await admin.GetAsync($"/api/v1/books/{bookId}/thumbnails", Ct)));
            // the test pages are 400 × 600
            Assert.Equal((267, 400), (before["width"]!.GetValue<int>(), before["height"]!.GetValue<int>()));
        }

        // back to the default box: the restart regenerates the covers in the background
        first.Settings.Remove("StripWolf:ThumbnailHeight");
        using var second = await first.RestartAsync();
        using var client = second.WithApiKey(key);
        await second.WaitForIdleAsync();
        var after = Generated(await TestServer.JsonAsync(await client.GetAsync($"/api/v1/books/{bookId}/thumbnails", Ct)));
        Assert.Equal((200, 300), (after["width"]!.GetValue<int>(), after["height"]!.GetValue<int>()));
        Assert.NotEqual(before["id"]!.GetValue<string>(), after["id"]!.GetValue<string>());
        var bytes = await client.GetByteArrayAsync($"/api/v1/books/{bookId}/thumbnail", Ct);
        var info = Image.Identify(bytes);
        Assert.Equal((200, 300), (info.Width, info.Height));
        Assert.Single(Directory.GetFiles(Path.Combine(second.DataPath, "thumbnails"), $"b-{bookId}-*"));

        // recorded: a further restart does not make them again
        using var third = await second.RestartAsync();
        using var client3 = third.WithApiKey(key);
        await third.WaitForIdleAsync();
        var again = Generated(await TestServer.JsonAsync(await client3.GetAsync($"/api/v1/books/{bookId}/thumbnails", Ct)));
        Assert.Equal(after["id"]!.GetValue<string>(), again["id"]!.GetValue<string>());
    }

    private static JsonNode Generated(JsonNode list) => list.AsArray().First(thumbnail => thumbnail!["type"]!.GetValue<string>() == "GENERATED")!;
}
