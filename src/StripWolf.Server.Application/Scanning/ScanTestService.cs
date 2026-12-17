using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace StripWolf.Server.Application.Scanning;

/// <summary>
/// Scan tests (docs/scan-speed.md): a sample of a library's analyzed books is read and analyzed like a scan does (whole-file read or
/// hash, analysis, cover), once for every setting <see cref="ScanSettingSearch"/> picks, without storing anything. Every book is dropped
/// from the operating system's file cache before and after each read, so every run reads from the disk. One test runs at a time
/// (two would share the disks); it runs as a background task (<see cref="ScanTestTask"/>), so no scan reads at the same time, and
/// like a scan it makes way for readers (a run they slowed is measured once more). The latest test of each library is kept in
/// memory; every run is also added to the library's scan history.
/// <para>
/// A library that is not created yet can be tested too (<see cref="StartNew"/>): its settings come from the form, its sample from a
/// walk of its folders (every n-th book file in path order) instead of its analyzed books, and nothing goes into a history. The
/// latest such test is kept until the next one starts.
/// </para>
/// </summary>
public sealed class ScanTestService(
    ILibraryRepository libraries,
    IScanRepository scans,
    IBookRepository books,
    BookProcessor processor,
    IComicFiles comicFiles,
    BackgroundThreads background,
    IScanHistoryRepository history,
    TaskQueue queue,
    StripWolfOptions options,
    ServerActivity activity,
    BackgroundPause pause,
    IServiceProvider services,
    TimeProvider clock,
    ILogger<ScanTestService> logger)
{
    /// <summary>Books per run when the admin does not say</summary>
    public const int DefaultSampleSize = 100;

    /// <summary>Fewest books per run</summary>
    public const int MinSampleSize = 5;

    /// <summary>Most books per run</summary>
    public const int MaxSampleSize = 1000;

    /// <summary>Starts the key of a test of a library that is not created yet</summary>
    private const string NewPrefix = "new:";

    private readonly object _lock = new();
    private readonly Dictionary<string, State> _byLibrary = new(StringComparer.Ordinal);

    /// <summary>The latest test of a library (queued, running or ended), null when none ran since the server started</summary>
    public ScanTest? Get(string libraryId)
    {
        lock (_lock)
        {
            return _byLibrary.GetValueOrDefault(libraryId)?.Snapshot();
        }
    }

    /// <summary>
    /// Queues a test of a library with <paramref name="sampleSize"/> books per run. Null when a test is queued or running already
    /// (of any library: two would share the disks).
    /// </summary>
    public ScanTest? Start(Library library, int sampleSize) => Start(library.Id, null, library, sampleSize);

    /// <summary>
    /// Queues a test of a library that is not created yet: <paramref name="draft"/> holds its folders and settings as the form has
    /// them (its root and write folder checked like a new library's). Null when a test is queued or running already.
    /// </summary>
    public ScanTest? StartNew(Library draft, int sampleSize)
    {
        lock (_lock)
        {
            // only the latest test of a new library is kept
            foreach (var key in _byLibrary.Where(pair => pair.Key.StartsWith(NewPrefix, StringComparison.Ordinal) && !pair.Value.Active).Select(pair => pair.Key).ToList())
            {
                _byLibrary.Remove(key);
            }
        }
        var id = Guid.NewGuid().ToString("N");
        return Start(NewPrefix + id, id, draft with { Id = "", Name = string.IsNullOrWhiteSpace(draft.Name) ? draft.Root : draft.Name }, sampleSize);
    }

    /// <summary>The test of a library that is not created yet, by the test's id; null when it is unknown or a newer one replaced it</summary>
    public ScanTest? GetNew(string testId)
    {
        lock (_lock)
        {
            return _byLibrary.GetValueOrDefault(NewPrefix + testId)?.Snapshot();
        }
    }

    /// <summary>Cancels the queued or running test of a library that is not created yet; false when it has none</summary>
    public bool CancelNew(string testId) => Cancel(NewPrefix + testId);

    private ScanTest? Start(string key, string? id, Library library, int sampleSize)
    {
        var size = Math.Clamp(sampleSize, MinSampleSize, MaxSampleSize);
        State state;
        lock (_lock)
        {
            if (_byLibrary.Values.Any(test => test.Active))
            {
                return null;
            }
            state = new State(id ?? Guid.NewGuid().ToString("N"), library.Id, size, clock.GetUtcNow().UtcDateTime, ToValues(ScanSettings.For(library, options)))
            {
                Draft = id is null ? null : library,
            };
            _byLibrary[key] = state;
        }
        queue.Enqueue(new ScanTestTask(key));
        logger.LogInformation("Scan test of library {Library} queued ({Books} books per run)", library.Name, size);
        lock (_lock)
        {
            return _byLibrary.GetValueOrDefault(key)?.Snapshot();
        }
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

    /// <summary>Runs the library's queued test (the background worker calls this for a <see cref="ScanTestTask"/>)</summary>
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
            logger.LogError(exception, "The scan test of library {LibraryId} failed", libraryId);
            state.End(ScanTestStates.Failed, ScanTestProblems.Error, clock.GetUtcNow().UtcDateTime);
        }
    }

    private async Task<string> RunAsync(State state, CancellationToken cancellationToken)
    {
        var library = state.Draft ?? await libraries.GetAsync(state.LibraryId, LibraryAccess.All, cancellationToken);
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
        var sample = state.Draft is null
            ? await SampleAsync(library, state.SampleSize, cancellationToken)
            : await background.Run(() => SampleFiles(library, state.SampleSize, cancellationToken), cancellationToken);
        state.SetSample(sample.Count, sample.Sum(book => book.FileSize));
        if (sample.Count == 0)
        {
            state.Problem = ScanTestProblems.NoBooks;
            return ScanTestStates.Failed;
        }
        logger.LogInformation("Scan test of library {Library}: {Books} books, {Bytes} bytes per run", library.Name, sample.Count, state.SampleBytes);

        var search = new ScanSettingSearch(ScanSettings.For(library, options));
        while (search.Next() is var (step, settings))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (search.TryReuse(settings) is { } earlier)
            {
                state.AddRun(state.MeasuredWith(earlier.Settings) is { } measured
                    ? measured with { Step = step, Settings = ToValues(settings), Reused = true }
                    : new ScanTestRun(step, ToValues(settings), 0, state.Sample.Books, state.Sample.Bytes, 0, false, Reused: true));
                search.Record(settings, earlier.BytesPerSecond);
                continue;
            }
            state.SetRunning(ToValues(settings), step);
            var run = await MeasureAsync(library, sample, step, settings, state, cancellationToken);
            if (run.Slowed)
            {
                // readers or a conversion shared the disk: once more, so the result compares with the others
                logger.LogInformation("Scan test of library {Library}: run {Step} was slowed down, measuring it again", library.Name, step);
                state.SetRunning(ToValues(settings), step);
                run = await MeasureAsync(library, sample, step, settings, state, cancellationToken);
            }
            state.AddRun(run);
            if (state.Draft is null)
            {
                await RecordAsync(library, state, run, settings);
            }
            search.Record(settings, run.BytesPerSecond ?? 0);
            logger.LogInformation("Scan test of library {Library}: {Step} {Workers} workers, {Reads} reads, {Kb} KiB: {Seconds:0.0} s, {Rate:0.0} MB/s",
                library.Name, step, settings.Workers, settings.EffectiveDiskReads, settings.ReadKilobytes, run.Seconds, (run.BytesPerSecond ?? 0) / 1_000_000);
        }
        var (recommended, gain) = search.Recommendation();
        state.Recommend(ToValues(recommended), gain);
        return ScanTestStates.Done;
    }

    /// <summary>
    /// The sample: up to <paramref name="size"/> analyzed books of the library spread evenly over its folders (every n-th book in
    /// path order), so it holds books of many series and sizes
    /// </summary>
    private async Task<List<BookFileInfo>> SampleAsync(Library library, int size, CancellationToken cancellationToken)
    {
        var rows = (await scans.ListBookFilesAsync(library.Id, cancellationToken))
            .Where(row => !row.Deleted && row.MediaStatus == "READY")
            .OrderBy(row => row.Url, StringComparer.Ordinal)
            .ToList();
        var picked = new List<BookFileInfo>(Math.Min(size, rows.Count));
        var count = Math.Min(size, rows.Count);
        for (var i = 0; i < count; i++)
        {
            var row = rows[(int)((long)i * rows.Count / count)];
            if (await books.GetFileInfoAsync(row.Id, LibraryAccess.System, cancellationToken) is { Deleted: false } info)
            {
                picked.Add(info);
            }
        }
        return picked;
    }

    /// <summary>
    /// The sample of a library that is not created yet: up to <paramref name="size"/> book files the library would scan, found by a walk
    /// of its root and write folder (the scan's walk, its excluded folders and formats), every n-th in path order
    /// </summary>
    private List<BookFileInfo> SampleFiles(Library library, int size, CancellationToken cancellationToken)
    {
        var excluded = new HashSet<string>(LibraryWalkerOptions.Default.ExcludedDirectoryNames, StringComparer.OrdinalIgnoreCase);
        excluded.UnionWith(library.ScanDirectoryExclusions.Where(name => !string.IsNullOrWhiteSpace(name)));
        var walkerOptions = new LibraryWalkerOptions { ExcludedDirectoryNames = excluded, CollectArtwork = false };
        var files = new List<WalkedBook>();
        foreach (var folder in new[] { library.Root, library.WritePath })
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                continue;
            }
            var walk = comicFiles.Scan(folder, walkerOptions, cancellationToken);
            files.AddRange(walk.Series.SelectMany(series => series.Books).Concat(walk.OneShots)
                .Where(book => !book.FileName.StartsWith('.') && LibraryScanner.Accepts(library, book.FileName)));
        }
        files.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        var count = Math.Min(size, files.Count);
        var picked = new List<BookFileInfo>(count);
        for (var i = 0; i < count; i++)
        {
            var file = files[(int)((long)i * files.Count / count)];
            picked.Add(new BookFileInfo(file.Path, "", "", file.FileName, file.Path, file.Size, file.LastWriteUtc, "", "", "", 0, false));
        }
        return picked;
    }

    /// <summary>One run: the sample read and analyzed with <paramref name="settings"/>, timed from the first book to the last</summary>
    private async Task<ScanTestRun> MeasureAsync(Library library, List<BookFileInfo> sample, string step, ScanSettings settings, State state,
        CancellationToken cancellationToken)
    {
        var throttle = new BackgroundThrottle(activity, clock, settings.Workers, pause);
        using var diskReads = BookProcessor.CreateDiskReadLimit(settings);
        var conversions = services.GetService<Conversion.ConversionService>();
        var converting = 0;
        long bytes = 0, readTicks = 0, analysisTicks = 0, coverTicks = 0;
        var done = 0;
        var usage = Environment.CpuUsage;
        var cpu = usage.TotalTime;
        var kernel = usage.PrivilegedTime;
        var watch = Stopwatch.StartNew();
        await Parallel.ForEachAsync(sample, new ParallelOptions { MaxDegreeOfParallelism = settings.Workers, CancellationToken = cancellationToken },
            async (book, token) =>
            {
                using var turn = await throttle.EnterAsync(token);
                if (conversions is not null && conversions.QueueCounts().Running)
                {
                    Volatile.Write(ref converting, 1);
                }
                long read;
                try
                {
                    var measure = await processor.MeasureAsync(book, library, settings, diskReads, token);
                    read = measure.Bytes;
                    Interlocked.Add(ref readTicks, measure.Read.Ticks);
                    Interlocked.Add(ref analysisTicks, measure.Analysis.Ticks);
                    Interlocked.Add(ref coverTicks, measure.Cover.Ticks);
                }
                catch (Exception exception) when (!token.IsCancellationRequested)
                {
                    // like a scan: a book that cannot be read costs its time and the run goes on
                    logger.LogDebug(exception, "Scan test: book {BookId} could not be read", book.Id);
                    read = book.FileSize;
                }
                Interlocked.Add(ref bytes, read);
                state.BookDone(Interlocked.Increment(ref done));
            });
        watch.Stop();
        usage = Environment.CpuUsage;
        var cpuSeconds = (usage.TotalTime - cpu).TotalSeconds;
        var kernelSeconds = (usage.PrivilegedTime - kernel).TotalSeconds;
        var slowed = throttle.Slowed || throttle.Paused || Volatile.Read(ref converting) != 0;
        return new ScanTestRun(step, ToValues(settings), Math.Round(watch.Elapsed.TotalSeconds, 2), done, Interlocked.Read(ref bytes), Math.Round(cpuSeconds, 2), slowed,
            KernelSeconds: Math.Round(kernelSeconds, 2),
            ReadSeconds: Math.Round(TimeSpan.FromTicks(Interlocked.Read(ref readTicks)).TotalSeconds, 2),
            AnalysisSeconds: Math.Round(TimeSpan.FromTicks(Interlocked.Read(ref analysisTicks)).TotalSeconds, 2),
            CoverSeconds: Math.Round(TimeSpan.FromTicks(Interlocked.Read(ref coverTicks)).TotalSeconds, 2));
    }

    private async Task RecordAsync(Library library, State state, ScanTestRun run, ScanSettings settings)
    {
        try
        {
            var started = clock.GetUtcNow().UtcDateTime - TimeSpan.FromSeconds(run.Seconds);
            await history.AddAsync(new ScanHistoryEntry(0, library.Id, ScanKinds.Test, ScanOutcomes.Done, started, run.Seconds, 0, run.Books, run.Bytes, 0,
                run.Seconds, run.CpuSeconds, settings.Workers, settings.EffectiveDiskReads, settings.ReadKilobytes, library.HashFiles, run.Slowed,
                state.Id, run.Step), CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "A scan test run of library {Library} could not be added to its history", library.Name);
        }
    }

    /// <summary>The values as an admin sets them on the library: the reads in flight spelled out (a limit of the workers means none)</summary>
    private static ScanSettingValues ToValues(ScanSettings settings) => new(settings.Workers, settings.EffectiveDiskReads, settings.ReadKilobytes);

    /// <summary>A test's state, changed under the service's lock or its own</summary>
    private sealed class State(string id, string libraryId, int sampleSize, DateTime queuedAt, ScanSettingValues current)
    {
        private readonly object _lock = new();
        private readonly CancellationTokenSource _cancel = new();
        private readonly List<ScanTestRun> _runs = [];
        private readonly Dictionary<ScanSettingValues, ScanTestRun> _measured = [];
        private ScanSettingValues? _running;
        private string? _runningStep;
        private int _runningDone;
        private ScanSettingValues? _recommended;
        private double _gain;
        private DateTime? _endedAt;

        public string Id { get; } = id;
        public string LibraryId { get; } = libraryId;

        /// <summary>The library as the form has it, for a test of a library that is not created yet (its id is empty)</summary>
        public Library? Draft { get; init; }
        public int SampleSize { get; } = sampleSize;
        public string Value { get; set; } = ScanTestStates.Queued;
        public DateTime? StartedAt { get; set; }
        public string? Problem { get; set; }
        public (int Books, long Bytes) Sample { get; private set; }
        public long SampleBytes => Sample.Bytes;
        public CancellationToken Token => _cancel.Token;
        public bool Active => Value is ScanTestStates.Queued or ScanTestStates.Running;

        public void SetSample(int count, long bytes) => Sample = (count, bytes);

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
                _running = null;
                _runningStep = null;
            }
        }

        public void SetRunning(ScanSettingValues settings, string step)
        {
            lock (_lock)
            {
                _running = settings;
                _runningStep = step;
                _runningDone = 0;
            }
        }

        public void BookDone(int done) => Volatile.Write(ref _runningDone, done);

        public void AddRun(ScanTestRun run)
        {
            lock (_lock)
            {
                _runs.Add(run);
                if (!run.Reused)
                {
                    _measured[run.Settings] = run;
                }
                _running = null;
                _runningStep = null;
            }
        }

        private ScanTestRun? Find(ScanSettings settings)
        {
            lock (_lock)
            {
                return _measured.GetValueOrDefault(ToValues(settings));
            }
        }

        /// <summary>The run that measured <paramref name="settings"/> earlier in this test</summary>
        public ScanTestRun? MeasuredWith(ScanSettings settings) => Find(settings);

        public void Recommend(ScanSettingValues settings, double gain)
        {
            lock (_lock)
            {
                _recommended = settings;
                _gain = gain;
            }
        }

        public ScanTest Snapshot()
        {
            lock (_lock)
            {
                return new ScanTest(Id, LibraryId, Value, SampleSize, Sample.Books, Sample.Bytes, queuedAt, StartedAt, _endedAt, current, _runs.ToList(),
                    _running, _runningStep, Volatile.Read(ref _runningDone), _recommended, _gain, OperatingSystem.IsLinux(), Problem);
            }
        }
    }
}

/// <summary>Run the queued scan test of a library (<see cref="ScanTestService"/>); not kept over a restart</summary>
public sealed record ScanTestTask(string LibraryId) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => "scan-test:" + LibraryId;
}
