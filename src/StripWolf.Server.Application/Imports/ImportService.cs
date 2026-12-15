using System.Threading.Channels;

namespace StripWolf.Server.Application.Imports;

/// <summary>An admin's decision for an imported file (all optional: the proposal is taken for what is left out)</summary>
/// <param name="SeriesId">An existing series of the library</param>
/// <param name="NewSeries">The title of a new series (its folder is named after it)</param>
public sealed record ImportDecision(string? SeriesId, string? NewSeries, string? Number, string? Title);

/// <summary>
/// Import folders (docs/imports.md). Each library can have one: files put there (a Humble Bundle download, a new album) are found
/// by a walk every <see cref="Tick"/>, imported once they stop changing, checked like uploads, identified (ComicInfo.xml, EPUB
/// metadata, file and folder name, the barcode's ISBN and the online catalogues for it, when the library allows them), compared with
/// the library (the same file or ISBN), and planned (<see cref="ImportPlanner"/>). A file the server is sure about is placed right
/// away (mode <see cref="ImportModes.WhenSure"/>): copied into the library's write folder, into the series' folder or a new one,
/// under the series' naming, checked against its hash and registered; the original moves to the import folder's <c>.imported</c>
/// folder, where it stays <see cref="StripWolfOptions.ImportKeepOriginalsDays"/> days. Every other file waits for an admin.
/// Every file operation is recorded, so a placement can be undone. The server never deletes a file of the import folder except
/// the kept originals; it never writes into a library's root (unless the library is writable and has no write folder).
/// One file at a time; the work waits while someone reads and stops while background work is paused.
/// </summary>
public sealed class ImportService(
    IImportRepository repository,
    ILibraryRepository libraries,
    LibraryRoots roots,
    IComicFiles comicFiles,
    UploadService uploads,
    IUploadRepository uploadRepository,
    IConversionRepository conversions,
    ThumbnailFiles thumbnails,
    IBarcodeReader barcodeReader,
    IImageProcessor images,
    IBookCatalogues catalogues,
    BackgroundPause pause,
    ServerActivity activity,
    ServerPaths paths,
    DiskSpace disk,
    StripWolfOptions options,
    TimeProvider clock,
    ILogger<ImportService> logger) : BackgroundService
{
    /// <summary>How often the import folders are walked</summary>
    public static readonly TimeSpan Tick = TimeSpan.FromSeconds(15);

    /// <summary>The hidden folder in an import folder that keeps the originals of placed files</summary>
    public const string ImportedFolderName = ".imported";

    /// <summary>The hidden folder in an import folder that holds the files an admin set aside</summary>
    public const string RejectedFolderName = ".rejected";

    /// <summary>Prefix of the copies in <c>DataPath/uploads</c> while a file is placed</summary>
    public const string TempPrefix = "import-";

    /// <summary>Files looked at per walk of one folder; more are found by later walks once these are done</summary>
    public const int MaxFilesPerWalk = 2_000;

    /// <summary>The longest pause before one file while someone reads (reading never stops the work for good)</summary>
    private static readonly TimeSpan MaxReaderPause = TimeSpan.FromSeconds(10);

    /// <summary>Placed items whose original is gone are listed this long, then forgotten</summary>
    private static readonly TimeSpan HistoryKept = TimeSpan.FromDays(90);

    /// <summary>Endings of files that are still being written by a browser, a download tool or a copy</summary>
    private static readonly string[] PartialEndings = [".part", ".partial", ".crdownload", ".download", ".tmp", ".temp", ".filepart", ".!qb", ".opdownload"];

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private DateTimeOffset _lastPurge = DateTimeOffset.MinValue;

    // ----- folders -----

    /// <summary>Every import folder with its library's name, its counts and what stops it</summary>
    public async Task<List<ImportFolderOverview>> FoldersAsync(CancellationToken cancellationToken)
    {
        var folders = await repository.ListFoldersAsync(cancellationToken);
        var counts = await repository.CountsAsync(cancellationToken);
        var all = await libraries.ListAsync(LibraryAccess.All, cancellationToken);
        var list = new List<ImportFolderOverview>();
        foreach (var folder in folders)
        {
            var library = all.FirstOrDefault(entry => entry.Id == folder.LibraryId);
            if (library is null)
            {
                continue;
            }
            list.Add(new ImportFolderOverview(folder, library.Name, counts.GetValueOrDefault(folder.LibraryId) ?? new ImportCounts(new Dictionary<string, int>(), 0, 0),
                Problem(folder, library, all, folders)));
        }
        return list.OrderBy(entry => entry.LibraryName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Sets the import folder of a library (validated like a write folder; it may not overlap another import folder)</summary>
    public async Task<ImportFolder> SaveFolderAsync(string libraryId, string? path, string? mode, CancellationToken cancellationToken)
    {
        _ = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken) ?? throw ServiceException.NotFound();
        mode = string.IsNullOrEmpty(mode) ? ImportModes.WhenSure : mode;
        if (!ImportModes.All.Contains(mode))
        {
            throw ServiceException.BadRequest("mode must be one of " + string.Join(", ", ImportModes.All));
        }
        var current = await repository.GetFolderAsync(libraryId, cancellationToken);
        var canonical = current is not null && path == current.Path ? current.Path : await roots.ValidateImportPathAsync(path, cancellationToken);
        foreach (var other in await repository.ListFoldersAsync(cancellationToken))
        {
            if (other.LibraryId != libraryId && (PathSafety.IsUnder(canonical, other.Path) || PathSafety.IsUnder(other.Path, canonical)))
            {
                throw ServiceException.BadRequest("The import folder overlaps the import folder of another library");
            }
        }
        if (PathSafety.IsUnder(canonical, paths.DataPath) || PathSafety.IsUnder(paths.DataPath, canonical))
        {
            throw ServiceException.BadRequest("The import folder must not overlap the data folder");
        }
        var saved = await repository.SaveFolderAsync(libraryId, canonical, mode, cancellationToken);
        logger.LogInformation("Import folder of library {Library} set to {Path} ({Mode})", libraryId, canonical, mode);
        Wake();
        return saved;
    }

    /// <summary>Removes the import folder of a library: its list and history are forgotten, its files stay where they are</summary>
    public async Task DeleteFolderAsync(string libraryId, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (!await repository.DeleteFolderAsync(libraryId, cancellationToken))
            {
                throw ServiceException.NotFound();
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Why the folder cannot be used now (in English), null when it works</summary>
    private static string? Problem(ImportFolder folder, Library library, IReadOnlyList<Library> all, IReadOnlyList<ImportFolder> folders)
    {
        if (!Directory.Exists(folder.Path))
        {
            return "The import folder does not exist (or the server may not open it)";
        }
        foreach (var other in all)
        {
            if (Overlaps(folder.Path, other.Root) || (!string.IsNullOrEmpty(other.WritePath) && Overlaps(folder.Path, other.WritePath)))
            {
                return $"The import folder overlaps the library '{other.Name}'";
            }
        }
        if (folders.Any(other => other.LibraryId != folder.LibraryId && Overlaps(folder.Path, other.Path)))
        {
            return "The import folder overlaps the import folder of another library";
        }
        if (LibraryRoots.WriteFolder(library) is null)
        {
            return "The library has no write folder: files are identified, but cannot be placed";
        }
        return library.Unavailable ? "The library's folder is unavailable" : null;
    }

    private static bool Overlaps(string canonical, string folder)
    {
        string other;
        try
        {
            other = PathSafety.GetCanonicalPath(folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            other = folder;
        }
        return PathSafety.IsUnder(canonical, other) || PathSafety.IsUnder(other, canonical);
    }

    // ----- items -----

    public Task<List<ImportItem>> ItemsAsync(string? libraryId, IReadOnlyCollection<string> states, int limit, CancellationToken cancellationToken)
    {
        if (states.Any(state => !ImportStates.All.Contains(state)))
        {
            throw ServiceException.BadRequest("state must be one of " + string.Join(", ", ImportStates.All));
        }
        return repository.ListItemsAsync(libraryId, states, limit, cancellationToken);
    }

    public async Task<ImportItem> ItemAsync(long id, CancellationToken cancellationToken) =>
        await repository.GetItemAsync(id, cancellationToken) ?? throw ServiceException.NotFound();

    public Task<List<ImportOperation>> OperationsAsync(long id, CancellationToken cancellationToken) => repository.OperationsAsync(id, cancellationToken);

    /// <summary>Walks the import folders now (after an admin put files there)</summary>
    public void Wake() => _wake.Writer.TryWrite(true);

    /// <summary>Places a waiting file where an admin says (or where it was proposed); also a duplicate, when the admin wants it twice</summary>
    public async Task<ImportItem> PlaceAsync(long id, ImportDecision decision, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var item = await ItemAsync(id, cancellationToken);
            if (item.State is not (ImportStates.NeedsDecision or ImportStates.Ready or ImportStates.Duplicate))
            {
                throw new ServiceException(ServiceError.Conflict, "Only files that wait for a decision can be placed");
            }
            var (folder, library) = await ContextAsync(item.LibraryId, cancellationToken);
            var rules = NamingRules.For(library.NamingLanguages);
            var baseName = BaseName(item.Path);
            ImportTarget target;
            if (!string.IsNullOrEmpty(decision.SeriesId))
            {
                var (candidate, url) = (await repository.SeriesAsync(library.Id, cancellationToken)).FirstOrDefault(entry => entry.Candidate.Id == decision.SeriesId);
                if (candidate is null)
                {
                    throw ServiceException.BadRequest("The series is not a series of this library");
                }
                var relative = UploadService.RelativeSeriesFolder(library, url)
                    ?? throw new ServiceException(ServiceError.Conflict, "The series' folder has a name the server cannot write a twin of; pick another series or a new one");
                target = ImportPlanner.Target(candidate.Id, candidate.Title, relative, Number(decision, item), Title(decision, item), baseName, rules);
            }
            else if (!string.IsNullOrWhiteSpace(decision.NewSeries))
            {
                var name = decision.NewSeries.Trim();
                if (name.Length > 200)
                {
                    throw ServiceException.BadRequest("The series name is too long");
                }
                var key = ImportPlanner.Key(name, rules);
                var (existing, url) = (await repository.SeriesAsync(library.Id, cancellationToken))
                    .FirstOrDefault(entry => ImportPlanner.Key(entry.Candidate.Title, rules) == key || ImportPlanner.Key(entry.Candidate.Name, rules) == key);
                // a "new" series that exists already is that series (its folder is the one to join)
                target = existing is not null && UploadService.RelativeSeriesFolder(library, url) is { } relative
                    ? ImportPlanner.Target(existing.Id, existing.Title, relative, Number(decision, item), Title(decision, item), baseName, rules)
                    : ImportPlanner.Target(null, name, FileNameSanitizer.Sanitize(ImportPlanner.NewFolder(name), "Imported"), Number(decision, item),
                        Title(decision, item), baseName, rules);
            }
            else
            {
                var proposal = item.Target ?? throw ServiceException.BadRequest("Pick a series or name a new one: there is no proposal");
                target = decision.Number is null && decision.Title is null
                    ? proposal
                    : ImportPlanner.Target(proposal.SeriesId, proposal.Series, proposal.Folder, Number(decision, item), Title(decision, item), baseName, rules);
            }
            item = item with { Target = target };
            if (LibraryRoots.WriteFolder(library) is null)
            {
                throw new ServiceException(ServiceError.Conflict, "The library has no write folder");
            }
            var placed = await PlaceFileAsync(folder, library, item, cancellationToken);
            if (placed.State != ImportStates.Placed)
            {
                throw new ServiceException(ServiceError.Conflict, placed.Detail ?? placed.Reason ?? "The file could not be placed");
            }
            return placed;
        }
        finally
        {
            _lock.Release();
        }
    }

    private static string? Number(ImportDecision decision, ImportItem item) =>
        decision.Number is not null ? ImportPlanner.NormalizeNumber(decision.Number) : item.Target?.Number;

    private static string? Title(ImportDecision decision, ImportItem item) =>
        decision.Title is not null ? (string.IsNullOrWhiteSpace(decision.Title) ? null : decision.Title.Trim()) : item.Target?.Title;

    /// <summary>Sets a file aside: it moves to the import folder's <c>.rejected</c> folder and is never looked at again</summary>
    public async Task<ImportItem> DiscardAsync(long id, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var item = await ItemAsync(id, cancellationToken);
            if (!ImportStates.Open.Contains(item.State))
            {
                throw new ServiceException(ServiceError.Conflict, "Only files still in the import folder can be set aside");
            }
            var (folder, _) = await ContextAsync(item.LibraryId, cancellationToken);
            var source = FullPath(folder, item.Path);
            if (!File.Exists(source))
            {
                await repository.DeleteItemsAsync([item.Id], cancellationToken);
                throw ServiceException.NotFound("The file is gone from the import folder");
            }
            var aside = MoveAside(folder, item.Path, RejectedFolderName);
            await repository.AddOperationAsync(item.Id, ImportOperationKinds.Move, source, aside, null, cancellationToken);
            logger.LogInformation("Import {Item}: {Path} set aside", item.Id, item.Path);
            return await repository.UpdateItemAsync(item with
            {
                State = ImportStates.Discarded,
                OriginalPath = aside,
                PlacedDate = clock.GetUtcNow().UtcDateTime,
            }, cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Identifies a waiting file again (after ComicInfo was added, a catalogue answered, or the library changed)</summary>
    public async Task<ImportItem> CheckAgainAsync(long id, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var item = await ItemAsync(id, cancellationToken);
            if (!ImportStates.Open.Contains(item.State))
            {
                throw new ServiceException(ServiceError.Conflict, "Only files still in the import folder can be checked again");
            }
            var updated = await repository.UpdateItemAsync(item with
            {
                State = ImportStates.Waiting,
                Reason = null,
                Detail = null,
                Clues = [],
                Target = null,
                DuplicateBookId = null,
                FileHash = "",
            }, cancellationToken);
            Wake();
            return updated;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Undoes a placement: the original goes back to where it was in the import folder (from <c>.imported</c>, or the placed file
    /// when the original was deleted already), the book and its file are deleted, and the file waits for a decision from then on (it
    /// is never placed by itself again). Refused when the placed file was changed since (its hash differs).
    /// </summary>
    public async Task<ImportItem> UndoAsync(long id, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var item = await ItemAsync(id, cancellationToken);
            if (item.State != ImportStates.Placed)
            {
                throw new ServiceException(ServiceError.Conflict, "Only placed files can be undone");
            }
            var (folder, library) = await ContextAsync(item.LibraryId, cancellationToken);
            var back = FullPath(folder, item.Path);
            if (File.Exists(back) || Directory.Exists(back))
            {
                throw new ServiceException(ServiceError.Conflict, "A file with this name is in the import folder again");
            }
            var placedExists = item.PlacedPath is not null && File.Exists(item.PlacedPath);
            if (placedExists && await comicFiles.ComputeHashAsync(item.PlacedPath!, cancellationToken) != item.FileHash)
            {
                throw new ServiceException(ServiceError.Conflict, "The placed file was changed since it was imported; it is left as it is");
            }
            var originalExists = item.OriginalPath is not null && File.Exists(item.OriginalPath) && Inside(folder, item.OriginalPath);
            if (!originalExists && !placedExists)
            {
                throw new ServiceException(ServiceError.Conflict, "Neither the placed file nor the original exists any more");
            }
            Directory.CreateDirectory(Path.GetDirectoryName(back)!);
            if (originalExists)
            {
                File.Move(item.OriginalPath!, back);
                await repository.AddOperationAsync(item.Id, ImportOperationKinds.Move, item.OriginalPath!, back, item.FileHash, cancellationToken);
            }
            else
            {
                File.Copy(item.PlacedPath!, back);
                await repository.AddOperationAsync(item.Id, ImportOperationKinds.Copy, item.PlacedPath!, back, item.FileHash, cancellationToken);
            }
            if (placedExists)
            {
                try
                {
                    LibraryFiles.Delete(library, item.PlacedPath!);
                    await repository.AddOperationAsync(item.Id, ImportOperationKinds.Delete, item.PlacedPath!, null, item.FileHash, cancellationToken);
                }
                catch (LibraryWriteException exception)
                {
                    logger.LogWarning("Import {Item}: the placed file {Path} could not be deleted: {Reason}", item.Id, item.PlacedPath, exception.Message);
                }
            }
            if (item.BookId is not null)
            {
                var stored = await conversions.GetStoredAsync(item.BookId, CancellationToken.None);
                thumbnails.Delete(await uploadRepository.DeleteBookAsync(item.BookId, CancellationToken.None));
                if (stored is not null && File.Exists(stored.File))
                {
                    try
                    {
                        LibraryFiles.Delete(library, stored.File);
                    }
                    catch (IOException exception)
                    {
                        logger.LogWarning("The stored CBZ of book {Book} could not be deleted: {Reason}", item.BookId, exception.Message);
                    }
                }
            }
            if (item.PlacedPath is not null && Path.GetDirectoryName(item.PlacedPath) is { } placedFolder)
            {
                LibraryFiles.DeleteFolderIfEmpty(library, placedFolder);
            }
            var info = new FileInfo(back);
            logger.LogInformation("Import {Item}: placement of {Path} undone", item.Id, item.Path);
            return await repository.UpdateItemAsync(item with
            {
                State = ImportStates.NeedsDecision,
                Reason = ImportReasons.Held,
                Detail = null,
                Held = true,
                BookId = null,
                PlacedPath = null,
                OriginalPath = null,
                PlacedDate = null,
                FileSize = info.Length,
                FileLastModified = info.LastWriteTimeUtc,
            }, cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Deletes the kept originals of placed files now (of one library, or of all); returns how many</summary>
    public async Task<int> DeleteOriginalsAsync(string? libraryId, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            return await DeleteOriginalsAsync(libraryId, null, cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<int> DeleteOriginalsAsync(string? libraryId, DateTime? before, CancellationToken cancellationToken)
    {
        var folders = (await repository.ListFoldersAsync(cancellationToken)).ToDictionary(folder => folder.LibraryId, StringComparer.Ordinal);
        var deleted = 0;
        foreach (var item in await repository.KeptOriginalsAsync(libraryId, before, cancellationToken))
        {
            if (!folders.TryGetValue(item.LibraryId, out var folder) || item.OriginalPath is not { } original)
            {
                continue;
            }
            try
            {
                // only inside the import folder's .imported folder, and never through a link
                if (File.Exists(original) && Inside(folder, original) && new FileInfo(original).LinkTarget is null)
                {
                    File.Delete(original);
                    await repository.AddOperationAsync(item.Id, ImportOperationKinds.Delete, original, null, item.FileHash, cancellationToken);
                    DeleteEmptyFolders(Path.Join(folder.Path, ImportedFolderName), Path.GetDirectoryName(original));
                }
                await repository.UpdateItemAsync(item with { OriginalPath = null }, cancellationToken);
                deleted++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("Import {Item}: the original {Path} could not be deleted: {Reason}", item.Id, original, exception.Message);
            }
        }
        if (deleted > 0)
        {
            logger.LogInformation("Deleted {Count} originals of placed imports", deleted);
        }
        return deleted;
    }

    /// <summary>The first page of a file as a small JPEG (for the Import page), null when there is none to show</summary>
    public async Task<bool> CoverAsync(long id, Stream destination, CancellationToken cancellationToken)
    {
        var item = await ItemAsync(id, cancellationToken);
        var folder = await repository.GetFolderAsync(item.LibraryId, cancellationToken) ?? throw ServiceException.NotFound();
        var path = ImportStates.Open.Contains(item.State) ? FullPath(folder, item.Path) : item.OriginalPath ?? item.PlacedPath;
        if (path is null || !File.Exists(path) || comicFiles.DetectFormat(path)?.Format is not { } format || format is BookFormat.Pdf or BookFormat.Acbf)
        {
            return false;
        }
        using var archive = comicFiles.Open(path, format: format);
        if (archive.IsSolid)
        {
            return false;
        }
        var analysis = await Task.Run(() => comicFiles.Analyze(path, new BookAnalysisOptions { AnalyzeDimensions = false }, cancellationToken), cancellationToken);
        var entryName = analysis.Pages.Count > 0 ? analysis.Pages[0].FileName : analysis.CoverEntryName;
        if (entryName is null || archive.FindEntry(entryName) is not { } entry)
        {
            return false;
        }
        await using var source = archive.OpenEntry(entry);
        await images.CreateThumbnailAsync(source, destination, 300, 450, cancellationToken);
        return true;
    }

    // ----- the background work -----

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (!pause.IsPaused)
                    {
                        await RunOnceAsync(stoppingToken);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogError(exception, "The import folders could not be processed");
                }
                using var tick = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                tick.CancelAfter(Tick);
                try
                {
                    await _wake.Reader.ReadAsync(tick.Token);
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                    // the tick
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // shutdown
        }
    }

    /// <summary>One round: every import folder is walked, every file that is ready is handled, old originals are deleted</summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        var folders = await repository.ListFoldersAsync(cancellationToken);
        var all = await libraries.ListAsync(LibraryAccess.All, cancellationToken);
        foreach (var folder in folders)
        {
            if (all.FirstOrDefault(library => library.Id == folder.LibraryId) is not { } library || Problem(folder, library, all, folders) is { } problem
                && !problem.StartsWith("The library has no write folder", StringComparison.Ordinal))
            {
                continue;
            }
            await ProcessFolderAsync(folder, library, cancellationToken);
            if (pause.IsPaused)
            {
                return;
            }
        }
        var now = clock.GetUtcNow();
        if (now - _lastPurge >= TimeSpan.FromHours(1))
        {
            _lastPurge = now;
            await _lock.WaitAsync(cancellationToken);
            try
            {
                await DeleteOriginalsAsync(null, now.UtcDateTime.AddDays(-Math.Max(0, options.ImportKeepOriginalsDays)), cancellationToken);
                await repository.PruneAsync(now.UtcDateTime - HistoryKept, cancellationToken);
            }
            finally
            {
                _lock.Release();
            }
        }
    }

    private async Task ProcessFolderAsync(ImportFolder folder, Library library, CancellationToken cancellationToken)
    {
        var known = await repository.OpenItemsAsync(folder.LibraryId, cancellationToken);
        var found = Walk(folder.Path);
        // files that left the import folder (moved or deleted by hand) are forgotten
        var gone = known.Values.Where(item => !found.ContainsKey(item.Path)).Select(item => item.Id).ToList();
        if (gone.Count > 0)
        {
            await repository.DeleteItemsAsync(gone, cancellationToken);
        }
        var settle = TimeSpan.FromSeconds(Math.Max(0, options.ImportSettleSeconds));
        foreach (var (path, info) in found)
        {
            if (pause.IsPaused)
            {
                return;
            }
            var modified = Truncate(info.LastWriteTimeUtc);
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
                }, cancellationToken);
            }
            if (item.State != ImportStates.Waiting || clock.GetUtcNow().UtcDateTime - modified < settle)
            {
                continue;
            }
            await WaitForReadersAsync(cancellationToken);
            await _lock.WaitAsync(cancellationToken);
            try
            {
                // the decision may have changed meanwhile (an admin's action)
                if (await repository.GetItemAsync(item.Id, cancellationToken) is { State: ImportStates.Waiting } current)
                {
                    await HandleAsync(folder, library, current, cancellationToken);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Import {Item} ({Path}) failed", item.Id, item.Path);
                await repository.UpdateItemAsync(item with { State = ImportStates.Failed, Reason = ImportReasons.Unreadable, Detail = "The file could not be read" },
                    cancellationToken);
            }
            finally
            {
                _lock.Release();
            }
        }
    }

    /// <summary>Checks, identifies and plans one file, and places it when sure (the caller holds the lock)</summary>
    internal async Task<ImportItem> HandleAsync(ImportFolder folder, Library library, ImportItem item, CancellationToken cancellationToken)
    {
        var path = FullPath(folder, item.Path);
        var info = new FileInfo(path);
        if (!info.Exists || info.LinkTarget is not null)
        {
            await repository.DeleteItemsAsync([item.Id], cancellationToken);
            return item;
        }
        if (comicFiles.DetectFormat(path)?.Format is not { } format)
        {
            return await repository.UpdateItemAsync(item with
            {
                State = ImportStates.Failed,
                Reason = ImportReasons.NotABook,
                Detail = "Not a supported book format (CBZ, CBR, CB7, CBT, PDF, EPUB, ACBF)",
            }, cancellationToken);
        }
        var analysis = await Task.Run(() => comicFiles.Analyze(path, new BookAnalysisOptions { AnalyzeDimensions = false }, cancellationToken), cancellationToken);
        item = item with { Format = format.ToString().ToUpperInvariant(), Pages = analysis.Pages.Count };
        if (UploadService.Problem(analysis, format, info.Length) is { } problem)
        {
            return await repository.UpdateItemAsync(item with { State = ImportStates.Failed, Reason = ImportReasons.Unreadable, Detail = problem }, cancellationToken);
        }
        var hash = await comicFiles.ComputeHashAsync(path, cancellationToken);
        item = item with { FileHash = hash };

        var rules = NamingRules.For(library.NamingLanguages);
        // a source that said nothing (a file name without series or number) is no clue
        var clues = (await CluesAsync(library, path, item.Path, format, analysis, rules, cancellationToken))
            .Where(clue => !string.IsNullOrWhiteSpace(clue.Series) || clue.Number is not null || clue.Title is not null || clue.Isbn is not null)
            .ToList();
        var isbn = clues.Select(clue => clue.Isbn).FirstOrDefault(value => value is not null);
        item = item with { Clues = clues };

        var plan = await PlanAsync(library, clues, BaseName(item.Path), rules, cancellationToken);
        item = item with { Target = plan.Target };
        if (await repository.FindDuplicateAsync(library.Id, hash, isbn, cancellationToken) is { } duplicate)
        {
            logger.LogInformation("Import {Item}: {Path} is in the library already ({Reason})", item.Id, item.Path, duplicate.Reason);
            return await repository.UpdateItemAsync(item with { State = ImportStates.Duplicate, Reason = duplicate.Reason, DuplicateBookId = duplicate.BookId },
                cancellationToken);
        }
        if (!plan.Sure)
        {
            return await repository.UpdateItemAsync(item with { State = ImportStates.NeedsDecision, Reason = plan.Reason }, cancellationToken);
        }
        if (item.Held)
        {
            return await repository.UpdateItemAsync(item with { State = ImportStates.NeedsDecision, Reason = ImportReasons.Held }, cancellationToken);
        }
        if (LibraryRoots.WriteFolder(library) is null)
        {
            return await repository.UpdateItemAsync(item with { State = ImportStates.NeedsDecision, Reason = ImportReasons.NoWriteFolder }, cancellationToken);
        }
        if (folder.Mode == ImportModes.Ask)
        {
            return await repository.UpdateItemAsync(item with { State = ImportStates.Ready, Reason = ImportReasons.AskMode }, cancellationToken);
        }
        return await PlaceFileAsync(folder, library, item, cancellationToken);
    }

    /// <summary>What the file says about itself, and what its ISBN says (barcode and catalogues, when the library allows them)</summary>
    private async Task<List<ImportClue>> CluesAsync(Library library, string path, string relativePath, BookFormat format, BookAnalysis analysis, NamingRules rules,
        CancellationToken cancellationToken)
    {
        var clues = new List<ImportClue>();
        if (analysis.ComicInfo is { } comicInfo)
        {
            clues.Add(new ImportClue(ImportSources.ComicInfo, Clean(comicInfo.Series), Clean(comicInfo.Number), Clean(comicInfo.Title), Isbn.Normalize(comicInfo.GTIN)));
        }
        if (analysis.Epub?.Metadata is { } metadata)
        {
            var fromEpub = comicFiles.ToComicInfo(metadata);
            clues.Add(new ImportClue(ImportSources.Epub, Clean(fromEpub.Series), Clean(fromEpub.Number), Clean(fromEpub.Title),
                Isbn.Normalize(metadata.Isbn) ?? Isbn.Normalize(fromEpub.GTIN)));
        }
        var baseName = BaseName(relativePath);
        var parsed = BookNameParser.Parse(baseName, rules);
        clues.Add(new ImportClue(ImportSources.FileName, parsed.Series, parsed.Number, parsed.Title));
        var parent = relativePath.Contains('/') ? relativePath[..relativePath.LastIndexOf('/')] : null;
        if (parent is not null)
        {
            var folderName = parent.Contains('/') ? parent[(parent.LastIndexOf('/') + 1)..] : parent;
            clues.Add(new ImportClue(ImportSources.Folder, SeriesNameChooser.Choose(folderName, [parsed.Series], rules)));
        }

        var isbn = clues.Select(clue => clue.Isbn).FirstOrDefault(value => value is not null);
        if (isbn is null && library.ImportBarcodeIsbn && !analysis.IsSolid && analysis.Pages.Count > 0 && format is not (BookFormat.Pdf or BookFormat.Acbf))
        {
            isbn = await ReadBarcodeAsync(path, format, analysis.Pages[^1].FileName, cancellationToken);
            if (isbn is not null)
            {
                clues.Add(new ImportClue(ImportSources.Barcode, Isbn: isbn));
            }
        }
        if (isbn is not null && library.LookupIsbnMetadata)
        {
            foreach (var source in catalogues.SourcesFor(isbn))
            {
                if (catalogues.BlockedUntil(source) is not null)
                {
                    continue;
                }
                var answer = await catalogues.LookupAsync(source, isbn, cancellationToken);
                if (answer is { Outcome: CatalogueOutcome.Found, Record: { } record } && (record.Series is not null || record.Title is not null))
                {
                    clues.Add(new ImportClue(ImportSources.Catalogue, Clean(record.Series), Clean(record.Number), Clean(record.Title), isbn, source));
                    if (record.Series is not null)
                    {
                        break;
                    }
                }
            }
        }
        return clues;
    }

    private async Task<string?> ReadBarcodeAsync(string path, BookFormat format, string lastPage, CancellationToken cancellationToken)
    {
        try
        {
            using var archive = comicFiles.Open(path, format: format);
            if (archive.FindEntry(lastPage) is not { } entry)
            {
                return null;
            }
            await using var page = archive.OpenEntry(entry);
            var result = await images.ReadLuminanceAsync(page, barcodeReader.MinLongEdge, barcodeReader.Find, cancellationToken, WorkPriority.Background);
            return result?.Isbn;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogDebug(exception, "The barcode of {Path} could not be read", path);
            return null;
        }
    }

    private async Task<ImportPlan> PlanAsync(Library library, IReadOnlyList<ImportClue> clues, string baseName, NamingRules rules, CancellationToken cancellationToken)
    {
        var series = (await repository.SeriesAsync(library.Id, cancellationToken))
            .Select(entry => entry.Candidate with { Folder = UploadService.RelativeSeriesFolder(library, entry.Url) })
            .ToList();
        // only the series the plan points at needs its numbers: planned once without, then again with them
        var numbers = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        var plan = ImportPlanner.Plan(clues, series, id => numbers.TryGetValue(id, out var set) ? set : new HashSet<string>(), baseName, rules);
        if (plan.Target?.SeriesId is { } seriesId)
        {
            var taken = (await repository.NumbersAsync(seriesId, cancellationToken)).Select(ImportPlanner.NormalizeNumber).OfType<string>().ToHashSet(StringComparer.Ordinal);
            numbers[seriesId] = taken;
            plan = ImportPlanner.Plan(clues, series, id => numbers.TryGetValue(id, out var set) ? set : new HashSet<string>(), baseName, rules);
        }
        return plan;
    }

    /// <summary>Copies the file into the library (checked against its hash), then moves the original to <c>.imported</c> (the caller holds the lock)</summary>
    private async Task<ImportItem> PlaceFileAsync(ImportFolder folder, Library library, ImportItem item, CancellationToken cancellationToken)
    {
        var target = item.Target ?? throw new InvalidOperationException("No target");
        var source = FullPath(folder, item.Path);
        var info = new FileInfo(source);
        if (!info.Exists || info.Length != item.FileSize || Truncate(info.LastWriteTimeUtc) != item.FileLastModified)
        {
            // changed since it was checked: checked again
            return await repository.UpdateItemAsync(item with { State = ImportStates.Waiting, FileHash = "" }, cancellationToken);
        }
        var needed = item.FileSize + Math.Max(0, options.UploadReserveBytes);
        if (disk.Available(paths.UploadsPath) < needed || disk.Available(LibraryRoots.WriteFolder(library)!) < needed)
        {
            return await repository.UpdateItemAsync(item with
            {
                State = ImportStates.NeedsDecision,
                Reason = ImportReasons.PlaceFailed,
                Detail = "Not enough free disk space",
            }, cancellationToken);
        }
        Directory.CreateDirectory(paths.UploadsPath);
        var temp = Path.Join(paths.UploadsPath, $"{TempPrefix}{item.Id}-{Guid.NewGuid():N}.part");
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous))
            {
                await input.CopyToAsync(output, 1024 * 1024, cancellationToken);
                await output.FlushAsync(cancellationToken);
                output.Flush(flushToDisk: true);
            }
            string bookId;
            string placed;
            try
            {
                (bookId, placed) = await uploads.StoreImportedAsync(library, target.Folder, target.FileName, temp, item.FileSize, item.FileHash, cancellationToken);
            }
            catch (ServiceException exception)
            {
                var taken = exception.Error == ServiceError.Conflict && exception.Message.Contains("already exists", StringComparison.Ordinal);
                logger.LogInformation("Import {Item}: {Path} not placed: {Reason}", item.Id, item.Path, exception.Message);
                return await repository.UpdateItemAsync(item with
                {
                    State = ImportStates.NeedsDecision,
                    Reason = taken ? ImportReasons.NameTaken : ImportReasons.PlaceFailed,
                    Detail = taken ? null : exception.Message,
                }, cancellationToken);
            }
            await repository.AddOperationAsync(item.Id, ImportOperationKinds.Copy, source, placed, item.FileHash, cancellationToken);
            string? original = null;
            try
            {
                original = MoveAside(folder, item.Path, ImportedFolderName);
                await repository.AddOperationAsync(item.Id, ImportOperationKinds.Move, source, original, item.FileHash, cancellationToken);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // the book is in the library; the original stays where it was (an admin can delete it)
                logger.LogWarning("Import {Item}: the original {Path} could not be moved aside: {Reason}", item.Id, item.Path, exception.Message);
            }
            logger.LogInformation("Import {Item}: {Path} placed as {Placed} (book {Book})", item.Id, item.Path, placed, bookId);
            var done = await repository.UpdateItemAsync(item with
            {
                State = ImportStates.Placed,
                Reason = null,
                Detail = null,
                BookId = bookId,
                PlacedPath = placed,
                OriginalPath = original,
                PlacedDate = clock.GetUtcNow().UtcDateTime,
            }, cancellationToken);
            if (options.ImportKeepOriginalsDays <= 0 && original is not null)
            {
                await DeleteOriginalsAsync(library.Id, null, cancellationToken);
                done = await ItemAsync(done.Id, cancellationToken);
            }
            return done;
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    // ----- files -----

    private async Task<(ImportFolder Folder, Library Library)> ContextAsync(string libraryId, CancellationToken cancellationToken)
    {
        var folder = await repository.GetFolderAsync(libraryId, cancellationToken) ?? throw ServiceException.NotFound();
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken) ?? throw ServiceException.NotFound();
        return (folder, library);
    }

    /// <summary>
    /// The book files of an import folder by path relative to it ('/' separated): no dot files or folders (<c>.imported</c>,
    /// <c>.rejected</c>), no NAS system folders, no links, no files still being downloaded; at most <see cref="MaxFilesPerWalk"/>
    /// </summary>
    internal static Dictionary<string, FileInfo> Walk(string root)
    {
        var found = new Dictionary<string, FileInfo>(StringComparer.Ordinal);
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        var enumeration = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = false, AttributesToSkip = FileAttributes.ReparsePoint };
        while (pending.Count > 0 && found.Count < MaxFilesPerWalk)
        {
            var directory = pending.Pop();
            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = directory.EnumerateFileSystemInfos("*", enumeration).ToList();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var entry in entries.OrderBy(entry => entry.Name, StringComparer.Ordinal))
            {
                if (entry.Name.StartsWith('.') || entry.Name is "@eaDir" or "#recycle" or "#snapshot" || entry.LinkTarget is not null)
                {
                    continue;
                }
                if (entry is DirectoryInfo sub)
                {
                    pending.Push(sub);
                }
                else if (entry is FileInfo file && BookFormats.IsBookFile(file.Name)
                    && !PartialEndings.Any(ending => file.Name.EndsWith(ending, StringComparison.OrdinalIgnoreCase)))
                {
                    found[Path.GetRelativePath(root, file.FullName).Replace('\\', '/')] = file;
                    if (found.Count >= MaxFilesPerWalk)
                    {
                        break;
                    }
                }
            }
        }
        return found;
    }

    /// <summary>The full path of a file of an import folder; refused when it would leave the folder</summary>
    private static string FullPath(ImportFolder folder, string relative)
    {
        var path = Path.GetFullPath(Path.Join(folder.Path, relative));
        if (!PathSafety.IsUnder(path, folder.Path) || relative.Split('/').Any(component => component is "" or "." or ".."))
        {
            throw new InvalidOperationException("The path leaves the import folder");
        }
        return path;
    }

    private static bool Inside(ImportFolder folder, string path)
    {
        try
        {
            return PathSafety.IsUnder(PathSafety.GetCanonicalPath(path), folder.Path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Moves a file of the import folder into its hidden <paramref name="aside"/> folder, at the same relative path (a free name when taken)</summary>
    private static string MoveAside(ImportFolder folder, string relative, string aside)
    {
        var source = FullPath(folder, relative);
        var target = Path.Join(folder.Path, aside, relative);
        if (!PathSafety.IsUnder(Path.GetFullPath(target), Path.Join(folder.Path, aside)))
        {
            throw new IOException("The path leaves the import folder");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var extension = Path.GetExtension(target);
        var stem = target[..^extension.Length];
        for (var attempt = 2; File.Exists(target) || Directory.Exists(target); attempt++)
        {
            target = $"{stem} ({attempt.ToString(System.Globalization.CultureInfo.InvariantCulture)}){extension}";
        }
        File.Move(source, target);
        DeleteEmptyFolders(folder.Path, Path.GetDirectoryName(source));
        return target;
    }

    /// <summary>Removes empty folders from <paramref name="folder"/> up to (not including) <paramref name="root"/></summary>
    private static void DeleteEmptyFolders(string root, string? folder)
    {
        while (folder is not null && PathSafety.IsUnder(folder, root) && Path.TrimEndingDirectorySeparator(folder) != Path.TrimEndingDirectorySeparator(root))
        {
            try
            {
                if (Directory.EnumerateFileSystemEntries(folder).Any())
                {
                    return;
                }
                Directory.Delete(folder);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return;
            }
            folder = Path.GetDirectoryName(folder);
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

    /// <summary>The file name without folder and book extension</summary>
    private static string BaseName(string relative)
    {
        var name = relative.Contains('/') ? relative[(relative.LastIndexOf('/') + 1)..] : relative;
        while (BookFormats.IsBookFile(name))
        {
            name = name[..^Path.GetExtension(name).Length];
        }
        return name;
    }

    /// <summary>Times are compared at the millisecond the database keeps</summary>
    private static DateTime Truncate(DateTime value)
    {
        var utc = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
        return new DateTime(utc.Ticks - (utc.Ticks % TimeSpan.TicksPerMillisecond), DateTimeKind.Utc);
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
