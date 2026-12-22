using StripWolf.Server.Application.Helpers;
using StripWolf.Server.Application.Identification;
using StripWolf.Server.Contracts.Admin;

namespace StripWolf.Server.HelperMode;

/// <summary>
/// The helper behind the page (docs/helpers.md): it is paired, told where the folders are, and then works until it is paused, stopped
/// or removed on its server. One change at a time; a change that matters to a running <see cref="HelperWorker"/> ends that run (its
/// books go back to the server) and starts another.
/// </summary>
internal sealed class HelperRunner(IServiceProvider services, IHelperServer server, HelperChoice choice, StripWolfOptions options, TimeProvider clock,
    ILogger<HelperRunner> logger) : BackgroundService
{
    private const string Pair = "PAIR", Folders = "FOLDERS", Run = "RUN";

    /// <summary>After a run that ended with an error</summary>
    private static readonly TimeSpan RunAgain = TimeSpan.FromMinutes(1);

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
    private string? _problem;
    private bool _paused;

    // guarded by _gate
    private CancellationTokenSource? _stop;
    private Task _running = Task.CompletedTask;

    public HelperStatusDto Status
    {
        get
        {
            lock (_state)
            {
                var progress = Total();
                var now = _worker?.Now ?? HelperNow.Nothing;
                var step = _settings is null ? Pair : _settings.Folders.Length == 0 ? Folders : Run;
                var otherVersion = step == Run && !_paused && _phase == HelperPhase.OtherVersion;
                return new HelperStatusDto(step, (_settings ?? _former)?.Server, Environment.MachineName, ServerVersion.Current,
                    step != Run ? null : _paused ? "PAUSED" : PhaseName(_phase), otherVersion ? _phaseText : null, _problem,
                    IdentificationWorkers.Known(options.IdentificationSpeed), progress.Holding, progress.Books, progress.Codes, progress.LeftToServer,
                    progress.Reading.Bytes, progress.Reading.FromServer, BooksPerMinute(progress), BytesPerSecond(progress), ReadingShare(progress),
                    [.. progress.Last.Select(book => new HelperSearchedDto(book.File, book.Code))],
                    [.. now.Searches.Select(search => search is null ? new HelperSearchDto("IDLE", null, null, 0)
                        : new HelperSearchDto(StepName(search.Step), search.File, now.Waiting?.FirstOrDefault(library => library.Id == search.LibraryId)?.Name, Math.Round(search.Time.TotalSeconds, 1)))],
                    now.Waiting is null ? null : [.. now.Waiting.Select(library => new HelperLibraryDto(library.Name, library.Barcodes, library.Texts))], PerMinute(progress));
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await ChangeAsync(() =>
        {
            lock (_state)
            {
                _settings = HelperSettings.Load(choice.Folder);
                HelperHost.SetSpeed(options, _settings?.Speed);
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
    public Task PairAsync(string? address, string? code, string? name, CancellationToken cancellationToken) => ChangeAsync(async () =>
    {
        lock (_state)
        {
            if (_settings is not null)
            {
                throw new ServiceException(ServiceError.Conflict, "Already paired with a server");
            }
            _problem = null;
        }
        if (string.IsNullOrWhiteSpace(address) || HelperPlaces.Normalize(address.Trim()) is not { } normalized)
        {
            SetProblem("ADDRESS");
            return;
        }
        if (string.IsNullOrWhiteSpace(code))
        {
            SetProblem("CODE");
            return;
        }
        try
        {
            var answer = await server.PairAsync(normalized, new HelperPairRequest(code.Trim(), string.IsNullOrWhiteSpace(name) ? Environment.MachineName : name.Trim()), cancellationToken);
            HelperFolderPair[] folders;
            lock (_state)
            {
                // removed there and paired again: the folders are where they were
                folders = _former?.Server == normalized ? _former.Folders : [];
            }
            Store(new HelperSettings(normalized, answer.Key, folders, IdentificationWorkers.Known(options.IdentificationSpeed)));
        }
        catch (HelperServerException exception)
        {
            logger.LogWarning("Not paired: {Reason}", exception.Message);
            SetProblem(exception.Problem switch
            {
                HelperServerProblem.NotAllowed => "CODE",
                HelperServerProblem.TooOld => "TOO_OLD",
                _ => "UNREACHABLE",
            });
        }
    }, cancellationToken);

    /// <summary>The server's folders and where they are here; one not answered yet comes with a proposal when there is one</summary>
    public async Task<HelperFolderDto[]> FoldersAsync(CancellationToken cancellationToken)
    {
        var settings = Paired();
        HelperFolders known;
        try
        {
            known = await server.FoldersAsync(new HelperConnection(settings.Server, settings.Key), cancellationToken);
        }
        catch (HelperServerException exception)
        {
            throw new ServiceException(ServiceError.BadGateway, exception.Message);
        }
        // a folder that is no library's, such as the one above them all, was given on the command line
        var libraries = known.Folders.DistinctBy(folder => folder.Path).ToArray();
        return await CheckAsync(settings.Folders.Where(pair => libraries.All(library => library.Path != pair.Server)).Select(pair => ((string?)null, pair.Server, (string?)pair.Local))
            .Concat(libraries.Select(library => ((string?)library.Library, library.Path, settings.Folders.FirstOrDefault(pair => pair.Server == library.Path)?.Local
                ?? HelperPlaces.Inside(library.Path, settings.Folders) ?? HelperPlaces.Beside(library.Path, settings.Folders)))), cancellationToken);
    }

    /// <summary>Takes the folders over when each that is given is there; the answer says which are not</summary>
    public async Task<HelperFolderDto[]> SetFoldersAsync(IReadOnlyList<HelperFolderDto> folders, CancellationToken cancellationToken)
    {
        Paired();
        if (folders.Count == 0 || folders.Any(folder => string.IsNullOrWhiteSpace(folder.Server)))
        {
            throw ServiceException.BadRequest("Folders of the server are missing");
        }
        // a path copied in the Windows Explorer comes in quotes
        var checkedFolders = await CheckAsync(folders.DistinctBy(folder => folder.Server).Select(folder => (folder.Library, folder.Server, folder.Local?.Trim().Trim('"'))), cancellationToken);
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

    public Task SetSpeedAsync(string? speed, CancellationToken cancellationToken)
    {
        if (speed is null || !IdentificationSpeeds.All.Contains(speed))
        {
            throw ServiceException.BadRequest("Unknown speed");
        }
        return ChangeAsync(() =>
        {
            Store(Paired() with { Speed = speed });
            HelperHost.SetSpeed(options, speed);
            return Task.CompletedTask;
        }, cancellationToken);
    }

    /// <summary>Until <see cref="ResumeAsync"/> or the next start of the program; the books at hand go back to the server</summary>
    public Task PauseAsync(CancellationToken cancellationToken) => SetPausedAsync(true, cancellationToken);

    public Task ResumeAsync(CancellationToken cancellationToken) => SetPausedAsync(false, cancellationToken);

    /// <summary>Helps no more: the server forgets this helper (when it can be reached), the program forgets the server and is one itself at the next start</summary>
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
                logger.LogWarning("The server could not be told that this helper left, remove it on its page \"Helpers\": {Reason}", exception.Message);
            }
        }
        HelperSettings.Delete(choice.Folder);
        choice.BeServer();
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
            var worker = services.GetRequiredService<HelperWorker>();
            worker.PhaseChanged += Enter;
            lock (_state)
            {
                settings = _settings!;
                _worker = worker;
            }
            try
            {
                await worker.RunAsync(new HelperConnection(settings.Server, settings.Key), new HelperFolderMap(settings.Folders), cancellationToken);
            }
            catch (HelperServerException exception) when (exception.Problem == HelperServerProblem.NotAllowed)
            {
                logger.LogWarning("{Reason}", exception.Message);
                HelperSettings.Delete(choice.Folder);
                lock (_state)
                {
                    (_settings, _former, _problem) = (null, settings, "REMOVED");
                }
                return;
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger.LogError(exception, "The helper stopped, it starts again in a while");
                lock (_state)
                {
                    _phase = HelperPhase.Unreachable;
                    _problem = exception is HelperServerException { Problem: HelperServerProblem.TooOld } ? "TOO_OLD" : null;
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                worker.PhaseChanged -= Enter;
                lock (_state)
                {
                    _done = Total() with { Holding = 0 };
                    _worker = null;
                }
            }
            if (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(RunAgain, clock, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private void Enter(HelperPhase phase, string? text)
    {
        lock (_state)
        {
            (_phase, _phaseText) = (phase, text);
            if (phase is HelperPhase.Working or HelperPhase.Waiting or HelperPhase.ServerPaused)
            {
                _problem = null;
            }
        }
        logger.LogInformation("{Phase} {Text}", phase, text);
    }

    private void Store(HelperSettings settings)
    {
        settings.Save(choice.Folder);
        lock (_state)
        {
            (_settings, _former, _problem) = (settings, null, null);
        }
    }

    private void SetProblem(string problem)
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
            return _settings ?? throw new ServiceException(ServiceError.Conflict, "Not paired with a server");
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
    private HelperMinuteDto[] PerMinute(HelperProgress now) =>
        [.. _minutes.Zip(_minutes.Skip(1).Select(minute => minute.Progress).Append(now),
            (minute, end) => new HelperMinuteDto(minute.Start, end.Books - minute.Progress.Books, end.Codes - minute.Progress.Codes, end.Reading.Bytes - minute.Progress.Reading.Bytes))];

    /// <summary>The part of the search time that went into waiting for pages, over the same minutes as the speed</summary>
    private double? ReadingShare(HelperProgress now) => _samples.TryPeek(out var first) && now.Time - first.Progress.Time is var time && time > TimeSpan.Zero
        ? Math.Clamp((now.Reading.Time - first.Progress.Reading.Time) / time, 0, 1)
        : null;

    /// <summary>Looks at every folder at the same time, not on the caller's thread: a network share that is off takes its time to say so</summary>
    private static Task<HelperFolderDto[]> CheckAsync(IEnumerable<(string? Library, string Server, string? Local)> folders, CancellationToken cancellationToken) =>
        Task.WhenAll(folders.Select(folder => Task.Run(() => new HelperFolderDto(folder.Library, folder.Server, folder.Local ?? "",
            folder.Local is { Length: > 0 } local && Path.IsPathFullyQualified(local) && Directory.Exists(local)), CancellationToken.None))).WaitAsync(cancellationToken);

    private static string StepName(HelperStep step) => step switch
    {
        HelperStep.Barcode => "BARCODE",
        HelperStep.Text => "TEXT",
        _ => "READING",
    };

    private static string PhaseName(HelperPhase phase) => phase switch
    {
        HelperPhase.Working => "WORKING",
        HelperPhase.Waiting => "WAITING",
        HelperPhase.ServerPaused => "SERVER_PAUSED",
        HelperPhase.Unreachable => "UNREACHABLE",
        HelperPhase.OtherVersion => "OTHER_VERSION",
        _ => "CONNECTING",
    };
}
