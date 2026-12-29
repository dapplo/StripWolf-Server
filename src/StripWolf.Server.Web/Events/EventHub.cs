using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Threading.Channels;
using StripWolf.Server.Application.Libraries;

namespace StripWolf.Server.Web.Events;

/// <summary>One server-sent event: Komga's event name and its JSON data</summary>
public readonly record struct SseMessage(string Name, string Data);

/// <summary>
/// One open event stream (<c>GET /sse/v1/events</c>): who listens, with the access they had when the stream opened, and a bounded
/// queue of events (the oldest are dropped when the client does not keep up). Dispose it when the stream ends.
/// </summary>
public sealed class EventSubscriber : IDisposable
{
    private readonly EventHub _hub;
    private readonly Channel<SseMessage> _queue;

    internal EventSubscriber(EventHub hub, AuthenticatedUser user, bool stripWolfEvents, int capacity)
    {
        _hub = hub;
        StripWolfEvents = stripWolfEvents;
        UserId = user.Id;
        IsAdmin = user.IsAdmin;
        Access = user.Access;
        _queue = Channel.CreateBounded<SseMessage>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });
    }

    public string UserId { get; }

    public bool IsAdmin { get; }

    /// <summary>The stream also carries the StripWolf-only events (the StripWolf API's stream; the Komga API's does not)</summary>
    public bool StripWolfEvents { get; }

    public LibraryAccess Access { get; }

    /// <summary>The events to send; completes when the hub ends the stream (session expired, shutdown)</summary>
    public ChannelReader<SseMessage> Reader => _queue.Reader;

    internal void Send(SseMessage message) => _queue.Writer.TryWrite(message);

    internal void Close() => _queue.Writer.TryComplete();

    public void Dispose()
    {
        Close();
        _hub.Remove(this);
    }
}

/// <summary>
/// The in-process hub behind Komga's server-sent events. Nothing is computed while nobody listens: the database's commit signal and
/// the task queue's change signal only set a flag. With listeners, the hub reads the change log (the table behind the StripWolf
/// sync) at most once per <see cref="FlushInterval"/>, coalesced per entity, turns the rows into Komga's events, filters them per
/// subscriber by what that user can see (libraries, content restrictions, ignored files; read progress only to its owner) and
/// queues them without waiting. When one flush holds more than <see cref="MaxEventsPerFlush"/> events for a subscriber (a scan
/// adding thousands of books), book events become one <c>SeriesChanged</c> per series and, if that is still too many, series events
/// become one <c>LibraryChanged</c> per library. See docs/architecture.md, "Live updates".
/// </summary>
public sealed class EventHub : ILibraryEvents, IDisposable
{
    /// <summary>Change log rows read per flush at most (a larger backlog continues in the next flush)</summary>
    public const int MaxRowsPerRead = 5000;

    /// <summary>Queued events per subscriber; more drop the oldest</summary>
    public const int QueueCapacity = 128;

    private readonly IChangeFeedRepository _feed;
    private readonly TaskQueue _tasks;
    private readonly ScanProgressTracker _progress;
    private readonly IDatabaseMaintenance _database;
    private readonly IStripWolfEventFormat? _stripWolfFormat;
    private readonly ILogger<EventHub> _logger;
    private readonly TimeProvider _clock;
    private readonly object _lock = new();
    private readonly List<EventSubscriber> _subscribers = [];
    private readonly SemaphoreSlim _flushLock = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();
    private int _count;
    private int _changesPending;
    private int _tasksPending;
    private int _progressPending;
    private int _flushScheduled;
    private long _lastFlushTicks;

    /// <summary>The last change log entry handled; -1 while nobody listens (the next subscriber starts at the latest one)</summary>
    private long _cursor = -1;

    private string? _lastTaskStatus;

    /// <summary>
    /// The scan progress last sent per library and its version (a finished scan is sent once; a new scan of the library is another
    /// object, whatever its version); used under the flush lock
    /// </summary>
    private readonly Dictionary<string, (ScanProgress Scan, int Version)> _progressSent = new(StringComparer.Ordinal);

