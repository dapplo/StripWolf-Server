using System.Threading.Channels;

namespace StripWolf.Server.Application.Imports;

/// <summary>A library books picked on a remote can be imported into: one with an import folder</summary>
/// <param name="LibraryId">The library</param>
/// <param name="Name">Its name</param>
/// <param name="Problem">Why its import folder cannot be used now (in English), null when it works</param>
public sealed record RemoteImportTarget(string LibraryId, string Name, ImportFolderProblem? Problem);

/// <summary>How many picks are in each state (<see cref="RemoteImportStates"/>)</summary>
/// <param name="ToDecide">Files in the import folders that need a decision (<see cref="ImportStates.ToDecide"/>)</param>
public sealed record RemoteImportCounts(int Failed, int Downloading, int Queued, int Downloaded, int ToDecide);

/// <summary>What became of a remote book here (<see cref="RemoteBookChoice.Status"/>)</summary>
public static class RemoteBookStatuses
{
    /// <summary>Neither here nor picked</summary>
    public const string New = "NEW";

    /// <summary>This server has it: the same file, the same ISBN, or a file of the same name and size</summary>
    public const string InLibrary = "IN_LIBRARY";

    /// <summary>This server has it in another file: a book of the same series, number and title (<see cref="RemoteBookChoice.Local"/>)</summary>
    public const string SameName = "SAME_NAME";

    /// <summary>Picked: <see cref="RemoteBookChoice.Import"/> tells how far it got</summary>
    public const string Picked = "PICKED";
}

/// <summary>A remote book with what became of it here</summary>
/// <param name="Book">The book on the remote</param>
/// <param name="Status">One of <see cref="RemoteBookStatuses"/></param>
/// <param name="Import">Its newest pick, null when it was never picked (or that was forgotten)</param>
/// <param name="Local">The local book of the same name (<see cref="RemoteBookStatuses.SameName"/>), else null</param>
public sealed record RemoteBookChoice(RemoteBook Book, string Status, RemoteImport? Import, LocalBookName? Local = null);

