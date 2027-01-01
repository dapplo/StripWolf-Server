using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.Json;
using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Client.Services;

/// <summary>
/// Adds <c>X-Requested-With: XMLHttpRequest</c> to every request (required by the server for cookie-authenticated writes), and
/// <c>X-StripWolf-Refresh</c> to the requests nobody reads from: live reloads (<c>live</c>) and everything the admin pages ask for
/// (<c>admin</c>), so working in the admin section never slows a scan down
/// </summary>
public sealed class XhrHeaderHandler(Func<string>? currentPage = null, Action? serverStarting = null) : DelegatingHandler
{
    /// <summary>On every answer of the server's starting page (it answers while the server prepares a start)</summary>
    public const string StartingHeader = "X-StripWolf-Starting";

    private int _starting;

    /// <summary>
    /// True while a page reloads itself after a live update: its requests carry <c>X-StripWolf-Refresh: live</c>, so the server does
    /// not count them as someone waiting (a scan keeps all its workers)
    /// </summary>
    public static readonly AsyncLocal<bool> LiveRefresh = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
        if (LiveRefresh.Value)
        {
            request.Headers.TryAddWithoutValidation("X-StripWolf-Refresh", "live");
        }
        else if (currentPage is not null && IsAdminPage(currentPage()))
        {
            request.Headers.TryAddWithoutValidation("X-StripWolf-Refresh", "admin");
        }
        return serverStarting is null ? base.SendAsync(request, cancellationToken) : SendWatchingAsync(request, cancellationToken);
    }

    // The server restarted (an update, a restore) and prepares its start: the page loads again, so the browser shows the starting
    // page, which comes back to the same address once the server is ready. Once only: the reload ends this client anyway.
    private async Task<HttpResponseMessage> SendWatchingAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        if (response.Headers.Contains(StartingHeader) && Interlocked.Exchange(ref _starting, 1) == 0)
        {
            serverStarting!();
        }
        return response;
    }

    /// <summary>A page of the admin section, from its path relative to the base address (<c>admin/libraries?x=1</c>)</summary>
    public static bool IsAdminPage(string relativePath) =>
        relativePath.Equals("admin", StringComparison.OrdinalIgnoreCase)
        || relativePath.StartsWith("admin/", StringComparison.OrdinalIgnoreCase)
        || relativePath.StartsWith("admin?", StringComparison.OrdinalIgnoreCase)
        || relativePath.StartsWith("admin#", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Appended to the address of an image an admin page shows (images carry no headers of their own), so the server does not count
    /// it as someone reading
    /// </summary>
    public const string AdminImageQuery = "refresh=admin";
}

/// <summary>A non-success answer of the API</summary>
public sealed class ApiException(HttpStatusCode status, string message, TimeSpan? retryAfter = null, long? uploadOffset = null) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;

    /// <summary>From <c>Retry-After</c> on 429</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;

    /// <summary>From <c>Upload-Offset</c> on an upload's 409: the bytes the server has, so the upload goes on from there</summary>
    public long? UploadOffset { get; } = uploadOffset;
}

/// <summary>
/// Typed access to the Komga-compatible API. All JSON goes through the source-generated <see cref="KomgaJsonContext"/>
/// (trimming-safe). A 401 anywhere except sign-in raises <see cref="Unauthorized"/> so the shell can redirect to the login page.
/// </summary>
public sealed class ApiClient(HttpClient http)
{
    private static KomgaJsonContext Json => KomgaJsonContext.Default;

    /// <summary>Raised when a request answers 401 (session expired or signed out elsewhere)</summary>
    public event Action? Unauthorized;

    // ---------- plumbing ----------