    public EventHub(IChangeFeedRepository feed, TaskQueue tasks, ScanProgressTracker progress, IDatabaseMaintenance database, StripWolfOptions options, TimeProvider clock,
        ILogger<EventHub> logger, IStripWolfEventFormat? stripWolfFormat = null)
    {
        _stripWolfFormat = stripWolfFormat;
        _feed = feed;
        _tasks = tasks;
        _progress = progress;
        _database = database;
        _clock = clock;
        _logger = logger;
        StreamsPerUser = Math.Clamp(options.EventStreamsPerUser, 1, 100);
        StreamsTotal = Math.Clamp(options.EventStreamsTotal, 1, 10_000);
        _lastFlushTicks = clock.GetUtcNow().UtcTicks;
        database.Committed += OnCommitted;
        tasks.Changed += OnTasksChanged;
        progress.Changed += OnProgressChanged;
    }

    /// <summary>Open streams per user at most (<c>StripWolf:EventStreamsPerUser</c>)</summary>
    public int StreamsPerUser { get; }

    /// <summary>Open streams in total at most (<c>StripWolf:EventStreamsTotal</c>)</summary>
    public int StreamsTotal { get; }

    /// <summary>The shortest time between two flushes (tests make it shorter)</summary>
    public TimeSpan FlushInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Events per subscriber and flush before they are coalesced to series, then to libraries</summary>
    public int MaxEventsPerFlush { get; set; } = 50;

