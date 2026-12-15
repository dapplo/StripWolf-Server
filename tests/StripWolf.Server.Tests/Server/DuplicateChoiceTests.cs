using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using StripWolf.Server.Tests.Core;
using StripWolf.Server.Tests.Shared;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// Choosing the copy to keep of a group of duplicates and the cleanup list of the other copies (<c>PUT/DELETE
/// /api/stripwolf/v1/admin/duplicates/choice</c>, <c>GET /api/stripwolf/v1/admin/duplicates/cleanup</c>)
/// </summary>
public class DuplicateChoiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string Isbn = TestBarcodes.WithCheckDigit("978355171234");

    private static void WriteComic(string path, int color, string? gtin = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var entries = new List<(string, byte[])>
        {
            ("01.jpg", CoreTestFiles.Jpeg(300, 450, new SixLabors.ImageSharp.PixelFormats.Rgba32((byte)color, 90, 160))),
            ("02.jpg", CoreTestFiles.Jpeg(300, 450)),
        };
        if (gtin is not null)
        {
            entries.Add(("ComicInfo.xml", Encoding.UTF8.GetBytes($"<?xml version=\"1.0\"?><ComicInfo><GTIN>{gtin}</GTIN></ComicInfo>")));
        }
        CoreTestFiles.WriteZip(path, entries);
    }

    private static async Task<string> LibraryAsync(HttpClient admin, string name, string root)
    {
        using var response = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name, root, importBarcodeIsbn = false }, Ct);
        return (await TestServer.JsonAsync(response))["id"]!.GetValue<string>();
    }

    private static async Task<JsonArray> GroupsAsync(HttpClient client, string query = "") =>
        (await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/admin/duplicates?unpaged=true" + query, Ct)))["content"]!.AsArray();

    private static async Task<string> CleanupAsync(HttpClient client, string query = "")
    {
        using var response = await client.GetAsync("/api/stripwolf/v1/admin/duplicates/cleanup" + query, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(Ct);
    }

    private static List<string> CsvPaths(string csv) =>
        csv.TrimStart('\uFEFF').Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(line => line[1..line.IndexOf("\",", StringComparison.Ordinal)]).ToList();

    private static Task<HttpResponseMessage> ChooseAsync(HttpClient client, string reason, string key, string bookId) =>
        client.PutAsJsonAsync("/api/stripwolf/v1/admin/duplicates/choice", new { reason, key, keptBookId = bookId }, Ct);

    [Fact]
    public async Task The_kept_copy_is_remembered_and_the_other_copies_are_listed_for_cleanup()
    {
        using var server = new TestServer();
        var first = Path.Combine(server.LibraryPath, "Saga", "Saga 1.cbz");
        var copy = Path.Combine(server.LibraryPath, "Saga", "Saga 1 (copy).cbz");
        var scan = Path.Combine(server.LibraryPath, "Saga", "Saga 1 scan.cbz");
        var again = Path.Combine(server.OtherLibraryPath, "Inbox", "Saga 1 again.cbz");
        WriteComic(first, 10, Isbn);
        File.Copy(first, copy);
        WriteComic(scan, 60, Isbn); // the same ISBN, another file
        Directory.CreateDirectory(Path.GetDirectoryName(again)!);
        File.Copy(first, again);
        WriteComic(Path.Combine(server.LibraryPath, "Other", "Other 1.cbz"), 120);

        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var comics = await LibraryAsync(admin, "Comics", server.LibraryPath);
        var other = await LibraryAsync(admin, "Other", server.OtherLibraryPath);
        await DocumentTests.SettleAsync(server);

        var groups = await GroupsAsync(admin);
        Assert.Equal(["FILE", "ISBN"], groups.Select(g => g!["reason"]!.GetValue<string>()));
        Assert.All(groups, g => Assert.Null(g!["keptBookId"]?.GetValue<string>()));
        var file = groups[0]!;
        var isbn = groups[1]!;
        string Id(JsonNode group, string path) => group["books"]!.AsArray().Single(b => b!["path"]!.GetValue<string>() == path)!["id"]!.GetValue<string>();
        var firstId = Id(file, "Saga/Saga 1.cbz");
        var scanId = Id(isbn, "Saga/Saga 1 scan.cbz");
        Assert.All(file["books"]!.AsArray(), b => Assert.False(b!["writable"]!.GetValue<bool>()));
        Assert.All(file["books"]!.AsArray(), b => Assert.False(b!["converted"]!.GetValue<bool>()));
        Assert.Equal(2, (await GroupsAsync(admin, "&decided=false")).Count);
        Assert.Empty(await GroupsAsync(admin, "&decided=true"));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/stripwolf/v1/admin/duplicates?decided=maybe", Ct)).StatusCode);

        // nothing decided: an empty list (the CSV has its header)
        using (var response = await admin.GetAsync("/api/stripwolf/v1/admin/duplicates/cleanup", Ct))
        {
            Assert.Equal("text/csv", response.Content.Headers.ContentType!.MediaType);
            Assert.Equal("duplicates-to-clean-up.csv", response.Content.Headers.ContentDisposition!.FileName);
            var bytes = await response.Content.ReadAsByteArrayAsync(Ct);
            Assert.Equal("\uFEFFpath,library,relativePath,size,format,reason,key,keptPath,libraryWritable,bookId\r\n", Encoding.UTF8.GetString(bytes));
        }

        // validation and rights
        Assert.Equal(HttpStatusCode.BadRequest, (await ChooseAsync(admin, "NAME", file["key"]!.GetValue<string>(), firstId)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ChooseAsync(admin, "FILE", file["key"]!.GetValue<string>(), scanId)).StatusCode); // not in the group
        Assert.Equal(HttpStatusCode.NotFound, (await ChooseAsync(admin, "FILE", "nohash", firstId)).StatusCode);
        using var reader = server.WithApiKey(await DocumentTests.UserAsync(server, admin, "reader@example.com", ["PAGE_STREAMING"], [comics, other]));
        Assert.Equal(HttpStatusCode.Forbidden, (await ChooseAsync(reader, "FILE", file["key"]!.GetValue<string>(), firstId)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/stripwolf/v1/admin/duplicates/cleanup", Ct)).StatusCode);

        // keep the first file: its two identical copies are to be cleaned up, with their full paths
        Assert.Equal(HttpStatusCode.NoContent, (await ChooseAsync(admin, "FILE", file["key"]!.GetValue<string>(), firstId)).StatusCode);
        groups = await GroupsAsync(admin);
        Assert.Equal(firstId, groups[0]!["keptBookId"]!.GetValue<string>());
        Assert.Single(await GroupsAsync(admin, "&decided=true"));
        Assert.Equal("ISBN", (await GroupsAsync(admin, "&decided=false")).Single()!["reason"]!.GetValue<string>());
        var csv = (await CleanupAsync(admin, "?format=csv")).TrimStart('\uFEFF');
        Assert.Equal("path,library,relativePath,size,format,reason,key,keptPath,libraryWritable,bookId", csv[..csv.IndexOf("\r\n", StringComparison.Ordinal)]);
        Assert.Equal([copy, again], CsvPaths(csv));
        Assert.Contains($"\"Saga/Saga 1 (copy).cbz\",\"{new FileInfo(copy).Length}\",\"CBZ\",\"FILE\"", csv);
        Assert.Contains($"\"{first}\",\"false\"", csv);
        var text = await CleanupAsync(admin, "?format=txt");
        Assert.Equal([copy, again], text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => !line.StartsWith('#')));
        Assert.Equal([again], CsvPaths((await CleanupAsync(admin, $"?library_id={other}"))));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/stripwolf/v1/admin/duplicates/cleanup?format=xlsx", Ct)).StatusCode);

        // keeping the other scan of the ISBN never lists the file kept by its own group
        Assert.Equal(HttpStatusCode.NoContent, (await ChooseAsync(admin, "ISBN", Isbn, scanId)).StatusCode);
        Assert.Equal([copy, again], CsvPaths((await CleanupAsync(admin))));
        // a choice can be changed and undone
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/stripwolf/v1/admin/duplicates/choice?reason=FILE&key={file["key"]}", Ct)).StatusCode);
        Assert.Equal([copy, first, again], CsvPaths(await CleanupAsync(admin)));
        Assert.Equal(HttpStatusCode.NoContent, (await ChooseAsync(admin, "ISBN", Isbn, firstId)).StatusCode);
        Assert.Equal([copy, scan, again], CsvPaths(await CleanupAsync(admin)));

        // the kept file is gone: the group is undecided again and nothing is listed
        File.Delete(first);
        (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{comics}/scan", null, Ct)).EnsureSuccessStatusCode();
        await DocumentTests.SettleAsync(server);
        Assert.Empty(CsvPaths((await CleanupAsync(admin))));
        Assert.All(await GroupsAsync(admin), g => Assert.Null(g!["keptBookId"]?.GetValue<string>()));
    }
}
