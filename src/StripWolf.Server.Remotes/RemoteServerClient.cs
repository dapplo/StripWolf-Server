using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using StripWolf.Server.Application;

namespace StripWolf.Server.Remotes;

/// <summary>The HTTP connection to remote servers (replaceable in tests)</summary>
public sealed class RemoteTransport(HttpMessageHandler handler) : IDisposable
{
    /// <summary>
    /// The real network: pooled connections renewed every few minutes, the system proxy, no redirects (the API key travels in a
    /// header that a redirect to another host would carry along; a remote that redirects is reported with the address it wants)
    /// </summary>
    public RemoteTransport() : this(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Brotli,
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(15),
    })
    {
    }

    public HttpClient Http { get; } = new(handler) { Timeout = Timeout.InfiniteTimeSpan };

    public void Dispose() => Http.Dispose();
}

/// <summary>
/// Reads remote servers for a sync (docs/remote-sync.md): Komga through its REST API (<c>/api/v1</c>, the key's user needs
/// FILE_DOWNLOAD for the files), StripWolf Servers through their sync source API (<c>/api/stripwolf/v1/sync-source</c>, the key's
/// user needs SERVER_SYNC). The API key goes in <c>X-API-Key</c> (both accept it). Answers are bounded (<see cref="MaxAnswerBytes"/>);
/// a request that gets no headers within <see cref="RequestTimeout"/>, or a download that stalls for <see cref="StallTimeout"/>, fails.
/// </summary>
public sealed class RemoteServerClient(RemoteTransport transport) : IRemoteServers
{
    /// <summary>Larger JSON answers are refused (a page of 500 books is about 1 MiB in Komga's format)</summary>
    public const int MaxAnswerBytes = 32 * 1024 * 1024;

    public const int KomgaBookPageSize = 500;
    public const int KomgaSeriesPageSize = 100;
    public const int SourceBookPageSize = 1000;
    public const int SourceSeriesPageSize = 100;
    public const int KomgaLabelPageSize = 500;
    public const int SourceLabelPageSize = 500;

    /// <summary>
    /// Pages read of one library's list before the run gives up: a remote that never ends its list (a bug, or on purpose) must not
    /// keep a run going forever or fill the memory. 2 000 pages are 1 000 000 books of a Komga, 2 000 000 of a StripWolf Server.
    /// </summary>
    public const int MaxPagesPerList = 2000;

    /// <summary>Longest id, and longest title or name, taken from a remote; an entry with a longer id is left out, longer texts are cut</summary>
    public const int MaxIdLength = 64;
    public const int MaxTextLength = 500;

    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan StallTimeout = TimeSpan.FromMinutes(2);

    private static readonly string UserAgent = $"StripWolf-Server/{ServerVersion.Current} (sync)";

    private const string SourcePath = "/api/stripwolf/v1/sync-source";

