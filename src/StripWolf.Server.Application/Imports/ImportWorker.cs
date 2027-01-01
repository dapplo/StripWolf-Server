namespace StripWolf.Server.Application.Imports;

/// <summary>
/// The background work of the import folders (docs/imports.md). Each library can have one: files put there (a Humble Bundle download, a new
/// album) are found by a walk every <see cref="Tick"/> and handled once they stop changing (<see cref="ImportChecker"/>). Files that are no
/// comics (<see cref="ImportFolder.CleanUp"/>: .nfo, .nzb, loose images ...) are moved aside (<see cref="ImportCleaner"/>). One file at a
/// time; the work waits while someone reads and stops while background work is paused.
/// </summary>
public sealed class ImportWorker(
    IImportRepository repository,
    ILibraryRepository libraries,
    BookIdentifier identifier,
    ImportService imports,
    ImportChecker checker,
    ImportWorkFiles workFiles,
    ImportCleaner cleaner,
    ImportTurns turns,
    BackgroundPause pause,
    ServerActivity activity,
    StripWolfOptions options,
    TimeProvider clock,
    ILogger<ImportWorker> logger) : BackgroundService
{
    /// <summary>How often the import folders are walked</summary>
    public static readonly TimeSpan Tick = TimeSpan.FromSeconds(15);

    /// <summary>The longest pause before one file while someone reads (reading never stops the work for good)</summary>
    private static readonly TimeSpan MaxReaderPause = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _round = new(1, 1);
    private DateTimeOffset _lastPurge = DateTimeOffset.MinValue;

    /// <summary>The libraries whose waiting files were planned again since the server started (<see cref="PlanAgainAsync"/>)</summary>
    private readonly HashSet<string> _plannedAgain = new(StringComparer.Ordinal);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // the saved pause first: without it the first round after a start ran while an admin had paused the background work
            await pause.LoadAsync(stoppingToken);
            IReadOnlySet<string>? asked = null;
            // rounds over one library do not put off the next one over all of them
            var lastWhole = clock.GetTimestamp();
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (!pause.IsPaused)
                    {
                        await RunOnceAsync(asked, stoppingToken);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogError(exception, "The import folders could not be processed");
                }
                if (asked is null)
                {
                    lastWhole = clock.GetTimestamp();
                }
                var left = Tick - clock.GetElapsedTime(lastWhole);
                if (left <= TimeSpan.Zero)
                {
                    asked = null;
                    continue;
                }
                using var tick = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                tick.CancelAfter(left);
                try
                {
                    asked = await turns.WaitForWakeAsync(tick.Token);
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                    // the tick: every library
                    asked = null;
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // shutdown
        }
    }

    /// <summary>
    /// One round: every import folder is walked, every file that is ready is handled; once an hour old originals and empty folders are
    /// deleted
    /// </summary>
    public Task RunOnceAsync(CancellationToken cancellationToken) => RunOnceAsync(null, cancellationToken);

    /// <summary>One round over the import folders of <paramref name="libraryIds"/> only (an admin looks at one library); null: a whole round</summary>
    internal async Task RunOnceAsync(IReadOnlySet<string>? libraryIds, CancellationToken cancellationToken)
    {
        // one at a time: two rounds would both add the files they find
        await _round.WaitAsync(cancellationToken);
        try
        {
            await RoundAsync(libraryIds, cancellationToken);
        }
        finally
        {
            _round.Release();
        }
    }

    private async Task RoundAsync(IReadOnlySet<string>? libraryIds, CancellationToken cancellationToken)
    {
        var folders = await repository.ListFoldersAsync(cancellationToken);
        var all = await libraries.ListAsync(LibraryAccess.All, cancellationToken);
        foreach (var folder in folders.Where(folder => libraryIds is null || libraryIds.Contains(folder.LibraryId)))
        {
            if (all.FirstOrDefault(library => library.Id == folder.LibraryId) is not { } library || ImportFolders.Problem(folder, library, all, folders) is { StopsImport: true })
            {
                continue;
            }
            if (!pause.IsPaused)
            {
                await cleaner.CleanUpAsync(folder, library, cancellationToken);
                await PlanAgainAsync(folder, library, cancellationToken);
            }
            await ProcessFolderAsync(folder, library, cancellationToken);
            if (pause.IsPaused)
            {
                return;
            }
        }
        if (libraryIds is not null)
        {
            return;
        }
        var now = clock.GetUtcNow();
        if (now - _lastPurge >= TimeSpan.FromHours(1))
        {
            _lastPurge = now;
            await cleaner.PurgeAsync(folders, all, cancellationToken);
        }
    }

    /// <summary>
    /// Once after a start: files that waited because their names pointed at several series are planned again from the clues they have. An
    /// update may compare names better, or the library changed; a file the server is sure about now is looked at once more from the start.
    /// </summary>
    private async Task PlanAgainAsync(ImportFolder folder, Library library, CancellationToken cancellationToken)
    {
        if (!_plannedAgain.Add(library.Id))
        {
            return;
        }
        var rules = NamingRules.For(library.NamingLanguages);
        foreach (var item in (await repository.OpenItemsAsync(folder.LibraryId, cancellationToken)).Values
            .Where(item => item is { State: ImportStates.NeedsDecision, Reason: ImportReasons.SeveralSeries, Held: false }))
        {
            if ((await identifier.PlanAsync(library, item.Clues, BookIdentifier.BaseName(item.Path), rules, cancellationToken)).Sure)
            {
                try
                {
                    await imports.CheckAgainAsync(item.Id, cancellationToken);
                }
                catch (ServiceException)
                {
                    // an admin decided about it meanwhile
                }
            }
        }
    }

    private async Task ProcessFolderAsync(ImportFolder folder, Library library, CancellationToken cancellationToken)
    {
        var known = await repository.OpenItemsAsync(folder.LibraryId, cancellationToken);
        var found = ImportFiles.Walk(folder.Path);
        // files that left the import folder (moved or deleted by hand) are forgotten
        var gone = known.Values.Where(item => !found.ContainsKey(item.Path)).Select(item => item.Id).ToList();
        if (gone.Count > 0)
        {
            await ForgetAsync(folder.LibraryId, gone, cancellationToken);
        }
        var settle = TimeSpan.FromSeconds(Math.Max(0, options.ImportSettleSeconds));
        foreach (var (path, info) in found)
        {
            if (pause.IsPaused)
            {
                return;
            }
            var modified = ImportFiles.Truncate(info.LastWriteTimeUtc);
            if (!known.TryGetValue(path, out var item))
            {
                item = await repository.AddItemAsync(new ImportItem
                {
                    LibraryId = folder.LibraryId,
                    Path = path,
                    FileSize = info.Length,
                    FileLastModified = modified,
                    State = ImportStates.Waiting,
                }, cancellationToken);
                logger.LogInformation("Import folder of library {Library}: found {Path}", library.Name, path);
            }
            else if (item.FileSize != info.Length || item.FileLastModified != modified)
            {
                // changed while it waited (still being copied, or replaced): it is looked at again once it settles
                workFiles.Delete(item.Id);
                item = await repository.UpdateItemAsync(item with
                {
                    FileSize = info.Length,
                    FileLastModified = modified,
                    State = ImportStates.Waiting,
                    Reason = null,
                    Detail = null,
                    Clues = [],
                    Target = null,
                    DuplicateBookId = null,
                    FileHash = "",
                    Converted = false,
                    Quality = null,
                    ReplacesBookId = null,
                }, cancellationToken);
            }
            else if (item.State == ImportStates.Duplicate && item.Quality is null && item.Reason is ImportReasons.SameIsbn or ImportReasons.SameNumber)
            {
                // found before duplicates were compared with the library's copy: identified once more, so a better copy can replace it
                workFiles.Delete(item.Id);
                item = await repository.UpdateItemAsync(item with
                {
                    State = ImportStates.Waiting,
                    Reason = null,
                    Detail = null,
                    Clues = [],
                    Target = null,
                    DuplicateBookId = null,
                    FileHash = "",
                    Converted = false,
                }, cancellationToken);
            }
            if (item.State != ImportStates.Waiting || clock.GetUtcNow().UtcDateTime - modified < settle)
            {
                continue;
            }
            await WaitForReadersAsync(cancellationToken);
            using var turn = await turns.EnterAsync(cancellationToken);
            try
            {
                // the decision may have changed meanwhile (an admin's action)
                if (await repository.GetItemAsync(item.Id, cancellationToken) is { State: ImportStates.Waiting } current)
                {
                    await checker.CheckAsync(folder, library, current, cancellationToken);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Import {Item} ({Path}) failed", item.Id, item.Path);
                await repository.UpdateItemAsync(item with { State = ImportStates.Failed, Reason = ImportReasons.Unreadable, Detail = "The file could not be read" },
                    cancellationToken);
            }
        }
    }

    /// <summary>
    /// Forgets files that left the import folder. In its turn and only while they are still open: an admin's action may have placed one
    /// or set it aside since the folder was listed, and that entry is its history and its undo.
    /// </summary>
    private async Task ForgetAsync(string libraryId, List<long> gone, CancellationToken cancellationToken)
    {
        using var turn = await turns.EnterAsync(cancellationToken);
        var open = (await repository.OpenItemsAsync(libraryId, cancellationToken)).Values.Select(item => item.Id).ToHashSet();
        gone = gone.Where(open.Contains).ToList();
        await repository.DeleteItemsAsync(gone, cancellationToken);
        foreach (var id in gone)
        {
            workFiles.Delete(id);
        }
    }

    private async Task WaitForReadersAsync(CancellationToken cancellationToken)
    {
        var waited = TimeSpan.Zero;
        while (activity.IsInteractive && waited < MaxReaderPause)
        {
            var step = TimeSpan.FromMilliseconds(500);
            await Task.Delay(step, clock, cancellationToken);
            waited += step;
        }
    }
}
