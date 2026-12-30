using System.IO.Hashing;

namespace StripWolf.Server.Application.Conversion;

/// <summary>What replacing the originals of a library would do (see <see cref="OriginalsService"/>)</summary>
/// <param name="Books">Books with a current CBZ whose original is still there</param>
/// <param name="SmallerCopies">Of those, the books whose CBZ is a smaller copy</param>
/// <param name="OriginalBytes">The size of the originals</param>
/// <param name="ConvertedBytes">The size of the CBZs that take their place</param>
/// <param name="ReadOnly">Books whose original the server may not delete (the library is not writable); not in the other numbers</param>
/// <param name="Running">The originals are being replaced, or that waits</param>
public sealed record LibraryOriginals(Library Library, int Books, int SmallerCopies, long OriginalBytes, long ConvertedBytes, int ReadOnly, bool Running);

/// <summary>
/// Deletes the originals of books the server stored a CBZ for, and lets the CBZ take their place (docs/architecture.md, "Replacing the
/// originals"): one book, or all of a library because an admin asked for it (<see cref="ReplaceOriginalsTask"/>). Never by itself.
/// An original goes only after its CBZ was read to the end and while it is still the file the CBZ was made from.
/// </summary>
public sealed class OriginalsService(
    IComicFiles comicFiles,
    IBookRepository books,
    ILibraryRepository libraries,
    IConversionRepository conversions,
    ConversionQueue conversionQueue,
    CopyPlacer copyPlacer,
    AnalysisRunner analysis,
    LibraryAnalyzer analyzer,
    TaskQueue queue,
    ArchiveCache archives,
    BackgroundPause pause,
    ScanProgressTracker progressTracker,
    ILogger<OriginalsService> logger)
{
    /// <summary>What could be replaced in these libraries; without those that have nothing to replace</summary>
    public async Task<List<LibraryOriginals>> ListAsync(IEnumerable<Library> of, CancellationToken cancellationToken)
    {
        var list = new List<LibraryOriginals>();
        foreach (var library in of)
        {
            var all = await conversions.ListReplaceableAsync(library.Id, cancellationToken);
            var may = Replaceable(library, all);
            var running = IsRunning(library.Id);
            if (all.Count > 0 || running)
            {
                list.Add(new LibraryOriginals(library, may.Count, may.Count(book => book.Smaller), may.Sum(book => book.OriginalBytes),
                    may.Sum(book => book.ConvertedBytes), all.Count - may.Count, running));
            }
        }
        return list;
    }

    /// <summary>Has all originals of a library replaced, ahead of all background work</summary>
    /// <exception cref="ServiceException">409 when there is nothing to replace, or the library is unavailable.</exception>
    public async Task StartAsync(Library library, CancellationToken cancellationToken)
    {
        if (library.Unavailable || Replaceable(library, await conversions.ListReplaceableAsync(library.Id, cancellationToken)).Count == 0)
        {
            throw new ServiceException(ServiceError.Conflict, "There is no original the server may replace: the library is not writable, or has no converted books");
        }
        queue.Enqueue(new ReplaceOriginalsTask(library.Id));
    }

    private bool IsRunning(string libraryId)
    {
        var key = new ReplaceOriginalsTask(libraryId).Key;
        return queue.IsQueued(key) || queue.IsRunning(key);
    }

    /// <summary>By the library's settings and folders alone (thousands of books): each file is checked when its turn comes</summary>
    private static List<ReplaceableOriginal> Replaceable(Library library, List<ReplaceableOriginal> all)
    {
        if (library.Writable)
        {
            return all;
        }
        var folders = LibraryFolders.Of(library);
        return all.Where(book => folders.InWrite(book.Url)).ToList();
    }

    /// <summary>
    /// A run (<see cref="ReplaceOriginalsTask"/>): book by book, so a stop leaves whole books. One that cannot be replaced keeps its
    /// original and is logged. Waits while the background work is paused.
    /// </summary>
    public async Task RunAsync(string libraryId, CancellationToken cancellationToken)
    {
        if (await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken) is not { Unavailable: false } library)
        {
            return;
        }
        var todo = Replaceable(library, await conversions.ListReplaceableAsync(libraryId, cancellationToken));
        if (todo.Count == 0)
        {
            return;
        }
        var progress = progressTracker.Find(libraryId);
        var own = progress is null;
        progress ??= progressTracker.Start(libraryId, ScanKinds.Maintenance, 1, ScanPhases.Analyzing);
        progress.MaintenanceStarted(MaintenanceTasks.ReplaceOriginals, todo.Count);
        logger.LogInformation("Replacing the originals of {Count} books of library {Library} with their converted files", todo.Count, library.Name);
        var replaced = 0;
        try
        {
            foreach (var book in todo)
            {
                await pause.WaitAsync(cancellationToken);
                try
                {
                    if (!conversionQueue.IsConverting(book.BookId)
                        && await books.GetFileInfoAsync(book.BookId, LibraryAccess.System, cancellationToken) is { Deleted: false } info
                        && PdfPages.StoredFile(info) is { } copy)
                    {
                        await ReplaceAsync(library, info, copy, cancellationToken);
                        replaced++;
                        // read again right away: its pages have other names now
                        await analysis.AnalyzeAsync(library, [book.BookId], cancellationToken);
                    }
                }
                catch (Exception exception) when (exception is ServiceException or IOException or UnauthorizedAccessException)
                {
                    logger.LogWarning("Book {BookId}: its original {File} is not replaced: {Reason}", book.BookId, book.Url, exception.Message);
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
            logger.LogInformation("Library {Library}: the originals of {Replaced} of {Count} books were replaced", library.Name, replaced, todo.Count);
        }
        if (replaced > 0)
        {
            await analyzer.QueueAfterAnalysisAsync(library, cancellationToken);
        }
    }

    /// <summary>
    /// Deletes the original of a book for good and lets its stored CBZ take its place; the book still has to be analyzed. When only the
    /// last part fails, the next scan finishes it.
    /// </summary>
    /// <param name="copy">The book's stored CBZ, made from its current file</param>
    /// <exception cref="ServiceException">409 when the CBZ cannot be read, or the original changed or cannot be deleted; it is still there then.</exception>
    public async Task ReplaceAsync(Library library, BookFileInfo info, string copy, CancellationToken cancellationToken)
    {
        try
        {
            await CheckAndReplaceAsync(library, info, copy, cancellationToken);
        }
        finally
        {
            // only now: what the check read is copied from the system's cache, not from the disk again
            comicFiles.ForgetCachedFile(copy);
        }
    }

    private async Task CheckAndReplaceAsync(Library library, BookFileInfo info, string copy, CancellationToken cancellationToken)
    {
        var original = new FileInfo(info.Url);
        if (original.Exists)
        {
            if (original.Length != info.FileSize || (original.LastWriteTimeUtc - info.FileLastModified).Duration() > TimeSpan.FromSeconds(1))
            {
                throw new ServiceException(ServiceError.Conflict, "The original changed since the last scan");
            }
            // the last look before the only other copy goes
            if (!await Task.Run(() => IsComplete(copy, info.PageCount, cancellationToken), cancellationToken))
            {
                throw new ServiceException(ServiceError.Conflict, "The converted file cannot be read");
            }
            // noted first: a server killed after the deletion must not take the CBZ for a leftover. From here on nothing is cancelled.
            await conversions.SetReplacesAsync(info.Id, true, CancellationToken.None);
            try
            {
                Delete(library, info.Url);
            }
            catch (ServiceException)
            {
                await conversions.SetReplacesAsync(info.Id, false, CancellationToken.None);
                throw;
            }
            archives.Invalidate(info.Url);
        }
        logger.LogInformation("Book {BookId}: its original {File} is deleted, the converted file stays", info.Id, info.Url);
        if (!await copyPlacer.PlaceCopyAsync(library, new ReplacingCopy(info.Id, info.Url, copy, Current: true, info.Deleted, info.Smaller), CancellationToken.None))
        {
            throw new ServiceException(ServiceError.Conflict, "The original is deleted, but the converted file could not be moved to its place yet; the next scan does it");
        }
    }

    /// <summary>The CBZ has an entry for every page, and every entry can be read and has its checksum</summary>
    private bool IsComplete(string copy, int pages, CancellationToken cancellationToken)
    {
        try
        {
            using var archive = comicFiles.Open(copy, null, BookFormat.Cbz);
            var good = new HashSet<string>(StringComparer.Ordinal);
            var damaged = archive.Incomplete is not null;
            archive.ReadEntries(_ => true, (entry, stream) =>
            {
                var crc = new Crc32();
                crc.Append(stream);
                damaged |= entry.Crc32 is { } expected && crc.GetCurrentHashAsUInt32() != expected;
                if (entry.Size > 0)
                {
                    good.Add(Path.GetFileNameWithoutExtension(entry.Name));
                }
            }, cancellationToken);
            return !damaged && Enumerable.Range(1, pages).All(number => good.Contains(Path.GetFileNameWithoutExtension(ConvertedPages.PageEntryName(number, ""))));
        }
        catch (Exception exception) when (exception is ArchiveException or InvalidDataException or IOException)
        {
            logger.LogWarning("The converted file {File} cannot be read: {Reason}", copy, exception.Message);
            return false;
        }
    }

    /// <summary>Deletes a file of a library's folders, if it is there</summary>
    /// <exception cref="ServiceException">409 when it cannot be deleted.</exception>
    internal static void Delete(Library library, string file)
    {
        try
        {
            if (File.Exists(file))
            {
                LibraryFiles.Delete(library, file);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ServiceException(ServiceError.Conflict, "The file cannot be deleted: " + exception.Message);
        }
    }
}
