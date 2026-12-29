namespace StripWolf.Server.Application.Imports;

/// <summary>An admin's decision for an imported file (all optional: the proposal is taken for what is left out)</summary>
/// <param name="SeriesId">An existing series of the library</param>
/// <param name="NewSeries">The title of a new series (its folder is named after it)</param>
/// <param name="Replace">Replace the library's copy (<see cref="ImportItem.DuplicateBookId"/>) with this file: it is hidden, never deleted</param>
public sealed record ImportDecision(string? SeriesId, string? NewSeries, string? Number, string? Title, bool Replace = false);

/// <summary>
/// What an admin sees of the imported files and decides about them (docs/imports.md): placing one, setting it aside, deleting it, checking it
/// again. The rest of the import folders:
/// <list type="bullet">
/// <item><see cref="ImportFolders"/>: the folder of each library</item>
/// <item><see cref="ImportWorker"/>: walks the folders and takes the files one by one; <see cref="ImportFiles"/> says which files count</item>
/// <item><see cref="ImportChecker"/>: what is this file, and where does it go; <see cref="ImportDuplicates"/> when the library has the book</item>
/// <item><see cref="ImportPlacer"/>: into the library; <see cref="ImportUndo"/>: out of it again</item>
/// <item><see cref="ImportWorkFiles"/>: the CBZs made before placing; <see cref="ImportCleaner"/>: what is moved aside or deleted</item>
/// <item><see cref="ImportTurns"/>: one of them at a time</item>
/// </list>
/// </summary>
public sealed class ImportService(
    IImportRepository repository,
    IComicFiles comicFiles,
    BookPreparer preparer,
    IImageProcessor images,
    ImportFolders importFolders,
    ImportWorkFiles workFiles,
    ImportDuplicates duplicates,
    ImportPlacer placer,
    ImportTurns turns,
    TimeProvider clock,
    ILogger<ImportService> logger)
{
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

    /// <summary>The first page of a file as a small JPEG (for the Import page), null when there is none to show</summary>
    public async Task<bool> CoverAsync(long id, Stream destination, CancellationToken cancellationToken)
    {
        var item = await ItemAsync(id, cancellationToken);
        var folder = await repository.GetFolderAsync(item.LibraryId, cancellationToken) ?? throw ServiceException.NotFound();
        var path = ImportStates.Open.Contains(item.State) ? ImportFiles.FullPath(folder, item.Path) : item.OriginalPath ?? item.PlacedPath;
        if (ImportStates.Open.Contains(item.State) && item.Converted && File.Exists(workFiles.PathOf(item.Id)))
        {
            path = workFiles.PathOf(item.Id);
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

    /// <summary>Places a waiting file where an admin says (or where it was proposed); also a duplicate, when the admin wants it twice</summary>
    public async Task<ImportItem> PlaceAsync(long id, ImportDecision decision, CancellationToken cancellationToken)
    {
        using var turn = await turns.EnterAsync(cancellationToken);
        var item = await ItemAsync(id, cancellationToken);
        if (item.State is not (ImportStates.NeedsDecision or ImportStates.Ready or ImportStates.Duplicate))
        {
            throw new ServiceException(ServiceError.Conflict, "Only files that wait for a decision can be placed");
        }
        var (folder, library) = await importFolders.ContextAsync(item.LibraryId, cancellationToken);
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
            var book = await repository.LibraryBookAsync(await duplicates.LiveBookAsync(item.DuplicateBookId, cancellationToken), cancellationToken)
                ?? throw new ServiceException(ServiceError.Conflict, "The library's copy is gone; check the file again");
            target = ImportDuplicates.ReplacementTarget(library, book, item)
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
        var placed = await placer.PlaceAsync(folder, library, item, cancellationToken);
        if (placed.State != ImportStates.Placed)
        {
            throw new ServiceException(ServiceError.Conflict, placed.Detail ?? placed.Reason ?? "The file could not be placed");
        }
        if (joins is not null && target.SeriesId is not null)
        {
            // the one-shot's title named a series the library has: the one-shot joins it (a new series joins it when placed)
            await placer.JoinOneshotsAsync(library, placed, [joins], cancellationToken);
        }
        return placed;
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

    private static string? Number(ImportDecision decision, ImportItem item) =>
        decision.Number is not null ? ImportPlanner.NormalizeNumber(decision.Number) : item.Target?.Number;

    private static string? Title(ImportDecision decision, ImportItem item) =>
        decision.Title is not null ? (string.IsNullOrWhiteSpace(decision.Title) ? null : decision.Title.Trim()) : item.Target?.Title;

    /// <summary>Sets a file aside: it moves to the import folder's <c>.rejected</c> folder and is never looked at again</summary>
    public async Task<ImportItem> DiscardAsync(long id, CancellationToken cancellationToken)
    {
        using var turn = await turns.EnterAsync(cancellationToken);
        var item = await ItemAsync(id, cancellationToken);
        if (!ImportStates.Open.Contains(item.State))
        {
            throw new ServiceException(ServiceError.Conflict, "Only files still in the import folder can be set aside");
        }
        var (folder, _) = await importFolders.ContextAsync(item.LibraryId, cancellationToken);
        var source = ImportFiles.FullPath(folder, item.Path);
        if (!File.Exists(source))
        {
            await repository.DeleteItemsAsync([item.Id], cancellationToken);
            throw ServiceException.NotFound("The file is gone from the import folder");
        }
        var aside = ImportFiles.MoveAside(folder, item.Path, ImportFiles.RejectedFolderName);
        workFiles.Delete(item.Id);
        await repository.AddOperationAsync(item.Id, ImportOperationKinds.Move, source, aside, null, cancellationToken);
        logger.LogInformation("Import {Item}: {Path} set aside", item.Id, item.Path);
        return await repository.UpdateItemAsync(item with
        {
            State = ImportStates.Discarded,
            OriginalPath = aside,
            PlacedDate = clock.GetUtcNow().UtcDateTime,
        }, cancellationToken);
    }

    /// <summary>
    /// Deletes a file an admin does not want (typically a duplicate the library has already): a file still in the import folder,
    /// or one set aside in its <c>.rejected</c> folder. The file is gone for good and the entry is forgotten. Only a file inside
    /// the import folder is deleted, never through a link.
    /// </summary>
    public async Task DeleteFileAsync(long id, CancellationToken cancellationToken)
    {
        using var turn = await turns.EnterAsync(cancellationToken);
        var item = await ItemAsync(id, cancellationToken);
        var (folder, _) = await importFolders.ContextAsync(item.LibraryId, cancellationToken);
        await DeleteFileAsync(folder, item, cancellationToken);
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
        using var turn = await turns.EnterAsync(cancellationToken);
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
                    folder = folders[item.LibraryId] = (await importFolders.ContextAsync(item.LibraryId, cancellationToken)).Folder;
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

    private async Task DeleteFileAsync(ImportFolder folder, ImportItem item, CancellationToken cancellationToken)
    {
        string path;
        if (ImportStates.Open.Contains(item.State))
        {
            path = ImportFiles.FullPath(folder, item.Path);
        }
        else if (item.State == ImportStates.Discarded && item.OriginalPath is { } aside
            && PathSafety.IsUnder(Path.GetFullPath(aside), Path.Join(folder.Path, ImportFiles.RejectedFolderName)))
        {
            path = aside;
        }
        else
        {
            throw new ServiceException(ServiceError.Conflict, "Only files waiting in the import folder or set aside can be deleted");
        }
        if (File.Exists(path))
        {
            if (new FileInfo(path).LinkTarget is not null || !ImportFiles.Inside(folder, path))
            {
                throw new ServiceException(ServiceError.Conflict, "The file is a link or outside the import folder");
            }
            File.Delete(path);
            var root = item.State == ImportStates.Discarded ? Path.Join(folder.Path, ImportFiles.RejectedFolderName) : folder.Path;
            FolderLease.DeleteEmpty(root, Path.GetDirectoryName(path));
        }
        workFiles.Delete(item.Id);
        // the journal of the entry goes with it (the file is gone, there is nothing left to undo)
        await repository.DeleteItemsAsync([item.Id], cancellationToken);
        logger.LogInformation("Import {Item}: {Path} deleted by an admin", item.Id, item.Path);
    }

    /// <summary>Identifies a waiting file again (after ComicInfo was added, a catalogue answered, or the library changed)</summary>
    public async Task<ImportItem> CheckAgainAsync(long id, CancellationToken cancellationToken)
    {
        using var turn = await turns.EnterAsync(cancellationToken);
        var item = await ItemAsync(id, cancellationToken);
        if (!ImportStates.Open.Contains(item.State))
        {
            throw new ServiceException(ServiceError.Conflict, "Only files still in the import folder can be checked again");
        }
        workFiles.Delete(item.Id);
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
        turns.Wake();
        return updated;
    }
}
