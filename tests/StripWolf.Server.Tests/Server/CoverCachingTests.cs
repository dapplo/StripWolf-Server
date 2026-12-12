using System.Net;
using System.Net.Http.Json;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// Versioned covers and pages: the DTOs carry <c>thumbnailId</c>; a cover URL with <c>?v=</c> that id, and a page URL with the book's
/// page version, are cacheable for a year; every other URL is revalidated as in Komga (docs/komga-compatibility.md, "Caching").
/// </summary>
public class CoverCachingTests
{
    private const string Immutable = "private, max-age=31536000, immutable";
    private const string Revalidate = "private, max-age=0, must-revalidate";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string CacheControl(HttpResponseMessage response) =>
        response.Headers.NonValidated.TryGetValues("Cache-Control", out var values) ? string.Join(", ", values) : "";

    [Fact]
    public async Task Covers_and_pages_with_the_current_version_are_immutable_others_are_revalidated()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Series"));
        CoreTestFiles.WriteZip(Path.Combine(server.LibraryPath, "Series", "Book 1.cbz"), [("001.jpg", CoreTestFiles.Jpeg(300, 450)), ("002.jpg", CoreTestFiles.Jpeg(300, 450))]);
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/libraries", new { name = "Comics", root = server.LibraryPath, watchForChanges = false }, Ct)).EnsureSuccessStatusCode();
        await server.WaitForIdleAsync();

        var book = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/books", Ct)))["content"]![0]!;
        var bookId = book["id"]!.GetValue<string>();
        var bookThumbnail = book["thumbnailId"]!.GetValue<string>();
        var series = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/series", Ct)))["content"]![0]!;
        var seriesId = series["id"]!.GetValue<string>();
        // the series shows its first book's cover
        Assert.Equal(bookThumbnail, series["thumbnailId"]!.GetValue<string>());
        Assert.Equal(bookThumbnail, (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series/{seriesId}", Ct)))["thumbnailId"]!.GetValue<string>());
        Assert.Equal(bookThumbnail, (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{bookId}", Ct)))["thumbnailId"]!.GetValue<string>());

        using (var versioned = await admin.GetAsync($"/api/stripwolf/v1/books/{bookId}/thumbnail?v={bookThumbnail}", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, versioned.StatusCode);
            Assert.Equal(Immutable, CacheControl(versioned));
        }
        using (var versioned = await admin.GetAsync($"/api/stripwolf/v1/series/{seriesId}/thumbnail?v={bookThumbnail}", Ct))
        {
            Assert.Equal(Immutable, CacheControl(versioned));
        }
        using (var plain = await admin.GetAsync($"/api/stripwolf/v1/books/{bookId}/thumbnail", Ct))
        {
            Assert.Equal(Revalidate, CacheControl(plain));
        }
        using (var stale = await admin.GetAsync($"/api/stripwolf/v1/books/{bookId}/thumbnail?v=1", Ct))
        {
            Assert.Equal(Revalidate, CacheControl(stale));
        }

        // pages: the version is the book's lastModified (Unix seconds) and size, in hex
        var lastModified = DateTimeOffset.Parse(book["lastModified"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeSeconds();
        var version = $"{lastModified:x}-{book["sizeBytes"]!.GetValue<long>():x}";
        using (var page = await admin.GetAsync($"/api/stripwolf/v1/books/{bookId}/pages/2?v={version}", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            Assert.Equal(Immutable, CacheControl(page));
        }
        using (var thumbnail = await admin.GetAsync($"/api/stripwolf/v1/books/{bookId}/pages/2/thumbnail?v={version}", Ct))
        {
            Assert.Equal(Immutable, CacheControl(thumbnail));
        }
        using (var page = await admin.GetAsync($"/api/stripwolf/v1/books/{bookId}/pages/2", Ct))
        {
            Assert.Equal(Revalidate, CacheControl(page));
        }
        using (var page = await admin.GetAsync($"/api/stripwolf/v1/books/{bookId}/pages/2?v=0-0", Ct))
        {
            Assert.Equal(Revalidate, CacheControl(page));
        }
    }

    [Fact]
    public async Task A_book_without_a_cover_has_no_thumbnail_id()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Series"));
        File.WriteAllBytes(Path.Combine(server.LibraryPath, "Series", "Broken.cbz"), [1, 2, 3, 4]);
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/libraries", new { name = "Comics", root = server.LibraryPath, watchForChanges = false }, Ct)).EnsureSuccessStatusCode();
        await server.WaitForIdleAsync();

        var book = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/books", Ct)))["content"]![0]!;
        Assert.Null(book["thumbnailId"]);
        var series = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/series", Ct)))["content"]![0]!;
        Assert.Null(series["thumbnailId"]);
    }
}
