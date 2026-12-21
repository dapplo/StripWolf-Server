
namespace StripWolf.Server.Application.Scanning;

/// <summary>
/// The progress of one library scan or analysis (<see cref="ScanProgressTracker"/>). The scanner only adds to counters
/// (<see cref="Interlocked"/>, no allocation per book); speed, ETA and the DTO are computed when someone asks
/// (<see cref="Snapshot"/>). Speed comes from a small ring of samples taken at most once per <see cref="SampleInterval"/> as books
/// finish, over the last <see cref="Window"/>.
/// </summary>
public sealed class ScanProgress
{
    /// <summary>The window the speed is measured over</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(30);

    /// <summary>The shortest time between two speed samples</summary>
    public static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(1);

    /// <summary>A speed is reported only over at least this much time</summary>
    public static readonly TimeSpan MinRateSpan = TimeSpan.FromSeconds(2);

    private const int Samples = 40;

    private static readonly string[] PhaseNames =
        [ScanPhases.Discovering, ScanPhases.Comparing, ScanPhases.Analyzing, ScanPhases.Finishing, ScanPhases.Done, ScanPhases.Failed, ScanPhases.Cancelled];

    private readonly ScanProgressTracker _tracker;
    private readonly TimeProvider _clock;
    private readonly long _startTimestamp;
    private readonly object _sampleLock = new();
    private readonly long[] _sampleTimes = new long[Samples];
    private readonly int[] _sampleBooks = new int[Samples];
    private readonly long[] _sampleBytes = new long[Samples];
    private int _sampleCount;
    private int _sampleNext;
    private long _lastSample;
    private long _endTimestamp;
    private long _analysisStart;
    private long _analysisEnd;
    private int _phase;
    private int _filesFound;
    private int _filesCompared;
    private int _booksTotal = -1;
    private int _booksDone;
    private int _added;
    private int _changed;
    private int _deleted;
    private int _seriesDeleted;
    private int _errors;
    private int _booksIgnored;
    private int _conversionsQueued;
    private int _conversionsRunning;
    private int _conversionsDone;
    private int _conversionsFailed;
    // timestamps (TimeProvider): the first conversion counted here started, the last one ended with none left (0: not yet or again
    // running), the running one started; the time the converted books took in total
    private long _conversionsStart;
    private long _conversionsEnd;
    private long _conversionStart;
    private long _conversionTime;
    private IRunningConversion? _conversion;
    private int _barcodesTotal = -1;
    private int _barcodesDone;
    private int _barcodesFound;
    private int _barcodesUpcs;
    private int _ocrTotal = -1;
    private int _ocrDone;
    private int _ocrFound;
    private int _ocrUpcs;
    private volatile string? _maintenance;
    private int _maintenanceTotal = -1;
    private int _maintenanceDone;
    private long _maintenanceStart;
    private int _maintenanceStartDone;
    private long _bytesDone;
    private int _version;
    private volatile BackgroundThrottle? _throttle;
    private volatile BackgroundThrottle? _analysisThrottle;

    internal ScanProgress(ScanProgressTracker tracker, TimeProvider clock, string libraryId, string kind, int workers, string phase)
    {
        _tracker = tracker;
        _clock = clock;
        LibraryId = libraryId;
        Kind = kind;
        Workers = workers;
        StartedAt = clock.GetUtcNow().UtcDateTime;
        _startTimestamp = clock.GetTimestamp();
        _phase = Array.IndexOf(PhaseNames, phase);
    }

    public string LibraryId { get; }

    /// <summary>One of <see cref="ScanKinds"/></summary>
    public string Kind { get; }

    public int Workers { get; }

    public DateTime StartedAt { get; }

    /// <summary>One of <see cref="ScanPhases"/></summary>
    public string Phase => PhaseNames[Volatile.Read(ref _phase)];

    public bool Running => Volatile.Read(ref _phase) < 4;

    /// <summary>Grows with every change (the event hub sends a finished task once)</summary>
    public int Version => Volatile.Read(ref _version);

