using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Domain.Formats;
using StripWolf.Server.Application.ComicFiles;
using StripWolf.Server.Files.Formats;
using StripWolf.Server.Domain.Naming;
using StripWolf.Server.Domain.Artwork;
using StripWolf.Server.Application.IO;
using StripWolf.Server.Files.Library;
using StripWolf.Server.Persistence;
using StripWolf.Server.Persistence.Repositories;

namespace StripWolf.Server.Scanning;

/// <summary>
/// Watches the roots of the libraries with <c>watchForChanges</c> (<see cref="FileSystemWatcher"/>, inotify on Linux) and queues an
/// incremental scan (<see cref="ScanChangesTask"/>) of what changed once it settled (<see cref="ChangeSettler"/>, the library's
/// <c>watchSettleSeconds</c>). See docs/architecture.md, "Watching libraries".
/// <para>
/// Idle cost: the kernel's watches, one timer that is armed only while changes are pending, and nothing else (no polling). The
/// <see cref="Scheduler"/> calls <see cref="SyncAsync"/> once a minute: it starts and stops watchers as libraries change, notices a
/// root that disappeared (an unmounted share) or came back (then a full scan catches up), and retries watchers that failed.
/// </para>
/// <para>
/// Failures fall back to scans: an event buffer overflow (or too many pending paths) makes the next settled batch a full scan of the
/// library; the inotify watch or instance limit is logged with the sysctl to raise and the library is scanned in full every hour
/// while it cannot be watched; any other watcher error restarts the watcher at the next minute, followed by a full scan.
/// </para>
/// </summary>
public sealed class LibraryWatcher(TaskQueue queue, ILibraryRepository libraries, TimeProvider clock, ILogger<LibraryWatcher> logger) : IDisposable
{
    /// <summary>Settle period bounds (seconds) of <c>watchSettleSeconds</c></summary>
    public const int MinSettleSeconds = 2, MaxSettleSeconds = 3600;

    /// <summary>How long a watcher that hit the inotify limit waits before it tries again (a full scan runs each time)</summary>
    public static readonly TimeSpan LimitRetry = TimeSpan.FromHours(1);

    /// <summary>Settled paths waiting for the task worker, per library, before they become one full scan</summary>
    private const int MaxReady = ChangeSettler.DefaultMaxPending;

    /// <summary>Book files of one folder checked for a write in progress (more are not checked)</summary>
    private const int MaxStabilityChecks = 1000;

    private readonly object _lock = new();
    private readonly Dictionary<string, Watch> _watches = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _sync = new(1, 1);
    private ITimer? _timer;
    private DateTimeOffset? _due;
    private volatile bool _disposed;

    /// <summary>Watching state of a library (for tests and logs)</summary>
    public enum State
    {
        /// <summary>Not watched (option off, or unknown library)</summary>
        Off,
        Watching,
        /// <summary>The root does not exist; watching starts again when it is back</summary>
        RootMissing,
        /// <summary>The watcher could not start or failed; it is retried (inotify limit: hourly, with a full scan each time)</summary>
        Failed,
    }

    /// <summary>The watching state of a library</summary>
    public State StateOf(string libraryId)
    {
        lock (_lock)
        {
            return _watches.TryGetValue(libraryId, out var watch) ? watch.State : State.Off;
        }
    }

    /// <summary>Pending (not yet settled) paths of a library, for tests</summary>
    public int PendingCount(string libraryId)
    {
        lock (_lock)
        {
            return _watches.TryGetValue(libraryId, out var watch) ? watch.Settler.Count + (watch.Settler.FullScanPending ? 1 : 0) : 0;
        }
    }

    /// <summary>The libraries with changes seen but not scanned yet (settling, or settled and waiting for their scan task)</summary>
    public IReadOnlyList<string> LibrariesWithChanges()
    {
        lock (_lock)
        {
            return [.. _watches.Values
                .Where(watch => watch.Settler.Count > 0 || watch.Settler.FullScanPending || watch.Ready.Count > 0 || watch.ReadyFull)
                .Select(watch => watch.LibraryId)];
        }
    }

