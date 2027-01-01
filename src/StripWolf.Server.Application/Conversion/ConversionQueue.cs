namespace StripWolf.Server.Application.Conversion;

/// <summary>
/// The conversions that wait and the one that runs, with what failed: the only place that holds this state, always under its lock. It
/// decides the order (<see cref="ConversionPriority"/>, then the library's priority, then first come, first served); the
/// <see cref="ConversionWorker"/> takes the conversions from it. Jobs and failures are in memory: a restart forgets them; the
/// scheduler queues every library again at startup, and books that are already converted are skipped.
/// </summary>
public sealed class ConversionQueue(StripWolfOptions options, CacheFolders caches, LibraryPriorities libraryPriorities, BackgroundPause adminPause)
{
    private static readonly TimeSpan FailureMemory = TimeSpan.FromMinutes(10);

    /// <summary>Background jobs (library and ahead of time) waiting at most; a library pass beyond it is picked up by the next scan</summary>
    private const int BackgroundJobsMax = 100_000;

    /// <summary>Failures kept for the admin view</summary>
    private const int FailureLogMax = 200;

    /// <summary>How often a conversion held between two pages looks whether it may go on (<see cref="HoldWhilePausedAsync"/>)</summary>
    private static readonly TimeSpan PausePoll = TimeSpan.FromMilliseconds(500);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, QueuedConversion> _jobs = new(StringComparer.Ordinal);

    /// <summary>What failed a short while ago, by the job's key: not queued again by itself for <see cref="FailureMemory"/></summary>
    private readonly Dictionary<string, (DateTime Time, string Reason)> _failures = new(StringComparer.Ordinal);

    /// <summary>The last failure of each book, for the admin view</summary>
    private readonly Dictionary<string, ConversionFailure> _failureLog = new(StringComparer.Ordinal);

    /// <summary>Books not converted ahead of time because the pinned share of the cache is full, with their library</summary>
    private readonly Dictionary<string, string> _notPreConverted = new(StringComparer.Ordinal);

    /// <summary>Released once for every job to look for (<see cref="WaitAsync"/>)</summary>
    private readonly SemaphoreSlim _signal = new(0);
    private long _sequence;

    /// <summary>The expected bytes of the waiting conversions ahead of time</summary>
    private long _reserved;

    /// <summary>How many conversions on demand wait or run</summary>
    private int _onDemand;

    /// <summary>Why the conversions wait for disk space, or null</summary>
    private ConversionPause? _paused;

    // ---- what a book's conversion is doing

    /// <summary>The state of the book's conversion into the cache or its library when it waits, runs or failed a short while ago, else null</summary>
    internal ConversionStatus? StatusOf(BookFileInfo info)
    {
        lock (_lock)
        {
            string[] keys = [CacheKey(info.Id), LibraryKey(info.Id)];
            foreach (var key in keys)
            {
                if (_jobs.TryGetValue(key, out var job))
                {
                    return job.Status(info);
                }
            }
            foreach (var key in keys)
            {
                if (_failures.TryGetValue(key, out var failure) && DateTime.UtcNow - failure.Time < FailureMemory)
                {
                    return new ConversionStatus(info.Id, ConversionStates.Failed, 0, info.PageCount, null, failure.Reason);
                }
            }
            return null;
        }
    }

    /// <summary>The smaller copy being made of a book (or that failed since the server started); null when there is none</summary>
    public ConversionStatus? SmallerJob(BookFileInfo info)
    {
        lock (_lock)
        {
            if (_jobs.TryGetValue(SmallerKey(info.Id), out var job))
            {
                return job.Status(info);
            }
            return _failures.TryGetValue(SmallerKey(info.Id), out var failure)
                ? new ConversionStatus(info.Id, ConversionStates.Failed, 0, info.PageCount, null, failure.Reason)
                : null;
        }
    }