    internal long EndTimestamp => Volatile.Read(ref _endTimestamp);

    /// <summary>The analysis had fewer workers for a while because someone used the server, or waited for an admin's pause</summary>
    public bool Slowed => _analysisThrottle is { } throttle && (throttle.Slowed || throttle.Paused);

    /// <summary>Seconds the analysis of books took (0 when no book was analyzed)</summary>
    public double AnalysisSeconds
    {
        get
        {
            var from = Interlocked.Read(ref _analysisStart);
            if (from == 0)
            {
                return 0;
            }
            var to = Interlocked.Read(ref _analysisEnd);
            var end = EndTimestamp;
            return _clock.GetElapsedTime(from, to != 0 ? to : end != 0 ? end : _clock.GetTimestamp()).TotalSeconds;
        }
    }

    /// <summary>Book files found by the walk (adds up)</summary>
    public void FilesFound(int count)
    {
        Interlocked.Add(ref _filesFound, count);
        Changed();
    }

    /// <summary>The walk is over: the book files it found that the library scans</summary>
    public void SetFilesFound(int count)
    {
        Volatile.Write(ref _filesFound, count);
        Changed();
    }

    /// <summary>Book files compared with the database, and what that found</summary>
    public void Compared(int files, int added, int changed, int deleted)
    {
        Interlocked.Add(ref _filesCompared, files);
        Interlocked.Add(ref _added, added);
        Interlocked.Add(ref _changed, changed);
        Interlocked.Add(ref _deleted, deleted);
        Changed();
    }

    public void SeriesDeleted(int count)
    {
        Interlocked.Add(ref _seriesDeleted, count);
        Changed();
    }

    public void Errors(int count)
    {
        Interlocked.Add(ref _errors, count);
        Changed();
    }

    /// <summary>Discovery is over: <paramref name="total"/> books are analyzed now, by the workers of <paramref name="throttle"/></summary>
    public void StartAnalysis(int total, BackgroundThrottle? throttle)
    {
        _throttle = throttle;
        _analysisThrottle = throttle;
        Volatile.Write(ref _booksTotal, total);
        lock (_sampleLock)
        {
            // the speed is measured from here
            _sampleCount = 0;
            _sampleNext = 0;
            var now = _clock.GetTimestamp();
            Interlocked.Exchange(ref _analysisStart, now);
            AddSample(now);
        }
        SetPhase(ScanPhases.Analyzing);
    }

    /// <summary>
    /// One book analyzed (<paramref name="bytes"/>: its file size; <paramref name="error"/>: ERROR or UNSUPPORTED;
    /// <paramref name="ignored"/>: it is out of the catalogue now)
    /// </summary>
    public void BookDone(long bytes, bool error, bool ignored = false)
    {
        Interlocked.Add(ref _bytesDone, bytes);
        if (error)
        {
            Interlocked.Increment(ref _errors);
        }
        if (ignored)
        {
            Interlocked.Increment(ref _booksIgnored);
        }
        Interlocked.Increment(ref _booksDone);
        var now = _clock.GetTimestamp();
        if (_clock.GetElapsedTime(Volatile.Read(ref _lastSample), now) >= SampleInterval)
        {
            lock (_sampleLock)
            {
                if (_clock.GetElapsedTime(_lastSample, now) >= SampleInterval)
                {
                    AddSample(now);
                }
            }
        }
        Changed();
    }

    public void SetPhase(string phase)
    {
        var index = Array.IndexOf(PhaseNames, phase);
        if (Volatile.Read(ref _phase) == 2 && index != 2)
        {
            Interlocked.CompareExchange(ref _analysisEnd, _clock.GetTimestamp(), 0);
        }
        if (index >= 4)
        {
            Interlocked.CompareExchange(ref _endTimestamp, _clock.GetTimestamp(), 0);
            _throttle = null;
        }
        Volatile.Write(ref _phase, index);
        Changed();
    }

    /// <summary>Ends the task: <see cref="ScanPhases.Done"/> unless it already ended otherwise</summary>
    public void End(string phase = ScanPhases.Done)
    {
        if (Running)
        {
            SetPhase(phase);
        }
    }