    /// <summary>Synchronizes the watchers with the libraries soon (after a library was created, changed or deleted); returns at once</summary>
    public void Refresh() => _ = Task.Run(async () =>
    {
        try
        {
            await SyncAsync(CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Updating the library watchers failed");
        }
    });

    /// <summary>
    /// Starts watchers of libraries that want one, stops those that no longer do (or whose root, exclusions or settle period changed:
    /// restarted), stops watching a root that disappeared and starts again (with a full scan) when it is back, retries failed ones.
    /// </summary>
    public async Task SyncAsync(CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            return;
        }
        await _sync.WaitAsync(cancellationToken);
        try
        {
            var wanted = (await libraries.ListAsync(LibraryAccess.All, cancellationToken)).Where(library => library.WatchForChanges)
                .ToDictionary(library => library.Id, StringComparer.Ordinal);
            var stop = new List<Watch>();
            var check = new List<Watch>();
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }
                foreach (var (id, watch) in _watches.ToList())
                {
                    if (!wanted.TryGetValue(id, out var library) || watch.Signature != Signature(library))
                    {
                        _watches.Remove(id);
                        watch.Disposed = true;
                        stop.Add(watch);
                    }
                }
                foreach (var library in wanted.Values)
                {
                    if (!_watches.TryGetValue(library.Id, out var watch))
                    {
                        watch = new Watch(library, Signature(library));
                        _watches.Add(library.Id, watch);
                    }
                    check.Add(watch);
                }
            }
            foreach (var watch in stop)
            {
                watch.StopWatcher();
                logger.LogInformation("Stopped watching library {Library}", watch.Name);
            }
            foreach (var watch in check)
            {
                Check(watch);
            }
        }
        finally
        {
            _sync.Release();
        }
    }

    /// <summary>
    /// The settled changes of a library for the task worker (null when there are none or the library is not watched): the paths, or
    /// a full scan after an overflow
    /// </summary>
    public SettledChanges? TakeBatch(string libraryId)
    {
        lock (_lock)
        {
            if (!_watches.TryGetValue(libraryId, out var watch) || (!watch.ReadyFull && watch.Ready.Count == 0))
            {
                return null;
            }
            var batch = watch.ReadyFull ? new SettledChanges(true, []) : new SettledChanges(false, watch.Ready.ToList());
            watch.ReadyFull = false;
            watch.Ready.Clear();
            watch.Ready.TrimExcess();
            return batch;
        }
    }

    public void Dispose()
    {
        List<Watch> watches;
        lock (_lock)
        {
            _disposed = true;
            watches = _watches.Values.ToList();
            _watches.Clear();
            _timer?.Dispose();
            _timer = null;
        }
        foreach (var watch in watches)
        {
            watch.Disposed = true;
            watch.StopWatcher();
        }
    }

    private static string Signature(Library library) =>
        string.Join('\n', [library.Root, library.WatchSettleSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture), .. library.ScanDirectoryExclusions]);

    /// <summary>The periodic health check of one library's watcher (see <see cref="SyncAsync"/>)</summary>
    private void Check(Watch watch)
    {
        if (!Directory.Exists(watch.Root))
        {
            RootGone(watch);
            return;
        }
        if (watch.State == State.Watching || (watch.State == State.Failed && clock.GetUtcNow() < watch.RetryAt))
        {
            return;
        }
        // first start (Off), root back (RootMissing), retry (Failed): only the first start needs no catch-up scan
        var catchUp = watch.State != State.Off;
        if (Start(watch) && catchUp)
        {
            queue.Enqueue(new ScanLibraryTask(watch.LibraryId));
        }
    }

    /// <summary>The root does not exist (an unmounted share): stop watching, touch nothing; <see cref="Check"/> restarts when it is back</summary>
    private void RootGone(Watch watch)
    {
        watch.StopWatcher();
        lock (_lock)
        {
            if (watch.State == State.RootMissing || watch.Disposed)
            {
                return;
            }
            watch.State = State.RootMissing;
        }
        logger.LogWarning("The root of library {Library} does not exist ({Root}); watching starts again when it is back", watch.Name, watch.Root);
    }

    private bool Start(Watch watch)
    {
        watch.StopWatcher();
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(watch.Root)
            {
                IncludeSubdirectories = true,
                // names (create, delete, rename of files and folders) and writes; no attributes or access times
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                // the largest buffer FileSystemWatcher takes: fewer overflows during big copies
                InternalBufferSize = 64 * 1024,
            };
            watcher.Created += (_, e) => OnChanged(watch, e.FullPath);
            watcher.Changed += (_, e) => OnChanged(watch, e.FullPath);
            watcher.Deleted += (_, e) => OnChanged(watch, e.FullPath);
            watcher.Renamed += (_, e) =>
            {
                OnChanged(watch, e.OldFullPath);
                OnChanged(watch, e.FullPath);
            };
            watcher.Error += (_, e) => OnError(watch, e.GetException());
            watcher.EnableRaisingEvents = true;
            lock (_lock)
            {
                if (watch.Disposed)
                {
                    watcher.Dispose();
                    return false;
                }
                watch.SetWatcher(watcher);
                watch.State = State.Watching;
            }
            logger.LogInformation("Watching library {Library} for changes ({Root}, settle period {Seconds} s)", watch.Name, watch.Root, watch.Settler.Settle.TotalSeconds);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
        {
            watcher?.Dispose();
            Failed(watch, exception);
            return false;
        }
    }

    private void OnChanged(Watch watch, string path)
    {
        if (watch.Disposed || WatchFilter.IsIgnored(watch.Root, path, watch.Excluded) || !WatchFilter.IsRelevant(path))
        {
            return;
        }
        var now = clock.GetUtcNow();
        var overflow = false;
        lock (_lock)
        {
            if (watch.Disposed)
            {
                return;
            }
            var wasFull = watch.Settler.FullScanPending;
            overflow = !watch.Settler.Record(path, now) && !wasFull;
            ScheduleLocked(now + watch.Settler.Settle, now);
        }
        if (overflow)
        {
            logger.LogInformation("More than {Count} changed paths in library {Library}: it is scanned in full once it is quiet", watch.Settler.MaxPending, watch.Name);
        }
    }

    private void OnError(Watch watch, Exception exception)
    {
        if (watch.Disposed)
        {
            return;
        }
        if (exception is InternalBufferOverflowException)
        {
            var now = clock.GetUtcNow();
            lock (_lock)
            {
                watch.Settler.Overflow(now);
                ScheduleLocked(now + watch.Settler.Settle, now);
            }
            logger.LogWarning("The watcher of library {Library} lost events (buffer overflow): the library is scanned in full once it is quiet", watch.Name);
            return;
        }
        // the watcher stopped (or cannot watch everything): stop it outside its own callback, scan in full
        _ = Task.Run(() =>
        {
            if (exception is DirectoryNotFoundException || !Directory.Exists(watch.Root))
            {
                // the root was deleted, moved or unmounted: nothing to scan
                RootGone(watch);
                return;
            }
            lock (_lock)
            {
                if (watch.Disposed || watch.State != State.Watching)
                {
                    return;
                }
            }
            watch.StopWatcher();
            Failed(watch, exception);
            queue.Enqueue(new ScanLibraryTask(watch.LibraryId));
        });
    }

    private void Failed(Watch watch, Exception exception)
    {
        var limit = IsInotifyLimit(exception);
        lock (_lock)
        {
            watch.State = State.Failed;
            // the inotify limit does not go away by itself: retry (with a full scan) hourly; anything else at the next check
            watch.RetryAt = clock.GetUtcNow() + (limit ? LimitRetry : TimeSpan.Zero);
        }
        if (limit)
        {
            logger.LogWarning(
                "Library {Library} cannot be watched: {Message} It is scanned in full every hour instead (and on its scan interval). On the host "
                + "(the NAS, not the container) raise the limits, e.g. 'sysctl fs.inotify.max_user_watches=524288' and 'sysctl fs.inotify.max_user_instances=512' "
                + "(add them to /etc/sysctl.conf, or a boot task on a Synology, to keep them); one watch is needed per folder of the library",
                watch.Name, exception.Message);
            queue.Enqueue(new ScanLibraryTask(watch.LibraryId));
        }
        else
        {
            logger.LogWarning(exception, "Library {Library} cannot be watched; trying again in a minute", watch.Name);
        }
    }

    /// <summary>.NET reports both inotify limits (watches per user, instances per user) as an IOException naming inotify</summary>
    private static bool IsInotifyLimit(Exception exception) =>
        exception is IOException && exception.Message.Contains("inotify", StringComparison.OrdinalIgnoreCase);

    /// <summary>Arms the timer for <paramref name="at"/> unless it fires earlier already (callers hold the lock)</summary>
    private void ScheduleLocked(DateTimeOffset at, DateTimeOffset now)
    {
        if (_disposed || (_due is { } due && due <= at))
        {
            return;
        }
        _due = at;
        _timer ??= clock.CreateTimer(_ => OnTimer(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        var delay = at - now;
        _timer.Change(delay < TimeSpan.Zero ? TimeSpan.Zero : delay, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// Hands the settled changes to the task worker: ready paths are checked for writes in progress outside the lock (file system
    /// calls may be slow on a sleeping disk), then taken or deferred; the timer is armed for the next deadline, or left off.
    /// </summary>
    private void OnTimer()
    {
        try
        {
            var candidates = new List<(Watch Watch, SettledChanges Ready)>();
            var checkedAt = clock.GetUtcNow();
            lock (_lock)
            {
                _due = null;
                foreach (var watch in _watches.Values)
                {
                    if (!watch.Settler.IsEmpty && watch.Settler.Ready(checkedAt) is { } ready && (ready.FullScan || ready.Paths.Count > 0))
                    {
                        candidates.Add((watch, ready));
                    }
                }
            }
            var results = new List<(Watch Watch, bool Full, List<string> Taken, List<string> Unstable)>();
            foreach (var (watch, ready) in candidates)
            {
                var taken = new List<string>();
                var unstable = new List<string>();
                foreach (var path in ready.Paths)
                {
                    (IsStable(path, watch.Settler.Settle, checkedAt) ? taken : unstable).Add(path);
                }
                results.Add((watch, ready.FullScan, taken, unstable));
            }
            var enqueue = new List<string>();
            lock (_lock)
            {
                var now = clock.GetUtcNow();
                foreach (var (watch, full, taken, unstable) in results)
                {
                    if (watch.Disposed)
                    {
                        continue;
                    }
                    watch.Settler.Complete(full, taken, unstable, checkedAt, now);
                    if (full)
                    {
                        watch.ReadyFull = true;
                        watch.Ready.Clear();
                    }
                    else if (!watch.ReadyFull)
                    {
                        watch.Ready.UnionWith(taken);
                        if (watch.Ready.Count > MaxReady)
                        {
                            watch.ReadyFull = true;
                            watch.Ready.Clear();
                        }
                    }
                    if (full || taken.Count > 0)
                    {
                        enqueue.Add(watch.LibraryId);
                    }
                }
                foreach (var watch in _watches.Values)
                {
                    if (watch.Settler.NextDue(now) is { } next)
                    {
                        ScheduleLocked(next, now);
                    }
                }
            }
            foreach (var libraryId in enqueue)
            {
                queue.Enqueue(new ScanChangesTask(libraryId));
            }
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Handing over watched changes failed");
        }
    }

    /// <summary>
    /// False while something at <paramref name="path"/> is still being written: a book file (a folder's own book files) modified less
    /// than the settle period ago, or one that cannot be opened for reading. A gone path is stable.
    /// </summary>
    internal static bool IsStable(string path, TimeSpan settle, DateTimeOffset now)
    {
        try
        {
            if (Directory.Exists(path))
            {
                var checkedFiles = 0;
                foreach (var file in new DirectoryInfo(path).EnumerateFiles())
                {
                    if (file.Name.StartsWith('.') || !BookFormats.IsBookFile(file.Name))
                    {
                        continue;
                    }
                    if (++checkedFiles > MaxStabilityChecks)
                    {
                        break;
                    }
                    if (!FileStable(file, settle, now))
                    {
                        return false;
                    }
                }
                return true;
            }
            var info = new FileInfo(path);
            return !info.Exists || FileStable(info, settle, now);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // unreadable: the scan records it
            return true;
        }
    }

    private static bool FileStable(FileInfo file, TimeSpan settle, DateTimeOffset now)
    {
        var age = now.UtcDateTime - file.LastWriteTimeUtc;
        if (age >= TimeSpan.Zero && age < settle)
        {
            return false;
        }
        try
        {
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.None);
            return true;
        }
        catch (FileNotFoundException)
        {
            return true;
        }
        catch (IOException)
        {
            // locked by the writer (SMB share, Windows): not done yet
            return false;
        }
    }

    private sealed class Watch
    {
        public Watch(Library library, string signature)
        {
            LibraryId = library.Id;
            Name = library.Name;
            Signature = signature;
            Root = Path.TrimEndingDirectorySeparator(PathSafety.GetCanonicalPath(library.Root));
            Excluded = new HashSet<string>(LibraryWalkerOptions.Default.ExcludedDirectoryNames, StringComparer.OrdinalIgnoreCase);
            Excluded.UnionWith(library.ScanDirectoryExclusions.Where(name => !string.IsNullOrWhiteSpace(name)));
            Settler = new ChangeSettler(TimeSpan.FromSeconds(Math.Clamp(library.WatchSettleSeconds, MinSettleSeconds, MaxSettleSeconds)));
        }

        public string LibraryId { get; }

        public string Name { get; }

        public string Signature { get; }

        /// <summary>Canonical, as the full scan names its paths</summary>
        public string Root { get; }

        public HashSet<string> Excluded { get; }

        public ChangeSettler Settler { get; }

        public State State { get; set; } = State.Off;

        public DateTimeOffset RetryAt { get; set; }

        /// <summary>Settled paths waiting for the task worker</summary>
        public HashSet<string> Ready { get; } = new(StringComparer.Ordinal);

        public bool ReadyFull { get; set; }

        private readonly object _gate = new();
        private FileSystemWatcher? _watcher;
        private volatile bool _disposed;

        /// <summary>Removed from the watcher list: events and timers ignore it</summary>
        public bool Disposed
        {
            get => _disposed;
            set => _disposed = value;
        }

        public void SetWatcher(FileSystemWatcher watcher)
        {
            lock (_gate)
            {
                _watcher = watcher;
            }
        }

        public void StopWatcher()
        {
            FileSystemWatcher? watcher;
            lock (_gate)
            {
                watcher = _watcher;
                _watcher = null;
            }
            if (watcher is not null)
            {
                watcher.EnableRaisingEvents = false;
                watcher.Dispose();
            }
        }
    }
}
