using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.JSInterop;
using StripWolf.Server.Contracts.Json;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Client.Services;

/// <summary>
/// What changed on the server since the last notification (a debounced batch of server-sent events). <see cref="All"/>: the stream
/// was interrupted, events may have been missed, so everything on screen should be loaded again.
/// </summary>
public sealed class LiveChange
{
    public bool All { get; set; }

    /// <summary>Libraries with a change in them (or of their own); series and books add their library</summary>
    public HashSet<string> Libraries { get; } = new(StringComparer.Ordinal);

    /// <summary>Series that changed, were added or deleted, or whose books or the user's progress in them changed</summary>
    public HashSet<string> Series { get; } = new(StringComparer.Ordinal);

    /// <summary>Books that changed, were added or deleted, or whose read progress (of this user) changed</summary>
    public HashSet<string> Books { get; } = new(StringComparer.Ordinal);

    /// <summary>A library was added, changed or deleted (the navigation lists them)</summary>
    public bool LibraryList { get; set; }

    /// <summary>The user's read progress changed somewhere</summary>
    public bool Progress { get; set; }

    public bool Collections { get; set; }

    public bool ReadLists { get; set; }

    /// <summary>Anything about series or books (in <paramref name="libraryId"/> when given)</summary>
    public bool TouchesContent(string? libraryId = null) =>
        All || (libraryId is null ? Libraries.Count + Series.Count + Books.Count > 0 || Progress : Libraries.Contains(libraryId));

    /// <summary>Adds <paramref name="other"/> to this change</summary>
    public void Merge(LiveChange other)
    {
        All |= other.All;
        LibraryList |= other.LibraryList;
        Progress |= other.Progress;
        Collections |= other.Collections;
        ReadLists |= other.ReadLists;
        Libraries.UnionWith(other.Libraries);
        Series.UnionWith(other.Series);
        Books.UnionWith(other.Books);
    }

    public bool IsEmpty => !All && Libraries.Count + Series.Count + Books.Count == 0 && !LibraryList && !Progress && !Collections && !ReadLists;
}

/// <summary>
/// Live updates from the server's event stream (<c>api/stripwolf/v1/events</c>, read by <c>wwwroot/js/events.js</c>) while someone is signed
/// in. Events are collected and handed to the pages at most once a <see cref="Debounce"/>, and while changes keep coming (a scan)
/// at most every <see cref="BusyInterval"/>, so a scan of thousands of books does not reload a page more than that. When the stream
/// drops, the script reconnects with backoff; after a gap every page loads again (<see cref="LiveChange.All"/>). Also keeps the task
/// count for admins (<c>TaskQueueStatus</c>) and a version per cover, so a cover generated after its card was shown is fetched again.
/// </summary>
public sealed class LiveUpdates : IAsyncDisposable
{
    public static readonly TimeSpan Debounce = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan BusyInterval = TimeSpan.FromSeconds(5);

    private readonly Interop _interop;
    private readonly Session _session;
    private readonly ApiClient _api;
    private readonly Dictionary<string, ScanProgressDto> _scans = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _covers = new(StringComparer.Ordinal);
    private DotNetObjectReference<LiveUpdates>? _self;
    private IJSObjectReference? _stream;
    private LiveChange _pending = new();
    private bool _dispatchScheduled;
    private bool _wasOpen;
    private DateTime _lastDispatch = DateTime.MinValue;
    private string? _userId;

    public LiveUpdates(Interop interop, Session session, ApiClient api)
    {
        _interop = interop;
        _session = session;
        _api = api;
        _session.Changed += OnSessionChanged;
        OnSessionChanged();
    }

    /// <summary>Raised (debounced) with what changed</summary>
    public event Action<LiveChange>? Changed;

    /// <summary>Raised when <see cref="Tasks"/> or <see cref="Connected"/> changes</summary>
    public event Action? StatusChanged;

    /// <summary>Raised when <see cref="Scans"/> changed (a <c>StripWolfScanProgress</c> event, at most about once a second, or a load)</summary>
    public event Action? ProgressChanged;

    /// <summary>
    /// Scan progress by library (admins): running scans and analyses and the last finished one, from the event
    /// <c>StripWolfScanProgress</c> and <see cref="LoadProgressAsync"/>
    /// </summary>
    public IReadOnlyDictionary<string, ScanProgressDto> Scans => _scans;

    private readonly Dictionary<string, ScanReader> _readers = new(StringComparer.Ordinal);

    /// <summary>
    /// The latest reader that slowed a library's scan down and when that was last seen, kept after the slowdown ends: the server names
    /// a reader only while it slows the scan down, often for two seconds, too short to read
    /// </summary>
    public ScanReader? LastReader(string libraryId) => _readers.GetValueOrDefault(libraryId);

    private void RememberReader(ScanProgressDto scan)
    {
        if (scan.Throttled && scan.ThrottledByRequest is { } request)
        {
            _readers[scan.LibraryId] = new ScanReader(scan.ThrottledByUser, scan.ThrottledByClient, scan.ThrottledByAgent, request, scan.ThrottledByAddress, DateTime.UtcNow);
        }
    }

