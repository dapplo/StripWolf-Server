using System.Text;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// A scanned CBZ with a ComicInfo <c>Pages</c> section: page types, double page and bookmarks come back from the pages endpoint,
/// the cover is the FrontCover page, <c>metadata.comicInfo</c> holds the rest (null without ComicInfo.xml).
/// </summary>
public class ComicInfoServerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Rgba32 Red = new(230, 20, 20);
    private static readonly Rgba32 Green = new(20, 230, 20);
    private static readonly Rgba32 Blue = new(20, 20, 230);

    private static string Info(int frontCoverImage) => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <ComicInfo>
          <Title>Typed Pages</Title>
          <Series>Typed</Series>
          <Number>1</Number>
          <Volume>1</Volume>
          <Imprint>Wolf Imprint</Imprint>
          <Format>Trade Paperback</Format>
          <Notes>Tagged by a tool.</Notes>
          <ScanInformation>Scanned at 300 dpi</ScanInformation>
          <CommunityRating>4.5</CommunityRating>
          <BlackAndWhite>No</BlackAndWhite>
          <Manga>No</Manga>
          <Characters>Ada Harbor, Old Fisher</Characters>
          <Teams>Harbor Watch</Teams>
          <Locations>Nordhafen</Locations>
          <MainCharacterOrTeam>Ada Harbor</MainCharacterOrTeam>
          <Review>Moving.</Review>
          <PageCount>4</PageCount>
          <Pages>
            <Page Image="0" Type="InnerCover" />
            <Page Image="{frontCoverImage}" Type="FrontCover" Bookmark="Cover" />
            <Page Image="2" Type="Story Advertisement" DoublePage="True" />
            <Page Image="3" Type="Deleted" Bookmark="The end" />
            <Page Image="3" Type="Story" Bookmark="ignored duplicate" />
            <Page Image="17" Type="Story" />
          </Pages>
        </ComicInfo>
        """;

    private static void WriteBook(string path, int frontCoverImage) => CoreTestFiles.WriteZip(path,
    [
        ("ComicInfo.xml", Encoding.UTF8.GetBytes(Info(frontCoverImage))),
        ("p1.jpg", CoreTestFiles.Jpeg(200, 300, Red)),
        ("p2.jpg", CoreTestFiles.Jpeg(200, 300, Green)),
        ("p3.jpg", CoreTestFiles.Jpeg(200, 300, Blue)),
        ("p4.jpg", CoreTestFiles.Jpeg(200, 300, Red)),
    ]);

    private static async Task<Rgba32> CoverColorAsync(HttpClient client, string bookId)
    {
        var bytes = await client.GetByteArrayAsync($"/api/stripwolf/v1/books/{bookId}/thumbnail", Ct);
        using var image = Image.Load<Rgba32>(bytes);
        return image[image.Width / 2, image.Height / 2];
    }

    private static void AssertNear(Rgba32 expected, Rgba32 actual) =>
        Assert.True(Math.Abs(expected.R - actual.R) < 40 && Math.Abs(expected.G - actual.G) < 40 && Math.Abs(expected.B - actual.B) < 40, $"{expected} vs {actual}");

    [Fact]
    public async Task Pages_section_is_stored_exposed_and_used()
    {
        using var server = new TestServer();
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Typed"));
        var typedPath = Path.Combine(server.LibraryPath, "Typed", "Typed 1.cbz");
        WriteBook(typedPath, frontCoverImage: 1);
        CoreTestFiles.WriteZip(Path.Combine(server.LibraryPath, "Typed", "Typed 2.cbz"), [("1.jpg", CoreTestFiles.Jpeg(200, 300, Blue))]);

        using (var anonymous = server.Anonymous())
        using (var claim = new HttpRequestMessage(HttpMethod.Post, "/api/stripwolf/v1/claim"))
        {
            claim.Headers.Add("X-Komga-Email", TestServer.AdminEmail);
            claim.Headers.Add("X-Komga-Password", TestServer.AdminPassword);
            (await anonymous.SendAsync(claim, Ct)).EnsureSuccessStatusCode();
        }
        using var client = server.WithBasic(TestServer.AdminEmail, TestServer.AdminPassword);
        (await client.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct)).EnsureSuccessStatusCode();
        await server.WaitForIdleAsync();

        var books = (await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/books?sort=name,asc", Ct)))["content"]!.AsArray();
        var typed = books.First(b => b!["name"]!.GetValue<string>() == "Typed 1")!;
        var plain = books.First(b => b!["name"]!.GetValue<string>() == "Typed 2")!;
        var typedId = typed["id"]!.GetValue<string>();

        // pages: numbers stay aligned with the archive (the Deleted page is listed), ComicInfo data per page
        var pages = (await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/books/{typedId}/pages", Ct))).AsArray();
        Assert.Equal(4, pages.Count);
        Assert.Equal(["InnerCover", "FrontCover", "Story Advertisement", "Deleted"], pages.Select(p => p!["type"]!.GetValue<string>()));
        Assert.Equal([false, false, true, false], pages.Select(p => p!["doublePage"]!.GetValue<bool>()));
        Assert.Equal([null, "Cover", null, "The end"], pages.Select(p => p!["bookmark"]?.GetValue<string>()));
        Assert.Equal(200, pages[0]!["width"]!.GetValue<int>());
        var plainPages = (await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/books/{plain["id"]!.GetValue<string>()}/pages", Ct))).AsArray();
        Assert.Null(plainPages[0]!["type"]);
        Assert.False(plainPages[0]!["doublePage"]!.GetValue<bool>());

        // the cover is the FrontCover page (green), not the first image (red)
        AssertNear(Green, await CoverColorAsync(client, typedId));

        // metadata.comicInfo, after Komga's fields (then isbnSource, otherIsbns, readingDirection, publisher); null for the book without ComicInfo.xml
        var metadata = typed["metadata"]!.AsObject();
        Assert.Equal(["comicInfo", "isbnSource", "otherIsbns", "readingDirection", "readingDirectionLock", "publisher", "publisherLock"], metadata.Select(p => p.Key).TakeLast(7));
        var comicInfo = metadata["comicInfo"]!;
        Assert.Equal("Wolf Imprint", comicInfo["imprint"]!.GetValue<string>());
        Assert.Equal("Trade Paperback", comicInfo["format"]!.GetValue<string>());
        Assert.Equal(4.5m, comicInfo["communityRating"]!.GetValue<decimal>());
        Assert.Equal("No", comicInfo["blackAndWhite"]!.GetValue<string>());
        Assert.Equal("No", comicInfo["manga"]!.GetValue<string>());
        // the book's own reading direction from Manga
        Assert.Equal("LEFT_TO_RIGHT", metadata["readingDirection"]!.GetValue<string>());
        Assert.Equal(1, comicInfo["volume"]!.GetValue<int>());
        Assert.Equal(4, comicInfo["pageCount"]!.GetValue<int>());
        Assert.Equal("Typed", comicInfo["series"]!.GetValue<string>());
        Assert.Equal(["Ada Harbor", "Old Fisher"], comicInfo["characters"]!.AsArray().Select(c => c!.GetValue<string>()));
        Assert.Equal(["Harbor Watch"], comicInfo["teams"]!.AsArray().Select(c => c!.GetValue<string>()));
        Assert.Equal(["Nordhafen"], comicInfo["locations"]!.AsArray().Select(c => c!.GetValue<string>()));
        Assert.Equal("Ada Harbor", comicInfo["mainCharacterOrTeam"]!.GetValue<string>());
        Assert.Equal("Moving.", comicInfo["review"]!.GetValue<string>());
        Assert.True(plain["metadata"]!.AsObject().ContainsKey("comicInfo"));
        Assert.Null(plain["metadata"]!["comicInfo"]);

        // the StripWolf sync carries the same book DTO
        var sync = await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/sync", Ct));
        var synced = sync["books"]!.AsArray().First(b => b!["id"]!.GetValue<string>() == typedId)!;
        Assert.Equal("Wolf Imprint", synced["metadata"]!["comicInfo"]!["imprint"]!.GetValue<string>());

        // StripWolf search conditions
        using (var search = await client.PostAsync("/api/stripwolf/v1/books/list",
            new StringContent("""{"condition":{"character":{"operator":"is","value":"old fisher"}}}""", Encoding.UTF8, "application/json"), Ct))
        {
            var found = (await TestServer.JsonAsync(search))["content"]!.AsArray();
            Assert.Equal(typedId, Assert.Single(found)!["id"]!.GetValue<string>());
        }
        using (var search = await client.PostAsync("/api/stripwolf/v1/books/list",
            new StringContent("""{"condition":{"pageType":{"operator":"is","value":"Deleted"}}}""", Encoding.UTF8, "application/json"), Ct))
        {
            Assert.Single((await TestServer.JsonAsync(search))["content"]!.AsArray());
        }

        // PATCH metadata ignores comicInfo (read-only) and keeps it
        using (var patch = await client.PatchAsync($"/api/stripwolf/v1/books/{typedId}/metadata",
            new StringContent("""{"title":"Renamed","comicInfo":{"imprint":"Hacked"}}""", Encoding.UTF8, "application/json"), Ct))
        {
            Assert.True(patch.IsSuccessStatusCode, await patch.Content.ReadAsStringAsync(Ct));
        }
        var patched = await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/books/{typedId}", Ct));
        Assert.Equal("Renamed", patched["metadata"]!["title"]!.GetValue<string>());
        Assert.Equal("Wolf Imprint", patched["metadata"]!["comicInfo"]!["imprint"]!.GetValue<string>());

        // a metadata refresh with another FrontCover page updates the pages and regenerates the cover
        var lastWrite = File.GetLastWriteTimeUtc(typedPath);
        WriteBook(typedPath, frontCoverImage: 2);
        File.SetLastWriteTimeUtc(typedPath, lastWrite);
        (await client.PostAsync($"/api/stripwolf/v1/admin/books/{typedId}/metadata/refresh", null, Ct)).EnsureSuccessStatusCode();
        await server.WaitForIdleAsync();
        pages = (await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/books/{typedId}/pages", Ct))).AsArray();
        Assert.Equal("InnerCover", pages[0]!["type"]!.GetValue<string>());
        Assert.Null(pages[1]!["type"]);
        Assert.Equal("FrontCover", pages[2]!["type"]!.GetValue<string>());
        AssertNear(Blue, await CoverColorAsync(client, typedId));
    }
}