    /// <summary>A conversion of the library is counted for this task from now on (queued after it, or moved over from the task before)</summary>
    internal void ConversionAttached(IRunningConversion conversion, bool running)
    {
        Interlocked.Increment(ref _conversionsQueued);
        Volatile.Write(ref _conversionsEnd, 0);
        if (running)
        {
            Interlocked.Increment(ref _conversionsRunning);
            StartConversion(conversion);
        }
        Changed();
    }

    /// <summary>A conversion counted here is counted for a newer task of the library from now on</summary>
    internal void ConversionDetached(bool running)
    {
        Interlocked.Decrement(ref _conversionsQueued);
        if (running)
        {
            Interlocked.Decrement(ref _conversionsRunning);
            Volatile.Write(ref _conversion, null);
        }
        if (Volatile.Read(ref _conversionsQueued) <= 0 && Interlocked.Read(ref _conversionsStart) != 0)
        {
            Volatile.Write(ref _conversionsEnd, _clock.GetTimestamp());
        }
        Changed();
    }

    /// <summary>A conversion counted here started</summary>
    internal void ConversionStarted(IRunningConversion conversion)
    {
        Interlocked.Increment(ref _conversionsRunning);
        StartConversion(conversion);
        Changed();
    }

    /// <summary>The running conversion counted here stopped without an end and waits again (the disk is full: it is tried again later)</summary>
    internal void ConversionStopped()
    {
        Interlocked.Decrement(ref _conversionsRunning);
        Volatile.Write(ref _conversion, null);
        Changed();
    }

    /// <summary>The running conversion counted here wrote another page (the next push shows it)</summary>
    internal void ConversionPagesChanged() => Changed();

    private void StartConversion(IRunningConversion conversion)
    {
        var now = _clock.GetTimestamp();
        Interlocked.CompareExchange(ref _conversionsStart, now, 0);
        Volatile.Write(ref _conversionsEnd, 0);
        Volatile.Write(ref _conversionStart, now);
        Volatile.Write(ref _conversion, conversion);
    }

    /// <summary>
    /// A conversion counted here ended: <paramref name="converted"/> true when it made a CBZ, false when it failed, null when there
    /// was nothing to do (converted meanwhile, superseded, or the cache share is full)
    /// </summary>
    internal void ConversionEnded(bool? converted)
    {
        var now = _clock.GetTimestamp();
        Volatile.Write(ref _conversion, null);
        if (converted == true && Volatile.Read(ref _conversionStart) is var started and not 0)
        {
            Interlocked.Add(ref _conversionTime, now - started);
        }
        Interlocked.Decrement(ref _conversionsRunning);
        if (Interlocked.Decrement(ref _conversionsQueued) <= 0)
        {
            Volatile.Write(ref _conversionsEnd, now);
        }
        if (converted == true)
        {
            Interlocked.Increment(ref _conversionsDone);
        }
        else if (converted == false)
        {
            Interlocked.Increment(ref _conversionsFailed);
        }
        Changed();
    }

    /// <summary>
    /// The barcode reading of the library starts or resumes, or a task checked where it stands: the counts become the library's
    /// whole stored state (<paramref name="counts"/>: every book searched so far, also by earlier tasks, plus those still to search),
    /// so a rescan, a moved file or a restart never starts them again from zero
    /// </summary>
    internal void BarcodesStarted(Persistence.IsbnSearchCounts counts)
    {
        Volatile.Write(ref _barcodesDone, counts.Done);
        Volatile.Write(ref _barcodesFound, counts.Found);
        Volatile.Write(ref _barcodesUpcs, counts.Upcs);
        Volatile.Write(ref _barcodesTotal, counts.Total);
        Changed();
    }