    /// <summary>The running scans, oldest first</summary>
    public IEnumerable<ScanProgressDto> RunningScans => _scans.Values.Where(scan => scan.Running).OrderBy(scan => scan.StartedAt);

    /// <summary>
    /// Loads the progress from <c>tasks/progress</c> (a page opening, or the stream was down); marked as a refresh, so it does not
    /// slow a running scan. Null when it could not be loaded. With <paramref name="libraries"/> the result carries each library's
    /// conversion and ignored-file counts (the library list asks for them).
    /// </summary>
    public async Task<TasksProgressDto?> LoadProgressAsync(bool libraries = false)
    {
        if (!_session.IsAdmin)
        {
            return null;
        }
        TasksProgressDto progress;
        XhrHeaderHandler.LiveRefresh.Value = true;
        try
        {
            progress = await _api.TasksProgressAsync(libraries);
        }
        catch (Exception e) when (e is ApiException or HttpRequestException or TaskCanceledException)
        {
            return null;
        }
        finally
        {
            XhrHeaderHandler.LiveRefresh.Value = false;
        }
        _scans.Clear();
        foreach (var scan in progress.Scans)
        {
            _scans[scan.LibraryId] = scan;
            RememberReader(scan);
        }
        ProgressChanged?.Invoke();
        return progress;
    }

    /// <summary>Background tasks queued or running on the server (admins only; 0 for others)</summary>
    public int Tasks { get; private set; }

    /// <summary>Of <see cref="Tasks"/>, how many of each type (<c>ReadBarcodes</c>, <c>LookupIsbn</c>, ...; empty for others)</summary>
    public IReadOnlyDictionary<string, int> TaskTypes { get; private set; } = new Dictionary<string, int>();

    /// <summary>The event stream is open</summary>
    public bool Connected { get; private set; }

    /// <summary>
    /// A cover URL. With <paramref name="thumbnailId"/> (the DTO's <c>thumbnailId</c>) it is versioned by it, and the server lets the
    /// browser keep it a year without asking again; once the server reported a change of that book or series in this session, a
    /// counter replaces it (the DTO in hand may be older than the change), which the server answers with revalidation as before.
    /// Without either there is no cover (null): the browser asks for nothing (<c>CoverImg</c>).
    /// </summary>
    public string? Cover(string kind, string id, string? thumbnailId)
    {
        return _covers.TryGetValue(id, out var version)
            ? $"api/stripwolf/v1/{kind}/{Uri.EscapeDataString(id)}/thumbnail?v=" + version.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : CoverUrl(kind, id, thumbnailId);
    }

    /// <summary>
    /// A cover URL versioned by the DTO's <c>thumbnailId</c>, for lists that do not follow live updates; null when the book or series
    /// has no cover (nothing to ask for)
    /// </summary>
    public static string? CoverUrl(string kind, string id, string? thumbnailId) =>
        thumbnailId is null ? null : $"api/stripwolf/v1/{kind}/{Uri.EscapeDataString(id)}/thumbnail?v=" + Uri.EscapeDataString(thumbnailId);

    private void OnSessionChanged()
    {
        var userId = _session.User?.Id;
        if (userId == _userId)
        {
            return;
        }
        _userId = userId;
        _ = RestartAsync();
    }

    private async Task RestartAsync()
    {
        await StopAsync();
        if (_userId is null)
        {
            return;
        }
        var module = await _interop.ImportAsync("./js/events.js");
        if (module is null)
        {
            return;
        }
        try
        {
            _self ??= DotNetObjectReference.Create(this);
            _stream = await module.InvokeAsync<IJSObjectReference>("connect", _self);
        }
        catch (Exception e) when (e is JSException or JSDisconnectedException or ObjectDisposedException)
        {
            _stream = null;
        }
    }

    private async Task StopAsync()
    {
        var stream = _stream;
        _stream = null;
        _wasOpen = false;
        await Interop.DisposeObjectAsync(stream);
        _scans.Clear();
        SetStatus(connected: false, tasks: 0);
    }

    [JSInvokable]
    public void OnStreamState(string state)
    {
        if (state == "open")
        {
            // reopened after a gap: what happened meanwhile is unknown
            if (_wasOpen)
            {
                Add(new LiveChange { All = true });
                // a scan may have ended while the stream was down (running ones are sent again when the stream opens)
                if (_scans.Count > 0)
                {
                    _ = LoadProgressAsync();
                }
            }
            _wasOpen = true;
            SetStatus(connected: true, Tasks);
        }
        else
        {
            SetStatus(connected: false, state == "unauthorized" ? 0 : Tasks);
        }
    }

    [JSInvokable]
    public void OnEvents(string[] names, string[] data)
    {
        var change = new LiveChange();
        for (var i = 0; i < Math.Min(names.Length, data.Length); i++)
        {
            try
            {
                Apply(change, names[i], data[i]);
            }
            catch (JsonException)
            {
                // an event this client does not understand
            }
        }
        if (!change.IsEmpty)
        {
            Add(change);
        }
    }

