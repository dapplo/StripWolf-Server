namespace StripWolf.Server.Application.RemoteSync;

/// <summary>How to reach a remote: its kind, address and API key</summary>
public sealed record RemoteEndpoint(string Kind, string Url, string ApiKey)
{
    /// <summary>Never prints the key</summary>
    public override string ToString() => $"{Kind} {Url}";
}

/// <summary>Why talking to a remote failed (<see cref="RemoteException.Code"/>)</summary>
public static class RemoteErrors
{
    /// <summary>No answer: wrong address, the remote is down, or the network failed</summary>
    public const string Unreachable = "UNREACHABLE";

    /// <summary>401: the API key is wrong or revoked</summary>
    public const string Unauthorized = "UNAUTHORIZED";

    /// <summary>403: the key's user lacks the role (Komga: FILE_DOWNLOAD; StripWolf: SERVER_SYNC)</summary>
    public const string Forbidden = "FORBIDDEN";

    /// <summary>Chosen as StripWolf, but the remote has no sync source API (not a StripWolf Server, or too old)</summary>
    public const string NotStripWolf = "NOT_STRIPWOLF";

    /// <summary>Chosen as Komga, but the remote is a StripWolf Server: it must be synced through its own API, where its permissions apply</summary>
    public const string IsStripWolf = "IS_STRIPWOLF";

    /// <summary>The remote answered something unexpected (not JSON, too large, a missing field)</summary>
    public const string BadAnswer = "BAD_ANSWER";

    /// <summary>404 for a book or series: it is gone on the remote, or no longer shared</summary>
    public const string NotFound = "NOT_FOUND";

    /// <summary>Another HTTP error (5xx, 429)</summary>
    public const string Http = "HTTP_ERROR";
}

/// <summary>A failure of a remote, with one of <see cref="RemoteErrors"/></summary>
public sealed class RemoteException(string code, string message, Exception? inner = null) : Exception(message, inner)
{
    public string Code { get; } = code;

    /// <summary>The remote cannot be used at all (a run stops instead of trying the next book)</summary>
    public bool IsFatal => Code is RemoteErrors.Unauthorized or RemoteErrors.Forbidden or RemoteErrors.NotStripWolf or RemoteErrors.IsStripWolf or RemoteErrors.Unreachable;
}

/// <summary>A page of remote series and the cursor of the next one (null at the end)</summary>
public sealed record RemoteSeriesPage(IReadOnlyList<RemoteSeries> Content, string? Next);

/// <summary>An open download of a remote book file; dispose it</summary>
/// <param name="Content">The bytes from the requested offset on</param>
/// <param name="Offset">Where <see cref="Content"/> starts: the requested offset when the remote honoured the range, else 0</param>
/// <param name="Length">Bytes of <see cref="Content"/> when the remote said so</param>
public sealed record RemoteDownload(Stream Content, long Offset, long? Length, IDisposable Owner) : IDisposable
{
    public void Dispose()
    {
        Content.Dispose();
        Owner.Dispose();
    }
}

/// <summary>
/// Port: the HTTP clients of remote servers (adapter <c>StripWolf.Server.Remotes</c>). Komga remotes are read through the Komga API,
/// StripWolf remotes through their sync source API. Every failure is a <see cref="RemoteException"/>.
/// </summary>
public interface IRemoteServers
{
    /// <summary>
    /// Whether the remote is a StripWolf Server (it answers <c>GET /api/stripwolf/v1/capabilities</c> as one), whatever kind it was
    /// added as. False for Komga and for anything that does not answer.
    /// </summary>
    Task<bool> IsStripWolfAsync(RemoteEndpoint remote, CancellationToken cancellationToken);

    /// <summary>The libraries the key may sync (StripWolf: the shared ones it can see; Komga: the ones it can see)</summary>
    Task<IReadOnlyList<RemoteLibrary>> LibrariesAsync(RemoteEndpoint remote, CancellationToken cancellationToken);

    /// <summary>One page of series (of one library when set), filtered by <paramref name="search"/></summary>
    Task<RemoteSeriesPage> SeriesAsync(RemoteEndpoint remote, string? libraryId, string? search, string? cursor, CancellationToken cancellationToken);

    /// <summary>
    /// The labels of every series of the libraries <paramref name="libraryIds"/> that has any (lower case), by series id: Komga's
    /// sharing labels, a StripWolf Server's labels
    /// </summary>
    Task<Dictionary<string, IReadOnlyList<string>>> SeriesLabelsAsync(RemoteEndpoint remote, IReadOnlyCollection<string> libraryIds, CancellationToken cancellationToken);

    /// <summary>Every book of the libraries <paramref name="libraryIds"/> (none: no book), read page by page</summary>
    IAsyncEnumerable<RemoteBook> BooksAsync(RemoteEndpoint remote, IReadOnlyCollection<string> libraryIds, CancellationToken cancellationToken);

    /// <summary>
    /// The books of one remote series, in the remote's order (Komga: by number; StripWolf: by file name), with their titles and numbers
    /// where the remote has them: for picking books to import
    /// </summary>
    Task<IReadOnlyList<RemoteBook>> SeriesBooksAsync(RemoteEndpoint remote, string seriesId, CancellationToken cancellationToken);

    /// <summary>The cover of a remote series or book (at most <see cref="RemoteImage.MaxBytes"/>), null when the remote has none</summary>
    Task<RemoteImage?> ThumbnailAsync(RemoteEndpoint remote, bool series, string id, CancellationToken cancellationToken);

    /// <summary>Opens a book file from <paramref name="offset"/> on (a resumed download)</summary>
    Task<RemoteDownload> OpenFileAsync(RemoteEndpoint remote, string bookId, long offset, CancellationToken cancellationToken);
}

/// <summary>A cover read from a remote: the image's bytes and media type (always an image type)</summary>
public sealed record RemoteImage(byte[] Bytes, string ContentType)
{
    /// <summary>Larger covers are refused: a remote must not make this server buffer much</summary>
    public const int MaxBytes = 2 * 1024 * 1024;
}