    /// <summary>
    /// One more book was searched for a barcode; <paramref name="found"/>: it had an ISBN barcode that was stored; <paramref name="upc"/>:
    /// without an ISBN, an issue UPC with its add-on
    /// </summary>
    internal void BarcodeDone(bool found, bool upc = false)
    {
        if (found)
        {
            Interlocked.Increment(ref _barcodesFound);
        }
        if (upc)
        {
            Interlocked.Increment(ref _barcodesUpcs);
        }
        Interlocked.Increment(ref _barcodesDone);
        Changed();
    }

    /// <summary>The OCR search of the library's imprint pages starts or resumes, or a task checked where it stands: like <see cref="BarcodesStarted"/></summary>
    internal void OcrStarted(Persistence.IsbnSearchCounts counts)
    {
        Volatile.Write(ref _ocrDone, counts.Done);
        Volatile.Write(ref _ocrFound, counts.Found);
        Volatile.Write(ref _ocrUpcs, counts.Upcs);
        Volatile.Write(ref _ocrTotal, counts.Total);
        Changed();
    }

    /// <summary>
    /// A new task of the library takes over the barcode and OCR counts of its last one (<paramref name="previous"/>) while the
    /// library still searches that way, so they stay in view until the search checks the stored state again
    /// </summary>
    internal void CarryIsbnSearches(ScanProgress previous, bool barcodes, bool ocr)
    {
        if (barcodes && Volatile.Read(ref previous._barcodesTotal) >= 0)
        {
            Volatile.Write(ref _barcodesDone, Volatile.Read(ref previous._barcodesDone));
            Volatile.Write(ref _barcodesFound, Volatile.Read(ref previous._barcodesFound));
            Volatile.Write(ref _barcodesUpcs, Volatile.Read(ref previous._barcodesUpcs));
            Volatile.Write(ref _barcodesTotal, Volatile.Read(ref previous._barcodesTotal));
        }
        if (ocr && Volatile.Read(ref previous._ocrTotal) >= 0)
        {
            Volatile.Write(ref _ocrDone, Volatile.Read(ref previous._ocrDone));
            Volatile.Write(ref _ocrFound, Volatile.Read(ref previous._ocrFound));
            Volatile.Write(ref _ocrUpcs, Volatile.Read(ref previous._ocrUpcs));
            Volatile.Write(ref _ocrTotal, Volatile.Read(ref previous._ocrTotal));
        }
    }

    /// <summary>
    /// A catch-up task of the library (<see cref="MaintenanceTasks"/>) starts or resumes with <paramref name="total"/> books to go
    /// through (done ones included: <paramref name="done"/>)
    /// </summary>
    internal void MaintenanceStarted(string task, int total, int done = 0)
    {
        Volatile.Write(ref _maintenanceDone, done);
        Volatile.Write(ref _maintenanceStartDone, done);
        Volatile.Write(ref _maintenanceTotal, total);
        Interlocked.Exchange(ref _maintenanceStart, _clock.GetTimestamp());
        _maintenance = task;
        Changed();
    }

    /// <summary>The books of the running catch-up task changed from outside (more were added, or one was done elsewhere)</summary>
    internal void MaintenanceCounts(int done, int total)
    {
        Volatile.Write(ref _maintenanceDone, done);
        Volatile.Write(ref _maintenanceTotal, total);
        Changed();
    }

    /// <summary>One more book of the running catch-up task is done</summary>
    internal void MaintenanceBookDone()
    {
        Interlocked.Increment(ref _maintenanceDone);
        Changed();
    }

    /// <summary>The catch-up task ended or gave way: it is no longer shown</summary>
    internal void MaintenanceEnded()
    {
        _maintenance = null;
        Volatile.Write(ref _maintenanceTotal, -1);
        Volatile.Write(ref _maintenanceDone, 0);
        Changed();
    }

    /// <summary>One more book was searched by OCR; <paramref name="found"/>: an ISBN was read and stored; <paramref name="upc"/>: without one, an issue UPC</summary>
    internal void OcrBookDone(bool found, bool upc = false)
    {
        if (found)
        {
            Interlocked.Increment(ref _ocrFound);
        }
        if (upc)
        {
            Interlocked.Increment(ref _ocrUpcs);
        }
        Interlocked.Increment(ref _ocrDone);
        Changed();
    }