    public async Task<bool> IsStripWolfAsync(RemoteEndpoint remote, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await SendAsync(remote, HttpMethod.Get, "/api/stripwolf/v1/capabilities", null, null, cancellationToken);
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType != "application/json")
            {
                return false;
            }
            var capabilities = await ReadJsonAsync(response, RemoteJsonContext.Default.KomgaCapabilities, cancellationToken);
            return string.Equals(capabilities.Server, "StripWolf", StringComparison.Ordinal);
        }
        catch (RemoteException exception) when (exception.Code is RemoteErrors.BadAnswer or RemoteErrors.Http)
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<RemoteLibrary>> LibrariesAsync(RemoteEndpoint remote, CancellationToken cancellationToken)
    {
        if (remote.Kind == RemoteKinds.StripWolf)
        {
            var overview = await GetJsonAsync(remote, SourcePath, RemoteJsonContext.Default.SourceOverview, cancellationToken, notStripWolfOn404: true);
            return overview.Libraries.Select(library => new RemoteLibrary(library.Id, library.Name)).ToList();
        }
        var libraries = await GetJsonAsync(remote, "/api/v1/libraries", RemoteJsonContext.Default.ListKomgaLibrary, cancellationToken);
        return libraries.Select(library => new RemoteLibrary(library.Id, library.Name)).ToList();
    }

    public async Task<RemoteSeriesPage> SeriesAsync(RemoteEndpoint remote, string? libraryId, string? search, string? cursor, CancellationToken cancellationToken)
    {
        if (remote.Kind == RemoteKinds.StripWolf)
        {
            var path = $"{SourcePath}/series?size={SourceSeriesPageSize}"
                + (string.IsNullOrEmpty(libraryId) ? "" : "&libraryId=" + Uri.EscapeDataString(libraryId))
                + (string.IsNullOrWhiteSpace(search) ? "" : "&search=" + Uri.EscapeDataString(search.Trim()))
                + (string.IsNullOrEmpty(cursor) ? "" : "&after=" + Uri.EscapeDataString(cursor));
            var page = await GetJsonAsync(remote, path, RemoteJsonContext.Default.SourcePageSourceSeries, cancellationToken, notStripWolfOn404: true);
            return new RemoteSeriesPage(page.Content.Select(series => new RemoteSeries(series.Id, series.LibraryId, Cut(series.Title), series.Books)).ToList(), page.Next);
        }
        var number = int.TryParse(cursor, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
        var body = new KomgaSearch(string.IsNullOrEmpty(libraryId) ? null : new KomgaCondition(new KomgaIs("is", libraryId)),
            string.IsNullOrWhiteSpace(search) ? null : search.Trim());
        var komga = await PostJsonAsync(remote, $"/api/v1/series/list?page={number}&size={KomgaSeriesPageSize}&sort=metadata.titleSort,asc", body,
            RemoteJsonContext.Default.KomgaSearch, RemoteJsonContext.Default.KomgaPageKomgaSeries, cancellationToken);
        return new RemoteSeriesPage(
            komga.Content.Select(series => new RemoteSeries(series.Id, series.LibraryId, Cut(series.Metadata?.Title is { Length: > 0 } title ? title : series.Name), series.BooksCount)).ToList(),
            komga.Last || komga.Content.Count == 0 ? null : (number + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    public async Task<Dictionary<string, IReadOnlyList<string>>> SeriesLabelsAsync(RemoteEndpoint remote, IReadOnlyCollection<string> libraryIds, CancellationToken cancellationToken)
    {
        var labels = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        void Add(string seriesId, List<string>? values)
        {
            var list = (values ?? []).Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => Cut(value.Trim().ToLowerInvariant())).Distinct(StringComparer.Ordinal).Take(200).ToList();
            if (list.Count > 0 && IsId(seriesId))
            {
                labels[seriesId] = list;
            }
        }
        foreach (var libraryId in libraryIds)
        {
            if (remote.Kind == RemoteKinds.StripWolf)
            {
                string? after = null;
                var pages = 0;
                do
                {
                    CheckPages(++pages);
                    var path = $"{SourcePath}/series?size={SourceLabelPageSize}&libraryId={Uri.EscapeDataString(libraryId)}" + (after is null ? "" : "&after=" + Uri.EscapeDataString(after));
                    var page = await GetJsonAsync(remote, path, RemoteJsonContext.Default.SourcePageSourceSeries, cancellationToken, notStripWolfOn404: true);
                    foreach (var series in page.Content)
                    {
                        Add(series.Id, series.Labels);
                    }
                    after = page.Content.Count == 0 ? null : page.Next;
                }
                while (after is not null);
                continue;
            }
            for (var number = 0; ; number++)
            {
                CheckPages(number + 1);
                var body = new KomgaSearch(new KomgaCondition(new KomgaIs("is", libraryId)), null);
                var page = await PostJsonAsync(remote, $"/api/v1/series/list?page={number}&size={KomgaLabelPageSize}&sort=createdDate,asc&sort=id,asc", body,
                    RemoteJsonContext.Default.KomgaSearch, RemoteJsonContext.Default.KomgaPageKomgaSeries, cancellationToken);
                foreach (var series in page.Content)
                {
                    Add(series.Id, series.Metadata?.SharingLabels);
                }
                if (page.Last || page.Content.Count == 0)
                {
                    break;
                }
            }
        }
        return labels;
    }

    public async IAsyncEnumerable<RemoteBook> BooksAsync(RemoteEndpoint remote, IReadOnlyCollection<string> libraryIds, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var libraryId in libraryIds)
        {
            if (remote.Kind == RemoteKinds.StripWolf)
            {
                string? after = null;
                var pages = 0;
                do
                {
                    CheckPages(++pages);
                    var path = $"{SourcePath}/books?size={SourceBookPageSize}&libraryId={Uri.EscapeDataString(libraryId)}"
                        + (after is null ? "" : "&after=" + Uri.EscapeDataString(after));
                    var page = await GetJsonAsync(remote, path, RemoteJsonContext.Default.SourcePageSourceBook, cancellationToken, notStripWolfOn404: true);
                    foreach (var book in page.Content)
                    {
                        if (!IsId(book.Id) || !IsId(book.SeriesId))
                        {
                            continue;
                        }
                        yield return new RemoteBook(book.Id, book.SeriesId, book.LibraryId, Cut(book.SeriesTitle), book.Oneshot || book.Folder is null ? null : Cut(book.Folder),
                            Cut(book.FileName), book.Size, Hash(book.Hash), Isbn(book.Isbn), book.Oneshot, KnownHashes: Hashes(book.KnownHashes));
                    }
                    after = page.Content.Count == 0 ? null : page.Next;
                }
                while (after is not null);
                continue;
            }
            for (var number = 0; ; number++)
            {
                CheckPages(number + 1);
                var body = new KomgaSearch(new KomgaCondition(new KomgaIs("is", libraryId)), null);
                // createdDate keeps the pages stable while the remote adds books (new ones come last); id breaks ties
                var page = await PostJsonAsync(remote, $"/api/v1/books/list?page={number}&size={KomgaBookPageSize}&sort=createdDate,asc&sort=id,asc", body,
                    RemoteJsonContext.Default.KomgaSearch, RemoteJsonContext.Default.KomgaPageKomgaBook, cancellationToken);
                foreach (var book in page.Content)
                {
                    if (book.Deleted || book.LibraryId != libraryId || !IsId(book.Id) || !IsId(book.SeriesId))
                    {
                        continue;
                    }
                    var url = book.Url ?? "";
                    var fileName = FileName(url) is { Length: > 0 } name ? name : book.Name;
                    // Komga shows admins the full path: its series folder name is then known; others see the file name only
                    var folder = book.Oneshot ? null : FolderOf(url);
                    yield return new RemoteBook(book.Id, book.SeriesId, book.LibraryId, Cut(book.SeriesTitle ?? ""), folder is null ? null : Cut(folder), Cut(fileName), book.SizeBytes,
                        Hash(book.FileHash), Isbn(book.Metadata?.Isbn), book.Oneshot);
                }
                if (page.Last || page.Content.Count == 0)
                {
                    break;
                }
            }
        }
    }

    public async Task<IReadOnlyList<RemoteBook>> SeriesBooksAsync(RemoteEndpoint remote, string seriesId, CancellationToken cancellationToken)
    {
        if (!IsId(seriesId))
        {
            throw new RemoteException(RemoteErrors.NotFound, "Not a remote series id");
        }
        var list = new List<RemoteBook>();
        if (remote.Kind == RemoteKinds.StripWolf)
        {
            string? after = null;
            var pages = 0;
            do
            {
                CheckPages(++pages);
                var path = $"{SourcePath}/books?size={SourceBookPageSize}&seriesId={Uri.EscapeDataString(seriesId)}" + (after is null ? "" : "&after=" + Uri.EscapeDataString(after));
                var page = await GetJsonAsync(remote, path, RemoteJsonContext.Default.SourcePageSourceBook, cancellationToken, notStripWolfOn404: true);
                foreach (var book in page.Content)
                {
                    // an older StripWolf Server ignores seriesId and lists every book: only this series' count
                    if (IsId(book.Id) && book.SeriesId == seriesId)
                    {
                        list.Add(new RemoteBook(book.Id, book.SeriesId, book.LibraryId, Cut(book.SeriesTitle), book.Oneshot || book.Folder is null ? null : Cut(book.Folder),
                            Cut(book.FileName), book.Size, Hash(book.Hash), Isbn(book.Isbn), book.Oneshot, KnownHashes: Hashes(book.KnownHashes)));
                    }
                }
                after = page.Content.Count == 0 ? null : page.Next;
            }
            while (after is not null);
            return list.OrderBy(book => book.FileName, StringComparer.OrdinalIgnoreCase).ToList();
        }
        for (var number = 0; ; number++)
        {
            CheckPages(number + 1);
            var page = await GetJsonAsync(remote, $"/api/v1/series/{Uri.EscapeDataString(seriesId)}/books?page={number}&size={KomgaBookPageSize}&deleted=false&sort=metadata.numberSort,asc",
                RemoteJsonContext.Default.KomgaPageKomgaBook, cancellationToken);
            foreach (var book in page.Content)
            {
                if (book.Deleted || !IsId(book.Id) || book.SeriesId != seriesId)
                {
                    continue;
                }
                var url = book.Url ?? "";
                var fileName = FileName(url) is { Length: > 0 } name ? name : book.Name;
                var folder = book.Oneshot ? null : FolderOf(url);
                list.Add(new RemoteBook(book.Id, book.SeriesId, book.LibraryId, Cut(book.SeriesTitle ?? ""), folder is null ? null : Cut(folder), Cut(fileName), book.SizeBytes,
                    Hash(book.FileHash), Isbn(book.Metadata?.Isbn), book.Oneshot, Cut(book.Metadata?.Title), book.Metadata?.Number is { Length: > 0 and <= 20 } bookNumber ? bookNumber : null));
            }
            if (page.Last || page.Content.Count == 0)
            {
                return list;
            }
        }
    }

    public async Task<RemoteImage?> ThumbnailAsync(RemoteEndpoint remote, bool series, string id, CancellationToken cancellationToken)
    {
        if (!IsId(id))
        {
            return null;
        }
        var kind = series ? "series" : "books";
        var path = remote.Kind == RemoteKinds.StripWolf
            ? $"{SourcePath}/{kind}/{Uri.EscapeDataString(id)}/thumbnail"
            : $"/api/v1/{kind}/{Uri.EscapeDataString(id)}/thumbnail";
        using var response = await SendAsync(remote, HttpMethod.Get, path, null, null, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            // no cover, or an older StripWolf Server without covers in its sync source API
            return null;
        }
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw Failure(response, false);
        }
        var type = response.Content.Headers.ContentType?.MediaType;
        if (type is null || !type.StartsWith("image/", StringComparison.OrdinalIgnoreCase) || type.Contains("svg", StringComparison.OrdinalIgnoreCase)
            || response.Content.Headers.ContentLength > RemoteImage.MaxBytes)
        {
            return null;
        }
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var bounded = new BoundedStream(stream, RemoteImage.MaxBytes);
            using var buffer = new MemoryStream();
            await bounded.CopyToAsync(buffer, cancellationToken);
            return new RemoteImage(buffer.ToArray(), type.ToLowerInvariant());
        }
        catch (RemoteException)
        {
            // larger than allowed
            return null;
        }
        catch (IOException exception)
        {
            throw new RemoteException(RemoteErrors.Unreachable, "The remote's answer broke off: " + exception.Message, exception);
        }
    }

    public async Task<RemoteDownload> OpenFileAsync(RemoteEndpoint remote, string bookId, long offset, CancellationToken cancellationToken)
    {
        var path = remote.Kind == RemoteKinds.StripWolf
            ? $"{SourcePath}/books/{Uri.EscapeDataString(bookId)}/file"
            : $"/api/v1/books/{Uri.EscapeDataString(bookId)}/file";
        var response = await SendAsync(remote, HttpMethod.Get, path, null, offset > 0 ? new RangeHeaderValue(offset, null) : null, cancellationToken);
        try
        {
            if (response.StatusCode is not HttpStatusCode.OK and not HttpStatusCode.PartialContent)
            {
                throw Failure(response, remote.Kind == RemoteKinds.StripWolf);
            }
            var start = response.StatusCode == HttpStatusCode.PartialContent && response.Content.Headers.ContentRange?.From is { } from ? from : 0;
            var content = await response.Content.ReadAsStreamAsync(cancellationToken);
            return new RemoteDownload(new StallStream(content, StallTimeout), start, response.Content.Headers.ContentLength, response);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private static void CheckPages(int page)
    {
        if (page > MaxPagesPerList)
        {
            throw new RemoteException(RemoteErrors.BadAnswer, $"The remote's list does not end after {MaxPagesPerList} pages");
        }
    }

    private static bool IsId(string? id) => id is { Length: > 0 and <= MaxIdLength };

    private static string Cut(string? text) => text is null ? "" : text.Length <= MaxTextLength ? text : text[..MaxTextLength];

    /// <summary>Only digits and X count as an ISBN (it is compared with local ISBNs); anything else is no ISBN</summary>
    private static string Isbn(string? isbn) => isbn is { Length: > 0 and <= 17 } && isbn.All(c => char.IsAsciiDigit(c) || c is 'X' or 'x' or '-') ? isbn : "";

    /// <summary>The valid ones of a remote's list, at most 200: what another server sends is untrusted</summary>
    private static List<string> Hashes(List<string>? hashes) => (hashes ?? []).Take(200).Select(Hash).Where(hash => hash.Length > 0).Distinct(StringComparer.Ordinal).ToList();

    private static string Hash(string? hash) => hash is { Length: 32 } && hash.All(char.IsAsciiHexDigit) ? hash.ToLowerInvariant() : "";

    private static string FileName(string url)
    {
        var slash = Math.Max(url.LastIndexOf('/'), url.LastIndexOf('\\'));
        return url[(slash + 1)..];
    }

    private static string? FolderOf(string url)
    {
        var slash = Math.Max(url.LastIndexOf('/'), url.LastIndexOf('\\'));
        if (slash <= 0)
        {
            return null;
        }
        var parent = url[..slash];
        var name = FileName(parent);
        return name.Length > 0 ? name : null;
    }

    private async Task<T> GetJsonAsync<T>(RemoteEndpoint remote, string path, JsonTypeInfo<T> type, CancellationToken cancellationToken, bool notStripWolfOn404 = false)
    {
        using var response = await SendAsync(remote, HttpMethod.Get, path, null, null, cancellationToken);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw Failure(response, notStripWolfOn404);
        }
        return await ReadJsonAsync(response, type, cancellationToken);
    }

    private async Task<TAnswer> PostJsonAsync<TBody, TAnswer>(RemoteEndpoint remote, string path, TBody body, JsonTypeInfo<TBody> bodyType, JsonTypeInfo<TAnswer> type,
        CancellationToken cancellationToken)
    {
        using var content = new StringContent(JsonSerializer.Serialize(body, bodyType), Encoding.UTF8, "application/json");
        using var response = await SendAsync(remote, HttpMethod.Post, path, content, null, cancellationToken);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw Failure(response, false);
        }
        return await ReadJsonAsync(response, type, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendAsync(RemoteEndpoint remote, HttpMethod method, string path, HttpContent? content, RangeHeaderValue? range,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, remote.Url.TrimEnd('/') + path) { Content = content };
        request.Headers.TryAddWithoutValidation("X-API-Key", remote.ApiKey);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.Accept.ParseAdd(path.EndsWith("/file", StringComparison.Ordinal) ? "*/*" : path.EndsWith("/thumbnail", StringComparison.Ordinal) ? "image/*" : "application/json");
        request.Headers.Range = range;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);
        HttpResponseMessage response;
        try
        {
            response = await transport.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new RemoteException(RemoteErrors.Unreachable, $"{remote.Url} did not answer within {RequestTimeout.TotalSeconds:0} seconds");
        }
        catch (HttpRequestException exception)
        {
            throw new RemoteException(RemoteErrors.Unreachable, $"{remote.Url} cannot be reached: {exception.Message}", exception);
        }
        if ((int)response.StatusCode is >= 300 and < 400)
        {
            var location = response.Headers.Location?.ToString() ?? "another address";
            response.Dispose();
            throw new RemoteException(RemoteErrors.Unreachable, $"{remote.Url} redirects to {location}: enter that address instead");
        }
        return response;
    }

    private static RemoteException Failure(HttpResponseMessage response, bool notStripWolfOn404) => response.StatusCode switch
    {
        HttpStatusCode.Unauthorized => new RemoteException(RemoteErrors.Unauthorized, "The remote refused the API key"),
        HttpStatusCode.Forbidden => new RemoteException(RemoteErrors.Forbidden, "The remote user of this API key lacks the permission (Komga: FILE_DOWNLOAD; StripWolf: Sync to other servers)"),
        HttpStatusCode.NotFound when notStripWolfOn404 => new RemoteException(RemoteErrors.NotStripWolf, "The remote has no StripWolf sync API: is it a StripWolf Server (and new enough)?"),
        HttpStatusCode.NotFound => new RemoteException(RemoteErrors.NotFound, "Not found on the remote (deleted, or no longer shared)"),
        _ => new RemoteException(RemoteErrors.Http, $"The remote answered {(int)response.StatusCode} {response.ReasonPhrase}"),
    };

    private static async Task<T> ReadJsonAsync<T>(HttpResponseMessage response, JsonTypeInfo<T> type, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength > MaxAnswerBytes)
        {
            throw new RemoteException(RemoteErrors.BadAnswer, "The remote's answer is too large");
        }
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var bounded = new BoundedStream(stream, MaxAnswerBytes);
            return await JsonSerializer.DeserializeAsync(bounded, type, cancellationToken)
                ?? throw new RemoteException(RemoteErrors.BadAnswer, "The remote answered nothing");
        }
        catch (JsonException exception)
        {
            throw new RemoteException(RemoteErrors.BadAnswer, "The remote's answer cannot be read: " + exception.Message, exception);
        }
        catch (IOException exception)
        {
            throw new RemoteException(RemoteErrors.Unreachable, "The remote's answer broke off: " + exception.Message, exception);
        }
    }
}

/// <summary>A read-only stream that fails after <paramref name="limit"/> bytes</summary>
internal sealed class BoundedStream(Stream inner, long limit) : Stream
{
    private long _read;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => _read; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        Count(await inner.ReadAsync(buffer, cancellationToken));

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    private int Count(int read)
    {
        _read += read;
        if (_read > limit)
        {
            throw new RemoteException(RemoteErrors.BadAnswer, "The remote's answer is too large");
        }
        return read;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>A read-only stream whose reads fail with an <see cref="IOException"/> when no byte arrives for <paramref name="stall"/></summary>
internal sealed class StallStream(Stream inner, TimeSpan stall) : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(stall);
        try
        {
            return await inner.ReadAsync(buffer, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException($"The download stalled for {stall.TotalSeconds:0} seconds");
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }
        base.Dispose(disposing);
    }
}
