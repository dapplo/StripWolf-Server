using System.Collections.Concurrent;
using System.Threading.Channels;

namespace StripWolf.Server.Application.RemoteSync;

/// <summary>
/// Copies the books a remote Komga or StripWolf Server has and this server lacks into local libraries (docs/remote-sync.md). A run
/// lists the books of the remote libraries that are mapped to a local library, leaves out excluded series (by id or label) and every
/// book this server already has (the same file hash, the same ISBN, the same file name and size, or copied by an earlier run of the
/// remote), places each remaining series (a remembered placement, the local series of that name in the mapped library, or a new
/// series there; unclear ones wait for an admin's decision), then downloads the books one at a time into the write folders, at most
/// at the download speed limit, checks each file like an upload and adds it to the catalogue. One run at a time for the whole
/// server; remotes with a schedule run by themselves. A run starts only once this server's own scans, analysis, file hashing,
/// conversions and barcode and OCR searches are done and the background work is not paused, so it never downloads what a running scan is about to find. Every
/// run leaves a report.
/// </summary>
public sealed class RemoteSyncService(
    IRemoteSyncRepository repository,
    IRemoteServers servers,
    RemoteKeySealer sealer,
    ILibraryRepository libraries,
    UploadService uploads,
    TaskQueue tasks,
    BackgroundPause pause,
    SyncBandwidth bandwidth,
    ServerPaths paths,
    DiskSpace disk,
    StripWolfOptions options,
    TimeProvider clock,
    ILogger<RemoteSyncService> logger) : BackgroundService
{
    /// <summary>The schedules an admin can pick (hours; 0: by hand only)</summary>
    public static readonly IReadOnlyList<int> Schedules = [0, 1, 6, 12, 24, 168];

    /// <summary>Attempts per book download (a broken connection resumes where it stopped)</summary>
    public const int DownloadAttempts = 3;

    /// <summary>Prefix of the temp files of downloads in <c>DataPath/uploads</c></summary>
    public const string TempPrefix = "sync-";

    /// <summary>How often a queued run looks again whether the local scans and file work are done</summary>
    public static readonly TimeSpan LocalWorkPoll = TimeSpan.FromSeconds(5);

    private const int MaxNameLength = 100;
    private const int MaxLabelLength = 100;
    private const int MaxLabels = 50;

    private readonly Channel<long> _queue = Channel.CreateUnbounded<long>(new UnboundedChannelOptions { SingleReader = true });
    private readonly ConcurrentDictionary<string, LiveRun> _live = new(StringComparer.Ordinal);

    /// <summary>A queued or running run: its counters change while it runs</summary>
    private sealed class LiveRun(SyncRun run)
    {
        private readonly Lock _lock = new();
        private SyncRun _run = run;
        private SyncCurrentBook? _current;

        public CancellationTokenSource Cancel { get; } = new();

        public long Id => _run.Id;

        public SyncRun Run
        {
            get
            {
                lock (_lock)
                {
                    return _run with { Current = _current };
                }
            }
        }

        public void Update(Func<SyncRun, SyncRun> change)
        {
            lock (_lock)
            {
                _run = change(_run);
            }
        }

        public void SetCurrent(SyncCurrentBook? current)
        {
            lock (_lock)
            {
                _current = current;
            }
        }

        public void AddBytes(int bytes)
        {
            lock (_lock)
            {
                if (_current is { } current)
                {
                    _current = current with { Bytes = current.Bytes + bytes };
                }
            }
        }
    }

    // ----- remotes -----

    /// <summary>Every remote with its latest run (live while it runs), the next scheduled run and the number of excluded series</summary>
    public async Task<List<SyncRemoteOverview>> ListAsync(CancellationToken cancellationToken)
    {
        var remotes = await repository.ListRemotesAsync(cancellationToken);
        var latest = await repository.LatestRunsAsync(cancellationToken);
        var starts = await repository.LastRealRunStartsAsync(cancellationToken);
        var waiting = await repository.CountReviewsAsync(cancellationToken);
        var list = new List<SyncRemoteOverview>();
        foreach (var remote in remotes)
        {
            var last = _live.TryGetValue(remote.Id, out var live) ? live.Run : latest.GetValueOrDefault(remote.Id);
            var exclusions = (await repository.ListExclusionsAsync(remote.Id, cancellationToken)).Count;
            list.Add(new SyncRemoteOverview(remote, Seconds(last), NextRun(remote, starts), exclusions, waiting.GetValueOrDefault(remote.Id)));
        }
        return list;
    }

    public async Task<SyncRemoteOverview> GetAsync(string id, CancellationToken cancellationToken)
    {
        var remote = await repository.GetRemoteAsync(id, cancellationToken) ?? throw ServiceException.NotFound();
        var last = _live.TryGetValue(id, out var live) ? live.Run : (await repository.ListRunsAsync(id, null, 1, cancellationToken)).Content.FirstOrDefault();
        var starts = await repository.LastRealRunStartsAsync(cancellationToken);
        var exclusions = (await repository.ListExclusionsAsync(id, cancellationToken)).Count;
        var waiting = (await repository.CountReviewsAsync(cancellationToken)).GetValueOrDefault(id);
        return new SyncRemoteOverview(remote, Seconds(last), NextRun(remote, starts), exclusions, waiting);
    }

    /// <summary>When the remote's schedule runs it next (one interval after the last real run, or after it was added)</summary>
    private static DateTime? NextRun(SyncRemote remote, Dictionary<string, DateTime> starts) =>
        remote.ScheduleHours > 0 ? (starts.TryGetValue(remote.Id, out var last) ? last : remote.CreatedDate).AddHours(remote.ScheduleHours) : null;

    private SyncRun? Seconds(SyncRun? run) =>
        run is { StartedDate: { } started, EndedDate: null } ? run with { Seconds = Math.Round((clock.GetUtcNow().UtcDateTime - started).TotalSeconds, 1) } : run;

    public async Task<SyncRemote> CreateAsync(SyncRemoteRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.ApiKey))
        {
            throw ServiceException.BadRequest("apiKey is required");
        }
        var remote = await ValidateAsync(new SyncRemote(), request, cancellationToken);
        // the key is bound to the id, which the repository assigns: store a placeholder, then seal with the real id
        var created = await repository.AddRemoteAsync(remote with { KeyHint = RemoteKeySealer.Hint(request.ApiKey) }, [], cancellationToken);
        return await repository.UpdateRemoteAsync(created, sealer.Seal(created.Id, request.ApiKey.Trim()), saveLibraries: false, cancellationToken) ?? created;
    }

    public async Task<SyncRemote> UpdateAsync(string id, SyncRemoteRequest request, CancellationToken cancellationToken)
    {
        var current = await repository.GetRemoteAsync(id, cancellationToken) ?? throw ServiceException.NotFound();
        var remote = await ValidateAsync(current, request, cancellationToken);
        byte[]? sealedKey = null;
        if (!string.IsNullOrWhiteSpace(request.ApiKey))
        {
            sealedKey = sealer.Seal(id, request.ApiKey.Trim());
            remote = remote with { KeyHint = RemoteKeySealer.Hint(request.ApiKey.Trim()) };
        }
        var saveLibraries = request.Libraries is not null || request.ExcludedLibraryIds.Count > 0;
        return await repository.UpdateRemoteAsync(remote, sealedKey, saveLibraries, cancellationToken) ?? throw ServiceException.NotFound();
    }

    public async Task DeleteAsync(string id, CancellationToken cancellationToken)
    {
        if (_live.TryGetValue(id, out var live))
        {
            await live.Cancel.CancelAsync();
        }
        if (!await repository.DeleteRemoteAsync(id, cancellationToken))
        {
            throw ServiceException.NotFound();
        }
    }

    private async Task<SyncRemote> ValidateAsync(SyncRemote current, SyncRemoteRequest request, CancellationToken cancellationToken)
    {
        var name = request.Name?.Trim() ?? "";
        if (name.Length is 0 or > MaxNameLength)
        {
            throw ServiceException.BadRequest($"name must have 1 to {MaxNameLength} characters");
        }
        if (!RemoteKinds.All.Contains(request.Kind))
        {
            throw ServiceException.BadRequest("kind must be KOMGA or STRIPWOLF");
        }
        if (!PairingAddress.TryNormalize(request.Url, out var url, out var error))
        {
            throw ServiceException.BadRequest(error ?? "Invalid url");
        }
        if (request.ApiKey is { Length: > 512 })
        {
            throw ServiceException.BadRequest("apiKey is too long");
        }
        if (!Schedules.Contains(request.ScheduleHours))
        {
            throw ServiceException.BadRequest("scheduleHours must be one of " + string.Join(", ", Schedules));
        }
        string? libraryId = null;
        if (!string.IsNullOrWhiteSpace(request.LibraryId))
        {
            libraryId = (await TargetLibraryAsync(request.LibraryId, cancellationToken)).Id;
        }
        IReadOnlyList<SyncLibraryMap> maps;
        if (request.Libraries is { } requested)
        {
            if (requested.Count > 1000)
            {
                throw ServiceException.BadRequest("At most 1000 libraries");
            }
            var list = new List<SyncLibraryMap>();
            foreach (var map in requested.Where(map => !string.IsNullOrWhiteSpace(map.RemoteLibraryId) && map.RemoteLibraryId.Length <= 64).DistinctBy(map => map.RemoteLibraryId, StringComparer.Ordinal))
            {
                var local = string.IsNullOrWhiteSpace(map.LocalLibraryId) ? null : (await TargetLibraryAsync(map.LocalLibraryId, cancellationToken)).Id;
                var mapName = string.IsNullOrWhiteSpace(map.Name) ? map.RemoteLibraryId : map.Name.Trim();
                list.Add(new SyncLibraryMap(map.RemoteLibraryId, mapName.Length > 200 ? mapName[..200] : mapName, local, Decided: true));
            }
            maps = list;
        }
        else
        {
            // an older client: the stored mapping, with the listed remote libraries not synced
            var excluded = (request.ExcludedLibraryIds ?? []).Where(value => !string.IsNullOrWhiteSpace(value) && value.Length <= 64).Distinct(StringComparer.Ordinal).Take(1000).ToHashSet(StringComparer.Ordinal);
            maps = current.Libraries.Where(map => !excluded.Contains(map.RemoteLibraryId))
                .Concat(excluded.Select(id => new SyncLibraryMap(id, current.Libraries.FirstOrDefault(map => map.RemoteLibraryId == id)?.Name ?? id, null, true)))
                .Select(map => map with { Decided = true })
                .ToList();
        }
        var skipLabels = (request.SkipLabels ?? []).Select(NormalizeLabel).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        if (skipLabels.Count > MaxLabels)
        {
            throw ServiceException.BadRequest($"At most {MaxLabels} labels");
        }
        return current with
        {
            Name = name,
            Kind = request.Kind,
            Url = url,
            LibraryId = libraryId,
            ScheduleHours = request.ScheduleHours,
            Libraries = maps,
            KeepInTarget = request.KeepInTarget,
            ReviewAll = request.ReviewAll,
            SkipLabels = skipLabels,
            TagLabel = NormalizeLabel(request.TagLabel),
        };
    }

    /// <summary>A label as stored: trimmed, lower case (as shelves keep them); null for an empty one</summary>
    private static string? NormalizeLabel(string? label)
    {
        var trimmed = label?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }
        return trimmed.Length > MaxLabelLength ? throw ServiceException.BadRequest($"Labels have at most {MaxLabelLength} characters") : trimmed;
    }

    /// <summary>A local library books can be copied into (a write folder, or a writable root)</summary>
    private async Task<Library> TargetLibraryAsync(string id, CancellationToken cancellationToken)
    {
        var library = await libraries.GetAsync(id, LibraryAccess.All, cancellationToken)
            ?? throw ServiceException.BadRequest($"{id} is not a library");
        if (LibraryRoots.WriteFolder(library) is null)
        {
            throw new ServiceException(ServiceError.Conflict, $"The library {library.Name} is read-only: give it a write folder first");
        }
        return library;
    }

    /// <summary>
    /// Checks a remote before it is saved (or a saved one, with <paramref name="remoteId"/> and no key): reachable, the key works, the
    /// kind is right (a StripWolf Server added as Komga is refused). Returns the libraries it offers.
    /// </summary>
    public async Task<IReadOnlyList<RemoteLibraryChoice>> TestAsync(string kind, string url, string? apiKey, string? remoteId, CancellationToken cancellationToken)
    {
        if (!RemoteKinds.All.Contains(kind))
        {
            throw ServiceException.BadRequest("kind must be KOMGA or STRIPWOLF");
        }
        if (!PairingAddress.TryNormalize(url, out var normalized, out var error))
        {
            throw ServiceException.BadRequest(error ?? "Invalid url");
        }
        var key = apiKey?.Trim();
        if (string.IsNullOrEmpty(key))
        {
            key = remoteId is null ? null : await KeyOfAsync(remoteId, cancellationToken);
            if (key is null)
            {
                throw ServiceException.BadRequest("apiKey is required");
            }
        }
        var endpoint = new RemoteEndpoint(kind, normalized, key);
        await CheckKindAsync(endpoint, cancellationToken);
        var stored = remoteId is null ? null : await repository.GetRemoteAsync(remoteId, cancellationToken);
        return await ChoicesAsync(await servers.LibrariesAsync(endpoint, cancellationToken), stored?.Libraries ?? [], cancellationToken);
    }

    /// <summary>The libraries a saved remote offers, with their mapping and a suggestion for each</summary>
    public async Task<IReadOnlyList<RemoteLibraryChoice>> RemoteLibrariesAsync(string id, CancellationToken cancellationToken)
    {
        var endpoint = await EndpointAsync(id, cancellationToken);
        await CheckKindAsync(endpoint, cancellationToken);
        var remote = await repository.GetRemoteAsync(id, cancellationToken) ?? throw ServiceException.NotFound();
        return await ChoicesAsync(await servers.LibrariesAsync(endpoint, cancellationToken), remote.Libraries, cancellationToken);
    }

    private async Task<List<RemoteLibraryChoice>> ChoicesAsync(IReadOnlyList<RemoteLibrary> offered, IReadOnlyList<SyncLibraryMap> maps, CancellationToken cancellationToken)
    {
        var targets = (await libraries.ListAsync(LibraryAccess.All, cancellationToken))
            .Where(library => LibraryRoots.WriteFolder(library) is not null).Select(library => (library.Id, library.Name)).ToList();
        return offered.Select(library =>
        {
            var map = maps.FirstOrDefault(candidate => candidate.RemoteLibraryId == library.Id);
            return new RemoteLibraryChoice(library, map?.LocalLibraryId, map is not null, map?.Decided ?? false, RemoteSyncMatching.SuggestLibrary(library.Name, targets));
        }).ToList();
    }

    /// <summary>A page of a saved remote's series, each with whether it is excluded</summary>
    public async Task<(List<RemoteSeriesChoice> Content, string? Next)> RemoteSeriesAsync(string id, string? libraryId, string? search, string? cursor, CancellationToken cancellationToken)
    {
        var endpoint = await EndpointAsync(id, cancellationToken);
        var excluded = (await repository.ListExclusionsAsync(id, cancellationToken)).Select(exclusion => exclusion.SeriesId).ToHashSet(StringComparer.Ordinal);
        var page = await servers.SeriesAsync(endpoint, libraryId, search, cursor, cancellationToken);
        return (page.Content.Select(series => new RemoteSeriesChoice(series, excluded.Contains(series.Id))).ToList(), page.Next);
    }

    public async Task<List<SyncExclusion>> ExclusionsAsync(string id, CancellationToken cancellationToken)
    {
        _ = await repository.GetRemoteAsync(id, cancellationToken) ?? throw ServiceException.NotFound();
        return await repository.ListExclusionsAsync(id, cancellationToken);
    }

    public async Task ExcludeAsync(string id, IReadOnlyList<SyncExclusion> exclusions, CancellationToken cancellationToken)
    {
        _ = await repository.GetRemoteAsync(id, cancellationToken) ?? throw ServiceException.NotFound();
        if (exclusions.Count > 1000 || exclusions.Any(exclusion => string.IsNullOrWhiteSpace(exclusion.SeriesId) || exclusion.SeriesId.Length > 64))
        {
            throw ServiceException.BadRequest("series ids must be 1 to 64 characters, at most 1000 at a time");
        }
        await repository.AddExclusionsAsync(id, exclusions.Select(exclusion => exclusion with
        {
            Title = exclusion.Title.Length > 500 ? exclusion.Title[..500] : exclusion.Title,
            LibraryId = exclusion.LibraryId.Length > 64 ? "" : exclusion.LibraryId,
        }).ToList(), cancellationToken);
    }

    public async Task IncludeAsync(string id, IReadOnlyList<string> seriesIds, CancellationToken cancellationToken)
    {
        _ = await repository.GetRemoteAsync(id, cancellationToken) ?? throw ServiceException.NotFound();
        await repository.RemoveExclusionsAsync(id, seriesIds, cancellationToken);
    }

    // ----- series that wait, placements -----

    public async Task<List<SyncReview>> ReviewsAsync(string id, CancellationToken cancellationToken)
    {
        _ = await repository.GetRemoteAsync(id, cancellationToken) ?? throw ServiceException.NotFound();
        return await repository.ListReviewsAsync(id, cancellationToken);
    }

    /// <summary>
    /// An admin's decisions on waiting series: approve the suggestion, ignore (exclude) the series, or send its books to a chosen local
    /// series or into a new series of a chosen library. Decisions are remembered; the next run copies the books.
    /// </summary>
    public async Task DecideAsync(string id, IReadOnlyList<SyncReviewDecision> decisions, CancellationToken cancellationToken)
    {
        _ = await repository.GetRemoteAsync(id, cancellationToken) ?? throw ServiceException.NotFound();
        if (decisions.Count > 1000)
        {
            throw ServiceException.BadRequest("At most 1000 decisions at a time");
        }
        var waiting = (await repository.ListReviewsAsync(id, cancellationToken)).ToDictionary(review => review.SeriesId, StringComparer.Ordinal);
        Dictionary<string, LocalSeriesEntry>? local = null;
        foreach (var decision in decisions)
        {
            if (!SyncReviewActions.All.Contains(decision.Action))
            {
                throw ServiceException.BadRequest("action must be one of " + string.Join(", ", SyncReviewActions.All));
            }
            if (!waiting.TryGetValue(decision.SeriesId ?? "", out var review))
            {
                throw ServiceException.BadRequest($"The series {decision.SeriesId} does not wait for a decision");
            }
            switch (decision.Action)
            {
                case SyncReviewActions.Ignore:
                    await repository.AddExclusionsAsync(id, [new SyncExclusion(review.SeriesId, review.Title, review.LibraryId, default)], cancellationToken);
                    await repository.RemoveReviewsAsync(id, [review.SeriesId], cancellationToken);
                    break;
                case SyncReviewActions.Library:
                    var library = await TargetLibraryAsync(decision.LocalLibraryId ?? "", cancellationToken);
                    await repository.SetPlacementAsync(id, review.SeriesId, review.Title, null, library.Id, automatic: false, cancellationToken);
                    break;
                default:
                    var seriesId = decision.Action == SyncReviewActions.Series ? decision.LocalSeriesId : review.SuggestedSeriesId;
                    if (seriesId is null)
                    {
                        // approving "a new series in the mapped library"
                        await repository.SetPlacementAsync(id, review.SeriesId, review.Title, null, (await TargetLibraryAsync(review.TargetLibraryId, cancellationToken)).Id, automatic: false, cancellationToken);
                        break;
                    }
                    local ??= (await repository.LocalSeriesAsync(cancellationToken)).ToDictionary(entry => entry.Id, StringComparer.Ordinal);
                    var series = local.GetValueOrDefault(seriesId) ?? throw ServiceException.BadRequest($"{seriesId} is not a local series");
                    _ = await TargetLibraryAsync(series.LibraryId, cancellationToken);
                    await repository.SetPlacementAsync(id, review.SeriesId, review.Title, series.Id, null, automatic: false, cancellationToken);
                    break;
            }
        }
    }

    public async Task<List<SyncPlacement>> PlacementsAsync(string id, CancellationToken cancellationToken)
    {
        _ = await repository.GetRemoteAsync(id, cancellationToken) ?? throw ServiceException.NotFound();
        return await repository.ListPlacementsAsync(id, cancellationToken);
    }

    /// <summary>Forgets placements: the next run places those series again (and may ask again)</summary>
    public async Task ForgetPlacementsAsync(string id, IReadOnlyList<string> seriesIds, CancellationToken cancellationToken)
    {
        _ = await repository.GetRemoteAsync(id, cancellationToken) ?? throw ServiceException.NotFound();
        await repository.RemovePlacementsAsync(id, seriesIds.Where(value => !string.IsNullOrEmpty(value)).Take(1000).ToList(), cancellationToken);
    }

    // ----- runs -----

    /// <summary>Queues a run of the remote; when one is queued or running already, that one is returned</summary>
    public async Task<SyncRun> StartAsync(string id, string trigger, bool dryRun, CancellationToken cancellationToken)
    {
        var remote = await repository.GetRemoteAsync(id, cancellationToken) ?? throw ServiceException.NotFound();
        if (_live.TryGetValue(id, out var existing))
        {
            return existing.Run;
        }
        var run = await repository.AddRunAsync(new SyncRun
        {
            RemoteId = remote.Id,
            RemoteName = remote.Name,
            Trigger = trigger,
            State = SyncRunStates.Queued,
            DryRun = dryRun,
        }, cancellationToken);
        var live = new LiveRun(run);
        if (!_live.TryAdd(id, live))
        {
            // started at the same moment by someone else
            await repository.UpdateRunAsync(run with { State = SyncRunStates.Cancelled, EndedDate = clock.GetUtcNow().UtcDateTime, Error = "Already running" }, CancellationToken.None);
            return _live.TryGetValue(id, out existing) ? existing.Run : run;
        }
        _queue.Writer.TryWrite(run.Id);
        return run;
    }

    /// <summary>Stops the queued or running run of a remote; false when none is</summary>
    public async Task<bool> CancelAsync(string id)
    {
        if (!_live.TryGetValue(id, out var live))
        {
            return false;
        }
        await live.Cancel.CancelAsync();
        return true;
    }

    public async Task<SyncRunPage> RunsAsync(string? remoteId, long? before, int size, CancellationToken cancellationToken)
    {
        var page = await repository.ListRunsAsync(remoteId, before, size, cancellationToken);
        return page with { Content = page.Content.Select(Live).ToList() };
    }

    public async Task<(SyncRun Run, List<SyncRunBook> Books)> RunAsync(long id, CancellationToken cancellationToken)
    {
        var run = await repository.GetRunAsync(id, cancellationToken) ?? throw ServiceException.NotFound();
        return (Live(run), await repository.RunBooksAsync(id, cancellationToken));
    }

    private SyncRun Live(SyncRun run) =>
        _live.TryGetValue(run.RemoteId, out var live) && live.Id == run.Id ? Seconds(live.Run)! : run;

    // ----- settings -----

    public Task<SyncSettings> SettingsAsync(CancellationToken cancellationToken) => repository.GetSettingsAsync(cancellationToken);

    public async Task<SyncSettings> SaveSettingsAsync(SyncSettings settings, CancellationToken cancellationToken)
    {
        if (settings.DownloadBytesPerSecond < 0 || settings.UploadBytesPerSecond < 0)
        {
            throw ServiceException.BadRequest("Speed limits must be 0 (none) or more");
        }
        await repository.SaveSettingsAsync(settings with { SharedLibraryIds = settings.SharedLibraryIds.Distinct(StringComparer.Ordinal).ToList() }, cancellationToken);
        var saved = await repository.GetSettingsAsync(cancellationToken);
        bandwidth.Apply(saved);
        return saved;
    }

    // ----- the worker -----

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var interrupted = await repository.CancelInterruptedRunsAsync("The server stopped during the run", stoppingToken);
            if (interrupted > 0)
            {
                logger.LogInformation("{Count} sync runs were interrupted by the last stop", interrupted);
            }
            bandwidth.Apply(await repository.GetSettingsAsync(stoppingToken));
            while (!stoppingToken.IsCancellationRequested)
            {
                await QueueDueAsync(stoppingToken);
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                wait.CancelAfter(TimeSpan.FromMinutes(1));
                long runId;
                try
                {
                    runId = await _queue.Reader.ReadAsync(wait.Token);
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                    continue;
                }
                var live = _live.Values.FirstOrDefault(candidate => candidate.Id == runId);
                if (live is null)
                {
                    continue;
                }
                try
                {
                    await ExecuteRunAsync(live, stoppingToken);
                }
                finally
                {
                    _live.TryRemove(new KeyValuePair<string, LiveRun>(live.Run.RemoteId, live));
                    live.Cancel.Dispose();
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Queues the remotes whose schedule is due</summary>
    private async Task QueueDueAsync(CancellationToken cancellationToken)
    {
        try
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var starts = await repository.LastRealRunStartsAsync(cancellationToken);
            foreach (var remote in await repository.ListRemotesAsync(cancellationToken))
            {
                if (NextRun(remote, starts) is { } next && next <= now && !_live.ContainsKey(remote.Id))
                {
                    await StartAsync(remote.Id, SyncTriggers.Scheduled, dryRun: false, cancellationToken);
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Checking the sync schedules failed");
        }
    }

    private async Task ExecuteRunAsync(LiveRun live, CancellationToken stoppingToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, live.Cancel.Token);
        var cancellationToken = linked.Token;
        try
        {
            await WaitForLocalWorkAsync(live, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            live.Update(run => run with
            {
                State = SyncRunStates.Cancelled,
                EndedDate = clock.GetUtcNow().UtcDateTime,
                Error = stoppingToken.IsCancellationRequested ? "The server stopped before the run started" : "Cancelled",
                WaitingFor = null,
            });
            await repository.UpdateRunAsync(live.Run, CancellationToken.None);
            return;
        }
        live.Update(run => run with { State = SyncRunStates.Running, StartedDate = clock.GetUtcNow().UtcDateTime });
        string? error = null;
        var fatal = false;
        try
        {
            await repository.UpdateRunAsync(live.Run, CancellationToken.None);
            var remoteId = live.Run.RemoteId;
            var remote = await repository.GetRemoteAsync(remoteId, cancellationToken) ?? throw new RemoteException(RemoteErrors.NotFound, "The remote was deleted");
            var endpoint = await EndpointAsync(remoteId, cancellationToken);
            await CheckKindAsync(endpoint, cancellationToken);
            var localLibraries = (await libraries.ListAsync(LibraryAccess.System, cancellationToken)).ToDictionary(library => library.Id, StringComparer.Ordinal);
            // where each remote library goes: its mapping, or (new on the remote) the remote's library for unmapped ones
            var maps = await repository.SeeLibrariesAsync(remoteId, await servers.LibrariesAsync(endpoint, cancellationToken), cancellationToken);
            var targets = new Dictionary<string, Library>(StringComparer.Ordinal);
            var newLibraries = new List<string>();
            foreach (var map in maps)
            {
                var localId = map.Decided ? map.LocalLibraryId : remote.LibraryId;
                if (localId is null)
                {
                    if (!map.Decided)
                    {
                        newLibraries.Add(map.Name);
                    }
                    continue;
                }
                if (!localLibraries.TryGetValue(localId, out var local) || LibraryRoots.WriteFolder(local) is null || local.Unavailable)
                {
                    throw new ServiceException(ServiceError.Conflict, $"The library for {map.Name} is gone, has no write folder, or its folder is unavailable");
                }
                targets[map.RemoteLibraryId] = local;
            }
            live.Update(run => run with { NewLibraries = newLibraries });

            var excludedSeries = (await repository.ListExclusionsAsync(remoteId, cancellationToken)).Select(e => e.SeriesId).ToHashSet(StringComparer.Ordinal);
            var labels = remote.SkipLabels.Count == 0 ? [] : await servers.SeriesLabelsAsync(endpoint, targets.Keys.ToList(), cancellationToken);
            var skipLabels = remote.SkipLabels.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var copied = await repository.CopiedAsync(remoteId, cancellationToken);
            var keys = await repository.LocalBookKeysAsync(cancellationToken);
            var placer = new Placer(remote, localLibraries, await repository.LocalSeriesAsync(cancellationToken),
                (await repository.ListPlacementsAsync(remoteId, cancellationToken)).ToDictionary(placement => placement.SeriesId, StringComparer.Ordinal));
            var missing = new List<(RemoteBook Book, Placing Target)>();
            await foreach (var book in servers.BooksAsync(endpoint, targets.Keys.ToList(), cancellationToken))
            {
                if (!targets.TryGetValue(book.LibraryId, out var mapped))
                {
                    continue;
                }
                if (excludedSeries.Contains(book.SeriesId) || (labels.TryGetValue(book.SeriesId, out var seriesLabels) && seriesLabels.Any(skipLabels.Contains)))
                {
                    live.Update(run => run with { BooksSeen = run.BooksSeen + 1, BooksExcluded = run.BooksExcluded + 1 });
                }
                else if (copied.Contains(book.Id) || Has(keys, book))
                {
                    live.Update(run => run with { BooksSeen = run.BooksSeen + 1, BooksPresent = run.BooksPresent + 1 });
                }
                else
                {
                    Remember(keys, book);
                    var target = placer.Place(book, mapped);
                    var waits = target is null;
                    if (target is not null)
                    {
                        missing.Add((book, target));
                    }
                    live.Update(run => run with
                    {
                        BooksSeen = run.BooksSeen + 1,
                        BooksMissing = run.BooksMissing + 1,
                        BytesMissing = run.BytesMissing + book.Size,
                        BooksWaiting = run.BooksWaiting + (waits ? 1 : 0),
                    });
                }
            }
            live.Update(run => run with { SeriesWaiting = placer.Reviews.Count });
            await repository.ReplaceReviewsAsync(remoteId, placer.Reviews, CancellationToken.None);
            await repository.UpdateRunAsync(live.Run, CancellationToken.None);
            if (live.Run.DryRun)
            {
                await repository.AddRunBooksAsync(live.Id, missing.Select(item => new SyncRunBook(item.Book.Id, item.Book.SeriesTitle, item.Book.FileName, item.Book.Size, SyncBookResults.Missing, null, null)).ToList(), CancellationToken.None);
                return;
            }
            var temps = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (var (book, target) in missing)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await CopyBookAsync(live, remote, endpoint, book, target, temps, cancellationToken);
                }
            }
            finally
            {
                foreach (var temp in temps)
                {
                    TryDelete(temp);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            error = stoppingToken.IsCancellationRequested ? "The server stopped during the run" : "Cancelled";
        }
        catch (RemoteException exception)
        {
            error = $"{exception.Code}: {exception.Message}";
            fatal = true;
        }
        catch (ServiceException exception)
        {
            error = exception.Message;
            fatal = true;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Sync run {Run} failed", live.Id);
            error = exception.Message;
            fatal = true;
        }
        finally
        {
            live.SetCurrent(null);
            var cancelled = !fatal && error is not null;
            live.Update(run => run with
            {
                EndedDate = clock.GetUtcNow().UtcDateTime,
                State = cancelled ? SyncRunStates.Cancelled : fatal ? SyncRunStates.Failed : run.BooksFailed > 0 ? SyncRunStates.Partial : SyncRunStates.Done,
                Error = error ?? run.Error,
            });
            await repository.UpdateRunAsync(live.Run, CancellationToken.None);
            var done = live.Run;
            logger.LogInformation("Sync run {Run} of {Remote} ended {State}: {Seen} books seen, {Missing} missing, {Copied} copied ({Bytes} bytes), {Failed} failed",
                done.Id, done.RemoteName, done.State, done.BooksSeen, done.BooksMissing, done.BooksCopied, done.BytesCopied, done.BooksFailed);
        }
    }

    /// <summary>
    /// Waits while this server scans, analyses, hashes, converts or searches pages for ISBNs (barcodes, OCR), or the background work is
    /// paused: a run during that work would miss the books a scan has not found, hashed or read the ISBN of yet and download them
    /// again (the ISBN catalogue lookup is not waited for: it finds no ISBNs)
    /// </summary>
    private async Task WaitForLocalWorkAsync(LiveRun live, CancellationToken cancellationToken)
    {
        while (true)
        {
            var reason = pause.IsPaused ? SyncWaitReasons.Paused : tasks.HasFileWork ? SyncWaitReasons.LocalWork : null;
            if (live.Run.WaitingFor != reason)
            {
                if (reason is not null)
                {
                    logger.LogInformation("Sync run {Run} of {Remote} waits: {Reason}", live.Id, live.Run.RemoteName, reason);
                }
                live.Update(run => run with { WaitingFor = reason });
            }
            if (reason is null)
            {
                return;
            }
            await Task.Delay(LocalWorkPoll, clock, cancellationToken);
        }
    }

    /// <summary>Downloads one book and stores it; a book-level failure is recorded and the run goes on, a fatal one ends the run</summary>
    private async Task CopyBookAsync(LiveRun live, SyncRemote remote, RemoteEndpoint endpoint, RemoteBook book, Placing target, HashSet<string> temps, CancellationToken cancellationToken)
    {
        var temp = Path.Join(paths.UploadsPath, $"{TempPrefix}{live.Id}-{Guid.NewGuid():N}.part");
        temps.Add(temp);
        live.SetCurrent(new SyncCurrentBook(book.SeriesTitle, book.FileName, 0, book.Size));
        try
        {
            CheckSpace(target.Library, book.Size);
            await DownloadAsync(live, endpoint, book, temp, cancellationToken);
            // Komga hashes the same way (XXH3-128), but only a StripWolf hash is checked: a mismatch must not block a Komga sync
            var hash = endpoint.Kind == RemoteKinds.StripWolf && book.Hash.Length == 32 ? book.Hash : null;
            var (bookId, seriesId) = await uploads.StoreSyncedAsync(target.Library, target.Folder, target.SeriesUrl, book.FileName, temp, book.Size, hash, cancellationToken);
            await repository.AddCopiedAsync(live.Run.RemoteId, book.Id, book.Hash, bookId, CancellationToken.None);
            if (!book.Oneshot)
            {
                // later books of the series follow this one, even when names change on either side
                await repository.SetPlacementAsync(remote.Id, book.SeriesId, book.SeriesTitle, seriesId, null, automatic: true, CancellationToken.None);
                if (remote.TagLabel is { } label)
                {
                    await repository.TagNewSeriesAsync(seriesId, label, CancellationToken.None);
                }
            }
            live.Update(run => run with { BooksCopied = run.BooksCopied + 1, BytesCopied = run.BytesCopied + book.Size });
            await repository.AddRunBooksAsync(live.Id, [new SyncRunBook(book.Id, book.SeriesTitle, book.FileName, book.Size, SyncBookResults.Copied, null, bookId)], CancellationToken.None);
        }
        catch (Exception exception) when (exception is ServiceException { Status: not 507 } || exception is RemoteException { IsFatal: false })
        {
            live.Update(run => run with { BooksFailed = run.BooksFailed + 1 });
            await repository.AddRunBooksAsync(live.Id, [new SyncRunBook(book.Id, book.SeriesTitle, book.FileName, book.Size, SyncBookResults.Failed, exception.Message, null)], CancellationToken.None);
            logger.LogInformation("Sync run {Run}: {File} was not copied: {Reason}", live.Id, book.FileName, exception.Message);
        }
        finally
        {
            TryDelete(temp);
            temps.Remove(temp);
            live.SetCurrent(null);
        }
    }

    private async Task DownloadAsync(LiveRun live, RemoteEndpoint endpoint, RemoteBook book, string temp, CancellationToken cancellationToken)
    {
        if (book.Size <= 0)
        {
            // the free-space check and the download bound both go by the size the remote lists
            throw new RemoteException(RemoteErrors.BadAnswer, "The remote lists no size for this file");
        }
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var offset = File.Exists(temp) ? new FileInfo(temp).Length : 0;
                if (offset >= book.Size && book.Size > 0)
                {
                    offset = 0;
                }
                using var download = await servers.OpenFileAsync(endpoint, book.Id, offset, cancellationToken);
                var fileOptions = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.Asynchronous };
                if (!OperatingSystem.IsWindows())
                {
                    fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                }
                await using var file = new FileStream(temp, fileOptions);
                file.SetLength(download.Offset);
                file.Position = download.Offset;
                live.SetCurrent(new SyncCurrentBook(book.SeriesTitle, book.FileName, download.Offset, book.Size));
                // never more than the listed size: the free-space check went by it, and a remote must not be able to fill the disk
                var received = download.Offset;
                await SyncBandwidth.CopyAsync(download.Content, file, bandwidth.Download, bytes =>
                {
                    live.AddBytes(bytes);
                    received += bytes;
                    if (received > book.Size)
                    {
                        throw new RemoteException(RemoteErrors.BadAnswer, $"The remote sends more than the {book.Size} bytes it listed for this file");
                    }
                }, cancellationToken);
                await file.FlushAsync(cancellationToken);
                if (file.Length < book.Size)
                {
                    throw new IOException($"The download ended after {file.Length} of {book.Size} bytes");
                }
                return;
            }
            catch (Exception exception) when (attempt < DownloadAttempts && !cancellationToken.IsCancellationRequested
                && exception is IOException or HttpRequestException or RemoteException { Code: RemoteErrors.Unreachable or RemoteErrors.Http })
            {
                logger.LogInformation("Sync run {Run}: download of {File} broke ({Reason}), resuming", live.Id, book.FileName, exception.Message);
                await Task.Delay(TimeSpan.FromSeconds(2 << attempt), clock, cancellationToken);
            }
            catch (IOException exception) when (!cancellationToken.IsCancellationRequested)
            {
                throw new RemoteException(RemoteErrors.Http, exception.Message, exception);
            }
        }
    }

    private void CheckSpace(Library library, long size)
    {
        var needed = size + Math.Max(0, options.UploadReserveBytes);
        if (disk.Available(paths.UploadsPath) < needed || disk.Available(LibraryRoots.WriteFolder(library) ?? library.Root) < needed)
        {
            throw new ServiceException(ServiceError.InsufficientStorage, "Not enough free disk space: the sync stopped");
        }
    }

    /// <summary>Where a missing book goes: a library, and a local series to join (its url) or a series folder name</summary>
    internal sealed record Placing(Library Library, string? SeriesUrl, string? Folder);

    /// <summary>
    /// Places the missing books of one run, series by series (docs/remote-sync.md, "Where books go"): a remembered placement first;
    /// one-shots into the mapped library; else the local series of the same name in the mapped library, or a new series there when no
    /// local series has that name. A series that matches series in other libraries, or several, waits for a decision
    /// (<see cref="Reviews"/>), as does every new one with <see cref="SyncRemote.ReviewAll"/>. With <see cref="SyncRemote.KeepInTarget"/>
    /// other libraries are never looked at.
    /// </summary>
    internal sealed class Placer(SyncRemote remote, Dictionary<string, Library> libraries, IEnumerable<LocalSeriesEntry> localSeries, Dictionary<string, SyncPlacement> placements)
    {
        private readonly RemoteSyncMatching.SeriesIndex _index = new(localSeries);
        private readonly Dictionary<string, LocalSeriesEntry> _byId = localSeries.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        private readonly Dictionary<string, Placing?> _decided = new(StringComparer.Ordinal);
        private readonly Dictionary<string, SyncReview> _reviews = new(StringComparer.Ordinal);

        public List<SyncReview> Reviews => [.. _reviews.Values];

        /// <summary>Where the book goes; null: its series waits for a decision (counted in <see cref="Reviews"/>)</summary>
        public Placing? Place(RemoteBook book, Library mapped)
        {
            var folder = string.IsNullOrWhiteSpace(book.Folder) ? book.SeriesTitle : book.Folder;
            if (book.Oneshot)
            {
                return new Placing(mapped, null, null);
            }
            if (!_decided.TryGetValue(book.SeriesId, out var placing))
            {
                placing = Decide(book, mapped, folder);
                _decided[book.SeriesId] = placing;
            }
            if (placing is null && _reviews.TryGetValue(book.SeriesId, out var review))
            {
                _reviews[book.SeriesId] = review with { Books = review.Books + 1, Bytes = review.Bytes + book.Size };
            }
            return placing;
        }

        private Placing? Decide(RemoteBook book, Library mapped, string folder)
        {
            if (placements.TryGetValue(book.SeriesId, out var placement))
            {
                if (placement.LocalSeriesId is { } seriesId && _byId.TryGetValue(seriesId, out var series) && libraries.TryGetValue(series.LibraryId, out var seriesLibrary))
                {
                    return new Placing(seriesLibrary, series.Url, folder);
                }
                if (placement.LocalSeriesId is null && placement.LocalLibraryId is { } libraryId && libraries.TryGetValue(libraryId, out var library))
                {
                    return new Placing(library, null, folder);
                }
            }
            var candidates = _index.Find(book.SeriesTitle, book.Folder);
            var inMapped = candidates.Where(candidate => candidate.LibraryId == mapped.Id).ToList();
            var others = remote.KeepInTarget ? [] : candidates.Where(candidate => candidate.LibraryId != mapped.Id).ToList();
            string? reason = null;
            if (inMapped.Count > 1 && !remote.KeepInTarget)
            {
                reason = SyncReviewReasons.Several;
            }
            else if (inMapped.Count == 0 && others.Count > 0)
            {
                reason = others.Count == 1 ? SyncReviewReasons.OtherLibrary : SyncReviewReasons.Several;
            }
            else if (remote.ReviewAll)
            {
                reason = SyncReviewReasons.AskAll;
            }
            if (reason is null)
            {
                // with KeepInTarget and several of that name, the folder name decides (as for an upload)
                return inMapped.Count == 1 ? new Placing(mapped, inMapped[0].Url, folder) : new Placing(mapped, null, folder);
            }
            var suggestion = inMapped.Count > 0 ? inMapped[0]
                : others.Count == 1 && libraries.TryGetValue(others[0].LibraryId, out var other) && LibraryRoots.WriteFolder(other) is not null ? others[0]
                : null;
            _reviews[book.SeriesId] = new SyncReview(book.SeriesId, book.LibraryId, book.SeriesTitle, book.Folder, 0, 0, reason, mapped.Id, suggestion?.Id,
                inMapped.Concat(others).Select(candidate => new SyncCandidate(candidate.Id, candidate.Title, candidate.LibraryId, "", false)).ToList(), default);
            return null;
        }
    }

    /// <summary>Whether this server already has the book: the same file, the same ISBN, or a file of the same name and size</summary>
    internal static bool Has(LocalBookKeys keys, RemoteBook book) =>
        (book.Hash.Length > 0 && keys.Hashes.Contains(book.Hash))
        || (Isbn.Normalize(book.Isbn) is { } isbn && keys.Isbns.Contains(isbn))
        || keys.NamesAndSizes.Contains(LocalBookKeys.NameAndSize(book.FileName, book.Size));

    /// <summary>
    /// The same file twice on the remote is copied once. Only the hash counts here: two remote files with one ISBN are both copied
    /// (an ISBN shared by a whole series, a wrong one read from a barcode), the Duplicates page shows them.
    /// </summary>
    private static void Remember(LocalBookKeys keys, RemoteBook book)
    {
        if (book.Hash.Length > 0)
        {
            keys.Hashes.Add(book.Hash);
        }
    }

    /// <summary>A remote added as Komga must not be a StripWolf Server: those are synced through their own API, where their permissions apply</summary>
    private async Task CheckKindAsync(RemoteEndpoint endpoint, CancellationToken cancellationToken)
    {
        if (endpoint.Kind == RemoteKinds.Komga && await servers.IsStripWolfAsync(endpoint, cancellationToken))
        {
            throw new RemoteException(RemoteErrors.IsStripWolf, "This is a StripWolf Server: add it as StripWolf, so its sharing settings and permissions apply");
        }
    }

    private async Task<string?> KeyOfAsync(string remoteId, CancellationToken cancellationToken) =>
        await repository.GetSealedKeyAsync(remoteId, cancellationToken) is { } sealedKey ? sealer.Open(remoteId, sealedKey) : null;

    private async Task<RemoteEndpoint> EndpointAsync(string id, CancellationToken cancellationToken)
    {
        var remote = await repository.GetRemoteAsync(id, cancellationToken) ?? throw ServiceException.NotFound();
        var key = await KeyOfAsync(id, cancellationToken)
            ?? throw new RemoteException(RemoteErrors.Unauthorized, "The stored API key cannot be read (the server secret changed): enter it again");
        return new RemoteEndpoint(remote.Kind, remote.Url, key);
    }

    private void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Could not delete {File}: {Reason}", path, exception.Message);
        }
    }
}