    private void AddSample(long now)
    {
        _sampleTimes[_sampleNext] = now;
        _sampleBooks[_sampleNext] = Volatile.Read(ref _booksDone);
        _sampleBytes[_sampleNext] = Interlocked.Read(ref _bytesDone);
        _sampleNext = (_sampleNext + 1) % Samples;
        _sampleCount = Math.Min(_sampleCount + 1, Samples);
        Volatile.Write(ref _lastSample, now);
    }

    private void Changed()
    {
        Interlocked.Increment(ref _version);
        _tracker.OnChanged();
    }

    /// <summary>The progress now, with speed and ETA</summary>
    public ScanProgressInfo Snapshot()
    {
        var now = _clock.GetTimestamp();
        var (conversionsElapsed, perBook, conversionsEta, conversion) = ConversionTimes(now);
        var end = EndTimestamp;
        var phase = Phase;
        var running = Running;
        var done = Volatile.Read(ref _booksDone);
        var bytes = Interlocked.Read(ref _bytesDone);
        var total = Volatile.Read(ref _booksTotal);
        double? booksPerSecond = null, bytesPerSecond = null, eta = null;
        if (running && phase == ScanPhases.Analyzing && Rate(now, done, bytes) is { } rate)
        {
            (booksPerSecond, bytesPerSecond) = rate;
            if (total >= 0 && booksPerSecond > 0)
            {
                eta = Math.Max(0, total - done) / booksPerSecond.Value;
            }
        }
        else if (!running && done > 0)
        {
            // the average of the whole analysis
            var from = Interlocked.Read(ref _analysisStart);
            var to = Interlocked.Read(ref _analysisEnd);
            var seconds = from == 0 ? 0 : _clock.GetElapsedTime(from, to != 0 ? to : end).TotalSeconds;
            if (seconds > 0)
            {
                booksPerSecond = done / seconds;
                bytesPerSecond = bytes / seconds;
            }
        }
        var throttle = _throttle;
        var throttled = running && throttle is not null && throttle.Workers > 1 && throttle.Allowed < throttle.Workers;
        var reader = throttled ? throttle!.Reader : null;
        var elapsed = _clock.GetElapsedTime(_startTimestamp, end != 0 ? end : now);
        return new ScanProgressInfo(
            LibraryId, Kind, phase, running,
            Volatile.Read(ref _filesFound), Volatile.Read(ref _filesCompared),
            total >= 0 ? total : null, done,
            Volatile.Read(ref _added), Volatile.Read(ref _changed), Volatile.Read(ref _deleted), Volatile.Read(ref _seriesDeleted), Volatile.Read(ref _errors),
            bytes, StartedAt, end != 0 ? StartedAt + elapsed : null, Math.Round(elapsed.TotalSeconds, 1),
            Round(booksPerSecond), Round(bytesPerSecond), eta is { } e ? Math.Round(e) : null,
            throttled,
            Workers,
            Volatile.Read(ref _booksIgnored),
            Math.Max(0, Volatile.Read(ref _conversionsQueued) - Volatile.Read(ref _conversionsRunning)),
            Math.Max(0, Volatile.Read(ref _conversionsRunning)),
            Volatile.Read(ref _conversionsDone),
            Volatile.Read(ref _conversionsFailed),
            Volatile.Read(ref _barcodesTotal) is >= 0 and var barcodes ? barcodes : null,
            Volatile.Read(ref _barcodesDone),
            Volatile.Read(ref _barcodesFound))
        {
            ConversionBook = conversion?.Name,
            ConversionPagesDone = conversion?.PagesDone ?? 0,
            ConversionPagesTotal = conversion?.PagesTotal ?? 0,
            ConversionsElapsedSeconds = conversionsElapsed,
            ConversionSecondsPerBook = perBook,
            ConversionsEtaSeconds = conversionsEta,
            OcrTotal = Volatile.Read(ref _ocrTotal) is >= 0 and var ocr ? ocr : null,
            OcrDone = Volatile.Read(ref _ocrDone),
            OcrFound = Volatile.Read(ref _ocrFound),
            OcrUpcs = Volatile.Read(ref _ocrUpcs),
            BarcodesUpcs = Volatile.Read(ref _barcodesUpcs),
            Maintenance = _maintenance,
            MaintenanceDone = Volatile.Read(ref _maintenanceDone),
            MaintenanceTotal = _maintenance is not null && Volatile.Read(ref _maintenanceTotal) is >= 0 and var maintenance ? maintenance : null,
            MaintenanceEtaSeconds = MaintenanceEta(now),
            ThrottledByClient = reader?.Client,
            ThrottledByUser = reader?.User,
            ThrottledByAgent = reader?.Agent,
            ThrottledByRequest = reader?.Request,
            ThrottledByAddress = reader?.Address,
        };
    }

