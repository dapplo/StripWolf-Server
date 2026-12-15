using System.Collections.Concurrent;
using System.Threading.Channels;

namespace StripWolf.Server.Application.RemoteSync;

/// <summary>
/// Copies the books a remote Komga or StripWolf Server has and this server lacks into a local library (docs/remote-sync.md). A run
/// lists the remote's books (every library unless excluded), leaves out excluded series and every book this server already has (the
/// same file hash, the same ISBN, the same file name and size, or copied by an earlier run of the remote), then downloads the rest
/// one at a time into the target library's write folder, at most at the download speed limit, checks each file like an upload and
/// adds it to the catalogue. One run at a time for the whole server; remotes with a schedule run by themselves. Every run leaves a
/// report.
/// </summary>
public sealed class RemoteSyncService(
    IRemoteSyncRepository repository,
    IRemoteServers servers,
    RemoteKeySealer sealer,
    ILibraryRepository libraries,
    UploadService uploads,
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

    private const int MaxNameLength = 100;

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
        var list = new List<SyncRemoteOverview>();
        foreach (var remote in remotes)
        {
            var last = _live.TryGetValue(remote.Id, out var live) ? live.Run : latest.GetValueOrDefault(remote.Id);
            var exclusions = (await repository.ListExclusionsAsync(remote.Id, cancellationToken)).Count;
            list.Add(new SyncRemoteOverview(remote, Seconds(last), NextRun(remote, starts), exclusions));
        }
        return list;
    }

    public async Task<SyncRemoteOverview> GetAsync(string id, CancellationToken cancellationToken)
    {
        var remote = await repository.GetRemoteAsync(id, cancellationToken) ?? throw ServiceException.NotFound();
        var last = _live.TryGetValue(id, out var live) ? live.Run : (await repository.ListRunsAsync(id, null, 1, cancellationToken)).Content.FirstOrDefault();
        var starts = await repository.LastRealRunStartsAsync(cancellationToken);
        var exclusions = (await repository.ListExclusionsAsync(id, cancellationToken)).Count;
        return new SyncRemoteOverview(remote, Seconds(last), NextRun(remote, starts), exclusions);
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
        return await repository.UpdateRemoteAsync(created, sealer.Seal(created.Id, request.ApiKey.Trim()), cancellationToken) ?? created;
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
        return await repository.UpdateRemoteAsync(remote, sealedKey, cancellationToken) ?? throw ServiceException.NotFound();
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
        var library = await libraries.GetAsync(request.LibraryId ?? "", LibraryAccess.All, cancellationToken)
            ?? throw ServiceException.BadRequest("libraryId is not a library");
        if (LibraryRoots.WriteFolder(library) is null)
        {
            throw new ServiceException(ServiceError.Conflict, "The library is read-only: give it a write folder first");
        }
        var excluded = (request.ExcludedLibraryIds ?? []).Where(value => !string.IsNullOrWhiteSpace(value) && value.Length <= 64).Distinct(StringComparer.Ordinal).Take(1000).ToList();
        return current with
        {
            Name = name,
            Kind = request.Kind,
            Url = url,
            LibraryId = library.Id,
            ScheduleHours = request.ScheduleHours,
            ExcludedLibraryIds = excluded,
        };
    }

    /// <summary>
    /// Checks a remote before it is saved (or a saved one, with <paramref name="remoteId"/> and no key): reachable, the key works, the
    /// kind is right (a StripWolf Server added as Komga is refused). Returns the libraries it offers.
    /// </summary>
    public async Task<IReadOnlyList<RemoteLibrary>> TestAsync(string kind, string url, string? apiKey, string? remoteId, CancellationToken cancellationToken)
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
        return await servers.LibrariesAsync(endpoint, cancellationToken);
    }

    /// <summary>The libraries a saved remote offers</summary>
    public async Task<IReadOnlyList<RemoteLibrary>> RemoteLibrariesAsync(string id, CancellationToken cancellationToken)
    {
        var endpoint = await EndpointAsync(id, cancellationToken);
        await CheckKindAsync(endpoint, cancellationToken);
        return await servers.LibrariesAsync(endpoint, cancellationToken);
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
            var library = await libraries.GetAsync(remote.LibraryId, LibraryAccess.System, cancellationToken)
                ?? throw new ServiceException(ServiceError.Conflict, "The target library is gone");
            if (LibraryRoots.WriteFolder(library) is null || library.Unavailable)
            {
                throw new ServiceException(ServiceError.Conflict, "The target library has no write folder, or its folder is unavailable");
            }

            var excludedLibraries = remote.ExcludedLibraryIds.ToHashSet(StringComparer.Ordinal);
            var remoteLibraries = (await servers.LibrariesAsync(endpoint, cancellationToken)).Where(l => !excludedLibraries.Contains(l.Id)).Select(l => l.Id).ToList();
            var excludedSeries = (await repository.ListExclusionsAsync(remoteId, cancellationToken)).Select(e => e.SeriesId).ToHashSet(StringComparer.Ordinal);
            var copied = await repository.CopiedAsync(remoteId, cancellationToken);
            var keys = await repository.LocalBookKeysAsync(cancellationToken);
            var missing = new List<RemoteBook>();
            await foreach (var book in servers.BooksAsync(endpoint, remoteLibraries, cancellationToken))
            {
                if (excludedSeries.Contains(book.SeriesId))
                {
                    live.Update(run => run with { BooksSeen = run.BooksSeen + 1, BooksExcluded = run.BooksExcluded + 1 });
                }
                else if (copied.Contains(book.Id) || Has(keys, book))
                {
                    live.Update(run => run with { BooksSeen = run.BooksSeen + 1, BooksPresent = run.BooksPresent + 1 });
                }
                else
                {
                    missing.Add(book);
                    Remember(keys, book);
                    live.Update(run => run with { BooksSeen = run.BooksSeen + 1, BooksMissing = run.BooksMissing + 1, BytesMissing = run.BytesMissing + book.Size });
                }
            }
            await repository.UpdateRunAsync(live.Run, CancellationToken.None);
            if (live.Run.DryRun)
            {
                await repository.AddRunBooksAsync(live.Id, missing.Select(book => new SyncRunBook(book.Id, book.SeriesTitle, book.FileName, book.Size, SyncBookResults.Missing, null, null)).ToList(), CancellationToken.None);
                return;
            }
            var temps = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (var book in missing)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await CopyBookAsync(live, endpoint, library, book, temps, cancellationToken);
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

    /// <summary>Downloads one book and stores it; a book-level failure is recorded and the run goes on, a fatal one ends the run</summary>
    private async Task CopyBookAsync(LiveRun live, RemoteEndpoint endpoint, Library library, RemoteBook book, HashSet<string> temps, CancellationToken cancellationToken)
    {
        var temp = Path.Join(paths.UploadsPath, $"{TempPrefix}{live.Id}-{Guid.NewGuid():N}.part");
        temps.Add(temp);
        live.SetCurrent(new SyncCurrentBook(book.SeriesTitle, book.FileName, 0, book.Size));
        try
        {
            CheckSpace(library, book.Size);
            await DownloadAsync(live, endpoint, book, temp, cancellationToken);
            // Komga hashes the same way (XXH3-128), but only a StripWolf hash is checked: a mismatch must not block a Komga sync
            var hash = endpoint.Kind == RemoteKinds.StripWolf && book.Hash.Length == 32 ? book.Hash : null;
            var folder = book.Oneshot ? null : string.IsNullOrWhiteSpace(book.Folder) ? book.SeriesTitle : book.Folder;
            var bookId = await uploads.StoreSyncedAsync(library, folder, book.FileName, temp, book.Size, hash, cancellationToken);
            await repository.AddCopiedAsync(live.Run.RemoteId, book.Id, book.Hash, bookId, CancellationToken.None);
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
                await SyncBandwidth.CopyAsync(download.Content, file, bandwidth.Download, live.AddBytes, cancellationToken);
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