    /// <summary>How often a comment keeps an idle stream (and proxies) alive</summary>
    public TimeSpan KeepAlive { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>A stream ends after this; the client reconnects and is authenticated again</summary>
    public TimeSpan MaxStreamLifetime { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Open streams</summary>
    public int Count => Volatile.Read(ref _count);

    /// <summary>
    /// Opens a stream for <paramref name="user"/>; null when the user or the server has as many open streams as allowed. Admins get
    /// the current <c>TaskQueueStatus</c> at once.
    /// </summary>
    public async Task<EventSubscriber?> SubscribeAsync(AuthenticatedUser user, bool stripWolfEvents, CancellationToken cancellationToken = default)
    {
        await _flushLock.WaitAsync(cancellationToken);
        try
        {
            var subscriber = new EventSubscriber(this, user, stripWolfEvents, QueueCapacity);
            lock (_lock)
            {
                if (_subscribers.Count >= StreamsTotal || _subscribers.Count(s => s.UserId == user.Id) >= StreamsPerUser)
                {
                    return null;
                }
            }
            if (_cursor < 0)
            {
                // start at the latest change: what happened before the stream opened is not replayed
                _cursor = await _feed.LatestAsync(cancellationToken);
                Volatile.Write(ref _changesPending, 0);
            }
            lock (_lock)
            {
                _subscribers.Add(subscriber);
                Volatile.Write(ref _count, _subscribers.Count);
            }
            if (subscriber.IsAdmin)
            {
                subscriber.Send(TaskStatus());
                foreach (var scan in _progress.List())
                {
                    if (scan.Running && subscriber.StripWolfEvents && subscriber.Access.CanSeeLibrary(scan.LibraryId) && ProgressMessage(scan.Snapshot()) is { } message)
                    {
                        subscriber.Send(message);
                    }
                }
            }
            return subscriber;
        }
        finally
        {
            _flushLock.Release();
        }
    }

    internal void Remove(EventSubscriber subscriber)
    {
        lock (_lock)
        {
            if (!_subscribers.Remove(subscriber))
            {
                return;
            }
            Volatile.Write(ref _count, _subscribers.Count);
            if (_subscribers.Count == 0)
            {
                // nobody listens: forget the cursor, so nothing is read until the next subscriber
                Interlocked.Exchange(ref _cursor, -1);
            }
        }
    }

    public void LibraryAdded(string libraryId) => PublishLibrary(SseEventNames.LibraryAdded, libraryId);

    public void LibraryChanged(string libraryId) => PublishLibrary(SseEventNames.LibraryChanged, libraryId);

    public void LibraryDeleted(string libraryId) => PublishLibrary(SseEventNames.LibraryDeleted, libraryId);

    /// <summary>Komga's <c>LibraryAdded</c>, <c>LibraryChanged</c>, <c>LibraryDeleted</c> to everyone who can see the library</summary>
    private void PublishLibrary(string name, string libraryId)
    {
        if (Count == 0)
        {
            return;
        }
        var message = Message(name, new LibrarySseDto(libraryId), WebJsonContext.Default.LibrarySseDto);
        foreach (var subscriber in Snapshot())
        {
            if (subscriber.Access.CanSeeLibrary(libraryId))
            {
                subscriber.Send(message);
            }
        }
    }

    /// <summary>
    /// Ends every stream of a user with <c>SessionExpired</c> (password, roles, access or API keys changed, user deleted, signed out):
    /// a stream must not outlive the credentials it was opened with; the client reconnects and is authenticated again.
    /// </summary>
    public void ExpireUser(string userId)
    {
        if (Count == 0)
        {
            return;
        }
        var message = Message(SseEventNames.SessionExpired, new SessionExpiredSseDto(userId), WebJsonContext.Default.SessionExpiredSseDto);
        foreach (var subscriber in Snapshot())
        {
            if (subscriber.UserId == userId)
            {
                subscriber.Send(message);
                subscriber.Close();
            }
        }
    }

    /// <summary>Ends every stream (server shutdown)</summary>
    public void CloseAll()
    {
        _stopping.Cancel();
        foreach (var subscriber in Snapshot())
        {
            subscriber.Close();
        }
    }

    private EventSubscriber[] Snapshot()
    {
        lock (_lock)
        {
            return [.. _subscribers];
        }
    }

    private void OnCommitted()
    {
        if (Volatile.Read(ref _count) == 0)
        {
            return;
        }
        Volatile.Write(ref _changesPending, 1);
        Schedule();
    }

    private void OnTasksChanged()
    {
        if (Volatile.Read(ref _count) == 0)
        {
            return;
        }
        Volatile.Write(ref _tasksPending, 1);
        Schedule();
    }

    private void OnProgressChanged()
    {
        // called per book of a scan: a flag at most
        if (Volatile.Read(ref _count) == 0 || Volatile.Read(ref _progressPending) == 1)
        {
            return;
        }
        Volatile.Write(ref _progressPending, 1);
        Schedule();
    }

    private void Schedule()
    {
        if (Interlocked.Exchange(ref _flushScheduled, 1) == 1 || _stopping.IsCancellationRequested)
        {
            return;
        }
        _ = Task.Run(FlushLaterAsync);
    }

    private async Task FlushLaterAsync()
    {
        try
        {
            var wait = TimeSpan.FromTicks(Volatile.Read(ref _lastFlushTicks) - _clock.GetUtcNow().UtcTicks) + FlushInterval;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, _clock, _stopping.Token);
            }
            await FlushAsync(_stopping.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            // events are hints: a failed flush is logged, the next change tries again
            _logger.LogWarning(exception, "Publishing server-sent events failed");
        }
    }

    /// <summary>Reads the changes since the last flush and queues the events (runs on its own; public for tests)</summary>
    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        await _flushLock.WaitAsync(cancellationToken);
        bool more, scanRunning;
        try
        {
            // a change from now on schedules the next flush
            Volatile.Write(ref _flushScheduled, 0);
            Volatile.Write(ref _lastFlushTicks, _clock.GetUtcNow().UtcTicks);
            more = await FlushCoreAsync(cancellationToken);
            scanRunning = FlushProgress();
        }
        finally
        {
            _flushLock.Release();
        }
        if (more)
        {
            Volatile.Write(ref _changesPending, 1);
        }
        if (scanRunning)
        {
            // elapsed time, speed and throttling change without a counter: once a flush while a scan runs and an admin listens
            Volatile.Write(ref _progressPending, 1);
        }
        if (more || scanRunning)
        {
            Schedule();
        }
    }

