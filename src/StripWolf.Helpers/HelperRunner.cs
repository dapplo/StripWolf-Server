namespace StripWolf.Helpers;

/// <summary>
/// A helper as its page or window shows and controls it (docs/helpers.md): it is paired, told where the folders are, and then works
/// until it is paused, stopped or removed on its server. One change at a time; a change that matters to a running <see cref="HelperWorker"/> ends that run (its
/// books go back to the server) and starts another.
/// </summary>
public sealed class HelperRunner(IHelperServer server, IHelperProgram program, IHelperStore store, TimeProvider clock)
{
    /// <summary>After a run that ended with an error</summary>
    private static readonly TimeSpan RunAgain = TimeSpan.FromMinutes(1);

    /// <summary>How often <see cref="IHelperProgram.MayHelpAsync"/> is asked while it works: a laptop is carried to another network</summary>
    private static readonly TimeSpan AskProgram = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan Sample = TimeSpan.FromSeconds(20);

    /// <summary>Samples the speed is measured over: five minutes</summary>
    private const int Samples = 15;

    /// <summary>Every so many samples the graph gets a new column: a minute</summary>
    private const int SamplesPerMinute = 3;

    /// <summary>The columns of the graph: half an hour</summary>
    private const int Minutes = 30;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _state = new();
    private readonly Queue<(long Time, HelperProgress Progress)> _samples = new();

    /// <summary>What was done when each of the last minutes began</summary>
    private readonly Queue<(DateTime Start, HelperProgress Progress)> _minutes = new();

    // guarded by _state: written by the changes and by the running work, read by the page
    private HelperSettings? _settings;
    private HelperSettings? _former;
    private HelperProgress _done = HelperProgress.None;
    private HelperWorker? _worker;
    private HelperPhase _phase;
    private string? _phaseText;
    private HelperFit _fit;
    private HelperProblem? _problem;
    private bool _paused;

    // guarded by _gate
    private CancellationTokenSource? _stop;
    private Task _running = Task.CompletedTask;

    /// <summary>What it does at this moment; asked for as often as someone looks</summary>
    public HelperState State
    {
        get
        {
            lock (_state)
            {
                var progress = Total();
                var step = _settings is null ? HelperSetupStep.Pair : _settings.Folders.Length == 0 ? HelperSetupStep.Folders : HelperSetupStep.Run;
                var otherVersion = step == HelperSetupStep.Run && !_paused && _phase == HelperPhase.OtherVersion;
                return new HelperState(step, (_settings ?? _former)?.Server, step == HelperSetupStep.Run && !_paused ? _phase : null, step == HelperSetupStep.Run && _paused,
                    otherVersion ? _phaseText : null, otherVersion ? _fit : HelperFit.Same, _problem, program.Speed, progress, _worker?.Now ?? HelperNow.Nothing,
                    BooksPerMinute(progress), BytesPerSecond(progress), ReadingShare(progress), PerMinute(progress));
            }
        }
    }

