namespace StripWolf.Server.Application.Imports;

/// <summary>
/// Clears up in the import folders: moves files that are no comics aside, deletes what is kept in <c>.imported</c> once it is old enough, and
/// removes empty folders. By itself the server never deletes a file of the import folder except those kept in <c>.imported</c>.
/// </summary>
public sealed class ImportCleaner(
    IImportRepository repository,
    ImportWorkFiles workFiles,
    ImportTurns turns,
    BackgroundPause pause,
    StripWolfOptions options,
    TimeProvider clock,
    ILogger<ImportCleaner> logger)
{
    /// <summary>Placed items whose original is gone are listed this long, then forgotten</summary>
    private static readonly TimeSpan HistoryKept = TimeSpan.FromDays(90);

    /// <summary>
    /// An empty folder is removed once nothing changed in it for this long: someone who makes a folder first and then looks for the files
    /// to put into it keeps it
    /// </summary>
    internal static readonly TimeSpan EmptyFolderAge = TimeSpan.FromHours(1);

    /// <summary>Files that could not be moved aside: tried again an hour later, not on every walk</summary>
    private readonly HashSet<string> _notCleanedUp = new(StringComparer.Ordinal);

    /// <summary>
    /// Moves the files that are no comics (<see cref="ImportFolder.CleanUp"/>) into <c>.imported</c>, where they are deleted after as many
    /// days as an original. Only what has settled: see <see cref="ImportFiles.FindCleanUp"/>.
    /// </summary>
    internal async Task CleanUpAsync(ImportFolder folder, Library library, CancellationToken cancellationToken)
    {
        var settle = TimeSpan.FromSeconds(Math.Max(0, options.ImportSettleSeconds));
        var files = ImportFiles.FindCleanUp(folder.Path, folder.CleanUp, clock.GetUtcNow().UtcDateTime - settle)
            .Where(file => !_notCleanedUp.Contains(file.FullName)).ToList();
        if (files.Count == 0)
        {
            return;
        }
        using var turn = await turns.EnterAsync(cancellationToken);
        var moved = 0;
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!file.Exists || !ImportFiles.Inside(folder, file.FullName))
            {
                continue;
            }
            // recorded first: a stop in between leaves an entry the next walk forgets, never a kept file nobody deletes
            var item = await repository.AddItemAsync(new ImportItem
            {
                LibraryId = folder.LibraryId,
                Path = ImportFiles.RelativePath(folder.Path, file),
                FileSize = file.Length,
                FileLastModified = ImportFiles.Truncate(file.LastWriteTimeUtc),
                State = ImportStates.Waiting,
            }, cancellationToken);
            string kept;
            try
            {
                kept = ImportFiles.MoveAside(folder, item.Path, ImportFiles.ImportedFolderName);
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
            logger.LogInformation("Import folder of library {Library}: {Count} files that are no comics moved to {Folder}", library.Name, moved, ImportFiles.ImportedFolderName);
        }
    }

    /// <summary>The hourly clean-up: old originals, entries and converted files, and empty folders</summary>
    internal async Task PurgeAsync(IReadOnlyList<ImportFolder> folders, IReadOnlyList<Library> all, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        _notCleanedUp.Clear();
        using var turn = await turns.EnterAsync(cancellationToken);
        await DeleteOriginalsAsync(null, now.UtcDateTime.AddDays(-Math.Max(0, options.ImportKeepOriginalsDays)), cancellationToken);
        await repository.PruneAsync(now.UtcDateTime - HistoryKept, cancellationToken);
        await workFiles.DeleteStaleAsync(cancellationToken);
        if (!pause.IsPaused)
        {
            DeleteEmptyFolders(folders, all, now.UtcDateTime - EmptyFolderAge, cancellationToken);
        }
    }

    /// <summary>Deletes the files kept in <c>.imported</c> now, originals of placed files and cleaned-up files (of one library, or of all); returns how many</summary>
    public async Task<int> DeleteOriginalsAsync(string? libraryId, CancellationToken cancellationToken)
    {
        using var turn = await turns.EnterAsync(cancellationToken);
        return await DeleteOriginalsAsync(libraryId, null, cancellationToken);
    }

    /// <summary>Deletes the files kept since before <paramref name="before"/> (null: all of them); the caller has the turn</summary>
    internal async Task<int> DeleteOriginalsAsync(string? libraryId, DateTime? before, CancellationToken cancellationToken)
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
                if (File.Exists(original) && ImportFiles.Inside(folder, original) && new FileInfo(original).LinkTarget is null)
                {
                    File.Delete(original);
                    await repository.AddOperationAsync(item.Id, ImportOperationKinds.Delete, original, null, item.FileHash, cancellationToken);
                    FolderLease.DeleteEmpty(Path.Join(folder.Path, ImportFiles.ImportedFolderName), Path.GetDirectoryName(original));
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

    /// <summary>
    /// Removes the empty folders of the import folders and of the libraries' write folders: what a renamed series, a file moved away by
    /// hand or an older version of the server left behind. The caller has the turn.
    /// </summary>
    private void DeleteEmptyFolders(IReadOnlyList<ImportFolder> folders, IReadOnlyList<Library> all, DateTime unchangedSince, CancellationToken cancellationToken)
    {
        foreach (var folder in folders)
        {
            if (all.FirstOrDefault(library => library.Id == folder.LibraryId) is { } library && ImportFolders.Problem(folder, library, all, folders) is null
                && FolderLease.Sweep(folder.Path, unchangedSince, [ImportFiles.ImportedFolderName, ImportFiles.RejectedFolderName], cancellationToken) is > 0 and var removed)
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
}