    private async Task<bool> FlushCoreAsync(CancellationToken cancellationToken)
    {
        var subscribers = Snapshot();
        var changesPending = Interlocked.Exchange(ref _changesPending, 0) == 1;
        var tasksPending = Interlocked.Exchange(ref _tasksPending, 0) == 1;
        if (subscribers.Length == 0)
        {
            return false;
        }

        var more = false;
        var cursor = Interlocked.Read(ref _cursor);
        if (changesPending && cursor >= 0)
        {
            var batch = await _feed.ReadAsync(cursor, MaxRowsPerRead, cancellationToken);
            // a subscriber may have left meanwhile and reset the cursor: keep -1 then
            Interlocked.CompareExchange(ref _cursor, batch.Cursor, cursor);
            more = batch.HasMore;
            if (batch.Changes.Count > 0)
            {
                await DispatchAsync(batch.Changes, subscribers, cancellationToken);
            }
        }

        if (tasksPending)
        {
            var status = TaskStatus();
            if (status.Data != _lastTaskStatus)
            {
                _lastTaskStatus = status.Data;
                foreach (var subscriber in subscribers)
                {
                    if (subscriber.IsAdmin)
                    {
                        subscriber.Send(status);
                    }
                }
            }
        }
        return more;
    }

    /// <summary>
    /// <c>StripWolfScanProgress</c> to admins who can see the library: every running scan, and a finished one once. True when a scan
    /// runs and an admin listens (the next flush sends it again).
    /// </summary>
    private bool FlushProgress()
    {
        if (Interlocked.Exchange(ref _progressPending, 0) == 0)
        {
            return false;
        }
        var admins = Snapshot().Where(subscriber => subscriber.IsAdmin && subscriber.StripWolfEvents).ToList();
        if (admins.Count == 0)
        {
            return false;
        }
        var running = false;
        foreach (var scan in _progress.List())
        {
            var version = scan.Version;
            var isRunning = scan.Running;
            if (!isRunning && _progressSent.TryGetValue(scan.LibraryId, out var sent) && ReferenceEquals(sent.Scan, scan) && sent.Version == version)
            {
                continue;
            }
            running |= isRunning;
            _progressSent[scan.LibraryId] = (scan, version);
            if (ProgressMessage(scan.Snapshot()) is not { } message)
            {
                continue;
            }
            foreach (var subscriber in admins)
            {
                if (subscriber.Access.CanSeeLibrary(scan.LibraryId))
                {
                    subscriber.Send(message);
                }
            }
        }
        return running;
    }

    private SseMessage? ProgressMessage(ScanProgressInfo progress) =>
        _stripWolfFormat is null ? null : new SseMessage(StripWolfSseEventNames.ScanProgress, _stripWolfFormat.ScanProgress(progress));

    private SseMessage TaskStatus()
    {
        var counts = _tasks.CountByType();
        return Message(SseEventNames.TaskQueueStatus, new TaskQueueSseDto(counts.Values.Sum(), counts), WebJsonContext.Default.TaskQueueSseDto);
    }

    private async Task DispatchAsync(IReadOnlyList<FeedChange> changes, EventSubscriber[] subscribers, CancellationToken cancellationToken)
    {
        foreach (var change in changes)
        {
            if (change.Kind == ChangeFeedKind.Access && change.UserId is { } userId)
            {
                ExpireUser(userId);
            }
        }

        // the ids whose visibility depends on the subscriber's access
        var seriesIds = new HashSet<string>(StringComparer.Ordinal);
        var bookIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var change in changes)
        {
            switch (change.Kind)
            {
                case ChangeFeedKind.Series when !change.Deleted:
                    seriesIds.Add(change.EntityId);
                    break;
                case ChangeFeedKind.Book when !change.Deleted:
                    bookIds.Add(change.EntityId);
                    break;
                case ChangeFeedKind.Collection:
                    seriesIds.UnionWith(change.Members.Select(m => m.Id));
                    break;
                case ChangeFeedKind.ReadList:
                    bookIds.UnionWith(change.Members.Select(m => m.Id));
                    break;
            }
        }

