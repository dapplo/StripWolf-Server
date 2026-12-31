namespace StripWolf.Server.Application.Uploads;

/// <summary>The books of a library that lie in its write folder (see <see cref="WriteFolderMoves"/>); they can move when the library is writable</summary>
/// <param name="Bytes">The size of their files</param>
/// <param name="Running">They are being moved, or that waits</param>
public sealed record LibraryWriteFolder(Library Library, int Books, long Bytes, bool Running);

/// <summary>
/// Moves the books in a library's write folder (uploads, imports) to the same folder under its root, because an admin asked for it once
/// the library is writable (<see cref="MoveIntoLibraryTask"/>; docs/architecture.md, "Moving books into the root"). Never by itself. Each
/// file is copied with its modification time, for the two folders are often on different volumes, and the source goes only when the copy is
/// complete; the scanner then finds the book moved, with its id, read progress, details and lists.
/// </summary>
public sealed class WriteFolderMoves(
    IWriteFolderRepository moves,
    ILibraryRepository libraries,
    IComicFiles comicFiles,
    ConversionQueue conversionQueue,
    SeriesScanner seriesScanner,
    ArchiveCache archives,
    TaskQueue queue,
    BackgroundPause pause,
    DiskSpace disk,
    StripWolfOptions options,
    ScanProgressTracker progressTracker,
    ILogger<WriteFolderMoves> logger)
{
    /// <summary>What lies in the write folders of these libraries, also of the read-only ones; without those that have nothing there</summary>
    public async Task<List<LibraryWriteFolder>> ListAsync(IEnumerable<Library> of, CancellationToken cancellationToken)
    {
        var list = new List<LibraryWriteFolder>();
        foreach (var library in of)
        {
            var books = await BooksAsync(library, cancellationToken);
            var key = new MoveIntoLibraryTask(library.Id).Key;
            var running = queue.IsQueued(key) || queue.IsRunning(key);
            if (books.Count > 0 || running)
            {
                list.Add(new LibraryWriteFolder(library, books.Count, books.Sum(book => book.FileSize), running));
            }
        }
        return list;
    }

    /// <summary>Has all books in the write folder of a library moved into its root, ahead of all background work</summary>
    /// <exception cref="ServiceException">409 when there is nothing to move, or the library is not writable or unavailable.</exception>
    public async Task StartAsync(Library library, CancellationToken cancellationToken)
    {
        if ((await MovableAsync(library, cancellationToken)).Count == 0)
        {
            throw new ServiceException(ServiceError.Conflict, "There is no book to move: the library is not writable, or has none in its write folder");
        }
        queue.Enqueue(new MoveIntoLibraryTask(library.Id));
    }

    /// <summary>By the library's settings and the last scan alone: each file is checked when its turn comes</summary>
    private async Task<List<WriteFolderBook>> MovableAsync(Library library, CancellationToken cancellationToken) =>
        library is { Writable: true, Unavailable: false } ? await BooksAsync(library, cancellationToken) : [];

    private async Task<List<WriteFolderBook>> BooksAsync(Library library, CancellationToken cancellationToken) =>
        LibraryFolders.Of(library).Write is { } write ? await moves.ListBooksAsync(library.Id, write, cancellationToken) : [];

    /// <summary>How many books could be moved, per library (only libraries that have some)</summary>
    public async Task<Dictionary<string, int>> CountAsync(IEnumerable<Library> of, CancellationToken cancellationToken)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var library in of)
        {
            if (await MovableAsync(library, cancellationToken) is { Count: > 0 } books)
            {
                counts[library.Id] = books.Count;
            }
        }
        return counts;
    }

    /// <summary>
    /// A run (<see cref="MoveIntoLibraryTask"/>): book by book, so a stop leaves whole books. One that cannot be moved stays where it is
    /// and is logged. Waits while the background work is paused.
    /// </summary>
    public async Task RunAsync(string libraryId, CancellationToken cancellationToken)
    {
        if (await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken) is not { } library || !Directory.Exists(library.Root))
        {
            return;
        }
        await FinishAsync(library, cancellationToken);
        var todo = await MovableAsync(library, cancellationToken);
        if (todo.Count == 0)
        {
            return;
        }
        var progress = progressTracker.Find(libraryId);
        var own = progress is null;
        progress ??= progressTracker.Start(libraryId, ScanKinds.Maintenance, 1, ScanPhases.Analyzing);
        progress.MaintenanceStarted(MaintenanceTasks.MoveIntoLibrary, todo.Count);
        logger.LogInformation("Moving {Count} books of library {Library} from its write folder into its root", todo.Count, library.Name);
        var folders = LibraryFolders.Of(library);
        var moved = 0;
        try
        {
            foreach (var book in todo)
            {
                await pause.WaitAsync(cancellationToken);
                if (disk.Available(folders.Root) < book.FileSize + Math.Max(0, options.ConversionReserveBytes))
                {
                    logger.LogWarning("Library {Library}: the volume of its root is almost full, the other books stay in the write folder", library.Name);
                    break;
                }
                try
                {
                    await MoveAsync(library, folders, book, cancellationToken);
                    moved++;
                }
                catch (Exception exception) when (exception is ServiceException or IOException or UnauthorizedAccessException)
                {
                    logger.LogWarning("Book {BookId}: {File} is not moved into the library: {Reason}", book.BookId, book.Url, exception.Message);
                }
                progress.MaintenanceBookDone();
            }
        }
        finally
        {
            progress.MaintenanceEnded();
            if (own)
            {
                progress.End(cancellationToken.IsCancellationRequested ? ScanPhases.Cancelled : ScanPhases.Done);
            }
            logger.LogInformation("Library {Library}: {Moved} of {Count} books were moved into its root", library.Name, moved, todo.Count);
        }
    }

    private async Task MoveAsync(Library library, LibraryFolders folders, WriteFolderBook book, CancellationToken cancellationToken)
    {
        if (conversionQueue.IsConverting(book.BookId))
        {
            throw new IOException("The book is being converted");
        }
        var source = new FileInfo(book.Url);
        CheckUnchanged(source, book);
        if (!LibraryFiles.CanDelete(library, book.Url))
        {
            throw new LibraryWriteException("The path leaves the library folder");
        }
        var relative = Path.GetRelativePath(folders.Write!, source.DirectoryName!).Replace('\\', '/');
        using var lease = LibraryFiles.OpenSeriesFolder(library, relative == "." ? "" : relative);
        var target = LibraryFiles.ResolveFile(library, lease.Path, source.Name);
        if (File.Exists(target))
        {
            throw new LibraryWriteException("The library has a file with this name already", conflict: true);
        }
        var move = new WriteFolderMove(book.Url, target);
        await moves.StartMoveAsync(library.Id, move, cancellationToken);
        try
        {
            await LibraryFiles.CopyIntoAsync(library, book.Url, target, cancellationToken, keepTime: true);
        }
        catch
        {
            await moves.EndMoveAsync(library.Id, move, CancellationToken.None);
            throw;
        }
        // from here on nothing is cancelled
        try
        {
            // details may have been written into the file while it was copied
            CheckUnchanged(source, book);
            if (!SameFile(source, new FileInfo(target)))
            {
                throw new IOException("The library's folder does not keep the time of the file, so the book would not be recognized there");
            }
            LibraryFiles.Delete(library, book.Url);
        }
        catch (Exception exception) when (File.Exists(book.Url) && exception is IOException or UnauthorizedAccessException)
        {
            LibraryFiles.Delete(library, target);
            await moves.EndMoveAsync(library.Id, move, CancellationToken.None);
            throw;
        }
        await CompleteAsync(library, move);
    }

    /// <summary>The file has its place and the source is gone: everything that knows it by its path follows, the book last</summary>
    private async Task CompleteAsync(Library library, WriteFolderMove move)
    {
        archives.Invalidate(move.Source);
        comicFiles.ForgetCachedFile(move.Target);
        await moves.FollowMoveAsync(library.Id, move, CancellationToken.None);
        await seriesScanner.ScanFileAsync(library, move.Target, CancellationToken.None);
        await moves.EndMoveAsync(library.Id, move, CancellationToken.None);
        logger.LogInformation("The book file {Source} was moved to {Target}", move.Source, move.Target);
    }

    /// <summary>
    /// Finishes the move a server was killed in the middle of. Runs before a library's files are compared with the database, which would
    /// take a finished copy beside its source for a second book.
    /// </summary>
    public async Task FinishAsync(Library library, CancellationToken cancellationToken)
    {
        foreach (var move in await moves.ListMovesAsync(library.Id, cancellationToken))
        {
            // a folder that is away right now (an unmounted share) says nothing about its files
            if (!LibraryFolders.Of(library).WriteAvailable)
            {
                return;
            }
            try
            {
                var source = new FileInfo(move.Source);
                var target = new FileInfo(move.Target);
                if (!target.Exists)
                {
                    // killed while it was copied: the book never left the write folder
                    if (source.Exists)
                    {
                        await moves.EndMoveAsync(library.Id, move, cancellationToken);
                    }
                    continue;
                }
                if (source.Exists)
                {
                    if (!SameFile(source, target))
                    {
                        // not the copy, or no longer: both stay
                        await moves.EndMoveAsync(library.Id, move, cancellationToken);
                        continue;
                    }
                    LibraryFiles.Delete(library, move.Source);
                }
                await CompleteAsync(library, move);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("The move of {Source} to {Target} could not be finished: {Reason}", move.Source, move.Target, exception.Message);
            }
        }
    }

    private static void CheckUnchanged(FileInfo file, WriteFolderBook book)
    {
        file.Refresh();
        if (!file.Exists || file.LinkTarget is not null || file.Length != book.FileSize || (file.LastWriteTimeUtc - book.FileLastModified).Duration() > TimeSpan.FromSeconds(1))
        {
            throw new IOException("The file changed since the last scan");
        }
    }

    private static bool SameFile(FileInfo a, FileInfo b) => a.Length == b.Length && a.LastWriteTimeUtc == b.LastWriteTimeUtc;
}
