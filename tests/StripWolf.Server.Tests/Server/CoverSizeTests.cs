using System.Net.Http.Json;
using System.Text.Json.Nodes;
using SixLabors.ImageSharp;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// The cover box (StripWolf:ThumbnailWidth/ThumbnailHeight, default 300 × 300 like Komga) applies to covers generated from then on;
/// stored covers of another size are kept and served unchanged (docs/architecture.md "Storage").
/// </summary>
public class CoverSizeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Covers_of_an_older_size_are_kept_next_to_new_300x300_covers()
    {
        string key, libraryId, oldBookId;
        JsonNode oldCover;
        byte[] oldBytes;
        var first = new TestServer();
        first.Settings["StripWolf:ThumbnailHeight"] = "400";
        TestComics.WriteLibrary(first.LibraryPath);
        using (var admin = first.WithApiKey(key = await UploadServer.ClaimAndKeyAsync(first)))
        {
            libraryId = (await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/libraries", new { name = "Comics", root = first.LibraryPath }, Ct)))["id"]!.GetValue<string>();
            await first.WaitForIdleAsync();
            oldBookId = await BookIdAsync(admin, libraryId, "Alpha 001");
            oldCover = Generated(await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{oldBookId}/thumbnails", Ct)));
            // the test pages are 400 × 600
            Assert.Equal((267, 400), (oldCover["width"]!.GetValue<int>(), oldCover["height"]!.GetValue<int>()));
            oldBytes = await admin.GetByteArrayAsync($"/api/stripwolf/v1/books/{oldBookId}/thumbnail", Ct);
        }

        // back to the default box: nothing is remade; a new book gets a 300 × 300 cover
        first.Settings.Remove("StripWolf:ThumbnailHeight");
        var second = await first.RestartAsync();
        string newBookId;
        byte[] newBytes;
        using (var admin = second.WithApiKey(key))
        {
            await second.WaitForIdleAsync();
            Directory.CreateDirectory(Path.Combine(second.LibraryPath, "Delta"));
            CoreTestFiles.WriteZip(Path.Combine(second.LibraryPath, "Delta", "Delta 1.cbz"), [("1.jpg", CoreTestFiles.Jpeg(400, 600))]);
            (await admin.PostAsync($"/api/stripwolf/v1/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
            await second.WaitForIdleAsync();
            newBookId = await BookIdAsync(admin, libraryId, "Delta 1");
            newBytes = await admin.GetByteArrayAsync($"/api/stripwolf/v1/books/{newBookId}/thumbnail", Ct);
            var info = Image.Identify(newBytes);
            Assert.Equal((200, 300), (info.Width, info.Height));
        }

        // another restart: both sizes are still there and served as stored, each with its own ETag
        using var third = await second.RestartAsync();
        using var client = third.WithApiKey(key);
        await third.WaitForIdleAsync();
        foreach (var (bookId, bytes, size) in new[] { (oldBookId, oldBytes, (267, 400)), (newBookId, newBytes, (200, 300)) })
        {
            var cover = Generated(await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/books/{bookId}/thumbnails", Ct)));
            Assert.Equal(size, (cover["width"]!.GetValue<int>(), cover["height"]!.GetValue<int>()));
            using var response = await client.GetAsync($"/api/stripwolf/v1/books/{bookId}/thumbnail", Ct);
            response.EnsureSuccessStatusCode();
            Assert.Equal("\"" + cover["id"]!.GetValue<string>() + "\"", response.Headers.ETag?.Tag);
            Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync(Ct));
        }
        var unchanged = Generated(await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/books/{oldBookId}/thumbnails", Ct)));
        Assert.Equal(oldCover["id"]!.GetValue<string>(), unchanged["id"]!.GetValue<string>());
    }

    private static async Task<string> BookIdAsync(HttpClient client, string libraryId, string name)
    {
        var books = (await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/books?library_id={libraryId}&unpaged=true", Ct)))["content"]!.AsArray();
        return books.First(book => book!["name"]!.GetValue<string>() == name)!["id"]!.GetValue<string>();
    }

    private static JsonNode Generated(JsonNode list) => list.AsArray().First(thumbnail => thumbnail!["type"]!.GetValue<string>() == "GENERATED")!;
}
