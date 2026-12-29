namespace StripWolf.Server.Application.Imports;

/// <summary>Takes a placed file out of the library again and gives the import folder its file back, from what the journal and the entry say</summary>
public sealed class ImportUndo(
    IImportRepository repository,
    IUploadRepository uploadRepository,
    IConversionRepository conversions,
    IComicFiles comicFiles,
    ThumbnailFiles thumbnails,
    LooseBookService looseBooks,
    ImportFolders importFolders,
    ImportTurns turns,
    ILogger<ImportUndo> logger)
{
    /// <summary>
    /// Undoes a placement: the original goes back to where it was in the import folder (from <c>.imported</c>, or the placed file
    /// when the original was deleted already), the book and its file are deleted, and the file waits for a decision from then on (it
    /// is never placed by itself again). Refused when the placed file was changed since (its hash differs).
    /// </summary>
    public async Task<ImportItem> UndoAsync(long id, CancellationToken cancellationToken)
    {
        using var turn = await turns.EnterAsync(cancellationToken);
        var item = await repository.GetItemAsync(id, cancellationToken) ?? throw ServiceException.NotFound();
        if (item.State != ImportStates.Placed)
        {
            throw new ServiceException(ServiceError.Conflict, "Only placed files can be undone");
        }
        var (folder, library) = await importFolders.ContextAsync(item.LibraryId, cancellationToken);
        var back = ImportFiles.FullPath(folder, item.Path);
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
        var originalExists = item.OriginalPath is not null && File.Exists(item.OriginalPath) && ImportFiles.Inside(folder, item.OriginalPath);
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
            back = ImportFiles.FullPath(folder, relative);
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
            FileLastModified = ImportFiles.Truncate(info.LastWriteTimeUtc),
        }, cancellationToken);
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
}
