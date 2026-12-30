namespace StripWolf.Server.Application.Conversion;

/// <summary>
/// The CBZs in the libraries' write folders (<see cref="LibraryRoots.WriteFolder"/>), in the hidden
/// <see cref="LibraryRoots.ConvertedFolderName"/> folder laid out like the library: their names, storing a new one, and deleting those
/// that belong to nothing any more. Such a CBZ is not a book of its own: it belongs to the book it was made from
/// (<c>book.converted_file</c>), whose pages, barcode search and <c>?format=cbz</c> download come from it; the book keeps its id, series,
/// metadata and read progress. The source's file state is recorded (its stamp), so a changed source is converted again.
/// </summary>
public sealed class StoredCbzs(
    IComicFiles comicFiles,
    PdfPages pdfPages,
    CacheFolders caches,
    IConversionRepository conversions,
    CbzWriter writer,
    ConversionQueue queue,
    ScanProgressTracker scanProgress,
    BackgroundPause adminPause,
    ILogger<StoredCbzs> logger)
{
    /// <summary>
    /// The end of the hidden name a CBZ has while it is written into the write folder (<c>.{id}.stripwolf-converting</c>, next to
    /// where it will be stored): on the same volume, so the finished file is renamed, not copied
    /// </summary>
    internal const string WritingSuffix = ".stripwolf-converting";

    /// <summary>A half-written CBZ in a write folder that old was left by a server that was killed, and is deleted</summary>
    internal static readonly TimeSpan WritingLeftoverAge = TimeSpan.FromDays(1);

    /// <summary>Held while the name of a stored CBZ is chosen or changed</summary>
    private readonly Lock _names = new();

    /// <summary>The book's CBZ in its library's write folder when it is there and made from the file as it is now, else null</summary>
    public async Task<string?> CurrentAsync(BookFileInfo info, CancellationToken cancellationToken)
    {
        var stored = await conversions.GetStoredAsync(info.Id, cancellationToken);
        return stored is not null && File.Exists(stored.File) && stored.Stamp == await conversions.GetStampAsync(info.Id, cancellationToken)
            ? stored.File
            : null;
    }

    /// <summary>Records the size of a stored CBZ that was rewritten in place (with new panels), keeping its stamp</summary>
    public async Task RecordSizeAsync(BookFileInfo info, string file, CancellationToken cancellationToken)
    {
        if (await conversions.GetStoredAsync(info.Id, cancellationToken) is { Stamp: { } stamp } stored && stored.File == file)
        {
            await conversions.RecordAsync(info.Id, file, stamp, new FileInfo(file).Length, cancellationToken, stored.Smaller);
        }
        comicFiles.ForgetCachedFile(file);
    }

    /// <summary>
    /// Records the size of the CBZs stored before their size was recorded (once; a book shows the size of the CBZ it is downloaded as).
    /// A CBZ that is gone is left alone: the next conversion pass makes it again.
    /// </summary>
    internal async Task RecordMissingSizesAsync(CancellationToken cancellationToken)
    {
        const int batch = 500;
        var after = "";
        while (true)
        {
            var list = await conversions.ListWithoutSizeAsync(after, batch, cancellationToken);
            foreach (var stored in list)
            {
                var file = new FileInfo(stored.File);
                if (file.Exists)
                {
                    await conversions.SetSizeAsync(stored.BookId, stored.File, file.Length, cancellationToken);
                }
                after = stored.BookId;
            }
            if (list.Count < batch)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Stores the CBZ that <paramref name="write"/> writes (into the temporary file it is given) for the book in the library's write
    /// folder and records it. False when a CBZ a library conversion made before is there already and was only recorded.
    /// </summary>
    internal async Task<bool> StoreAsync(QueuedConversion job, ReadableBook book, Library source, string stamp, StoredConversion? previous, Func<string, Task> write,
        CancellationToken cancellationToken)
    {
        var smaller = job.Kind == ConversionKinds.Smaller;
        // Where the CBZ goes: the library's write folder, in .stripwolf-converted laid out like the library (the original's folder
        // relative to the root, or to the write folder for a book uploaded there), see StoredNames for its name
        var folders = LibraryFolders.Of(source);
        var bookFolder = Path.GetDirectoryName(book.Path) ?? throw new IOException("Invalid book path");
        var relative = Path.GetRelativePath(folders.InWrite(bookFolder) ? folders.Write! : folders.Root, bookFolder).Replace('\\', '/');
        // removed again when the conversion fails and nothing is stored in it
        using var lease = LibraryFiles.OpenConvertedFolder(source, relative == "." ? "" : relative);
        var folder = lease.Path;
        var originalName = Path.GetFileName(book.Path);
        var writeRoot = LibraryFiles.WritableRoot(source);
        string TargetFile(string file) => Path.GetRelativePath(writeRoot, file).Replace('\\', '/');
        // the CBZs of the other books, whether or not their files are there right now
        var taken = (await conversions.ListStoredFilesAsync(source.Id, folder, cancellationToken)).ToHashSet(StringComparer.Ordinal);
        if (previous is not null)
        {
            taken.Remove(previous.File);
        }
        var places = StoredNames(originalName).Select(name => Path.Join(folder, name)).Where(file => !taken.Contains(file));

        if (!smaller && previous is null && places.TakeWhile((file, index) => index < 2 || File.Exists(file)).FirstOrDefault(file =>
            File.Exists(file) && File.GetLastWriteTimeUtc(file) >= book.Info.FileLastModified && OriginalName(file) == originalName) is { } found)
        {
            found = LibraryFiles.ResolveFile(source, folder, Path.GetFileName(found));
            job.TargetFile = TargetFile(found);
            // made before the database knew it (a reset database, or a crash right after the rename): a CBZ only ever gets its final
            // name once it is complete, so it is taken as it is
            await conversions.RecordAsync(book.Info.Id, found, stamp, new FileInfo(found).Length, CancellationToken.None);
            logger.LogInformation("Book {BookId}: the CBZ already in the write folder is used ({File})", book.Info.Id, job.TargetFile);
            return false;
        }

        // the first name that no other book's CBZ has: a file there is this book's when it was recorded for it or says so itself
        string destination;
        lock (_names)
        {
            var free = places.FirstOrDefault(file => file == previous?.File || !File.Exists(file) || OriginalName(file) == originalName)
                ?? throw new IOException("Every name for the CBZ is taken");
            destination = LibraryFiles.ResolveFile(source, folder, Path.GetFileName(free));
            job.StoredFile = destination;
        }
        job.TargetFile = TargetFile(destination);

        // written next to where it will be stored, under a hidden name: the write folder is often on another volume than DataPath,
        // and a temp file there would be copied to this one once it is finished (every CBZ written twice)
        var temp = Path.Join(Path.GetDirectoryName(destination) ?? throw new IOException("Invalid target"), "." + Guid.NewGuid().ToString("N") + WritingSuffix);
        try
        {
            await write(temp);
            await writer.AddPanelsAsync(book.Info, temp, smaller, cancellationToken);
            comicFiles.MarkOriginal(temp, originalName);
            LibraryFiles.MoveInto(source, temp, destination, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
            // the CBZ must not stay in the operating system's cache under its final name either
            comicFiles.ForgetCachedFile(destination);
        }

        await conversions.RecordAsync(book.Info.Id, destination, stamp, new FileInfo(destination).Length, CancellationToken.None, smaller);
        if (previous is not null && previous.File != destination && File.Exists(previous.File))
        {
            try
            {
                LibraryFiles.Delete(source, previous.File);
            }
            catch (IOException exception)
            {
                logger.LogWarning("The previous CBZ of book {BookId} could not be deleted: {Reason}", book.Info.Id, exception.Message);
            }
        }
        // the pages now come from the stored CBZ: the cache's copy and rendered pages are not needed any more
        pdfPages.DropConverted(book.Info);
        caches.Pages.RemoveByPrefix(book.Info.Id + "-");
        job.Destination = ConversionDestinations.Library;
        job.Bytes = File.Exists(destination) ? new FileInfo(destination).Length : 0;
        logger.LogInformation("Book {BookId} converted to CBZ, stored in the write folder of library {Library} as {File}", book.Info.Id, source.Name, job.TargetFile);
        return true;
    }

    /// <summary>
    /// The smaller copies of a library that belong to nothing any more: the original is another file now, or the copy itself was
    /// deleted. Not those whose original is gone (they take its place, <see cref="OriginalReplacement"/>); none while the write folder is away.
    /// </summary>
    private async Task<List<ReplacingCopy>> UselessSmallerAsync(Library library, CancellationToken cancellationToken)
    {
        if (!ConversionTargets.StoresCbzs(library))
        {
            return [];
        }
        var copies = await conversions.ListReplacingAsync(library.Id, cancellationToken);
        return copies.Where(copy => copy.Smaller && !queue.IsMakingSmaller(copy.BookId) && File.Exists(copy.Url) && (!copy.Current || !File.Exists(copy.File))).ToList();
    }

    internal async Task DropUselessSmallerAsync(Library library, CancellationToken cancellationToken)
    {
        foreach (var copy in await UselessSmallerAsync(library, cancellationToken))
        {
            try
            {
                if (File.Exists(copy.File))
                {
                    LibraryFiles.Delete(library, copy.File);
                }
                await conversions.ClearAsync(copy.BookId, cancellationToken);
                logger.LogInformation("Book {BookId}: its smaller copy is dropped, the original changed", copy.BookId);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("Book {BookId}: its outdated smaller copy could not be deleted: {Reason}", copy.BookId, exception.Message);
            }
        }
    }

    /// <summary>Whether <see cref="DropUselessSmallerAsync"/> would delete anything</summary>
    internal async Task<bool> HasUselessSmallerAsync(Library library, CancellationToken cancellationToken) =>
        (await UselessSmallerAsync(library, cancellationToken)).Count > 0;

    /// <summary>Whether <see cref="TidyAsync"/> would delete or rename anything</summary>
    internal async Task<bool> NeedsTidyingAsync(Library library, CancellationToken cancellationToken)
    {
        var stored = await conversions.ListStoredAsync(library.Id, cancellationToken);
        return HasStaleStored(library, Files(stored)) || LongNames(stored).Any();
    }

    /// <summary>Before the conversions of a library are queued: deletes stored CBZs whose original is gone, and shortens long names</summary>
    internal async Task TidyAsync(Library library, CancellationToken cancellationToken)
    {
        var stored = await conversions.ListStoredAsync(library.Id, cancellationToken);
        PruneStored(library, Files(stored));
        await ShortenNamesAsync(library, stored, cancellationToken);
    }

    /// <summary>
    /// Deletes the CBZs in the library's <see cref="LibraryRoots.ConvertedFolderName"/> folder whose original is gone (no file
    /// <see cref="OriginalName"/> at the same place under the root or in the write folder). A CBZ that the database does not know yet
    /// (a reset database) is decided by the files alone: it stays while its original is there and is used by the next conversion pass.
    /// Half-written CBZs (<see cref="WritingSuffix"/>) older than <see cref="WritingLeftoverAge"/> go too. Never throws.
    /// </summary>
    /// <param name="recorded">The CBZs of the library's books (<see cref="IConversionRepository.ListStoredAsync"/>)</param>
    private void PruneStored(Library library, HashSet<string> recorded)
    {
        try
        {
            var removed = 0;
            foreach (var (file, gone) in StaleStored(library, recorded).ToList())
            {
                if (gone)
                {
                    LibraryFiles.Delete(library, file.FullName);
                    removed++;
                }
                else
                {
                    file.Delete();
                }
            }
            if (removed > 0)
            {
                logger.LogInformation("Library {Library}: {Count} stored CBZs of books that are gone were deleted", library.Name, removed);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Library {Library}: the stored CBZs could not be cleaned up: {Reason}", library.Name, exception.Message);
        }
    }

    /// <summary>Whether <see cref="PruneStored"/> would delete anything; false when the folder cannot be read (the run would only warn)</summary>
    private bool HasStaleStored(Library library, HashSet<string> recorded)
    {
        try
        {
            return StaleStored(library, recorded).Any();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// What <see cref="PruneStored"/> deletes: the stored CBZs whose original is gone (<c>Gone</c>), then the half-written CBZs of a
    /// server that was killed (a conversion deletes its own; one being written now is younger than <see cref="WritingLeftoverAge"/>).
    /// Nothing when nothing is stored, or a folder is missing (an unmounted share: every original would look gone).
    /// A CBZ recorded for a book is not opened, so a pass over a library that is up to date only lists the folder.
    /// </summary>
    private IEnumerable<(FileInfo File, bool Gone)> StaleStored(Library library, HashSet<string> recorded)
    {
        var folders = LibraryFolders.Of(library);
        if (LibraryRoots.WriteFolder(library) is not { } write || !Directory.Exists(folders.Root) || (folders.Write is not null && !folders.WriteAvailable))
        {
            yield break;
        }
        var top = Path.Join(PathSafety.GetCanonicalPath(write), LibraryRoots.ConvertedFolderName);
        if (!Directory.Exists(top) || new FileInfo(top).LinkTarget is not null)
        {
            yield break;
        }
        var walk = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in new DirectoryInfo(top).EnumerateFiles("*.cbz", walk))
        {
            if (recorded.Contains(file.FullName))
            {
                continue;
            }
            var original = Path.Join(Path.GetDirectoryName(Path.GetRelativePath(top, file.FullName)), OriginalName(file.FullName));
            if (!File.Exists(Path.Join(folders.Root, original)) && !(folders.Write is { } other && File.Exists(Path.Join(other, original))))
            {
                yield return (file, true);
            }
        }
        var oldest = DateTime.UtcNow - WritingLeftoverAge;
        foreach (var file in new DirectoryInfo(top).EnumerateFiles("*" + WritingSuffix, walk))
        {
            if (file.LastWriteTimeUtc < oldest)
            {
                yield return (file, false);
            }
        }
    }

    /// <summary>
    /// The file name of the original a stored CBZ was made from: noted in the CBZ, or, for one made before that was done, the CBZ's
    /// own name without <c>.cbz</c> (they were named after the original's whole file name: <c>Saga 1.pdf.cbz</c>)
    /// </summary>
    private string OriginalName(string cbz) =>
        comicFiles.ReadOriginalMark(cbz) is { } name && name == Path.GetFileName(name) ? name : Path.GetFileNameWithoutExtension(cbz);

    /// <summary>
    /// The names a stored CBZ can have, the first free one is taken: the original's name with <c>.cbz</c> for its extension; after its
    /// whole file name when a book that differs only in the extension has that (<c>Saga 1.epub</c> beside <c>Saga 1.pdf</c>); numbered
    /// when the root and the write folder both have a file of this name
    /// </summary>
    internal static IEnumerable<string> StoredNames(string originalName)
    {
        var plain = Path.GetFileNameWithoutExtension(originalName);
        if (plain.Length > 0)
        {
            yield return plain + ".cbz";
        }
        yield return originalName + ".cbz";
        for (var number = 2; number < 100; number++)
        {
            yield return $"{originalName} ({number}).cbz";
        }
    }

    private static HashSet<string> Files(List<StoredBookFile> stored) => stored.Select(book => book.File).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The stored CBZs that are named after the original's whole file name (all of older versions) while the plain name
    /// (<see cref="StoredNames"/>) is free, and that plain path. Also one that was renamed already but not recorded (the server was
    /// killed in between).
    /// </summary>
    private IEnumerable<(StoredBookFile Book, string Original, string Plain)> LongNames(List<StoredBookFile> stored)
    {
        var taken = Files(stored);
        foreach (var book in stored)
        {
            var original = Path.GetFileName(book.Url);
            if (Path.GetFileName(book.File) != original + ".cbz" || Path.GetDirectoryName(book.File) is not { } folder)
            {
                continue;
            }
            var plain = Path.Join(folder, StoredNames(original).First());
            if (taken.Contains(plain) || !(File.Exists(book.File) ? !File.Exists(plain) : File.Exists(plain) && IsMarked(plain, original)))
            {
                continue;
            }
            taken.Add(plain);
            yield return (book, original, plain);
        }
    }

    private bool IsMarked(string cbz, string original)
    {
        try
        {
            return comicFiles.ReadOriginalMark(cbz) == original;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Gives the CBZs of <see cref="LongNames"/> the plain name, without converting anything: the original's name is noted in the CBZ
    /// first, then it is renamed, then recorded, so a server that is killed in between finishes it the next time. A file that cannot
    /// be renamed stays in use as it is. A book that is being converted is left alone. After an update this can be thousands of files,
    /// so it is shown on the library's progress as a catch-up task (<see cref="MaintenanceTasks.PlainNames"/>) and waits while the
    /// background work is paused.
    /// </summary>
    private async Task ShortenNamesAsync(Library library, List<StoredBookFile> stored, CancellationToken cancellationToken)
    {
        // counted first, but looked at again one by one below: a conversion may take a name in the meantime
        var total = LongNames(stored).Count();
        if (total == 0)
        {
            return;
        }
        int renamed = 0, failed = 0;
        string? reason = null;
        var progress = scanProgress.Find(library.Id);
        var own = progress is null;
        progress ??= scanProgress.Start(library.Id, ScanKinds.Maintenance, 1, ScanPhases.Analyzing);
        progress.MaintenanceStarted(MaintenanceTasks.PlainNames, total);
        try
        {
            foreach (var (book, original, plain) in LongNames(stored))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await adminPause.WaitAsync(cancellationToken);
                try
                {
                    lock (_names)
                    {
                        if (book.Stamp is null || queue.IsStoring(plain, book.BookId))
                        {
                            continue;
                        }
                        if (File.Exists(book.File))
                        {
                            if (File.Exists(plain))
                            {
                                // a conversion took the name while this waited (for the resume of the background work)
                                continue;
                            }
                            comicFiles.MarkOriginal(book.File, original);
                            LibraryFiles.Rename(library, book.File, Path.GetFileName(plain));
                        }
                    }
                    await conversions.RecordAsync(book.BookId, plain, book.Stamp, new FileInfo(plain).Length, CancellationToken.None, book.Smaller);
                    renamed++;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    failed++;
                    reason ??= exception.Message;
                }
                finally
                {
                    progress.MaintenanceBookDone();
                }
            }
        }
        finally
        {
            progress.MaintenanceEnded();
            if (own)
            {
                progress.End(cancellationToken.IsCancellationRequested ? ScanPhases.Cancelled : ScanPhases.Done);
            }
        }
        if (renamed > 0)
        {
            logger.LogInformation("Library {Library}: {Count} stored CBZs renamed, without the original's extension", library.Name, renamed);
        }
        if (failed > 0)
        {
            logger.LogWarning("Library {Library}: {Count} stored CBZs could not be renamed and keep their name: {Reason}", library.Name, failed, reason);
        }
    }
}