    /// <summary>True while a conversion of the book waits or runs</summary>
    public bool IsConverting(string bookId)
    {
        lock (_lock)
        {
            return _jobs.ContainsKey(LibraryKey(bookId)) || _jobs.ContainsKey(CacheKey(bookId)) || _jobs.ContainsKey(SmallerKey(bookId));
        }
    }

    /// <summary>True while a smaller copy of the book waits or is made</summary>
    internal bool IsMakingSmaller(string bookId)
    {
        lock (_lock)
        {
            return _jobs.ContainsKey(SmallerKey(bookId));
        }
    }

    /// <summary>True when a conversion of the book into the cache or its library waits or runs, or the one into the cache failed a short while ago</summary>
    internal bool IsQueuedOrFailed(string bookId)
    {
        lock (_lock)
        {
            return _jobs.ContainsKey(LibraryKey(bookId)) || !MayQueue(CacheKey(bookId));
        }
    }

    /// <summary>A stored CBZ may not get the name <paramref name="file"/> now: a conversion chose it, or the book is being converted</summary>
    internal bool IsStoring(string file, string bookId)
    {
        lock (_lock)
        {
            return _jobs.Values.Any(job => job.StoredFile == file || (job.Running && job.BookId == bookId));
        }
    }

    /// <summary>A scan may queue the book's conversion into its library: it is neither queued nor failed a short while ago</summary>
    internal bool MayQueueForLibrary(string bookId)
    {
        lock (_lock)
        {
            return MayQueue(LibraryKey(bookId));
        }
    }

    /// <summary><see cref="MayQueueForLibrary"/> for the conversion into the cache</summary>
    internal bool MayQueueForCache(string bookId)
    {
        lock (_lock)
        {
            return MayQueue(CacheKey(bookId));
        }
    }

    /// <summary>A book's conversion is neither queued nor failed a short while ago (under the lock)</summary>
    private bool MayQueue(string key) =>
        !_jobs.ContainsKey(key) && !(_failures.TryGetValue(key, out var failure) && DateTime.UtcNow - failure.Time < FailureMemory);

    // ---- queueing

    /// <summary>
    /// Queues the conversion of a book into the cache, or moves a waiting one up to <paramref name="priority"/>. Nothing happens when it
    /// failed a short while ago, unless it is asked for explicitly (<see cref="ConversionPriority.Requested"/>).
    /// </summary>
    /// <exception cref="ServiceException">503 when too many conversions are waiting.</exception>
    internal void AddForCache(BookFileInfo info, ConversionPriority priority, string kind, bool raisedLimits)
    {
        var key = CacheKey(info.Id);
        lock (_lock)
        {
            if (_jobs.TryGetValue(key, out var existing))
            {
                if (priority < existing.Priority)
                {
                    existing.Priority = priority;
                }
                existing.RaisedLimits |= raisedLimits;
                return;
            }
            if (priority != ConversionPriority.Requested && !MayQueue(key))
            {
                return;
            }
            _failures.Remove(key);
            if (kind == ConversionKinds.OnDemand && _onDemand >= Math.Max(1, options.ConversionQueueMax))
            {
                throw new ServiceException(ServiceError.ServiceUnavailable, "Too many conversions are waiting, try again later");
            }
            Add(new QueuedConversion(key, info.Id, info.LibraryId, kind, priority, _sequence++) { RaisedLimits = raisedLimits });
        }
    }

    /// <summary>Queues the conversion of a book into its library ahead of all background work, or moves the waiting one to the front</summary>
    internal void AddRequestedForLibrary(BookFileInfo info, bool raisedLimits)
    {
        var key = LibraryKey(info.Id);
        lock (_lock)
        {
            if (_jobs.TryGetValue(key, out var existing))
            {
                existing.Priority = ConversionPriority.Requested;
                existing.RaisedLimits |= raisedLimits;
            }
            else
            {
                Add(new QueuedConversion(key, info.Id, info.LibraryId, ConversionKinds.Library, ConversionPriority.Requested, _sequence++) { RaisedLimits = raisedLimits });
            }
        }
    }

