using System.IO.Hashing;
using System.Net;
using System.Text.Json.Nodes;
using StripWolf.Server.Tests.Core;
using SixLabors.ImageSharp.PixelFormats;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// The numbers on the tabs of the Libraries page (<c>GET admin/libraries/attention</c>): the same things as the lists they lead to, in
/// all and per library, and the library filter of the lists that are not filtered elsewhere
/// </summary>
public class LibraryAttentionTests
{
    private const string Base = "/api/stripwolf/v1/admin";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly byte[] Credits = CoreTestFiles.Jpeg(300, 450, new Rgba32(250, 250, 250));

    /// <summary>A comic of one page of its own colour and, when asked, the credit page the books share</summary>
    private static void WriteComic(string path, int color, bool credits = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        List<(string, byte[])> pages = [("01.jpg", CoreTestFiles.Jpeg(400, 600, new Rgba32((byte)color, 90, 160)))];
        if (credits)
        {
            pages.Add(("99.jpg", Credits));
        }
        CoreTestFiles.WriteZip(path, pages);
    }

    private static async Task<JsonNode> Json(HttpClient client, string path) => await TestServer.JsonAsync(await client.GetAsync($"{Base}/{path}", Ct));

    private static async Task<string> LibraryAsync(HttpClient admin, string name, string root) =>
        (await TestServer.JsonAsync(await admin.PostAsJsonAsync($"{Base}/libraries", new { name, root, hashPages = true, importBarcodeIsbn = false }, Ct)))["id"]!.GetValue<string>();

    private static (int Ignored, int Duplicates, int RepeatedPages, int LooseBooks) Numbers(JsonNode counts) =>
        (counts["ignored"]!.GetValue<int>(), counts["duplicates"]!.GetValue<int>(), counts["repeatedPages"]!.GetValue<int>(), counts["looseBooks"]!.GetValue<int>());

    [Fact]
    public async Task Counts_what_waits_in_all_and_per_library()
    {
        using var server = new TestServer();
        var (comics, other) = (server.LibraryPath, server.OtherLibraryPath);
        WriteComic(Path.Combine(comics, "Alpha", "Alpha 1.cbz"), 10, credits: true);
        WriteComic(Path.Combine(comics, "Alpha", "Alpha 2.cbz"), 20, credits: true);
        WriteComic(Path.Combine(comics, "Loose.cbz"), 30, credits: true);
        WriteComic(Path.Combine(other, "Beta", "Beta 1.cbz"), 40, credits: true);
        // a file that cannot be read, and the same book in both libraries
        File.WriteAllText(Path.Combine(other, "Beta", "Broken.cbz"), "not a comic");
        Directory.CreateDirectory(Path.Combine(other, "Alpha"));
        File.Copy(Path.Combine(comics, "Alpha", "Alpha 1.cbz"), Path.Combine(other, "Alpha", "Alpha 1.cbz"));

        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var comicsId = await LibraryAsync(admin, "Comics", comics);
        var otherId = await LibraryAsync(admin, "Other", other);
        await DocumentTests.SettleAsync(server);

        // the group of duplicates and the repeated page are in both libraries: once in all, once in each
        var attention = await Json(admin, "libraries/attention");
        Assert.Equal((1, 1, 1, 1), Numbers(attention["all"]!));
        Assert.Equal((0, 1, 1, 1), Numbers(attention["libraries"]![comicsId]!));
        Assert.Equal((1, 1, 1, 0), Numbers(attention["libraries"]![otherId]!));
        foreach (var name in new[] { "missingBooks", "conversions", "imports", "sync" })
        {
            Assert.Equal(0, attention["all"]![name]!.GetValue<int>());
        }

        // the summary above the ignored files follows the library
        Assert.Equal(1, (await Json(admin, "ignored/summary"))["failed"]!.GetValue<int>());
        Assert.Equal(1, (await Json(admin, $"ignored/summary?library_id={otherId}"))["failed"]!.GetValue<int>());
        Assert.Equal(0, (await Json(admin, $"ignored/summary?library_id={comicsId}"))["failed"]!.GetValue<int>());

        // decided: neither waits any more
        var hash = Convert.ToHexStringLower(XxHash128.Hash(Credits));
        (await admin.PutAsJsonAsync($"{Base}/page-hashes", new { hash, action = "IGNORE" }, Ct)).EnsureSuccessStatusCode();
        Assert.Equal((1, 1, 0, 1), Numbers((await Json(admin, "libraries/attention"))["all"]!));

        // a restricted admin counts only what is in the libraries they see
        using var narrow = server.WithApiKey(await DocumentTests.UserAsync(server, admin, "narrow@example.com", ["ADMIN"], [comicsId]));
        var seen = await Json(narrow, "libraries/attention");
        Assert.Equal([comicsId], seen["libraries"]!.AsObject().Select(library => library.Key));
        Assert.Equal((0, 1), (seen["all"]!["ignored"]!.GetValue<int>(), seen["all"]!["looseBooks"]!.GetValue<int>()));

        using var reader = server.WithApiKey(await DocumentTests.UserAsync(server, admin, "reader@example.com", ["PAGE_STREAMING"], [comicsId]));
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync($"{Base}/libraries/attention", Ct)).StatusCode);
        using var anonymous = server.Anonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Base}/libraries/attention", Ct)).StatusCode);
    }
}
