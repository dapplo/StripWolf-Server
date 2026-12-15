using System.Net;
using System.Net.Http.Headers;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>Poster listing, upload, selection and deletion for books, series, read lists and collections</summary>
public class ThumbnailManagementTests(ScannedServer server) : IClassFixture<ScannedServer>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MultipartFormDataContent Upload(byte[] data, string fileName = "poster.png", string? selected = null)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(data);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", fileName);
        if (selected is not null)
        {
            form.Add(new StringContent(selected), "selected");
        }
        return form;
    }

    [Fact]
    public async Task Series_poster_upload_select_and_delete()
    {
        using var admin = server.Admin();
        var beta = (await server.SeriesAsync("Beta"))["id"]!.GetValue<string>();
        Assert.Empty((await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series/{beta}/thumbnails", Ct))).AsArray());
        var before = (await admin.GetAsync($"/api/stripwolf/v1/series/{beta}/thumbnail", Ct)).Headers.ETag!.Tag;

        var png = CoreTestFiles.Png(210, 300);
        var uploaded = await TestServer.JsonAsync(await admin.PostAsync($"/api/stripwolf/v1/series/{beta}/thumbnails", Upload(png), Ct));
        var id = uploaded["id"]!.GetValue<string>();
        Assert.Equal(beta, uploaded["seriesId"]!.GetValue<string>());
        Assert.Equal("USER_UPLOADED", uploaded["type"]!.GetValue<string>());
        Assert.True(uploaded["selected"]!.GetValue<bool>());
        Assert.Equal("image/png", uploaded["mediaType"]!.GetValue<string>());
        Assert.Equal(210, uploaded["width"]!.GetValue<int>());
        Assert.Equal(300, uploaded["height"]!.GetValue<int>());
        Assert.Equal(png.Length, uploaded["fileSize"]!.GetValue<long>());

        // the series now shows the upload, stored unchanged
        using (var cover = await admin.GetAsync($"/api/stripwolf/v1/series/{beta}/thumbnail", Ct))
        {
            Assert.Equal($"\"{id}\"", cover.Headers.ETag!.Tag);
            Assert.NotEqual(before, cover.Headers.ETag.Tag);
            Assert.Equal("image/png", cover.Content.Headers.ContentType!.MediaType);
            Assert.Equal(png, await cover.Content.ReadAsByteArrayAsync(Ct));
        }
        Assert.Equal(png, await (await admin.GetAsync($"/api/stripwolf/v1/series/{beta}/thumbnails/{id}", Ct)).Content.ReadAsByteArrayAsync(Ct));

        // a second, unselected upload
        var second = await TestServer.JsonAsync(await admin.PostAsync($"/api/stripwolf/v1/series/{beta}/thumbnails", Upload(CoreTestFiles.Jpeg(100, 150), "x.jpg", "false"), Ct));
        Assert.False(second["selected"]!.GetValue<bool>());
        var list = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series/{beta}/thumbnails", Ct))).AsArray();
        Assert.Equal(2, list.Count);

        var secondId = second["id"]!.GetValue<string>();
        Assert.Equal(HttpStatusCode.Accepted, (await admin.PutAsync($"/api/stripwolf/v1/series/{beta}/thumbnails/{secondId}/selected", null, Ct)).StatusCode);
        Assert.Equal($"\"{secondId}\"", (await admin.GetAsync($"/api/stripwolf/v1/series/{beta}/thumbnail", Ct)).Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsync($"/api/stripwolf/v1/series/{beta}/thumbnails/0000000000000/selected", null, Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.Accepted, (await admin.DeleteAsync($"/api/stripwolf/v1/series/{beta}/thumbnails/{secondId}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await admin.DeleteAsync($"/api/stripwolf/v1/series/{beta}/thumbnails/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/stripwolf/v1/series/{beta}/thumbnails/{id}", Ct)).StatusCode);
        // back to the first book's cover
        Assert.Equal(before, (await admin.GetAsync($"/api/stripwolf/v1/series/{beta}/thumbnail", Ct)).Headers.ETag!.Tag);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(server.DataPath, "thumbnails"), $"us-{beta}-*"));
    }

    [Fact]
    public async Task Uploads_are_verified_and_bounded()
    {
        using var admin = server.Admin();
        var beta = (await server.SeriesAsync("Beta"))["id"]!.GetValue<string>();
        var url = $"/api/stripwolf/v1/series/{beta}/thumbnails";

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await admin.PostAsync(url, Upload("<svg xmlns='http://www.w3.org/2000/svg'/>"u8.ToArray(), "x.svg"), Ct)).StatusCode);
        // a PNG signature followed by garbage, and a decompression bomb (a header claiming 400 megapixels) are refused
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await admin.PostAsync(url, Upload([.. CoreTestFiles.Png(1, 1)[..8], .. new byte[64]]), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await admin.PostAsync(url, Upload(CoreTestFiles.PngHeaderOnly(20000, 20000)), Ct)).StatusCode);
        // TIFF decodes but browsers cannot show it
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await admin.PostAsync(url, Upload(TestComics.Tiff(20, 20), "x.tif"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await admin.PostAsync(url, new StringContent("{}", System.Text.Encoding.UTF8, "application/json"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync(url, new MultipartFormDataContent { { new StringContent("true"), "selected" } }, Ct)).StatusCode);

        // over 5 MB: refused while reading (the JSON body limit of 1 MiB does not apply to this endpoint)
        var big = new byte[5 * 1024 * 1024 + 1];
        CoreTestFiles.Png(10, 10).CopyTo(big, 0);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await admin.PostAsync(url, Upload(big), Ct)).StatusCode);

        Assert.Empty((await TestServer.JsonAsync(await admin.GetAsync(url, Ct))).AsArray());
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(server.DataPath, "thumbnails"), $"us-{beta}-*"));

        // only admins upload, and only to what they can see
        using var reader = server.Reader();
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync(url, Upload(CoreTestFiles.Png(10, 10)), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync(url, Ct)).StatusCode);
    }

    [Fact]
    public async Task Empty_read_list_has_no_poster_but_Komga_keeps_its_mosaic()
    {
        using var admin = server.Admin();
        var created = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/readlists", new { name = "Nothing left", bookIds = Array.Empty<string>() }, Ct));
        var id = created["id"]!.GetValue<string>();
        try
        {
            // a black mosaic would look like broken books; the browser shows its empty tile instead
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/stripwolf/v1/readlists/{id}/thumbnail", Ct)).StatusCode);
            using var komga = await admin.GetAsync($"/api/v1/readlists/{id}/thumbnail", Ct);
            Assert.Equal(HttpStatusCode.OK, komga.StatusCode);
            Assert.Equal("image/jpeg", komga.Content.Headers.ContentType!.MediaType);
        }
        finally
        {
            await admin.DeleteAsync($"/api/stripwolf/v1/readlists/{id}", Ct);
        }
    }

    [Fact]
    public async Task Book_read_list_and_collection_posters()
    {
        using var admin = server.Admin();
        var alpha = (await server.SeriesAsync("Alpha Saga"))["id"]!.GetValue<string>();
        var book = (await server.BooksOfAsync(alpha))[0]!["id"]!.GetValue<string>();

        var generated = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{book}/thumbnails", Ct))).AsArray().Single()!;
        Assert.Equal("GENERATED", generated["type"]!.GetValue<string>());
        Assert.Equal(book, generated["bookId"]!.GetValue<string>());
        var generatedId = generated["id"]!.GetValue<string>();
        Assert.Equal("image/jpeg", (await admin.GetAsync($"/api/stripwolf/v1/books/{book}/thumbnails/{generatedId}", Ct)).Content.Headers.ContentType!.MediaType);
        // generated covers cannot be deleted (Komga)
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.DeleteAsync($"/api/stripwolf/v1/books/{book}/thumbnails/{generatedId}", Ct)).StatusCode);

        var readList = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/readlists", Ct)))["content"]![0]!["id"]!.GetValue<string>();
        var mosaic = (await admin.GetAsync($"/api/stripwolf/v1/readlists/{readList}/thumbnail", Ct)).Headers.ETag!.Tag;
        var poster = await TestServer.JsonAsync(await admin.PostAsync($"/api/stripwolf/v1/readlists/{readList}/thumbnails", Upload(CoreTestFiles.Jpeg(70, 100), "p.jpg"), Ct));
        Assert.Equal(readList, poster["readListId"]!.GetValue<string>());
        Assert.Equal($"\"{poster["id"]}\"", (await admin.GetAsync($"/api/stripwolf/v1/readlists/{readList}/thumbnail", Ct)).Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.Accepted, (await admin.DeleteAsync($"/api/stripwolf/v1/readlists/{readList}/thumbnails/{poster["id"]}", Ct)).StatusCode);
        Assert.Equal(mosaic, (await admin.GetAsync($"/api/stripwolf/v1/readlists/{readList}/thumbnail", Ct)).Headers.ETag!.Tag);

        var collection = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/collections", Ct)))["content"]![0]!["id"]!.GetValue<string>();
        var collectionPoster = await TestServer.JsonAsync(await admin.PostAsync($"/api/stripwolf/v1/collections/{collection}/thumbnails", Upload(CoreTestFiles.Png(70, 100)), Ct));
        Assert.Equal(collection, collectionPoster["collectionId"]!.GetValue<string>());
        Assert.Single((await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/collections/{collection}/thumbnails", Ct))).AsArray());
        Assert.Equal("image/png", (await admin.GetAsync($"/api/stripwolf/v1/collections/{collection}/thumbnail", Ct)).Content.Headers.ContentType!.MediaType);

        // the reader cannot list or fetch posters of another library
        using var reader = server.Reader();
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/stripwolf/v1/books/{book}/thumbnails", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/stripwolf/v1/books/{book}/thumbnails/{generatedId}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/stripwolf/v1/collections/{collection}/thumbnails", Ct)).StatusCode);
    }
}