        // events are built and serialized once per distinct access
        foreach (var group in subscribers.GroupBy(s => s.Access.Fingerprint(), StringComparer.Ordinal))
        {
            var access = group.First().Access;
            HashSet<string> visibleSeries = [], visibleBooks = [];
            if (seriesIds.Count + bookIds.Count > 0)
            {
                (visibleSeries, visibleBooks) = await _feed.VisibleAsync(access, seriesIds, bookIds, cancellationToken);
            }
            var events = Build(changes, access, visibleSeries, visibleBooks);
            foreach (var subscriber in group)
            {
                var own = events.Where(e => e.UserId is null || e.UserId == subscriber.UserId).ToList();
                foreach (var message in Coalesce(own, MaxEventsPerFlush))
                {
                    subscriber.Send(message);
                }
            }
        }
    }

    /// <summary>How fine-grained an event is (coalescing replaces finer events by coarser ones)</summary>
    internal enum Level
    {
        Book,
        Series,
        Other,
    }

    /// <summary>An event before coalescing: <see cref="UserId"/> set for events of one user only</summary>
    internal sealed record HubEvent(SseMessage Message, Level Level, string? LibraryId, string? SeriesId, string? UserId);

    private static List<HubEvent> Build(IReadOnlyList<FeedChange> changes, LibraryAccess access, HashSet<string> visibleSeries, HashSet<string> visibleBooks)
    {
        var events = new List<HubEvent>();
        foreach (var change in changes)
        {
            var id = change.EntityId;
            switch (change.Kind)
            {
                case ChangeFeedKind.Book:
                    if (change.Deleted ? change.LibraryId is { } lib ? access.CanSeeLibrary(lib) : access.LibraryIds is null : visibleBooks.Contains(id))
                    {
                        var name = change.Deleted ? SseEventNames.BookDeleted : change.Added ? SseEventNames.BookAdded : SseEventNames.BookChanged;
                        events.Add(new HubEvent(Message(name, new BookSseDto(id, change.SeriesId ?? "", change.LibraryId ?? ""), WebJsonContext.Default.BookSseDto),
                            Level.Book, change.LibraryId, change.SeriesId, null));
                    }
                    break;
                case ChangeFeedKind.Series:
                    if (change.Deleted ? change.LibraryId is { } library ? access.CanSeeLibrary(library) : access.LibraryIds is null : visibleSeries.Contains(id))
                    {
                        var name = change.Deleted ? SseEventNames.SeriesDeleted : change.Added ? SseEventNames.SeriesAdded : SseEventNames.SeriesChanged;
                        events.Add(new HubEvent(Message(name, new SeriesSseDto(id, change.LibraryId ?? ""), WebJsonContext.Default.SeriesSseDto),
                            Level.Series, change.LibraryId, id, null));
                    }
                    break;
                case ChangeFeedKind.ReadProgress when change.UserId is { } user:
                    events.Add(new HubEvent(Message(change.Deleted ? SseEventNames.ReadProgressDeleted : SseEventNames.ReadProgressChanged,
                        new ReadProgressSseDto(id, user), WebJsonContext.Default.ReadProgressSseDto), Level.Book, change.LibraryId, change.SeriesId, user));
                    break;
                case ChangeFeedKind.ReadProgressSeries when change.UserId is { } user:
                    events.Add(new HubEvent(Message(change.Deleted ? SseEventNames.ReadProgressSeriesDeleted : SseEventNames.ReadProgressSeriesChanged,
                        new ReadProgressSeriesSseDto(id, user), WebJsonContext.Default.ReadProgressSeriesSseDto), Level.Series, change.LibraryId, id, user));
                    break;
                case ChangeFeedKind.Collection:
                {
                    var members = change.Members.Where(m => visibleSeries.Contains(m.Id)).Select(m => m.Id).ToList();
                    // a restricted user hears of a collection only when it shows them something (deletions go to everyone)
                    if (change.Deleted || members.Count > 0 || access.IsUnrestricted)
                    {
                        var name = change.Deleted ? SseEventNames.CollectionDeleted : change.Added ? SseEventNames.CollectionAdded : SseEventNames.CollectionChanged;
                        events.Add(new HubEvent(Message(name, new CollectionSseDto(id, members), WebJsonContext.Default.CollectionSseDto), Level.Other, null, null, null));
                    }
                    break;
                }
                case ChangeFeedKind.ReadList:
                {
                    var members = change.Members.Where(m => visibleBooks.Contains(m.Id)).Select(m => m.Id).ToList();
                    if (change.Deleted || members.Count > 0 || access.IsUnrestricted)
                    {
                        var name = change.Deleted ? SseEventNames.ReadListDeleted : change.Added ? SseEventNames.ReadListAdded : SseEventNames.ReadListChanged;
                        events.Add(new HubEvent(Message(name, new ReadListSseDto(id, members), WebJsonContext.Default.ReadListSseDto), Level.Other, null, null, null));
                    }
                    break;
                }
            }
        }
        return events;
    }

    /// <summary>
    /// At most <paramref name="max"/> events where possible: too many book events become one <c>SeriesChanged</c> (or, for read
    /// progress, <c>ReadProgressSeriesChanged</c>) per series; if that is still too many, series events become one
    /// <c>LibraryChanged</c> per library. Read progress of the user's own series and collection and read list events stay.
    /// </summary>
    internal static IEnumerable<SseMessage> Coalesce(List<HubEvent> events, int max)
    {
        if (events.Count <= max)
        {
            return events.Select(e => e.Message);
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var series = new List<HubEvent>();
        foreach (var e in events)
        {
            if (e.Level != Level.Book)
            {
                if (e.Level == Level.Series && e.SeriesId is { } id)
                {
                    seen.Add(e.UserId is null ? id : "progress:" + id);
                }
                series.Add(e);
            }
        }
        foreach (var e in events)
        {
            if (e.Level != Level.Book)
            {
                continue;
            }
            if (e.SeriesId is not { Length: > 0 } seriesId)
            {
                if (e.LibraryId is { Length: > 0 } library && seen.Add("library:" + library))
                {
                    series.Add(new HubEvent(Message(SseEventNames.LibraryChanged, new LibrarySseDto(library), WebJsonContext.Default.LibrarySseDto), Level.Other, library, null, null));
                }
                continue;
            }
            if (e.UserId is { } user)
            {
                if (seen.Add("progress:" + seriesId))
                {
                    series.Add(new HubEvent(Message(SseEventNames.ReadProgressSeriesChanged, new ReadProgressSeriesSseDto(seriesId, user), WebJsonContext.Default.ReadProgressSeriesSseDto),
                        Level.Other, e.LibraryId, seriesId, user));
                }
            }
            else if (seen.Add(seriesId))
            {
                series.Add(new HubEvent(Message(SseEventNames.SeriesChanged, new SeriesSseDto(seriesId, e.LibraryId ?? ""), WebJsonContext.Default.SeriesSseDto),
                    Level.Series, e.LibraryId, seriesId, null));
            }
        }
        if (series.Count <= max)
        {
            return series.Select(e => e.Message);
        }
        var libraries = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<SseMessage>();
        foreach (var e in series)
        {
            if (e.Level == Level.Series && e.UserId is null && e.LibraryId is { Length: > 0 } library)
            {
                if (libraries.Add(library))
                {
                    result.Add(Message(SseEventNames.LibraryChanged, new LibrarySseDto(library), WebJsonContext.Default.LibrarySseDto));
                }
            }
            else if (e.Message.Name != SseEventNames.LibraryChanged || e.LibraryId is not { } other || libraries.Add(other))
            {
                result.Add(e.Message);
            }
        }
        return result;
    }

    private static SseMessage Message<T>(string name, T data, JsonTypeInfo<T> type) => new(name, JsonSerializer.Serialize(data, type));

    public void Dispose()
    {
        _database.Committed -= OnCommitted;
        _tasks.Changed -= OnTasksChanged;
        _progress.Changed -= OnProgressChanged;
        CloseAll();
    }
}
