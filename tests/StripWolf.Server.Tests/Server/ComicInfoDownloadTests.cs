using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>CBZ downloads of the StripWolf API carry the book's details in their ComicInfo.xml (docs/comicinfo.md, "ComicInfo.xml in downloads")</summary>
public class ComicInfoDownloadTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ComicInfo? ComicInfoOf(byte[] cbz)
    {
        using var zip = new ZipArchive(new MemoryStream(cbz), ZipArchiveMode.Read);
        var entry = zip.Entries.SingleOrDefault(e => e.FullName == "ComicInfo.xml");
        if (entry is null)
        {
            return null;
        }
        using var stream = entry.Open();
        return ComicInfoParser.Parse(stream);
    }

    [Fact]
    public async Task Details_found_or_edited_after_the_file_was_made_are_in_the_downloaded_CBZ()
    {
        using var server = new TestServer();
        var folder = Path.Combine(server.LibraryPath, "Green Lantern");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "Green Lantern 002.cbz");
        CoreTestFiles.WriteZip(path, [("001.jpg", CoreTestFiles.Jpeg(30, 45)), ("002.jpg", CoreTestFiles.Jpeg(30, 45))]);
        var original = await File.ReadAllBytesAsync(path, Ct);

        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct)).EnsureSuccessStatusCode();
        await server.WaitForIdleAsync();
        var book = Assert.Single((await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray())!;
        var id = book["id"]!.GetValue<string>();

        // nothing beyond what the names say: the file as it is
        Assert.Equal(original, await admin.GetByteArrayAsync($"/api/stripwolf/v1/books/{id}/file", Ct));

        using (var patch = await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{id}/metadata", new
        {
            title = "No Fear", titleLock = true, summary = "Hal Jordan is back.", summaryLock = true,
            authors = new[] { new { name = "Geoff Johns", role = "writer" } }, authorsLock = true,
        }, Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode);
        }

        foreach (var url in new[] { $"/api/stripwolf/v1/books/{id}/file", $"/api/stripwolf/v1/books/{id}/file?rendition=cbz" })
        {
            using var response = await admin.GetAsync(url, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("Green Lantern 002.cbz", response.Content.Headers.ContentDisposition!.FileNameStar);
            var sent = await response.Content.ReadAsByteArrayAsync(Ct);
            Assert.Equal(response.Content.Headers.ContentLength, sent.Length);
            var info = ComicInfoOf(sent);
            Assert.NotNull(info);
            Assert.Equal("No Fear", info.Title);
            Assert.Equal("Hal Jordan is back.", info.Summary);
            Assert.Equal("Geoff Johns", info.Writer);
            Assert.Equal("Green Lantern", info.Series);
            Assert.Equal("2", info.Number);
        }
        // the file on disk is unchanged, ?rendition=original and the Komga API send it byte for byte
        Assert.Equal(original, await File.ReadAllBytesAsync(path, Ct));
        Assert.Equal(original, await admin.GetByteArrayAsync($"/api/stripwolf/v1/books/{id}/file?rendition=original", Ct));
        Assert.Equal(original, await admin.GetByteArrayAsync($"/api/v1/books/{id}/file", Ct));

        // ranges and the ETag follow the details
        using var whole = await admin.GetAsync($"/api/stripwolf/v1/books/{id}/file", Ct);
        var bytes = await whole.Content.ReadAsByteArrayAsync(Ct);
        var etag = whole.Headers.ETag!;
        using (var request = new HttpRequestMessage(HttpMethod.Get, $"/api/stripwolf/v1/books/{id}/file"))
        {
            request.Headers.Range = new RangeHeaderValue(100, 199);
            request.Headers.IfRange = new RangeConditionHeaderValue(etag);
            using var part = await admin.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
            Assert.Equal(bytes.AsSpan(100, 100).ToArray(), await part.Content.ReadAsByteArrayAsync(Ct));
        }
        using (var patch = await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{id}/metadata", new { summary = "Changed.", summaryLock = true }, Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode);
        }
        using var changed = await admin.GetAsync($"/api/stripwolf/v1/books/{id}/file", Ct);
        Assert.NotEqual(etag, changed.Headers.ETag);
        Assert.Equal("Changed.", ComicInfoOf(await changed.Content.ReadAsByteArrayAsync(Ct))!.Summary);
    }
}
