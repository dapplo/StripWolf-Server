namespace StripWolf.Server.Application.Imports;

/// <summary>
/// Puts a file of an import folder into its library, where <see cref="ImportItem.Target"/> says: copied into the library's write folder under
/// the series' naming, checked against its hash and registered; the original moves to the import folder's <c>.imported</c> folder, where it
/// stays <see cref="StripWolfOptions.ImportKeepOriginalsDays"/> days. A placed CBZ gets the series, number, title and ISBN the import found in
/// its ComicInfo.xml where that has none (<see cref="PlacedComicInfo"/>). Every file operation is recorded, so <see cref="ImportUndo"/> can
/// undo it. It never writes into a library's root (unless the library is writable and has no write folder).
/// </summary>
public sealed class ImportPlacer(
    IImportRepository repository,
    IUploadRepository uploadRepository,
    UploadService uploads,
    IBookHashRepository bookHashes,
    IComicFiles comicFiles,
    BookPreparer preparer,
    ImportWorkFiles workFiles,
    ImportCleaner cleaner,
    LooseBookService looseBooks,
    ServerPaths paths,
    DiskSpace disk,
    StripWolfOptions options,
    TimeProvider clock,
    ILogger<ImportPlacer> logger)
{
    /// <summary>Prefix of the copies in <c>DataPath/uploads</c> while a file is placed</summary>
    internal const string TempPrefix = "import-";

    /// <summary>
    /// Copies the file (or the CBZ it was converted to) into the library, with the gaps of its ComicInfo.xml filled when it is a CBZ,
    /// checked against its hash, then moves the original to <c>.imported</c> (the caller has the turn)
    /// </summary>
    internal async Task<ImportItem> PlaceAsync(ImportFolder folder, Library library, ImportItem item, CancellationToken cancellationToken)
    {
        var target = item.Target ?? throw new InvalidOperationException("No target");
        var original = ImportFiles.FullPath(folder, item.Path);
        var info = new FileInfo(original);
        if (!info.Exists || info.Length != item.FileSize || ImportFiles.Truncate(info.LastWriteTimeUtc) != item.FileLastModified)
        {
            // changed since it was checked: checked again
            workFiles.Delete(item.Id);
            return await repository.UpdateItemAsync(item with { State = ImportStates.Waiting, FileHash = "", Converted = false }, cancellationToken);
        }
        var source = original;
        if (item.Converted)
        {
            // the CBZ (made again when it was cleaned up meanwhile); the original when it cannot be made
            source = await workFiles.GetAsync(library, item, original, cancellationToken) ?? original;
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
            // the import folder's file stays known, also when it was converted or got a ComicInfo.xml
            await bookHashes.AddAsync(bookId, placedHash == item.FileHash ? [] : [item.FileHash], CancellationToken.None);
            await bookHashes.AddOfRemoteImportAsync(bookId, library.Id, item.Path, CancellationToken.None);
            await repository.AddOperationAsync(item.Id, ImportOperationKinds.Copy, source, placed, placedHash, cancellationToken);
            if (item.ReplacesBookId is { } replaced && !await uploadRepository.SupersedeAsync(bookId, replaced, item.Pages, CancellationToken.None))
            {
                logger.LogWarning("Import {Item}: book {Book} could not replace book {Original}", item.Id, bookId, replaced);
                item = item with { ReplacesBookId = null };
            }
            workFiles.Delete(item.Id);
            string? kept = null;
            try
            {
                kept = ImportFiles.MoveAside(folder, item.Path, ImportFiles.ImportedFolderName);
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
                await cleaner.DeleteOriginalsAsync(library.Id, null, cancellationToken);
                done = await repository.GetItemAsync(done.Id, cancellationToken) ?? throw ServiceException.NotFound();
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

    /// <summary>
    /// Joins one-shots to the series a placed file is in (docs/loose-books.md: their files are not moved) and records each in the
    /// journal, so an undo takes it out again. A join that fails leaves the file placed: the Loose books page offers it.
    /// </summary>
    internal async Task JoinOneshotsAsync(Library library, ImportItem placed, IReadOnlyCollection<ImportOneshot> oneshots, CancellationToken cancellationToken)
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
}