    public async Task<T> GetAsync<T>(string url, JsonTypeInfo<T> type, CancellationToken ct = default)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(type, ct))!;
    }

    /// <summary>GET that answers null on 404 (e.g. no next book)</summary>
    public async Task<T?> GetOrNullAsync<T>(string url, JsonTypeInfo<T> type, CancellationToken ct = default) where T : class
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        await EnsureSuccessAsync(response, ct);
        return await response.Content.ReadFromJsonAsync(type, ct);
    }

    public async Task<TResult> SendAsync<TBody, TResult>(HttpMethod method, string url, TBody body, JsonTypeInfo<TBody> bodyType, JsonTypeInfo<TResult> resultType, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body, bodyType) };
        using var response = await http.SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(resultType, ct))!;
    }

    public async Task SendAsync<TBody>(HttpMethod method, string url, TBody body, JsonTypeInfo<TBody> bodyType, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body, bodyType) };
        using var response = await http.SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);
    }

    public async Task SendAsync(HttpMethod method, string url, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(method, url);
        using var response = await http.SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);
    }

    /// <summary>A request without a body that is answered with one</summary>
    public async Task<TResult> SendAsync<TResult>(HttpMethod method, string url, JsonTypeInfo<TResult> resultType, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(method, url);
        using var response = await http.SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(resultType, ct))!;
    }

    /// <summary>POST of an already serialized JSON body (search requests, see <see cref="SearchBody"/>)</summary>
    public async Task<T> PostJsonTextAsync<T>(string url, string json, JsonTypeInfo<T> type, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        using var response = await http.SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(type, ct))!;
    }

    private async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct, bool signIn = false)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }
        if (response.StatusCode == HttpStatusCode.Unauthorized && !signIn)
        {
            Unauthorized?.Invoke();
        }
        var message = "";
        try
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            if (text.Length is > 0 and < 8192 && text.TrimStart().StartsWith('{'))
            {
                var error = JsonSerializer.Deserialize(text, Json.KomgaErrorDto);
                message = error?.Message ?? "";
            }
        }
        catch (JsonException)
        {
            // not a Spring error body: the status text is enough
        }
        TimeSpan? retryAfter = response.Headers.RetryAfter switch
        {
            { Delta: { } delta } => delta,
            { Date: { } date } => date - DateTimeOffset.UtcNow,
            _ => null,
        };
        long? uploadOffset = response.Headers.TryGetValues("Upload-Offset", out var offsets)
            && long.TryParse(offsets.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var offset) ? offset : null;
        throw new ApiException(response.StatusCode, string.IsNullOrWhiteSpace(message) ? $"{(int)response.StatusCode} {response.ReasonPhrase}" : message,
            retryAfter, uploadOffset);
    }

    // ---------- claim and sign-in ----------

    public Task<ClaimStatusDto> ClaimStatusAsync(CancellationToken ct = default) => GetAsync("api/stripwolf/v1/claim", Json.ClaimStatusDto, ct);

    /// <summary>Whether the server accepts a reset code for a lost admin password now</summary>
    public Task<PasswordResetStatusDto> PasswordResetStatusAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/password-reset", AdminJsonContext.Default.PasswordResetStatusDto, ct);

    /// <summary>Sets a new admin password with the server's one-time code: 403 wrong code, 400 unclear account or weak password, 404 not possible now</summary>
    public Task<PasswordResetResultDto> ResetPasswordAsync(PasswordResetRequestDto body, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/stripwolf/v1/password-reset", body, AdminJsonContext.Default.PasswordResetRequestDto, AdminJsonContext.Default.PasswordResetResultDto, ct);

    public async Task<UserDto> ClaimAsync(string email, string password, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/stripwolf/v1/claim");
        request.Headers.TryAddWithoutValidation("X-Komga-Email", email);
        request.Headers.TryAddWithoutValidation("X-Komga-Password", password);
        using var response = await http.SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct, signIn: true);
        return (await response.Content.ReadFromJsonAsync(Json.UserDto, ct))!;
    }

    /// <summary>Signs in with Basic credentials once; the server answers with the session cookie used from then on</summary>
    public async Task<UserDto> SignInAsync(string email, string password, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/stripwolf/v1/users/me?remember-me=true");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(email + ":" + password)));
        using var response = await http.SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct, signIn: true);
        return (await response.Content.ReadFromJsonAsync(Json.UserDto, ct))!;
    }

    /// <summary>The current user from the cookie session, null when not signed in (no redirect event)</summary>
    public async Task<UserDto?> MeOrNullAsync(CancellationToken ct = default)
    {
        using var response = await http.GetAsync("api/stripwolf/v1/users/me", ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            return null;
        }
        await EnsureSuccessAsync(response, ct, signIn: true);
        return await response.Content.ReadFromJsonAsync(Json.UserDto, ct);
    }

    public async Task LogoutAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/stripwolf/v1/logout");
        using var _ = await http.SendAsync(request);
    }

    /// <summary>Ends every session of the user (all browsers and devices) and every unused pairing code; API keys stay</summary>
    public Task LogoutEverywhereAsync(CancellationToken ct = default) => SendAsync(HttpMethod.Post, "api/stripwolf/v1/users/me/logout-everywhere", ct);

    /// <summary>
    /// Signs this browser in with a one-time code made on another device (<c>POST pairing/sign-in</c>); the server answers with the
    /// session cookie. A wrong code is 400, too many attempts 429.
    /// </summary>
    public async Task<UserDto> SignInWithCodeAsync(StripWolf.Server.Contracts.StripWolf.PairingSignInDto body, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/stripwolf/v1/pairing/sign-in")
        {
            Content = JsonContent.Create(body, StripWolfJsonContext.Default.PairingSignInDto),
        };
        using var response = await http.SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct, signIn: true);
        return (await response.Content.ReadFromJsonAsync(Json.UserDto, ct))!;
    }

    // ---------- libraries ----------

    public Task<List<LibraryDto>> LibrariesAsync(CancellationToken ct = default) => GetAsync("api/stripwolf/v1/libraries", Json.ListLibraryDto, ct);

    /// <summary>The libraries with all their settings (admin API)</summary>
    public Task<List<AdminLibraryDto>> AdminLibrariesAsync(CancellationToken ct = default) => GetAsync("api/stripwolf/v1/admin/libraries", AdminJsonContext.Default.ListAdminLibraryDto, ct);

    public Task<AdminLibraryDto> CreateLibraryAsync(LibraryCreationDto body) => SendAsync(HttpMethod.Post, "api/stripwolf/v1/admin/libraries", body, AdminJsonContext.Default.LibraryCreationDto, AdminJsonContext.Default.AdminLibraryDto);

    public Task UpdateLibraryAsync(string id, LibraryUpdateDto body) => SendAsync(HttpMethod.Patch, $"api/stripwolf/v1/admin/libraries/{Esc(id)}", body, AdminJsonContext.Default.LibraryUpdateDto);

    public Task DeleteLibraryAsync(string id) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/admin/libraries/{Esc(id)}");

    /// <summary>The server's folders below <paramref name="path"/> ("" for the top level), for picking a library folder (admins)</summary>
    public Task<DirectoryListingDto> FoldersAsync(string path, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/stripwolf/v1/admin/filesystem", new DirectoryRequestDto { Path = path }, AdminJsonContext.Default.DirectoryRequestDto, AdminJsonContext.Default.DirectoryListingDto, ct);

    /// <summary>action: scan, analyze, metadata/refresh, empty-trash</summary>
    public Task LibraryActionAsync(string id, string action, bool deep = false) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/admin/libraries/{Esc(id)}/{action}" + (deep ? "?deep=true" : ""));

    // ---------- series ----------

    // The lists as compact rows (docs/stripwolf-api.md, "List rows"): what the cards show, a tenth of the JSON of the full lists. The
    // server counts the total only for the callers that show it; HasMore is always there.

    public Task<StripWolf.Server.Contracts.StripWolf.RowPageDto<StripWolf.Server.Contracts.StripWolf.LibrarySeriesRowDto>> SeriesRowsAsync(string searchJson, int page, int size, string? sort, bool total, CancellationToken ct = default) =>
        PostJsonTextAsync($"api/stripwolf/v1/series/list/rows?page={page}&size={size}" + TotalQuery(total) + SortQuery(sort), searchJson, StripWolfJsonContext.Default.RowPageDtoLibrarySeriesRowDto, ct);

    public Task<List<GroupCountDto>> SeriesAlphabeticalGroupsAsync(string searchJson, CancellationToken ct = default) =>
        PostJsonTextAsync("api/stripwolf/v1/series/list/alphabetical-groups", searchJson, Json.ListGroupCountDto, ct);

    public Task<StripWolf.Server.Contracts.StripWolf.RowPageDto<StripWolf.Server.Contracts.StripWolf.LibrarySeriesRowDto>> SeriesNewAsync(int page, int size, IReadOnlyList<string> libraryIds, bool total, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/series/new/rows?page={page}&size={size}&deleted=false" + TotalQuery(total) + LibraryQuery(libraryIds), StripWolfJsonContext.Default.RowPageDtoLibrarySeriesRowDto, ct);

    public Task<StripWolf.Server.Contracts.StripWolf.RowPageDto<StripWolf.Server.Contracts.StripWolf.LibrarySeriesRowDto>> SeriesUpdatedAsync(int page, int size, IReadOnlyList<string> libraryIds, bool total, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/series/updated/rows?page={page}&size={size}&deleted=false" + TotalQuery(total) + LibraryQuery(libraryIds), StripWolfJsonContext.Default.RowPageDtoLibrarySeriesRowDto, ct);

    public Task<SeriesDto?> SeriesAsync(string id, CancellationToken ct = default) => GetOrNullAsync($"api/stripwolf/v1/series/{Esc(id)}", Json.SeriesDto, ct);

    /// <summary>
    /// The books of a series as compact rows (StripWolf, <c>series/{id}/book-rows</c>): a tenth of the JSON of the Komga list, whose
    /// parsing took most of the time a long series needed to show (about 1.7 ms per <see cref="BookDto"/> in WebAssembly)
    /// </summary>
    public Task<StripWolf.Server.Contracts.StripWolf.SeriesBookListDto> SeriesBookRowsAsync(string id, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/series/{Esc(id)}/book-rows", StripWolfJsonContext.Default.SeriesBookListDto, ct);

    public Task<List<CollectionDto>> SeriesCollectionsAsync(string id, CancellationToken ct = default) => GetAsync($"api/stripwolf/v1/series/{Esc(id)}/collections", Json.ListCollectionDto, ct);

    public Task MarkSeriesAsync(string id, bool read) => SendAsync(read ? HttpMethod.Post : HttpMethod.Delete, $"api/stripwolf/v1/series/{Esc(id)}/read-progress");

    /// <summary>Marks many series read or unread (at most 1000 ids per call)</summary>
    public Task MarkSeriesManyAsync(IReadOnlyList<string> ids, bool read) =>
        SendAsync(HttpMethod.Put, "api/stripwolf/v1/series/read-progress", new StripWolf.Server.Contracts.StripWolf.SeriesReadProgressBulkDto(ids, read),
            StripWolfJsonContext.Default.SeriesReadProgressBulkDto);

    /// <summary>Marks many books read or unread through the progress batch (at most 1000 ids per call)</summary>
    public Task MarkBooksManyAsync(IReadOnlyList<string> ids, bool read)
    {
        var now = DateTime.UtcNow;
        var items = ids.Select(id => new StripWolf.Server.Contracts.StripWolf.ReadProgressBatchItemDto(id, null, read ? true : null, now, Deleted: !read)).ToList();
        return SendAsync(HttpMethod.Put, "api/stripwolf/v1/read-progress", new StripWolf.Server.Contracts.StripWolf.ReadProgressBatchRequestDto(items),
            StripWolfJsonContext.Default.ReadProgressBatchRequestDto, StripWolfJsonContext.Default.ReadProgressBatchResponseDto);
    }

    public Task<StripWolf.Server.Contracts.StripWolf.BulkEditResultDto> BulkEditSeriesAsync(StripWolf.Server.Contracts.StripWolf.SeriesBulkEditDto body) =>
        SendAsync(HttpMethod.Post, "api/stripwolf/v1/series/metadata/bulk", body, StripWolfJsonContext.Default.SeriesBulkEditDto, StripWolfJsonContext.Default.BulkEditResultDto);

    public Task<StripWolf.Server.Contracts.StripWolf.BulkEditResultDto> BulkEditBooksAsync(StripWolf.Server.Contracts.StripWolf.BookBulkEditDto body) =>
        SendAsync(HttpMethod.Post, "api/stripwolf/v1/books/metadata/bulk", body, StripWolfJsonContext.Default.BookBulkEditDto, StripWolfJsonContext.Default.BulkEditResultDto);

    public Task PatchSeriesMetadataAsync(string id, SeriesMetadataUpdateDto body) => SendAsync(HttpMethod.Patch, $"api/stripwolf/v1/series/{Esc(id)}/metadata", body, Json.SeriesMetadataUpdateDto);

    // ---------- books ----------

    /// <summary>The books of a search as compact rows; <see cref="BooksListAsync"/> has every detail, for the pages that show more than a card</summary>
    public Task<StripWolf.Server.Contracts.StripWolf.RowPageDto<StripWolf.Server.Contracts.StripWolf.BookRowDto>> BookRowsAsync(string searchJson, int page, int size, string? sort, bool total, CancellationToken ct = default) =>
        PostJsonTextAsync($"api/stripwolf/v1/books/list/rows?page={page}&size={size}" + TotalQuery(total) + SortQuery(sort), searchJson, StripWolfJsonContext.Default.RowPageDtoBookRowDto, ct);

    public Task<KomgaPage<BookDto>> BooksListAsync(string searchJson, int page, int size, string? sort, CancellationToken ct = default) =>
        PostJsonTextAsync($"api/stripwolf/v1/books/list?page={page}&size={size}" + SortQuery(sort), searchJson, Json.KomgaPageBookDto, ct);

    /// <summary>From when on the user's recent lists show books and series</summary>
    public Task<StripWolf.Server.Contracts.StripWolf.RecentStateDto> RecentAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/recent", StripWolfJsonContext.Default.RecentStateDto, ct);

    /// <summary>The user has seen what the recent lists show up to <paramref name="until"/>; null: as if never marked</summary>
    public Task SetRecentSeenAsync(DateTimeOffset? until, CancellationToken ct = default) => until is { } moment
        ? SendAsync(HttpMethod.Put, "api/stripwolf/v1/recent/seen", new StripWolf.Server.Contracts.StripWolf.RecentSeenDto(moment), StripWolfJsonContext.Default.RecentSeenDto, ct)
        : SendAsync(HttpMethod.Delete, "api/stripwolf/v1/recent/seen", ct);

    /// <summary>The user's own bookmarks in a book, in page order</summary>
    public Task<List<StripWolf.Server.Contracts.StripWolf.PageBookmarkDto>> BookmarksAsync(string bookId, CancellationToken ct = default) =>
        GetAsync(BookmarksUrl(bookId), StripWolfJsonContext.Default.ListPageBookmarkDto, ct);

    /// <summary>Sets the user's bookmark on a page, or changes its note (null: keeps the one it has)</summary>
    public Task<StripWolf.Server.Contracts.StripWolf.PageBookmarkDto> SetBookmarkAsync(string bookId, int page, string? note = null, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Put, $"{BookmarksUrl(bookId)}/{page}", new StripWolf.Server.Contracts.StripWolf.PageBookmarkUpdateDto(note),
            StripWolfJsonContext.Default.PageBookmarkUpdateDto, StripWolfJsonContext.Default.PageBookmarkDto, ct);

    public Task RemoveBookmarkAsync(string bookId, int page, CancellationToken ct = default) => SendAsync(HttpMethod.Delete, $"{BookmarksUrl(bookId)}/{page}", ct);

    /// <summary>The books the user has bookmarks in, the one bookmarked last first</summary>
    public Task<KomgaPage<StripWolf.Server.Contracts.StripWolf.BookmarkedBookDto>> BookmarkedBooksAsync(int page, int size, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/bookmarks?page={page}&size={size}", StripWolfJsonContext.Default.KomgaPageBookmarkedBookDto, ct);

    private static string BookmarksUrl(string bookId) => $"api/stripwolf/v1/books/{Esc(bookId)}/bookmarks";

    // ---------- want to read, set aside and the reading history (docs/stripwolf-api.md) ----------

    /// <summary>The user's marks on books and series, use <see cref="MyMarks"/></summary>
    public Task<List<StripWolf.Server.Contracts.StripWolf.ReadingMarkDto>> ReadingMarksAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/reading-marks", StripWolfJsonContext.Default.ListReadingMarkDto, ct);

    public Task<StripWolf.Server.Contracts.StripWolf.ReadingMarkBatchResponseDto> ChangeReadingMarksAsync(IReadOnlyList<StripWolf.Server.Contracts.StripWolf.ReadingMarkBatchItemDto> items) =>
        SendAsync(HttpMethod.Put, "api/stripwolf/v1/reading-marks", new StripWolf.Server.Contracts.StripWolf.ReadingMarkBatchRequestDto(items),
            StripWolfJsonContext.Default.ReadingMarkBatchRequestDto, StripWolfJsonContext.Default.ReadingMarkBatchResponseDto);

    /// <summary>The books and series the user still wants to read, the one marked last first</summary>
    public Task<StripWolf.Server.Contracts.StripWolf.RowPageDto<StripWolf.Server.Contracts.StripWolf.WantToReadRowDto>> WantToReadAsync(int page, int size, IReadOnlyList<string> libraryIds, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/want-to-read/rows?page={page}&size={size}" + LibraryQuery(libraryIds), StripWolfJsonContext.Default.RowPageDtoWantToReadRowDto, ct);

    /// <summary>The books in progress, most recently read first, without the series the user set aside</summary>
    public Task<StripWolf.Server.Contracts.StripWolf.RowPageDto<StripWolf.Server.Contracts.StripWolf.BookRowDto>> BooksKeepReadingAsync(int page, int size, IReadOnlyList<string> libraryIds, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/books/keep-reading/rows?page={page}&size={size}" + LibraryQuery(libraryIds), StripWolfJsonContext.Default.RowPageDtoBookRowDto, ct);

    /// <summary>What the user read and when, newest first</summary>
    public Task<KomgaPage<StripWolf.Server.Contracts.StripWolf.ReadingHistoryDto>> ReadingHistoryAsync(int page, int size, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/reading-history?page={page}&size={size}", StripWolfJsonContext.Default.KomgaPageReadingHistoryDto, ct);

    /// <summary>Removes an entry of the history, null: all of them</summary>
    public Task RemoveReadingHistoryAsync(string? id) => SendAsync(HttpMethod.Delete, "api/stripwolf/v1/reading-history" + (id is null ? "" : "/" + Esc(id)));

    /// <summary>The books added last, newest first</summary>
    public Task<StripWolf.Server.Contracts.StripWolf.RowPageDto<StripWolf.Server.Contracts.StripWolf.BookRowDto>> BooksNewAsync(int page, int size, IReadOnlyList<string> libraryIds, bool total, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/books/new/rows?page={page}&size={size}&deleted=false" + TotalQuery(total) + LibraryQuery(libraryIds), StripWolfJsonContext.Default.RowPageDtoBookRowDto, ct);

    public Task<StripWolf.Server.Contracts.StripWolf.RowPageDto<StripWolf.Server.Contracts.StripWolf.BookRowDto>> BooksOnDeckAsync(int page, int size, IReadOnlyList<string> libraryIds, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/books/ondeck/rows?page={page}&size={size}" + LibraryQuery(libraryIds), StripWolfJsonContext.Default.RowPageDtoBookRowDto, ct);

    public Task<BookDto?> BookAsync(string id, CancellationToken ct = default) => GetOrNullAsync($"api/stripwolf/v1/books/{Esc(id)}", Json.BookDto, ct);

    /// <summary>
    /// What the book page shows, in one answer (<c>books/{id}/overview</c>); the neighbours are those in the read list when
    /// <paramref name="readListId"/> is set. Null when there is no such book for the user.
    /// </summary>
    public Task<StripWolf.Server.Contracts.StripWolf.BookOverviewDto?> BookOverviewAsync(string id, string? readListId, CancellationToken ct = default) =>
        GetOrNullAsync($"api/stripwolf/v1/books/{Esc(id)}/overview" + (readListId is null ? "" : $"?readlist_id={Esc(readListId)}"), StripWolfJsonContext.Default.BookOverviewDto, ct);

    /// <summary>What the book page shows only to admins (<c>admin/books/{id}/overview</c>)</summary>
    public Task<AdminBookOverviewDto?> AdminBookOverviewAsync(string id, CancellationToken ct = default) =>
        GetOrNullAsync($"api/stripwolf/v1/admin/books/{Esc(id)}/overview", AdminJsonContext.Default.AdminBookOverviewDto, ct);

    /// <summary>The previous/next book in the series, or in the read list when <paramref name="readListId"/> is set; null at the ends</summary>
    public Task<BookDto?> SiblingAsync(string bookId, bool next, string? readListId, CancellationToken ct = default) =>
        GetOrNullAsync(readListId is null
            ? $"api/stripwolf/v1/books/{Esc(bookId)}/{(next ? "next" : "previous")}"
            : $"api/stripwolf/v1/readlists/{Esc(readListId)}/books/{Esc(bookId)}/{(next ? "next" : "previous")}", Json.BookDto, ct);

    /// <summary>The posters of a book (<c>GET books/{id}/thumbnails</c>): which one is selected and whether it was made from a page</summary>
    public Task<List<ThumbnailBookDto>> BookThumbnailsAsync(string id, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/books/{Esc(id)}/thumbnails", Json.ListThumbnailBookDto, ct);

    // ---------- covers (docs/stripwolf-api.md, "Covers") ----------

    /// <summary>The posters of a series (<c>GET series/{id}/thumbnails</c>): uploads and local artwork, which one is selected</summary>
    public Task<List<ThumbnailSeriesDto>> SeriesThumbnailsAsync(string id, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/series/{Esc(id)}/thumbnails", Json.ListThumbnailSeriesDto, ct);

    /// <summary>The URL of one poster of a book or series (<paramref name="owner"/>: <c>books</c> or <c>series</c>), versioned by its id</summary>
    public static string PosterUrl(string owner, string ownerId, string thumbnailId) =>
        $"api/stripwolf/v1/{owner}/{Esc(ownerId)}/thumbnails/{Esc(thumbnailId)}?v={Esc(thumbnailId)}";

    /// <summary>Shows one of the posters of a book or series (admins)</summary>
    public Task SelectPosterAsync(string owner, string ownerId, string thumbnailId) =>
        SendAsync(HttpMethod.Put, $"api/stripwolf/v1/{owner}/{Esc(ownerId)}/thumbnails/{Esc(thumbnailId)}/selected");

    /// <summary>Deletes an uploaded poster of a book or series (admins)</summary>
    public Task DeletePosterAsync(string owner, string ownerId, string thumbnailId) =>
        SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/{owner}/{Esc(ownerId)}/thumbnails/{Esc(thumbnailId)}");

    /// <summary>Where a poster for a book or series is uploaded (<c>POST .../thumbnails</c>, multipart field <c>file</c>; admins)</summary>
    public static string PosterUploadUrl(string owner, string ownerId) => $"api/stripwolf/v1/{owner}/{Esc(ownerId)}/thumbnails";

    /// <summary>The page a book's cover is made from and the part of it (<c>GET books/{id}/cover</c>)</summary>
    public Task<StripWolf.Server.Contracts.StripWolf.BookCoverDto> BookCoverAsync(string id, int? page = null, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/books/{Esc(id)}/cover" + (page is { } n ? $"?page={n}" : ""), StripWolfJsonContext.Default.BookCoverDto, ct);

    /// <summary>Makes a book's cover from a page, the whole of it or a part (admins)</summary>
    public Task<StripWolf.Server.Contracts.StripWolf.BookCoverDto> SetBookCoverAsync(string id, StripWolf.Server.Contracts.StripWolf.BookCoverUpdateDto body) =>
        SendAsync(HttpMethod.Put, $"api/stripwolf/v1/books/{Esc(id)}/cover", body, StripWolfJsonContext.Default.BookCoverUpdateDto, StripWolfJsonContext.Default.BookCoverDto);

    /// <summary>The book whose cover a series shows, chosen by a person (<c>GET series/{id}/cover</c>)</summary>
    public Task<StripWolf.Server.Contracts.StripWolf.SeriesCoverDto> SeriesCoverAsync(string id, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/series/{Esc(id)}/cover", StripWolfJsonContext.Default.SeriesCoverDto, ct);

    /// <summary>Makes the covers of books, and of every book of series, automatic again (admins, at most 1000 ids); answers how many books</summary>
    public async Task<int> AutomaticCoversAsync(IReadOnlyList<string>? bookIds, IReadOnlyList<string>? seriesIds) =>
        (await SendAsync(HttpMethod.Post, "api/stripwolf/v1/covers/automatic", new StripWolf.Server.Contracts.StripWolf.AutomaticCoversDto(bookIds, seriesIds),
            StripWolfJsonContext.Default.AutomaticCoversDto, StripWolfJsonContext.Default.AutomaticCoversResultDto)).Books;

    /// <summary>Shows a book's cover as the series' cover, or with null the library's choice again (admins)</summary>
    public Task SetSeriesCoverAsync(string id, string? bookId) =>
        SendAsync(HttpMethod.Put, $"api/stripwolf/v1/series/{Esc(id)}/cover", new StripWolf.Server.Contracts.StripWolf.SeriesCoverDto(bookId),
            StripWolfJsonContext.Default.SeriesCoverDto);

    public Task<List<PageDto>> PagesAsync(string id, CancellationToken ct = default) => GetAsync($"api/stripwolf/v1/books/{Esc(id)}/pages", Json.ListPageDto, ct);

    /// <summary>The pages as they are in the CBZ the server stored for the book (its smaller copy), with their own pixels and bytes</summary>
    public Task<List<PageDto>> StoredPagesAsync(string id, CancellationToken ct = default) => GetAsync($"api/stripwolf/v1/books/{Esc(id)}/pages?rendition=cbz", Json.ListPageDto, ct);

    /// <summary>The pages of a book that have panels (docs/panels.md); empty when it has none</summary>
    public Task<StripWolf.Server.Contracts.StripWolf.BookPanelsDto> PanelsAsync(string id, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/books/{Esc(id)}/panels", StripWolfJsonContext.Default.BookPanelsDto, ct);

    /// <summary>The panel editor saves one page (docs/panels.md)</summary>
    public Task<StripWolf.Server.Contracts.StripWolf.PagePanelsDto> SavePagePanelsAsync(string id, int number, StripWolf.Server.Contracts.StripWolf.PagePanelsUpdateDto body) =>
        SendAsync(HttpMethod.Put, $"api/stripwolf/v1/books/{Esc(id)}/panels/{number}", body, StripWolfJsonContext.Default.PagePanelsUpdateDto, StripWolfJsonContext.Default.PagePanelsDto);

    public Task SetPageTypeAsync(string id, int number, StripWolf.Server.Contracts.StripWolf.PageTypeUpdateDto body) =>
        SendAsync(HttpMethod.Put, $"api/stripwolf/v1/books/{Esc(id)}/pages/{number}/type", body, StripWolfJsonContext.Default.PageTypeUpdateDto);

    public Task<StripWolf.Server.Contracts.StripWolf.PanelFileDto> PanelFileAsync(string id, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/books/{Esc(id)}/panels/file", StripWolfJsonContext.Default.PanelFileDto, ct);

    public Task<StripWolf.Server.Contracts.StripWolf.PanelFileDto> WritePanelFileAsync(string id) =>
        PostJsonTextAsync($"api/stripwolf/v1/books/{Esc(id)}/panels/file", "{}", StripWolfJsonContext.Default.PanelFileDto);

    public Task MarkBookReadAsync(string id) => SendAsync(HttpMethod.Patch, $"api/stripwolf/v1/books/{Esc(id)}/read-progress", new ReadProgressUpdateDto(null, true), Json.ReadProgressUpdateDto);

    public Task MarkBookUnreadAsync(string id) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/books/{Esc(id)}/read-progress");

    public Task PatchBookMetadataAsync(string id, BookMetadataUpdateDto body) => SendAsync(HttpMethod.Patch, $"api/stripwolf/v1/books/{Esc(id)}/metadata", body, Json.BookMetadataUpdateDto);

    // ---------- collections and read lists ----------

    public Task<KomgaPage<CollectionDto>> CollectionsAsync(string? search = null, CancellationToken ct = default) => CollectionsAsync(search, null, ct);

    /// <summary>Collections by name, with a series in the <paramref name="scope"/>'s library or on its shelf</summary>
    public Task<KomgaPage<CollectionDto>> CollectionsAsync(string? search, SearchScope? scope, CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/collections?unpaged=true" + (string.IsNullOrWhiteSpace(search) ? "" : "&search=" + Esc(search)) + ListScope(scope), Json.KomgaPageCollectionDto, ct);

    // library_id is Komga's filter of the lists, shelf_id the StripWolf one
    private static string ListScope(SearchScope? scope) =>
        scope?.LibraryId is { } library ? "&library_id=" + Esc(library) : scope?.ShelfId is { } shelf ? "&shelf_id=" + Esc(shelf) : "";

    public Task<CollectionDto?> CollectionAsync(string id, CancellationToken ct = default) => GetOrNullAsync($"api/stripwolf/v1/collections/{Esc(id)}", Json.CollectionDto, ct);

    public Task<StripWolf.Server.Contracts.StripWolf.RowPageDto<StripWolf.Server.Contracts.StripWolf.LibrarySeriesRowDto>> CollectionSeriesAsync(string id, CancellationToken ct = default) => GetAsync($"api/stripwolf/v1/collections/{Esc(id)}/series/rows?unpaged=true", StripWolfJsonContext.Default.RowPageDtoLibrarySeriesRowDto, ct);

    public Task<CollectionDto> CreateCollectionAsync(CollectionCreationDto body) => SendAsync(HttpMethod.Post, "api/stripwolf/v1/collections", body, Json.CollectionCreationDto, Json.CollectionDto);

    public Task UpdateCollectionAsync(string id, CollectionUpdateDto body) => SendAsync(HttpMethod.Patch, $"api/stripwolf/v1/collections/{Esc(id)}", body, Json.CollectionUpdateDto);

    public Task DeleteCollectionAsync(string id) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/collections/{Esc(id)}");

    public Task<KomgaPage<ReadListDto>> ReadListsAsync(string? search = null, CancellationToken ct = default) => ReadListsAsync(search, null, ct);

    /// <summary>Read lists by name, with a book in the <paramref name="scope"/>'s library or on its shelf</summary>
    public Task<KomgaPage<ReadListDto>> ReadListsAsync(string? search, SearchScope? scope, CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/readlists?unpaged=true" + (string.IsNullOrWhiteSpace(search) ? "" : "&search=" + Esc(search)) + ListScope(scope), Json.KomgaPageReadListDto, ct);

    public Task<ReadListDto?> ReadListAsync(string id, CancellationToken ct = default) => GetOrNullAsync($"api/stripwolf/v1/readlists/{Esc(id)}", Json.ReadListDto, ct);

    public Task<StripWolf.Server.Contracts.StripWolf.RowPageDto<StripWolf.Server.Contracts.StripWolf.BookRowDto>> ReadListBooksAsync(string id, CancellationToken ct = default) => GetAsync($"api/stripwolf/v1/readlists/{Esc(id)}/books/rows?unpaged=true", StripWolfJsonContext.Default.RowPageDtoBookRowDto, ct);

    public Task<ReadListDto> CreateReadListAsync(ReadListCreationDto body) => SendAsync(HttpMethod.Post, "api/stripwolf/v1/readlists", body, Json.ReadListCreationDto, Json.ReadListDto);

    public Task UpdateReadListAsync(string id, ReadListUpdateDto body) => SendAsync(HttpMethod.Patch, $"api/stripwolf/v1/readlists/{Esc(id)}", body, Json.ReadListUpdateDto);

    public Task DeleteReadListAsync(string id) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/readlists/{Esc(id)}");

    // ---------- referential ----------

    /// <summary>kind: genres, tags/series, publishers, languages, age-ratings</summary>
    public Task<List<string>> ReferentialAsync(string kind, string? libraryId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/{kind}" + (libraryId is null ? "" : "?library_id=" + Esc(libraryId)), Json.ListString, ct);

    /// <summary>Up to 20 names of people in use that contain <paramref name="search"/></summary>
    public async Task<IReadOnlyList<string>> AuthorNamesAsync(string search, CancellationToken ct = default) =>
        (await GetAsync($"api/stripwolf/v1/authors/names?size=20&search={Esc(search)}", Json.KomgaPageString, ct)).Content;

    // ---------- users, account, server ----------

    public Task<List<UserDto>> UsersAsync(CancellationToken ct = default) => GetAsync("api/stripwolf/v1/admin/users", Json.ListUserDto, ct);

    public Task<UserDto> CreateUserAsync(UserCreationDto body) => SendAsync(HttpMethod.Post, "api/stripwolf/v1/admin/users", body, AdminJsonContext.Default.UserCreationDto, Json.UserDto);

    public Task UpdateUserAsync(string id, UserUpdateDto body) => SendAsync(HttpMethod.Patch, $"api/stripwolf/v1/admin/users/{Esc(id)}", body, AdminJsonContext.Default.UserUpdateDto);

    public Task DeleteUserAsync(string id) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/admin/users/{Esc(id)}");

    /// <summary>Users without a password and users with a setup link, with the link's expiry (admins)</summary>
    public Task<List<SetupLinkStatusDto>> SetupLinksAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/admin/users/setup-links", AdminJsonContext.Default.ListSetupLinkStatusDto, ct);

    /// <summary>
    /// A new setup link for the user (replaces an earlier one). For a user who already has a password the server asks for the
    /// admin's own password again (<paramref name="currentPassword"/>, header <c>X-Current-Password</c>); a wrong or missing one is 403.
    /// </summary>
    public async Task<SetupLinkDto> CreateSetupLinkAsync(string userId, string? currentPassword = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/stripwolf/v1/admin/users/{Esc(userId)}/setup-link")
        {
            Content = JsonContent.Create(new SetupLinkRequestDto(), AdminJsonContext.Default.SetupLinkRequestDto),
        };
        if (!string.IsNullOrEmpty(currentPassword))
        {
            request.Headers.TryAddWithoutValidation("X-Current-Password", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(currentPassword)));
        }
        using var response = await http.SendAsync(request);
        await EnsureSuccessAsync(response, default);
        return (await response.Content.ReadFromJsonAsync(AdminJsonContext.Default.SetupLinkDto))!;
    }

    public Task RevokeSetupLinkAsync(string userId) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/admin/users/{Esc(userId)}/setup-link");

    /// <summary>Whose account a setup link is for (anonymous); a wrong, used or expired code is 400, too many attempts 429</summary>
    public Task<AccountSetupInfoDto> CheckSetupLinkAsync(string code, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/stripwolf/v1/account-setup/check", new AccountSetupCheckDto(code), AdminJsonContext.Default.AccountSetupCheckDto,
            AdminJsonContext.Default.AccountSetupInfoDto, ct);

    /// <summary>Sets the password with a setup link and signs this browser in (the server answers with the session cookie)</summary>
    public async Task<UserDto> CompleteSetupAsync(AccountSetupRequestDto body, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/stripwolf/v1/account-setup")
        {
            Content = JsonContent.Create(body, AdminJsonContext.Default.AccountSetupRequestDto),
        };
        using var response = await http.SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct, signIn: true);
        return (await response.Content.ReadFromJsonAsync(Json.UserDto, ct))!;
    }

    /// <summary>
    /// userId null: the caller's own password. <paramref name="currentPassword"/> is the caller's own password, which the server
    /// asks a browser session for again (header <c>X-Current-Password</c>, UTF-8 as base64); a wrong one is a 403.
    /// </summary>
    public async Task ChangePasswordAsync(string? userId, string password, string currentPassword)
    {
        var url = userId is null ? "api/stripwolf/v1/users/me/password" : $"api/stripwolf/v1/admin/users/{Esc(userId)}/password";
        using var request = new HttpRequestMessage(HttpMethod.Patch, url) { Content = JsonContent.Create(new PasswordUpdateDto(password), Json.PasswordUpdateDto) };
        request.Headers.TryAddWithoutValidation("X-Current-Password", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(currentPassword)));
        using var response = await http.SendAsync(request);
        await EnsureSuccessAsync(response, default);
    }

    public Task<List<ApiKeyDto>> ApiKeysAsync(CancellationToken ct = default) => GetAsync("api/stripwolf/v1/users/me/api-keys", Json.ListApiKeyDto, ct);

    public Task<ApiKeyDto> CreateApiKeyAsync(string comment) => SendAsync(HttpMethod.Post, "api/stripwolf/v1/users/me/api-keys", new ApiKeyRequestDto(comment), Json.ApiKeyRequestDto, Json.ApiKeyDto);

    public Task DeleteApiKeyAsync(string id) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/users/me/api-keys/{Esc(id)}");

    public Task<ActuatorInfoDto> ServerInfoAsync(CancellationToken ct = default) => GetAsync("api/stripwolf/v1/actuator/info", Json.ActuatorInfoDto, ct);

    public Task<StripWolf.Server.Contracts.StripWolf.CapabilitiesDto?> CapabilitiesAsync(CancellationToken ct = default) =>
        GetOrNullAsync("api/stripwolf/v1/capabilities", StripWolfJsonContext.Default.CapabilitiesDto, ct);

    // ---------- shelves (StripWolf extension, docs/stripwolf-api.md "Shelves") ----------

    public Task<List<StripWolf.Server.Contracts.StripWolf.ShelfDto>> ShelvesAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/shelves", StripWolfJsonContext.Default.ListShelfDto, ct);

    public Task<StripWolf.Server.Contracts.StripWolf.ShelfDto?> ShelfAsync(string id, CancellationToken ct = default) =>
        GetOrNullAsync($"api/stripwolf/v1/shelves/{Esc(id)}", StripWolfJsonContext.Default.ShelfDto, ct);

    public Task<StripWolf.Server.Contracts.StripWolf.RowPageDto<StripWolf.Server.Contracts.StripWolf.LibrarySeriesRowDto>> ShelfSeriesAsync(string id, int page, int size, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/shelves/{Esc(id)}/series/rows?page={page}&size={size}", StripWolfJsonContext.Default.RowPageDtoLibrarySeriesRowDto, ct);

    public Task<StripWolf.Server.Contracts.StripWolf.ShelfDto> CreateShelfAsync(ShelfCreationDto body) =>
        SendAsync(HttpMethod.Post, "api/stripwolf/v1/admin/shelves", body, AdminJsonContext.Default.ShelfCreationDto, StripWolfJsonContext.Default.ShelfDto);

    public Task UpdateShelfAsync(string id, ShelfUpdateDto body) =>
        SendAsync(HttpMethod.Patch, $"api/stripwolf/v1/admin/shelves/{Esc(id)}", body, AdminJsonContext.Default.ShelfUpdateDto);

    public Task<List<GoneSeriesDto>> ShelfGoneAsync(string id, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/shelves/{Esc(id)}/gone", AdminJsonContext.Default.ListGoneSeriesDto, ct);

    public Task DismissGoneAsync(string goneId) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/admin/gone-series/{Esc(goneId)}");

    public Task DeleteShelfAsync(string id) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/admin/shelves/{Esc(id)}");

    public Task AddToShelfAsync(string id, IReadOnlyList<string> seriesIds, string? label = null) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/admin/shelves/{Esc(id)}/series", new ShelfSeriesDto(seriesIds, label),
            AdminJsonContext.Default.ShelfSeriesDto);

    public Task RemoveFromShelfAsync(string id, IReadOnlyList<string> seriesIds) =>
        SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/admin/shelves/{Esc(id)}/series", new ShelfSeriesDto(seriesIds),
            AdminJsonContext.Default.ShelfSeriesDto);

    public Task<List<StripWolf.Server.Contracts.StripWolf.ShelfDto>> SeriesShelvesAsync(string seriesId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/series/{Esc(seriesId)}/shelves", StripWolfJsonContext.Default.ListShelfDto, ct);

    public Task<UserShelvesDto> UserShelvesAsync(string userId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/users/{Esc(userId)}/shelves", AdminJsonContext.Default.UserShelvesDto, ct);

    public Task SetUserShelvesAsync(string userId, IReadOnlyList<string> shelfIds) =>
        SendAsync(HttpMethod.Put, $"api/stripwolf/v1/admin/users/{Esc(userId)}/shelves", new UserShelvesDto(shelfIds),
            AdminJsonContext.Default.UserShelvesDto);

    /// <summary>Every label in use on series (Komga's sharing labels)</summary>
    public Task<List<string>> LabelsAsync(CancellationToken ct = default) => GetAsync("api/stripwolf/v1/sharing-labels", Json.ListString, ct);

    // ---------- uploads (StripWolf extension, docs/stripwolf-api.md "Uploads") ----------

    private static StripWolfJsonContext Sw => StripWolfJsonContext.Default;

    public Task<StripWolf.Server.Contracts.StripWolf.UploadSessionDto> CreateUploadAsync(StripWolf.Server.Contracts.StripWolf.UploadCreateDto body, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/stripwolf/v1/uploads", body, Sw.UploadCreateDto, Sw.UploadSessionDto, ct);

    public Task<StripWolf.Server.Contracts.StripWolf.UploadSessionDto?> UploadAsync(string id, CancellationToken ct = default) =>
        GetOrNullAsync($"api/stripwolf/v1/uploads/{Esc(id)}", Sw.UploadSessionDto, ct);

    public async Task CancelUploadAsync(string id)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"api/stripwolf/v1/uploads/{Esc(id)}");
        using var _ = await http.SendAsync(request);
    }

    /// <summary>Completes an upload: the stored book (201 new, 200 replaced)</summary>
    public async Task<StripWolf.Server.Contracts.StripWolf.UploadSessionDto> CompleteUploadInBackgroundAsync(string id, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/stripwolf/v1/uploads/{Esc(id)}/complete?background=true");
        using var response = await http.SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(Sw.UploadSessionDto, ct))!;
    }

    /// <summary>Completes an upload: the stored book (201 new, 200 replaced)</summary>
    public async Task<BookDto> CompleteUploadAsync(string id, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/stripwolf/v1/uploads/{Esc(id)}/complete");
        using var response = await http.SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(Sw.BookDto, ct))!;
    }

    public Task<StripWolf.Server.Contracts.StripWolf.LibraryFoldersDto?> LibraryFoldersAsync(string libraryId, CancellationToken ct = default) =>
        GetOrNullAsync($"api/stripwolf/v1/libraries/{Esc(libraryId)}/folders", Sw.LibraryFoldersDto, ct);

    /// <summary>Where a book's file lives and what the caller may do; null against a server without uploads</summary>
    public async Task<StripWolf.Server.Contracts.StripWolf.BookFileStateDto?> BookFileStateAsync(string bookId, CancellationToken ct = default)
    {
        try
        {
            return await GetOrNullAsync($"api/stripwolf/v1/books/{Esc(bookId)}/file-state", Sw.BookFileStateDto, ct);
        }
        catch (ApiException exception) when (exception.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return null;
        }
    }

    /// <summary>The state of a book's conversion to CBZ (PDFs and comic EPUBs)</summary>
    public Task<StripWolf.Server.Contracts.StripWolf.ConversionStatusDto> ConversionAsync(string bookId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/books/{Esc(bookId)}/conversion", Sw.ConversionStatusDto, ct);

    /// <summary>Starts (or moves up) the conversion of a book to CBZ; answers its state (202 while it runs, 200 when ready)</summary>
    public async Task<StripWolf.Server.Contracts.StripWolf.ConversionStatusDto> StartConversionAsync(string bookId, CancellationToken ct = default)
    {
        using var response = await http.PostAsync($"api/stripwolf/v1/books/{Esc(bookId)}/conversion", null, ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(Sw.ConversionStatusDto, ct))!;
    }

    /// <summary>The URL that downloads a book as CBZ (once its conversion is ready)</summary>
    public static string CbzUrl(string bookId) => $"api/stripwolf/v1/books/{Esc(bookId)}/file?rendition=cbz";

    /// <summary>The URL that downloads a book's own file (the PDF, EPUB or archive), also when the server stored a CBZ of it</summary>
    public static string OriginalUrl(string bookId) => $"api/stripwolf/v1/books/{Esc(bookId)}/file?rendition=original";

    public Task DeleteBookFileAsync(string bookId) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/books/{Esc(bookId)}");

    /// <summary>Admins: the books hidden because an upload superseded them</summary>
    // ---------- helpers ----------

    // ---------- ignored files (admins) ----------

    public Task<KomgaPage<IgnoredFileDto>> IgnoredFilesAsync(string? libraryId, string? reason, string? search, int page, int size,
        CancellationToken ct = default)
    {
        var query = $"api/stripwolf/v1/admin/ignored?page={page}&size={size}";
        if (!string.IsNullOrEmpty(libraryId)) query += "&library_id=" + Esc(libraryId);
        if (!string.IsNullOrEmpty(reason)) query += "&reason=" + Esc(reason);
        if (!string.IsNullOrWhiteSpace(search)) query += "&search=" + Esc(search.Trim());
        return GetAsync(query, AdminJsonContext.Default.KomgaPageIgnoredFileDto, ct);
    }

    /// <summary>
    /// "Check again" of every listed file the server decided about by itself (same filters as <see cref="IgnoredFilesAsync"/>): read
    /// with today's rules; PDFs with a stored CBZ get it made again
    /// </summary>
    public Task<IgnoredCheckAgainDto> CheckIgnoredAgainAsync(string? libraryId, string? reason, string? search, CancellationToken ct = default)
    {
        var query = new List<string>();
        if (!string.IsNullOrEmpty(libraryId)) query.Add("library_id=" + Esc(libraryId));
        if (!string.IsNullOrEmpty(reason)) query.Add("reason=" + Esc(reason));
        if (!string.IsNullOrWhiteSpace(search)) query.Add("search=" + Esc(search.Trim()));
        return PostForAsync("api/stripwolf/v1/admin/ignored/check-again" + (query.Count > 0 ? "?" + string.Join('&', query) : ""), ct);
    }

    /// <summary>"Check again" of one file of the ignored files list (a text book kept out of the catalogue too)</summary>
    public Task<IgnoredCheckAgainDto> CheckIgnoredFileAgainAsync(string bookId, CancellationToken ct = default) =>
        PostForAsync($"api/stripwolf/v1/admin/ignored/{Esc(bookId)}/check-again", ct);

    private async Task<IgnoredCheckAgainDto> PostForAsync(string url, CancellationToken ct)
    {
        using var response = await http.PostAsync(url, null, ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(AdminJsonContext.Default.IgnoredCheckAgainDto, ct))!;
    }

    // ---------- moving books to another series (admins) ----------

    /// <summary>The series some books can move to (<c>POST admin/books/move/options</c>)</summary>
    public Task<BookMoveOptionsDto> MoveBooksOptionsAsync(IEnumerable<string> bookIds, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/stripwolf/v1/admin/books/move/options", new BookMoveOptionsRequestDto(bookIds.ToList()),
            AdminJsonContext.Default.BookMoveOptionsRequestDto, AdminJsonContext.Default.BookMoveOptionsDto, ct);

    /// <summary>Moves books to a series, or back to the one of their folder with null (<c>POST admin/books/move</c>)</summary>
    public Task<BookMoveResultDto> MoveBooksAsync(IEnumerable<string> bookIds, string? seriesId) =>
        SendAsync(HttpMethod.Post, "api/stripwolf/v1/admin/books/move", new BookMoveRequestDto(bookIds.ToList(), seriesId),
            AdminJsonContext.Default.BookMoveRequestDto, AdminJsonContext.Default.BookMoveResultDto);

    // ---------- loose books (admins) ----------

    /// <summary>The loose books of a library with the series each may join (<c>GET loose-books</c>)</summary>
    public Task<LooseBooksDto> LooseBooksAsync(string libraryId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/loose-books?library_id={Esc(libraryId)}", AdminJsonContext.Default.LooseBooksDto, ct);

    /// <summary>The series of a library a loose book can join (<c>GET loose-books/series</c>)</summary>
    public Task<List<LooseBookSeriesDto>> LooseBookSeriesAsync(string libraryId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/loose-books/series?library_id={Esc(libraryId)}", AdminJsonContext.Default.ListLooseBookSeriesDto, ct);

    /// <summary>Joins loose books to series (<c>POST loose-books/join</c>)</summary>
    public Task<LooseBookJoinResultDto> JoinLooseBooksAsync(string libraryId, IEnumerable<(string BookId, string SeriesId)> joins) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/admin/loose-books/join?library_id={Esc(libraryId)}",
            new LooseBookJoinRequestDto(joins.Select(join => new LooseBookJoinItemDto(join.BookId, join.SeriesId)).ToList()),
            AdminJsonContext.Default.LooseBookJoinRequestDto, AdminJsonContext.Default.LooseBookJoinResultDto);

    /// <summary>Joins every loose book the server is sure of (<c>POST loose-books/join-sure</c>)</summary>
    public async Task<LooseBookJoinResultDto> JoinSureLooseBooksAsync(string libraryId)
    {
        using var response = await http.PostAsync($"api/stripwolf/v1/admin/loose-books/join-sure?library_id={Esc(libraryId)}", null);
        await EnsureSuccessAsync(response, default);
        return (await response.Content.ReadFromJsonAsync(AdminJsonContext.Default.LooseBookJoinResultDto))!;
    }

    /// <summary>The loose books joined to series (<c>GET loose-books/joins</c>)</summary>
    public Task<List<LooseBookJoinDto>> LooseBookJoinsAsync(string libraryId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/loose-books/joins?library_id={Esc(libraryId)}", AdminJsonContext.Default.ListLooseBookJoinDto, ct);

    /// <summary>Takes a joined book out of its series again (<c>DELETE loose-books/joins</c>)</summary>
    public Task UnjoinLooseBookAsync(string libraryId, string path) =>
        SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/admin/loose-books/joins?library_id={Esc(libraryId)}&path={Esc(path)}");

    /// <summary>The series with missing numbers and what the remote servers have of them (<c>GET admin/missing-books</c>); "": every library</summary>
    public Task<MissingBooksDto> MissingBooksAsync(string libraryId, CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/admin/missing-books" + (libraryId.Length == 0 ? "" : "?library_id=" + Esc(libraryId)), AdminJsonContext.Default.MissingBooksDto, ct);

    /// <summary>What is known to be missing of one series; null when it is gone (<c>GET admin/missing-books/{seriesId}</c>)</summary>
    public Task<SeriesMissingDto?> SeriesMissingAsync(string seriesId, CancellationToken ct = default) =>
        GetOrNullAsync($"api/stripwolf/v1/admin/missing-books/{Esc(seriesId)}", AdminJsonContext.Default.SeriesMissingDto, ct);

    /// <summary>Marks a series complete (or not) and sets its ignored numbers (<c>PUT admin/missing-books/{id}</c>)</summary>
    public Task ChooseMissingAsync(string seriesId, MissingChoiceDto body) =>
        SendAsync(HttpMethod.Put, $"api/stripwolf/v1/admin/missing-books/{Esc(seriesId)}", body, AdminJsonContext.Default.MissingChoiceDto);

    /// <summary>Looks a series up on the remote servers at once (<c>POST admin/missing-books/{id}/check</c>)</summary>
    public Task CheckMissingAsync(string seriesId) => SendAsync(HttpMethod.Post, $"api/stripwolf/v1/admin/missing-books/{Esc(seriesId)}/check");

    /// <summary>Downloads found books into the import folder of the series' library (<c>POST admin/missing-books/{id}/retrieve</c>)</summary>
    public Task<List<RemoteImportDto>> RetrieveMissingAsync(string seriesId, MissingRetrieveDto body) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/admin/missing-books/{Esc(seriesId)}/retrieve", body, AdminJsonContext.Default.MissingRetrieveDto,
            AdminJsonContext.Default.ListRemoteImportDto);

    /// <summary>The catalogue volumes named like a series (<c>GET admin/series/{id}/catalogue-match/volumes</c>, "Find in catalogue")</summary>
    public Task<SeriesVolumesDto> SeriesVolumesAsync(string seriesId, string? catalogue, string? name, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/series/{Esc(seriesId)}/catalogue-match/volumes?catalogue={Esc(catalogue ?? "")}"
            + (string.IsNullOrWhiteSpace(name) ? "" : "&name=" + Esc(name.Trim())),
            AdminJsonContext.Default.SeriesVolumesDto, ct);

    /// <summary>The series' books lined up with a volume's issues (<c>GET admin/series/{id}/catalogue-match/issues</c>); changes nothing</summary>
    public Task<SeriesMatchPreviewDto> SeriesMatchPreviewAsync(string seriesId, string catalogue, string volumeId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/series/{Esc(seriesId)}/catalogue-match/issues?catalogue={Esc(catalogue)}&volume_id={Esc(volumeId)}", AdminJsonContext.Default.SeriesMatchPreviewDto, ct);

    /// <summary>Matches the series to a volume and the books to their issues (<c>POST admin/series/{id}/catalogue-match</c>)</summary>
    public Task<SeriesMatchResultDto> ApplySeriesMatchAsync(string seriesId, SeriesMatchApplyDto body) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/admin/series/{Esc(seriesId)}/catalogue-match", body,
            AdminJsonContext.Default.SeriesMatchApplyDto, AdminJsonContext.Default.SeriesMatchResultDto);

    /// <summary>Forgets the series' volume (<c>DELETE admin/series/{id}/catalogue-match</c>); what was filled in stays</summary>
    public Task ForgetSeriesMatchAsync(string seriesId) =>
        SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/admin/series/{Esc(seriesId)}/catalogue-match");

    /// <summary>A German, French or Dutch series' books with their title search's best album (<c>GET admin/series/{id}/catalogue-match/titles</c>)</summary>
    public Task<SeriesTitleReviewDto> SeriesTitleReviewAsync(string seriesId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/series/{Esc(seriesId)}/catalogue-match/titles", AdminJsonContext.Default.SeriesTitleReviewDto, ct);

    /// <summary>Takes the picked albums' ISBNs (<c>POST admin/series/{id}/catalogue-match/titles</c>)</summary>
    public Task<SeriesTitleResultDto> ApplySeriesTitlesAsync(string seriesId, SeriesTitleApplyDto body) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/admin/series/{Esc(seriesId)}/catalogue-match/titles", body,
            AdminJsonContext.Default.SeriesTitleApplyDto, AdminJsonContext.Default.SeriesTitleResultDto);

    /// <summary>The address of a catalogue's cover through the server (<c>GET admin/catalogue-covers</c>)</summary>
    public static string CatalogueCoverUrl(string imageUrl) => "api/stripwolf/v1/admin/catalogue-covers?url=" + Esc(imageUrl);

    /// <summary>Series of a library that share a name (<c>GET admin/duplicates/series</c>)</summary>
    public Task<List<SameNameSeriesGroupDto>> SameNameSeriesAsync(string? libraryId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/duplicates/series?library_id={Esc(libraryId ?? "")}", AdminJsonContext.Default.ListSameNameSeriesGroupDto, ct);

    /// <summary>Groups of duplicates the caller can see (<c>GET duplicates</c>)</summary>
    public Task<KomgaPage<DuplicateGroupDto>> DuplicatesAsync(string? libraryId, string? reason, int page, int size,
        bool? decided = null, CancellationToken ct = default)
    {
        var query = $"api/stripwolf/v1/admin/duplicates?page={page}&size={size}";
        if (!string.IsNullOrEmpty(libraryId)) query += "&library_id=" + Esc(libraryId);
        if (!string.IsNullOrEmpty(reason)) query += "&reason=" + Esc(reason);
        if (decided is { } d) query += "&decided=" + (d ? "true" : "false");
        return GetAsync(query, AdminJsonContext.Default.KomgaPageDuplicateGroupDto, ct);
    }

    /// <summary>Keeps one book of a group of duplicates (<c>PUT duplicates/choice</c>, admins)</summary>
    public Task ChooseDuplicateAsync(string reason, string key, string bookId) =>
        SendAsync(HttpMethod.Put, "api/stripwolf/v1/admin/duplicates/choice", new DuplicateChoiceDto(reason, key, bookId), AdminJsonContext.Default.DuplicateChoiceDto);

    /// <summary>Forgets the kept book of a group (<c>DELETE duplicates/choice</c>, admins)</summary>
    public Task ClearDuplicateChoiceAsync(string reason, string key) =>
        SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/admin/duplicates/choice?reason={Esc(reason)}&key={Esc(key)}");

    /// <summary>Repeated page images no admin decided on (<c>GET page-hashes/unknown</c>, admins), most pages first</summary>
    public Task<KomgaPage<PageHashUnknownDto>> UnknownPageHashesAsync(string? libraryId, int page, int size, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/page-hashes/unknown?page={page}&size={size}&library_id={Esc(libraryId ?? "")}", AdminJsonContext.Default.KomgaPagePageHashUnknownDto, ct);

    /// <summary>Page images an admin decided on with one of <paramref name="actions"/> (<c>GET page-hashes</c>, admins)</summary>
    public Task<KomgaPage<PageHashKnownDto>> KnownPageHashesAsync(string? libraryId, IEnumerable<string> actions, int page, int size, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/page-hashes?page={page}&size={size}&library_id={Esc(libraryId ?? "")}" + string.Concat(actions.Select(a => "&action=" + Esc(a))), AdminJsonContext.Default.KomgaPagePageHashKnownDto, ct);

    /// <summary>The pages with an image (<c>GET page-hashes/{hash}</c>, admins)</summary>
    public Task<KomgaPage<PageHashMatchDto>> PageHashMatchesAsync(string hash, int size, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/page-hashes/{Esc(hash)}?size={size}", AdminJsonContext.Default.KomgaPagePageHashMatchDto, ct);

    /// <summary>Records the decision on an image (<c>PUT page-hashes</c>, admins): DELETE_AUTO skips it, IGNORE keeps it</summary>
    public Task SetPageHashAsync(string hash, long? size, string action) =>
        SendAsync(HttpMethod.Put, "api/stripwolf/v1/admin/page-hashes", new PageHashCreationDto(hash, size, action), AdminJsonContext.Default.PageHashCreationDto);

    /// <summary>Forgets the decision on an image (<c>DELETE page-hashes/{hash}</c>, admins)</summary>
    public Task ForgetPageHashAsync(string hash) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/admin/page-hashes/{Esc(hash)}");

    /// <summary>The download link of the cleanup list (<c>GET duplicates/cleanup</c>): <paramref name="format"/> csv or txt</summary>
    public static string DuplicateCleanupUrl(string format, string? libraryId) =>
        $"api/stripwolf/v1/admin/duplicates/cleanup?format={format}" + (string.IsNullOrEmpty(libraryId) ? "" : "&library_id=" + Esc(libraryId));

    public Task<IgnoredSummaryDto> IgnoredSummaryAsync(string? libraryId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/ignored/summary?library_id={Esc(libraryId ?? "")}", AdminJsonContext.Default.IgnoredSummaryDto, ct);

    /// <summary>A one-time code that connects the StripWolf app to this account (QR code and short code)</summary>
    public Task<StripWolf.Server.Contracts.StripWolf.PairingDto> CreatePairingAsync(StripWolf.Server.Contracts.StripWolf.PairingRequestDto request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/stripwolf/v1/pairing", request, Sw.PairingRequestDto, Sw.PairingDto, ct);

    /// <summary>Whether the app has used the code yet; null when the pairing is gone (replaced, cancelled, invalidated)</summary>
    public Task<StripWolf.Server.Contracts.StripWolf.PairingStatusDto?> PairingAsync(string id, CancellationToken ct = default) =>
        GetOrNullAsync($"api/stripwolf/v1/pairing/{Esc(id)}", Sw.PairingStatusDto, ct);

    /// <summary>Cancels an unused pairing code</summary>
    public Task CancelPairingAsync(string id, CancellationToken ct = default) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/pairing/{Esc(id)}", ct);

    /// <summary>What the server process uses: memory, processor, database and data folder (admins)</summary>
    public Task<ServerStatusDto> ServerStatusAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/admin/server", AdminJsonContext.Default.ServerStatusDto, ct);

    /// <summary>"Free memory now" (admins): gives memory back like the idle trim, returns the status afterwards</summary>
    public async Task<ServerStatusDto> TrimServerMemoryAsync(CancellationToken ct = default)
    {
        using var response = await http.PostAsync("api/stripwolf/v1/admin/server/trim", null, ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(AdminJsonContext.Default.ServerStatusDto, ct))!;
    }

    /// <summary>How far the setup wizard is (admins)</summary>
    public Task<FirstSetupDto> FirstSetupAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/admin/server/setup", AdminJsonContext.Default.FirstSetupDto, ct);

    /// <summary>Remembers the step the setup wizard is at, or that it is done (admins)</summary>
    public Task<FirstSetupDto> SaveFirstSetupAsync(FirstSetupDto body, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Put, "api/stripwolf/v1/admin/server/setup", body, AdminJsonContext.Default.FirstSetupDto, AdminJsonContext.Default.FirstSetupDto, ct);

    /// <summary>The database file, the free room in it and its last cleanup (admins)</summary>
    public Task<DatabaseCleanupStatusDto> DatabaseCleanupStatusAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/admin/server/database", AdminJsonContext.Default.DatabaseCleanupStatusDto, ct);

    /// <summary>"Clean up the database now" (admins): queues the cleanup at once, returns the status with it waiting</summary>
    public async Task<DatabaseCleanupStatusDto> CleanUpDatabaseAsync(CancellationToken ct = default)
    {
        using var response = await http.PostAsync("api/stripwolf/v1/admin/server/database/cleanup", null, ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(AdminJsonContext.Default.DatabaseCleanupStatusDto, ct))!;
    }

    /// <summary>When the recently added and updated lists were cleared (admins)</summary>
    public Task<RecentListsDto> RecentListsAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/admin/server/recent-lists", AdminJsonContext.Default.RecentListsDto, ct);

    /// <summary>Clears the recently added and updated lists for everyone (admins)</summary>
    public Task<RecentListsDto> ClearRecentListsAsync(CancellationToken ct = default) => ChangeRecentListsAsync("clear", ct);

    /// <summary>Brings the full recently added and updated lists back (admins)</summary>
    public Task<RecentListsDto> RestoreRecentListsAsync(CancellationToken ct = default) => ChangeRecentListsAsync("restore", ct);

    private async Task<RecentListsDto> ChangeRecentListsAsync(string action, CancellationToken ct)
    {
        using var response = await http.PostAsync("api/stripwolf/v1/admin/server/recent-lists/" + action, null, ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(AdminJsonContext.Default.RecentListsDto, ct))!;
    }

    /// <summary>What the last update check found and whether the server can install an update itself (admins)</summary>
    public Task<UpdateStatusDto> UpdateStatusAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/admin/server/update", AdminJsonContext.Default.UpdateStatusDto, ct);

    /// <summary>Asks GitHub for new versions now (admins)</summary>
    public async Task<UpdateStatusDto> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        using var response = await http.PostAsync("api/stripwolf/v1/admin/server/update/check", null, ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(AdminJsonContext.Default.UpdateStatusDto, ct))!;
    }

    /// <summary>Installs <paramref name="version"/> and restarts into it (admins, standalone downloads only)</summary>
    public Task<UpdateStatusDto> InstallUpdateAsync(string version, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/stripwolf/v1/admin/server/update/install", new UpdateInstallRequestDto(version),
            AdminJsonContext.Default.UpdateInstallRequestDto, AdminJsonContext.Default.UpdateStatusDto, ct);

    /// <summary>The access log: what each address did without being signed in over the last <paramref name="days"/> days (admins)</summary>
    public Task<AccessAttemptsDto> AccessAttemptsAsync(int days, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/access-attempts?days={days.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            AdminJsonContext.Default.AccessAttemptsDto, ct);

    /// <summary>Forgets one address of the access log, or with null all of them (admins)</summary>
    public Task ClearAccessAttemptsAsync(string? address, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Delete, address is null ? "api/stripwolf/v1/admin/access-attempts" : $"api/stripwolf/v1/admin/access-attempts?address={Uri.EscapeDataString(address)}", ct);

    /// <summary>The computers that help with the barcode and text searches (admins)</summary>
    public Task<HelperDto[]> HelpersAsync(CancellationToken ct = default) => GetAsync("api/stripwolf/v1/admin/helpers", AdminJsonContext.Default.HelperDtoArray, ct);

    /// <summary>A code for pairing a new helper; it replaces the one before (admins)</summary>
    public Task<HelperCodeDto> NewHelperCodeAsync(CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/stripwolf/v1/admin/helpers/code", AdminJsonContext.Default.HelperCodeDto, ct);

    /// <summary>Removes a helper: its key stops working (admins)</summary>
    public Task RemoveHelperAsync(string id, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/admin/helpers/{Uri.EscapeDataString(id)}", ct);

    /// <summary>The backups of the database and their state (admins)</summary>
    public Task<BackupOverviewDto> BackupsAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/admin/backups", AdminJsonContext.Default.BackupOverviewDto, ct);

    /// <summary>Starts a backup now (admins)</summary>
    public Task StartBackupAsync() => SendAsync(HttpMethod.Post, "api/stripwolf/v1/admin/backups");

    /// <summary>Checks the database file now (admins)</summary>
    public async Task<DatabaseCheckDto> CheckDatabaseAsync()
    {
        using var response = await http.PostAsync("api/stripwolf/v1/admin/backups/check", null);
        await EnsureSuccessAsync(response, default);
        return (await response.Content.ReadFromJsonAsync(AdminJsonContext.Default.DatabaseCheckDto))!;
    }

    /// <summary>Deletes a backup (admins)</summary>
    public Task DeleteBackupAsync(string name) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/admin/backups/{Esc(name)}");

    /// <summary>Restores a backup: the server restarts on it (admins)</summary>
    public Task RestoreBackupAsync(string name) => SendAsync(HttpMethod.Post, $"api/stripwolf/v1/admin/backups/{Esc(name)}/restore");

    /// <summary>The download link of a backup</summary>
    public static string BackupDownloadUrl(string name) => $"api/stripwolf/v1/admin/backups/{Esc(name)}/download";

    /// <summary>Where a backup file is uploaded to</summary>
    public const string BackupUploadUrl = "api/stripwolf/v1/admin/backups/upload";

    /// <summary>The identification results stored from uploaded identification files (admins)</summary>
    public Task<IdentificationFileDto> IdentificationFileAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/admin/identification-file", AdminJsonContext.Default.IdentificationFileDto, ct);

    /// <summary>Forgets the stored identification results (admins; results books took over stay)</summary>
    public Task ForgetIdentificationFileAsync() => SendAsync(HttpMethod.Delete, "api/stripwolf/v1/admin/identification-file");

    /// <summary>The download link of this server's identification file</summary>
    public const string IdentificationFileDownloadUrl = "api/stripwolf/v1/admin/identification-file/download";

    /// <summary>Where an identification file is uploaded to</summary>
    public const string IdentificationFileUploadUrl = "api/stripwolf/v1/admin/identification-file";

    /// <summary>The server-wide settings with their values and origin (admins)</summary>
    public Task<ServerSettingsDto> ServerSettingsAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/admin/settings", AdminJsonContext.Default.ServerSettingsDto, ct);

    /// <summary>Saves setting values and resets others to the container's (admins); all or nothing</summary>
    public Task<ServerSettingsDto> SaveServerSettingsAsync(ServerSettingsUpdateDto body, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Put, "api/stripwolf/v1/admin/settings", body, AdminJsonContext.Default.ServerSettingsUpdateDto, AdminJsonContext.Default.ServerSettingsDto, ct);

    /// <summary>The conversion worker at a glance (admins)</summary>
    public Task<ConversionOverviewDto> ConversionsAsync(string? libraryId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/conversions?library_id={Esc(libraryId ?? "")}", AdminJsonContext.Default.ConversionOverviewDto, ct);

    /// <summary>The converted books whose original is still there, per library (admins)</summary>
    public Task<List<LibraryOriginalsDto>> OriginalsAsync(string? libraryId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/conversions/originals?library_id={Esc(libraryId ?? "")}", AdminJsonContext.Default.ListLibraryOriginalsDto, ct);

    /// <summary>Deletes the originals of a library's converted books and puts the converted files in their place (admins)</summary>
    public async Task ReplaceOriginalsAsync(string libraryId, CancellationToken ct = default)
    {
        using var response = await http.PostAsync($"api/stripwolf/v1/admin/conversions/originals/{Esc(libraryId)}/replace", null, ct);
        await EnsureSuccessAsync(response, ct);
    }

    /// <summary>The books in the write folders of the writable libraries, per library that has some (admins)</summary>
    public Task<List<WriteFolderBooksDto>> WriteFolderBooksAsync(string? libraryId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/libraries/write-folder?library_id={Esc(libraryId ?? "")}", AdminJsonContext.Default.ListWriteFolderBooksDto, ct);

    /// <summary>Moves the books in a library's write folder into its root (admins)</summary>
    public async Task MoveIntoLibraryAsync(string libraryId, CancellationToken ct = default)
    {
        using var response = await http.PostAsync($"api/stripwolf/v1/admin/libraries/{Esc(libraryId)}/write-folder/move", null, ct);
        await EnsureSuccessAsync(response, ct);
    }

    /// <summary>Finished conversions, newest first (admins); <paramref name="before"/>: the previous page's nextBefore</summary>
    public Task<ConversionHistoryPageDto> ConversionHistoryAsync(string? libraryId, long? before = null, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/conversions/history?library_id={Esc(libraryId ?? "")}"
            + (before is { } b ? "&before=" + b.ToString(System.Globalization.CultureInfo.InvariantCulture) : ""),
            AdminJsonContext.Default.ConversionHistoryPageDto, ct);

    /// <summary>The scan settings a library's scans use now, each from the library or the server (<c>GET libraries/{id}/scan-settings</c>)</summary>
    public Task<ScanSettingValuesDto> ScanSettingsAsync(string libraryId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/libraries/{Esc(libraryId)}/scan-settings", AdminJsonContext.Default.ScanSettingValuesDto, ct);

    /// <summary>The detailed statistics of a library (<c>GET admin/libraries/{id}/details</c>): reads every book and page of it on the server</summary>
    public Task<LibraryDetailStatsDto> LibraryDetailsAsync(string libraryId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/libraries/{Esc(libraryId)}/details", AdminJsonContext.Default.LibraryDetailStatsDto, ct);

    /// <summary>What the folders of a library stand for, and the folders that hold others (<c>GET admin/libraries/{id}/folder-rules</c>)</summary>
    public Task<FolderOverviewDto> FolderRulesAsync(string libraryId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/libraries/{Esc(libraryId)}/folder-rules", AdminJsonContext.Default.FolderOverviewDto, ct);

    /// <summary>What another description of the folders would change (<c>POST admin/libraries/{id}/folder-rules/preview</c>)</summary>
    public Task<FolderPreviewDto> PreviewFolderRulesAsync(string libraryId, FolderRulesDto rules, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/admin/libraries/{Esc(libraryId)}/folder-rules/preview", rules, AdminJsonContext.Default.FolderRulesDto, AdminJsonContext.Default.FolderPreviewDto, ct);

    public Task SaveFolderRulesAsync(string libraryId, FolderRulesDto rules, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Put, $"api/stripwolf/v1/admin/libraries/{Esc(libraryId)}/folder-rules", rules, AdminJsonContext.Default.FolderRulesDto, ct);

    /// <summary>The structure a library's files are arranged in, and the runs that did it (<c>GET admin/libraries/{id}/arrangement</c>)</summary>
    public Task<ArrangementDto> ArrangementAsync(string libraryId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/libraries/{Esc(libraryId)}/arrangement", AdminJsonContext.Default.ArrangementDto, ct);

    /// <summary>What would move for a structure (<c>GET admin/libraries/{id}/arrangement/plan</c>)</summary>
    public Task<ArrangementPlanDto> ArrangementPlanAsync(string libraryId, string target, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/libraries/{Esc(libraryId)}/arrangement/plan?target={Esc(target)}", AdminJsonContext.Default.ArrangementPlanDto, ct);

    /// <summary>The structure for new series only; no file moves</summary>
    public Task SaveArrangementTargetAsync(string libraryId, string target, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Put, $"api/stripwolf/v1/admin/libraries/{Esc(libraryId)}/arrangement", new ArrangementTargetDto(target), AdminJsonContext.Default.ArrangementTargetDto, ct);

    /// <summary>Moves the files of an approved plan, in the background</summary>
    public Task StartArrangementAsync(string libraryId, ArrangementStartDto start, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/admin/libraries/{Esc(libraryId)}/arrangement", start, AdminJsonContext.Default.ArrangementStartDto, ct);

    /// <summary>Moves back what a run moved, in the background</summary>
    public async Task UndoArrangementAsync(string libraryId, long run, CancellationToken ct = default)
    {
        using var response = await http.PostAsync(string.Create(CultureInfo.InvariantCulture, $"api/stripwolf/v1/admin/libraries/{Esc(libraryId)}/arrangement/{run}/undo"), null, ct);
        await EnsureSuccessAsync(response, ct);
    }

    /// <summary>The folders of a library with series in them or below them (<c>GET libraries/{id}/series-folders</c>)</summary>
    public Task<List<StripWolf.Server.Contracts.StripWolf.SeriesFolderDto>> SeriesFoldersAsync(string libraryId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/libraries/{Esc(libraryId)}/series-folders", Sw.ListSeriesFolderDto, ct);

    /// <summary>The newest finished scans and scan test runs of a library (<c>GET libraries/{id}/scan-history</c>)</summary>
    public Task<List<ScanHistoryEntryDto>> ScanHistoryAsync(string libraryId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/libraries/{Esc(libraryId)}/scan-history", AdminJsonContext.Default.ListScanHistoryEntryDto, ct);

    /// <summary>The latest scan test of a library, null when none ran since the server started</summary>
    public async Task<ScanTestDto?> ScanTestAsync(string libraryId, CancellationToken ct = default)
    {
        using var response = await http.GetAsync($"api/stripwolf/v1/admin/libraries/{Esc(libraryId)}/scan-test", HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound)
        {
            return null;
        }
        await EnsureSuccessAsync(response, ct);
        return await response.Content.ReadFromJsonAsync(AdminJsonContext.Default.ScanTestDto, ct);
    }

    /// <summary>Queues a scan test of a library with <paramref name="sampleSize"/> books per run</summary>
    public Task<ScanTestDto> StartScanTestAsync(string libraryId, int sampleSize, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/admin/libraries/{Esc(libraryId)}/scan-test", new ScanTestRequestDto(sampleSize),
            AdminJsonContext.Default.ScanTestRequestDto, AdminJsonContext.Default.ScanTestDto, ct);

    /// <summary>Cancels a library's queued or running scan test</summary>
    public Task CancelScanTestAsync(string libraryId, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/admin/libraries/{Esc(libraryId)}/scan-test", ct);

    /// <summary>The latest barcode and OCR test of a library, null when none ran since the server started</summary>
    public async Task<IdentificationTestDto?> IdentificationTestAsync(string libraryId, CancellationToken ct = default)
    {
        using var response = await http.GetAsync($"api/stripwolf/v1/admin/libraries/{Esc(libraryId)}/identification-test", HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound)
        {
            return null;
        }
        await EnsureSuccessAsync(response, ct);
        return await response.Content.ReadFromJsonAsync(AdminJsonContext.Default.IdentificationTestDto, ct);
    }

    /// <summary>Queues a barcode and OCR test of a library with <paramref name="sampleSize"/> books per run</summary>
    public Task<IdentificationTestDto> StartIdentificationTestAsync(string libraryId, int sampleSize, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/admin/libraries/{Esc(libraryId)}/identification-test", new IdentificationTestRequestDto(sampleSize),
            AdminJsonContext.Default.IdentificationTestRequestDto, AdminJsonContext.Default.IdentificationTestDto, ct);

    /// <summary>Cancels a library's queued or running barcode and OCR test</summary>
    public Task CancelIdentificationTestAsync(string libraryId, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/admin/libraries/{Esc(libraryId)}/identification-test", ct);

    /// <summary>Queues a scan test of a library that is not created yet, with the settings of the new-library form</summary>
    public Task<ScanTestDto> StartNewLibraryScanTestAsync(LibraryCreationDto library, int sampleSize, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/stripwolf/v1/admin/libraries/scan-test", new NewLibraryScanTestRequestDto(library, sampleSize),
            AdminJsonContext.Default.NewLibraryScanTestRequestDto, AdminJsonContext.Default.ScanTestDto, ct);

    /// <summary>A scan test of a library that is not created yet, null when a newer test replaced it</summary>
    public async Task<ScanTestDto?> NewLibraryScanTestAsync(string testId, CancellationToken ct = default)
    {
        using var response = await http.GetAsync($"api/stripwolf/v1/admin/libraries/scan-test/{Esc(testId)}", HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode is HttpStatusCode.NotFound)
        {
            return null;
        }
        await EnsureSuccessAsync(response, ct);
        return await response.Content.ReadFromJsonAsync(AdminJsonContext.Default.ScanTestDto, ct);
    }

    /// <summary>Cancels the queued or running scan test of a library that is not created yet</summary>
    public Task CancelNewLibraryScanTestAsync(string testId, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/admin/libraries/scan-test/{Esc(testId)}", ct);

    /// <summary>Totals per visible library: series, books, pages, size, the caller's reading (<c>GET libraries/stats</c>)</summary>
    public Task<List<LibraryStatsDto>> LibraryStatsAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/admin/libraries/stats", AdminJsonContext.Default.ListLibraryStatsDto, ct);

    /// <summary>What waits for an admin on each page about the libraries, in all and per library (the numbers on the Libraries page's tabs)</summary>
    public Task<LibrariesAttentionDto> LibrariesAttentionAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/admin/libraries/attention", AdminJsonContext.Default.LibrariesAttentionDto, ct);

    /// <summary>Progress of library scans and analyses, and the task and conversion queues (admins); with <paramref name="libraries"/> each library's conversion and ignored-file counts</summary>
    public Task<TasksProgressDto> TasksProgressAsync(bool libraries = false, CancellationToken ct = default) =>
        GetAsync(libraries ? "api/stripwolf/v1/admin/tasks/progress?libraries=true" : "api/stripwolf/v1/admin/tasks/progress", AdminJsonContext.Default.TasksProgressDto, ct);

    /// <summary>Pauses the scans, imports and conversions (admins) until <see cref="ResumeBackgroundAsync"/></summary>
    public async Task PauseBackgroundAsync(CancellationToken ct = default)
    {
        using var response = await http.PostAsync("api/stripwolf/v1/admin/tasks/pause", null, ct);
        await EnsureSuccessAsync(response, ct);
    }

    /// <summary>Lets the paused scans, imports and conversions go on (admins)</summary>
    public async Task ResumeBackgroundAsync(CancellationToken ct = default)
    {
        using var response = await http.PostAsync("api/stripwolf/v1/admin/tasks/resume", null, ct);
        await EnsureSuccessAsync(response, ct);
    }

    /// <summary>
    /// "Convert now" / "Retry" (admins): puts the book at the front of the conversion queue; "Try anyway" (<paramref name="raisedLimits"/>)
    /// renders its PDF pages with raised limits this once
    /// </summary>
    public async Task<StripWolf.Server.Contracts.StripWolf.ConversionStatusDto> ConvertNowAsync(string bookId, CancellationToken ct = default, bool raisedLimits = false)
    {
        using var response = await http.PostAsync($"api/stripwolf/v1/admin/conversions/{Esc(bookId)}{(raisedLimits ? "?raisedLimits=true" : "")}", null, ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(Sw.ConversionStatusDto, ct))!;
    }

    // ----- syncing from other servers (admins) -----

    public Task<List<SyncRemoteDto>> SyncRemotesAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/admin/remotes", AdminJsonContext.Default.ListSyncRemoteDto, ct);

    public Task<SyncRemoteDto?> SyncRemoteAsync(string id, CancellationToken ct = default) =>
        GetOrNullAsync($"api/stripwolf/v1/admin/remotes/{Esc(id)}", AdminJsonContext.Default.SyncRemoteDto, ct);

    public Task<SyncRemoteDto> CreateSyncRemoteAsync(SyncRemoteRequestDto body) =>
        SendAsync(HttpMethod.Post, "api/stripwolf/v1/admin/remotes", body, AdminJsonContext.Default.SyncRemoteRequestDto, AdminJsonContext.Default.SyncRemoteDto);

    public Task<SyncRemoteDto> UpdateSyncRemoteAsync(string id, SyncRemoteRequestDto body) =>
        SendAsync(HttpMethod.Patch, $"api/stripwolf/v1/admin/remotes/{Esc(id)}", body, AdminJsonContext.Default.SyncRemoteRequestDto, AdminJsonContext.Default.SyncRemoteDto);

    public Task DeleteSyncRemoteAsync(string id) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/admin/remotes/{Esc(id)}");

    public Task<SyncRemoteTestResultDto> TestSyncRemoteAsync(SyncRemoteTestDto body, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/stripwolf/v1/admin/remotes/test", body, AdminJsonContext.Default.SyncRemoteTestDto, AdminJsonContext.Default.SyncRemoteTestResultDto, ct);

    public Task<List<RemoteLibraryDto>> SyncRemoteLibrariesAsync(string id, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/remotes/{Esc(id)}/libraries", AdminJsonContext.Default.ListRemoteLibraryDto, ct);

    public Task<RemoteSeriesPageDto> SyncRemoteSeriesAsync(string id, string? search, string? cursor, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/remotes/{Esc(id)}/series?search={Esc(search ?? "")}" + (cursor is null ? "" : "&cursor=" + Esc(cursor)), AdminJsonContext.Default.RemoteSeriesPageDto, ct);

    public Task<List<SyncExclusionDto>> SyncExclusionsAsync(string id, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/remotes/{Esc(id)}/exclusions", AdminJsonContext.Default.ListSyncExclusionDto, ct);

    public Task<List<SyncExclusionDto>> ExcludeSyncSeriesAsync(string id, IReadOnlyList<SyncExclusionDto> series) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/admin/remotes/{Esc(id)}/exclusions", new SyncExclusionsRequestDto(series),
            AdminJsonContext.Default.SyncExclusionsRequestDto, AdminJsonContext.Default.ListSyncExclusionDto);

    public Task<List<SyncExclusionDto>> IncludeSyncSeriesAsync(string id, IReadOnlyList<SyncExclusionDto> series) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/admin/remotes/{Esc(id)}/exclusions/delete", new SyncExclusionsRequestDto(series),
            AdminJsonContext.Default.SyncExclusionsRequestDto, AdminJsonContext.Default.ListSyncExclusionDto);

    public Task<List<SyncReviewDto>> SyncReviewAsync(string id, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/remotes/{Esc(id)}/review", AdminJsonContext.Default.ListSyncReviewDto, ct);

    public Task<List<SyncReviewDto>> DecideSyncReviewAsync(string id, IReadOnlyList<SyncReviewDecisionDto> decisions) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/admin/remotes/{Esc(id)}/review", new SyncReviewRequestDto(decisions),
            AdminJsonContext.Default.SyncReviewRequestDto, AdminJsonContext.Default.ListSyncReviewDto);

    public Task<List<SyncPlacementDto>> SyncPlacementsAsync(string id, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/remotes/{Esc(id)}/placements", AdminJsonContext.Default.ListSyncPlacementDto, ct);

    public Task<List<SyncPlacementDto>> ForgetSyncPlacementsAsync(string id, IReadOnlyList<string> seriesIds) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/admin/remotes/{Esc(id)}/placements/delete", new SyncSeriesIdsDto(seriesIds),
            AdminJsonContext.Default.SyncSeriesIdsDto, AdminJsonContext.Default.ListSyncPlacementDto);

    public Task<SyncRunDto> StartSyncAsync(string id, bool dryRun) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/admin/remotes/{Esc(id)}/run", new SyncRunRequestDto(dryRun),
            AdminJsonContext.Default.SyncRunRequestDto, AdminJsonContext.Default.SyncRunDto);

    public Task CancelSyncAsync(string id) => SendAsync(HttpMethod.Post, $"api/stripwolf/v1/admin/remotes/{Esc(id)}/cancel");

    public Task<SyncRunPageDto> SyncRunsAsync(string? remoteId, long? before, CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/admin/remotes/runs?size=20" + (remoteId is null ? "" : "&remoteId=" + Esc(remoteId))
            + (before is { } b ? "&before=" + b.ToString(System.Globalization.CultureInfo.InvariantCulture) : ""), AdminJsonContext.Default.SyncRunPageDto, ct);

    public Task<SyncRunDetailDto?> SyncRunAsync(long id, CancellationToken ct = default) =>
        GetOrNullAsync($"api/stripwolf/v1/admin/remotes/runs/{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}", AdminJsonContext.Default.SyncRunDetailDto, ct);

    public Task<SyncSettingsDto> SyncSettingsAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/admin/remotes/settings", AdminJsonContext.Default.SyncSettingsDto, ct);

    public Task<SyncSettingsDto> SaveSyncSettingsAsync(SyncSettingsDto body) =>
        SendAsync(HttpMethod.Put, "api/stripwolf/v1/admin/remotes/settings", body, AdminJsonContext.Default.SyncSettingsDto, AdminJsonContext.Default.SyncSettingsDto);

    // ----- import folders (docs/imports.md) -----

    public Task<List<ImportFolderDto>> ImportFoldersAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/admin/imports/folders", AdminJsonContext.Default.ListImportFolderDto, ct);

    public Task<ImportFolderDto> SaveImportFolderAsync(string libraryId, ImportFolderRequestDto body) =>
        SendAsync(HttpMethod.Put, $"api/stripwolf/v1/admin/imports/folders/{Esc(libraryId)}", body, AdminJsonContext.Default.ImportFolderRequestDto, AdminJsonContext.Default.ImportFolderDto);

    public Task DeleteImportFolderAsync(string libraryId) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/admin/imports/folders/{Esc(libraryId)}");

    /// <summary>The first <paramref name="size"/> files of the import folders (<paramref name="states"/> comma separated, all when null)</summary>
    public Task<List<ImportItemDto>> ImportItemsAsync(string? libraryId, string? states, int size, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/imports?size={size.ToString(System.Globalization.CultureInfo.InvariantCulture)}&libraryId={Esc(libraryId ?? "")}&state={Esc(states ?? "")}", AdminJsonContext.Default.ListImportItemDto, ct);

    public Task<ImportItemDto> PlaceImportAsync(long id, ImportPlaceDto body) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/admin/imports/{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}/place", body, AdminJsonContext.Default.ImportPlaceDto, AdminJsonContext.Default.ImportItemDto);

    /// <summary>discard, delete, check-again or undo</summary>
    public Task ImportActionAsync(long id, string action) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/admin/imports/{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}/{action}");

    public Task CheckImportsNowAsync(string libraryId) =>
        SendAsync(HttpMethod.Post, "api/stripwolf/v1/admin/imports/check-now?libraryId=" + Uri.EscapeDataString(libraryId));

    /// <summary>Deletes every file of the import folders ("": of every library) in <paramref name="state"/> (DUPLICATE or DISCARDED)</summary>
    public Task<ImportOriginalsDeletedDto> DeleteAllImportsAsync(string libraryId, string state) =>
        PostJsonTextAsync($"api/stripwolf/v1/admin/imports/delete?libraryId={Esc(libraryId)}&state={Esc(state)}", "{}", AdminJsonContext.Default.ImportOriginalsDeletedDto);

    public Task<ImportOriginalsDeletedDto> DeleteImportOriginalsAsync(string? libraryId) =>
        PostJsonTextAsync($"api/stripwolf/v1/admin/imports/originals/delete?libraryId={Esc(libraryId ?? "")}", "{}", AdminJsonContext.Default.ImportOriginalsDeletedDto);

    // ----- remote servers (one list for the sync and for imports) -----

    public Task<List<RemoteServerDto>> RemoteServersAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/admin/remote-servers", AdminJsonContext.Default.ListRemoteServerDto, ct);

    public Task<RemoteServerDto> CreateRemoteServerAsync(RemoteServerRequestDto body) =>
        SendAsync(HttpMethod.Post, "api/stripwolf/v1/admin/remote-servers", body, AdminJsonContext.Default.RemoteServerRequestDto, AdminJsonContext.Default.RemoteServerDto);

    public Task<RemoteServerDto> UpdateRemoteServerAsync(string id, RemoteServerRequestDto body) =>
        SendAsync(HttpMethod.Patch, $"api/stripwolf/v1/admin/remote-servers/{Esc(id)}", body, AdminJsonContext.Default.RemoteServerRequestDto, AdminJsonContext.Default.RemoteServerDto);

    public Task DeleteRemoteServerAsync(string id) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/admin/remote-servers/{Esc(id)}");

    public Task<List<RemoteServerLibraryDto>> RemoteServerLibrariesAsync(string id, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/remote-servers/{Esc(id)}/libraries", AdminJsonContext.Default.ListRemoteServerLibraryDto, ct);

    public Task<RemoteServerSeriesPageDto> RemoteServerSeriesAsync(string id, string? libraryId, string? search, string? cursor, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/remote-servers/{Esc(id)}/series?libraryId={Esc(libraryId ?? "")}&search={Esc(search ?? "")}" + (cursor is null ? "" : "&cursor=" + Esc(cursor)),
            AdminJsonContext.Default.RemoteServerSeriesPageDto, ct);

    public Task<List<RemoteBookPickDto>> RemoteSeriesBooksAsync(string id, string seriesId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/remote-servers/{Esc(id)}/series/{Esc(seriesId)}/books", AdminJsonContext.Default.ListRemoteBookPickDto, ct);

    /// <summary>The cover of a remote series, read through this server</summary>
    public static string RemoteSeriesCoverUrl(string remoteId, string seriesId) =>
        $"api/stripwolf/v1/admin/remote-servers/{Esc(remoteId)}/series/{Esc(seriesId)}/thumbnail";

    /// <summary>The cover of a remote book, read through this server</summary>
    public static string RemoteBookCoverUrl(string remoteId, string bookId) =>
        $"api/stripwolf/v1/admin/remote-servers/{Esc(remoteId)}/books/{Esc(bookId)}/thumbnail";

    public Task<List<RemoteImportTargetDto>> RemoteImportTargetsAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/admin/imports/remote/targets", AdminJsonContext.Default.ListRemoteImportTargetDto, ct);

    /// <summary>The first <paramref name="size"/> books picked on remote servers (<paramref name="states"/> comma separated) for one library, or ("") for all</summary>
    public Task<List<RemoteImportDto>> RemoteImportsAsync(string libraryId, string states, int size, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/imports/remote?size={size.ToString(System.Globalization.CultureInfo.InvariantCulture)}&libraryId={Esc(libraryId)}&state={Esc(states)}",
            AdminJsonContext.Default.ListRemoteImportDto, ct);

    public Task<RemoteImportCountsDto> RemoteImportCountsAsync(string libraryId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/admin/imports/remote/counts?libraryId={Esc(libraryId)}", AdminJsonContext.Default.RemoteImportCountsDto, ct);

    public Task<List<RemoteImportDto>> PickRemoteBooksAsync(RemoteImportRequestDto body) =>
        SendAsync(HttpMethod.Post, "api/stripwolf/v1/admin/imports/remote", body, AdminJsonContext.Default.RemoteImportRequestDto, AdminJsonContext.Default.ListRemoteImportDto);

    public Task<RemoteImportDto> RetryRemoteImportAsync(long id) =>
        PostJsonTextAsync($"api/stripwolf/v1/admin/imports/remote/{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}/retry", "{}", AdminJsonContext.Default.RemoteImportDto);

    public Task RemoveRemoteImportAsync(long id) =>
        SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/admin/imports/remote/{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}");

    /// <summary>The URL of the first page of an imported file (a small JPEG)</summary>
    public static string ImportCoverUrl(long id, DateTime changed) =>
        $"api/stripwolf/v1/admin/imports/{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}/cover?v={changed.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>The cover of the book a placed import became (<c>GET books/{id}/thumbnail</c>), versioned by when it was placed</summary>
    public static string ImportedBookCoverUrl(string bookId, DateTime placed) =>
        $"api/stripwolf/v1/books/{Esc(bookId)}/thumbnail?v={placed.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>"Treat as a comic anyway"</summary>
    public Task IncludeFileAsync(string bookId) => SendAsync(HttpMethod.Post, $"api/stripwolf/v1/admin/ignored/{Esc(bookId)}/include");

    /// <summary>Removes the admin's decision for the file (back to automatic)</summary>
    public Task ResetFileAsync(string bookId) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/admin/ignored/{Esc(bookId)}/include");

    /// <summary>Fills the book's empty details from the online catalogues by its ISBN now (admins)</summary>
    public async Task<StripWolf.Server.Contracts.StripWolf.IsbnLookupResultDto> LookupIsbnAsync(string bookId, CancellationToken ct = default)
    {
        using var response = await http.PostAsync($"api/stripwolf/v1/books/{Esc(bookId)}/isbn-lookup", null, ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(Sw.IsbnLookupResultDto, ct))!;
    }

    /// <summary>
    /// "Fetch details": the editions of the book's album its language's national library knows (admins); without
    /// <paramref name="query"/> the book's own title, series and number are searched
    /// </summary>
    public async Task<StripWolf.Server.Contracts.StripWolf.CatalogueSearchDto> CatalogueSearchAsync(string bookId,
        StripWolf.Server.Contracts.StripWolf.CatalogueSearchQueryDto? query, CancellationToken ct = default)
    {
        var url = $"api/stripwolf/v1/books/{Esc(bookId)}/catalogue-search";
        if (query is not null)
        {
            url += $"?title={Esc(query.Title)}&series={Esc(query.Series ?? "")}&number={Esc(query.Number ?? "")}";
        }
        using var response = await http.GetAsync(url, ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(Sw.CatalogueSearchDto, ct))!;
    }

    /// <summary>What the catalogues know about an ISBN, merged as a lookup would fill a book (admins); changes nothing</summary>
    public async Task<StripWolf.Server.Contracts.StripWolf.CatalogueDetailsDto> CatalogueDetailsAsync(string isbn, CancellationToken ct = default)
    {
        using var response = await http.GetAsync($"api/stripwolf/v1/isbn-lookup/{Esc(isbn)}", ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(Sw.CatalogueDetailsDto, ct))!;
    }

    /// <summary>The details of a candidate known by its catalogue's own id (a Metron issue)</summary>
    public async Task<StripWolf.Server.Contracts.StripWolf.CatalogueDetailsDto> CatalogueRecordAsync(string catalogue, string recordId, CancellationToken ct = default)
    {
        using var response = await http.GetAsync($"api/stripwolf/v1/catalogue-records/{Esc(catalogue)}/{Esc(recordId)}", ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(Sw.CatalogueDetailsDto, ct))!;
    }

    /// <summary>The stored OCR search of a book's imprint pages (admins); null when it was never searched</summary>
    public Task<BookOcrDto?> BookOcrAsync(string bookId, CancellationToken ct = default) =>
        GetOrNullAsync($"api/stripwolf/v1/admin/books/{Esc(bookId)}/ocr", AdminJsonContext.Default.BookOcrDto, ct);

    /// <summary>Reads a book's imprint pages again (admins): its stored OCR search is forgotten and its library's search queued</summary>
    public async Task ReadBookOcrAgainAsync(string bookId, CancellationToken ct = default)
    {
        using var response = await http.PostAsync($"api/stripwolf/v1/admin/books/{Esc(bookId)}/ocr", null, ct);
        await EnsureSuccessAsync(response, ct);
    }

    /// <summary>How each online catalogue of the ISBN lookup has answered since the server started (admins)</summary>
    public Task<List<OcrPageOrderDto>> OcrPageOrderAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/admin/ocr/page-order", AdminJsonContext.Default.ListOcrPageOrderDto, ct);

    public Task<List<IsbnCatalogueDto>> IsbnCataloguesAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/admin/isbn-lookup/catalogues", AdminJsonContext.Default.ListIsbnCatalogueDto, ct);

    /// <summary>Queues a new analysis of one book (admins), e.g. after its file was repaired with the same size and date</summary>
    public Task AnalyzeBookAsync(string bookId) => SendAsync(HttpMethod.Post, $"api/stripwolf/v1/admin/books/{Esc(bookId)}/analyze");

    /// <summary>Writes the book's details into its file (admins); the answer lists the elements written</summary>
    public Task<FileDetailsDto> WriteFileDetailsAsync(string bookId) =>
        PostJsonTextAsync($"api/stripwolf/v1/admin/books/{Esc(bookId)}/file-details", "{}", AdminJsonContext.Default.FileDetailsDto);

    /// <summary>The smaller copy of an oversized book: offered, being made or in use (admins)</summary>
    public Task<SmallerCopyDto> SmallerCopyAsync(string bookId, CancellationToken ct = default) => GetAsync(SmallerUrl(bookId), AdminJsonContext.Default.SmallerCopyDto, ct);

    /// <summary>Tries out a few pages in the background: what the smaller copies to choose from would be like (admins)</summary>
    public Task<SmallerCopyDto> TrySmallerAsync(string bookId) => PostJsonTextAsync(SmallerUrl(bookId) + "/samples", "{}", AdminJsonContext.Default.SmallerCopyDto);

    /// <summary>A page tried out as it would be in the smaller copy of this resolution (admins)</summary>
    /// <param name="version">The book's (<see cref="PageImages.Version"/>): a changed book is tried out again</param>
    public static string SmallerSampleUrl(string bookId, string resolution, int page, string version) =>
        FormattableString.Invariant($"{SmallerUrl(bookId)}/samples/{Esc(resolution)}?page={page}&v={Esc(version)}");

    /// <summary>Has the smaller copy made in the background (admins)</summary>
    /// <param name="resolution">One of <see cref="SmallerCopyResolutions"/></param>
    public Task<SmallerCopyDto> MakeSmallerAsync(string bookId, string resolution) => PostJsonTextAsync($"{SmallerUrl(bookId)}?resolution={Esc(resolution)}", "{}", AdminJsonContext.Default.SmallerCopyDto);

    /// <summary>Back to the original: the smaller copy is deleted, or taken off the queue (admins)</summary>
    public Task DiscardSmallerAsync(string bookId) => SendAsync(HttpMethod.Delete, SmallerUrl(bookId));

    /// <summary>Deletes the original for good, the smaller copy takes its place (admins)</summary>
    public Task KeepSmallerAsync(string bookId) => SendAsync(HttpMethod.Post, SmallerUrl(bookId) + "/keep");

    private static string SmallerUrl(string bookId) => $"api/stripwolf/v1/admin/books/{Esc(bookId)}/smaller";

    /// <summary>Queues the writing of the details of every book of a series into its file (admins)</summary>
    public Task WriteSeriesFileDetailsAsync(string seriesId) => SendAsync(HttpMethod.Post, $"api/stripwolf/v1/admin/series/{Esc(seriesId)}/file-details");

    /// <summary>Puts a book on the ignored files list</summary>
    public Task IgnoreBookAsync(string bookId) => SendAsync(HttpMethod.Post, $"api/stripwolf/v1/admin/books/{Esc(bookId)}/ignore");

    /// <summary>The default download of a book: the CBZ the server stored for it, else its own file (admins also reach ignored files)</summary>
    public static string FileUrl(string bookId) => $"api/stripwolf/v1/books/{Esc(bookId)}/file";

    public static string Esc(string value) => Uri.EscapeDataString(value);

    /// <summary>Narrows a list to some libraries; empty: all of them</summary>
    private static string LibraryQuery(IReadOnlyList<string> libraryIds) => string.Concat(libraryIds.Select(id => "&library_id=" + Esc(id)));

    /// <summary>The <c>total</c> parameter of a rows list: without it the server leaves the counting of the whole list out</summary>
    private static string TotalQuery(bool total) => total ? "" : "&total=false";

    /// <summary>"metadata.titleSort,asc" (one Komga sort parameter)</summary>
    // several sorts are separated by ';' ("series,asc;metadata.numberSort,asc")
    private static string SortQuery(string? sort) => string.IsNullOrEmpty(sort)
        ? ""
        : string.Concat(sort.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(s => "&sort=" + Uri.EscapeDataString(s).Replace("%2C", ",")));

    // ---------- this program as a helper of another server (docs/helpers.md) ----------

    private const string HelperMode = "api/stripwolf/v1/helper-mode";

    /// <summary>Whether this is a helper or a server, and whether a new server may still become a helper</summary>
    public Task<HelperModeDto> HelperModeAsync(CancellationToken ct = default) => GetAsync(HelperMode, AdminJsonContext.Default.HelperModeDto, ct);

    /// <summary>A new server becomes a helper: it starts again as one</summary>
    public Task BeHelperAsync(CancellationToken ct = default) => SendAsync(HttpMethod.Post, HelperMode, ct);

    /// <summary>Waits until the program started again as a helper (or as a server); false when it did not within a minute</summary>
    public async Task<bool> WaitForHelperModeAsync(bool active, CancellationToken ct = default)
    {
        for (var attempt = 0; attempt < 60; attempt++)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
            try
            {
                if ((await HelperModeAsync(ct)).Active == active)
                {
                    return true;
                }
            }
            catch (Exception e) when (e is ApiException or HttpRequestException)
            {
                // it is starting
            }
        }
        return false;
    }

    public Task<HelperModeDto> HelperPairAsync(string server, string code, string name, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, HelperMode + "/pair", new HelperModePairDto(server, code, name), AdminJsonContext.Default.HelperModePairDto, AdminJsonContext.Default.HelperModeDto, ct);

    /// <summary>The server's folders and where they are on this computer</summary>
    public Task<HelperFolderDto[]> HelperFoldersAsync(CancellationToken ct = default) => GetAsync(HelperMode + "/folders", AdminJsonContext.Default.HelperFolderDtoArray, ct);

    /// <summary>Stored only when every folder given is there; the answer says which are not</summary>
    public Task<HelperFolderDto[]> SetHelperFoldersAsync(HelperFolderDto[] folders, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Put, HelperMode + "/folders", folders, AdminJsonContext.Default.HelperFolderDtoArray, AdminJsonContext.Default.HelperFolderDtoArray, ct);

    public Task<HelperModeDto> HelperSpeedAsync(string speed, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Put, HelperMode + "/speed", new HelperModeSpeedDto(speed), AdminJsonContext.Default.HelperModeSpeedDto, AdminJsonContext.Default.HelperModeDto, ct);

    public Task<HelperModeDto> HelperPauseAsync(CancellationToken ct = default) => SendAsync(HttpMethod.Post, HelperMode + "/pause", AdminJsonContext.Default.HelperModeDto, ct);

    public Task<HelperModeDto> HelperResumeAsync(CancellationToken ct = default) => SendAsync(HttpMethod.Post, HelperMode + "/resume", AdminJsonContext.Default.HelperModeDto, ct);

    /// <summary>Stops helping for good: the program starts again as a server</summary>
    public Task HelperLeaveAsync(CancellationToken ct = default) => SendAsync(HttpMethod.Delete, HelperMode, ct);
}