    /// <summary>Queues the smaller copy of a book ahead of all background work; nothing happens when it waits or runs already</summary>
    /// <param name="pages">How large its pages are (<see cref="SmallerPageSize"/>)</param>
    public void AddSmaller(BookFileInfo info, SmallerPages pages)
    {
        var key = SmallerKey(info.Id);
        lock (_lock)
        {
            if (_jobs.ContainsKey(key))
            {
                return;
            }
            _failures.Remove(key);
            _failureLog.Remove(info.Id);
            Add(new QueuedConversion(key, info.Id, info.LibraryId, ConversionKinds.Smaller, ConversionPriority.Requested, _sequence++) { PageSize = pages });
        }
    }

    /// <summary>Takes a waiting smaller copy off the queue; false when it is being made right now</summary>
    public bool CancelSmaller(string bookId)
    {
        lock (_lock)
        {
            if (_jobs.TryGetValue(SmallerKey(bookId), out var job))
            {
                if (job.Running)
                {
                    return false;
                }
                Remove(job);
            }
            _failures.Remove(SmallerKey(bookId));
            return true;
        }
    }

    /// <summary>
    /// After a scan: queues the conversions of these books into their library, but for those that wait already or failed a short while
    /// ago, and counts the library's background conversions for <paramref name="scan"/>. Returns how many were queued.
    /// </summary>
    internal int AddForLibrary(string libraryId, IEnumerable<string> bookIds, ScanProgress? scan, ConversionPriority priority = ConversionPriority.Library)
    {
        var queued = 0;
        lock (_lock)
        {
            foreach (var bookId in bookIds)
            {
                var key = LibraryKey(bookId);
                if (!MayQueue(key))
                {
                    continue;
                }
                if (_jobs.Count >= BackgroundJobsMax)
                {
                    break;
                }
                Add(new QueuedConversion(key, bookId, libraryId, ConversionKinds.Library, priority, _sequence++));
                queued++;
            }
            AttachLibraryJobs(libraryId, scan);
        }
        return queued;
    }

    /// <summary>
    /// <see cref="AddForLibrary"/> for the conversions ahead of time, as long as they fit the pinned share of the converted cache; the
    /// other books are noted as not pre-converted (<c>Skipped</c>)
    /// </summary>
    internal (int Queued, int Skipped) AddAheadOfTime(string libraryId, List<BookFileInfo> pending, ScanProgress? scan)
    {
        int queued = 0, skipped = 0;
        var budget = caches.PinnedBudget;
        lock (_lock)
        {
            foreach (var bookId in _notPreConverted.Where(pair => pair.Value == libraryId).Select(pair => pair.Key).ToList())
            {
                _notPreConverted.Remove(bookId);
            }
            foreach (var info in pending)
            {
                var key = CacheKey(info.Id);
                if (!MayQueue(key))
                {
                    continue;
                }
                if (caches.Converted.PinnedBytes + _reserved + info.FileSize > budget)
                {
                    _notPreConverted[info.Id] = libraryId;
                    skipped++;
                    continue;
                }
                if (_jobs.Count >= BackgroundJobsMax)
                {
                    break;
                }
                Add(new QueuedConversion(key, info.Id, libraryId, ConversionKinds.AheadOfTime, ConversionPriority.AheadOfTime, _sequence++, info.FileSize));
                queued++;
            }
            AttachLibraryJobs(libraryId, scan);
        }
        return (queued, skipped);
    }

    /// <summary>The book's conversion into the cache counts for the library task of <paramref name="job"/>, whose place it takes</summary>
    internal void CountInPlaceOf(QueuedConversion job, string bookId)
    {
        lock (_lock)
        {
            if (_jobs.TryGetValue(CacheKey(bookId), out var cacheJob))
            {
                Attach(cacheJob, job.Scan);
            }
        }
    }

