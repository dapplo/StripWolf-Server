using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Text.Json.Nodes;

namespace StripWolf.Server.Tests.Server;

/// <summary>The bulk endpoints behind the browser's selection mode (docs/stripwolf-api.md, "Bulk actions")</summary>
public class BulkActionTests(ScannedServer server) : IClassFixture<ScannedServer>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static List<string> Strings(JsonNode? array) => array!.AsArray().Select(v => v!.GetValue<string>()).ToList();

    private async Task<JsonNode> SeriesAsync(HttpClient client, string id) => await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/series/{id}", Ct));

    [Fact]
    public async Task Series_get_and_lose_single_tags_and_a_status_while_their_other_values_stay()
    {
        using var admin = server.Admin();
        var alpha = (await server.SeriesAsync("Alpha Saga"))["id"]!.GetValue<string>();
        var beta = (await server.SeriesAsync("Beta"))["id"]!.GetValue<string>();
        (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/series/{alpha}/metadata", new { tags = new[] { "old", "keep" }, genres = new[] { "adventure" } }, Ct)).EnsureSuccessStatusCode();

        var response = await admin.PostAsJsonAsync("/api/stripwolf/v1/series/metadata/bulk",
            new { seriesIds = new[] { alpha, beta, "NOPE" }, addTags = new[] { " Bulk " }, removeTags = new[] { "OLD" }, addGenres = new[] { "humour" }, status = "ENDED" }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await TestServer.JsonAsync(response);
        Assert.Equal((2, 0, 1), (result["changed"]!.GetValue<int>(), result["unchanged"]!.GetValue<int>(), result["notFound"]!.GetValue<int>()));

        var a = (await SeriesAsync(admin, alpha))["metadata"]!;
        Assert.Equal(["bulk", "keep"], Strings(a["tags"]).Order());
        Assert.Equal(["adventure", "humour"], Strings(a["genres"]).Order());
        Assert.Equal("ENDED", a["status"]!.GetValue<string>());
        Assert.True(a["tagsLock"]!.GetValue<bool>());
        Assert.True(a["statusLock"]!.GetValue<bool>());
        Assert.False(a["publisherLock"]!.GetValue<bool>());
        var b = (await SeriesAsync(admin, beta))["metadata"]!;
        Assert.Equal(["bulk"], Strings(b["tags"]));

        // the same edit again changes nothing
        var again = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/series/metadata/bulk",
            new { seriesIds = new[] { alpha, beta }, addTags = new[] { "bulk" }, status = "ENDED" }, Ct));
        Assert.Equal((0, 2), (again["changed"]!.GetValue<int>(), again["unchanged"]!.GetValue<int>()));

        // labels for shelves, and a publisher for both
        (await admin.PostAsJsonAsync("/api/stripwolf/v1/series/metadata/bulk",
            new { seriesIds = new[] { alpha, beta }, addSharingLabels = new[] { "Kids" }, publisher = "Dupuis", removeTags = new[] { "bulk" } }, Ct)).EnsureSuccessStatusCode();
        b = (await SeriesAsync(admin, beta))["metadata"]!;
        Assert.Equal(["kids"], Strings(b["sharingLabels"]));
        Assert.Equal("Dupuis", b["publisher"]!.GetValue<string>());
        Assert.Empty(b["tags"]!.AsArray());
    }

    [Fact]
    public async Task Books_get_tags_and_authors_and_their_numbers_shift()
    {
        using var admin = server.Admin();
        var alpha = (await server.SeriesAsync("Alpha Saga"))["id"]!.GetValue<string>();
        var books = await server.BooksOfAsync(alpha);
        var ids = books.Select(b => b!["id"]!.GetValue<string>()).ToArray();
        var before = books.Select(b => (b!["metadata"]!["number"]!.GetValue<string>(), b["metadata"]!["numberSort"]!.GetValue<float>())).ToList();

        var result = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/books/metadata/bulk",
            new { bookIds = ids, addTags = new[] { "Signed" }, addAuthors = new[] { new { name = "Jane Doe", role = "Colorist" } }, numberShift = 10 }, Ct));
        Assert.Equal(ids.Length, result["changed"]!.GetValue<int>());

        var after = await server.BooksOfAsync(alpha);
        for (var i = 0; i < after.Count; i++)
        {
            var m = after[i]!["metadata"]!;
            var (number, sort) = before[i];
            Assert.Equal((int.Parse(number) + 10).ToString(System.Globalization.CultureInfo.InvariantCulture), m["number"]!.GetValue<string>());
            Assert.Equal(sort + 10, m["numberSort"]!.GetValue<float>());
            Assert.True(m["numberLock"]!.GetValue<bool>());
            Assert.Contains("signed", Strings(m["tags"]));
            Assert.Contains(m["authors"]!.AsArray(), a => a!["name"]!.GetValue<string>() == "Jane Doe" && a["role"]!.GetValue<string>() == "colorist");
        }
        // the series' aggregated authors follow
        var series = await SeriesAsync(admin, alpha);
        Assert.Contains(series["booksMetadata"]!["authors"]!.AsArray(), a => a!["name"]!.GetValue<string>() == "Jane Doe");

        (await admin.PostAsJsonAsync("/api/stripwolf/v1/books/metadata/bulk",
            new { bookIds = ids, removeTags = new[] { "signed" }, removeAuthors = new[] { new { name = "jane doe", role = "colorist" } }, numberShift = -10 }, Ct)).EnsureSuccessStatusCode();
        var back = await server.BooksOfAsync(alpha);
        Assert.Equal(before.Select(b => b.Item1), back.Select(b => b!["metadata"]!["number"]!.GetValue<string>()));
        Assert.All(back, b => Assert.DoesNotContain(b!["metadata"]!["authors"]!.AsArray(), a => a!["name"]!.GetValue<string>() == "Jane Doe"));
    }

    [Fact]
    public async Task Many_series_are_marked_read_and_unread_at_once()
    {
        using var admin = server.Admin();
        var alpha = (await server.SeriesAsync("Alpha Saga"))["id"]!.GetValue<string>();
        var beta = (await server.SeriesAsync("Beta"))["id"]!.GetValue<string>();

        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PutAsJsonAsync("/api/stripwolf/v1/series/read-progress", new { seriesIds = new[] { alpha, beta, "NOPE" }, completed = true }, Ct)).StatusCode);
        foreach (var id in new[] { alpha, beta })
        {
            var series = await SeriesAsync(admin, id);
            Assert.Equal(series["booksCount"]!.GetValue<int>(), series["booksReadCount"]!.GetValue<int>());
        }

        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PutAsJsonAsync("/api/stripwolf/v1/series/read-progress", new { seriesIds = new[] { alpha, beta }, completed = false }, Ct)).StatusCode);
        foreach (var id in new[] { alpha, beta })
        {
            Assert.Equal(0, (await SeriesAsync(admin, id))["booksReadCount"]!.GetValue<int>());
        }
    }

    [Fact]
    public async Task Bulk_requests_are_checked_and_edits_are_for_admins()
    {
        using var admin = server.Admin();
        using var reader = server.Reader();
        var alpha = (await server.SeriesAsync("Alpha Saga"))["id"]!.GetValue<string>();

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/stripwolf/v1/series/metadata/bulk", new { seriesIds = Array.Empty<string>(), addTags = new[] { "x" } }, Ct)).StatusCode);
        var tooMany = Enumerable.Range(0, 1001).Select(i => "S" + i).ToArray();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/stripwolf/v1/series/metadata/bulk", new { seriesIds = tooMany, addTags = new[] { "x" } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/stripwolf/v1/series/read-progress", new { seriesIds = tooMany, completed = true }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/stripwolf/v1/books/metadata/bulk", new { bookIds = new[] { "B" }, numberShift = 1e9 }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PostAsJsonAsync("/api/stripwolf/v1/books/metadata/bulk", new { bookIds = new[] { "B" }, addAuthors = new[] { new { name = "x", role = " " } } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/stripwolf/v1/series/metadata/bulk", new { seriesIds = new[] { alpha }, ageRating = -1 }, Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync("/api/stripwolf/v1/series/metadata/bulk", new { seriesIds = new[] { alpha }, addTags = new[] { "x" } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync("/api/stripwolf/v1/books/metadata/bulk", new { bookIds = new[] { "B" }, addTags = new[] { "x" } }, Ct)).StatusCode);

        // a series the reader cannot see is skipped, never marked
        Assert.Equal(HttpStatusCode.NoContent, (await reader.PutAsJsonAsync("/api/stripwolf/v1/series/read-progress", new { seriesIds = new[] { alpha }, completed = true }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/stripwolf/v1/series/{alpha}", Ct)).StatusCode);
        var readerProgress = server.Services.GetRequiredService<IReadProgressRepository>();
        var book = (await server.BooksOfAsync(alpha))[0]!["id"]!.GetValue<string>();
        Assert.Null(await readerProgress.GetAsync(server.ReaderId, book, StripWolf.Server.Domain.LibraryAccess.All, Ct));
    }
}