    /// <summary>Keeps the helper until <paramref name="stoppingToken"/> is cancelled: it works whenever it is paired, knows the folders and is not paused. Once per object.</summary>
    public async Task RunAsync(CancellationToken stoppingToken)
    {
        await ChangeAsync(() =>
        {
            lock (_state)
            {
                _settings = store.Load();
                program.Speed = SearchSpeeds.Known(_settings?.Speed);
                _samples.Enqueue((clock.GetTimestamp(), HelperProgress.None));
                _minutes.Enqueue((clock.GetUtcNow().UtcDateTime, HelperProgress.None));
            }
            return Task.CompletedTask;
        }, stoppingToken);
        var samples = 0;
        using var timer = new PeriodicTimer(Sample, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                HelperProgress progress;
                lock (_state)
                {
                    progress = Total();
                    _samples.Enqueue((clock.GetTimestamp(), progress));
                    while (_samples.Count > Samples)
                    {
                        _samples.Dequeue();
                    }
                    if (++samples % SamplesPerMinute == 0)
                    {
                        _minutes.Enqueue((clock.GetUtcNow().UtcDateTime, progress));
                        while (_minutes.Count > Minutes)
                        {
                            _minutes.Dequeue();
                        }
                    }
                }
                if (progress.Holding > 0)
                {
                    KeepAwake.Now();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // the program ends
        }
        await _gate.WaitAsync(CancellationToken.None);
        try
        {
            await StopRunAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Pairs with a server; what went wrong is the state's problem</summary>
    /// <param name="address">The server's address (http or https, without a slash at the end), null when what was entered is none</param>
    /// <param name="code">The code from the server's page Helpers</param>
    /// <param name="name">How the server lists this computer, null: the computer's name</param>
    /// <param name="cancellationToken">Gives up</param>
    /// <exception cref="InvalidOperationException">Already paired.</exception>
    public Task PairAsync(string? address, string? code, string? name, CancellationToken cancellationToken) => ChangeAsync(async () =>
    {
        lock (_state)
        {
            if (_settings is not null)
            {
                throw new InvalidOperationException("Already paired with a server");
            }
            _problem = null;
        }
        if (address is null)
        {
            SetProblem(HelperProblem.Address);
            return;
        }
        if (string.IsNullOrWhiteSpace(code))
        {
            SetProblem(HelperProblem.Code);
            return;
        }
        try
        {
            var answer = await server.PairAsync(address, new HelperPairRequest(code.Trim(), string.IsNullOrWhiteSpace(name) ? Environment.MachineName : name.Trim()), cancellationToken);
            HelperFolderPair[] folders;
            lock (_state)
            {
                // removed there and paired again: the folders are where they were
                folders = _former?.Server == address ? _former.Folders : [];
            }
            Store(new HelperSettings(address, answer.Key, folders, program.Speed));
        }
        catch (HelperServerException exception)
        {
            program.LogWarning($"Not paired: {exception.Message}");
            SetProblem(exception.Problem switch
            {
                HelperServerProblem.NotAllowed => HelperProblem.Code,
                HelperServerProblem.TooOld => HelperProblem.TooOld,
                _ => HelperProblem.Unreachable,
            });
        }
    }, cancellationToken);

    /// <summary>The server's folders and where they are here; one not answered yet comes with a proposal when there is one</summary>
    /// <exception cref="InvalidOperationException">Not paired.</exception>
    /// <exception cref="HelperServerException">The server cannot be reached or does not know the helper.</exception>
    public async Task<HelperPlace[]> FoldersAsync(CancellationToken cancellationToken)
    {
        var settings = Paired();
        var known = await server.FoldersAsync(new HelperConnection(settings.Server, settings.Key), cancellationToken);
        // a folder that is no library's, such as the one above them all, was given on the command line
        var libraries = known.Folders.DistinctBy(folder => folder.Path).ToArray();
        return await CheckAsync(known, settings.Folders.Where(pair => libraries.All(library => library.Path != pair.Server)).Select(pair => ((string?)null, pair.Server, (string?)pair.Local))
            .Concat(libraries.Select(library => ((string?)library.Library, library.Path, settings.Folders.FirstOrDefault(pair => pair.Server == library.Path)?.Local
                ?? HelperPlaces.Inside(library.Path, settings.Folders) ?? HelperPlaces.Beside(library.Path, settings.Folders)))), cancellationToken);
    }

    /// <summary>Takes the folders over when each that is given is there and has comics of the server; the answer says which are not</summary>
    /// <exception cref="InvalidOperationException">Not paired.</exception>
    /// <exception cref="ArgumentException">A folder of the server is missing.</exception>
    public async Task<HelperPlace[]> SetFoldersAsync(IReadOnlyList<HelperPlace> folders, CancellationToken cancellationToken)
    {
        var settings = Paired();
        if (folders.Count == 0 || folders.Any(folder => string.IsNullOrWhiteSpace(folder.Server)))
        {
            throw new ArgumentException("Folders of the server are missing", nameof(folders));
        }
        HelperFolders known;
        try
        {
            known = await server.FoldersAsync(new HelperConnection(settings.Server, settings.Key), cancellationToken);
        }
        catch (HelperServerException)
        {
            // off at the moment: that a folder is there has to do
            known = new HelperFolders([]);
        }
        // a path copied in the Windows Explorer comes in quotes
        var checkedFolders = await CheckAsync(known, folders.DistinctBy(folder => folder.Server).Select(folder => (folder.Library, folder.Server, folder.Local?.Trim().Trim('"'))), cancellationToken);
        if (checkedFolders.All(folder => folder.Found || folder.Local is not { Length: > 0 }))
        {
            await ChangeAsync(() =>
            {
                Store(Paired() with { Folders = [.. checkedFolders.Select(folder => new HelperFolderPair(folder.Server, folder.Local ?? ""))] });
                return Task.CompletedTask;
            }, cancellationToken);
        }
        return checkedFolders;
    }

    /// <summary>Changes the speed to one of <see cref="SearchSpeeds"/></summary>
    /// <exception cref="InvalidOperationException">Not paired.</exception>
    /// <exception cref="ArgumentException">There is no such speed.</exception>
    public Task SetSpeedAsync(string? speed, CancellationToken cancellationToken)
    {
        if (speed is null || !SearchSpeeds.All.Contains(speed))
        {
            throw new ArgumentException("Unknown speed", nameof(speed));
        }
        return ChangeAsync(() =>
        {
            Store(Paired() with { Speed = speed });
            program.Speed = speed;
            return Task.CompletedTask;
        }, cancellationToken);
    }

    /// <summary>Until <see cref="ResumeAsync"/> or the next start of the program; the books at hand go back to the server</summary>
    public Task PauseAsync(CancellationToken cancellationToken) => SetPausedAsync(true, cancellationToken);

    public Task ResumeAsync(CancellationToken cancellationToken) => SetPausedAsync(false, cancellationToken);

    /// <summary>Starts over with what the program can do now: its text recognition was installed or removed (<see cref="IHelperProgram.CanReadText"/>)</summary>
    public Task RestartAsync(CancellationToken cancellationToken) => ChangeAsync(() => Task.CompletedTask, cancellationToken);

    /// <summary>Helps no more: the server forgets this helper (when it can be reached) and the program forgets the server</summary>
    public Task LeaveAsync(CancellationToken cancellationToken) => ChangeAsync(async () =>
    {
        HelperSettings? settings;
        lock (_state)
        {
            settings = _settings;
            _settings = _former = null;
            _problem = null;
        }
        if (settings is not null)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                await server.LeaveAsync(new HelperConnection(settings.Server, settings.Key), limit.Token);
            }
            catch (Exception exception) when (exception is HelperServerException or OperationCanceledException)
            {
                program.LogWarning($"The server could not be told that this helper left, remove it on its page \"Helpers\": {exception.Message}");
            }
        }
        store.Delete();
    }, cancellationToken);

    private Task SetPausedAsync(bool paused, CancellationToken cancellationToken) => ChangeAsync(() =>
    {
        Paired();
        lock (_state)
        {
            _paused = paused;
        }
        return Task.CompletedTask;
    }, cancellationToken);

    /// <summary>One change: the run ends first, and starts again when there is something to run after it</summary>
    private async Task ChangeAsync(Func<Task> change, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await StopRunAsync();
            try
            {
                await change();
            }
            finally
            {
                StartRun();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task StopRunAsync()
    {
        if (_stop is { } stop)
        {
            await stop.CancelAsync();
            await _running;
            stop.Dispose();
            _stop = null;
        }
    }

    private void StartRun()
    {
        lock (_state)
        {
            if (_settings is not { Folders.Length: > 0 } || _paused)
            {
                return;
            }
            _phase = HelperPhase.Connecting;
        }
        _stop = new CancellationTokenSource();
        var token = _stop.Token;
        _running = Task.Run(() => WorkAsync(token), CancellationToken.None);
    }

    /// <summary>Works until it is told to stop or the server does not know this helper any more; anything else is tried again</summary>
    private async Task WorkAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            HelperSettings settings;
            using var run = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var watch = Task.FromResult(false);
            var stopped = false;
            var worker = new HelperWorker(server, program, clock);
            worker.PhaseChanged += Enter;
            lock (_state)
            {
                settings = _settings!;
                _worker = worker;
            }
            try
            {
                while (!await program.MayHelpAsync(settings, cancellationToken))
                {
                    Enter(HelperPhase.NotAllowedHere, null);
                    await Task.Delay(AskProgram, clock, cancellationToken);
                }
                watch = StopWhenNotAllowedAsync(settings, run);
                await worker.RunAsync(new HelperConnection(settings.Server, settings.Key), new HelperFolderMap(settings.Folders), run.Token);
            }
            catch (HelperServerException exception) when (exception.Problem == HelperServerProblem.NotAllowed)
            {
                program.LogWarning(exception.Message);
                store.Delete();
                lock (_state)
                {
                    (_settings, _former, _problem) = (null, settings, HelperProblem.Removed);
                }
                return;
            }
            catch (OperationCanceledException) when (run.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                // not from this network
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                program.LogWarning("The helper stopped, it starts again in a while", exception);
                lock (_state)
                {
                    _phase = HelperPhase.Unreachable;
                    _problem = exception is HelperServerException { Problem: HelperServerProblem.TooOld } ? HelperProblem.TooOld : null;
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                worker.PhaseChanged -= Enter;
                await run.CancelAsync();
                stopped = await watch;
                lock (_state)
                {
                    _done = Total() with { Holding = 0 };
                    _worker = null;
                }
            }
            if (!stopped && !cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(RunAgain, clock, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    /// <summary>Ends <paramref name="run"/> as soon as the program may not help any more; false when the run ended by itself</summary>
    private async Task<bool> StopWhenNotAllowedAsync(HelperSettings settings, CancellationTokenSource run)
    {
        try
        {
            do
            {
                await Task.Delay(AskProgram, clock, run.Token);
            }
            while (await program.MayHelpAsync(settings, run.Token));
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception exception)
        {
            program.LogWarning("Whether to help from this network could not be found out", exception);
        }
        await run.CancelAsync();
        return true;
    }

    private void Enter(HelperPhase phase, string? text)
    {
        lock (_state)
        {
            (_phase, _phaseText, _fit) = (phase, text, _worker?.Fit ?? HelperFit.Same);
            if (phase is HelperPhase.Working or HelperPhase.Waiting or HelperPhase.ServerPaused or HelperPhase.ServerConverting)
            {
                _problem = null;
            }
        }
        program.LogDetail($"{phase} {text}");
    }

    private void Store(HelperSettings settings)
    {
        store.Save(settings);
        lock (_state)
        {
            (_settings, _former, _problem) = (settings, null, null);
        }
    }

    private void SetProblem(HelperProblem problem)
    {
        lock (_state)
        {
            _problem = problem;
        }
    }

    private HelperSettings Paired()
    {
        lock (_state)
        {
            return _settings ?? throw new InvalidOperationException("Not paired with a server");
        }
    }

    /// <summary>What every run since the start did</summary>
    private HelperProgress Total() => _worker?.Progress is { } now ? _done.Then(now) : _done;

    private double? BooksPerMinute(HelperProgress now) => _samples.TryPeek(out var first) && now.Books > first.Progress.Books && clock.GetElapsedTime(first.Time) is var time && time >= Sample
        ? (now.Books - first.Progress.Books) / time.TotalMinutes
        : null;

    /// <summary>The pages read, over the same minutes: unlike the books it says little about how large the comics are</summary>
    private double? BytesPerSecond(HelperProgress now) => _samples.TryPeek(out var first) && now.Reading.Bytes > first.Progress.Reading.Bytes && clock.GetElapsedTime(first.Time) is var time && time >= Sample
        ? (now.Reading.Bytes - first.Progress.Reading.Bytes) / time.TotalSeconds
        : null;

    /// <summary>What was done in each of the last minutes, the last one still counting</summary>
    private HelperMinute[] PerMinute(HelperProgress now) =>
        [.. _minutes.Zip(_minutes.Skip(1).Select(minute => minute.Progress).Append(now),
            (minute, end) => new HelperMinute(minute.Start, end.Books - minute.Progress.Books, end.Codes - minute.Progress.Codes, end.Reading.Bytes - minute.Progress.Reading.Bytes))];

    /// <summary>The part of the search time that went into waiting for pages, over the same minutes as the speed</summary>
    private double? ReadingShare(HelperProgress now) => _samples.TryPeek(out var first) && now.Time - first.Progress.Time is var time && time > TimeSpan.Zero
        ? Math.Clamp((now.Reading.Time - first.Progress.Reading.Time) / time, 0, 1)
        : null;

    /// <summary>Looks at every folder at the same time, not on the caller's thread: a network share that is off takes its time to say so</summary>
    private static Task<HelperPlace[]> CheckAsync(HelperFolders known, IEnumerable<(string? Library, string Server, string? Local)> folders, CancellationToken cancellationToken) =>
        Task.WhenAll(folders.Select(folder => Task.Run(() =>
        {
            var local = folder.Local ?? "";
            var exists = local.Length > 0 && Path.IsPathFullyQualified(local) && Directory.Exists(local);
            var samples = known.Folders.FirstOrDefault(library => library.Path == folder.Server)?.Samples ?? [];
            // a file counts only with the same size and time, as for the searches: a folder without any would never be read
            var isOther = exists && samples.Length > 0 && new HelperFolderMap([new HelperFolderPair(folder.Server, local)]) is var map && !samples.Any(sample => map.Find(sample) is not null);
            return new HelperPlace(folder.Library, folder.Server, local, exists && !isOther) { IsOther = isOther };
        }, CancellationToken.None))).WaitAsync(cancellationToken);
}
