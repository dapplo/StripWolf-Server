using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using StripWolf.Server.Contracts.Json;
using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Client.Services;

/// <summary>
/// Adds <c>X-Requested-With: XMLHttpRequest</c> to every request (required by the server for cookie-authenticated writes), and
/// <c>X-StripWolf-Refresh</c> to the requests nobody reads from: live reloads (<c>live</c>) and everything the admin pages ask for
/// (<c>admin</c>), so working in the admin section never slows a scan down
/// </summary>
public sealed class XhrHeaderHandler(Func<string>? currentPage = null) : DelegatingHandler
{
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
        return base.SendAsync(request, cancellationToken);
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
public sealed class ApiException(HttpStatusCode status, string message, TimeSpan? retryAfter = null) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;

    /// <summary>From <c>Retry-After</c> on 429</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;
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
        throw new ApiException(response.StatusCode, string.IsNullOrWhiteSpace(message) ? $"{(int)response.StatusCode} {response.ReasonPhrase}" : message, retryAfter);
    }

    // ---------- claim and sign-in ----------

    public Task<ClaimStatusDto> ClaimStatusAsync(CancellationToken ct = default) => GetAsync("api/stripwolf/v1/claim", Json.ClaimStatusDto, ct);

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

    public Task<LibraryDto> CreateLibraryAsync(LibraryCreationDto body) => SendAsync(HttpMethod.Post, "api/stripwolf/v1/libraries", body, Json.LibraryCreationDto, Json.LibraryDto);

    public Task UpdateLibraryAsync(string id, LibraryUpdateDto body) => SendAsync(HttpMethod.Patch, $"api/stripwolf/v1/libraries/{Esc(id)}", body, Json.LibraryUpdateDto);

    public Task DeleteLibraryAsync(string id) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/libraries/{Esc(id)}");

    /// <summary>The server's folders below <paramref name="path"/> ("" for the top level), for picking a library folder (admins)</summary>
    public Task<DirectoryListingDto> FoldersAsync(string path, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/stripwolf/v1/filesystem", new DirectoryRequestDto { Path = path }, Json.DirectoryRequestDto, Json.DirectoryListingDto, ct);

    /// <summary>action: scan, analyze, refresh-metadata, empty-trash</summary>
    public Task LibraryActionAsync(string id, string action, bool deep = false) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/libraries/{Esc(id)}/{action}" + (deep ? "?deep=true" : ""));

    // ---------- series ----------

    public Task<KomgaPage<SeriesDto>> SeriesListAsync(string searchJson, int page, int size, string? sort, CancellationToken ct = default) =>
        PostJsonTextAsync($"api/stripwolf/v1/series/list?page={page}&size={size}" + SortQuery(sort), searchJson, Json.KomgaPageSeriesDto, ct);

    public Task<List<GroupCountDto>> SeriesAlphabeticalGroupsAsync(string searchJson, CancellationToken ct = default) =>
        PostJsonTextAsync("api/stripwolf/v1/series/list/alphabetical-groups", searchJson, Json.ListGroupCountDto, ct);

    public Task<KomgaPage<SeriesDto>> SeriesNewAsync(int size, CancellationToken ct = default) => GetAsync($"api/stripwolf/v1/series/new?size={size}", Json.KomgaPageSeriesDto, ct);

    public Task<KomgaPage<SeriesDto>> SeriesUpdatedAsync(int size, CancellationToken ct = default) => GetAsync($"api/stripwolf/v1/series/updated?size={size}", Json.KomgaPageSeriesDto, ct);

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

    public Task<KomgaPage<BookDto>> BooksListAsync(string searchJson, int page, int size, string? sort, CancellationToken ct = default) =>
        PostJsonTextAsync($"api/stripwolf/v1/books/list?page={page}&size={size}" + SortQuery(sort), searchJson, Json.KomgaPageBookDto, ct);

    public Task<KomgaPage<BookDto>> BooksLatestAsync(int size, CancellationToken ct = default) => GetAsync($"api/stripwolf/v1/books/latest?size={size}", Json.KomgaPageBookDto, ct);

    public Task<KomgaPage<BookDto>> BooksOnDeckAsync(int size, CancellationToken ct = default) => GetAsync($"api/stripwolf/v1/books/ondeck?size={size}", Json.KomgaPageBookDto, ct);

    public Task<BookDto?> BookAsync(string id, CancellationToken ct = default) => GetOrNullAsync($"api/stripwolf/v1/books/{Esc(id)}", Json.BookDto, ct);

    /// <summary>The previous/next book in the series, or in the read list when <paramref name="readListId"/> is set; null at the ends</summary>
    public Task<BookDto?> SiblingAsync(string bookId, bool next, string? readListId, CancellationToken ct = default) =>
        GetOrNullAsync(readListId is null
            ? $"api/stripwolf/v1/books/{Esc(bookId)}/{(next ? "next" : "previous")}"
            : $"api/stripwolf/v1/readlists/{Esc(readListId)}/books/{Esc(bookId)}/{(next ? "next" : "previous")}", Json.BookDto, ct);

    public Task<List<PageDto>> PagesAsync(string id, CancellationToken ct = default) => GetAsync($"api/stripwolf/v1/books/{Esc(id)}/pages", Json.ListPageDto, ct);

    public Task<List<ReadListDto>> BookReadListsAsync(string id, CancellationToken ct = default) => GetAsync($"api/stripwolf/v1/books/{Esc(id)}/readlists", Json.ListReadListDto, ct);

    public Task MarkBookReadAsync(string id) => SendAsync(HttpMethod.Patch, $"api/stripwolf/v1/books/{Esc(id)}/read-progress", new ReadProgressUpdateDto(null, true), Json.ReadProgressUpdateDto);

    public Task MarkBookUnreadAsync(string id) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/books/{Esc(id)}/read-progress");

    public Task PatchBookMetadataAsync(string id, BookMetadataUpdateDto body) => SendAsync(HttpMethod.Patch, $"api/stripwolf/v1/books/{Esc(id)}/metadata", body, Json.BookMetadataUpdateDto);

    // ---------- collections and read lists ----------

    public Task<KomgaPage<CollectionDto>> CollectionsAsync(string? search = null, CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/collections?unpaged=true" + (string.IsNullOrWhiteSpace(search) ? "" : "&search=" + Esc(search)), Json.KomgaPageCollectionDto, ct);

    public Task<CollectionDto?> CollectionAsync(string id, CancellationToken ct = default) => GetOrNullAsync($"api/stripwolf/v1/collections/{Esc(id)}", Json.CollectionDto, ct);

    public Task<KomgaPage<SeriesDto>> CollectionSeriesAsync(string id, CancellationToken ct = default) => GetAsync($"api/stripwolf/v1/collections/{Esc(id)}/series?unpaged=true", Json.KomgaPageSeriesDto, ct);

    public Task<CollectionDto> CreateCollectionAsync(CollectionCreationDto body) => SendAsync(HttpMethod.Post, "api/stripwolf/v1/collections", body, Json.CollectionCreationDto, Json.CollectionDto);

    public Task UpdateCollectionAsync(string id, CollectionUpdateDto body) => SendAsync(HttpMethod.Patch, $"api/stripwolf/v1/collections/{Esc(id)}", body, Json.CollectionUpdateDto);

    public Task DeleteCollectionAsync(string id) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/collections/{Esc(id)}");

    public Task<KomgaPage<ReadListDto>> ReadListsAsync(string? search = null, CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/readlists?unpaged=true" + (string.IsNullOrWhiteSpace(search) ? "" : "&search=" + Esc(search)), Json.KomgaPageReadListDto, ct);

    public Task<ReadListDto?> ReadListAsync(string id, CancellationToken ct = default) => GetOrNullAsync($"api/stripwolf/v1/readlists/{Esc(id)}", Json.ReadListDto, ct);

    public Task<KomgaPage<BookDto>> ReadListBooksAsync(string id, CancellationToken ct = default) => GetAsync($"api/stripwolf/v1/readlists/{Esc(id)}/books?unpaged=true", Json.KomgaPageBookDto, ct);

    public Task<ReadListDto> CreateReadListAsync(ReadListCreationDto body) => SendAsync(HttpMethod.Post, "api/stripwolf/v1/readlists", body, Json.ReadListCreationDto, Json.ReadListDto);

    public Task UpdateReadListAsync(string id, ReadListUpdateDto body) => SendAsync(HttpMethod.Patch, $"api/stripwolf/v1/readlists/{Esc(id)}", body, Json.ReadListUpdateDto);

    public Task DeleteReadListAsync(string id) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/readlists/{Esc(id)}");

    // ---------- referential ----------

    /// <summary>kind: genres, tags/series, publishers, languages, age-ratings</summary>
    public Task<List<string>> ReferentialAsync(string kind, string? libraryId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/{kind}" + (libraryId is null ? "" : "?library_id=" + Esc(libraryId)), Json.ListString, ct);

    // ---------- users, account, server ----------

    public Task<List<UserDto>> UsersAsync(CancellationToken ct = default) => GetAsync("api/stripwolf/v1/users", Json.ListUserDto, ct);

    public Task<UserDto> CreateUserAsync(UserCreationDto body) => SendAsync(HttpMethod.Post, "api/stripwolf/v1/users", body, Json.UserCreationDto, Json.UserDto);

    public Task UpdateUserAsync(string id, UserUpdateDto body) => SendAsync(HttpMethod.Patch, $"api/stripwolf/v1/users/{Esc(id)}", body, Json.UserUpdateDto);

    public Task DeleteUserAsync(string id) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/users/{Esc(id)}");

    /// <summary>userId null: the caller's own password</summary>
    public Task ChangePasswordAsync(string? userId, string password) =>
        SendAsync(HttpMethod.Patch, userId is null ? "api/stripwolf/v1/users/me/password" : $"api/stripwolf/v1/users/{Esc(userId)}/password", new PasswordUpdateDto(password), Json.PasswordUpdateDto);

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

    public Task<KomgaPage<SeriesDto>> ShelfSeriesAsync(string id, int page, int size, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/shelves/{Esc(id)}/series?page={page}&size={size}", Json.KomgaPageSeriesDto, ct);

    public Task<StripWolf.Server.Contracts.StripWolf.ShelfDto> CreateShelfAsync(StripWolf.Server.Contracts.StripWolf.ShelfCreationDto body) =>
        SendAsync(HttpMethod.Post, "api/stripwolf/v1/shelves", body, StripWolfJsonContext.Default.ShelfCreationDto, StripWolfJsonContext.Default.ShelfDto);

    public Task UpdateShelfAsync(string id, StripWolf.Server.Contracts.StripWolf.ShelfUpdateDto body) =>
        SendAsync(HttpMethod.Patch, $"api/stripwolf/v1/shelves/{Esc(id)}", body, StripWolfJsonContext.Default.ShelfUpdateDto);

    public Task<List<StripWolf.Server.Contracts.StripWolf.GoneSeriesDto>> ShelfGoneAsync(string id, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/shelves/{Esc(id)}/gone", StripWolfJsonContext.Default.ListGoneSeriesDto, ct);

    public Task DismissGoneAsync(string goneId) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/gone-series/{Esc(goneId)}");

    public Task DeleteShelfAsync(string id) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/shelves/{Esc(id)}");

    public Task AddToShelfAsync(string id, IReadOnlyList<string> seriesIds, string? label = null) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/shelves/{Esc(id)}/series", new StripWolf.Server.Contracts.StripWolf.ShelfSeriesDto(seriesIds, label),
            StripWolfJsonContext.Default.ShelfSeriesDto);

    public Task RemoveFromShelfAsync(string id, IReadOnlyList<string> seriesIds) =>
        SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/shelves/{Esc(id)}/series", new StripWolf.Server.Contracts.StripWolf.ShelfSeriesDto(seriesIds),
            StripWolfJsonContext.Default.ShelfSeriesDto);

    public Task<List<StripWolf.Server.Contracts.StripWolf.ShelfDto>> SeriesShelvesAsync(string seriesId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/series/{Esc(seriesId)}/shelves", StripWolfJsonContext.Default.ListShelfDto, ct);

    public Task<StripWolf.Server.Contracts.StripWolf.UserShelvesDto> UserShelvesAsync(string userId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/users/{Esc(userId)}/shelves", StripWolfJsonContext.Default.UserShelvesDto, ct);

    public Task SetUserShelvesAsync(string userId, IReadOnlyList<string> shelfIds) =>
        SendAsync(HttpMethod.Put, $"api/stripwolf/v1/users/{Esc(userId)}/shelves", new StripWolf.Server.Contracts.StripWolf.UserShelvesDto(shelfIds),
            StripWolfJsonContext.Default.UserShelvesDto);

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

    public Task<KomgaPage<StripWolf.Server.Contracts.StripWolf.IgnoredFileDto>> IgnoredFilesAsync(string? libraryId, string? reason, string? search, int page, int size,
        CancellationToken ct = default)
    {
        var query = $"api/stripwolf/v1/ignored?page={page}&size={size}";
        if (!string.IsNullOrEmpty(libraryId)) query += "&library_id=" + Esc(libraryId);
        if (!string.IsNullOrEmpty(reason)) query += "&reason=" + Esc(reason);
        if (!string.IsNullOrWhiteSpace(search)) query += "&search=" + Esc(search.Trim());
        return GetAsync(query, Sw.KomgaPageIgnoredFileDto, ct);
    }

    /// <summary>Groups of duplicates the caller can see (<c>GET duplicates</c>)</summary>
    public Task<KomgaPage<StripWolf.Server.Contracts.StripWolf.DuplicateGroupDto>> DuplicatesAsync(string? libraryId, string? reason, int page, int size,
        bool? decided = null, CancellationToken ct = default)
    {
        var query = $"api/stripwolf/v1/duplicates?page={page}&size={size}";
        if (!string.IsNullOrEmpty(libraryId)) query += "&library_id=" + Esc(libraryId);
        if (!string.IsNullOrEmpty(reason)) query += "&reason=" + Esc(reason);
        if (decided is { } d) query += "&decided=" + (d ? "true" : "false");
        return GetAsync(query, Sw.KomgaPageDuplicateGroupDto, ct);
    }

    /// <summary>Keeps one book of a group of duplicates (<c>PUT duplicates/choice</c>, admins)</summary>
    public Task ChooseDuplicateAsync(string reason, string key, string bookId) =>
        SendAsync(HttpMethod.Put, "api/stripwolf/v1/duplicates/choice", new StripWolf.Server.Contracts.StripWolf.DuplicateChoiceDto(reason, key, bookId), Sw.DuplicateChoiceDto);

    /// <summary>Forgets the kept book of a group (<c>DELETE duplicates/choice</c>, admins)</summary>
    public Task ClearDuplicateChoiceAsync(string reason, string key) =>
        SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/duplicates/choice?reason={Esc(reason)}&key={Esc(key)}");

    /// <summary>Repeated page images no admin decided on (<c>GET page-hashes/unknown</c>, admins), most pages first</summary>
    public Task<KomgaPage<StripWolf.Server.Contracts.StripWolf.PageHashUnknownDto>> UnknownPageHashesAsync(int page, int size, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/page-hashes/unknown?page={page}&size={size}", Sw.KomgaPagePageHashUnknownDto, ct);

    /// <summary>Page images an admin decided on with one of <paramref name="actions"/> (<c>GET page-hashes</c>, admins)</summary>
    public Task<KomgaPage<StripWolf.Server.Contracts.StripWolf.PageHashKnownDto>> KnownPageHashesAsync(IEnumerable<string> actions, int page, int size, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/page-hashes?page={page}&size={size}" + string.Concat(actions.Select(a => "&action=" + Esc(a))), Sw.KomgaPagePageHashKnownDto, ct);

    /// <summary>The pages with an image (<c>GET page-hashes/{hash}</c>, admins)</summary>
    public Task<KomgaPage<StripWolf.Server.Contracts.StripWolf.PageHashMatchDto>> PageHashMatchesAsync(string hash, int size, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/page-hashes/{Esc(hash)}?size={size}", Sw.KomgaPagePageHashMatchDto, ct);

    /// <summary>Records the decision on an image (<c>PUT page-hashes</c>, admins): DELETE_AUTO skips it, IGNORE keeps it</summary>
    public Task SetPageHashAsync(string hash, long? size, string action) =>
        SendAsync(HttpMethod.Put, "api/stripwolf/v1/page-hashes", new StripWolf.Server.Contracts.StripWolf.PageHashCreationDto(hash, size, action), Sw.PageHashCreationDto);

    /// <summary>Forgets the decision on an image (<c>DELETE page-hashes/{hash}</c>, admins)</summary>
    public Task ForgetPageHashAsync(string hash) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/page-hashes/{Esc(hash)}");

    /// <summary>The download link of the cleanup list (<c>GET duplicates/cleanup</c>): <paramref name="format"/> csv or txt</summary>
    public static string DuplicateCleanupUrl(string format, string? libraryId) =>
        $"api/stripwolf/v1/duplicates/cleanup?format={format}" + (string.IsNullOrEmpty(libraryId) ? "" : "&library_id=" + Esc(libraryId));

    public Task<StripWolf.Server.Contracts.StripWolf.IgnoredSummaryDto> IgnoredSummaryAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/ignored/summary", Sw.IgnoredSummaryDto, ct);

    /// <summary>A one-time code that connects the StripWolf app to this account (QR code and short code)</summary>
    public Task<StripWolf.Server.Contracts.StripWolf.PairingDto> CreatePairingAsync(StripWolf.Server.Contracts.StripWolf.PairingRequestDto request, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/stripwolf/v1/pairing", request, Sw.PairingRequestDto, Sw.PairingDto, ct);

    /// <summary>Whether the app has used the code yet; null when the pairing is gone (replaced, cancelled, invalidated)</summary>
    public Task<StripWolf.Server.Contracts.StripWolf.PairingStatusDto?> PairingAsync(string id, CancellationToken ct = default) =>
        GetOrNullAsync($"api/stripwolf/v1/pairing/{Esc(id)}", Sw.PairingStatusDto, ct);

    /// <summary>Cancels an unused pairing code</summary>
    public Task CancelPairingAsync(string id, CancellationToken ct = default) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/pairing/{Esc(id)}", ct);

    /// <summary>What the server process uses: memory, processor, database and data folder (admins)</summary>
    public Task<StripWolf.Server.Contracts.StripWolf.ServerStatusDto> ServerStatusAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/server", Sw.ServerStatusDto, ct);

    /// <summary>"Free memory now" (admins): gives memory back like the idle trim, returns the status afterwards</summary>
    public async Task<StripWolf.Server.Contracts.StripWolf.ServerStatusDto> TrimServerMemoryAsync(CancellationToken ct = default)
    {
        using var response = await http.PostAsync("api/stripwolf/v1/server/trim", null, ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(Sw.ServerStatusDto, ct))!;
    }

    /// <summary>The server-wide settings with their values and origin (admins)</summary>
    public Task<StripWolf.Server.Contracts.StripWolf.ServerSettingsDto> ServerSettingsAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/settings", Sw.ServerSettingsDto, ct);

    /// <summary>Saves setting values and resets others to the container's (admins); all or nothing</summary>
    public Task<StripWolf.Server.Contracts.StripWolf.ServerSettingsDto> SaveServerSettingsAsync(StripWolf.Server.Contracts.StripWolf.ServerSettingsUpdateDto body, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Put, "api/stripwolf/v1/settings", body, Sw.ServerSettingsUpdateDto, Sw.ServerSettingsDto, ct);

    /// <summary>The conversion worker at a glance (admins)</summary>
    public Task<StripWolf.Server.Contracts.StripWolf.ConversionOverviewDto> ConversionsAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/conversions", Sw.ConversionOverviewDto, ct);

    /// <summary>Finished conversions, newest first (admins); <paramref name="before"/>: the previous page's nextBefore</summary>
    public Task<StripWolf.Server.Contracts.StripWolf.ConversionHistoryPageDto> ConversionHistoryAsync(long? before = null, CancellationToken ct = default) =>
        GetAsync(before is { } b ? $"api/stripwolf/v1/conversions/history?before={b.ToString(System.Globalization.CultureInfo.InvariantCulture)}" : "api/stripwolf/v1/conversions/history",
            Sw.ConversionHistoryPageDto, ct);

    /// <summary>The scan settings a library's scans use now, each from the library or the server (<c>GET libraries/{id}/scan-settings</c>)</summary>
    public Task<StripWolf.Server.Contracts.StripWolf.ScanSettingValuesDto> ScanSettingsAsync(string libraryId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/libraries/{Esc(libraryId)}/scan-settings", Sw.ScanSettingValuesDto, ct);

    /// <summary>The newest finished scans and scan test runs of a library (<c>GET libraries/{id}/scan-history</c>)</summary>
    public Task<List<StripWolf.Server.Contracts.StripWolf.ScanHistoryEntryDto>> ScanHistoryAsync(string libraryId, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/libraries/{Esc(libraryId)}/scan-history", Sw.ListScanHistoryEntryDto, ct);

    /// <summary>The latest scan test of a library, null when none ran since the server started</summary>
    public async Task<StripWolf.Server.Contracts.StripWolf.ScanTestDto?> ScanTestAsync(string libraryId, CancellationToken ct = default)
    {
        using var response = await http.GetAsync($"api/stripwolf/v1/libraries/{Esc(libraryId)}/scan-test", HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound)
        {
            return null;
        }
        await EnsureSuccessAsync(response, ct);
        return await response.Content.ReadFromJsonAsync(Sw.ScanTestDto, ct);
    }

    /// <summary>Queues a scan test of a library with <paramref name="sampleSize"/> books per run</summary>
    public Task<StripWolf.Server.Contracts.StripWolf.ScanTestDto> StartScanTestAsync(string libraryId, int sampleSize, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/libraries/{Esc(libraryId)}/scan-test", new StripWolf.Server.Contracts.StripWolf.ScanTestRequestDto(sampleSize),
            Sw.ScanTestRequestDto, Sw.ScanTestDto, ct);

    /// <summary>Cancels a library's queued or running scan test</summary>
    public Task CancelScanTestAsync(string libraryId, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/libraries/{Esc(libraryId)}/scan-test", ct);

    /// <summary>Totals per visible library: series, books, pages, size, the caller's reading (<c>GET libraries/stats</c>)</summary>
    public Task<List<StripWolf.Server.Contracts.StripWolf.LibraryStatsDto>> LibraryStatsAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/libraries/stats", Sw.ListLibraryStatsDto, ct);

    /// <summary>Progress of library scans and analyses, and the task and conversion queues (admins); with <paramref name="libraries"/> each library's conversion and ignored-file counts</summary>
    public Task<StripWolf.Server.Contracts.StripWolf.TasksProgressDto> TasksProgressAsync(bool libraries = false, CancellationToken ct = default) =>
        GetAsync(libraries ? "api/stripwolf/v1/tasks/progress?libraries=true" : "api/stripwolf/v1/tasks/progress", Sw.TasksProgressDto, ct);

    /// <summary>Pauses the scans, imports and conversions (admins) until <see cref="ResumeBackgroundAsync"/></summary>
    public async Task PauseBackgroundAsync(CancellationToken ct = default)
    {
        using var response = await http.PostAsync("api/stripwolf/v1/tasks/pause", null, ct);
        await EnsureSuccessAsync(response, ct);
    }

    /// <summary>Lets the paused scans, imports and conversions go on (admins)</summary>
    public async Task ResumeBackgroundAsync(CancellationToken ct = default)
    {
        using var response = await http.PostAsync("api/stripwolf/v1/tasks/resume", null, ct);
        await EnsureSuccessAsync(response, ct);
    }

    /// <summary>"Convert now" / "Retry" (admins): puts the book at the front of the conversion queue</summary>
    public async Task<StripWolf.Server.Contracts.StripWolf.ConversionStatusDto> ConvertNowAsync(string bookId, CancellationToken ct = default)
    {
        using var response = await http.PostAsync($"api/stripwolf/v1/conversions/{Esc(bookId)}", null, ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(Sw.ConversionStatusDto, ct))!;
    }

    // ----- syncing from other servers (admins) -----

    public Task<List<StripWolf.Server.Contracts.StripWolf.SyncRemoteDto>> SyncRemotesAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/remotes", Sw.ListSyncRemoteDto, ct);

    public Task<StripWolf.Server.Contracts.StripWolf.SyncRemoteDto?> SyncRemoteAsync(string id, CancellationToken ct = default) =>
        GetOrNullAsync($"api/stripwolf/v1/remotes/{Esc(id)}", Sw.SyncRemoteDto, ct);

    public Task<StripWolf.Server.Contracts.StripWolf.SyncRemoteDto> CreateSyncRemoteAsync(StripWolf.Server.Contracts.StripWolf.SyncRemoteRequestDto body) =>
        SendAsync(HttpMethod.Post, "api/stripwolf/v1/remotes", body, Sw.SyncRemoteRequestDto, Sw.SyncRemoteDto);

    public Task<StripWolf.Server.Contracts.StripWolf.SyncRemoteDto> UpdateSyncRemoteAsync(string id, StripWolf.Server.Contracts.StripWolf.SyncRemoteRequestDto body) =>
        SendAsync(HttpMethod.Patch, $"api/stripwolf/v1/remotes/{Esc(id)}", body, Sw.SyncRemoteRequestDto, Sw.SyncRemoteDto);

    public Task DeleteSyncRemoteAsync(string id) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/remotes/{Esc(id)}");

    public Task<StripWolf.Server.Contracts.StripWolf.SyncRemoteTestResultDto> TestSyncRemoteAsync(StripWolf.Server.Contracts.StripWolf.SyncRemoteTestDto body, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "api/stripwolf/v1/remotes/test", body, Sw.SyncRemoteTestDto, Sw.SyncRemoteTestResultDto, ct);

    public Task<List<StripWolf.Server.Contracts.StripWolf.RemoteLibraryDto>> SyncRemoteLibrariesAsync(string id, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/remotes/{Esc(id)}/libraries", Sw.ListRemoteLibraryDto, ct);

    public Task<StripWolf.Server.Contracts.StripWolf.RemoteSeriesPageDto> SyncRemoteSeriesAsync(string id, string? search, string? cursor, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/remotes/{Esc(id)}/series?search={Esc(search ?? "")}" + (cursor is null ? "" : "&cursor=" + Esc(cursor)), Sw.RemoteSeriesPageDto, ct);

    public Task<List<StripWolf.Server.Contracts.StripWolf.SyncExclusionDto>> SyncExclusionsAsync(string id, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/remotes/{Esc(id)}/exclusions", Sw.ListSyncExclusionDto, ct);

    public Task<List<StripWolf.Server.Contracts.StripWolf.SyncExclusionDto>> ExcludeSyncSeriesAsync(string id, IReadOnlyList<StripWolf.Server.Contracts.StripWolf.SyncExclusionDto> series) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/remotes/{Esc(id)}/exclusions", new StripWolf.Server.Contracts.StripWolf.SyncExclusionsRequestDto(series),
            Sw.SyncExclusionsRequestDto, Sw.ListSyncExclusionDto);

    public Task<List<StripWolf.Server.Contracts.StripWolf.SyncExclusionDto>> IncludeSyncSeriesAsync(string id, IReadOnlyList<StripWolf.Server.Contracts.StripWolf.SyncExclusionDto> series) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/remotes/{Esc(id)}/exclusions/delete", new StripWolf.Server.Contracts.StripWolf.SyncExclusionsRequestDto(series),
            Sw.SyncExclusionsRequestDto, Sw.ListSyncExclusionDto);

    public Task<List<StripWolf.Server.Contracts.StripWolf.SyncReviewDto>> SyncReviewAsync(string id, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/remotes/{Esc(id)}/review", Sw.ListSyncReviewDto, ct);

    public Task<List<StripWolf.Server.Contracts.StripWolf.SyncReviewDto>> DecideSyncReviewAsync(string id, IReadOnlyList<StripWolf.Server.Contracts.StripWolf.SyncReviewDecisionDto> decisions) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/remotes/{Esc(id)}/review", new StripWolf.Server.Contracts.StripWolf.SyncReviewRequestDto(decisions),
            Sw.SyncReviewRequestDto, Sw.ListSyncReviewDto);

    public Task<List<StripWolf.Server.Contracts.StripWolf.SyncPlacementDto>> SyncPlacementsAsync(string id, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/remotes/{Esc(id)}/placements", Sw.ListSyncPlacementDto, ct);

    public Task<List<StripWolf.Server.Contracts.StripWolf.SyncPlacementDto>> ForgetSyncPlacementsAsync(string id, IReadOnlyList<string> seriesIds) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/remotes/{Esc(id)}/placements/delete", new StripWolf.Server.Contracts.StripWolf.SyncSeriesIdsDto(seriesIds),
            Sw.SyncSeriesIdsDto, Sw.ListSyncPlacementDto);

    public Task<StripWolf.Server.Contracts.StripWolf.SyncRunDto> StartSyncAsync(string id, bool dryRun) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/remotes/{Esc(id)}/run", new StripWolf.Server.Contracts.StripWolf.SyncRunRequestDto(dryRun),
            Sw.SyncRunRequestDto, Sw.SyncRunDto);

    public Task CancelSyncAsync(string id) => SendAsync(HttpMethod.Post, $"api/stripwolf/v1/remotes/{Esc(id)}/cancel");

    public Task<StripWolf.Server.Contracts.StripWolf.SyncRunPageDto> SyncRunsAsync(string? remoteId, long? before, CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/remotes/runs?size=20" + (remoteId is null ? "" : "&remoteId=" + Esc(remoteId))
            + (before is { } b ? "&before=" + b.ToString(System.Globalization.CultureInfo.InvariantCulture) : ""), Sw.SyncRunPageDto, ct);

    public Task<StripWolf.Server.Contracts.StripWolf.SyncRunDetailDto?> SyncRunAsync(long id, CancellationToken ct = default) =>
        GetOrNullAsync($"api/stripwolf/v1/remotes/runs/{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}", Sw.SyncRunDetailDto, ct);

    public Task<StripWolf.Server.Contracts.StripWolf.SyncSettingsDto> SyncSettingsAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/remotes/settings", Sw.SyncSettingsDto, ct);

    public Task<StripWolf.Server.Contracts.StripWolf.SyncSettingsDto> SaveSyncSettingsAsync(StripWolf.Server.Contracts.StripWolf.SyncSettingsDto body) =>
        SendAsync(HttpMethod.Put, "api/stripwolf/v1/remotes/settings", body, Sw.SyncSettingsDto, Sw.SyncSettingsDto);

    // ----- import folders (docs/imports.md) -----

    public Task<List<StripWolf.Server.Contracts.StripWolf.ImportFolderDto>> ImportFoldersAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/imports/folders", Sw.ListImportFolderDto, ct);

    public Task<StripWolf.Server.Contracts.StripWolf.ImportFolderDto> SaveImportFolderAsync(string libraryId, StripWolf.Server.Contracts.StripWolf.ImportFolderRequestDto body) =>
        SendAsync(HttpMethod.Put, $"api/stripwolf/v1/imports/folders/{Esc(libraryId)}", body, Sw.ImportFolderRequestDto, Sw.ImportFolderDto);

    public Task DeleteImportFolderAsync(string libraryId) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/imports/folders/{Esc(libraryId)}");

    /// <summary>The files of the import folders (<paramref name="states"/> comma separated, all when null)</summary>
    public Task<List<StripWolf.Server.Contracts.StripWolf.ImportItemDto>> ImportItemsAsync(string? libraryId, string? states, CancellationToken ct = default) =>
        GetAsync($"api/stripwolf/v1/imports?size=500&libraryId={Esc(libraryId ?? "")}&state={Esc(states ?? "")}", Sw.ListImportItemDto, ct);

    public Task<StripWolf.Server.Contracts.StripWolf.ImportItemDto> PlaceImportAsync(long id, StripWolf.Server.Contracts.StripWolf.ImportPlaceDto body) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/imports/{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}/place", body, Sw.ImportPlaceDto, Sw.ImportItemDto);

    /// <summary>discard, check-again or undo</summary>
    public Task ImportActionAsync(long id, string action) =>
        SendAsync(HttpMethod.Post, $"api/stripwolf/v1/imports/{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}/{action}");

    public Task CheckImportsNowAsync() => SendAsync(HttpMethod.Post, "api/stripwolf/v1/imports/check-now");

    public Task<StripWolf.Server.Contracts.StripWolf.ImportOriginalsDeletedDto> DeleteImportOriginalsAsync(string? libraryId) =>
        PostJsonTextAsync($"api/stripwolf/v1/imports/originals/delete?libraryId={Esc(libraryId ?? "")}", "{}", Sw.ImportOriginalsDeletedDto);

    /// <summary>The URL of the first page of an imported file (a small JPEG)</summary>
    public static string ImportCoverUrl(long id, DateTime changed) =>
        $"api/stripwolf/v1/imports/{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}/cover?v={changed.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>"Treat as a comic anyway"</summary>
    public Task IncludeFileAsync(string bookId) => SendAsync(HttpMethod.Post, $"api/stripwolf/v1/ignored/{Esc(bookId)}/include");

    /// <summary>Removes the admin's decision for the file (back to automatic)</summary>
    public Task ResetFileAsync(string bookId) => SendAsync(HttpMethod.Delete, $"api/stripwolf/v1/ignored/{Esc(bookId)}/include");

    /// <summary>Puts a book on the ignored files list</summary>
    /// <summary>Fills the book's empty details from the online catalogues by its ISBN now (admins)</summary>
    public async Task<StripWolf.Server.Contracts.StripWolf.IsbnLookupResultDto> LookupIsbnAsync(string bookId, CancellationToken ct = default)
    {
        using var response = await http.PostAsync($"api/stripwolf/v1/books/{Esc(bookId)}/isbn-lookup", null, ct);
        await EnsureSuccessAsync(response, ct);
        return (await response.Content.ReadFromJsonAsync(Sw.IsbnLookupResultDto, ct))!;
    }

    /// <summary>The book's last ISBN lookup with the catalogue of each filled field (admins), or null when never looked up</summary>
    public async Task<StripWolf.Server.Contracts.StripWolf.BookIsbnLookupDto?> BookIsbnLookupAsync(string bookId, CancellationToken ct = default)
    {
        using var response = await http.GetAsync($"api/stripwolf/v1/books/{Esc(bookId)}/isbn-lookup", ct);
        if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound)
        {
            return null;
        }
        await EnsureSuccessAsync(response, ct);
        return await response.Content.ReadFromJsonAsync(Sw.BookIsbnLookupDto, ct);
    }

    /// <summary>How each online catalogue of the ISBN lookup has answered since the server started (admins)</summary>
    public Task<List<StripWolf.Server.Contracts.StripWolf.IsbnCatalogueDto>> IsbnCataloguesAsync(CancellationToken ct = default) =>
        GetAsync("api/stripwolf/v1/isbn-lookup/catalogues", Sw.ListIsbnCatalogueDto, ct);

    /// <summary>Queues a new analysis of one book (admins), e.g. after its file was repaired with the same size and date</summary>
    public Task AnalyzeBookAsync(string bookId) => SendAsync(HttpMethod.Post, $"api/stripwolf/v1/books/{Esc(bookId)}/analyze");

    public Task IgnoreBookAsync(string bookId) => SendAsync(HttpMethod.Post, $"api/stripwolf/v1/books/{Esc(bookId)}/ignore");

    /// <summary>The default download of a book: the CBZ the server stored for it, else its own file (admins also reach ignored files)</summary>
    public static string FileUrl(string bookId) => $"api/stripwolf/v1/books/{Esc(bookId)}/file";

    public static string Esc(string value) => Uri.EscapeDataString(value);

    /// <summary>"metadata.titleSort,asc" (one Komga sort parameter)</summary>
    // several sorts are separated by ';' ("series,asc;metadata.numberSort,asc")
    private static string SortQuery(string? sort) => string.IsNullOrEmpty(sort)
        ? ""
        : string.Concat(sort.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(s => "&sort=" + Uri.EscapeDataString(s).Replace("%2C", ",")));
}
