using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace StripWolf.Server.Tests.Server;

/// <summary>The StripWolf extension API (<c>/api/stripwolf/v1/</c>), see docs/stripwolf-api.md</summary>
public class StripWolfApiTests(ScannedServer server) : IClassFixture<ScannedServer>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Entry(byte Status, string Kind, string Id, string ETag, string MediaType, byte[] Data);

    /// <summary>Parses the documented thumbnail batch framing</summary>
    private static List<Entry> ParseBatch(byte[] body)
    {
        Assert.Equal("SWT1"u8.ToArray(), body[..4]);
        var entries = new List<Entry>();
        var position = 4;
        string Text()
        {
            var length = body[position++];
            var text = Encoding.ASCII.GetString(body, position, length);
            position += length;
            return text;
        }
        while (position < body.Length)
        {
            var status = body[position++];
            var kind = Text();
            var id = Text();
            var etag = Text();
            var mediaType = Text();
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(position));
            position += 4;
            entries.Add(new Entry(status, kind, id, etag, mediaType, body[position..(position + length)]));
            position += length;
        }
        return entries;
    }

    /// <summary>A full sync pass, page by page</summary>
    private static async Task<(long Cursor, List<JsonNode> Series, List<JsonNode> Books, List<JsonNode> Progress, int Pages)> FullPassAsync(HttpClient client, int limit)
    {
        var series = new List<JsonNode>();
        var books = new List<JsonNode>();
        var progress = new List<JsonNode>();
        string? continuation = null;
        var pages = 0;
        while (true)
        {
            var url = $"/api/stripwolf/v1/sync?limit={limit}" + (continuation is null ? "" : "&continuation=" + Uri.EscapeDataString(continuation));
            var page = await TestServer.JsonAsync(await client.GetAsync(url, TestContext.Current.CancellationToken));
            pages++;
            Assert.True(page["full"]!.GetValue<bool>());
            Assert.False(page["resync"]!.GetValue<bool>());
            series.AddRange(page["series"]!.AsArray().Select(n => n!));
            books.AddRange(page["books"]!.AsArray().Select(n => n!));
            progress.AddRange(page["readProgress"]!.AsArray().Select(n => n!));
            Assert.True(page["series"]!.AsArray().Count + page["books"]!.AsArray().Count + page["readProgress"]!.AsArray().Count
                + page["readLists"]!.AsArray().Count + page["collections"]!.AsArray().Count <= limit);
            if (!page["hasMore"]!.GetValue<bool>())
            {
                Assert.Null(page["continuation"]);
                return (page["cursor"]!.GetValue<long>(), series, books, progress, pages);
            }
            continuation = page["continuation"]!.GetValue<string>();
            Assert.True(pages < 100);
        }
    }

    [Fact]
    public async Task Capabilities()
    {
        using var client = server.Reader();
        var capabilities = await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/capabilities", Ct));
        Assert.Equal("StripWolf", capabilities["server"]!.GetValue<string>());
        Assert.Equal(1, capabilities["api"]!.GetValue<int>());
        Assert.Null(capabilities["publicUrl"]);
        Assert.Equal(["sync", "librarySeries", "seriesBooks", "thumbnailBatch", "readProgressBatch", "uploads", "pdfPages", "cbzConversion", "pairing", "libraryStats", "duplicates", "barcodeIsbn", "isbnLookup", "shelves", "ocrIsbn", "serverSync", "imports", "repeatedPages", "uploadCheck", "covers", "recentLists", "pageBookmarks", "readingMarks", "readingHistory", "listRows"], capabilities["features"]!.AsArray().Select(f => f!.GetValue<string>()));
        // The reader has no UPLOAD role: no library to upload to
        Assert.Empty(capabilities["uploads"]!["libraryIds"]!.AsArray());
        Assert.Equal(8 * 1024 * 1024, capabilities["uploads"]!["chunkBytes"]!.GetValue<int>());
        Assert.Equal(100, capabilities["limits"]!["thumbnailBatchMaxItems"]!.GetValue<int>());
        Assert.Equal(5000, capabilities["limits"]!["syncMaxLimit"]!.GetValue<int>());
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.Anonymous().GetAsync("/api/stripwolf/v1/capabilities", Ct)).StatusCode);
    }

    [Fact]
    public async Task Sync_full_pass_then_changes_scoped_by_access()
    {
        using var admin = server.Admin();
        using var reader = server.Reader();

        var (cursor, series, books, _, pages) = await FullPassAsync(admin, 2);
        Assert.True(pages >= 3);
        var allSeries = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/series?unpaged=true", Ct));
        Assert.Equal(allSeries["content"]!.AsArray().Select(s => s!["id"]!.GetValue<string>()).Order(), series.Select(s => s["id"]!.GetValue<string>()).Order());
        Assert.Equal(5, books.Count);
        Assert.Equal(series.Count, series.Select(s => s["id"]!.GetValue<string>()).Distinct().Count());

        // the reader's pass only holds library "Other"; series urls are hidden from non-admins as in Komga
        var (readerCursor, readerSeries, readerBooks, _, _) = await FullPassAsync(reader, 500);
        Assert.Equal(["Gamma"], readerSeries.Select(s => s["metadata"]!["title"]!.GetValue<string>()));
        Assert.All(readerSeries, s => Assert.Equal("", s["url"]!.GetValue<string>()));
        Assert.All(readerBooks, b => Assert.Equal(server.OtherLibraryId, b["libraryId"]!.GetValue<string>()));

        // nothing changed since the pass
        var empty = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/sync?since={cursor}", Ct));
        Assert.False(empty["resync"]!.GetValue<bool>());
        Assert.False(empty["full"]!.GetValue<bool>());
        Assert.Empty(empty["series"]!.AsArray());
        Assert.Empty(empty["books"]!.AsArray());

        // read progress of the admin: visible to the admin's sync, not to the reader's
        var alpha = (await server.SeriesAsync("Alpha Saga"))["id"]!.GetValue<string>();
        var book = (await server.BooksOfAsync(alpha))[0]!["id"]!.GetValue<string>();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{book}/read-progress", new { page = 2 }, Ct)).StatusCode);
        var changes = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/sync?since={cursor}", Ct));
        var progress = changes["readProgress"]!.AsArray().Single()!;
        Assert.Equal(book, progress["bookId"]!.GetValue<string>());
        Assert.Equal(2, progress["progress"]!["page"]!.GetValue<int>());
        Assert.Contains(changes["series"]!.AsArray(), s => s!["id"]!.GetValue<string>() == alpha);
        var readerChanges = await TestServer.JsonAsync(await reader.GetAsync($"/api/stripwolf/v1/sync?since={readerCursor}", Ct));
        Assert.Empty(readerChanges["readProgress"]!.AsArray());
        Assert.Empty(readerChanges["series"]!.AsArray());
        Assert.Empty(readerChanges["books"]!.AsArray());

        // a full pass includes the admin's progress (other tests of this class share the server and add their own)
        var (_, _, _, passProgress, _) = await FullPassAsync(admin, 500);
        Assert.Contains(passProgress, p => p["bookId"]!.GetValue<string>() == book);

        // a deleted book: listed for the admin, never for the reader (another library)
        var lonely = (await server.SeriesAsync("Lonely"))["id"]!.GetValue<string>();
        var lonelyBook = (await server.BooksOfAsync(lonely))[0]!["id"]!.GetValue<string>();
        var before = (await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/sync?since={cursor}", Ct)))["cursor"]!.GetValue<long>();
        File.Delete(Path.Combine(server.LibraryPath, "Lonely.cbz"));
        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{server.LibraryId}/scan", null, Ct)).StatusCode);
        await server.WaitForIdleAsync();
        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync($"/api/stripwolf/v1/admin/libraries/{server.LibraryId}/empty-trash", null, Ct)).StatusCode);
        await server.WaitForIdleAsync();
        var deleted = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/sync?since={before}", Ct));
        Assert.Contains(lonelyBook, deleted["deleted"]!["books"]!.AsArray().Select(id => id!.GetValue<string>()));
        Assert.Contains(lonely, deleted["deleted"]!["series"]!.AsArray().Select(id => id!.GetValue<string>()));
        var readerDeleted = await TestServer.JsonAsync(await reader.GetAsync($"/api/stripwolf/v1/sync?since={readerCursor}", Ct));
        Assert.Empty(readerDeleted["deleted"]!["books"]!.AsArray());
        Assert.Empty(readerDeleted["deleted"]!["series"]!.AsArray());
    }

    [Fact]
    public async Task Sync_resync_answers_and_bounds()
    {
        using var admin = server.Admin();
        var current = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/sync?limit=1", Ct)))["cursor"]!.GetValue<long>();
        // a cursor from the future (another database) or a broken one
        var future = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/sync?since={current + 1000}", Ct));
        Assert.True(future["resync"]!.GetValue<bool>());
        Assert.Empty(future["series"]!.AsArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/stripwolf/v1/sync?since=abc", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/stripwolf/v1/sync?since=-1", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/stripwolf/v1/sync?limit=0", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/stripwolf/v1/sync?continuation=1.9.X", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/stripwolf/v1/sync?continuation=../../etc", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync($"/api/stripwolf/v1/sync?since=1&continuation={current}.0.A", Ct)).StatusCode);
        // a huge limit is capped, not refused
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/stripwolf/v1/sync?limit=999999", Ct)).StatusCode);
        // a continuation that starts after the end of the log is stale
        var stale = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/sync?continuation={current + 1000}.0.A", Ct));
        Assert.True(stale["resync"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Access_change_forces_a_resync()
    {
        using var admin = server.Admin();
        var user = await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/users", new
        {
            email = "changing@example.com",
            password = "changing-password-1",
            roles = Array.Empty<string>(),
            sharedLibraries = new { all = false, libraryIds = new[] { server.LibraryId } },
        }, Ct));
        using var changing = server.WithBasic("changing@example.com", "changing-password-1");
        var cursor = (await TestServer.JsonAsync(await changing.GetAsync("/api/stripwolf/v1/sync", Ct)))["cursor"]!.GetValue<long>();
        Assert.False((await TestServer.JsonAsync(await changing.GetAsync($"/api/stripwolf/v1/sync?since={cursor}", Ct)))["resync"]!.GetValue<bool>());

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PatchAsJsonAsync($"/api/stripwolf/v1/admin/users/{user["id"]}",
            new { sharedLibraries = new { all = false, libraryIds = new[] { server.OtherLibraryId } } }, Ct)).StatusCode);
        var after = await TestServer.JsonAsync(await changing.GetAsync($"/api/stripwolf/v1/sync?since={cursor}", Ct));
        Assert.True(after["resync"]!.GetValue<bool>());
        // a new pass from the returned cursor is not told to resync again
        var (newCursor, series, _, _, _) = await FullPassAsync(changing, 500);
        Assert.Equal(["Gamma"], series.Select(s => s["metadata"]!["title"]!.GetValue<string>()));
        Assert.False((await TestServer.JsonAsync(await changing.GetAsync($"/api/stripwolf/v1/sync?since={newCursor}", Ct)))["resync"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Library_rows_with_strong_etag()
    {
        using var admin = server.Admin();
        using var first = await admin.GetAsync($"/api/stripwolf/v1/libraries/{server.LibraryId}/series", Ct);
        var rows = await TestServer.JsonAsync(first);
        var etag = first.Headers.ETag!;
        Assert.False(etag.IsWeak);
        Assert.Equal(server.LibraryId, rows["libraryId"]!.GetValue<string>());
        var titles = rows["series"]!.AsArray().Select(r => r!["title"]!.GetValue<string>()).ToList();
        Assert.Contains("Alpha Saga", titles);
        Assert.Contains("Beta", titles);
        var alphaRow = rows["series"]!.AsArray().Single(r => r!["title"]!.GetValue<string>() == "Alpha Saga")!;
        Assert.Equal(2, alphaRow["books"]!.GetValue<int>());
        var cover = (await admin.GetAsync($"/api/stripwolf/v1/series/{alphaRow["id"]}/thumbnail", Ct)).Headers.ETag!.Tag;
        Assert.Equal($"\"{alphaRow["coverETag"]}\"", cover);

        HttpRequestMessage Conditional(EntityTagHeaderValue tag)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, $"/api/stripwolf/v1/libraries/{server.LibraryId}/series");
            request.Headers.IfNoneMatch.Add(tag);
            return request;
        }
        using (var notModified = await admin.SendAsync(Conditional(etag), Ct))
        {
            Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);
            Assert.Equal(etag, notModified.Headers.ETag);
        }

        // a change in another library does not invalidate this one; the user's own progress here does
        var gamma = (await server.SeriesAsync("Gamma"))["id"]!.GetValue<string>();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/stripwolf/v1/series/{gamma}/read-progress", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotModified, (await admin.SendAsync(Conditional(etag), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/stripwolf/v1/series/{alphaRow["id"]}/read-progress", null, Ct)).StatusCode);
        using var changed = await admin.SendAsync(Conditional(etag), Ct);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.NotEqual(etag, changed.Headers.ETag);
        var read = (await TestServer.JsonAsync(changed))["series"]!.AsArray().Single(r => r!["id"]!.GetValue<string>() == alphaRow["id"]!.GetValue<string>())!;
        Assert.Equal(2, read["read"]!.GetValue<int>());

        // another user's rows have their own tag; the reader cannot see this library at all
        using var reader = server.Reader();
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/stripwolf/v1/libraries/{server.LibraryId}/series", Ct)).StatusCode);
        using var readerOther = await reader.GetAsync($"/api/stripwolf/v1/libraries/{server.OtherLibraryId}/series", Ct);
        using var adminOther = await admin.GetAsync($"/api/stripwolf/v1/libraries/{server.OtherLibraryId}/series", Ct);
        Assert.NotEqual(readerOther.Headers.ETag, adminOther.Headers.ETag);
    }

    [Fact]
    public async Task Series_book_rows_match_the_komga_list()
    {
        using var admin = server.Admin();
        var alpha = (await server.SeriesAsync("Alpha Saga"))["id"]!.GetValue<string>();
        var komga = await server.BooksOfAsync(alpha);
        var first = komga[0]!["id"]!.GetValue<string>();
        using (var progress = await admin.PatchAsJsonAsync($"/api/stripwolf/v1/books/{first}/read-progress", new { page = 2, completed = false }, Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, progress.StatusCode);
        }
        komga = await server.BooksOfAsync(alpha);

        var list = await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/series/{alpha}/book-rows", Ct));
        Assert.Equal(alpha, list["seriesId"]!.GetValue<string>());
        var rows = list["books"]!.AsArray();
        // the same books in the same order as GET /api/stripwolf/v1/series/{id}/books, with the fields the series page shows
        Assert.Equal(komga.Select(b => b!["id"]!.GetValue<string>()), rows.Select(r => r!["id"]!.GetValue<string>()));
        foreach (var (row, book) in rows.Zip(komga))
        {
            Assert.Equal(book!["metadata"]!["number"]!.GetValue<string>(), row!["number"]!.GetValue<string>());
            Assert.Equal(book["metadata"]!["numberSort"]!.GetValue<float>(), row["numberSort"]!.GetValue<float>());
            Assert.Equal(book["metadata"]!["title"]!.GetValue<string>(), row["title"]!.GetValue<string>());
            Assert.Equal(book["metadata"]!["releaseDate"]?.GetValue<string>(), row["releaseDate"]?.GetValue<string>());
            Assert.Equal(book["media"]!["pagesCount"]!.GetValue<int>(), row["pages"]!.GetValue<int>());
            Assert.Equal(book["media"]!["status"]!.GetValue<string>(), row["mediaStatus"]!.GetValue<string>());
            Assert.Equal(book["deleted"]!.GetValue<bool>(), row["deleted"]!.GetValue<bool>());
            Assert.Equal(book["readProgress"]?["page"]?.GetValue<int>(), row["readPage"]?.GetValue<int>());
            Assert.Equal(book["readProgress"]?["completed"]?.GetValue<bool>() ?? false, row["completed"]!.GetValue<bool>());
            var cover = (await admin.GetAsync($"/api/stripwolf/v1/books/{row["id"]}/thumbnail", Ct)).Headers.ETag!.Tag;
            Assert.Equal($"\"{row["coverETag"]}\"", cover);
        }
        var firstRow = rows.Single(r => r!["id"]!.GetValue<string>() == first)!;
        Assert.Equal(2, firstRow["readPage"]!.GetValue<int>());
        Assert.False(firstRow["completed"]!.GetValue<bool>());

        // a series the caller cannot see behaves like one that does not exist
        using var reader = server.Reader();
        Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/stripwolf/v1/series/{alpha}/book-rows", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/stripwolf/v1/series/0000000000000/book-rows", Ct)).StatusCode);
    }

    [Fact]
    public async Task Thumbnail_batch_streams_covers_within_access()
    {
        using var admin = server.Admin();
        var alpha = (await server.SeriesAsync("Alpha Saga"))["id"]!.GetValue<string>();
        var gamma = (await server.SeriesAsync("Gamma"))["id"]!.GetValue<string>();
        var book = (await server.BooksOfAsync(alpha))[0]!["id"]!.GetValue<string>();
        using var cover = await admin.GetAsync($"/api/stripwolf/v1/books/{book}/thumbnail", Ct);
        var coverBytes = await cover.Content.ReadAsByteArrayAsync(Ct);
        var coverTag = cover.Headers.ETag!.Tag.Trim('"');

        var request = new
        {
            items = new object[]
            {
                new { kind = "series", id = alpha },
                new { kind = "book", id = book, etag = coverTag },
                new { kind = "book", id = book, etag = "\"old\"" },
                new { kind = "series", id = "0000000000000" },
                new { kind = "series", id = gamma },
            },
        };
        using var response = await admin.PostAsJsonAsync("/api/stripwolf/v1/thumbnails", request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/vnd.stripwolf.thumbnails", response.Content.Headers.ContentType!.MediaType);
        var entries = ParseBatch(await response.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal(5, entries.Count);
        Assert.Equal((byte)0, entries[0].Status);
        Assert.Equal(("series", alpha, "image/jpeg"), (entries[0].Kind, entries[0].Id, entries[0].MediaType));
        Assert.Equal(coverBytes, entries[0].Data); // Alpha shows its first book's cover
        Assert.Equal(coverTag, entries[0].ETag);
        Assert.Equal((byte)1, entries[1].Status);
        Assert.Equal(coverTag, entries[1].ETag);
        Assert.Empty(entries[1].Data);
        Assert.Equal((byte)0, entries[2].Status);
        Assert.Equal(coverBytes, entries[2].Data);
        Assert.Equal((byte)2, entries[3].Status);
        Assert.Equal("", entries[3].ETag);
        Assert.Equal((byte)0, entries[4].Status);

        // the reader gets "missing" for everything outside its library, exactly like an unknown id
        using var reader = server.Reader();
        using var readerResponse = await reader.PostAsJsonAsync("/api/stripwolf/v1/thumbnails", request, Ct);
        var readerEntries = ParseBatch(await readerResponse.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal([2, 2, 2, 2, 0], readerEntries.Select(e => (int)e.Status));
        Assert.All(readerEntries.Take(4), e => Assert.Empty(e.Data));

        // bounds
        var tooMany = new { items = Enumerable.Range(0, 101).Select(_ => new { kind = "book", id = book }).ToArray() };
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/stripwolf/v1/thumbnails", tooMany, Ct)).StatusCode);
        var hundred = new { items = Enumerable.Range(0, 100).Select(_ => new { kind = "book", id = book, etag = coverTag }).ToArray() };
        Assert.Equal(100, ParseBatch(await (await admin.PostAsJsonAsync("/api/stripwolf/v1/thumbnails", hundred, Ct)).Content.ReadAsByteArrayAsync(Ct)).Count);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/stripwolf/v1/thumbnails", new { items = new[] { new { kind = "user", id = book } } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/stripwolf/v1/thumbnails", new { items = new[] { new { kind = "book", id = "../x" } } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync("/api/stripwolf/v1/thumbnails", new StringContent("nope", Encoding.UTF8, "application/json"), Ct)).StatusCode);
    }

    [Fact]
    public async Task Read_progress_batch_is_last_writer_wins()
    {
        using var admin = server.Admin();
        var beta = (await server.SeriesAsync("Beta"))["id"]!.GetValue<string>();
        var book = (await server.BooksOfAsync(beta))[0]!["id"]!.GetValue<string>();
        var gamma = (await server.SeriesAsync("Gamma"))["id"]!.GetValue<string>();
        var gammaBook = (await server.BooksOfAsync(gamma))[0]!["id"]!.GetValue<string>();
        var t0 = DateTime.UtcNow.AddMinutes(-10);

        var first = await TestServer.JsonAsync(await admin.PutAsJsonAsync("/api/stripwolf/v1/read-progress", new
        {
            items = new object[]
            {
                new { bookId = book, page = 1, timestamp = t0.AddMinutes(2), deviceId = "tablet", deviceName = "Tablet" },
                new { bookId = "0000000000000", page = 1, timestamp = t0 },
                new { bookId = gammaBook, page = 99, timestamp = t0 },
            },
        }, Ct));
        var results = first["results"]!.AsArray();
        Assert.Equal("applied", results[0]!["status"]!.GetValue<string>());
        Assert.Equal(1, results[0]!["current"]!["page"]!.GetValue<int>());
        Assert.Equal("Tablet", results[0]!["current"]!["deviceName"]!.GetValue<string>());
        Assert.Equal("notFound", results[1]!["status"]!.GetValue<string>());
        Assert.Equal("invalid", results[2]!["status"]!.GetValue<string>());

        // an older change loses and gets the winning state back; a newer one wins
        var stale = await TestServer.JsonAsync(await admin.PutAsJsonAsync("/api/stripwolf/v1/read-progress", new
        {
            items = new object[] { new { bookId = book, completed = true, timestamp = t0 } },
        }, Ct));
        Assert.Equal("stale", stale["results"]![0]!["status"]!.GetValue<string>());
        Assert.False(stale["results"]![0]!["current"]!["completed"]!.GetValue<bool>());
        var newer = await TestServer.JsonAsync(await admin.PutAsJsonAsync("/api/stripwolf/v1/read-progress", new
        {
            items = new object[] { new { bookId = book, completed = true, timestamp = t0.AddMinutes(3) } },
        }, Ct));
        Assert.True(newer["results"]![0]!["current"]!["completed"]!.GetValue<bool>());

        // a timestamp from the future is clamped to the server's clock, so a later real change still wins
        await admin.PutAsJsonAsync("/api/stripwolf/v1/read-progress", new { items = new object[] { new { bookId = book, page = 1, timestamp = DateTime.UtcNow.AddYears(5) } } }, Ct);
        await Task.Delay(1100, Ct);
        var later = await TestServer.JsonAsync(await admin.PutAsJsonAsync("/api/stripwolf/v1/read-progress", new
        {
            items = new object[] { new { bookId = book, deleted = true, timestamp = DateTime.UtcNow } },
        }, Ct));
        Assert.Equal("applied", later["results"]![0]!["status"]!.GetValue<string>());
        Assert.Null(later["results"]![0]!["current"]);
        Assert.Null((await TestServer.JsonAsync(await admin.GetAsync($"/api/stripwolf/v1/books/{book}", Ct)))["readProgress"]);

        // the reader cannot write progress in another library
        using var reader = server.Reader();
        var hidden = await TestServer.JsonAsync(await reader.PutAsJsonAsync("/api/stripwolf/v1/read-progress", new
        {
            items = new object[] { new { bookId = book, page = 1, timestamp = DateTime.UtcNow } },
        }, Ct));
        Assert.Equal("notFound", hidden["results"]![0]!["status"]!.GetValue<string>());

        // bounds
        var tooMany = new { items = Enumerable.Range(0, 1001).Select(_ => new { bookId = book, page = 1, timestamp = DateTime.UtcNow }).ToArray() };
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/stripwolf/v1/read-progress", tooMany, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/stripwolf/v1/read-progress", new { items = new[] { new { bookId = book, page = 1 } } }, Ct)).StatusCode);
    }
}