    /// <summary>The least time and books the running catch-up task needs before its speed makes an estimate</summary>
    private static readonly TimeSpan MaintenanceEtaAfter = TimeSpan.FromSeconds(10);

    private const int MaintenanceEtaAfterBooks = 3;

    /// <summary>
    /// Seconds until the running catch-up task is done at its average speed since it started or resumed (it starts over when it
    /// gives way to other work); null before <see cref="MaintenanceEtaAfter"/> and <see cref="MaintenanceEtaAfterBooks"/> books
    /// </summary>
    private double? MaintenanceEta(long now)
    {
        if (_maintenance is null || Volatile.Read(ref _maintenanceTotal) is not (> 0 and var total))
        {
            return null;
        }
        var done = Volatile.Read(ref _maintenanceDone);
        var since = done - Volatile.Read(ref _maintenanceStartDone);
        var elapsed = _clock.GetElapsedTime(Interlocked.Read(ref _maintenanceStart), now);
        if (since < MaintenanceEtaAfterBooks || elapsed < MaintenanceEtaAfter)
        {
            return null;
        }
        return Math.Round(Math.Max(0, total - done) * elapsed.TotalSeconds / since);
    }

    /// <summary>
    /// The conversions counted here: seconds from the first start until the last end (or now), the average seconds of a converted
    /// book, and the seconds left at that average (the running book by its pages written)
    /// </summary>
    private (double? Elapsed, double? PerBook, double? Eta, IRunningConversion? Conversion) ConversionTimes(long now)
    {
        var conversion = Volatile.Read(ref _conversion);
        var start = Interlocked.Read(ref _conversionsStart);
        if (start == 0)
        {
            return (null, null, null, conversion);
        }
        var end = Volatile.Read(ref _conversionsEnd);
        var elapsed = Math.Round(_clock.GetElapsedTime(start, end != 0 ? end : now).TotalSeconds, 1);
        var done = Volatile.Read(ref _conversionsDone);
        double? perBook = done > 0 ? Math.Round(Interlocked.Read(ref _conversionTime) / (double)_clock.TimestampFrequency / done, 1) : null;
        double? eta = null;
        var running = Math.Max(0, Volatile.Read(ref _conversionsRunning));
        var waiting = Math.Max(0, Volatile.Read(ref _conversionsQueued) - running);
        if (perBook is { } average && waiting + running > 0)
        {
            var current = conversion is { PagesTotal: > 0 } c ? average * Math.Max(0, 1 - (double)c.PagesDone / c.PagesTotal) : running * average;
            eta = Math.Round(waiting * average + current);
        }
        return (elapsed, perBook, eta, conversion);
    }

    /// <summary>Books and bytes per second since the oldest sample in the window (now counts as the newest)</summary>
    private (double Books, double Bytes)? Rate(long now, int done, long bytes)
    {
        lock (_sampleLock)
        {
            if (_sampleCount == 0)
            {
                return null;
            }
            // oldest first: take the first sample that is inside the window, else the newest one (nothing finished for a while)
            var newest = (_sampleNext - 1 + Samples) % Samples;
            var chosen = newest;
            for (var i = 0; i < _sampleCount; i++)
            {
                var index = (_sampleNext - _sampleCount + i + Samples) % Samples;
                if (_clock.GetElapsedTime(_sampleTimes[index], now) <= Window)
                {
                    chosen = index;
                    break;
                }
            }
            var span = _clock.GetElapsedTime(_sampleTimes[chosen], now);
            if (span < MinRateSpan)
            {
                return null;
            }
            var seconds = span.TotalSeconds;
            return ((done - _sampleBooks[chosen]) / seconds, (bytes - _sampleBytes[chosen]) / seconds);
        }
    }