    /// <summary>
    /// The background conversions of a library (after a scan, ahead of time) count for the library's current task from now on:
    /// the ones queued now and those still waiting from an earlier pass. Under the lock.
    /// </summary>
    private void AttachLibraryJobs(string libraryId, ScanProgress? scan)
    {
        if (scan is null)
        {
            return;
        }
        foreach (var job in _jobs.Values)
        {
            if (job.LibraryId == libraryId && job.Kind is ConversionKinds.Library or ConversionKinds.AheadOfTime)
            {
                Attach(job, scan);
            }
        }
    }

    /// <summary>Counts <paramref name="job"/> for <paramref name="scan"/> (and no longer for the task it counted for); under the lock</summary>
    private static void Attach(QueuedConversion job, ScanProgress? scan)
    {
        if (scan is null || ReferenceEquals(job.Scan, scan))
        {
            return;
        }
        job.Scan?.ConversionDetached(job.Running);
        job.Scan = scan;
        scan.ConversionAttached(job, job.Running);
    }

    private void Add(QueuedConversion job)
    {
        _jobs[job.Key] = job;
        _reserved += job.Estimate;
        if (job.Kind == ConversionKinds.OnDemand)
        {
            _onDemand++;
        }
        _signal.Release();
    }

    private void Remove(QueuedConversion job)
    {
        if (_jobs.Remove(job.Key))
        {
            _reserved -= job.Estimate;
            if (job.Kind == ConversionKinds.OnDemand)
            {
                _onDemand--;
            }
        }
    }

    // ---- failures and books that did not fit

    /// <summary>The book's failure that the admin view shows, or null</summary>
    internal ConversionFailure? FailureOf(string bookId)
    {
        lock (_lock)
        {
            return _failureLog.GetValueOrDefault(bookId);
        }
    }

    /// <summary>Forgets that the book's conversion failed, so it can be queued again at once</summary>
    internal void ForgetFailures(string bookId)
    {
        lock (_lock)
        {
            _failures.Remove(CacheKey(bookId));
            _failures.Remove(LibraryKey(bookId));
            _failureLog.Remove(bookId);
        }
    }

    /// <summary>The conversion went well: the admin view does not show an earlier failure of the book any more</summary>
    internal void ForgetFailureOf(QueuedConversion job)
    {
        lock (_lock)
        {
            _failureLog.Remove(job.BookId);
        }
    }

    internal void NoteFailure(QueuedConversion job, ConversionFailure failure)
    {
        lock (_lock)
        {
            _failures[job.Key] = (DateTime.UtcNow, failure.Reason);
            _failureLog[job.BookId] = failure;
            PruneFailures();
        }
    }

    private void PruneFailures()
    {
        while (_failureLog.Count > FailureLogMax)
        {
            _failureLog.Remove(_failureLog.Values.MinBy(failure => failure.Time)!.BookId);
        }
        if (_failures.Count < 1000)
        {
            return;
        }
        foreach (var key in _failures.Where(pair => DateTime.UtcNow - pair.Value.Time > FailureMemory).Select(pair => pair.Key).ToList())
        {
            _failures.Remove(key);
        }
    }

    internal bool HasNotPreConverted(string libraryId)
    {
        lock (_lock)
        {
            return _notPreConverted.ContainsValue(libraryId);
        }
    }

    /// <summary>The CBZ made ahead of time did not fit the cache: the book is converted on first use</summary>
    internal void NoteNotPreConverted(string bookId, string libraryId)
    {
        lock (_lock)
        {
            _notPreConverted[bookId] = libraryId;
        }
    }

    internal void NotePreConverted(string bookId)
    {
        lock (_lock)
        {
            _notPreConverted.Remove(bookId);
        }
    }

    // ---- for the worker

    /// <summary>Waits until there may be a job to take; signalled once per job, so <see cref="TakeNext"/> may find none</summary>
    internal Task WaitAsync(CancellationToken cancellationToken) => _signal.WaitAsync(cancellationToken);

