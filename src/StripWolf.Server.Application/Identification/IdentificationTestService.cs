using System.Diagnostics;

namespace StripWolf.Server.Application.Identification;

/// <summary>
/// Identification tests (docs/scan-speed.md, "Barcode and OCR test"): a sample of a library's analyzed books is searched for
/// barcodes and read by OCR exactly as the background searches do it (<see cref="Barcodes.BarcodeService"/>,
/// <see cref="OcrService"/>, the same workers through <see cref="BookSearchRunner"/>), once for every identification speed that
/// differs on this machine (<see cref="IdentificationTestPlan.Levels"/>) and once more with read-ahead at the speed it would
/// recommend, without storing anything. Every book is dropped from the operating system's file cache before each run, so every
/// run reads from the disk. One test runs at a time; it runs as a background task (<see cref="IdentificationTestTask"/>), so no
/// scan or search runs beside it, and like the searches it makes way for readers (a run they slowed is measured once more). The
/// latest test of each library is kept in memory.
/// </summary>
public sealed class IdentificationTestService(
    ILibraryRepository libraries,
    IScanRepository scans,
    IBookRepository books,
    Barcodes.BarcodeService barcodes,
    OcrService ocr,
    ITextRecognition engine,
    IComicFiles comicFiles,
    BookSearchRunner runner,
    BookReadAhead readAhead,
    IdentificationWorkers workers,
    BackgroundThreads background,
    ServerActivity activity,
    TaskQueue queue,
    StripWolfOptions options,
    TimeProvider clock,
    ILogger<IdentificationTestService> logger)
{
    /// <summary>Books per run when the admin does not say (a book takes seconds, so fewer than a scan test's)</summary>
    public const int DefaultSampleSize = 40;

    /// <summary>Fewest books per run</summary>
    public const int MinSampleSize = 5;

    /// <summary>Most books per run</summary>
    public const int MaxSampleSize = 500;

    private readonly object _lock = new();
    private readonly Dictionary<string, State> _byLibrary = new(StringComparer.Ordinal);

    /// <summary>The latest test of a library (queued, running or ended), null when none ran since the server started</summary>
    public IdentificationTest? Get(string libraryId)
    {
        lock (_lock)
        {
            return _byLibrary.GetValueOrDefault(libraryId)?.Snapshot();
        }
    }

    /// <summary>
    /// Queues a test of a library with <paramref name="sampleSize"/> books per run. Null when a test is queued or running already
    /// (of any library: two would share the processors and the disks).
    /// </summary>
    public IdentificationTest? Start(Library library, int sampleSize)
    {
        var size = Math.Clamp(sampleSize, MinSampleSize, MaxSampleSize);
        lock (_lock)
        {
            if (_byLibrary.Values.Any(test => test.Active))
            {
                return null;
            }
            var speed = IdentificationSpeeds.All.FirstOrDefault(known => string.Equals(known, options.IdentificationSpeed?.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? IdentificationSpeeds.Balanced;
            _byLibrary[library.Id] = new State(Guid.NewGuid().ToString("N"), library.Id, size, clock.GetUtcNow().UtcDateTime, speed, options.IdentificationReadAhead);
        }
        queue.Enqueue(new IdentificationTestTask(library.Id));
        logger.LogInformation("Identification test of library {Library} queued ({Books} books per run)", library.Name, size);
        return Get(library.Id);
    }

    /// <summary>Cancels the library's queued or running test; false when it has none</summary>
    public bool Cancel(string libraryId)
    {
        lock (_lock)
        {
            if (_byLibrary.GetValueOrDefault(libraryId) is not { Active: true } state)
            {
                return false;
            }
            state.Cancel(clock.GetUtcNow().UtcDateTime);
            return true;
        }
    }

    /// <summary>Forgets a library (deleted)</summary>
    public void Remove(string libraryId)
    {
        lock (_lock)
        {
            if (_byLibrary.Remove(libraryId, out var state))
            {
                state.Cancel(clock.GetUtcNow().UtcDateTime);
            }
        }
    }

    /// <summary>Runs the library's queued test (the background worker calls this for an <see cref="IdentificationTestTask"/>)</summary>
    public async Task RunAsync(string libraryId, CancellationToken cancellationToken)
    {
        State? state;
        lock (_lock)
        {
            state = _byLibrary.GetValueOrDefault(libraryId);
            if (state is null || state.Value != ScanTestStates.Queued)
            {
                return;
            }
            state.Value = ScanTestStates.Running;
            state.StartedAt = clock.GetUtcNow().UtcDateTime;
        }
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, state.Token);
        try
        {
            state.End(await RunAsync(state, cancel.Token), null, clock.GetUtcNow().UtcDateTime);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            state.End(ScanTestStates.Cancelled, null, clock.GetUtcNow().UtcDateTime);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "The identification test of library {LibraryId} failed", libraryId);
            state.End(ScanTestStates.Failed, ScanTestProblems.Error, clock.GetUtcNow().UtcDateTime);
        }
    }

    private async Task<string> RunAsync(State state, CancellationToken cancellationToken)
    {
        var library = await libraries.GetAsync(state.LibraryId, LibraryAccess.All, cancellationToken);
        if (library is null)
        {
            state.Problem = ScanTestProblems.LibraryGone;
            return ScanTestStates.Failed;
        }
        if (library.Unavailable || !Directory.Exists(library.Root))
        {
            state.Problem = ScanTestProblems.Unavailable;
            return ScanTestStates.Failed;
        }
        var sample = await SampleAsync(library, state.SampleSize, cancellationToken);
        if (sample.Count == 0)
        {
            state.Problem = ScanTestProblems.NoBooks;
            return ScanTestStates.Failed;
        }
        var withOcr = library.ImportOcrIsbn && engine.IsAvailable;
        state.Begin(sample.Count, withOcr, OperatingSystem.IsLinux());
        logger.LogInformation("Identification test of library {Library}: {Books} books per run{Ocr}", library.Name, sample.Count, withOcr ? "" : ", without OCR");

        var self = new IdentificationTestTask(library.Id);
        async Task<bool> MeasureAsync(string speed, int count, bool ahead)
        {
            var run = await MeasureOnceAsync(self, library, sample, speed, count, ahead, withOcr, state, cancellationToken);
            if (run is { Slowed: true })
            {
                // someone read meanwhile: once more, so the result compares with the others
                logger.LogInformation("Identification test of library {Library}: the {Speed} run was slowed down, measuring it again", library.Name, speed);
                run = await MeasureOnceAsync(self, library, sample, speed, count, ahead, withOcr, state, cancellationToken);
            }
            if (run is null)
            {
                return false;
            }
            state.AddRun(run);
            logger.LogInformation("Identification test of library {Library}: {Speed} ({Workers} books at the same time{Ahead}): barcodes {Barcodes:0.0} s, OCR {Ocr:0.0} s, {Rate:0.0} books a minute, peak {Memory:0} MB",
                library.Name, speed, count, ahead ? ", read-ahead" : "", run.BarcodeSeconds, run.OcrSeconds, run.BooksPerMinute ?? 0, run.PeakMemoryBytes / 1_000_000.0);
            return true;
        }

        foreach (var (speed, count) in IdentificationTestPlan.Levels(Environment.ProcessorCount))
        {
            if (!await MeasureAsync(speed, count, ahead: false))
            {
                state.Problem = ScanTestProblems.Interrupted;
                return ScanTestStates.Failed;
            }
        }
        if (OperatingSystem.IsLinux() && IdentificationTestPlan.Choose(state.Runs()) is { } chosen && !await MeasureAsync(chosen.Speed, chosen.Workers, ahead: true))
        {
            state.Problem = ScanTestProblems.Interrupted;
            return ScanTestStates.Failed;
        }
        if (IdentificationTestPlan.Recommend(state.Runs(), state.CurrentSpeed, state.CurrentReadAhead, Environment.ProcessorCount) is { } recommended)
        {
            state.Recommend(recommended.Speed, recommended.ReadAhead, recommended.GainPercent);
        }
        return ScanTestStates.Done;
    }

    /// <summary>
    /// The sample: up to <paramref name="size"/> analyzed books of the library spread evenly over its folders (every n-th book in
    /// path order), so it holds books of many series, sizes and formats
    /// </summary>
    private async Task<List<(string Id, string Path)>> SampleAsync(Library library, int size, CancellationToken cancellationToken)
    {
        var rows = (await scans.ListBookFilesAsync(library.Id, cancellationToken))
            .Where(row => !row.Deleted && row.MediaStatus == "READY")
            .OrderBy(row => row.Url, StringComparer.Ordinal)
            .ToList();
        var count = Math.Min(size, rows.Count);
        var picked = new List<(string, string)>(count);
        for (var i = 0; i < count; i++)
        {
            var row = rows[(int)((long)i * rows.Count / count)];
            if (await books.GetFileInfoAsync(row.Id, LibraryAccess.System, cancellationToken) is { Deleted: false, PageCount: > 0 } info
                && LibraryRoots.ResolveBookPath(info.Url, library) is { } path && File.Exists(path))
            {
                picked.Add((info.Id, path));
            }
        }
        return picked;
    }

    /// <summary>
    /// One run: the sample searched for barcodes and then read by OCR with <paramref name="count"/> books at the same time, nothing
    /// stored. Null when the run had to give way (other work is queued, or an admin paused the background work).
    /// </summary>
    private async Task<IdentificationTestRun?> MeasureOnceAsync(IdentificationTestTask self, Library library, List<(string Id, string Path)> sample, string speed,
        int count, bool ahead, bool withOcr, State state, CancellationToken cancellationToken)
    {
        // the image slots and the OCR's page turns follow the number measured, whatever the setting says
        using var measured = workers.Measure(count);
        var ocrCount = withOcr ? workers.OcrBooks : 0;
        foreach (var (_, path) in sample)
        {
            // every run reads from the disk
            comicFiles.ForgetCachedFile(path);
        }
        var ids = sample.ConvertAll(book => book.Id);
        Action<string>? next = ahead ? id => readAhead.Start(library, id) : null;
        int slowed = 0, found = 0, done = 0;
        var peak = Environment.WorkingSet;
        using var sampling = new CancellationTokenSource();
        var memory = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
            try
            {
                while (await timer.WaitForNextTickAsync(sampling.Token))
                {
                    peak = Math.Max(peak, Environment.WorkingSet);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, CancellationToken.None);
        var foundBooks = new HashSet<string>(StringComparer.Ordinal);
        void Done(string bookId, bool hit)
        {
            if (activity.IsInteractive)
            {
                Volatile.Write(ref slowed, 1);
            }
            if (hit)
            {
                lock (foundBooks)
                {
                    foundBooks.Add(bookId);
                }
            }
            state.BookDone(Interlocked.Increment(ref done));
        }
        var readers = new ITextReader?[Math.Max(1, ocrCount)];
        var buffers = new byte[]?[readers.Length];
        try
        {
            var cpu = Environment.CpuUsage.TotalTime;
            state.SetRunning(speed, ahead, IdentificationTestPhases.Barcodes);
            var watch = Stopwatch.StartNew();
            if (!await runner.RunAsync(self, ids, count, () => count, async (_, bookId, token) =>
                {
                    var (isbn, upc) = await barcodes.ScanAsync(library, bookId, token, store: false);
                    Done(bookId, isbn || upc);
                }, cancellationToken, next))
            {
                return null;
            }
            var barcodeSeconds = watch.Elapsed.TotalSeconds;
            double ocrSeconds = 0;
            // like the library's own OCR: only the books the barcode search identified nothing in
            List<string> unread;
            lock (foundBooks)
            {
                unread = ids.FindAll(id => !foundBooks.Contains(id));
            }
            if (ocrCount > 0 && unread.Count > 0)
            {
                done = 0;
                state.SetRunning(speed, ahead, IdentificationTestPhases.Ocr);
                var order = await ocr.PageOrderAsync(library.Id, cancellationToken);
                watch.Restart();
                // the models are loaded inside the measured time, as a run of the library loads them
                if (!await runner.RunAsync(self, unread, ocrCount, () => ocrCount, async (worker, bookId, token) =>
                    {
                        var reader = readers[worker] ??= await background.Run(engine.Load, token);
                        byte[] Buffer(int length) => buffers[worker] is { } pixels && pixels.Length >= length ? pixels : buffers[worker] = new byte[length];
                        var (isbn, upc, _) = await ocr.ScanAsync(reader, library.Root, bookId, order, token, null, Buffer, store: false);
                        Done(bookId, isbn || upc);
                        NativeHeap.Trim();
                    }, cancellationToken, next))
                {
                    return null;
                }
                ocrSeconds = watch.Elapsed.TotalSeconds;
            }
            var cpuSeconds = (Environment.CpuUsage.TotalTime - cpu).TotalSeconds;
            peak = Math.Max(peak, Environment.WorkingSet);
            lock (foundBooks)
            {
                found = foundBooks.Count;
            }
            return new IdentificationTestRun(speed, count, ocrCount, ahead, sample.Count, Math.Round(barcodeSeconds, 2), Math.Round(ocrSeconds, 2),
                Math.Round(cpuSeconds, 2), peak, found, Volatile.Read(ref slowed) != 0);
        }
        finally
        {
            sampling.Cancel();
            await memory;
            foreach (var reader in readers)
            {
                reader?.Dispose();
            }
            NativeHeap.Trim();
            foreach (var (_, path) in sample)
            {
                // a search that was cut short leaves its book in the cache
                comicFiles.ForgetCachedFile(path);
            }
        }
    }

    /// <summary>A test's state, changed under the service's lock or its own</summary>
    private sealed class State(string id, string libraryId, int sampleSize, DateTime queuedAt, string currentSpeed, bool currentReadAhead)
    {
        private readonly object _lock = new();
        private readonly CancellationTokenSource _cancel = new();
        private readonly List<IdentificationTestRun> _runs = [];
        private string? _runningSpeed;
        private bool _runningReadAhead;
        private string? _runningPhase;
        private int _runningDone;
        private string? _recommendedSpeed;
        private bool? _recommendedReadAhead;
        private double _gain;
        private DateTime? _endedAt;
        private int _sampleBooks;
        private bool _ocr;
        private bool _readAheadSupported;

        public string LibraryId { get; } = libraryId;
        public int SampleSize { get; } = sampleSize;
        public string CurrentSpeed { get; } = currentSpeed;
        public bool CurrentReadAhead { get; } = currentReadAhead;
        public string Value { get; set; } = ScanTestStates.Queued;
        public DateTime? StartedAt { get; set; }
        public string? Problem { get; set; }
        public CancellationToken Token => _cancel.Token;
        public bool Active => Value is ScanTestStates.Queued or ScanTestStates.Running;

        public void Begin(int books, bool ocr, bool readAheadSupported)
        {
            lock (_lock)
            {
                _sampleBooks = books;
                _ocr = ocr;
                _readAheadSupported = readAheadSupported;
            }
        }

        public void Cancel(DateTime now)
        {
            if (Value == ScanTestStates.Queued)
            {
                End(ScanTestStates.Cancelled, null, now);
            }
            _cancel.Cancel();
        }

        public void End(string state, string? problem, DateTime now)
        {
            lock (_lock)
            {
                if (!Active)
                {
                    return;
                }
                Value = state;
                Problem ??= problem;
                _endedAt = now;
                _runningSpeed = null;
                _runningPhase = null;
            }
        }

        public void SetRunning(string speed, bool readAhead, string phase)
        {
            lock (_lock)
            {
                _runningSpeed = speed;
                _runningReadAhead = readAhead;
                _runningPhase = phase;
                _runningDone = 0;
            }
        }

        public void BookDone(int done) => Volatile.Write(ref _runningDone, done);

        public void AddRun(IdentificationTestRun run)
        {
            lock (_lock)
            {
                _runs.Add(run);
                _runningSpeed = null;
                _runningPhase = null;
            }
        }

        public List<IdentificationTestRun> Runs()
        {
            lock (_lock)
            {
                return [.. _runs];
            }
        }

        public void Recommend(string speed, bool readAhead, double gain)
        {
            lock (_lock)
            {
                _recommendedSpeed = speed;
                _recommendedReadAhead = readAhead;
                _gain = gain;
            }
        }

        public IdentificationTest Snapshot()
        {
            lock (_lock)
            {
                return new IdentificationTest(id, LibraryId, Value, SampleSize, _sampleBooks, queuedAt, StartedAt, _endedAt, CurrentSpeed, CurrentReadAhead, _ocr,
                    _readAheadSupported, _runs.ToList(), _runningSpeed, _runningReadAhead, _runningPhase, Volatile.Read(ref _runningDone), _recommendedSpeed,
                    _recommendedReadAhead, _gain, Problem);
            }
        }
    }
}

/// <summary>Run the queued identification test of a library (<see cref="IdentificationTestService"/>); not kept over a restart</summary>
public sealed record IdentificationTestTask(string LibraryId) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => "identification-test:" + LibraryId;
}
