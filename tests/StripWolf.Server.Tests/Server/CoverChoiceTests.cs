using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using StripWolf.Server.Application.Covers;
using StripWolf.Server.Domain;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>Covers a person chooses and the automatic front cover of wrap-around scans (docs/architecture.md, "Covers")</summary>
public class CoverChoiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Rgba32 Back = new(220, 30, 30);
    private static readonly Rgba32 Spine = new(250, 250, 250);
    private static readonly Rgba32 Front = new(30, 30, 220);
    private static readonly Rgba32 Inside = new(30, 200, 30);

    [Fact]
    public async Task A_wrap_around_scan_shows_its_front_cover_and_a_person_can_choose_another_part_or_page()
    {
        using var server = new TestServer();
        var root = server.LibraryPath;
        Directory.CreateDirectory(Path.Combine(root, "Wrap"));
        Directory.CreateDirectory(Path.Combine(root, "Land"));
        // back 640 px, spine 120 px, front 640 px at 1000 px high; inner pages 640 × 1000
        CoreTestFiles.WriteZip(Path.Combine(root, "Wrap", "Wrap 1.cbz"),
            [("01.jpg", WrapAround()), ("02.jpg", CoreTestFiles.Jpeg(640, 1000, Inside)), ("03.jpg", CoreTestFiles.Jpeg(640, 1000, Front)), ("04.jpg", CoreTestFiles.Jpeg(640, 1000, Inside))]);
        CoreTestFiles.WriteZip(Path.Combine(root, "Wrap", "Wrap 2.cbz"),
            [("01.jpg", CoreTestFiles.Jpeg(640, 1000, Front)), ("02.jpg", CoreTestFiles.Jpeg(640, 1000, Inside))]);
        // a landscape album: every page is wide, its cover stays whole
        CoreTestFiles.WriteZip(Path.Combine(root, "Land", "Land 1.cbz"),
            [("01.jpg", WrapAround()), ("02.jpg", CoreTestFiles.Jpeg(1400, 1000, Inside)), ("03.jpg", CoreTestFiles.Jpeg(1400, 1000, Inside))]);

        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root }, Ct)).EnsureSuccessStatusCode();
        await server.WaitForIdleAsync();
        var books = await BookIdsAsync(admin);
        var series = await SeriesIdsAsync(admin);
        var wrap = books["Wrap 1"];

        // automatic: the front cover alone, the strip as wide as an inner page at the cover's height (no spine, no back)
        var (cover, color) = await CoverAsync(admin, $"/api/stripwolf/v1/books/{wrap}");
        Assert.True(cover.Height > cover.Width, $"{cover.Width}x{cover.Height}");
        Assert.True(IsClose(color, Front), color.ToString());
        var state = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{wrap}/cover", Ct));
        Assert.Equal((1, "AUTOMATIC"), (state["page"]!.GetValue<int>(), state["mode"]!.GetValue<string>()));
        Assert.Equal(640.0 / 1400, state["crop"]!["width"]!.GetValue<double>(), 3);
        Assert.Equal(1 - 640.0 / 1400, state["crop"]!["left"]!.GetValue<double>(), 3);
        Assert.Equal(state["crop"]!.ToJsonString(), state["automaticCrop"]!.ToJsonString());
        // the landscape album and an upright first page stay whole
        Assert.True((await CoverAsync(admin, $"/api/stripwolf/v1/books/{books["Land 1"]}")).Size.Width > 250);
        Assert.Null((await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{books["Wrap 2"]}/cover", Ct)))["crop"]);
        // the automatic choice of another page, before choosing it
        Assert.Null((await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{wrap}/cover?page=3", Ct)))["automaticCrop"]);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/stripwolf/v1/books/{wrap}/cover?page=9", Ct)).StatusCode);

        // the whole page, chosen: it stays after a new analysis of the book
        state = await PutAsync(admin, $"/api/stripwolf/v1/books/{wrap}/cover", new { page = 1, mode = "WHOLE_PAGE" });
        Assert.Equal("WHOLE_PAGE", state["mode"]!.GetValue<string>());
        Assert.Null(state["crop"]);
        Assert.True((await CoverAsync(admin, $"/api/stripwolf/v1/books/{wrap}")).Size.Width > 250);
        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync($"/api/stripwolf/v1/admin/series/{series["Wrap"]}/analyze", null, Ct)).StatusCode);
        await server.WaitForIdleAsync();
        Assert.True((await CoverAsync(admin, $"/api/stripwolf/v1/books/{wrap}")).Size.Width > 250);

        // a part of the page: the back cover
        state = await PutAsync(admin, $"/api/stripwolf/v1/books/{wrap}/cover", new { page = 1, mode = "CROP", crop = new { left = 0.0, top = 0.0, width = 0.45, height = 1.0 } });
        Assert.Equal(("CROP", 0.45), (state["mode"]!.GetValue<string>(), state["crop"]!["width"]!.GetValue<double>()));
        Assert.True(IsClose((await CoverAsync(admin, $"/api/stripwolf/v1/books/{wrap}")).Color, Back));

        // another page: it becomes the front cover (a page type that wins over ComicInfo's), the first page loses that role
        state = await PutAsync(admin, $"/api/stripwolf/v1/books/{wrap}/cover", new { page = 3, mode = "AUTOMATIC" });
        Assert.Equal((3, "AUTOMATIC"), (state["page"]!.GetValue<int>(), state["mode"]!.GetValue<string>()));
        var pages = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{wrap}/pages", Ct))).AsArray();
        Assert.Equal("FrontCover", pages[2]!["type"]?.GetValue<string>());
        var (third, thirdColor) = await CoverAsync(admin, $"/api/stripwolf/v1/books/{wrap}");
        Assert.True(third.Height > third.Width && IsClose(thirdColor, Front));

        // an uploaded poster is shown until a page is chosen again
        await UploadAsync(admin, $"/api/stripwolf/v1/books/{wrap}", CoreTestFiles.Png(100, 150, Inside));
        Assert.True(IsClose((await CoverAsync(admin, $"/api/stripwolf/v1/books/{wrap}")).Color, Inside));
        await PutAsync(admin, $"/api/stripwolf/v1/books/{wrap}/cover", new { page = 1, mode = "AUTOMATIC" });
        Assert.True(IsClose((await CoverAsync(admin, $"/api/stripwolf/v1/books/{wrap}")).Color, Front));
        var posters = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{wrap}/thumbnails", Ct))).AsArray();
        Assert.Equal(2, posters.Count);

        // refused: a crop outside the page or too small, an unknown mode, a page the book does not have
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/stripwolf/v1/books/{wrap}/cover",
            new { page = 1, mode = "CROP", crop = new { left = 0.8, top = 0.0, width = 0.5, height = 1.0 } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/stripwolf/v1/books/{wrap}/cover",
            new { page = 1, mode = "CROP", crop = new { left = 0.0, top = 0.0, width = 0.01, height = 1.0 } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/stripwolf/v1/books/{wrap}/cover", new { page = 1, mode = "HALF" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync($"/api/stripwolf/v1/books/{wrap}/cover", new { page = 9, mode = "AUTOMATIC" }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Covers_made_before_the_automatic_crop_are_cropped_by_the_background_task()
    {
        using var server = new TestServer();
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Wrap"));
        CoreTestFiles.WriteZip(Path.Combine(server.LibraryPath, "Wrap", "Wrap 1.cbz"),
            [("01.jpg", WrapAround()), ("02.jpg", CoreTestFiles.Jpeg(640, 1000, Inside)), ("03.jpg", CoreTestFiles.Jpeg(640, 1000, Inside))]);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var libraryId = (await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct)))["id"]!.GetValue<string>();
        await server.WaitForIdleAsync();
        var wrap = (await BookIdsAsync(admin))["Wrap 1"];

        // a whole-page cover as an older version made it: chosen once, then the choice is gone
        await PutAsync(admin, $"/api/stripwolf/v1/books/{wrap}/cover", new { page = 1, mode = "WHOLE_PAGE" });
        var thumbnails = server.Services.GetRequiredService<IThumbnailRepository>();
        Assert.True(await thumbnails.SetBookCoverSettingAsync(wrap, false, null, Ct));
        Assert.Equal([wrap], await thumbnails.ListWideCoversAsync(libraryId, null, 10, Ct));

        await server.Services.GetRequiredService<CoverService>().CropWideCoversAsync(libraryId, null, Ct);
        var (cover, color) = await CoverAsync(admin, $"/api/stripwolf/v1/books/{wrap}");
        Assert.True(cover.Height > cover.Width && IsClose(color, Front));
        Assert.Empty(await thumbnails.ListWideCoversAsync(libraryId, null, 10, Ct));
    }

    [Fact]
    public async Task A_landscape_album_is_looked_at_once_and_again_only_when_its_cover_is_made_again()
    {
        using var server = new TestServer();
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Album"));
        CoreTestFiles.WriteZip(Path.Combine(server.LibraryPath, "Album", "Album 1.cbz"),
            [("01.jpg", CoreTestFiles.Jpeg(1000, 700, Front)), ("02.jpg", CoreTestFiles.Jpeg(1000, 700, Inside)), ("03.jpg", CoreTestFiles.Jpeg(1000, 700, Inside))]);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var libraryId = (await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct)))["id"]!.GetValue<string>();
        await server.WaitForIdleAsync();
        var album = (await BookIdsAsync(admin))["Album 1"];
        var thumbnails = server.Services.GetRequiredService<IThumbnailRepository>();
        var covers = server.Services.GetRequiredService<CoverService>();
        var library = (await server.Services.GetRequiredService<ILibraryRepository>().GetAsync(libraryId, LibraryAccess.All, Ct))!;

        // looked at after the scan: the cover stays whole and nothing is left to queue at the next start
        Assert.True((await CoverAsync(admin, $"/api/stripwolf/v1/books/{album}")).Size.Width > 250);
        Assert.False(await covers.HasWideCoversAsync(library, Ct));

        // another cover: looked at once more
        await PutAsync(admin, $"/api/stripwolf/v1/books/{album}/cover", new { page = 1, mode = "AUTOMATIC" });
        Assert.Equal([album], await thumbnails.ListWideCoversAsync(libraryId, null, 10, Ct));
        await covers.CropWideCoversAsync(libraryId, null, Ct);
        Assert.False(await covers.HasWideCoversAsync(library, Ct));

        // another cover page
        await thumbnails.SetWideCoverCheckedAsync(album, 2, Ct);
        Assert.True(await covers.HasWideCoversAsync(library, Ct));
    }

    [Fact]
    public async Task Many_books_go_back_to_the_automatic_cover_at_once()
    {
        using var server = new TestServer();
        var root = server.LibraryPath;
        Directory.CreateDirectory(Path.Combine(root, "Wrap"));
        Directory.CreateDirectory(Path.Combine(root, "Solo"));
        CoreTestFiles.WriteZip(Path.Combine(root, "Wrap", "Wrap 1.cbz"),
            [("01.jpg", WrapAround()), ("02.jpg", CoreTestFiles.Jpeg(640, 1000, Inside)), ("03.jpg", CoreTestFiles.Jpeg(640, 1000, Inside))]);
        CoreTestFiles.WriteZip(Path.Combine(root, "Wrap", "Wrap 2.cbz"),
            [("01.jpg", WrapAround()), ("02.jpg", CoreTestFiles.Jpeg(640, 1000, Inside)), ("03.jpg", CoreTestFiles.Jpeg(640, 1000, Inside))]);
        CoreTestFiles.WriteZip(Path.Combine(root, "Solo", "Solo 1.cbz"),
            [("01.jpg", WrapAround()), ("02.jpg", CoreTestFiles.Jpeg(640, 1000, Inside)), ("03.jpg", CoreTestFiles.Jpeg(640, 1000, Inside))]);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root }, Ct)).EnsureSuccessStatusCode();
        await server.WaitForIdleAsync();
        var books = await BookIdsAsync(admin);
        var series = await SeriesIdsAsync(admin);

        // chosen by hand: the back cover of each, and an uploaded poster on one
        foreach (var id in books.Values)
        {
            await PutAsync(admin, $"/api/stripwolf/v1/books/{id}/cover", new { page = 1, mode = "CROP", crop = new { left = 0.0, top = 0.0, width = 0.45, height = 1.0 } });
        }
        await UploadAsync(admin, $"/api/stripwolf/v1/books/{books["Wrap 2"]}", CoreTestFiles.Png(100, 150, Inside));

        // a series and a book: all three books, an unknown id is skipped
        var response = await admin.PostAsJsonAsync("/api/stripwolf/v1/covers/automatic",
            new { seriesIds = new[] { series["Wrap"], "0NOSUCHSERIES" }, bookIds = new[] { books["Solo 1"], books["Wrap 1"] } }, Ct);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(3, (await TestServer.JsonAsync(response))["books"]!.GetValue<int>());
        await server.WaitForIdleAsync();
        foreach (var id in books.Values)
        {
            var state = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{id}/cover", Ct));
            Assert.Equal("AUTOMATIC", state["mode"]!.GetValue<string>());
            var (cover, color) = await CoverAsync(admin, $"/api/stripwolf/v1/books/{id}");
            Assert.True(cover.Height > cover.Width && IsClose(color, Front), $"{id}: {cover.Width}x{cover.Height} {color}");
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/stripwolf/v1/covers/automatic", new { bookIds = Array.Empty<string>() }, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_series_shows_the_cover_of_the_book_a_person_chose_until_a_poster_is_chosen()
    {
        using var server = new TestServer();
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Saga"));
        CoreTestFiles.WriteZip(Path.Combine(server.LibraryPath, "Saga", "Saga 1.cbz"), [("01.jpg", CoreTestFiles.Jpeg(640, 1000, Back))]);
        CoreTestFiles.WriteZip(Path.Combine(server.LibraryPath, "Saga", "Saga 2.cbz"), [("01.jpg", CoreTestFiles.Jpeg(640, 1000, Front))]);
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Other"));
        CoreTestFiles.WriteZip(Path.Combine(server.LibraryPath, "Other", "Other 1.cbz"), [("01.jpg", CoreTestFiles.Jpeg(640, 1000, Inside))]);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct)).EnsureSuccessStatusCode();
        await server.WaitForIdleAsync();
        var books = await BookIdsAsync(admin);
        var saga = (await SeriesIdsAsync(admin))["Saga"];
        var path = $"/api/stripwolf/v1/series/{saga}";

        // the library's rule (the first book) until a person chooses the second one
        Assert.True(IsClose((await CoverAsync(admin, path)).Color, Back));
        Assert.Null((await TestServer.JsonAsync(await admin.GetAsync(path + "/cover", Ct)))["bookId"]);
        Assert.Equal(books["Saga 2"], (await PutAsync(admin, path + "/cover", new { bookId = books["Saga 2"] }))["bookId"]!.GetValue<string>());
        Assert.True(IsClose((await CoverAsync(admin, path)).Color, Front));
        var listed = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series/{saga}", Ct)))["thumbnailId"]!.GetValue<string>();
        Assert.Equal(listed, (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{books["Saga 2"]}", Ct)))["thumbnailId"]!.GetValue<string>());
        // a book of another series is refused
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync(path + "/cover", new { bookId = books["Other 1"] }, Ct)).StatusCode);

        // an uploaded poster replaces the chosen book; going back to automatic puts the poster aside (it stays offered)
        await UploadAsync(admin, path, CoreTestFiles.Png(100, 150, Inside));
        Assert.True(IsClose((await CoverAsync(admin, path)).Color, Inside));
        Assert.Null((await TestServer.JsonAsync(await admin.GetAsync(path + "/cover", Ct)))["bookId"]);
        await PutAsync(admin, path + "/cover", new { bookId = (string?)null });
        Assert.True(IsClose((await CoverAsync(admin, path)).Color, Back));
        var poster = Assert.Single((await TestServer.JsonAsync(await admin.GetAsync(path + "/thumbnails", Ct))).AsArray());
        Assert.False(poster!["selected"]!.GetValue<bool>());

        // a chosen book wins over a cover.jpg that turns up later
        await PutAsync(admin, path + "/cover", new { bookId = books["Saga 2"] });
        File.WriteAllBytes(Path.Combine(server.LibraryPath, "Saga", "cover.jpg"), CoreTestFiles.Jpeg(400, 600, Spine));
        var libraryId = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series/{saga}", Ct)))["libraryId"]!.GetValue<string>();
        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct)).StatusCode);
        await server.WaitForIdleAsync();
        Assert.True(IsClose((await CoverAsync(admin, path)).Color, Front));
        // back to automatic: the image next to the files shows
        await PutAsync(admin, path + "/cover", new { bookId = (string?)null });
        Assert.True(IsClose((await CoverAsync(admin, path)).Color, Spine));
    }

    [Fact]
    public async Task A_cover_wider_than_its_inner_pages_is_cut_at_the_spine_fold_and_remembered()
    {
        using var server = new TestServer();
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Wide"));
        // back 700, spine 60, front 700 px at 1000 px high, but the inner pages are trimmed to 640 × 1000
        CoreTestFiles.WriteZip(Path.Combine(server.LibraryPath, "Wide", "Wide 1.cbz"),
            [("01.jpg", WrapAround(1460, 700, 760)), ("02.jpg", CoreTestFiles.Jpeg(640, 1000, Inside)), ("03.jpg", CoreTestFiles.Jpeg(640, 1000, Inside))]);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct)).EnsureSuccessStatusCode();
        await server.WaitForIdleAsync();
        var wide = (await BookIdsAsync(admin))["Wide 1"];

        // the size rule alone would take 640 of 1460 pixels; the fold makes it the whole front cover of 700
        var state = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{wide}/cover", Ct));
        Assert.Equal("AUTOMATIC", state["mode"]!.GetValue<string>());
        Assert.Equal(760.0 / 1460, state["crop"]!["left"]!.GetValue<double>(), 2);
        Assert.Equal(700.0 / 1460, state["crop"]!["width"]!.GetValue<double>(), 2);
        var (cover, color) = await CoverAsync(admin, $"/api/stripwolf/v1/books/{wide}");
        Assert.True(IsClose(color, Front), color.ToString());
        Assert.Equal(0.7, cover.Width / (double)cover.Height, 1);
        Assert.Equal(state["crop"]!.ToJsonString(), state["automaticCrop"]!.ToJsonString());

        // a cover cropped before the fold was looked for is made again by the background task, which finds the fold
        var libraryId = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{wide}", Ct)))["libraryId"]!.GetValue<string>();
        var thumbnails = server.Services.GetRequiredService<IThumbnailRepository>();
        await thumbnails.SetBookCoverFoldAsync(wide, 1, null, Ct);
        Assert.Equal([wide], await thumbnails.ListWideCoversAsync(libraryId, null, 10, Ct));
        await server.Services.GetRequiredService<CoverService>().CropWideCoversAsync(libraryId, null, Ct);
        Assert.Empty(await thumbnails.ListWideCoversAsync(libraryId, null, 10, Ct));
        Assert.Equal(760.0 / 1460, (await thumbnails.GetBookCoverSettingAsync(wide, Ct))!.Fold!.Left, 2);
    }

    /// <summary>A 1400 × 1000 wrap-around scan: back cover (640 px), spine (120 px), front cover (640 px)</summary>
    private static byte[] WrapAround() => WrapAround(1400, 640, 760);

    /// <summary>A wrap-around scan <paramref name="width"/> × 1000: back cover up to <paramref name="spineFrom"/>, the spine up to
    /// <paramref name="spineTo"/>, then the front cover</summary>
    private static byte[] WrapAround(int width, int spineFrom, int spineTo)
    {
        using var image = new Image<Rgba32>(width, 1000, Back);
        image.ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                var row = rows.GetRowSpan(y);
                row[spineFrom..spineTo].Fill(Spine);
                row[spineTo..].Fill(Front);
            }
        });
        using var stream = new MemoryStream();
        image.SaveAsJpeg(stream);
        return stream.ToArray();
    }

    /// <summary>The cover a book or series shows: its size and its average colour (a cropped-in spine or back would shift it)</summary>
    private static async Task<(Size Size, Rgba32 Color)> CoverAsync(HttpClient client, string owner)
    {
        using var response = await client.GetAsync(owner + "/thumbnail", Ct);
        response.EnsureSuccessStatusCode();
        using var image = Image.Load<Rgba32>(await response.Content.ReadAsByteArrayAsync(Ct));
        long r = 0, g = 0, b = 0;
        image.ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                foreach (var pixel in rows.GetRowSpan(y))
                {
                    r += pixel.R;
                    g += pixel.G;
                    b += pixel.B;
                }
            }
        });
        var n = (long)image.Width * image.Height;
        return (image.Size, new Rgba32((byte)(r / n), (byte)(g / n), (byte)(b / n)));
    }

    private static bool IsClose(Rgba32 actual, Rgba32 expected) =>
        Math.Abs(actual.R - expected.R) < 25 && Math.Abs(actual.G - expected.G) < 25 && Math.Abs(actual.B - expected.B) < 25;

    private static async Task<JsonNode> PutAsync(HttpClient client, string url, object body)
    {
        using var response = await client.PutAsJsonAsync(url, body, Ct);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        return await TestServer.JsonAsync(response);
    }

    private static async Task UploadAsync(HttpClient client, string owner, byte[] png)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(png) { Headers = { ContentType = new MediaTypeHeaderValue("image/png") } }, "file", "poster.png");
        (await client.PostAsync(owner + "/thumbnails", form, Ct)).EnsureSuccessStatusCode();
    }

    private static async Task<Dictionary<string, string>> SeriesIdsAsync(HttpClient admin) =>
        (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/series?unpaged=true", Ct)))["content"]!.AsArray()
        .ToDictionary(s => s!["name"]!.GetValue<string>(), s => s!["id"]!.GetValue<string>());

    private static async Task<Dictionary<string, string>> BookIdsAsync(HttpClient admin) =>
        (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray()
        .ToDictionary(b => b!["name"]!.GetValue<string>(), b => b!["id"]!.GetValue<string>());
}
