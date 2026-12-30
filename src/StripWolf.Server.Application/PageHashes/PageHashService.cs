using System.Buffers;
using System.Diagnostics;
using System.IO.Hashing;

namespace StripWolf.Server.Application.PageHashes;

/// <summary>
/// Finds repeated pages (library option <c>hashPages</c>, Komga's name; docs/architecture.md, "Repeated pages"): scanner credit
/// pages, publisher adverts and other images that recur in many books, so an admin can mark them once and every reader skips them.
/// <para>
/// Cheap by design. ZIP, RAR and 7-Zip archives (and EPUBs) declare a CRC-32 and size per entry; the analysis stores them with
/// the pages at no extra cost. A CRC and size pair in at least <see cref="StripWolfOptions.RepeatedPageMinBooks"/> different books
/// makes a candidate, and only candidates are read and hashed (XXH3-128 of the page's bytes, as Komga's page hashes), which
/// confirms that they are the same image. Books analyzed before the CRCs were stored get them from their archive's entry list
/// (no page is decompressed for that). PDF pages have no stored bytes and are never compared. Files are never changed.
/// </para>
/// <para>
/// Runs as a task of the lowest priority (<see cref="HashPagesTask"/>) after scans and at startup: it gives way (queues itself
/// again) as soon as other work is queued and pauses while someone reads, like the barcode search.
/// </para>
/// </summary>
public sealed class PageHashService(
    ILibraryRepository libraries,
    IBookRepository books,
    IPageHashRepository pageHashes,
    PageFiles pages,
    ArchiveCache archives,
    TaskQueue queue,
    ScanProgressTracker progressTracker,
    ServerActivity activity,
    StripWolfOptions options,
    TimeProvider clock,
    ILogger<PageHashService> logger)
{
    /// <summary>The longest pause before one book while someone reads</summary>
    private static readonly TimeSpan MaxReaderPause = TimeSpan.FromSeconds(10);

    /// <summary>Books whose CRCs are read per database round</summary>
    private const int CrcBatch = 200;

    /// <summary>This task as a task, for <see cref="TaskQueue.HasWaitingAhead"/></summary>
    private static readonly HashPagesTask Self = new(string.Empty);

    /// <summary>At least two books make a repeat</summary>
    public int MinBooks => Math.Max(2, options.RepeatedPageMinBooks);

    /// <summary>Whether a run would find page checksums to read or pages to hash (<see cref="Scanning.UnfinishedWork"/>)</summary>
    public async Task<bool> HasWorkAsync(Library library, CancellationToken cancellationToken) =>
        library is { Unavailable: false, HashPages: true }
        && (await pageHashes.CountBooksWithoutCrcsAsync(library.Id, cancellationToken) > 0
            || (await pageHashes.ListPagesToHashAsync(library.Id, MinBooks, cancellationToken)).Count > 0);

    public async Task RunAsync(string libraryId, CancellationToken cancellationToken)
    {
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken);
        if (library is not { Unavailable: false, HashPages: true })
        {
            return;
        }
        var watch = Stopwatch.StartNew();
        int crcBooks = 0, hashed = 0;
        // shown on the library's progress (the last task's, else one of its own) while it runs: it can take hours on a large library
        ScanProgress? progress = null;
        var own = false;
        void Show(string task, int total)
        {
            if (progress is null)
            {
                progress = progressTracker.Find(libraryId);
                own = progress is null;
                progress ??= progressTracker.Start(libraryId, ScanKinds.Maintenance, 1, ScanPhases.Analyzing);
                logger.LogInformation("Repeated pages of library {Library}: {Task} of {Count} books", library.Name, task, total);
            }
            progress.MaintenanceStarted(task, total);
        }
        try
        {
            // 1. CRCs of books analyzed before they were stored (the entry list only)
            if (await pageHashes.CountBooksWithoutCrcsAsync(libraryId, cancellationToken) is > 0 and var withoutCrcs)
            {
                Show(MaintenanceTasks.PageChecksums, withoutCrcs);
            }
            while (true)
            {
                var pending = await pageHashes.ListBooksWithoutCrcsAsync(libraryId, CrcBatch, cancellationToken);
                if (pending.Count == 0)
                {
                    break;
                }
                foreach (var bookId in pending)
                {
                    if (!await MayGoOnAsync(cancellationToken))
                    {
                        Yield(libraryId);
                        return;
                    }
                    await ReadAndStoreCrcsAsync(library, bookId, cancellationToken);
                    crcBooks++;
                    progress?.MaintenanceBookDone();
                }
            }

            // 2. hash the pages whose CRC and size repeat in other books
            var toHash = await pageHashes.ListPagesToHashAsync(libraryId, MinBooks, cancellationToken);
            var byBook = toHash.GroupBy(page => page.BookId, StringComparer.Ordinal).ToList();
            if (byBook.Count > 0)
            {
                Show(MaintenanceTasks.PageHashes, byBook.Count);
            }
            foreach (var book in byBook)
            {
                if (!await MayGoOnAsync(cancellationToken))
                {
                    Yield(libraryId);
                    return;
                }
                hashed += await HashPagesAsync(library, book.Key, book.Select(page => page.Number).ToList(), cancellationToken);
                progress?.MaintenanceBookDone();
            }
        }
        finally
        {
            if (progress is not null)
            {
                progress.MaintenanceEnded();
                if (own)
                {
                    progress.End(cancellationToken.IsCancellationRequested ? ScanPhases.Cancelled : ScanPhases.Done);
                }
            }
            if (hashed > 0)
            {
                // a page hashed now can be one an admin decided to skip already: a cover made from it is made again
                queue.Enqueue(new RemakeCoversTask(libraryId));
            }
            if (crcBooks > 0 || hashed > 0)
            {
                logger.LogInformation("Repeated pages of library {Library}: read the page checksums of {Books} books and hashed {Pages} pages in {Seconds:0.0} s",
                    library.Name, crcBooks, hashed, watch.Elapsed.TotalSeconds);
            }
        }
    }

    /// <summary>Stores the CRC-32 of a book's pages from its archive's entry list (nothing is decompressed)</summary>
    internal async Task ReadAndStoreCrcsAsync(Library library, string bookId, CancellationToken cancellationToken)
    {
        var crcs = new Dictionary<string, uint>(StringComparer.Ordinal);
        if (await books.GetFileInfoAsync(bookId, LibraryAccess.System, cancellationToken) is { MediaStatus: "READY" } info
            && PageFiles.FormatOf(info) is { } format && (BookFormats.IsComicArchive(format) || format == BookFormat.Epub)
            && LibraryRoots.ResolveBookPath(info.Url, library) is { } path && File.Exists(path))
        {
            var cached = archives.Contains(path);
            try
            {
                using var lease = await archives.AcquireAsync(path, info.FileSize, info.FileLastModified, format, cancellationToken);
                foreach (var entry in lease.Archive.Entries)
                {
                    if (entry.Crc32 is { } crc)
                    {
                        crcs.TryAdd(entry.Name, crc);
                    }
                }
            }
            catch (Exception exception) when (exception is ArchiveException or InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // a broken or vanished file: the next scan sees it; its pages just have no CRC
                logger.LogDebug("The page checksums of book {BookId} could not be read: {Reason}", bookId, exception.Message);
            }
            finally
            {
                if (!cached)
                {
                    archives.ReleaseAfterBackgroundWork(path);
                }
            }
        }
        // also with none: the book is not looked at again until it is analyzed again
        await pageHashes.SaveCrcsAsync(bookId, crcs, cancellationToken);
    }

    /// <summary>Hashes the given pages of one book; returns how many were hashed</summary>
    internal async Task<int> HashPagesAsync(Library library, string bookId, IReadOnlyList<int> numbers, CancellationToken cancellationToken)
    {
        if (await books.GetFileInfoAsync(bookId, LibraryAccess.System, cancellationToken) is not { MediaStatus: "READY" } info
            || LibraryRoots.ResolveBookPath(info.Url, library) is not { } path || !File.Exists(path)
            || await books.GetPageInfosAsync(bookId, LibraryAccess.System, cancellationToken) is not { Count: > 0 } pageList)
        {
            return 0;
        }
        var book = new ReadableBook(info, path);
        var cached = archives.Contains(path);
        var done = 0;
        try
        {
            foreach (var number in numbers)
            {
                if (number < 1 || number > pageList.Count)
                {
                    continue;
                }
                try
                {
                    await using var bytes = await pages.ReadEntryAsync(book, pageList[number - 1], cancellationToken);
                    var hash = await HashAsync(bytes, cancellationToken);
                    await pageHashes.SavePageHashAsync(bookId, number, hash, cancellationToken);
                    done++;
                }
                catch (ServiceException exception)
                {
                    logger.LogDebug("Page {Page} of book {BookId} could not be hashed: {Reason}", number, bookId, exception.Message);
                }
            }
        }
        finally
        {
            if (!cached)
            {
                archives.ReleaseAfterBackgroundWork(path);
            }
        }
        return done;
    }

    /// <summary>
    /// A hash from a request: trimmed and lowercased; 400 when blank, longer than 64 characters or not hexadecimal (Komga's hashes
    /// are 32 hex characters)
    /// </summary>
    public static string ParseHash(string? hash)
    {
        var value = (hash ?? "").Trim().ToLowerInvariant();
        if (value.Length is 0 or > 64 || !value.All(char.IsAsciiHexDigit))
        {
            throw ServiceException.BadRequest("hash must be the hexadecimal page hash");
        }
        return value;
    }

    /// <summary>An action from a request; 400 when it is not one of <see cref="PageHashActions"/></summary>
    public static string ParseAction(string? action) =>
        action is not null && PageHashActions.All.Contains(action)
            ? action
            : throw ServiceException.BadRequest("action must be one of " + string.Join(", ", PageHashActions.All));

    /// <summary>
    /// Komga's "delete all matches" (<c>POST page-hashes/{hash}/delete-all</c>): this server never changes a file, so the image is
    /// skipped in every book instead; a decision to skip it stays as it is, IGNORE or no decision become DELETE_MANUAL
    /// </summary>
    public async Task SkipEverywhereAsync(string hash, CancellationToken cancellationToken)
    {
        if (await pageHashes.GetKnownAsync(hash, cancellationToken) is { } known && PageHashActions.Skips(known.Action))
        {
            return;
        }
        await DecideAsync(hash, null, PageHashActions.DeleteManual, cancellationToken);
    }

    /// <summary>
    /// Records or changes the decision on an image (the size is kept from the pages when not given); when readers skip it from now on,
    /// or no longer, the covers follow at once
    /// </summary>
    public async Task DecideAsync(string hash, long? size, string action, CancellationToken cancellationToken)
    {
        var skippedBefore = await IsSkippedAsync(hash, cancellationToken);
        await pageHashes.SetKnownAsync(hash, size, action, cancellationToken);
        if (skippedBefore != PageHashActions.Skips(action))
        {
            await QueueCoversAsync(cancellationToken);
        }
    }

    /// <summary>Forgets the decision on an image (it is a repeated page again); false when there was none</summary>
    public async Task<bool> ForgetAsync(string hash, CancellationToken cancellationToken)
    {
        var skippedBefore = await IsSkippedAsync(hash, cancellationToken);
        if (!await pageHashes.DeleteKnownAsync(hash, cancellationToken))
        {
            return false;
        }
        if (skippedBefore)
        {
            await QueueCoversAsync(cancellationToken);
        }
        return true;
    }

    private async Task<bool> IsSkippedAsync(string hash, CancellationToken cancellationToken) =>
        await pageHashes.GetKnownAsync(hash, cancellationToken) is { } known && PageHashActions.Skips(known.Action);

    /// <summary>The covers made from a page that is skipped now (or was until now) are made again, in every library that skips pages</summary>
    private async Task QueueCoversAsync(CancellationToken cancellationToken)
    {
        foreach (var library in await libraries.ListAsync(LibraryAccess.All, cancellationToken))
        {
            if (library is { Unavailable: false, HashPages: true })
            {
                queue.Enqueue(new RemakeCoversTask(library.Id, Asked: true));
            }
        }
    }

    /// <summary>XXH3-128 (seed 0) of a stream's remaining bytes as lowercase hex, as Komga's page and file hashes</summary>
    public static async Task<string> HashAsync(Stream stream, CancellationToken cancellationToken)
    {
        var hash = new XxHash128();
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
            {
                hash.Append(buffer.AsSpan(0, read));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        return Convert.ToHexStringLower(hash.GetCurrentHash());
    }

    /// <summary>Queues the task again (it runs when nothing else waits)</summary>
    private void Yield(string libraryId) => queue.GiveWay(new HashPagesTask(libraryId));

    /// <summary>
    /// False when other work is queued (the run gives way); waits while someone reads, at most <see cref="MaxReaderPause"/>
    /// </summary>
    private async Task<bool> MayGoOnAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var start = clock.GetTimestamp();
        while (activity.IsInteractive && clock.GetElapsedTime(start) < MaxReaderPause)
        {
            if (queue.HasWaitingAhead(Self))
            {
                return false;
            }
            var wait = activity.InteractiveRemaining;
            await Task.Delay(wait < TimeSpan.FromMilliseconds(50) ? TimeSpan.FromMilliseconds(50) : wait > TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait,
                clock, cancellationToken);
        }
        return !queue.HasWaitingAhead(Self);
    }
}
