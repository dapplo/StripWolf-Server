using StripWolf.Server.Application.Backups;

namespace StripWolf.Server.Application.Libraries;

/// <summary>
/// An admin's changes to the libraries: creating, changing and deleting one, with the rules for their settings and the work that
/// follows. Both APIs use it, so a library behaves the same whichever API changed it; an API that does not know a setting leaves it
/// at its default or as it is.
/// </summary>
public sealed class LibraryAdministration(
    ILibraryRepository libraries,
    LibraryRoots roots,
    LibraryWatcher watcher,
    TaskQueue queue,
    ScanProgressTracker progress,
    ScanTestService scanTests,
    IdentificationTestService identificationTests,
    ThumbnailFiles thumbnails,
    BackupService backups,
    ILibraryEvents events,
    StripWolfOptions options)
{
    private const int MaxNameLength = 255;

    /// <summary>Creates a library, queues its first scan and starts watching its folder</summary>
    /// <exception cref="ServiceException">A setting or a folder is not allowed.</exception>
    public async Task<Library> CreateAsync(LibraryCreation creation, CancellationToken cancellationToken)
    {
        CheckName(creation.Name);
        CheckSettleSeconds(creation.WatchSettleSeconds);
        CheckScanSettings(creation.ScanDiskReads, creation.ScanWorkers, creation.ScanReadKilobytes);
        CheckPriority(creation.BackgroundPriority);
        var (root, writePath) = await CheckFoldersAsync(creation, creation.Writable, cancellationToken);
        // absent convertToCbz: on when the server converts on scan and the CBZs have a place (checked below)
        var convert = creation.ConvertToCbz ?? (options.ConvertOnScan && (creation.Writable || writePath is not null));
        CheckConversion(convert, creation.Writable, writePath);
        var library = await libraries.CreateAsync(creation with
        {
            ConvertToCbz = convert,
            WritePath = writePath,
            Name = creation.Name.Trim(),
            Root = root,
            OneshotsDirectory = string.IsNullOrWhiteSpace(creation.OneshotsDirectory) ? null : creation.OneshotsDirectory,
            NamingLanguages = KnownLanguages(creation.NamingLanguages),
        }, cancellationToken);
        events.LibraryAdded(library.Id);
        queue.Enqueue(new ScanLibraryTask(library.Id));
        watcher.Refresh();
        return library;
    }

    /// <summary>
    /// A library that is not created yet, for a scan test of the new-library form: its scan settings and folders are checked like a
    /// new library's. Nothing is stored.
    /// </summary>
    /// <exception cref="ServiceException">A setting or a folder is not allowed.</exception>
    public async Task<Library> DraftAsync(LibraryCreation creation, CancellationToken cancellationToken)
    {
        CheckScanSettings(creation.ScanDiskReads, creation.ScanWorkers, creation.ScanReadKilobytes);
        // a test only reads, so the root need not be writable yet
        var (root, writePath) = await CheckFoldersAsync(creation, writable: false, cancellationToken);
        return new Library
        {
            Name = creation.Name.Trim(),
            Root = root,
            WritePath = writePath,
            ScanCbx = creation.ScanCbx,
            ScanPdf = creation.ScanPdf,
            ScanEpub = creation.ScanEpub,
            ScanDirectoryExclusions = creation.ScanDirectoryExclusions,
            HashFiles = creation.HashFiles,
            AnalyzeDimensions = creation.AnalyzeDimensions,
            ImportComicInfoBook = creation.ImportComicInfoBook,
            ScanWorkers = creation.ScanWorkers,
            ScanDiskReads = creation.ScanDiskReads,
            ScanReadKilobytes = creation.ScanReadKilobytes,
        };
    }

    /// <summary>
    /// Changes the given settings of a library and queues a scan, and for a search that is switched on now the task that searches the
    /// books already there
    /// </summary>
    /// <exception cref="ServiceException">The library is unknown, or a setting or a folder is not allowed.</exception>
    public async Task UpdateAsync(string id, LibraryUpdate update, CancellationToken cancellationToken)
    {
        if (update.WatchSettleSeconds is { } settle)
        {
            CheckSettleSeconds(settle);
        }
        CheckScanSettings(update.ScanDiskReads, update.ScanWorkers, update.ScanReadKilobytes);
        CheckPriority(update.BackgroundPriority);
        if (update.NamingLanguages is { } languages)
        {
            update = update with { NamingLanguages = KnownLanguages(languages) };
        }
        var current = await libraries.GetAsync(id, LibraryAccess.All, cancellationToken) ?? throw ServiceException.NotFound();
        if (update.Name is not null)
        {
            CheckName(update.Name);
            update = update with { Name = update.Name.Trim() };
        }
        update = await CheckPlacesAsync(current, update, cancellationToken);
        _ = await libraries.UpdateAsync(id, update, cancellationToken) ?? throw ServiceException.NotFound();
        events.LibraryChanged(id);
        queue.Enqueue(new ScanLibraryTask(id));
        QueueNewSearches(current, update);
        watcher.Refresh();
    }

    /// <summary>
    /// Deletes a library with everything the server knows about it (never its files), after a backup unless a fresh one is there: the
    /// library's read progress, edits and lists go with it (docs/backup.md)
    /// </summary>
    /// <exception cref="ServiceException">The library is unknown.</exception>
    public async Task DeleteAsync(string id, CancellationToken cancellationToken)
    {
        await backups.BeforeDeletionAsync(cancellationToken);
        scanTests.Remove(id);
        identificationTests.Remove(id);
        var removedThumbnails = await libraries.DeleteAsync(id, cancellationToken) ?? throw ServiceException.NotFound();
        watcher.Refresh();
        thumbnails.Delete(removedThumbnails);
        // gives the freed database pages back to the disk (when they are worth it) instead of waiting for the daily run
        queue.Enqueue(new MaintenanceTask());
        progress.Remove(id);
        events.LibraryDeleted(id);
    }

    /// <summary>Queues a task an admin starts for a library (a scan, an analysis, emptying the trash, ...)</summary>
    /// <exception cref="ServiceException">The library is unknown.</exception>
    public async Task QueueAsync(string id, ServerTask task, CancellationToken cancellationToken)
    {
        if (await libraries.GetAsync(id, LibraryAccess.All, cancellationToken) is null)
        {
            throw ServiceException.NotFound();
        }
        queue.Enqueue(task);
    }

    /// <summary>The root and write folder of a new library, in the form they are stored</summary>
    private async Task<(string Root, string? WritePath)> CheckFoldersAsync(LibraryCreation creation, bool writable, CancellationToken cancellationToken)
    {
        var root = await roots.ValidateAsync(creation.Root, null, cancellationToken, writable);
        var writePath = string.IsNullOrWhiteSpace(creation.WritePath) ? null : await roots.ValidateWritePathAsync(creation.WritePath, root, null, cancellationToken);
        return (root, writePath);
    }

    /// <summary>
    /// Checks the root, the write folder and the place for converted CBZs as they will be after <paramref name="update"/>, and returns
    /// the update with the folders in the form they are stored
    /// </summary>
    private async Task<LibraryUpdate> CheckPlacesAsync(Library current, LibraryUpdate update, CancellationToken cancellationToken)
    {
        var writable = update.Writable ?? current.Writable;
        if (update.Root is not null || (writable && !current.Writable))
        {
            // switching to writable checks that the server can really write to the root
            update = update with { Root = await roots.ValidateAsync(update.Root ?? current.Root, current.Id, cancellationToken, writable) };
        }
        var writePath = update.WritePath.IsSet ? update.WritePath.Value : current.WritePath;
        if (string.IsNullOrWhiteSpace(writePath))
        {
            writePath = null;
            if (update.WritePath.IsSet)
            {
                update = update with { WritePath = new Optional<string?>(null) };
            }
        }
        else if (update.WritePath.IsSet || update.Root is not null)
        {
            // a new write folder, or a new root it must not overlap
            writePath = await roots.ValidateWritePathAsync(writePath, update.Root ?? current.Root, current.Id, cancellationToken);
            update = update with { WritePath = new Optional<string?>(writePath) };
        }
        // The conversion settings are checked when the request touches them. A library made read-only by a client that does not
        // know these fields does not block other changes: its conversions then go to the cache.
        if (update.ConvertToCbz is not null || update.Writable is not null || update.WritePath.IsSet)
        {
            CheckConversion(update.ConvertToCbz ?? current.ConvertToCbz, writable, writePath);
        }
        return update;
    }

    /// <summary>
    /// Queues the searches <paramref name="update"/> switches on, for the books analyzed before: a scan queues them only when it
    /// analyzed books. They run after the scan, at the lowest priority.
    /// </summary>
    private void QueueNewSearches(Library before, LibraryUpdate update)
    {
        if (update.ImportBarcodeIsbn == true && !before.ImportBarcodeIsbn)
        {
            queue.Enqueue(new ReadBarcodesTask(before.Id));
        }
        if (update.ImportOcrIsbn == true && !before.ImportOcrIsbn)
        {
            queue.Enqueue(new ReadIsbnTextTask(before.Id));
        }
        if (update.LookupIsbnMetadata == true && !before.LookupIsbnMetadata)
        {
            // the books that have an ISBN already
            queue.Enqueue(new LookupIsbnTask(before.Id));
        }
        if (update.MatchIsbnByTitle == true && !before.MatchIsbnByTitle)
        {
            // the books whose barcode and OCR searches are done; one search at a time, on the network lane
            queue.Enqueue(new MatchIsbnByTitleTask(before.Id));
        }
    }

    /// <summary>
    /// <c>convertToCbz</c> stores the CBZs in the library's write folder (<c>writePath</c>), or in a writable library's root: a read-only
    /// library without a write folder cannot convert to CBZ
    /// </summary>
    private static void CheckConversion(bool convertToCbz, bool writable, string? writePath)
    {
        if (convertToCbz && !writable && writePath is null)
        {
            throw ServiceException.BadRequest("convertToCbz needs a place for the CBZ files: this library is read-only, so set its writePath (a write folder) "
                + "or make it writable");
        }
    }

    /// <summary>The known language codes, in their usual order; an unknown code is a bad request</summary>
    private static IReadOnlyList<string> KnownLanguages(IReadOnlyList<string>? languages)
    {
        var known = NamingLanguages.Normalize(languages);
        if (languages is not null && languages.Any(code => !known.Contains(code?.Trim().ToLowerInvariant() ?? "")))
        {
            throw ServiceException.BadRequest($"namingLanguages may only contain {string.Join(", ", NamingLanguages.All)}");
        }
        return known;
    }

    private static void CheckName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > MaxNameLength)
        {
            throw ServiceException.BadRequest($"The name must have 1 to {MaxNameLength} characters");
        }
    }

    private static void CheckSettleSeconds(int seconds)
    {
        if (seconds is < LibraryWatcher.MinSettleSeconds or > LibraryWatcher.MaxSettleSeconds)
        {
            throw ServiceException.BadRequest($"watchSettleSeconds must be {LibraryWatcher.MinSettleSeconds} to {LibraryWatcher.MaxSettleSeconds}");
        }
    }

    private static void CheckScanSettings(int? diskReads, int? workers, int? readKilobytes)
    {
        if (ScanSettings.ProblemWithLibraryValues(diskReads, workers, readKilobytes) is { } problem)
        {
            throw ServiceException.BadRequest(problem);
        }
    }

    private static void CheckPriority(int? priority)
    {
        if (LibraryPriority.Validate(priority) is { } problem)
        {
            throw ServiceException.BadRequest(problem);
        }
    }
}