/// <summary>
/// Imports books an admin picks on a remote Komga or StripWolf Server (docs/imports.md, "Import from a remote server"). The admin
/// browses the remote's series through this server (the key never reaches the browser), ticks books and a library with an import
/// folder; each book is downloaded, one at a time and at most at the download speed limit (shared with the sync), into that import
/// folder, into a folder named after its series. From there it is an import like any other (<see cref="ImportWorker"/>): checked,
/// converted when the library converts, identified, compared with the library, placed when the server is sure (or offered), and
/// undone the same way. Downloads wait while the background work is paused; a stopped server resumes them where they broke off.
/// Only books this server does not have are picked by default (the Import page marks the others), but an admin may take one anyway.
/// </summary>
public sealed class RemoteImportService(
    IRemoteImportRepository repository,
    IRemoteSyncRepository remotes,
    IImportRepository imports,
    ILibraryRepository libraries,
    RemoteServerService remoteServers,
    RemoteDownloader downloader,
    ImportFolders importFolders,
    ImportTurns importTurns,
    BackgroundPause pause,
    DiskSpace disk,
    StripWolfOptions options,
    TimeProvider clock,
    ILogger<RemoteImportService> logger) : BackgroundService
{
    /// <summary>The ending of a file while it downloads (import folders ignore it until it is renamed)</summary>
    public const string PartEnding = ".part";

    /// <summary>At most this many books are picked at a time</summary>
    public const int MaxPick = 500;

    /// <summary>Downloaded and failed entries are listed this long, then forgotten</summary>
    private static readonly TimeSpan HistoryKept = TimeSpan.FromDays(30);

    /// <summary>How long the keys of the local books are reused between two looks at remote series</summary>
    private static readonly TimeSpan KeysKept = TimeSpan.FromMinutes(1);

    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly Lock _lock = new();
    private (long Id, CancellationTokenSource Cancel, long Bytes)? _current;
    private (LocalBookKeys Keys, DateTimeOffset Read)? _keys;
    private DateTimeOffset _lastPrune = DateTimeOffset.MinValue;

    /// <summary>The libraries with an import folder (books can be imported only into those)</summary>
    public async Task<List<RemoteImportTarget>> TargetsAsync(CancellationToken cancellationToken)
    {
        var all = (await libraries.ListAsync(LibraryAccess.All, cancellationToken)).ToDictionary(library => library.Id, StringComparer.Ordinal);
        var overview = await importFolders.ListAsync(cancellationToken);
        return overview.Where(folder => all.ContainsKey(folder.Folder.LibraryId))
            .Select(folder => new RemoteImportTarget(folder.Folder.LibraryId, folder.LibraryName, folder.Problem))
            .ToList();
    }

    /// <summary>The books of one remote series, each with whether this server has it or it was picked already</summary>
    public async Task<List<RemoteBookChoice>> BooksAsync(string remoteId, string seriesId, CancellationToken cancellationToken)
    {
        var books = await remoteServers.SeriesBooksAsync(remoteId, seriesId, cancellationToken);
        var keys = await LocalKeysAsync(cancellationToken);
        var picked = await repository.LatestAsync(remoteId, books.Select(book => book.Id).ToList(), cancellationToken);
        var sameName = await SameNameAsync(remoteId, books.Where(book => !RemoteSyncService.Has(keys, book) && !picked.ContainsKey(book.Id)).ToList(), cancellationToken);
        return books.Select(book =>
        {
            var import = picked.GetValueOrDefault(book.Id);
            var local = sameName.GetValueOrDefault(book.Id);
            var status = RemoteSyncService.Has(keys, book) ? RemoteBookStatuses.InLibrary
                : import is not null ? RemoteBookStatuses.Picked
                : local is not null ? RemoteBookStatuses.SameName
                : RemoteBookStatuses.New;
            return new RemoteBookChoice(book, status, import is null ? null : Live(import), local);
        }).ToList();
    }

    /// <summary>The local books that are one of <paramref name="books"/> in another file, by remote book id</summary>
    private async Task<Dictionary<string, LocalBookName>> SameNameAsync(string remoteId, List<RemoteBook> books, CancellationToken cancellationToken)
    {
        var found = new Dictionary<string, LocalBookName>(StringComparer.Ordinal);
        if (books.Count == 0)
        {
            return found;
        }
        var names = new LocalBookNames(await remotes.LocalBookNamesAsync(LocalBookNames.Candidates(books), cancellationToken));
        var remoteLibraries = await remoteServers.LibrariesAsync(remoteId, cancellationToken);
        var localLibraries = await libraries.ListAsync(LibraryAccess.All, cancellationToken);
        foreach (var inLibrary in books.GroupBy(book => book.LibraryId, StringComparer.Ordinal))
        {
            var otherLanguage = RemoteSyncMatching.InOtherLanguage(remoteLibraries.FirstOrDefault(library => library.Id == inLibrary.Key)?.Name, localLibraries);
            foreach (var book in inLibrary)
            {
                if (names.Find(book, otherLanguage) is { } local)
                {
                    found[book.Id] = local;
                }
            }
        }
        return found;
    }

    private async Task<LocalBookKeys> LocalKeysAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (_keys is { } cached && now - cached.Read < KeysKept)
        {
            return cached.Keys;
        }
        var keys = await remotes.LocalBookKeysAsync(cancellationToken);
        _keys = (keys, now);
        return keys;
    }

    /// <summary>
    /// Picks books of one remote series to import into a library's import folder. The books are read from the remote again (their
    /// names and sizes never come from the browser); books that wait or download already are left out. Returns the new entries.
    /// </summary>
    /// <param name="localSeries">The title of the series here the books belong to: they go into a folder of that name; null: the remote's name</param>
    public async Task<List<RemoteImport>> PickAsync(string remoteId, string libraryId, string seriesId, IReadOnlyList<string> bookIds, CancellationToken cancellationToken,
        string? localSeries = null)
    {
        if (bookIds.Count is 0 or > MaxPick)
        {
            throw ServiceException.BadRequest($"Pick 1 to {MaxPick} books");
        }
        _ = await remoteServers.GetAsync(remoteId, cancellationToken);
        _ = await imports.GetFolderAsync(libraryId, cancellationToken)
            ?? throw new ServiceException(ServiceError.Conflict, "The library has no import folder: give it one on the Import page first");
        var wanted = bookIds.ToHashSet(StringComparer.Ordinal);
        var books = (await remoteServers.SeriesBooksAsync(remoteId, seriesId, cancellationToken)).Where(book => wanted.Contains(book.Id)).ToList();
        if (books.Count == 0)
        {
            throw ServiceException.NotFound("None of these books is in the remote series");
        }
        var picked = await repository.LatestAsync(remoteId, books.Select(book => book.Id).ToList(), cancellationToken);
        var added = await repository.AddAsync(books
            .Where(book => picked.GetValueOrDefault(book.Id) is not { } earlier || !RemoteImportStates.IsOpen(earlier.State))
            .Select(book => new RemoteImport
            {
                RemoteId = remoteId,
                RemoteBookId = book.Id,
                LibraryId = libraryId,
                Series = localSeries ?? book.SeriesTitle,
                Folder = book.Oneshot || localSeries is not null ? null : book.Folder,
                FileName = book.FileName,
                Size = book.Size,
                Hash = book.Hash,
                KnownHashes = book.KnownHashes ?? [],
                Isbn = book.Isbn,
                Oneshot = book.Oneshot && localSeries is null,
                State = RemoteImportStates.Queued,
            }).ToList(), cancellationToken);
        logger.LogInformation("{Count} books of a remote series picked to import into library {Library}", added.Count, libraryId);
        _wake.Writer.TryWrite(true);
        return added;
    }

    /// <summary>
    /// The picks (of one remote, one library and in some states when set), with the bytes of the running download: failed ones first,
    /// then those still to download, then the downloaded ones, newest first
    /// </summary>
    public async Task<List<RemoteImport>> ListAsync(string? remoteId, string? libraryId, IReadOnlyCollection<string> states, int limit, CancellationToken cancellationToken)
    {
        if (states.Any(state => !RemoteImportStates.All.Contains(state)))
        {
            throw ServiceException.BadRequest($"state must be one of {string.Join(", ", RemoteImportStates.All)}");
        }
        return (await repository.ListAsync(remoteId, libraryId, states, limit, cancellationToken)).Select(Live).ToList();
    }

    /// <summary>
    /// How many picks (of one library when set) are in each state, and how many files in the import folders need a decision: what
    /// became of downloaded picks is told there
    /// </summary>
    public async Task<RemoteImportCounts> CountsAsync(string? libraryId, CancellationToken cancellationToken)
    {
        bool Counts(string library) => libraryId is null || library == libraryId;
        var picks = (await repository.CountsAsync(cancellationToken)).Where(pair => Counts(pair.Key)).Select(pair => pair.Value).ToList();
        var files = (await imports.CountsAsync(cancellationToken)).Where(pair => Counts(pair.Key)).Select(pair => pair.Value.States);
        int Picks(string state) => picks.Sum(states => states.GetValueOrDefault(state));
        return new RemoteImportCounts(Picks(RemoteImportStates.Failed), Picks(RemoteImportStates.Downloading), Picks(RemoteImportStates.Queued),
            Picks(RemoteImportStates.Downloaded), files.Sum(states => ImportStates.ToDecide.Sum(state => states.GetValueOrDefault(state))));
    }

    private RemoteImport Live(RemoteImport import)
    {
        lock (_lock)
        {
            return _current is { } current && current.Id == import.Id ? import with { Bytes = current.Bytes } : import;
        }
    }

    /// <summary>Tries a failed download again</summary>
    public async Task<RemoteImport> RetryAsync(long id, CancellationToken cancellationToken)
    {
        var import = await repository.GetAsync(id, cancellationToken) ?? throw ServiceException.NotFound();
        if (import.State != RemoteImportStates.Failed)
        {
            throw new ServiceException(ServiceError.Conflict, "Only failed downloads can be tried again");
        }
        import = import with { State = RemoteImportStates.Queued, Error = null, EndedDate = null };
        await repository.UpdateAsync(import, cancellationToken);
        _wake.Writer.TryWrite(true);
        return import;
    }

    /// <summary>
    /// Forgets a pick: one that waits is not downloaded, a running download stops and its partial file is deleted. A downloaded file
    /// stays in the import folder (the Import page's list decides about it).
    /// </summary>
    public async Task RemoveAsync(long id, CancellationToken cancellationToken)
    {
        var import = await repository.GetAsync(id, cancellationToken) ?? throw ServiceException.NotFound();
        await repository.DeleteAsync(id, cancellationToken);
        CancellationTokenSource? running = null;
        lock (_lock)
        {
            if (_current is { } current && current.Id == import.Id)
            {
                running = current.Cancel;
            }
        }
        if (running is not null)
        {
            await running.CancelAsync();
        }
        else if (import is { State: RemoteImportStates.Queued, Path: { } path } && await imports.GetFolderAsync(import.LibraryId, cancellationToken) is { } folder)
        {
            // stopped earlier (a server stop): its partial file goes too
            DeleteStoppedPart(folder, path);
        }
    }

    /// <summary>Stops the running download of a remote (before the remote is deleted; its entries go with it)</summary>
    public async Task ForgetRemoteAsync(string remoteId, CancellationToken cancellationToken)
    {
        var running = (await repository.ListAsync(remoteId, null, [RemoteImportStates.Queued, RemoteImportStates.Downloading], int.MaxValue, cancellationToken)).ToList();
        foreach (var import in running)
        {
            await RemoveAsync(import.Id, cancellationToken);
        }
    }

    // ----- the worker -----

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var interrupted = await repository.RequeueInterruptedAsync(stoppingToken);
            if (interrupted > 0)
            {
                logger.LogInformation("{Count} downloads from remote servers were interrupted by the last stop and continue", interrupted);
            }
            await pause.LoadAsync(stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    while (!pause.IsPaused && await repository.NextQueuedAsync(stoppingToken) is { } next)
                    {
                        await DownloadAsync(next, stoppingToken);
                    }
                    await PruneAsync(stoppingToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogError(exception, "Downloads from remote servers failed");
                }
                using var tick = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                tick.CancelAfter(TimeSpan.FromMinutes(1));
                try
                {
                    await _wake.Reader.ReadAsync(tick.Token);
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                    // the tick: a paused server may go on
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // shutdown
        }
    }

    /// <summary>Wakes the worker (after the background work was resumed)</summary>
    public void Wake() => _wake.Writer.TryWrite(true);

    private async Task PruneAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (now - _lastPrune < TimeSpan.FromHours(1))
        {
            return;
        }
        _lastPrune = now;
        await repository.PruneAsync(now.UtcDateTime - HistoryKept, cancellationToken);
    }

    /// <summary>Downloads one picked book into its import folder; a failure is recorded on it</summary>
    internal async Task DownloadAsync(RemoteImport import, CancellationToken stoppingToken)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        lock (_lock)
        {
            _current = (import.Id, cancel, 0);
        }
        ImportFolder? folder = null;
        string? part = null;
        try
        {
            folder = await imports.GetFolderAsync(import.LibraryId, stoppingToken);
            if (folder is null || !Directory.Exists(folder.Path))
            {
                await FailAsync(import, "The library's import folder is gone", stoppingToken);
                return;
            }
            var relative = import.Path is { } earlier && !File.Exists(FullPath(folder, earlier)) ? earlier : FreePath(folder, import);
            part = FullPath(folder, relative) + PartEnding;
            import = import with { State = RemoteImportStates.Downloading, Path = relative, Error = null };
            await repository.UpdateAsync(import, stoppingToken);
            var have = File.Exists(part) ? new FileInfo(part).Length : 0;
            if (disk.Available(folder.Path) < import.Size - have + Math.Max(0, options.UploadReserveBytes))
            {
                await FailAsync(import, "Not enough free disk space for the import folder", stoppingToken);
                return;
            }
            // removed again when nothing was downloaded into it
            using var lease = FolderLease.OpenFor(folder.Path, part);
            var endpoint = await remoteServers.EndpointAsync(import.RemoteId, cancel.Token);
            await remoteServers.CheckKindAsync(endpoint, cancel.Token);
            await downloader.DownloadAsync(endpoint, import.ToRemoteBook(), part, offset => SetBytes(import.Id, offset), bytes => AddBytes(import.Id, bytes),
                $"Import of remote book {import.RemoteBookId}", cancel.Token);
            var final = FullPath(folder, relative);
            if (File.Exists(final))
            {
                // a file of that name came meanwhile: the download takes a free name
                relative = FreePath(folder, import);
                final = FullPath(folder, relative);
            }
            File.Move(part, final);
            part = null;
            await repository.UpdateAsync(import with { State = RemoteImportStates.Downloaded, Path = relative, EndedDate = clock.GetUtcNow().UtcDateTime }, CancellationToken.None);
            logger.LogInformation("Downloaded {File} from a remote server into the import folder of library {Library} ({Path})", import.FileName, import.LibraryId, relative);
            _keys = null;
            importTurns.Wake();
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested && !stoppingToken.IsCancellationRequested)
        {
            // removed by an admin: the entry is gone, the partial file goes too
            if (part is not null)
            {
                DeletePart(folder!, part);
            }
            logger.LogInformation("Download of {File} from a remote server stopped by an admin", import.FileName);
        }
        catch (Exception exception) when (exception is RemoteException or ServiceException or IOException or UnauthorizedAccessException)
        {
            logger.LogInformation("Download of {File} from a remote server failed: {Reason}", import.FileName, exception.Message);
            // the partial file stays for a retry only when the remote broke off; anything else starts over
            if (part is not null && exception is not RemoteException { Code: RemoteErrors.Unreachable or RemoteErrors.Http })
            {
                DeletePart(folder!, part);
            }
            await FailAsync(import, exception.Message, CancellationToken.None);
        }
        finally
        {
            lock (_lock)
            {
                _current = null;
            }
        }
    }

    private async Task FailAsync(RemoteImport import, string error, CancellationToken cancellationToken)
    {
        if (await repository.GetAsync(import.Id, cancellationToken) is null)
        {
            // removed meanwhile
            return;
        }
        await repository.UpdateAsync(import with { State = RemoteImportStates.Failed, Error = error.Length > 500 ? error[..500] : error, EndedDate = clock.GetUtcNow().UtcDateTime },
            cancellationToken);
    }

    private void SetBytes(long id, long bytes)
    {
        lock (_lock)
        {
            if (_current is { } current && current.Id == id)
            {
                _current = current with { Bytes = bytes };
            }
        }
    }

    private void AddBytes(long id, int bytes)
    {
        lock (_lock)
        {
            if (_current is { } current && current.Id == id)
            {
                _current = current with { Bytes = current.Bytes + bytes };
            }
        }
    }

    // ----- files -----

    /// <summary>
    /// Where a picked book goes in the import folder ('/' separated): a folder named after its series (the remote's folder name when it
    /// tells it, else the series title; one-shots at the top), under its file name; " (2)" and on when that name is taken
    /// </summary>
    internal static string FreePath(ImportFolder folder, RemoteImport import)
    {
        var fileName = FileNameSanitizer.Sanitize(import.FileName, "Book");
        if (!BookFormats.IsBookFile(fileName))
        {
            throw new ServiceException(ServiceError.BadRequest, $"{import.FileName} is not a book file this server can import");
        }
        var series = import.Oneshot ? null : FileNameSanitizer.Sanitize(string.IsNullOrWhiteSpace(import.Folder) ? import.Series : import.Folder, "Imported");
        var extension = Path.GetExtension(fileName);
        var stem = fileName[..^extension.Length];
        for (var attempt = 1; ; attempt++)
        {
            var name = attempt == 1 ? fileName : $"{stem} ({attempt.ToString(System.Globalization.CultureInfo.InvariantCulture)}){extension}";
            var relative = series is null ? name : $"{series}/{name}";
            var full = FullPath(folder, relative);
            if (!File.Exists(full) && !Directory.Exists(full) && !File.Exists(full + PartEnding))
            {
                return relative;
            }
        }
    }

    /// <summary>The full path of a file of an import folder; refused when it would leave the folder</summary>
    private static string FullPath(ImportFolder folder, string relative)
    {
        var path = Path.GetFullPath(Path.Join(folder.Path, relative));
        if (!PathSafety.IsUnder(path, folder.Path) || relative.Split('/').Any(component => component is "" or "." or ".."))
        {
            throw new IOException("The path leaves the import folder");
        }
        return path;
    }

    private void DeleteStoppedPart(ImportFolder folder, string relative)
    {
        try
        {
            DeletePart(folder, FullPath(folder, relative) + PartEnding);
        }
        catch (IOException)
        {
            // a path that leaves the folder is never touched
        }
    }

    /// <summary>Deletes a partial file and the folders this leaves empty</summary>
    private void DeletePart(ImportFolder folder, string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
            FolderLease.DeleteEmpty(folder.Path, Path.GetDirectoryName(path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Could not delete {File}: {Reason}", path, exception.Message);
        }
    }
}