    private static double? Round(double? value) => value is { } v ? Math.Round(v, 2) : null;
}

/// <summary>
/// Progress of library scans and analyses for admins (<c>GET /api/stripwolf/v1/tasks/progress</c>, the event
/// <c>StripWolfScanProgress</c>): the running task and the last finished one per library. Costs counters while a scan runs and
/// nothing else; <see cref="Changed"/> handlers must return at once (the event hub only sets a flag while nobody listens).
/// </summary>
public sealed class ScanProgressTracker(TimeProvider clock)
{
    /// <summary>Finished tasks are reported this long</summary>
    public static readonly TimeSpan KeepFinished = TimeSpan.FromDays(1);

    private readonly object _lock = new();
    private readonly Dictionary<string, ScanProgress> _byLibrary = new(StringComparer.Ordinal);

    /// <summary>Raised on every change of a tracked task (often: per book); handlers must return at once</summary>
    public event Action? Changed;

    /// <summary>
    /// Starts tracking a task of <paramref name="libraryId"/> (replacing its last one). The barcode and OCR counts of the last one
    /// are carried over when the library still searches that way (<paramref name="barcodes"/>, <paramref name="ocr"/>): they count
    /// the library's whole search, not one task.
    /// </summary>
    public ScanProgress Start(string libraryId, string kind, int workers, string phase = ScanPhases.Discovering, bool barcodes = false, bool ocr = false)
    {
        var progress = new ScanProgress(this, clock, libraryId, kind, workers, phase);
        lock (_lock)
        {
            if ((barcodes || ocr) && _byLibrary.GetValueOrDefault(libraryId) is { } previous)
            {
                progress.CarryIsbnSearches(previous, barcodes, ocr);
            }
            _byLibrary[libraryId] = progress;
        }
        OnChanged();
        return progress;
    }

    /// <summary>The task tracked for a library (running, or the last one finished), or null</summary>
    public ScanProgress? Find(string libraryId)
    {
        lock (_lock)
        {
            return _byLibrary.GetValueOrDefault(libraryId);
        }
    }

    /// <summary>Forgets a library (deleted)</summary>
    public void Remove(string libraryId)
    {
        lock (_lock)
        {
            _byLibrary.Remove(libraryId);
        }
    }

    /// <summary>A task is running</summary>
    public bool AnyRunning
    {
        get
        {
            lock (_lock)
            {
                return _byLibrary.Values.Any(progress => progress.Running);
            }
        }
    }

    /// <summary>The tracked tasks: running ones and those finished within <see cref="KeepFinished"/>, running first, then by start</summary>
    public List<ScanProgress> List()
    {
        var now = clock.GetTimestamp();
        lock (_lock)
        {
            var stale = _byLibrary.Values.Where(progress => !progress.Running && clock.GetElapsedTime(progress.EndTimestamp, now) > KeepFinished).ToList();
            foreach (var progress in stale)
            {
                _byLibrary.Remove(progress.LibraryId);
            }
            return _byLibrary.Values.OrderByDescending(progress => progress.Running).ThenByDescending(progress => progress.StartedAt).ToList();
        }
    }

    internal void OnChanged() => Changed?.Invoke();
}

/// <summary>The running conversion a <see cref="ScanProgress"/> shows: its book and pages written (read without a lock)</summary>
public interface IRunningConversion
{
    /// <summary>The book's name, "" until it is known</summary>
    string Name { get; }

    int PagesDone { get; }

    /// <summary>Pages of the book, 0 until the conversion read them</summary>
    int PagesTotal { get; }
}
