using System.Threading.Channels;

namespace StripWolf.Server.Application.Imports;

/// <summary>An admin's decision for an imported file (all optional: the proposal is taken for what is left out)</summary>
/// <param name="SeriesId">An existing series of the library</param>
/// <param name="NewSeries">The title of a new series (its folder is named after it)</param>
/// <param name="Replace">Replace the library's copy (<see cref="ImportItem.DuplicateBookId"/>) with this file: it is hidden, never deleted</param>
public sealed record ImportDecision(string? SeriesId, string? NewSeries, string? Number, string? Title, bool Replace = false);

/// <summary>
/// Import folders (docs/imports.md). Each library can have one: files put there (a Humble Bundle download, a new album) are found
/// by a walk every <see cref="Tick"/>, imported once they stop changing, checked like uploads, identified (ComicInfo.xml, EPUB
/// metadata, file and folder name, the barcode's ISBN and the online catalogues for it, when the library allows them), compared with
/// the library (the same file or ISBN), and planned (<see cref="ImportPlanner"/>). A file the server is sure about is placed right
/// away (mode <see cref="ImportModes.WhenSure"/>): copied into the library's write folder, into the series' folder or a new one,
/// under the series' naming, checked against its hash and registered; the original moves to the import folder's <c>.imported</c>
/// folder, where it stays <see cref="StripWolfOptions.ImportKeepOriginalsDays"/> days. Every other file waits for an admin.
/// Files that are no comics (<see cref="ImportFolder.CleanUp"/>: .nfo, .nzb, loose images ...) move to <c>.imported</c> too, and are
/// deleted after the same days.
/// Every file operation is recorded, so a placement can be undone. By itself the server never deletes a file of the import folder
/// except those kept in <c>.imported</c>; it never writes into a library's root (unless the library is writable and has no write folder).
/// A file the library would convert (a PDF, comic EPUB, solid RAR/7z or ACBF, <see cref="ConversionService.ConvertsBeforePlacing"/>)
/// is converted to CBZ first, into <c>DataPath/imports</c>: its barcode and imprint pages are read there, and that CBZ is placed. A
/// placed CBZ gets the series, number, title and ISBN the import found in its ComicInfo.xml where that has none
/// (<see cref="PlacedComicInfo"/>).
/// A file whose book the library has already (the same ISBN, or the same series and number) but in another file is compared with the
/// library's copy (<see cref="ImportQuality"/>); a clearly better one replaces it when the server is sure it is the same book: it is
/// placed as a new book that supersedes the library's copy, which is hidden, never changed or deleted.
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
    BookIdentifier identifier,
    BookPreparer preparer,
    LooseBookService looseBooks,
    IImageProcessor images,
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

    /// <summary>The folder under the data path that holds the CBZs files are converted to before they are placed</summary>
    public const string WorkFolderName = "imports";

    /// <summary>Files looked at per walk of one folder; more are found by later walks once these are done</summary>
    public const int MaxFilesPerWalk = 2_000;

    /// <summary>The longest pause before one file while someone reads (reading never stops the work for good)</summary>
    private static readonly TimeSpan MaxReaderPause = TimeSpan.FromSeconds(10);

    /// <summary>Placed items whose original is gone are listed this long, then forgotten</summary>
    private static readonly TimeSpan HistoryKept = TimeSpan.FromDays(90);

    /// <summary>
    /// An empty folder is removed once nothing changed in it for this long: someone who makes a folder first and then looks for the files
    /// to put into it keeps it
    /// </summary>
    internal static readonly TimeSpan EmptyFolderAge = TimeSpan.FromHours(1);

    /// <summary>Endings of files that are still being written by a browser, a download tool or a copy</summary>
    private static readonly string[] PartialEndings = [".part", ".partial", ".crdownload", ".download", ".tmp", ".temp", ".filepart", ".!qb", ".opdownload"];

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly SemaphoreSlim _round = new(1, 1);
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private DateTimeOffset _lastPurge = DateTimeOffset.MinValue;

    /// <summary>The libraries whose waiting files were planned again since the server started (<see cref="PlanAgainAsync"/>)</summary>
    private readonly HashSet<string> _plannedAgain = new(StringComparer.Ordinal);

    /// <summary>Files that could not be moved aside: tried again an hour later, not on every walk</summary>
    private readonly HashSet<string> _notCleanedUp = new(StringComparer.Ordinal);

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
    public async Task<ImportFolder> SaveFolderAsync(string libraryId, string? path, string? mode, IReadOnlyList<string>? cleanUp, CancellationToken cancellationToken)
    {
        _ = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken) ?? throw ServiceException.NotFound();
        mode = string.IsNullOrEmpty(mode) ? ImportModes.WhenSure : mode;
        if (!ImportModes.All.Contains(mode))
        {
            throw ServiceException.BadRequest("mode must be one of " + string.Join(", ", ImportModes.All));
        }
        var current = await repository.GetFolderAsync(libraryId, cancellationToken);
        IReadOnlyList<string> endings;
        try
        {
            endings = cleanUp is null ? current?.CleanUp ?? ImportCleanUp.Default : ImportCleanUp.Normalize(cleanUp);
        }
        catch (ArgumentException exception)
        {
            throw ServiceException.BadRequest(exception.Message);
        }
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
        var saved = await repository.SaveFolderAsync(libraryId, canonical, mode, endings, cancellationToken);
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
            var baseName = BookIdentifier.BaseName(item.Path);
            ImportTarget target;
            // a one-shot the admin picked as the series: it joins the series the file starts
            ImportOneshot? joins = null;
            var replaces = decision.SeriesId is null && decision.NewSeries is null && decision.Number is null && decision.Title is null
                ? item.ReplacesBookId
                : null;
            if (decision.Replace)
            {
                if (item.DuplicateBookId is null || item.Reason == ImportReasons.SameFile)
                {
                    throw new ServiceException(ServiceError.Conflict, "Only a duplicate in another file can replace the library's copy");
                }
                var book = await repository.LibraryBookAsync(await LiveBookAsync(item.DuplicateBookId, cancellationToken), cancellationToken)
                    ?? throw new ServiceException(ServiceError.Conflict, "The library's copy is gone; check the file again");
                target = ReplacementTarget(library, book, item)
                    ?? throw new ServiceException(ServiceError.Conflict, "The series' folder has a name the server cannot write a twin of");
                replaces = book.Id;
            }
            else if (!string.IsNullOrEmpty(decision.SeriesId))
            {
                var (candidate, url) = (await repository.SeriesAsync(library.Id, cancellationToken)).FirstOrDefault(entry => entry.Candidate.Id == decision.SeriesId);
                if (candidate is not null)
                {
                    var relative = UploadService.RelativeSeriesFolder(library, url)
                        ?? throw new ServiceException(ServiceError.Conflict, "The series' folder has a name the server cannot write a twin of; pick another series or a new one");
                    target = ImportPlanner.Target(candidate.Id, candidate.Title, relative, Number(decision, item), Title(decision, item), baseName, rules);
                }
                else
                {
                    // a one-shot (a loose book in the root or the one-shots folder) has no folder to join: the file starts the series of
                    // its title (or joins a series of that name) and the one-shot joins it, so there is one series, not two
                    joins = await repository.OneshotAsync(library.Id, decision.SeriesId, cancellationToken)
                        ?? throw ServiceException.BadRequest("The series is not a series of this library");
                    target = await NamedSeriesTargetAsync(library, joins.Title, decision, item, baseName, rules, cancellationToken);
                }
            }
            else if (!string.IsNullOrWhiteSpace(decision.NewSeries))
            {
                var name = decision.NewSeries.Trim();
                if (name.Length > 200)
                {
                    throw ServiceException.BadRequest("The series name is too long");
                }
                target = await NamedSeriesTargetAsync(library, name, decision, item, baseName, rules, cancellationToken);
            }
            else
            {
                var proposal = item.Target ?? throw ServiceException.BadRequest("Pick a series or name a new one: there is no proposal");
                target = decision.Number is null && decision.Title is null
                    ? proposal
                    : ImportPlanner.Target(proposal.SeriesId, proposal.Series, proposal.Folder, Number(decision, item), Title(decision, item), baseName, rules);
            }
            item = item with { Target = target, ReplacesBookId = replaces };
            if (LibraryRoots.WriteFolder(library) is null)
            {
                throw new ServiceException(ServiceError.Conflict, "The library has no write folder");
            }
            var placed = await PlaceFileAsync(folder, library, item, cancellationToken);
            if (placed.State != ImportStates.Placed)
            {
                throw new ServiceException(ServiceError.Conflict, placed.Detail ?? placed.Reason ?? "The file could not be placed");
            }
            if (joins is not null && target.SeriesId is not null)
            {
                // the one-shot's title named a series the library has: the one-shot joins it (a new series joins it when placed)
                await JoinOneshotsAsync(library, placed, [joins], cancellationToken);
            }
            return placed;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Where a file goes into the series named <paramref name="name"/>: a series of the library with that name or title (its folder is
    /// the one to join), else a new folder of that name
    /// </summary>
    private async Task<ImportTarget> NamedSeriesTargetAsync(Library library, string name, ImportDecision decision, ImportItem item, string baseName,
        NamingRules rules, CancellationToken cancellationToken)
    {
        var key = ImportPlanner.Key(name, rules);
        var (existing, url) = (await repository.SeriesAsync(library.Id, cancellationToken))
            .FirstOrDefault(entry => ImportPlanner.Key(entry.Candidate.Title, rules) == key || ImportPlanner.Key(entry.Candidate.Name, rules) == key);
        return existing is not null && UploadService.RelativeSeriesFolder(library, url) is { } relative
            ? ImportPlanner.Target(existing.Id, existing.Title, relative, Number(decision, item), Title(decision, item), baseName, rules)
            : ImportPlanner.Target(null, name, FileNameSanitizer.Sanitize(ImportPlanner.NewFolder(name), "Imported"), Number(decision, item),
                Title(decision, item), baseName, rules);
    }

    /// <summary>
    /// Joins one-shots to the series a placed file is in (docs/loose-books.md: their files are not moved) and records each in the
    /// journal, so an undo takes it out again. A join that fails leaves the file placed: the Loose books page offers it.
    /// </summary>
    private async Task JoinOneshotsAsync(Library library, ImportItem placed, IReadOnlyCollection<ImportOneshot> oneshots, CancellationToken cancellationToken)
    {
        if (oneshots.Count == 0)
        {
            return;
        }
        if (placed.BookId is null || await repository.LibraryBookAsync(placed.BookId, cancellationToken) is not { Oneshot: false } book)
        {
            logger.LogWarning("Import {Item}: one-shots not joined: the placed book is not in a series", placed.Id);
            return;
        }
        foreach (var oneshot in oneshots)
        {
            var result = await looseBooks.JoinAsync(library.Id, [(oneshot.BookId, book.SeriesId)], null, LibraryAccess.All, cancellationToken);
            if (result is not { Joined: 1 })
            {
                logger.LogWarning("Import {Item}: the one-shot {Path} could not be joined to series {Series}", placed.Id, oneshot.BookUrl, book.SeriesTitle);
                continue;
            }
            await repository.AddOperationAsync(placed.Id, ImportOperationKinds.Join, oneshot.BookUrl, book.SeriesUrl, null, cancellationToken);
            logger.LogInformation("Import {Item}: the one-shot {Path} joined series {Series}", placed.Id, oneshot.BookUrl, book.SeriesTitle);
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
            DeleteWorkFile(item.Id);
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

    /// <summary>
    /// Deletes a file an admin does not want (typically a duplicate the library has already): a file still in the import folder,
    /// or one set aside in its <c>.rejected</c> folder. The file is gone for good and the entry is forgotten. Only a file inside
    /// the import folder is deleted, never through a link.
    /// </summary>
    public async Task DeleteFileAsync(long id, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var item = await ItemAsync(id, cancellationToken);
            var (folder, _) = await ContextAsync(item.LibraryId, cancellationToken);
            await DeleteFileAsync(folder, item, cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>The states whose files can be deleted all at once: duplicates and files set aside</summary>
    public static readonly IReadOnlyList<string> DeletableAllAtOnce = [ImportStates.Duplicate, ImportStates.Discarded];

    /// <summary>
    /// Deletes every file of one state (<see cref="DeletableAllAtOnce"/>) like <see cref="DeleteFileAsync(long, CancellationToken)"/>,
    /// of one library or of all; a file that cannot be deleted is skipped. Returns how many were deleted.
    /// </summary>
    public async Task<int> DeleteAllAsync(string? libraryId, string state, CancellationToken cancellationToken)
    {
        if (!DeletableAllAtOnce.Contains(state))
        {
            throw new ServiceException(ServiceError.BadRequest, "Only duplicates or files set aside can be deleted all at once");
        }
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var deleted = 0;
            var folders = new Dictionary<string, ImportFolder>(StringComparer.Ordinal);
            foreach (var item in await repository.ListItemsAsync(libraryId, [state], int.MaxValue, cancellationToken))
            {
                if (item.Quality?.Verdict == ImportQualityVerdicts.Better)
                {
                    // a better copy than the library's is no file to throw away unseen
                    continue;
                }
                try
                {
                    if (!folders.TryGetValue(item.LibraryId, out var folder))
                    {
                        folder = folders[item.LibraryId] = (await ContextAsync(item.LibraryId, cancellationToken)).Folder;
                    }
                    await DeleteFileAsync(folder, item, cancellationToken);
                    deleted++;
                }
                catch (Exception exception) when (exception is ServiceException or IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    logger.LogWarning("Import {Item}: {Path} could not be deleted: {Reason}", item.Id, item.Path, exception.Message);
                }
            }
            logger.LogInformation("Deleted {Count} import files ({State}) by an admin", deleted, state);
            return deleted;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task DeleteFileAsync(ImportFolder folder, ImportItem item, CancellationToken cancellationToken)
    {
        string path;
        if (ImportStates.Open.Contains(item.State))
        {
            path = FullPath(folder, item.Path);
        }
        else if (item.State == ImportStates.Discarded && item.OriginalPath is { } aside
            && PathSafety.IsUnder(Path.GetFullPath(aside), Path.Join(folder.Path, RejectedFolderName)))
        {
            path = aside;
        }
        else
        {
            throw new ServiceException(ServiceError.Conflict, "Only files waiting in the import folder or set aside can be deleted");
        }
        if (File.Exists(path))
        {
            if (new FileInfo(path).LinkTarget is not null || !Inside(folder, path))
            {
                throw new ServiceException(ServiceError.Conflict, "The file is a link or outside the import folder");
            }
            File.Delete(path);
            var root = item.State == ImportStates.Discarded ? Path.Join(folder.Path, RejectedFolderName) : folder.Path;
            FolderLease.DeleteEmpty(root, Path.GetDirectoryName(path));
        }
        DeleteWorkFile(item.Id);
        // the journal of the entry goes with it (the file is gone, there is nothing left to undo)
        await repository.DeleteItemsAsync([item.Id], cancellationToken);
        logger.LogInformation("Import {Item}: {Path} deleted by an admin", item.Id, item.Path);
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
            DeleteWorkFile(item.Id);
            var updated = await repository.UpdateItemAsync(item with
            {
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
            var placedHash = item.PlacedHash ?? item.FileHash;
            if (placedExists && await comicFiles.ComputeHashAsync(item.PlacedPath!, cancellationToken) != placedHash)
            {
                throw new ServiceException(ServiceError.Conflict, "The placed file was changed since it was imported; it is left as it is");
            }
            var originalExists = item.OriginalPath is not null && File.Exists(item.OriginalPath) && Inside(folder, item.OriginalPath);
            if (!originalExists && !placedExists)
            {
                throw new ServiceException(ServiceError.Conflict, "Neither the placed file nor the original exists any more");
            }
            var relative = item.Path;
            if (!originalExists && item.Converted)
            {
                // the original is deleted already: the placed CBZ comes back, under its own extension
                var slash = item.Path.LastIndexOf('/');
                relative = $"{(slash >= 0 ? item.Path[..(slash + 1)] : "")}{BookIdentifier.BaseName(item.Path)}.cbz";
                back = FullPath(folder, relative);
                if (File.Exists(back) || Directory.Exists(back))
                {
                    throw new ServiceException(ServiceError.Conflict, "A file with this name is in the import folder again");
                }
            }
            using var lease = FolderLease.OpenFor(folder.Path, back);
            if (originalExists)
            {
                File.Move(item.OriginalPath!, back);
                await repository.AddOperationAsync(item.Id, ImportOperationKinds.Move, item.OriginalPath!, back, item.FileHash, cancellationToken);
            }
            else
            {
                File.Copy(item.PlacedPath!, back);
                await repository.AddOperationAsync(item.Id, ImportOperationKinds.Copy, item.PlacedPath!, back, placedHash, cancellationToken);
            }
            if (placedExists)
            {
                try
                {
                    LibraryFiles.Delete(library, item.PlacedPath!);
                    await repository.AddOperationAsync(item.Id, ImportOperationKinds.Delete, item.PlacedPath!, null, placedHash, cancellationToken);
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
            await UnjoinOneshotsAsync(library, item, cancellationToken);
            var info = new FileInfo(back);
            logger.LogInformation("Import {Item}: placement of {Path} undone", item.Id, item.Path);
            return await repository.UpdateItemAsync(item with
            {
                Path = relative,
                State = ImportStates.NeedsDecision,
                Reason = ImportReasons.Held,
                Detail = null,
                Held = true,
                BookId = null,
                PlacedPath = null,
                OriginalPath = null,
                PlacedDate = null,
                PlacedHash = null,
                // the library's copy it replaced is shown again (the replacement is deleted); replacing it again is the admin's choice
                ReplacesBookId = null,
                // the original back: converted again when it is placed; the CBZ back: it is the file now
                Converted = originalExists && item.Converted,
                FileHash = originalExists ? item.FileHash : placedHash,
                FileSize = info.Length,
                FileLastModified = Truncate(info.LastWriteTimeUtc),
            }, cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Takes the one-shots the placement joined to its series out again when that series has no folder left (the placed file was its only
    /// book): they become one-shots again. A series that lives on keeps them.
    /// </summary>
    private async Task UnjoinOneshotsAsync(Library library, ImportItem item, CancellationToken cancellationToken)
    {
        var folders = LibraryFolders.Of(library);
        foreach (var join in (await repository.OperationsAsync(item.Id, cancellationToken))
            .Where(operation => operation is { Kind: ImportOperationKinds.Join, UndoneDate: null, Destination: not null }))
        {
            if (Directory.Exists(join.Destination) || folders.Twin(join.Destination!) is { } twin && Directory.Exists(twin))
            {
                continue;
            }
            if (await looseBooks.UnjoinAsync(library.Id, join.Source, LibraryAccess.All, cancellationToken))
            {
                logger.LogInformation("Import {Item}: the one-shot {Path} is a one-shot again", item.Id, join.Source);
            }
        }
    }

    /// <summary>Deletes the files kept in <c>.imported</c> now, originals of placed files and cleaned-up files (of one library, or of all); returns how many</summary>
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
                    FolderLease.DeleteEmpty(Path.Join(folder.Path, ImportedFolderName), Path.GetDirectoryName(original));
                }
                if (item.State == ImportStates.Removed)
                {
                    // nothing is left of it, and nothing to undo
                    await repository.DeleteItemsAsync([item.Id], cancellationToken);
                }
                else
                {
                    await repository.UpdateItemAsync(item with { OriginalPath = null }, cancellationToken);
                }
                deleted++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("Import {Item}: the original {Path} could not be deleted: {Reason}", item.Id, original, exception.Message);
            }
        }
        if (deleted > 0)
        {
            logger.LogInformation("Deleted {Count} originals and cleaned-up files of the import folders", deleted);
        }
        return deleted;
    }

    /// <summary>The first page of a file as a small JPEG (for the Import page), null when there is none to show</summary>
    public async Task<bool> CoverAsync(long id, Stream destination, CancellationToken cancellationToken)
    {
        var item = await ItemAsync(id, cancellationToken);
        var folder = await repository.GetFolderAsync(item.LibraryId, cancellationToken) ?? throw ServiceException.NotFound();
        var path = ImportStates.Open.Contains(item.State) ? FullPath(folder, item.Path) : item.OriginalPath ?? item.PlacedPath;
        if (ImportStates.Open.Contains(item.State) && item.Converted && File.Exists(WorkFile(item.Id)))
        {
            path = WorkFile(item.Id);
        }
        if (path is null || !File.Exists(path) || comicFiles.DetectFormat(path)?.Format is not { } format || format is BookFormat.Pdf or BookFormat.Acbf)
        {
            return false;
        }
        using var archive = comicFiles.Open(path, format: format);
        if (archive.IsSolid)
        {
            return false;
        }
        var analysis = await preparer.AnalyzeAsync(path, cancellationToken);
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
            // the saved pause first: without it the first round after a start ran while an admin had paused the background work
            await pause.LoadAsync(stoppingToken);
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

    /// <summary>
    /// One round: every import folder is walked, every file that is ready is handled; once an hour old originals and empty folders are
    /// deleted
    /// </summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        // one at a time: two rounds would both add the files they find
        await _round.WaitAsync(cancellationToken);
        try
        {
            await RoundAsync(cancellationToken);
        }
        finally
        {
            _round.Release();
        }
    }

    private async Task RoundAsync(CancellationToken cancellationToken)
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
            if (!pause.IsPaused)
            {
                await CleanUpAsync(folder, library, cancellationToken);
                await PlanAgainAsync(folder, library, cancellationToken);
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
            _notCleanedUp.Clear();
            await _lock.WaitAsync(cancellationToken);
            try
            {
                await DeleteOriginalsAsync(null, now.UtcDateTime.AddDays(-Math.Max(0, options.ImportKeepOriginalsDays)), cancellationToken);
                await repository.PruneAsync(now.UtcDateTime - HistoryKept, cancellationToken);
                await DeleteStaleWorkFilesAsync(cancellationToken);
                if (!pause.IsPaused)
                {
                    DeleteEmptyFolders(folders, all, now.UtcDateTime - EmptyFolderAge, cancellationToken);
                }
            }
            finally
            {
                _lock.Release();
            }
        }
    }

    /// <summary>
    /// Removes the empty folders of the import folders and of the libraries' write folders: what a renamed series, a file moved away by
    /// hand or an older version of the server left behind. The caller holds the lock.
    /// </summary>
    private void DeleteEmptyFolders(IReadOnlyList<ImportFolder> folders, IReadOnlyList<Library> all, DateTime unchangedSince, CancellationToken cancellationToken)
    {
        foreach (var folder in folders)
        {
            if (all.FirstOrDefault(library => library.Id == folder.LibraryId) is { } library && Problem(folder, library, all, folders) is null
                && FolderLease.Sweep(folder.Path, unchangedSince, [ImportedFolderName, RejectedFolderName], cancellationToken) is > 0 and var removed)
            {
                logger.LogInformation("Import folder of library {Library}: {Count} empty folders removed", library.Name, removed);
            }
        }
        foreach (var library in all.Where(library => !library.Unavailable && LibraryRoots.WriteFolder(library) is not null))
        {
            try
            {
                if (LibraryFiles.DeleteEmptyFolders(library, unchangedSince, cancellationToken) is > 0 and var removed)
                {
                    logger.LogInformation("Library {Library}: {Count} empty folders removed from its write folder", library.Name, removed);
                }
            }
            catch (LibraryWriteException exception)
            {
                // the write folder is missing (an unmounted share)
                logger.LogDebug("Library {Library}: empty folders were not looked for: {Reason}", library.Name, exception.Message);
            }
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
                    await CheckAgainAsync(item.Id, cancellationToken);
                }
                catch (ServiceException)
                {
                    // an admin decided about it meanwhile
                }
            }
        }
    }

    /// <summary>
    /// Moves the files that are no comics (<see cref="ImportFolder.CleanUp"/>) into <c>.imported</c>, where they are deleted after as many
    /// days as an original. Only what has settled: see <see cref="FindCleanUp"/>.
    /// </summary>
    private async Task CleanUpAsync(ImportFolder folder, Library library, CancellationToken cancellationToken)
    {
        var settle = TimeSpan.FromSeconds(Math.Max(0, options.ImportSettleSeconds));
        var files = FindCleanUp(folder.Path, folder.CleanUp, clock.GetUtcNow().UtcDateTime - settle)
            .Where(file => !_notCleanedUp.Contains(file.FullName)).ToList();
        if (files.Count == 0)
        {
            return;
        }
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var moved = 0;
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!file.Exists || !Inside(folder, file.FullName))
                {
                    continue;
                }
                // recorded first: a stop in between leaves an entry the next walk forgets, never a kept file nobody deletes
                var item = await repository.AddItemAsync(new ImportItem
                {
                    LibraryId = folder.LibraryId,
                    Path = RelativePath(folder.Path, file),
                    FileSize = file.Length,
                    FileLastModified = Truncate(file.LastWriteTimeUtc),
                    State = ImportStates.Waiting,
                }, cancellationToken);
                string kept;
                try
                {
                    kept = MoveAside(folder, item.Path, ImportedFolderName);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    logger.LogWarning("Import folder of library {Library}: {Path} could not be cleaned up: {Reason}", library.Name, item.Path, exception.Message);
                    _notCleanedUp.Add(file.FullName);
                    await repository.DeleteItemsAsync([item.Id], cancellationToken);
                    continue;
                }
                // moved: the entry has to follow, also when the server stops now
                await repository.UpdateItemAsync(item with { State = ImportStates.Removed, OriginalPath = kept, PlacedDate = clock.GetUtcNow().UtcDateTime },
                    CancellationToken.None);
                await repository.AddOperationAsync(item.Id, ImportOperationKinds.Move, file.FullName, kept, null, CancellationToken.None);
                moved++;
            }
            if (moved > 0)
            {
                logger.LogInformation("Import folder of library {Library}: {Count} files that are no comics moved to {Folder}", library.Name, moved, ImportedFolderName);
            }
        }
        finally
        {
            _lock.Release();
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
            await ForgetAsync(folder.LibraryId, gone, cancellationToken);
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
                DeleteWorkFile(item.Id);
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
                DeleteWorkFile(item.Id);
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

    /// <summary>
    /// Forgets files that left the import folder. Under the lock and only while they are still open: an admin's action may have placed one
    /// or set it aside since the folder was listed, and that entry is its history and its undo.
    /// </summary>
    private async Task ForgetAsync(string libraryId, List<long> gone, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var open = (await repository.OpenItemsAsync(libraryId, cancellationToken)).Values.Select(item => item.Id).ToHashSet();
            gone = gone.Where(open.Contains).ToList();
            await repository.DeleteItemsAsync(gone, cancellationToken);
            foreach (var id in gone)
            {
                DeleteWorkFile(id);
            }
        }
        finally
        {
            _lock.Release();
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
        var analysis = await preparer.AnalyzeAsync(path, cancellationToken);
        item = item with { Format = format.ToString().ToUpperInvariant(), Pages = analysis.Pages.Count };
        if (UploadService.Problem(analysis, format, info.Length) is { } problem)
        {
            return await repository.UpdateItemAsync(item with { State = ImportStates.Failed, Reason = ImportReasons.Unreadable, Detail = problem }, cancellationToken);
        }
        var hash = await comicFiles.ComputeHashAsync(path, cancellationToken);
        item = item with { FileHash = hash };
        if (await repository.FindDuplicateAsync(library.Id, hash, null, cancellationToken) is { } same)
        {
            // the same file: not worth converting
            logger.LogInformation("Import {Item}: {Path} is in the library already ({Reason})", item.Id, item.Path, same.Reason);
            return await repository.UpdateItemAsync(item with { State = ImportStates.Duplicate, Reason = same.Reason, DuplicateBookId = same.BookId },
                cancellationToken);
        }

        // converted first (when the library converts it), so the barcode and OCR read the CBZ's pages, and the CBZ is placed
        IsbnScanFile? scanFile = null;
        if (LibraryRoots.WriteFolder(library) is not null)
        {
            scanFile = await ConvertAsync(library, item, path, format, analysis, cancellationToken);
        }
        if (scanFile is null)
        {
            DeleteWorkFile(item.Id);
        }
        item = item with { Converted = scanFile is not null };

        var rules = NamingRules.For(library.NamingLanguages);
        // a source that said nothing (a file name without series or number) is no clue
        var clues = (await identifier.CluesAsync(library, path, item.Path, format, analysis, rules, isbnSources: true, cancellationToken, scanFile))
            .Where(clue => !string.IsNullOrWhiteSpace(clue.Series) || clue.Number is not null || clue.Title is not null || clue.Isbn is not null)
            .ToList();
        var isbn = clues.Select(clue => clue.Isbn).FirstOrDefault(value => value is not null);
        item = item with { Clues = clues };

        var plan = await identifier.PlanAsync(library, clues, BookIdentifier.BaseName(item.Path), rules, cancellationToken);
        item = item with { Target = plan.Target };
        var source = scanFile?.Path ?? path;
        if (await repository.FindDuplicateAsync(library.Id, hash, isbn, cancellationToken) is { } duplicate)
        {
            logger.LogInformation("Import {Item}: {Path} is in the library already ({Reason})", item.Id, item.Path, duplicate.Reason);
            // the same ISBN is the same edition: a better copy replaces it
            return duplicate.Reason == ImportReasons.SameFile
                ? await repository.UpdateItemAsync(item with { State = ImportStates.Duplicate, Reason = duplicate.Reason, DuplicateBookId = duplicate.BookId }, cancellationToken)
                : await DuplicateAsync(folder, library, item, duplicate.BookId, duplicate.Reason, null, sure: true, source, cancellationToken);
        }
        // a series a name points at has this number already: checked in every one of them, also when the names are ambiguous
        if (await SameNumberAsync(plan, cancellationToken) is { } twin)
        {
            logger.LogInformation("Import {Item}: {Path} is in the library already (series {Series}, number {Number})", item.Id, item.Path,
                twin.Series.Title, plan.Target!.Number);
            // a better copy replaces it only when the server is sure about the series (it would place it, but for the number) and
            // the twin is in that series
            var sureOfSeries = plan.Sure || plan.Reason == ImportReasons.NumberTaken;
            return await DuplicateAsync(folder, library, item, twin.BookId, ImportReasons.SameNumber, twin.Series.Title,
                sure: sureOfSeries && twin.Series.Id == plan.Target.SeriesId, source, cancellationToken);
        }
        if (!plan.Sure)
        {
            // the series the names point at, so the admin sees which ones
            var detail = plan.Reason == ImportReasons.SeveralSeries && plan.Matched.Count > 1
                ? string.Join(" · ", plan.Matched.Select(series => series.Folder is { } folder ? $"{series.Title} ({folder})" : series.Title))
                : null;
            return await repository.UpdateItemAsync(item with { State = ImportStates.NeedsDecision, Reason = plan.Reason, Detail = detail }, cancellationToken);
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

    /// <summary>
    /// A file whose book the library has in another file (<paramref name="reason"/> <c>SAME_ISBN</c> or <c>SAME_NUMBER</c>): compared with the
    /// library's copy (the live replacement when that copy was replaced already); a clearly better one replaces it when the server is
    /// <paramref name="sure"/> it is the same book, placed right away (mode <see cref="ImportModes.WhenSure"/>) or offered (<see
    /// cref="ImportStates.Ready"/>). Anything else waits as a duplicate, with the comparison. The caller holds the lock.
    /// </summary>
    private async Task<ImportItem> DuplicateAsync(ImportFolder folder, Library library, ImportItem item, string bookId, string reason, string? detail, bool sure,
        string source, CancellationToken cancellationToken)
    {
        var live = await LiveBookAsync(bookId, cancellationToken);
        var book = await repository.LibraryBookAsync(live, cancellationToken);
        var quality = await CompareAsync(item, source, book, cancellationToken);
        item = item with { State = ImportStates.Duplicate, Reason = reason, Detail = detail, DuplicateBookId = live, Quality = quality, ReplacesBookId = null };
        if (quality.Verdict != ImportQualityVerdicts.Better || !sure || item.Held || book is null || LibraryRoots.WriteFolder(library) is null
            || ReplacementTarget(library, book, item) is not { } target)
        {
            return await repository.UpdateItemAsync(item, cancellationToken);
        }
        logger.LogInformation("Import {Item}: {Path} is better than book {Book} ({Reason}): it replaces it", item.Id, item.Path, live, quality.Reason);
        item = item with { Target = target, ReplacesBookId = live };
        if (folder.Mode == ImportModes.Ask)
        {
            return await repository.UpdateItemAsync(item with { State = ImportStates.Ready, Reason = ImportReasons.BetterQuality, Detail = null }, cancellationToken);
        }
        var placed = await PlaceFileAsync(folder, library, item, cancellationToken);
        // not placed (disk full, the copy replaced meanwhile): it waits as what it is, a better duplicate
        return placed.State == ImportStates.Placed ? placed : await repository.UpdateItemAsync(placed with { State = ImportStates.Duplicate, Reason = reason }, cancellationToken);
    }

    /// <summary>The book that shows a library book now: its live replacement (the last of a chain), else itself</summary>
    private async Task<string> LiveBookAsync(string bookId, CancellationToken cancellationToken)
    {
        for (var step = 0; step < 32 && await uploadRepository.FindLiveReplacementAsync(bookId, cancellationToken) is { } replacement; step++)
        {
            bookId = replacement;
        }
        return bookId;
    }

    /// <summary>
    /// Compares the file to be placed (<paramref name="source"/>: the original or its CBZ) with the library's copy. Its page sizes are read
    /// from the image headers only for this (nothing is decoded); a PDF on either side is not compared.
    /// </summary>
    private async Task<ImportQualityComparison> CompareAsync(ImportItem item, string source, ImportLibraryBook? book, CancellationToken cancellationToken)
    {
        var pdf = item.Format == "PDF" || string.Equals(book?.MediaType, "application/pdf", StringComparison.OrdinalIgnoreCase);
        if (pdf || book?.Quality is null)
        {
            return ImportQuality.Compare(null, book?.Quality, pdf);
        }
        var analysis = await preparer.AnalyzeWithSizesAsync(source, cancellationToken);
        var pages = analysis.Pages.Select(page => (page.Width, page.Height, page.Size, (string?)page.MediaType)).ToList();
        return ImportQuality.Compare(ImportQuality.Measure(pages, new FileInfo(source).Length), book.Quality, pdf: false);
    }

    /// <summary>
    /// Where a better copy of <paramref name="book"/> goes: the folder of its series in the write folder (a one-shot: the folder its file
    /// lies in, else a folder named after it), named after its series and number. Null when that folder has a name the server
    /// cannot write a twin of.
    /// </summary>
    private static ImportTarget? ReplacementTarget(Library library, ImportLibraryBook book, ImportItem item)
    {
        var rules = NamingRules.For(library.NamingLanguages);
        var folder = book.Oneshot
            ? (Path.GetDirectoryName(book.Url) is { } directory ? UploadService.RelativeSeriesFolder(library, directory) : null)
                ?? FileNameSanitizer.Sanitize(ImportPlanner.NewFolder(book.SeriesTitle), "Imported")
            : UploadService.RelativeSeriesFolder(library, book.SeriesUrl);
        if (folder is null)
        {
            return null;
        }
        var number = ImportPlanner.NormalizeNumber(book.Number) ?? item.Target?.Number;
        return ImportPlanner.Target(book.SeriesId, book.SeriesTitle, folder, number, item.Target?.Title, BookIdentifier.BaseName(item.Path), rules);
    }

    /// <summary>The first book with the planned number in a series the names point at (target first); null when none has it</summary>
    private async Task<(ImportSeriesCandidate Series, string BookId)?> SameNumberAsync(ImportPlan plan, CancellationToken cancellationToken)
    {
        if (plan.Target?.Number is not { } number || plan.Matched.Count == 0)
        {
            return null;
        }
        foreach (var series in plan.Matched.OrderBy(series => series.Id == plan.Target.SeriesId ? 0 : 1))
        {
            foreach (var (bookId, bookNumber) in await repository.NumberedBooksAsync(series.Id, cancellationToken))
            {
                if (ImportPlanner.NormalizeNumber(bookNumber) == number)
                {
                    return (series, bookId);
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Copies the file (or the CBZ it was converted to) into the library, with the gaps of its ComicInfo.xml filled when it is a CBZ,
    /// checked against its hash, then moves the original to <c>.imported</c> (the caller holds the lock)
    /// </summary>
    private async Task<ImportItem> PlaceFileAsync(ImportFolder folder, Library library, ImportItem item, CancellationToken cancellationToken)
    {
        var target = item.Target ?? throw new InvalidOperationException("No target");
        var original = FullPath(folder, item.Path);
        var info = new FileInfo(original);
        if (!info.Exists || info.Length != item.FileSize || Truncate(info.LastWriteTimeUtc) != item.FileLastModified)
        {
            // changed since it was checked: checked again
            DeleteWorkFile(item.Id);
            return await repository.UpdateItemAsync(item with { State = ImportStates.Waiting, FileHash = "", Converted = false }, cancellationToken);
        }
        var source = original;
        if (item.Converted)
        {
            // the CBZ (made again when it was cleaned up meanwhile); the original when it cannot be made
            source = await WorkFileAsync(library, item, original, cancellationToken) ?? original;
            item = item with { Converted = source != original };
        }
        if (item.ReplacesBookId is { } replaces && (await repository.LibraryBookAsync(replaces, cancellationToken) is null
            || await uploadRepository.FindLiveReplacementAsync(replaces, cancellationToken) is not null))
        {
            return await repository.UpdateItemAsync(item with
            {
                State = ImportStates.NeedsDecision,
                Reason = ImportReasons.PlaceFailed,
                Detail = "The library's copy was replaced or deleted meanwhile; check the file again",
                ReplacesBookId = null,
            }, cancellationToken);
        }
        var sourceSize = new FileInfo(source).Length;
        var needed = sourceSize + Math.Max(0, options.UploadReserveBytes);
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
            var gaps = new ComicInfoGaps(target.Series, target.Number, target.Title,
                item.Clues.Select(clue => clue.Isbn).FirstOrDefault(value => value is not null), item.Pages);
            var filled = await preparer.WriteForPlacingAsync(source, gaps, temp, cancellationToken);
            // the import folder's file was read once and is not needed again soon (the copy is dropped once it is placed)
            comicFiles.ForgetCachedFile(source);
            var placedSize = new FileInfo(temp).Length;
            var placedHash = filled || item.Converted ? await comicFiles.ComputeHashAsync(temp, cancellationToken) : item.FileHash;
            string bookId;
            string placed;
            try
            {
                // a better copy may meet the file it replaces in its folder under the same name: it takes a free one ("Name (2)")
                (bookId, placed) = await uploads.StoreImportedAsync(library, target.Folder, target.FileName, temp, placedSize, placedHash, cancellationToken,
                    numbered: item.ReplacesBookId is not null);
            }
            catch (ServiceException exception)
            {
                var taken = exception.Code == UploadService.NameTaken;
                logger.LogInformation("Import {Item}: {Path} not placed: {Reason}", item.Id, item.Path, exception.Message);
                return await repository.UpdateItemAsync(item with
                {
                    State = ImportStates.NeedsDecision,
                    Reason = taken ? ImportReasons.NameTaken : ImportReasons.PlaceFailed,
                    Detail = taken ? null : exception.Message,
                }, cancellationToken);
            }
            await repository.AddOperationAsync(item.Id, ImportOperationKinds.Copy, source, placed, placedHash, cancellationToken);
            if (item.ReplacesBookId is { } replaced && !await uploadRepository.SupersedeAsync(bookId, replaced, item.Pages, CancellationToken.None))
            {
                logger.LogWarning("Import {Item}: book {Book} could not replace book {Original}", item.Id, bookId, replaced);
                item = item with { ReplacesBookId = null };
            }
            DeleteWorkFile(item.Id);
            string? kept = null;
            try
            {
                kept = MoveAside(folder, item.Path, ImportedFolderName);
                await repository.AddOperationAsync(item.Id, ImportOperationKinds.Move, original, kept, item.FileHash, cancellationToken);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // the book is in the library; the original stays where it was (an admin can delete it)
                logger.LogWarning("Import {Item}: the original {Path} could not be moved aside: {Reason}", item.Id, item.Path, exception.Message);
            }
            logger.LogInformation("Import {Item}: {Path} placed as {Placed} (book {Book}{Converted}{Filled}{Replaces})", item.Id, item.Path, placed, bookId,
                item.Converted ? ", converted to CBZ" : "", filled ? ", ComicInfo.xml filled in" : "",
                item.ReplacesBookId is { } hidden ? $", replaces book {hidden}" : "");
            var done = await repository.UpdateItemAsync(item with
            {
                State = ImportStates.Placed,
                Reason = null,
                Detail = null,
                BookId = bookId,
                PlacedPath = placed,
                OriginalPath = kept,
                PlacedDate = clock.GetUtcNow().UtcDateTime,
                PlacedHash = placedHash == item.FileHash ? null : placedHash,
            }, cancellationToken);
            if (target.SeriesId is null)
            {
                // a series exists once: a one-shot of the new series' title (a first album loose in the root, say) joins it
                var rules = NamingRules.For(library.NamingLanguages);
                var key = ImportPlanner.Key(target.Series, rules);
                if (key.Length > 0)
                {
                    var named = (await repository.OneshotsAsync(library.Id, cancellationToken))
                        .Where(oneshot => ImportPlanner.Key(oneshot.Title, rules) == key).ToList();
                    await JoinOneshotsAsync(library, done, named, cancellationToken);
                }
            }
            if (options.ImportKeepOriginalsDays <= 0 && kept is not null)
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

    // ----- conversion before placing -----

    private string WorkFile(long id) => Path.Join(paths.DataPath, WorkFolderName, $"{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}.cbz");

    private void DeleteWorkFile(long id) => preparer.Delete(WorkFile(id));

    /// <summary>Converts a file of an import folder into its CBZ in <c>DataPath/imports</c> when the library converts it (<see cref="BookPreparer.ConvertAsync"/>)</summary>
    private Task<IsbnScanFile?> ConvertAsync(Library library, ImportItem item, string path, BookFormat format, BookAnalysis analysis, CancellationToken cancellationToken) =>
        preparer.ConvertAsync(library, path, format, analysis, WorkFile(item.Id), $"Import {item.Id} ({item.Path})", cancellationToken);

    /// <summary>The CBZ of a converted item, converted again when it is gone; null when that fails</summary>
    private async Task<string?> WorkFileAsync(Library library, ImportItem item, string original, CancellationToken cancellationToken)
    {
        var work = WorkFile(item.Id);
        if (File.Exists(work))
        {
            return work;
        }
        if (comicFiles.DetectFormat(original)?.Format is not { } format)
        {
            return null;
        }
        var analysis = await preparer.AnalyzeAsync(original, cancellationToken);
        return (await ConvertAsync(library, item, original, format, analysis, cancellationToken))?.Path;
    }

    /// <summary>Deletes the converted files of items that no longer wait (a crash between placing and cleaning up)</summary>
    private async Task DeleteStaleWorkFilesAsync(CancellationToken cancellationToken)
    {
        var folder = Path.Join(paths.DataPath, WorkFolderName);
        if (!Directory.Exists(folder))
        {
            return;
        }
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var name = Path.GetFileName(file);
            var stem = name.EndsWith(".cbz", StringComparison.Ordinal) ? name[..^4] : null;
            if (stem is not null && long.TryParse(stem, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id)
                && await repository.GetItemAsync(id, cancellationToken) is { Converted: true } item && ImportStates.Open.Contains(item.State))
            {
                continue;
            }
            try
            {
                File.Delete(file);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                logger.LogDebug("{File} could not be deleted: {Reason}", file, exception.Message);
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
        foreach (var file in Entries(root).OfType<FileInfo>().Where(file => BookFormats.IsBookFile(file.Name) && !IsPartial(file.Name)).Take(MaxFilesPerWalk))
        {
            found[RelativePath(root, file)] = file;
        }
        return found;
    }

    /// <summary>
    /// The files of an import folder with one of these endings, at most <see cref="MaxFilesPerWalk"/>. A download is judged as a whole
    /// (everything in one folder at the top of the import folder, or the files that lie loose in it): as long as anything in it changed
    /// after <paramref name="settledBefore"/>, or a file in it is still being downloaded, none of its files are returned. A folder's own
    /// time counts too: it says when a file was put there, which an unpacked file's time does not.
    /// </summary>
    internal static List<FileInfo> FindCleanUp(string root, IReadOnlyCollection<string> endings, DateTime settledBefore)
    {
        if (endings.Count == 0)
        {
            return [];
        }
        var busy = new HashSet<string>(StringComparer.Ordinal);
        var found = new List<(string Download, FileInfo File)>();
        if (Directory.GetLastWriteTimeUtc(root) > settledBefore)
        {
            busy.Add("");
        }
        foreach (var entry in Entries(root))
        {
            var relative = RelativePath(root, entry);
            var slash = relative.IndexOf('/', StringComparison.Ordinal);
            var download = slash >= 0 ? relative[..slash] : entry is DirectoryInfo ? relative : "";
            if (entry.LastWriteTimeUtc > settledBefore || (entry is FileInfo && IsPartial(entry.Name)))
            {
                busy.Add(download);
            }
            if (entry is FileInfo file && endings.Contains(file.Extension, StringComparer.OrdinalIgnoreCase) && !BookFormats.IsBookFile(file.Name))
            {
                found.Add((download, file));
            }
        }
        return found.Where(entry => !busy.Contains(entry.Download)).Select(entry => entry.File).Take(MaxFilesPerWalk).ToList();
    }

    private static bool IsPartial(string name) => PartialEndings.Any(ending => name.EndsWith(ending, StringComparison.OrdinalIgnoreCase));

    private static string RelativePath(string root, FileSystemInfo entry) => Path.GetRelativePath(root, entry.FullName).Replace('\\', '/');

    /// <summary>The files and folders below an import folder: no dot files or folders, no NAS system folders, no links</summary>
    private static IEnumerable<FileSystemInfo> Entries(string root)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        var enumeration = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = false, AttributesToSkip = FileAttributes.ReparsePoint };
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            List<FileSystemInfo> entries;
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
                yield return entry;
            }
        }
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
        using var lease = FolderLease.OpenFor(folder.Path, target);
        var extension = Path.GetExtension(target);
        var stem = target[..^extension.Length];
        for (var attempt = 2; File.Exists(target) || Directory.Exists(target); attempt++)
        {
            target = $"{stem} ({attempt.ToString(System.Globalization.CultureInfo.InvariantCulture)}){extension}";
        }
        File.Move(source, target);
        FolderLease.DeleteEmpty(folder.Path, Path.GetDirectoryName(source));
        return target;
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

    /// <summary>Times are compared at the millisecond the database keeps</summary>
    private static DateTime Truncate(DateTime value)
    {
        var utc = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
        return new DateTime(utc.Ticks - (utc.Ticks % TimeSpan.TicksPerMillisecond), DateTimeKind.Utc);
    }
}