    private static T? Parse<T>(string json, JsonTypeInfo<T> type) => JsonSerializer.Deserialize(json, type);

    private void Apply(LiveChange change, string name, string json)
    {
        var types = KomgaJsonContext.Default;
        switch (name)
        {
            case SseEventNames.LibraryAdded or SseEventNames.LibraryChanged or SseEventNames.LibraryDeleted:
                if (Parse(json, types.LibrarySseDto) is { } library)
                {
                    change.Libraries.Add(library.LibraryId);
                    change.LibraryList = true;
                }
                break;
            case SseEventNames.SeriesAdded or SseEventNames.SeriesChanged or SseEventNames.SeriesDeleted:
                if (Parse(json, types.SeriesSseDto) is { } series)
                {
                    change.Series.Add(series.SeriesId);
                    change.Libraries.Add(series.LibraryId);
                    BumpCover(series.SeriesId);
                }
                break;
            case SseEventNames.BookAdded or SseEventNames.BookChanged or SseEventNames.BookDeleted:
                if (Parse(json, types.BookSseDto) is { } book)
                {
                    change.Books.Add(book.BookId);
                    change.Series.Add(book.SeriesId);
                    change.Libraries.Add(book.LibraryId);
                    BumpCover(book.BookId);
                }
                break;
            case SseEventNames.ReadProgressChanged or SseEventNames.ReadProgressDeleted:
                if (Parse(json, types.ReadProgressSseDto) is { } progress)
                {
                    change.Books.Add(progress.BookId);
                    change.Progress = true;
                }
                break;
            case SseEventNames.ReadProgressSeriesChanged or SseEventNames.ReadProgressSeriesDeleted:
                if (Parse(json, types.ReadProgressSeriesSseDto) is { } seriesProgress)
                {
                    change.Series.Add(seriesProgress.SeriesId);
                    change.Progress = true;
                }
                break;
            case SseEventNames.CollectionAdded or SseEventNames.CollectionChanged or SseEventNames.CollectionDeleted:
                change.Collections = true;
                break;
            case SseEventNames.ReadListAdded or SseEventNames.ReadListChanged or SseEventNames.ReadListDeleted:
                change.ReadLists = true;
                break;
            case StripWolfSseEventNames.ScanProgress:
                if (Parse(json, AdminJsonContext.Default.ScanProgressDto) is { } scan)
                {
                    _scans[scan.LibraryId] = scan;
                    RememberReader(scan);
                    ProgressChanged?.Invoke();
                }
                break;
            case SseEventNames.TaskQueueStatus:
                if (Parse(json, types.TaskQueueSseDto) is { } tasks)
                {
                    SetStatus(Connected, tasks.Count, tasks.CountByType);
                }
                break;
        }
    }

    private void BumpCover(string id)
    {
        // bounded: a long session during big scans must not grow this without end
        if (_covers.Count >= 20_000 && !_covers.ContainsKey(id))
        {
            _covers.Clear();
        }
        _covers[id] = _covers.GetValueOrDefault(id) + 1;
    }

    private void SetStatus(bool connected, int tasks, IReadOnlyDictionary<string, int>? types = null)
    {
        types ??= tasks == 0 ? new Dictionary<string, int>() : TaskTypes;
        if (connected == Connected && tasks == Tasks && SameCounts(types, TaskTypes))
        {
            return;
        }
        Connected = connected;
        Tasks = tasks;
        TaskTypes = types;
        StatusChanged?.Invoke();
    }

    private static bool SameCounts(IReadOnlyDictionary<string, int> a, IReadOnlyDictionary<string, int> b) =>
        a.Count == b.Count && a.All(pair => b.TryGetValue(pair.Key, out var count) && count == pair.Value);

    private void Add(LiveChange change)
    {
        _pending.Merge(change);
        if (!_dispatchScheduled)
        {
            _dispatchScheduled = true;
            _ = DispatchLaterAsync();
        }
    }

    private async Task DispatchLaterAsync()
    {
        // the first change after a quiet time shows within a second; a steady stream of them (a scan) every few seconds
        var wait = Debounce;
        var sinceLast = DateTime.UtcNow - _lastDispatch;
        if (sinceLast < BusyInterval)
        {
            wait = BusyInterval - sinceLast > wait ? BusyInterval - sinceLast : wait;
        }
        await Task.Delay(wait);
        _dispatchScheduled = false;
        _lastDispatch = DateTime.UtcNow;
        var change = _pending;
        _pending = new LiveChange();
        if (!change.IsEmpty && _stream is not null)
        {
            Changed?.Invoke(change);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _session.Changed -= OnSessionChanged;
        await StopAsync();
        _self?.Dispose();
    }
}

/// <summary>A reader that slowed a scan down (<see cref="LiveUpdates.LastReader"/>), <paramref name="SeenAt"/> in UTC</summary>
public sealed record ScanReader(string? User, string? Client, string? Agent, string Request, string? Address, DateTime SeenAt);
