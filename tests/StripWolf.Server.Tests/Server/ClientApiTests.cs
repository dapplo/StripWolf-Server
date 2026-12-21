using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// Every request the StripWolf client (KomgaApiService) sends, with the X-API-Key header, parsed with strict copies of its models
/// </summary>
public class ClientApiTests(ScannedServer server) : IClassFixture<ScannedServer>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private static async Task<T> ReadAsync<T>(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        return await ClientJson.ReadAsync<T>(response);
    }

    private async Task<ClientSeries> SeriesAsync(string title) =>
        (await ReadAsync<ClientPage<ClientSeries>>(server.Admin().GetAsync("/api/stripwolf/v1/series?unpaged=true", Ct))).Content.Single(series => series.Metadata.Title == title);

    private async Task<List<ClientBook>> BooksAsync(string seriesId) =>
        (await ReadAsync<ClientPage<ClientBook>>(server.Admin().GetAsync($"/api/stripwolf/v1/series/{seriesId}/books?unpaged=true", Ct))).Content;

    [Fact]
    public async Task Libraries()
    {
        using var client = server.Admin();
        var libraries = await ReadAsync<List<ClientLibrary>>(client.GetAsync("/api/stripwolf/v1/libraries", Ct));
        Assert.Equal(["Comics", "Other"], libraries.Select(library => library.Name).Order());
        var comics = libraries.Single(library => library.Name == "Comics");
        Assert.Equal(server.LibraryId, comics.Id);
        Assert.False(comics.Unavailable);
        Assert.Equal(Path.GetFullPath(server.LibraryPath), comics.Root);
    }

    [Fact]
    public async Task Series_list_with_POST_and_GET_and_prefix_filters()
    {
        using var client = server.Admin();
        const string paging = "page=0&size=20&sort=metadata.titleSort,asc";

        var all = await ReadAsync<ClientPage<ClientSeries>>(client.PostAsync($"/api/stripwolf/v1/series/list?{paging}",
            Json($$$$"""{"condition":{"libraryId":{"operator":"is","value":"{{{{server.LibraryId}}}}"}}}"""), Ct));
        Assert.Equal(["Alpha Saga", "Beta", "Lonely"], all.Content.Select(series => series.Metadata.Title));
        Assert.Equal(3, all.TotalElements);
        Assert.True(all.First);
        Assert.True(all.Last);
        Assert.True(all.Pageable.Sort.Sorted);

        var alpha = await ReadAsync<ClientPage<ClientSeries>>(client.PostAsync($"/api/stripwolf/v1/series/list?{paging}",
            Json($$$$"""{"condition":{"allOf":[{"libraryId":{"operator":"is","value":"{{{{server.LibraryId}}}}"}},{"title":{"operator":"beginsWith","value":"A"}}]}}"""), Ct));
        Assert.Equal("Alpha Saga", Assert.Single(alpha.Content).Metadata.Title);

        var get = await ReadAsync<ClientPage<ClientSeries>>(client.GetAsync(
            $"/api/stripwolf/v1/series?{paging}&library_id={server.LibraryId}&search_regex={Uri.EscapeDataString("^B.*,TITLE")}", Ct));
        Assert.Equal("Beta", Assert.Single(get.Content).Metadata.Title);

        var escaped = await ReadAsync<ClientPage<ClientSeries>>(client.GetAsync(
            $"/api/stripwolf/v1/series?{paging}&search_regex={Uri.EscapeDataString(@"^Alpha\ S.*,TITLE")}", Ct));
        Assert.Equal("Alpha Saga", Assert.Single(escaped.Content).Metadata.Title);

        var digits = await ReadAsync<ClientPage<ClientSeries>>(client.GetAsync(
            $"/api/stripwolf/v1/series?{paging}&search_regex={Uri.EscapeDataString("^[0-9].*,TITLE")}", Ct));
        Assert.Empty(digits.Content);

        var digitsPost = await ReadAsync<ClientPage<ClientSeries>>(client.PostAsync($"/api/stripwolf/v1/series/list?{paging}",
            Json("""{"condition":{"anyOf":[{"title":{"operator":"beginsWith","value":"0"}},{"title":{"operator":"beginsWith","value":"1"}}]}}"""), Ct));
        Assert.Empty(digitsPost.Content);
    }

    [Fact]
    public async Task Search_series_and_books()
    {
        using var client = server.Admin();
        var series = await ReadAsync<ClientPage<ClientSeries>>(client.PostAsync("/api/stripwolf/v1/series/list?page=0&size=20", Json("""{"fullTextSearch":"saga"}"""), Ct));
        Assert.Equal("Alpha Saga", Assert.Single(series.Content).Metadata.Title);
        var seriesGet = await ReadAsync<ClientPage<ClientSeries>>(client.GetAsync("/api/stripwolf/v1/series?page=0&size=20&search=saga", Ct));
        Assert.Single(seriesGet.Content);

        var books = await ReadAsync<ClientPage<ClientBook>>(client.PostAsync("/api/stripwolf/v1/books/list?page=0&size=20", Json("""{"fullTextSearch":"Chapter 2"}"""), Ct));
        Assert.Contains(books.Content, book => book.Metadata!.Title == "Chapter 2");
        var booksGet = await ReadAsync<ClientPage<ClientBook>>(client.GetAsync("/api/stripwolf/v1/books?page=0&size=20&search=" + Uri.EscapeDataString("Chapter 2"), Ct));
        Assert.Contains(booksGet.Content, book => book.Metadata!.Title == "Chapter 2");
    }

    [Fact]
    public async Task Series_by_id_with_ComicInfo_metadata()
    {
        var alpha = await SeriesAsync("Alpha Saga");
        using var client = server.Admin();
        var series = await ReadAsync<ClientSeries>(client.GetAsync($"/api/stripwolf/v1/series/{alpha.Id}", Ct));
        Assert.Equal("Alpha", series.Name);
        Assert.Equal(2, series.BooksCount);
        Assert.Equal(server.LibraryId, series.LibraryId);
        Assert.False(series.Oneshot);
        Assert.Equal("RIGHT_TO_LEFT", series.Metadata.ReadingDirection);
        Assert.Equal("Wolf Press", series.Metadata.Publisher);
        Assert.Equal("en", series.Metadata.Language);
        Assert.Equal(13, series.Metadata.AgeRating);
        Assert.Equal(2, series.Metadata.TotalBookCount);
        Assert.Equal(["adventure", "fantasy"], series.Metadata.Genres.Order());

        var lonely = await SeriesAsync("Lonely");
        Assert.True(lonely.Oneshot);

        using var missing = await client.GetAsync("/api/stripwolf/v1/series/does-not-exist", Ct);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Book_metadata_from_ComicInfo()
    {
        var alpha = await SeriesAsync("Alpha Saga");
        var book = (await BooksAsync(alpha.Id)).First();
        Assert.Equal("Alpha 001", book.Name);
        Assert.Equal("Chapter 1", book.Metadata!.Title);
        Assert.Equal("1", book.Metadata.Number);
        Assert.Equal(1f, book.Metadata.NumberSort);
        Assert.Equal("2020-03-15", book.Metadata.ReleaseDate);
        Assert.Equal("9780306406157", book.Metadata.Isbn);
        Assert.Equal("https://example.com/alpha/1", Assert.Single(book.Metadata.Links).Url);
        Assert.Contains(book.Metadata.Authors, author => author is { Name: "Walter Words", Role: "writer" });
        Assert.Contains(book.Metadata.Authors, author => author is { Name: "Carl Cover", Role: "cover" });
        Assert.Equal(["dragons", "quest"], book.Metadata.Tags.Order());
        Assert.Equal("READY", book.Media!.Status);
        Assert.Equal("application/zip", book.Media.MediaType);
        Assert.Equal(3, book.Media.PagesCount);
        Assert.Equal("Alpha Saga", book.SeriesTitle);
    }

    [Fact]
    public async Task Series_thumbnail_is_conditional()
    {
        var alpha = await SeriesAsync("Alpha Saga");
        using var client = server.Admin();
        using var first = await client.GetAsync($"/api/stripwolf/v1/series/{alpha.Id}/thumbnail", Ct);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("image/jpeg", first.Content.Headers.ContentType?.MediaType);
        var etag = first.Headers.ETag;
        Assert.NotNull(etag);
        Assert.False(etag.IsWeak);
        Assert.Contains("private", first.Headers.CacheControl?.ToString());

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/stripwolf/v1/series/{alpha.Id}/thumbnail");
        request.Headers.IfNoneMatch.Add(etag);
        using var second = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
    }

    [Fact]
    public async Task Books_of_a_series_GET_and_POST()
    {
        var alpha = await SeriesAsync("Alpha Saga");
        using var client = server.Admin();
        var get = await ReadAsync<ClientPage<ClientBook>>(client.GetAsync($"/api/stripwolf/v1/series/{alpha.Id}/books?page=0&size=20", Ct));
        Assert.Equal(["Alpha 001", "Alpha 002"], get.Content.Select(book => book.Name));

        var post = await ReadAsync<ClientPage<ClientBook>>(client.PostAsync("/api/stripwolf/v1/books/list?page=0&size=20&sort=metadata.numberSort,asc",
            Json($$$$"""{"condition":{"seriesId":{"operator":"is","value":"{{{{alpha.Id}}}}"}}}"""), Ct));
        Assert.Equal(["Alpha 001", "Alpha 002"], post.Content.Select(book => book.Name));
    }

    [Fact]
    public async Task Books_list_by_library_and_by_several_series()
    {
        var alpha = await SeriesAsync("Alpha Saga");
        var beta = await SeriesAsync("Beta");
        using var client = server.Admin();

        var all = await ReadAsync<ClientPage<ClientBook>>(client.GetAsync("/api/stripwolf/v1/books?page=0&size=20", Ct));
        Assert.Equal(5, all.TotalElements);
        var library = await ReadAsync<ClientPage<ClientBook>>(client.PostAsync("/api/stripwolf/v1/books/list?page=0&size=20",
            Json($$$$"""{"condition":{"libraryId":{"operator":"is","value":"{{{{server.OtherLibraryId}}}}"}}}"""), Ct));
        Assert.Equal("Gamma 1", Assert.Single(library.Content).Name);
        var libraryGet = await ReadAsync<ClientPage<ClientBook>>(client.GetAsync($"/api/stripwolf/v1/books?page=0&size=20&library_id={server.OtherLibraryId}", Ct));
        Assert.Single(libraryGet.Content);

        var several = await ReadAsync<ClientPage<ClientBook>>(client.PostAsync("/api/stripwolf/v1/books/list?page=0&size=200&sort=metadata.numberSort,asc",
            Json($$$$"""{"condition":{"anyOf":[{"seriesId":{"operator":"is","value":"{{{{alpha.Id}}}}"}},{"seriesId":{"operator":"is","value":"{{{{beta.Id}}}}"}}]}}"""), Ct));
        Assert.Equal(3, several.TotalElements);
    }

    [Fact]
    public async Task Book_by_id_pages_and_page()
    {
        var alpha = await SeriesAsync("Alpha Saga");
        var bookId = (await BooksAsync(alpha.Id)).First().Id;
        using var client = server.Admin();

        var book = await ReadAsync<ClientBook>(client.GetAsync($"/api/stripwolf/v1/books/{bookId}", Ct));
        Assert.Equal(bookId, book.Id);

        // Natural order: page-1, page-2, page-10
        var pages = await ReadAsync<List<ClientPageInfo>>(client.GetAsync($"/api/stripwolf/v1/books/{bookId}/pages", Ct));
        Assert.All(pages, page => Assert.Equal("", page.FileName));
        pages = await ReadAsync<List<ClientPageInfo>>(client.GetAsync($"/api/stripwolf/v1/books/{bookId}/pages?fileNames=true", Ct));
        Assert.Equal(["page-1.jpg", "page-2.png", "page-10.jpg"], pages.Select(page => page.FileName));
        Assert.Equal([1, 2, 3], pages.Select(page => page.Number));
        Assert.All(pages, page => Assert.Equal((400, 600), (page.Width, page.Height)));

        using var page = await client.GetAsync($"/api/stripwolf/v1/books/{bookId}/pages/2", Ct);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("image/png", page.Content.Headers.ContentType?.MediaType);
        Assert.NotNull(page.Headers.ETag);
        var bytes = await page.Content.ReadAsByteArrayAsync(Ct);
        Assert.Equal(0x89, bytes[0]);

        using var thumbnail = await client.GetAsync($"/api/stripwolf/v1/books/{bookId}/thumbnail", Ct);
        Assert.Equal(HttpStatusCode.OK, thumbnail.StatusCode);
        Assert.Equal("image/jpeg", thumbnail.Content.Headers.ContentType?.MediaType);

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/stripwolf/v1/books/{bookId}/thumbnail");
        request.Headers.IfNoneMatch.Add(thumbnail.Headers.ETag!);
        using var notModified = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);
    }

    [Fact]
    public async Task File_download_supports_ranges()
    {
        var alpha = await SeriesAsync("Alpha Saga");
        var bookId = (await BooksAsync(alpha.Id)).First().Id;
        var path = Path.Combine(server.LibraryPath, "Alpha", "Alpha 001.cbz");
        var expected = await File.ReadAllBytesAsync(path, Ct);
        using var client = server.Admin();

        using var full = await client.GetAsync($"/api/stripwolf/v1/books/{bookId}/file", Ct);
        Assert.Equal(HttpStatusCode.OK, full.StatusCode);
        Assert.Equal(expected, await full.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal("bytes", full.Headers.AcceptRanges.Single());
        var etag = full.Headers.ETag!;
        Assert.False(etag.IsWeak);
        Assert.NotNull(full.Content.Headers.LastModified);
        Assert.Equal("Alpha 001.cbz", full.Content.Headers.ContentDisposition?.FileNameStar ?? full.Content.Headers.ContentDisposition?.FileName?.Trim('"'));

        using (var request = new HttpRequestMessage(HttpMethod.Get, $"/api/stripwolf/v1/books/{bookId}/file"))
        {
            request.Headers.Range = new RangeHeaderValue(10, 109);
            request.Headers.IfRange = new RangeConditionHeaderValue(etag);
            using var partial = await client.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);
            Assert.Equal(10, partial.Content.Headers.ContentRange!.From);
            Assert.Equal(109, partial.Content.Headers.ContentRange.To);
            Assert.Equal(expected.Length, partial.Content.Headers.ContentRange.Length);
            Assert.Equal(expected[10..110], await partial.Content.ReadAsByteArrayAsync(Ct));
        }

        using (var request = new HttpRequestMessage(HttpMethod.Get, $"/api/stripwolf/v1/books/{bookId}/file"))
        {
            // A changed file (other validator): the whole file
            request.Headers.Range = new RangeHeaderValue(10, 109);
            request.Headers.IfRange = new RangeConditionHeaderValue(new EntityTagHeaderValue("\"other\""));
            using var whole = await client.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
            Assert.Equal(expected.Length, (await whole.Content.ReadAsByteArrayAsync(Ct)).Length);
        }

        using (var request = new HttpRequestMessage(HttpMethod.Get, $"/api/stripwolf/v1/books/{bookId}/file"))
        {
            request.Headers.Range = new RangeHeaderValue(expected.Length + 10, null);
            using var unsatisfiable = await client.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, unsatisfiable.StatusCode);
            Assert.Equal(expected.Length, unsatisfiable.Content.Headers.ContentRange?.Length);
        }
    }

    [Fact]
    public async Task Read_progress_in_progress_and_on_deck()
    {
        var beta = await SeriesAsync("Beta");
        var alpha = await SeriesAsync("Alpha Saga");
        var betaBook = (await BooksAsync(beta.Id)).Single();
        var alphaBooks = await BooksAsync(alpha.Id);
        // A user of its own, so the other tests' progress does not interfere
        using var client = await NewUserAsync();

        using (var update = await client.PatchAsync($"/api/stripwolf/v1/books/{betaBook.Id}/read-progress", Json("""{"page":1,"completed":false}"""), Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, update.StatusCode);
        }
        var book = await ReadAsync<ClientBook>(client.GetAsync($"/api/stripwolf/v1/books/{betaBook.Id}", Ct));
        Assert.Equal(1, book.ReadProgress!.Page);
        Assert.False(book.ReadProgress.Completed);

        var inProgress = await ReadAsync<ClientPage<ClientBook>>(client.PostAsync("/api/stripwolf/v1/books/list?page=0&size=20&sort=readProgress.lastModified,desc",
            Json("""{"condition":{"readStatus":{"operator":"is","value":"IN_PROGRESS"}}}"""), Ct));
        Assert.Equal(betaBook.Id, Assert.Single(inProgress.Content).Id);
        var inProgressGet = await ReadAsync<ClientPage<ClientBook>>(client.GetAsync("/api/stripwolf/v1/books?page=0&size=20&read_status=IN_PROGRESS&sort=readProgress.lastModified,desc", Ct));
        Assert.Equal(betaBook.Id, Assert.Single(inProgressGet.Content).Id);

        // StripWolf marks a book read with page 0 and completed=true
        using (var read = await client.PatchAsync($"/api/stripwolf/v1/books/{alphaBooks[0].Id}/read-progress", Json("""{"page":0,"completed":true}"""), Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, read.StatusCode);
        }
        var completed = await ReadAsync<ClientBook>(client.GetAsync($"/api/stripwolf/v1/books/{alphaBooks[0].Id}", Ct));
        Assert.True(completed.ReadProgress!.Completed);
        Assert.Equal(3, completed.ReadProgress.Page);

        var onDeck = await ReadAsync<ClientPage<ClientBook>>(client.GetAsync("/api/stripwolf/v1/books/ondeck?page=0&size=20", Ct));
        Assert.Equal(alphaBooks[1].Id, Assert.Single(onDeck.Content).Id);

        var series = await ReadAsync<ClientSeries>(client.GetAsync($"/api/stripwolf/v1/series/{alpha.Id}", Ct));
        Assert.Equal(1, series.BooksReadCount);
        Assert.Equal(1, series.BooksUnreadCount);

        using (var delete = await client.DeleteAsync($"/api/stripwolf/v1/books/{betaBook.Id}/read-progress", Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        }
        var cleared = await ReadAsync<ClientBook>(client.GetAsync($"/api/stripwolf/v1/books/{betaBook.Id}", Ct));
        Assert.Null(cleared.ReadProgress);

        using var outOfRange = await client.PatchAsync($"/api/stripwolf/v1/books/{betaBook.Id}/read-progress", Json("""{"page":99}"""), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, outOfRange.StatusCode);
        using var noPage = await client.PatchAsync($"/api/stripwolf/v1/books/{betaBook.Id}/read-progress", Json("""{"completed":false}"""), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, noPage.StatusCode);
    }

    private async Task<HttpClient> NewUserAsync()
    {
        var email = $"user-{Guid.NewGuid():N}@example.com";
        using (var admin = server.Admin())
        {
            await TestServer.JsonAsync(await admin.PostAsync("/api/stripwolf/v1/admin/users",
                Json($$$$"""{"email":"{{{{email}}}}","password":"password-123","roles":["PAGE_STREAMING","FILE_DOWNLOAD"],"sharedLibraries":{"all":true,"libraryIds":[]}}"""), Ct));
        }
        using var basic = server.WithBasic(email, "password-123");
        var key = (await TestServer.JsonAsync(await basic.PostAsync("/api/stripwolf/v1/users/me/api-keys", Json("""{"comment":"test"}"""), Ct)))["key"]!.GetValue<string>();
        return server.WithApiKey(key);
    }

    [Fact]
    public async Task Latest_books_and_series()
    {
        using var client = server.Admin();
        var books = await ReadAsync<ClientPage<ClientBook>>(client.GetAsync("/api/stripwolf/v1/books/latest?page=0&size=20", Ct));
        Assert.Equal(5, books.TotalElements);
        var series = await ReadAsync<ClientPage<ClientSeries>>(client.GetAsync("/api/stripwolf/v1/series/latest?page=0&size=20", Ct));
        Assert.Equal(4, series.TotalElements);
    }

    [Fact]
    public async Task Read_lists_from_ComicInfo()
    {
        using var client = server.Admin();
        var lists = await ReadAsync<ClientPage<ClientReadList>>(client.GetAsync("/api/stripwolf/v1/readlists?page=0&size=20", Ct));
        var arc = Assert.Single(lists.Content);
        Assert.Equal("The Long Arc", arc.Name);
        Assert.Equal(2, arc.BookIds.Count);
        Assert.True(arc.Ordered);

        var byId = await ReadAsync<ClientReadList>(client.GetAsync($"/api/stripwolf/v1/readlists/{arc.Id}", Ct));
        Assert.Equal(arc.BookIds, byId.BookIds);

        var books = await ReadAsync<ClientPage<ClientBook>>(client.GetAsync($"/api/stripwolf/v1/readlists/{arc.Id}/books?page=0&size=20", Ct));
        Assert.Equal(arc.BookIds, books.Content.Select(book => book.Id));

        using var thumbnail = await client.GetAsync($"/api/stripwolf/v1/readlists/{arc.Id}/thumbnail", Ct);
        Assert.Equal(HttpStatusCode.OK, thumbnail.StatusCode);
        Assert.Equal("image/jpeg", thumbnail.Content.Headers.ContentType?.MediaType);
        Assert.True((await thumbnail.Content.ReadAsByteArrayAsync(Ct)).Length > 100);

        using (var patch = await client.PatchAsync($"/api/stripwolf/v1/readlists/{arc.Id}", Json("""{"summary":"An arc"}"""), Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode);
        }
        var patched = await ReadAsync<ClientReadList>(client.GetAsync($"/api/stripwolf/v1/readlists/{arc.Id}", Ct));
        Assert.Equal("An arc", patched.Summary);
        Assert.Equal("The Long Arc", patched.Name);
    }

    [Fact]
    public async Task Capability_probe_and_version()
    {
        using var client = server.Admin();
        var probe = await ReadAsync<ClientPage<ClientSeries>>(client.PostAsync("/api/stripwolf/v1/series/list?page=0&size=1", Json("{}"), Ct));
        Assert.Single(probe.Content);
        Assert.Equal(1, probe.Size);

        using var info = await client.GetAsync("/api/stripwolf/v1/actuator/info", Ct);
        var json = await TestServer.JsonAsync(info);
        Assert.False(string.IsNullOrEmpty(json["build"]!["version"]!.GetValue<string>()));

        using var reader = server.Reader();
        using var forbidden = await reader.GetAsync("/api/stripwolf/v1/actuator/info", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }
}
