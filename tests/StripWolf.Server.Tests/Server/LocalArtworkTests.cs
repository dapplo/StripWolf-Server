using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using SixLabors.ImageSharp;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>Komga's "import local artwork": cover files next to the books become SIDECAR thumbnails (docs/architecture.md "Local artwork")</summary>
public class LocalArtworkTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Artwork_files_become_resized_sidecar_covers_and_follow_the_files()
    {
        using var server = new TestServer();
        var root = server.LibraryPath;
        TestComics.WriteLibrary(root);
        var alpha = Path.Combine(root, "Alpha");
        File.WriteAllBytes(Path.Combine(alpha, "cover.png"), CoreTestFiles.Png(1200, 1800));
        File.WriteAllBytes(Path.Combine(alpha, "Alpha 001.jpg"), CoreTestFiles.Jpeg(400, 600));
        File.WriteAllBytes(Path.Combine(alpha, "Alpha 001-2.jpg"), CoreTestFiles.Jpeg(600, 600));
        File.WriteAllBytes(Path.Combine(alpha, "Alpha 0010.jpg"), CoreTestFiles.Jpeg(600, 600));
        // a PNG named .jpg is fine (the type comes from the bytes); text named cover.jpg is not
        File.WriteAllBytes(Path.Combine(root, "Lonely.jpg"), CoreTestFiles.Png(900, 300));
        File.WriteAllBytes(Path.Combine(root, "cover.jpg"), CoreTestFiles.Jpeg(300, 300));
        File.WriteAllText(Path.Combine(root, "Beta", "cover.jpg"), "not an image at all");
        Directory.CreateDirectory(Path.Combine(server.OtherLibraryPath, "Gamma"));
        CoreTestFiles.WriteZip(Path.Combine(server.OtherLibraryPath, "Gamma", "Gamma 1.cbz"), [("1.jpg", CoreTestFiles.Jpeg(300, 450))]);
        File.WriteAllBytes(Path.Combine(server.OtherLibraryPath, "Gamma", "cover.jpg"), CoreTestFiles.Jpeg(300, 450));

        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var libraryId = (await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root }, Ct)))["id"]!.GetValue<string>();
        Assert.True((await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/libraries/{libraryId}", Ct)))["importLocalArtwork"]!.GetValue<bool>());
        var otherId = (await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries",
            new { name = "Other", root = server.OtherLibraryPath, importLocalArtwork = false }, Ct)))["id"]!.GetValue<string>();
        await server.WaitForIdleAsync();

        var series = await SeriesIdsAsync(admin);
        var books = await BookIdsAsync(admin);

        // series artwork: resized to the cover box (1200 × 1800 → 200 × 300), selected, served with its id as ETag
        var alphaCover = Assert.Single(await ThumbnailsAsync(admin, $"/api/stripwolf/v1/series/{series["Alpha"]}"));
        Assert.Equal(("SIDECAR", true, 200, 300), Describe(alphaCover));
        Assert.Equal("image/jpeg", alphaCover["mediaType"]!.GetValue<string>());
        using (var served = await admin.GetAsync($"/api/stripwolf/v1/series/{series["Alpha"]}/thumbnail", Ct))
        {
            served.EnsureSuccessStatusCode();
            Assert.Equal("\"" + Id(alphaCover) + "\"", served.Headers.ETag?.Tag);
            var image = Image.Identify(await served.Content.ReadAsByteArrayAsync(Ct));
            Assert.Equal((200, 300), (image.Width, image.Height));
            Assert.True(served.Content.Headers.ContentLength < 100_000);
        }
        using (var revalidate = new HttpRequestMessage(HttpMethod.Get, $"/api/stripwolf/v1/series/{series["Alpha"]}/thumbnail"))
        {
            revalidate.Headers.IfNoneMatch.Add(new EntityTagHeaderValue("\"" + Id(alphaCover) + "\""));
            Assert.Equal(HttpStatusCode.NotModified, (await admin.SendAsync(revalidate, Ct)).StatusCode);
        }

        // book artwork: "Alpha 001.jpg" (selected over the generated cover) and "Alpha 001-2.jpg"; "Alpha 0010.jpg" belongs to no book
        var first = await ThumbnailsAsync(admin, $"/api/stripwolf/v1/books/{books["Alpha 001"]}");
        Assert.Equal(3, first.Count);
        Assert.Equal(("SIDECAR", true, 200, 300), Describe(Selected(first)));
        Assert.Contains(first, t => Describe(t) == ("SIDECAR", false, 300, 300));
        Assert.Contains(first, t => Describe(t) == ("GENERATED", false, 200, 300));
        Assert.Equal(Id(Selected(first)), (await admin.GetAsync($"/api/stripwolf/v1/books/{books["Alpha 001"]}/thumbnail", Ct)).Headers.ETag?.Tag.Trim('"'));
        Assert.Equal("GENERATED", Selected(await ThumbnailsAsync(admin, $"/api/stripwolf/v1/books/{books["Alpha 002"]}"))["type"]!.GetValue<string>());

        // one-shots get book artwork but no series artwork; files that are not images are not used; the option off imports nothing
        Assert.Equal(("SIDECAR", true, 300, 100), Describe(Selected(await ThumbnailsAsync(admin, $"/api/stripwolf/v1/books/{books["Lonely"]}"))));
        Assert.Empty(await ThumbnailsAsync(admin, $"/api/stripwolf/v1/series/{series["Lonely"]}"));
        Assert.Empty(await ThumbnailsAsync(admin, $"/api/stripwolf/v1/series/{series["Beta"]}"));
        Assert.Empty(await ThumbnailsAsync(admin, $"/api/stripwolf/v1/series/{series["Gamma"]}"));
        Assert.All(await ThumbnailsAsync(admin, $"/api/stripwolf/v1/books/{books["Gamma 1"]}"), t => Assert.Equal("GENERATED", t["type"]!.GetValue<string>()));

        // local artwork cannot be deleted through the API (Komga: only uploaded posters)
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.DeleteAsync($"/api/stripwolf/v1/series/{series["Alpha"]}/thumbnails/{Id(alphaCover)}", Ct)).StatusCode);

        // an unchanged rescan writes nothing and opens no image: the cover file now holds garbage of the same size and time,
        // which would be refused (and its cover removed) if the scan read it
        var cursor = await CursorAsync(admin);
        var coverPath = Path.Combine(alpha, "cover.png");
        var time = File.GetLastWriteTimeUtc(coverPath);
        File.WriteAllBytes(coverPath, new byte[new FileInfo(coverPath).Length]);
        File.SetLastWriteTimeUtc(coverPath, time);
        await ScanAsync(server, admin, libraryId);
        var quiet = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/sync?since={cursor}", Ct));
        Assert.Empty(quiet["series"]!.AsArray());
        Assert.Empty(quiet["books"]!.AsArray());
        Assert.Equal(Id(alphaCover), Id(Assert.Single(await ThumbnailsAsync(admin, $"/api/stripwolf/v1/series/{series["Alpha"]}"))));

        // a metadata refresh re-reads local artwork whatever its size and time (as Komga): the garbage is refused, the cover goes
        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync($"/api/stripwolf/v1/admin/series/{series["Alpha"]}/metadata/refresh", null, Ct)).StatusCode);
        await server.WaitForIdleAsync();
        Assert.Empty(await ThumbnailsAsync(admin, $"/api/stripwolf/v1/series/{series["Alpha"]}"));

        // a changed file (new time) is imported again, with a new id (ETag); the sync reports the series
        cursor = await CursorAsync(admin);
        File.WriteAllBytes(coverPath, CoreTestFiles.Png(600, 600));
        File.SetLastWriteTimeUtc(coverPath, time.AddMinutes(5));
        await ScanAsync(server, admin, libraryId);
        var changed = Assert.Single(await ThumbnailsAsync(admin, $"/api/stripwolf/v1/series/{series["Alpha"]}"));
        Assert.Equal(("SIDECAR", true, 300, 300), Describe(changed));
        Assert.NotEqual(Id(alphaCover), Id(changed));
        var report = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/sync?since={cursor}", Ct));
        Assert.Contains(report["series"]!.AsArray(), s => s!["id"]!.GetValue<string>() == series["Alpha"]);

        // the selected artwork file disappears: the book's other artwork takes over, then the generated cover
        cursor = await CursorAsync(admin);
        File.Delete(Path.Combine(alpha, "Alpha 001.jpg"));
        await ScanAsync(server, admin, libraryId);
        var left = await ThumbnailsAsync(admin, $"/api/stripwolf/v1/books/{books["Alpha 001"]}");
        Assert.Equal(2, left.Count);
        Assert.Equal(("SIDECAR", true, 300, 300), Describe(Selected(left)));
        report = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/sync?since={cursor}", Ct));
        Assert.Contains(report["books"]!.AsArray(), b => b!["id"]!.GetValue<string>() == books["Alpha 001"]);
        File.Delete(Path.Combine(alpha, "Alpha 001-2.jpg"));
        await ScanAsync(server, admin, libraryId);
        Assert.Equal("GENERATED", Describe(Assert.Single(await ThumbnailsAsync(admin, $"/api/stripwolf/v1/books/{books["Alpha 001"]}"))).Item1);

        // an uploaded poster the admin selected stays selected when artwork appears (Komga: IF_NONE_OR_GENERATED)
        using (var form = new MultipartFormDataContent())
        {
            form.Add(new ByteArrayContent(CoreTestFiles.Png(100, 150)) { Headers = { ContentType = new MediaTypeHeaderValue("image/png") } }, "file", "poster.png");
            (await admin.PostAsync($"/api/stripwolf/v1/books/{books["Alpha 002"]}/thumbnails", form, Ct)).EnsureSuccessStatusCode();
        }
        File.WriteAllBytes(Path.Combine(alpha, "Alpha 002.jpg"), CoreTestFiles.Jpeg(400, 600));
        await ScanAsync(server, admin, libraryId);
        var withUpload = await ThumbnailsAsync(admin, $"/api/stripwolf/v1/books/{books["Alpha 002"]}");
        Assert.Equal("USER_UPLOADED", Selected(withUpload)["type"]!.GetValue<string>());
        Assert.Contains(withUpload, t => Describe(t) == ("SIDECAR", false, 200, 300));

        // the stored covers are small files in the data folder; the library files are never copied
        var stored = Directory.GetFiles(Path.Combine(server.DataPath, "thumbnails"), "a*");
        Assert.NotEmpty(stored);
        Assert.All(stored, file => Assert.True(new FileInfo(file).Length < 100_000, file));
        _ = otherId;
    }

    [Fact]
    public async Task Force_modified_time_dates_a_series_by_its_newest_file()
    {
        using var server = new TestServer();
        TestComics.WriteLibrary(server.LibraryPath);
        TestComics.WriteOtherLibrary(server.OtherLibraryPath);
        var folderTime = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var bookTime = new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        foreach (var root in new[] { server.LibraryPath, server.OtherLibraryPath })
        {
            var folder = Directory.GetDirectories(root).Order(StringComparer.Ordinal).First();
            foreach (var book in Directory.GetFiles(folder))
            {
                File.SetLastWriteTimeUtc(book, bookTime);
            }
            Directory.SetLastWriteTimeUtc(folder, folderTime);
        }
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Forced", root = server.LibraryPath, scanForceModifiedTime = true }, Ct)).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Plain", root = server.OtherLibraryPath }, Ct)).EnsureSuccessStatusCode();
        await server.WaitForIdleAsync();

        var series = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/series?unpaged=true", Ct)))["content"]!.AsArray()
            .ToDictionary(s => s!["name"]!.GetValue<string>(), s => s!["fileLastModified"]!.GetValue<string>());
        Assert.Equal("2024-05-06T07:08:09Z", series["Alpha"]);
        Assert.Equal("2020-01-01T00:00:00Z", series["Gamma"]);
    }

    private static async Task ScanAsync(TestServer server, HttpClient admin, string libraryId)
    {
        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct)).StatusCode);
        await server.WaitForIdleAsync();
    }

    /// <summary>The current sync cursor (a full pass of the small library fits one page)</summary>
    private static async Task<long> CursorAsync(HttpClient admin)
    {
        var page = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/sync?limit=5000", Ct));
        Assert.False(page["hasMore"]!.GetValue<bool>());
        return page["cursor"]!.GetValue<long>();
    }

    private static async Task<List<JsonNode>> ThumbnailsAsync(HttpClient admin, string owner) =>
        (await TestServer.JsonAsync(await admin.GetAsync(owner + "/thumbnails", Ct))).AsArray().Select(t => t!).ToList();

    private static JsonNode Selected(IEnumerable<JsonNode> thumbnails) => thumbnails.Single(t => t["selected"]!.GetValue<bool>());

    private static string Id(JsonNode thumbnail) => thumbnail["id"]!.GetValue<string>();

    private static (string, bool, int, int) Describe(JsonNode t) =>
        (t["type"]!.GetValue<string>(), t["selected"]!.GetValue<bool>(), t["width"]!.GetValue<int>(), t["height"]!.GetValue<int>());

    private static async Task<Dictionary<string, string>> SeriesIdsAsync(HttpClient admin) =>
        (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/series?unpaged=true", Ct)))["content"]!.AsArray()
        .ToDictionary(s => s!["name"]!.GetValue<string>(), s => s!["id"]!.GetValue<string>());

    private static async Task<Dictionary<string, string>> BookIdsAsync(HttpClient admin) =>
        (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray()
        .ToDictionary(b => b!["name"]!.GetValue<string>(), b => b!["id"]!.GetValue<string>());
}