    /// <summary>
    /// The next conversion, now running but still shown as waiting until <see cref="Start"/>; null when there is none. With
    /// <paramref name="onlyForPeople"/> only one that someone asked for or reads.
    /// </summary>
    internal QueuedConversion? TakeNext(bool onlyForPeople)
    {
        lock (_lock)
        {
            var job = InOrder(_jobs.Values.Where(candidate => !candidate.Running && (!onlyForPeople || candidate.Priority <= ConversionPriority.Reading))).FirstOrDefault();
            if (job is not null)
            {
                job.Running = true;
                job.CheckingSpace = true;
            }
            return job;
        }
    }

    private IOrderedEnumerable<QueuedConversion> InOrder(IEnumerable<QueuedConversion> jobs) =>
        jobs.OrderBy(job => job.Priority).ThenByDescending(LibraryPriorityOf).ThenBy(job => job.Sequence);

    /// <summary>
    /// The library's background priority for a background conversion (library and ahead-of-time ones: a library with a higher
    /// priority converts first); what a person asked for or reads keeps its own order
    /// </summary>
    private int LibraryPriorityOf(QueuedConversion job) => job.Priority > ConversionPriority.Reading ? libraryPriorities.Of(job.LibraryId) : 0;

    /// <summary>There is room for the taken job: it converts from now on. True when that ends a pause for disk space.</summary>
    internal bool Start(QueuedConversion job)
    {
        lock (_lock)
        {
            var resumed = _paused is not null;
            _paused = null;
            job.CheckingSpace = false;
            job.Scan?.ConversionStarted(job);
            return resumed;
        }
    }

    /// <summary>
    /// Puts the taken job back (it runs first again once there is room) and pauses the conversions. True when they were not paused for
    /// this folder yet.
    /// </summary>
    internal bool Hold(QueuedConversion job, ConversionPause pause, bool ranOutOfSpace)
    {
        bool isNew;
        lock (_lock)
        {
            if (job.Running && ranOutOfSpace)
            {
                job.Scan?.ConversionStopped();
            }
            job.Running = false;
            job.CheckingSpace = false;
            job.PagesDone = 0;
            isNew = _paused is null || _paused.Folder != pause.Folder;
            _paused = pause with { Since = _paused?.Since ?? pause.Since };
        }
        _signal.Release();
        return isNew;
    }

    /// <summary>The job is over: converted (true), failed (false) or nothing to do (null)</summary>
    internal void Finish(QueuedConversion job, bool? outcome)
    {
        lock (_lock)
        {
            Remove(job);
            job.Scan?.ConversionEnded(outcome);
        }
    }

    /// <summary>Signals once for each job (after a pause the worker let their signals pass)</summary>
    internal void WakeForAll()
    {
        int count;
        lock (_lock)
        {
            count = _jobs.Count;
        }
        if (count > 0)
        {
            _signal.Release(count);
        }
    }

    /// <summary>
    /// Between two pages: waits while the background work is paused (by an admin, or by the temperature guard on a hot server), so a
    /// large book does not go on for half an hour after the pause. A conversion someone asked for or reads goes on, and so does this
    /// one while such a conversion waits for its turn: books are converted one at a time, so holding it would hold that one too.
    /// </summary>
    internal async Task HoldWhilePausedAsync(QueuedConversion job, CancellationToken cancellationToken)
    {
        while (adminPause.IsPaused)
        {
            lock (_lock)
            {
                if (job.Priority <= ConversionPriority.Reading || _jobs.Values.Any(other => !other.Running && other.Priority <= ConversionPriority.Reading))
                {
                    return;
                }
            }
            await Task.Delay(PausePoll, cancellationToken);
        }
    }

    /// <summary>
    /// A conversion someone asked for or reads does not rest for the processor limit (<see cref="CpuLimiter"/>). Asked again for every
    /// page: opening the book while it is converted counts at once.
    /// </summary>
    internal BackgroundPause.WorkScope ExemptWhenAsked(QueuedConversion job) => adminPause.Track(job, exempt: job.Priority <= ConversionPriority.Reading);

    // ---- for the admin and the other background work

    /// <summary>
    /// True while conversions run or wait to run, so barcode and OCR reading wait for them (they would fight over the disk); false
    /// while the conversions are paused for disk space, which may last long and must not hold that work up, nor for
    /// <see cref="ConversionPriority.Archives"/>, which may take days for a large library
    /// </summary>
    public bool Busy
    {
        get
        {
            lock (_lock)
            {
                return _jobs.Values.Any(job => job.Priority != ConversionPriority.Archives && (_paused is null || job.Running));
            }
        }
    }

    /// <summary>Conversions waiting and whether one runs (server-wide, for the task progress)</summary>
    public (int Waiting, bool Running) QueueCounts()
    {
        lock (_lock)
        {
            var running = _jobs.Values.Any(job => job.Converting);
            return (_jobs.Count - (running ? 1 : 0), running);
        }
    }

    /// <summary>How many of the recent failures each library has</summary>
    public Dictionary<string, int> FailuresByLibrary()
    {
        lock (_lock)
        {
            return _failureLog.Values.CountBy(failure => failure.LibraryId).ToDictionary(StringComparer.Ordinal);
        }
    }

    /// <summary>What waits, runs and failed in each library</summary>
    internal Dictionary<string, (int Waiting, int Running, int Failed, int NotPreConverted)> CountByLibrary()
    {
        var result = new Dictionary<string, (int Waiting, int Running, int Failed, int NotPreConverted)>(StringComparer.Ordinal);
        lock (_lock)
        {
            foreach (var job in _jobs.Values)
            {
                var counts = result.GetValueOrDefault(job.LibraryId);
                result[job.LibraryId] = job.Converting ? counts with { Running = counts.Running + 1 } : counts with { Waiting = counts.Waiting + 1 };
            }
            foreach (var failure in _failureLog.Values)
            {
                var counts = result.GetValueOrDefault(failure.LibraryId);
                result[failure.LibraryId] = counts with { Failed = counts.Failed + 1 };
            }
            foreach (var libraryId in _notPreConverted.Values)
            {
                var counts = result.GetValueOrDefault(libraryId);
                result[libraryId] = counts with { NotPreConverted = counts.NotPreConverted + 1 };
            }
        }
        return result;
    }

    /// <summary>
    /// For the admin's overview, all from the same moment: the running conversion and the next ten of the libraries asked for, how
    /// many wait and were not converted ahead of time (all, or of <paramref name="libraryId"/>), and the failures, newest first
    /// </summary>
    internal (List<(QueuedConversion Job, bool Running, int Done, int Total)> Shown, int Waiting, List<ConversionFailure> Failures, int NotPreConverted, ConversionPause? Paused)
        Snapshot(Func<string, bool> asked, string? libraryId)
    {
        lock (_lock)
        {
            var running = _jobs.Values.FirstOrDefault(job => job.Converting);
            var next = InOrder(_jobs.Values.Where(job => !job.Converting && asked(job.LibraryId))).Take(10);
            var shown = (running is null || !asked(running.LibraryId) ? next : next.Prepend(running)).Select(job => (job, job.Converting, job.PagesDone, job.PagesTotal)).ToList();
            var waiting = _jobs.Values.Count(job => job != running && (libraryId is null || job.LibraryId == libraryId));
            var failures = _failureLog.Values.Where(failure => asked(failure.LibraryId)).OrderByDescending(failure => failure.Time).ToList();
            var notPreConverted = libraryId is null ? _notPreConverted.Count : _notPreConverted.Values.Count(library => library == libraryId);
            return (shown, waiting, failures, notPreConverted, _paused);
        }
    }

    /// <summary>Completes when no conversion is waiting or running (tests)</summary>
    public async Task WaitForIdleAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            lock (_lock)
            {
                if (_jobs.Count == 0)
                {
                    return;
                }
            }
            await Task.Delay(50, cancellationToken);
        }
    }

    private static string CacheKey(string bookId) => "cache:" + bookId;

    private static string LibraryKey(string bookId) => "library:" + bookId;

    private static string SmallerKey(string bookId) => "smaller:" + bookId;
}
