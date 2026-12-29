using StripWolf.Formats.Panels;
using System.Diagnostics;
using System.IO.Compression;

namespace StripWolf.Server.Application.Conversion;

/// <summary>Who waits for a conversion: an explicit request first, then a reader who opened the book, then library conversions, then conversions ahead of time</summary>
public enum ConversionPriority
{
    Requested = 0,
    Reading = 1,
    Library = 2,
    AheadOfTime = 3,
}

/// <summary>Conversion counts of one library (<see cref="ConversionService.CountsAsync"/>, fields as in <c>LibraryCounts</c>)</summary>
public sealed record LibraryConversionCounts(int Waiting, int Running, int Failed, int Convertible, int Converted, int NotPreConverted);

/// <summary>
/// Converts PDFs, comic EPUBs and solid RAR/7z archives to CBZ in the background, one book at a time (all PDF rendering goes through
/// the single PDFium thread anyway, at the lowest priority so readers come first). A solid archive is repacked in one sequential pass
/// (<see cref="IComicFiles.Repack"/>): its page images are copied unchanged, so afterwards every page can be read without decompressing the
/// pages before it.
/// <list type="bullet">
/// <item><b>Cache conversions</b> (a reader opened a PDF, or a client asked for <c>?format=cbz</c>): the CBZ goes to
/// <c>DataPath/cache/converted/{bookId}-{stamp}.cbz</c> (bounded LRU). Once it exists, the PDF's pages are served from it and the
/// book's rendered pages are dropped from the page cache.</item>
/// <item><b>Library conversions</b> (library option <c>convertToCbz</c>): after a scan every PDF/comic EPUB/solid archive without a
/// current CBZ is converted and stored through <see cref="LibraryFiles"/> in the library's write folder
/// (<see cref="LibraryRoots.WriteFolder"/>), in its hidden <see cref="LibraryRoots.ConvertedFolderName"/> folder laid out like the
/// library. The CBZ is not a book of its own: it belongs to the book it was made from (<c>book.converted_file</c>), whose pages,
/// barcode search and <c>?format=cbz</c> download come from it; the book keeps its id, series, metadata and read progress. The
/// source's file state is recorded, so rescans do not convert twice; a changed source is converted again, replacing the old CBZ.</item>
/// <item>A library without a write folder (read-only, or its write folder is missing) stores nothing: its books are converted into
/// the cache like those of a library without <c>convertToCbz</c> (ahead of time with StripWolf:ConvertOnScan, else when first used).
/// The reason is logged once and listed in <see cref="ConversionOverview.TargetProblems"/>; library jobs that were already queued
/// move to the cache.</item>
/// <item><b>Conversions ahead of time</b> (StripWolf:ConvertOnScan, libraries that store no CBZs): after a scan every comic
/// PDF/EPUB is converted into the cache as <c>{bookId}-{stamp}.pinned.cbz</c>. Pinned CBZs use at most
/// <see cref="CacheFolders.PinnedBudget"/> and are never evicted for other files; when that share is full the remaining books are
/// counted (<see cref="ConversionOverview.NotPreConverted"/>) and converted on first use instead, so nothing churns.</item>
/// <item><b>Smaller copies</b> (<see cref="RequestSmaller"/>, an admin's "Make smaller" on an oversized book): the pages are written
/// again, those far larger than a screen with less resolution when asked (<see cref="IImageProcessor.WriteSmaller"/>), into a CBZ stored like that of a library conversion,
/// whatever the book's format and the library's options are. The original stays; <see cref="SmallerCopyService"/> goes back to it or
/// lets the copy take its place.</item>
/// </list>
/// A CBZ stores the page images uncompressed (they are compressed already) plus a ComicInfo.xml from the book's metadata (for PDFs:
/// the outline as page bookmarks, the PDF title and author when the book has none). Jobs and failures are in memory: a restart
/// forgets them; the scheduler queues every library again at startup, and books that are already converted are skipped.
/// <para>
/// <b>Free space</b>: before each conversion the volumes it writes to (the conversion temp folder or the converted cache, and a
/// library conversion's write folder) must have room for the expected CBZ (<see cref="EstimateBytes"/>) plus
/// StripWolf:ConversionReserveBytes. When one has not, or a conversion runs out of space anyway, the conversions pause
/// (<see cref="ConversionOverview.Paused"/>): the book stays queued and nothing is counted as failed; every minute the space is
/// checked again and the conversions go on by themselves. A book that ran out of space is expected to need twice as much the next
/// time; after <see cref="DiskFullTriesMax"/> such tries it fails like any other conversion.
/// </para>
/// </summary>
public sealed class ConversionService(
    IComicFiles comicFiles,
    IImageProcessor images,
    IPdfRenderer pdf,
    PdfPages pdfPages,
    CacheFolders caches,
    IBookRepository books,
    ISeriesRepository series,
    ILibraryRepository libraries,
    IConversionRepository conversions,
    IConversionHistoryRepository history,
    IUploadRepository uploads,
    ServerPaths paths,
    StripWolfOptions options,
    ServerActivity activity,
    BackgroundThreads background,
    ScanProgressTracker scanProgress,
    DiskSpace disk,
    BackgroundPause adminPause,
    IPanelRepository panels,
    LibraryPriorities libraryPriorities,
    ILogger<ConversionService> logger) : BackgroundService
{
    public const string StateNone = "none";
    public const string StateQueued = "queued";
    public const string StateRunning = "running";
    public const string StateReady = "ready";
    public const string StateFailed = "failed";
    public const string StateUnsupported = "unsupported";

    private static readonly TimeSpan FailureMemory = TimeSpan.FromMinutes(10);

    /// <summary>Background jobs (library and ahead of time) waiting at most; a library pass beyond it is picked up by the next scan</summary>
    private const int BackgroundJobsMax = 100_000;

    /// <summary>
    /// The end of the hidden name a CBZ has while it is written into the write folder (<c>.{id}.stripwolf-converting</c>, next to
    /// where it will be stored): on the same volume, so the finished file is renamed, not copied
    /// </summary>
    internal const string WritingSuffix = ".stripwolf-converting";

    /// <summary>A half-written CBZ in a write folder that old was left by a server that was killed, and is deleted</summary>
    internal static readonly TimeSpan WritingLeftoverAge = TimeSpan.FromDays(1);

    /// <summary>A smaller copy with the same resolution must have at most this share of the original's size, or it is not kept (a little more than a
    /// trial may promise: it tries only a few pages)</summary>
    private const double SmallerShare = 0.9;

    /// <summary>Failures kept for the admin view</summary>
    private const int FailureLogMax = 200;

    /// <summary>How often a conversion held between two pages looks whether it may go on (<see cref="HoldWhilePausedAsync"/>)</summary>
    private static readonly TimeSpan PausePoll = TimeSpan.FromMilliseconds(500);

    /// <summary>A rendered PDF page is expected to take at most this much in the CBZ (<see cref="EstimateBytes"/>)</summary>
    private const long PdfPageEstimateBytes = 1024 * 1024;

    /// <summary>How often a book may run out of disk space before it counts as failed (each time it is expected to need twice as much)</summary>
    internal const int DiskFullTriesMax = 3;

    /// <summary>While the conversions are paused for disk space, the space is checked again this often (tests shorten it)</summary>
    internal TimeSpan SpaceRetryInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Why the conversions wait for disk space, or null; changed under the lock</summary>
    private ConversionPause? _paused;

    private readonly object _lock = new();

    /// <summary>Held while the name of a stored CBZ is chosen or changed; taken before <see cref="_lock"/>, never inside it</summary>
    private readonly object _names = new();
    private readonly Dictionary<string, Job> _jobs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (DateTime Time, string Reason)> _failures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ConversionFailure> _failureLog = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _notPreConverted = new(StringComparer.Ordinal);
    /// <summary>Libraries converting to CBZ without a write folder, with the reason last logged (logged once per reason)</summary>
    private readonly Dictionary<string, string> _targetProblems = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _signal = new(0);
    private long _sequence;
    private long _reserved;
    private int _onDemand;

    /// <summary>
    /// The library's background priority for a background conversion (library and ahead-of-time ones: a library with a higher
    /// priority converts first); what a person asked for or reads keeps its own order
    /// </summary>
    private int LibraryPriorityOf(Job job) => job.Priority > ConversionPriority.Reading ? libraryPriorities.Of(job.LibraryId) : 0;

    private sealed class Job(string key, string bookId, string libraryId, string kind, ConversionPriority priority, long sequence, long estimate = 0)
        : IRunningConversion
    {
        public readonly string Key = key;
        public readonly string BookId = bookId;
        public readonly string LibraryId = libraryId;

        /// <summary>One of <see cref="ConversionKinds"/></summary>
        public readonly string Kind = kind;

        /// <summary>Bytes reserved in the pinned share while an ahead-of-time job waits (the source file's size)</summary>
        public readonly long Estimate = estimate;
        public ConversionPriority Priority = priority;
        public long Sequence = sequence;
        public bool Running;

        /// <summary>
        /// Picked by the worker, which is still checking the free disk space: it is not converting yet, and while the disk is too
        /// full it goes back to the queue, so the admin views show it as waiting
        /// </summary>
        public bool CheckingSpace;

        /// <summary>Converting right now (what the admin views and the book status call running)</summary>
        public bool Converting => Running && !CheckingSpace;

        /// <summary>An admin asked to try anyway: PDF pages are rendered with <see cref="PdfLimits.Raised"/></summary>
        public bool RaisedLimits;

        /// <summary>A smaller copy whose very large pages get less resolution</summary>
        public SmallerPages PageSize;
        public int PagesDone;
        public int PagesTotal;

        /// <summary>How often this book ran out of disk space; its expected size doubles each time</summary>
        public int DiskFullTries;

        /// <summary>The library task whose conversions this job counts for (the scan after which it was queued), or null; changed under the lock</summary>
        public ScanProgress? Scan;

        /// <summary>The book's name for the progress and the history, set when the job starts converting</summary>
        public string BookName = "";

        /// <summary>Why it was queued (one of <see cref="ConversionReasons"/>), from its kind and first priority</summary>
        public readonly string Reason = kind is ConversionKinds.Library or ConversionKinds.AheadOfTime ? ConversionReasons.Scan
            : priority == ConversionPriority.Requested ? ConversionReasons.Requested : ConversionReasons.Reader;

        // for the history, set by the run: what was converted and where the CBZ went
        public string Source = "";
        public int Pages;
        public long Bytes;
        public string Destination = ConversionDestinations.None;
        public string? TargetFile;

        /// <summary>The full path a library conversion chose for its CBZ, which nothing else may take; set under <see cref="_names"/></summary>
        public volatile string? StoredFile;

        /// <summary>Notes the book being converted (for the progress and the history)</summary>
        public void Describe(BookFileInfo info)
        {
            Volatile.Write(ref BookName, info.Name);
            Source = SourceOf(info, Kind);
            Pages = info.PageCount;
        }

        /// <summary>One more page was written (from the converting thread): the task's progress shows it with its next push</summary>
        public void SetPagesDone(int done)
        {
            Volatile.Write(ref PagesDone, done);
            Volatile.Read(ref Scan)?.ConversionPagesChanged();
        }

        string IRunningConversion.Name => Volatile.Read(ref BookName);
        int IRunningConversion.PagesDone => Volatile.Read(ref PagesDone);
        int IRunningConversion.PagesTotal => Volatile.Read(ref PagesTotal);
    }

    /// <summary>Counts <paramref name="job"/> for <paramref name="scan"/> (and no longer for the task it counted for); under the lock</summary>
    private static void Attach(Job job, ScanProgress? scan)
    {
        if (scan is null || ReferenceEquals(job.Scan, scan))
        {
            return;
        }
        job.Scan?.ConversionDetached(job.Running);
        job.Scan = scan;
        scan.ConversionAttached(job, job.Running);
    }

    /// <summary>
    /// The background conversions of a library (after a scan, ahead of time) count for the library's current task from now on:
    /// the ones queued now and those still waiting from an earlier pass. Under the lock.
    /// </summary>
    private void AttachLibraryJobs(string libraryId, ScanProgress? scan)
    {
        if (scan is null)
        {
            return;
        }
        foreach (var job in _jobs.Values)
        {
            if (job.LibraryId == libraryId && job.Kind is ConversionKinds.Library or ConversionKinds.AheadOfTime)
            {
                Attach(job, scan);
            }
        }
    }

    /// <summary>True for books that can be converted: READY PDFs, READY comic EPUBs, READY solid RAR and 7z archives, READY standalone ACBF</summary>
    public static bool CanConvert(BookFileInfo info) =>
        info.MediaStatus == "READY" && info.PageCount > 0 && !info.Deleted
        && (PdfPages.IsPdf(info) || (PdfPages.IsEpub(info) && info.ContentKind == BookContentKinds.Comic) || IsSequential(info));

    /// <summary>True for a solid RAR (CBR) or 7z (CB7) archive: page n needs every entry before it decompressed</summary>
    public static bool IsSolidArchive(BookFileInfo info) =>
        info.Solid && BookFormats.FromMediaType(info.MediaType) is BookFormat.Cbr or BookFormat.Cb7;

    /// <summary>True for a standalone ACBF document: its pages are base64 inside one XML file, found by reading it from the start</summary>
    public static bool IsAcbf(BookFileInfo info) => BookFormats.FromMediaType(info.MediaType) == BookFormat.Acbf;

    /// <summary>
    /// A book whose pages are read in one sequential pass (solid archives, standalone ACBF): converted by repacking (<see cref="IComicFiles.Repack"/>),
    /// and its pages come from the CBZ once there is one. Unlike solid archives, ACBF does not depend on <c>convertSolidArchives</c>.
    /// </summary>
    public static bool IsSequential(BookFileInfo info) => IsSolidArchive(info) || IsAcbf(info);

    /// <summary>What a book's conversion converts: one of <see cref="ConversionSources"/>, "" when it cannot be converted</summary>
    public static string SourceOf(BookFileInfo? info) => info is null ? "" : PdfPages.IsPdf(info) ? ConversionSources.Pdf
        : PdfPages.IsEpub(info) ? ConversionSources.Epub
        : IsSolidArchive(info) ? (BookFormats.FromMediaType(info.MediaType) == BookFormat.Cbr ? ConversionSources.SolidRar : ConversionSources.Solid7z)
        : IsAcbf(info) ? ConversionSources.Acbf
        : "";

    /// <summary><see cref="SourceOf(BookFileInfo?)"/> of a conversion of this kind: a smaller copy is made of any archive</summary>
    private static string SourceOf(BookFileInfo? info, string kind) => kind == ConversionKinds.Smaller ? ConversionSources.Smaller : SourceOf(info);

    /// <summary>The entry name of page <paramref name="number"/> in a CBZ made from an EPUB or a solid archive: <c>0001.jpg</c> …</summary>
    public static string PageEntryName(int number, string mediaType) =>
        number.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) + Extension(mediaType);

    /// <summary>
    /// A reader opened a page of a solid archive that has no CBZ yet: queue its conversion into the cache (like opening a PDF), unless
    /// its library turned <c>convertSolidArchives</c> off. Never throws for a full queue (reading works without the CBZ).
    /// </summary>
    public async Task RequestForReaderAsync(BookFileInfo info, CancellationToken cancellationToken)
    {
        if (!IsSequential(info) || !CanConvert(info) || pdfPages.HasConverted(info))
        {
            return;
        }
        lock (_lock)
        {
            if (_jobs.ContainsKey(CacheKey(info.Id)) || _jobs.ContainsKey(LibraryKey(info.Id))
                || (_failures.TryGetValue(CacheKey(info.Id), out var failure) && DateTime.UtcNow - failure.Time < FailureMemory))
            {
                return;
            }
        }
        var library = await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken);
        if (library is null || (IsSolidArchive(info) && !library.ConvertSolidArchives))
        {
            return;
        }
        try
        {
            Request(info, ConversionPriority.Reading);
        }
        catch (ServiceException)
        {
            // the conversion queue is full: reading works without it
        }
    }

    /// <summary>The state of a book's conversion (cache or library)</summary>
    public ConversionStatus GetStatus(BookFileInfo info)
    {
        if (PdfPages.StoredFile(info) is { } stored)
        {
            return new ConversionStatus(info.Id, StateReady, info.PageCount, info.PageCount, new FileInfo(stored).Length);
        }
        if (!CanConvert(info))
        {
            return new ConversionStatus(info.Id, StateUnsupported, 0, info.PageCount);
        }
        if (pdfPages.ConvertedFile(info) is { } file)
        {
            return new ConversionStatus(info.Id, StateReady, info.PageCount, info.PageCount, new FileInfo(file).Length);
        }
        lock (_lock)
        {
            string[] keys = [CacheKey(info.Id), LibraryKey(info.Id)];
            foreach (var key in keys)
            {
                if (_jobs.TryGetValue(key, out var job))
                {
                    return new ConversionStatus(info.Id, job.Converting ? StateRunning : StateQueued, job.PagesDone, job.PagesTotal > 0 ? job.PagesTotal : info.PageCount);
                }
            }
            foreach (var key in keys)
            {
                if (_failures.TryGetValue(key, out var failure) && DateTime.UtcNow - failure.Time < FailureMemory)
                {
                    return new ConversionStatus(info.Id, StateFailed, 0, info.PageCount, null, failure.Reason);
                }
            }
        }
        return new ConversionStatus(info.Id, StateNone, 0, info.PageCount);
    }

    /// <summary>
    /// Starts the cache conversion of a book (or moves a waiting one up to <paramref name="priority"/>) and returns its state.
    /// A failure is remembered for ten minutes; an explicit request (<see cref="ConversionPriority.Requested"/>) retries it.
    /// </summary>
    /// <exception cref="ServiceException">503 when too many conversions are waiting.</exception>
    public ConversionStatus Request(BookFileInfo info, ConversionPriority priority) => Request(info, priority, ConversionKinds.OnDemand);

    private ConversionStatus Request(BookFileInfo info, ConversionPriority priority, string kind, bool raisedLimits = false)
    {
        if (!CanConvert(info) || pdfPages.ConvertedFile(info) is not null)
        {
            return GetStatus(info);
        }
        var key = CacheKey(info.Id);
        lock (_lock)
        {
            if (_jobs.TryGetValue(key, out var existing))
            {
                if (priority < existing.Priority)
                {
                    existing.Priority = priority;
                }
                existing.RaisedLimits |= raisedLimits;
            }
            else
            {
                if (_failures.TryGetValue(key, out var failure) && DateTime.UtcNow - failure.Time < FailureMemory && priority != ConversionPriority.Requested)
                {
                    return GetStatus(info);
                }
                _failures.Remove(key);
                if (kind == ConversionKinds.OnDemand && _onDemand >= Math.Max(1, options.ConversionQueueMax))
                {
                    throw new ServiceException(ServiceError.ServiceUnavailable, "Too many conversions are waiting, try again later");
                }
                Add(new Job(key, info.Id, info.LibraryId, kind, priority, _sequence++) { RaisedLimits = raisedLimits });
            }
        }
        return GetStatus(info);
    }

    /// <summary>
    /// "Convert now" and "retry" of the admin view: forgets an earlier failure and puts the book at the front, as a library conversion
    /// when its library converts to CBZ, else into the cache (pinned when it fits the ahead-of-time share). Null when the book is
    /// unknown.
    /// </summary>
    public Task<ConversionStatus?> ConvertNowAsync(string bookId, CancellationToken cancellationToken) => ConvertNowAsync(bookId, false, cancellationToken);

    /// <summary>
    /// <see cref="ConvertNowAsync(string, CancellationToken)"/>; with <paramref name="raisedLimits"/> ("Try anyway" of a conversion that
    /// failed on a PDF limit) the book's PDF pages are rendered with <see cref="PdfLimits.Raised"/> this once
    /// </summary>
    public async Task<ConversionStatus?> ConvertNowAsync(string bookId, bool raisedLimits, CancellationToken cancellationToken)
    {
        var info = await books.GetFileInfoAsync(bookId, LibraryAccess.System, cancellationToken);
        if (info is null || info.Deleted)
        {
            return null;
        }
        ConversionFailure? failed;
        lock (_lock)
        {
            _failureLog.TryGetValue(bookId, out failed);
        }
        if (failed is { Kind: ConversionKinds.Smaller })
        {
            RequestSmaller(info, failed.PageSize);
            return GetStatus(info);
        }
        lock (_lock)
        {
            _failures.Remove(CacheKey(bookId));
            _failures.Remove(LibraryKey(bookId));
            _failureLog.Remove(bookId);
        }
        if (!CanConvert(info))
        {
            return GetStatus(info);
        }
        var library = await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken);
        if (library is { ConvertToCbz: true } && (library.ConvertSolidArchives || !IsSolidArchive(info)) && StoresCbzs(library))
        {
            lock (_lock)
            {
                var key = LibraryKey(bookId);
                if (_jobs.TryGetValue(key, out var existing))
                {
                    existing.Priority = ConversionPriority.Requested;
                    existing.RaisedLimits |= raisedLimits;
                }
                else
                {
                    Add(new Job(key, bookId, info.LibraryId, ConversionKinds.Library, ConversionPriority.Requested, _sequence++) { RaisedLimits = raisedLimits });
                }
            }
            return GetStatus(info);
        }
        return Request(info, ConversionPriority.Requested, options.ConvertOnScan ? ConversionKinds.AheadOfTime : ConversionKinds.OnDemand, raisedLimits);
    }

    /// <summary>
    /// True for books a smaller copy can be made of: READY archives (CBZ, CBR, CB7, CBT, solid ones too) and standalone ACBF. A PDF's
    /// pages are rendered for its CBZ anyway, and an EPUB is more than its images.
    /// </summary>
    public static bool CanMakeSmaller(BookFileInfo info) =>
        info.MediaStatus == "READY" && info.PageCount > 0 && !info.Deleted && !PdfPages.IsPdf(info) && !PdfPages.IsEpub(info);

    /// <summary>Queues the smaller copy of a book ahead of all background work; nothing happens when it waits or runs already</summary>
    /// <param name="pages">How large its pages are (<see cref="SmallerPageSize"/>)</param>
    public void RequestSmaller(BookFileInfo info, SmallerPages pages)
    {
        var key = SmallerKey(info.Id);
        lock (_lock)
        {
            if (_jobs.ContainsKey(key))
            {
                return;
            }
            _failures.Remove(key);
            _failureLog.Remove(info.Id);
            Add(new Job(key, info.Id, info.LibraryId, ConversionKinds.Smaller, ConversionPriority.Requested, _sequence++) { PageSize = pages });
        }
    }

    /// <summary>The smaller copy being made of a book (or that failed since the server started); null when there is none</summary>
    public ConversionStatus? SmallerJob(BookFileInfo info)
    {
        lock (_lock)
        {
            if (_jobs.TryGetValue(SmallerKey(info.Id), out var job))
            {
                return new ConversionStatus(info.Id, job.Converting ? StateRunning : StateQueued, job.PagesDone, job.PagesTotal > 0 ? job.PagesTotal : info.PageCount);
            }
            return _failures.TryGetValue(SmallerKey(info.Id), out var failure)
                ? new ConversionStatus(info.Id, StateFailed, 0, info.PageCount, null, failure.Reason)
                : null;
        }
    }

    /// <summary>Takes a waiting smaller copy off the queue; false when it is being made right now</summary>
    public bool CancelSmaller(string bookId)
    {
        lock (_lock)
        {
            if (_jobs.TryGetValue(SmallerKey(bookId), out var job))
            {
                if (job.Running)
                {
                    return false;
                }
                Remove(job);
            }
            _failures.Remove(SmallerKey(bookId));
            return true;
        }
    }

    /// <summary>
    /// The smaller copies of a library that belong to nothing any more: the original is another file now, or the copy itself was
    /// deleted. Not those whose original is gone (they take its place, <see cref="OriginalReplacement"/>); none while the write folder is away.
    /// </summary>
    private async Task<List<ReplacingCopy>> UselessSmallerAsync(Library library, CancellationToken cancellationToken)
    {
        if (!StoresCbzs(library))
        {
            return [];
        }
        var copies = await conversions.ListReplacingAsync(library.Id, cancellationToken);
        lock (_lock)
        {
            return copies.Where(copy => copy.Smaller && !_jobs.ContainsKey(SmallerKey(copy.BookId)) && File.Exists(copy.Url) && (!copy.Current || !File.Exists(copy.File))).ToList();
        }
    }

    private async Task DropUselessSmallerAsync(Library library, CancellationToken cancellationToken)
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

    /// <summary>
    /// True when a library conversion of the book would store a CBZ in its library's write folder: the library converts to CBZ, can
    /// store CBZs, and converts this kind of book (docs/panels.md: panels of other formats go into that CBZ)
    /// </summary>
    public async Task<bool> StoresCbzAsync(BookFileInfo info, CancellationToken cancellationToken)
    {
        if (!CanConvert(info) || await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken) is not { ConvertToCbz: true } library)
        {
            return false;
        }
        return (info.ContentKind != BookContentKinds.Text || (library.ConvertTextBooks && PdfPages.IsPdf(info)))
            && (!IsSolidArchive(info) || library.ConvertSolidArchives)
            && StoresCbzs(library);
    }

    /// <summary>The book's CBZ in its library's write folder when it is there and made from the file as it is now, else null</summary>
    public async Task<string?> CurrentStoredCbzAsync(BookFileInfo info, CancellationToken cancellationToken)
    {
        var stored = await conversions.GetStoredAsync(info.Id, cancellationToken);
        return stored is not null && File.Exists(stored.File) && stored.Stamp == await conversions.GetStampAsync(info.Id, cancellationToken)
            ? stored.File
            : null;
    }

    /// <summary>Records the size of a stored CBZ that was rewritten in place (with new panels), keeping its stamp</summary>
    public async Task RecordStoredSizeAsync(BookFileInfo info, string file, CancellationToken cancellationToken)
    {
        if (await conversions.GetStoredAsync(info.Id, cancellationToken) is { Stamp: { } stamp } stored && stored.File == file)
        {
            await conversions.RecordAsync(info.Id, file, stamp, new FileInfo(file).Length, cancellationToken, stored.Smaller);
        }
        comicFiles.ForgetCachedFile(file);
    }

    /// <summary>True while a conversion of the book waits or runs</summary>
    public bool IsConverting(string bookId)
    {
        lock (_lock)
        {
            return _jobs.ContainsKey(LibraryKey(bookId)) || _jobs.ContainsKey(CacheKey(bookId)) || _jobs.ContainsKey(SmallerKey(bookId));
        }
    }

    /// <summary>The entry name of page <paramref name="number"/> in a CBZ made by a conversion (PDF pages are rendered as JPEG)</summary>
    public static string ConvertedEntryName(BookFileInfo info, int number, string mediaType) =>
        PdfPages.IsPdf(info) ? PdfPages.PdfEntryName(number) : PageEntryName(number, mediaType);

    /// <summary>
    /// Writes the book's checked panels that are not from its file into a CBZ just made for the write folder (docs/panels.md), so a
    /// stored CBZ carries them and a new conversion keeps them. Nothing happens without such panels; a failure only costs the panels.
    /// </summary>
    private async Task AddPanelsAsync(BookFileInfo info, string cbz, bool smaller, CancellationToken cancellationToken)
    {
        var stored = await panels.GetBookPanelsAsync(info.Id, cancellationToken);
        var edits = await panels.GetPageEditsAsync(info.Id, cancellationToken);
        if (!stored.Any(page => page.Reviewed && page.Source != StripWolf.Server.Domain.Panels.PanelSources.Acbf) && edits.Count == 0)
        {
            return;
        }
        var pages = await books.GetPageInfosAsync(info.Id, LibraryAccess.System, cancellationToken) ?? [];
        var written = smaller ? await background.Run(() => ConvertedPages.Read(comicFiles, cbz, pages, cancellationToken), cancellationToken) : pages;
        var filePages = Panels.PanelFilePages.Of(written, stored, edits, page => smaller ? page.FileName : ConvertedEntryName(info, page.Number, page.MediaType));
        var withPanels = cbz + ".panels";
        try
        {
            await background.Run(() =>
            {
                using (var output = new FileStream(withPanels, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024))
                {
                    comicFiles.WritePanels(cbz, filePages, output, cancellationToken);
                    output.Flush(flushToDisk: true);
                }
                File.Move(withPanels, cbz, overwrite: true);
            }, cancellationToken);
            logger.LogInformation("Book {BookId}: its checked panels and page types are in its CBZ", info.Id);
        }
        catch (NothingToWriteException)
        {
            // only page types, which its ComicInfo.xml has from the conversion already
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Book {BookId}: the panels could not be written into its CBZ: {Reason}", info.Id, exception.Message);
        }
        finally
        {
            File.Delete(withPanels);
        }
    }

    /// <summary>
    /// Whether a run of <see cref="QueueLibraryAsync"/> (<see cref="ConvertLibraryTask"/>) would do anything (<see cref="UnfinishedWork"/>):
    /// queue a conversion, delete stored CBZs whose original is gone, or log a changed problem of the write folder
    /// </summary>
    public async Task<bool> HasWorkAsync(Library library, CancellationToken cancellationToken)
    {
        if (library is not { Unavailable: false })
        {
            return false;
        }
        if ((await UselessSmallerAsync(library, cancellationToken)).Count > 0)
        {
            return true;
        }
        if (library.ConvertToCbz)
        {
            var problem = TargetProblemText(library);
            lock (_lock)
            {
                if (problem is null ? _targetProblems.ContainsKey(library.Id) : _targetProblems.GetValueOrDefault(library.Id) != problem)
                {
                    return true;
                }
            }
            if (problem is null)
            {
                var stored = await conversions.ListStoredAsync(library.Id, cancellationToken);
                if (HasStaleStored(library, Files(stored)) || LongNames(stored).Any())
                {
                    return true;
                }
                var candidates = await conversions.ListCandidatesAsync(library.Id, library.ConvertTextBooks, library.ConvertSolidArchives, cancellationToken);
                lock (_lock)
                {
                    return candidates.Any(candidate => MayQueue(LibraryKey(candidate.BookId)));
                }
            }
        }
        if (options.ConvertOnScan)
        {
            lock (_lock)
            {
                if (_notPreConverted.ContainsValue(library.Id))
                {
                    // counted again by a run (the cache may have room now)
                    return true;
                }
            }
            var pending = await AheadOfTimeCandidatesAsync(library, cancellationToken);
            lock (_lock)
            {
                return pending.Any(info => MayQueue(CacheKey(info.Id)));
            }
        }
        return false;
    }

    /// <summary>A book's conversion is neither queued nor failed a short while ago (under the lock)</summary>
    private bool MayQueue(string key) =>
        !_jobs.ContainsKey(key) && !(_failures.TryGetValue(key, out var failure) && DateTime.UtcNow - failure.Time < FailureMemory);

    /// <summary>
    /// After a scan: queues the library conversions of every PDF/comic EPUB of a library that has no current CBZ (library option
    /// convertToCbz with a write folder), or else, with StripWolf:ConvertOnScan, the conversions ahead of time into the cache
    /// </summary>
    public async Task QueueLibraryAsync(string libraryId, CancellationToken cancellationToken)
    {
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken);
        if (library is not { Unavailable: false })
        {
            return;
        }
        await DropUselessSmallerAsync(library, cancellationToken);
        if (library.ConvertToCbz)
        {
            var problem = TargetProblemText(library);
            NoteTargetProblem(library, problem);
            if (problem is null)
            {
                await QueueLibraryConversionsAsync(library, cancellationToken);
                return;
            }
        }
        if (options.ConvertOnScan)
        {
            await QueueAheadOfTimeAsync(library, cancellationToken);
        }
    }

    private async Task QueueLibraryConversionsAsync(Library library, CancellationToken cancellationToken)
    {
        var stored = await conversions.ListStoredAsync(library.Id, cancellationToken);
        PruneStored(library, Files(stored));
        await ShortenNamesAsync(library, stored, cancellationToken);
        var candidates = await conversions.ListCandidatesAsync(library.Id, library.ConvertTextBooks, library.ConvertSolidArchives, cancellationToken);
        var queued = 0;
        lock (_lock)
        {
            foreach (var candidate in candidates)
            {
                var key = LibraryKey(candidate.BookId);
                if (!MayQueue(key))
                {
                    continue;
                }
                if (_jobs.Count >= BackgroundJobsMax)
                {
                    break;
                }
                Add(new Job(key, candidate.BookId, library.Id, ConversionKinds.Library, ConversionPriority.Library, _sequence++));
                queued++;
            }
            AttachLibraryJobs(library.Id, scanProgress.Find(library.Id));
        }
        if (queued > 0)
        {
            logger.LogInformation("Library {Library}: {Count} books queued for conversion to CBZ", library.Name, queued);
        }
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
                        lock (_lock)
                        {
                            if (book.Stamp is null || _jobs.Values.Any(job => job.StoredFile == plain || (job.Running && job.BookId == book.BookId)))
                            {
                                continue;
                            }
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

    /// <summary>The comic PDFs, EPUBs and solid archives of a library that have no CBZ in the cache</summary>
    private async Task<List<BookFileInfo>> AheadOfTimeCandidatesAsync(Library library, CancellationToken cancellationToken)
    {
        var convertText = library.ConvertTextBooks && library.IncludeTextBooks;
        var candidates = await conversions.ListCandidatesAsync(library.Id, convertText, library.ConvertSolidArchives, cancellationToken);
        var pending = new List<BookFileInfo>();
        foreach (var candidate in candidates)
        {
            var wanted = candidate.ContentKind == BookContentKinds.Comic || candidate.Solid
                || (convertText && candidate.ContentKind == BookContentKinds.Text && candidate.MediaType == "application/pdf");
            if (!wanted)
            {
                continue;
            }
            var info = await books.GetFileInfoAsync(candidate.BookId, LibraryAccess.System, cancellationToken);
            if (info is not null && CanConvert(info) && !pdfPages.HasConverted(info))
            {
                pending.Add(info);
            }
        }
        return pending;
    }

    /// <summary>
    /// Queues the comic PDFs, EPUBs and solid archives of a library without a CBZ in the cache, as long as their sizes fit the pinned share of the
    /// converted cache (what is already pinned plus what is queued); the rest is counted as not pre-converted
    /// </summary>
    private async Task QueueAheadOfTimeAsync(Library library, CancellationToken cancellationToken)
    {
        var pending = await AheadOfTimeCandidatesAsync(library, cancellationToken);
        int queued = 0, skipped = 0;
        var budget = caches.PinnedBudget;
        lock (_lock)
        {
            foreach (var bookId in _notPreConverted.Where(pair => pair.Value == library.Id).Select(pair => pair.Key).ToList())
            {
                _notPreConverted.Remove(bookId);
            }
            foreach (var info in pending)
            {
                var key = CacheKey(info.Id);
                if (!MayQueue(key))
                {
                    continue;
                }
                if (caches.Converted.PinnedBytes + _reserved + info.FileSize > budget)
                {
                    _notPreConverted[info.Id] = library.Id;
                    skipped++;
                    continue;
                }
                if (_jobs.Count >= BackgroundJobsMax)
                {
                    break;
                }
                Add(new Job(key, info.Id, library.Id, ConversionKinds.AheadOfTime, ConversionPriority.AheadOfTime, _sequence++, info.FileSize));
                queued++;
            }
            AttachLibraryJobs(library.Id, scanProgress.Find(library.Id));
        }
        if (queued > 0)
        {
            logger.LogInformation("Library {Library}: {Count} books queued for conversion to CBZ ahead of time", library.Name, queued);
        }
        if (skipped > 0)
        {
            logger.LogWarning("Library {Library}: {Count} books not pre-converted: the conversion cache is full (ConvertedCacheMaxBytes)", library.Name, skipped);
        }
    }

    /// <summary>How many of the recent failures each library has</summary>
    public Dictionary<string, int> FailuresByLibrary()
    {
        lock (_lock)
        {
            return _failureLog.Values.CountBy(failure => failure.LibraryId).ToDictionary(StringComparer.Ordinal);
        }
    }

    /// <summary>
    /// The admin view: queue, current job, recent failures and the cache. With <paramref name="libraryId"/> the jobs, failures,
    /// problems and the waiting count of that library; the current job stays whichever the worker is on.
    /// </summary>
    public async Task<ConversionOverview> GetOverviewAsync(Func<string, bool> libraryVisible, string? libraryId, CancellationToken cancellationToken)
    {
        List<(Job Job, bool Running, int Done, int Total)> shown;
        int waiting, notPreConverted;
        List<ConversionFailure> failures;
        ConversionPause? paused;
        bool Asked(string library) => libraryVisible(library) && (libraryId is null || library == libraryId);
        lock (_lock)
        {
            var running = _jobs.Values.FirstOrDefault(job => job.Converting);
            var next = _jobs.Values.Where(job => !job.Converting && Asked(job.LibraryId)).OrderBy(job => job.Priority).ThenByDescending(LibraryPriorityOf).ThenBy(job => job.Sequence).Take(10);
            shown = (running is null || !libraryVisible(running.LibraryId) ? next : next.Prepend(running)).Select(job => (job, job.Converting, job.PagesDone, job.PagesTotal)).ToList();
            waiting = _jobs.Values.Count(job => job != running && (libraryId is null || job.LibraryId == libraryId));
            failures = _failureLog.Values.Where(failure => Asked(failure.LibraryId)).OrderByDescending(failure => failure.Time).ToList();
            notPreConverted = _notPreConverted.Count;
            paused = _paused;
        }
        var jobs = new List<ConversionJob>(shown.Count);
        foreach (var (job, running, done, total) in shown)
        {
            var info = await books.GetFileInfoAsync(job.BookId, LibraryAccess.System, cancellationToken);
            jobs.Add(new ConversionJob(job.BookId, info?.Name ?? "", job.LibraryId, job.Kind, running, done, total > 0 ? total : info?.PageCount ?? 0, SourceOf(info, job.Kind)));
        }
        var current = jobs.FirstOrDefault(job => job.Running);
        var targetProblems = new List<ConversionTargetProblem>();
        foreach (var library in await libraries.ListAsync(LibraryAccess.All, cancellationToken))
        {
            if (Asked(library.Id) && library.ConvertToCbz && TargetProblem(library) is { } problem)
            {
                targetProblems.Add(new ConversionTargetProblem(library.Id, library.Name, TargetProblemText(library)!, problem.Code, problem.Folder));
            }
        }
        return new ConversionOverview(options.ConvertOnScan, waiting, current, jobs.Where(job => !job.Running).ToList(), failures, notPreConverted,
            caches.Converted.TotalBytes, caches.Converted.MaxBytes, caches.Converted.PinnedBytes, caches.PinnedBudget)
        {
            TargetProblems = targetProblems,
            Paused = paused,
            BackgroundPausedSince = adminPause.PausedSince,
            Heat = adminPause.Heat,
        };
    }

    /// <summary>
    /// True while conversions run or wait to run, so barcode and OCR reading wait for them (they would fight over the disk); false
    /// while the conversions are paused for disk space, which may last long and must not hold that work up
    /// </summary>
    public bool Busy
    {
        get
        {
            lock (_lock)
            {
                return _jobs.Count > 0 && (_paused is null || _jobs.Values.Any(job => job.Running));
            }
        }
    }

    /// <summary>Conversions waiting and whether one runs (server-wide, for the task progress)</summary>
    public (int Waiting, bool Running) QueueCounts()
    {
        lock (_lock)
        {
            var running = _jobs.Values.Any(job => job.Converting);
            return (_jobs.Count - (running ? 1 : 0), running);
        }
    }

    /// <summary>
    /// The conversion counts of each library for the admin's library list: the queue and the failures in memory (one pass over the
    /// jobs), and per library one indexed query over its convertible books with an in-memory lookup of the converted cache per book
    /// (no file is touched). The books counted are those the server converts after a scan: into the write folder
    /// (<c>convertToCbz</c>), else ahead of time into the cache (StripWolf:ConvertOnScan; PDFs of kind UNKNOWN wait for a reader);
    /// none when neither applies.
    /// </summary>
    public async Task<Dictionary<string, LibraryConversionCounts>> CountsAsync(IEnumerable<Library> libraries, CancellationToken cancellationToken)
    {
        var queue = new Dictionary<string, (int Waiting, int Running, int Failed, int NotPreConverted)>(StringComparer.Ordinal);
        lock (_lock)
        {
            foreach (var job in _jobs.Values)
            {
                var counts = queue.GetValueOrDefault(job.LibraryId);
                queue[job.LibraryId] = job.Converting ? counts with { Running = counts.Running + 1 } : counts with { Waiting = counts.Waiting + 1 };
            }
            foreach (var failure in _failureLog.Values)
            {
                var counts = queue.GetValueOrDefault(failure.LibraryId);
                queue[failure.LibraryId] = counts with { Failed = counts.Failed + 1 };
            }
            foreach (var libraryId in _notPreConverted.Values)
            {
                var counts = queue.GetValueOrDefault(libraryId);
                queue[libraryId] = counts with { NotPreConverted = counts.NotPreConverted + 1 };
            }
        }
        var result = new Dictionary<string, LibraryConversionCounts>(StringComparer.Ordinal);
        foreach (var library in libraries)
        {
            var (waiting, running, failed, notPreConverted) = queue.GetValueOrDefault(library.Id);
            int convertible = 0, converted = 0;
            var intoLibrary = library.ConvertToCbz && !library.Unavailable && StoresCbzs(library);
            if (intoLibrary || options.ConvertOnScan)
            {
                // the filters of QueueLibraryConversionsAsync and QueueAheadOfTimeAsync
                var convertText = intoLibrary ? library.ConvertTextBooks : library.ConvertTextBooks && library.IncludeTextBooks;
                foreach (var book in await conversions.ListConvertibleAsync(library.Id, convertText, library.ConvertSolidArchives, cancellationToken))
                {
                    if (!intoLibrary && !(book.ContentKind == BookContentKinds.Comic || book.Solid
                        || (convertText && book.ContentKind == BookContentKinds.Text && book.MediaType == "application/pdf")))
                    {
                        continue;
                    }
                    convertible++;
                    if (book.LibraryCbz || (!intoLibrary && pdfPages.HasConverted(book.BookId, book.FileSize, book.FileLastModified)))
                    {
                        converted++;
                    }
                }
            }
            result[library.Id] = new LibraryConversionCounts(waiting, running, failed, convertible, converted, notPreConverted);
        }
        return result;
    }

    /// <summary>Completes when no conversion is waiting or running (tests)</summary>
    public async Task WaitForIdleAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            lock (_lock)
            {
                if (_jobs.Count == 0)
                {
                    return;
                }
            }
            await Task.Delay(50, cancellationToken);
        }
    }

    /// <summary>Deletes pinned CBZs of books that are gone or changed (their budget share would otherwise stay taken)</summary>
    public async Task PruneAheadOfTimeAsync(CancellationToken cancellationToken)
    {
        var removed = 0;
        foreach (var name in caches.Converted.Names(static name => name.EndsWith(CacheFolders.PinnedSuffix, StringComparison.Ordinal)))
        {
            var dash = name.IndexOf('-', StringComparison.Ordinal);
            var info = dash > 0 ? await books.GetFileInfoAsync(name[..dash], LibraryAccess.System, cancellationToken) : null;
            if (info is null || info.Deleted || pdfPages.PinnedName(info) != name)
            {
                caches.Converted.Remove(name);
                removed++;
            }
        }
        if (removed > 0)
        {
            logger.LogInformation("Removed {Count} CBZs converted ahead of time of books that are gone or changed", removed);
        }
    }

    /// <summary>
    /// Records the size of the CBZs stored before their size was recorded (once; a book shows the size of the CBZ it is downloaded as).
    /// A CBZ that is gone is left alone: the next conversion pass makes it again.
    /// </summary>
    private async Task RecordStoredSizesAsync(CancellationToken cancellationToken)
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

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        SweepTempFolder();
        try
        {
            await PruneAheadOfTimeAsync(stoppingToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Pruning the converted cache failed: {Reason}", exception.Message);
        }
        try
        {
            await RecordStoredSizesAsync(stoppingToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Recording the sizes of stored CBZs failed: {Reason}", exception.Message);
        }
        try
        {
            await adminPause.LoadAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        adminPause.Changed += OnPauseChanged;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _signal.WaitAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            Job? job;
            // while an admin paused the background work only the conversions someone asked for or reads run; the others wait for
            // the resume, which signals once per job (OnPauseChanged)
            var onlyForPeople = adminPause.IsPaused;
            lock (_lock)
            {
                job = _jobs.Values.Where(candidate => !candidate.Running && (!onlyForPeople || candidate.Priority <= ConversionPriority.Reading)).OrderBy(candidate => candidate.Priority).ThenByDescending(LibraryPriorityOf).ThenBy(candidate => candidate.Sequence).FirstOrDefault();
                if (job is null)
                {
                    continue;
                }
                job.Running = true;
                job.CheckingSpace = true;
            }
            var pause = await CheckSpaceAsync(job, stoppingToken);
            if (pause is { Short: true })
            {
                Hold(job, pause.Value.Pause, ranOutOfSpace: false);
                if (!await WaitForSpaceAsync(stoppingToken))
                {
                    break;
                }
                continue;
            }
            Resume();
            lock (_lock)
            {
                job.CheckingSpace = false;
                job.Scan?.ConversionStarted(job);
            }
            using var work = activity.Begin();
            var started = Stopwatch.GetTimestamp();
            // for the task the job counts for: converted, failed, or nothing to do (null)
            bool? outcome = null;
            string? failed = null;
            var heldBack = false;
            try
            {
                outcome = job.Kind switch
                {
                    ConversionKinds.Library => await RunLibraryJobAsync(job, stoppingToken),
                    ConversionKinds.Smaller => await RunSmallerJobAsync(job, stoppingToken),
                    _ => await RunCacheJobAsync(job, stoppingToken),
                };
                if (!outcome.Value)
                {
                    outcome = null;
                }
                lock (_lock)
                {
                    _failureLog.Remove(job.BookId);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception) when (IsDiskFull(exception) && job.DiskFullTries + 1 < DiskFullTriesMax)
            {
                // not the book's fault: it waits for room, expected to need twice as much
                job.DiskFullTries++;
                logger.LogWarning("Converting book {BookId} to CBZ ran out of disk space: {Reason}", job.BookId, exception.Message);
                heldBack = true;
            }
            catch (Exception exception)
            {
                var reason = exception is PdfException or IOException or ServiceException or InvalidDataException or NotSupportedException ? exception.Message : exception.GetType().Name;
                logger.LogWarning("Converting book {BookId} to CBZ failed: {Reason}", job.BookId, exception.Message);
                var name = "";
                var source = "";
                try
                {
                    var info = await books.GetFileInfoAsync(job.BookId, LibraryAccess.System, CancellationToken.None);
                    name = info?.Name ?? "";
                    source = SourceOf(info, job.Kind);
                }
                catch (Exception lookup) when (lookup is not OperationCanceledException)
                {
                    // the name is for display only
                }
                outcome = false;
                failed = reason;
                if (job.BookName.Length == 0)
                {
                    job.BookName = name;
                    job.Source = source;
                }
                lock (_lock)
                {
                    _failures[job.Key] = (DateTime.UtcNow, reason);
                    _failureLog[job.BookId] = new ConversionFailure(job.BookId, name, job.LibraryId, job.Kind, reason, DateTime.UtcNow, source,
                        OverLimit: exception is PdfRenderLimitException, RaisedLimits: job.RaisedLimits, PageSize: job.PageSize);
                    PruneFailures();
                }
            }
            finally
            {
                if (!heldBack)
                {
                    lock (_lock)
                    {
                        Remove(job);
                        job.Scan?.ConversionEnded(outcome);
                    }
                    if (outcome is not null)
                    {
                        await RecordHistoryAsync(job, failed, Stopwatch.GetElapsedTime(started));
                    }
                }
                // PDFium, the image encoder and the archive reader leave their freed working memory in the C heap. The idle trimmer gives
                // it back, but not while one book follows the other: after an hour of PDFs in a row a NAS held 2.4 GB that one trim gave back
                NativeHeap.Trim();
            }
            if (heldBack)
            {
                // the half-written CBZ is deleted by now, so the space looks free again: pause for the folder with the least room anyway
                var after = await CheckSpaceAsync(job, CancellationToken.None);
                Hold(job, after?.Pause ?? new ConversionPause(paths.ConversionTempPath, disk.Available(paths.ConversionTempPath), 0, DateTime.UtcNow), ranOutOfSpace: true);
                if (!await WaitForSpaceAsync(stoppingToken))
                {
                    break;
                }
            }
        }
    }

    /// <summary>True when <paramref name="exception"/> (or one it wraps) says the disk or the user's quota is full</summary>
    internal static bool IsDiskFull(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            // ENOSPC and EDQUOT on Linux (their errno is the HResult), ERROR_DISK_FULL and ERROR_HANDLE_DISK_FULL on Windows
            if (current is IOException { HResult: 28 or 122 or unchecked((int)0x80070070) or unchecked((int)0x80070027) })
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The space a book's CBZ is expected to take: about the source file's size (archives and EPUBs keep their page images, ACBF
    /// loses its base64), for a PDF at least <see cref="PdfPageEstimateBytes"/> per rendered page; doubled for each time the book ran
    /// out of space before
    /// </summary>
    internal static long EstimateBytes(BookFileInfo info, int diskFullTries = 0)
    {
        var bytes = Math.Max(0, info.FileSize);
        if (PdfPages.IsPdf(info))
        {
            bytes = Math.Max(bytes, info.PageCount * PdfPageEstimateBytes);
        }
        return bytes << Math.Min(diskFullTries, 8);
    }

    /// <summary>
    /// The folder with the least room for the job's CBZ among the ones it writes to (the converted cache for cache conversions, the
    /// conversion temp folder and the write folder for library conversions), and whether it has less than the CBZ plus
    /// StripWolf:ConversionReserveBytes. Null when the book is gone (the run reports that). Never throws but for cancellation.
    /// </summary>
    private async Task<(ConversionPause Pause, bool Short)?> CheckSpaceAsync(Job job, CancellationToken cancellationToken)
    {
        try
        {
            var info = await books.GetFileInfoAsync(job.BookId, LibraryAccess.System, cancellationToken);
            if (info is null)
            {
                return null;
            }
            var needed = EstimateBytes(info, job.DiskFullTries) + Math.Max(0, options.ConversionReserveBytes);
            var folders = new List<string>(2);
            if (job.Kind is ConversionKinds.Library or ConversionKinds.Smaller)
            {
                folders.Add(paths.ConversionTempPath);
                var library = await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken);
                if (library is not null && LibraryRoots.WriteFolder(library) is { } write && Directory.Exists(write))
                {
                    folders.Add(write);
                }
            }
            else
            {
                folders.Add(paths.ConvertedPath);
            }
            (ConversionPause Pause, bool Short)? tightest = null;
            foreach (var folder in folders)
            {
                var free = disk.Available(folder);
                if (tightest is null || free < tightest.Value.Pause.FreeBytes)
                {
                    tightest = (new ConversionPause(folder, free, needed, DateTime.UtcNow), free < needed);
                }
            }
            return tightest;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogDebug("The free space for converting book {BookId} could not be checked: {Reason}", job.BookId, exception.Message);
            return null;
        }
    }

    /// <summary>Puts a job back in the queue (it runs first again once there is room) and pauses the conversions</summary>
    private void Hold(Job job, ConversionPause pause, bool ranOutOfSpace)
    {
        bool log;
        lock (_lock)
        {
            if (job.Running && ranOutOfSpace)
            {
                job.Scan?.ConversionStopped();
            }
            job.Running = false;
            job.CheckingSpace = false;
            job.PagesDone = 0;
            log = _paused is null || _paused.Folder != pause.Folder;
            _paused = pause with { Since = _paused?.Since ?? pause.Since };
        }
        _signal.Release();
        if (log)
        {
            logger.LogWarning("Conversions paused: {Folder} has {Free} bytes free, the next CBZ needs {Needed} (with StripWolf:ConversionReserveBytes); they go on once there is room",
                pause.Folder, pause.FreeBytes, pause.NeededBytes);
        }
    }

    /// <summary>The conversions run again (there is room): logged once</summary>
    private void Resume()
    {
        lock (_lock)
        {
            if (_paused is null)
            {
                return;
            }
            _paused = null;
        }
        logger.LogInformation("Conversions go on: there is enough free disk space again");
    }

    /// <summary>After an admin resumed the background work: wakes the worker for each job the pause held back</summary>
    private void OnPauseChanged()
    {
        if (adminPause.IsPaused)
        {
            return;
        }
        int count;
        lock (_lock)
        {
            count = _jobs.Count;
        }
        if (count > 0)
        {
            _signal.Release(count);
        }
    }

    /// <summary>Waits before the space is checked again; false when the server stops</summary>
    private async Task<bool> WaitForSpaceAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(SpaceRetryInterval, stoppingToken);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Adds a converted or failed book to the history (a failure to write it is logged, never thrown)</summary>
    private async Task RecordHistoryAsync(Job job, string? error, TimeSpan took)
    {
        try
        {
            await history.AddAsync(new ConversionHistory(0, default, job.BookId, job.BookName, job.LibraryId, job.Source, job.Reason,
                error is null ? job.Destination : ConversionDestinations.None, error is null ? job.TargetFile : null,
                job.Pages, error is null ? job.Bytes : 0, took.TotalSeconds, error), CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("The conversion of book {BookId} was not added to the history: {Reason}", job.BookId, exception.Message);
        }
    }

    private void Add(Job job)
    {
        _jobs[job.Key] = job;
        _reserved += job.Estimate;
        if (job.Kind == ConversionKinds.OnDemand)
        {
            _onDemand++;
        }
        _signal.Release();
    }

    private void Remove(Job job)
    {
        if (_jobs.Remove(job.Key))
        {
            _reserved -= job.Estimate;
            if (job.Kind == ConversionKinds.OnDemand)
            {
                _onDemand--;
            }
        }
    }

    /// <summary>Converts into the cache; false when there was nothing to do (converted meanwhile, or not pre-converted: the cache is full)</summary>
    private async Task<bool> RunCacheJobAsync(Job job, CancellationToken cancellationToken)
    {
        var book = await ResolveAsync(job.BookId, cancellationToken);
        job.Describe(book.Info);
        if (!CanConvert(book.Info) || pdfPages.HasConverted(book.Info))
        {
            return false;
        }
        var temp = caches.Converted.NewTempPath();
        try
        {
            await WriteCbzAsync(book, temp, job, cancellationToken);
            job.Bytes = new FileInfo(temp).Length;
            // Older CBZs of this book (an earlier state of its file) go
            caches.Converted.RemoveByPrefix(book.Info.Id + "-");
            var pinned = job.Kind == ConversionKinds.AheadOfTime && caches.Converted.TryCommitPinned(pdfPages.PinnedName(book.Info), temp, caches.PinnedBudget);
            if (!pinned)
            {
                if (job.Kind == ConversionKinds.AheadOfTime && job.Priority > ConversionPriority.Reading)
                {
                    // nobody waits for it: keep the cache as it is and convert on first use
                    lock (_lock)
                    {
                        _notPreConverted[book.Info.Id] = job.LibraryId;
                    }
                    logger.LogInformation("Book {BookId} not pre-converted: the conversion cache is full", book.Info.Id);
                    return false;
                }
                if (!caches.Converted.Commit(pdfPages.ConvertedName(book.Info), temp))
                {
                    throw new IOException("The CBZ is larger than the whole conversion cache (ConvertedCacheMaxBytes)");
                }
            }
            lock (_lock)
            {
                _notPreConverted.Remove(book.Info.Id);
            }
            job.Destination = pinned ? ConversionDestinations.CachePinned : ConversionDestinations.Cache;
            // The pages now come from the CBZ
            caches.Pages.RemoveByPrefix(book.Info.Id + "-");
            logger.LogInformation("Book {BookId} converted to CBZ ({Pages} pages{Pinned})", book.Info.Id, book.Info.PageCount, pinned ? ", ahead of time" : "");
            return true;
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private async Task<bool> RunLibraryJobAsync(Job job, CancellationToken cancellationToken)
    {
        var book = await ResolveAsync(job.BookId, cancellationToken);
        job.Describe(book.Info);
        var source = await libraries.GetAsync(book.Info.LibraryId, LibraryAccess.All, cancellationToken) ?? throw new IOException("The library is gone");
        if (!source.ConvertToCbz || !CanConvert(book.Info)
            || (book.Info.ContentKind == BookContentKinds.Text && !(source.ConvertTextBooks && PdfPages.IsPdf(book.Info)))
            || (IsSolidArchive(book.Info) && !source.ConvertSolidArchives))
        {
            return false;
        }
        if (!StoresCbzs(source))
        {
            // the write folder went away (or the library became read-only) after the job was queued: convert into the cache instead,
            // as after a scan
            NoteTargetProblem(source, TargetProblemText(source));
            if (options.ConvertOnScan)
            {
                Request(book.Info, ConversionPriority.AheadOfTime, ConversionKinds.AheadOfTime);
                lock (_lock)
                {
                    // the cache conversion counts for the same task in its place
                    if (_jobs.TryGetValue(CacheKey(book.Info.Id), out var cacheJob))
                    {
                        Attach(cacheJob, job.Scan);
                    }
                }
            }
            return false;
        }
        var stamp = await conversions.GetStampAsync(book.Info.Id, cancellationToken) ?? throw new IOException("The book is gone");
        var previous = await conversions.GetStoredAsync(book.Info.Id, cancellationToken);
        if (previous?.Stamp == stamp && File.Exists(previous.File))
        {
            return false;
        }
        if (await uploads.FindLiveReplacementAsync(book.Info.Id, cancellationToken) is not null)
        {
            logger.LogInformation("Book {BookId} is superseded by an upload; it is not converted", book.Info.Id);
            return false;
        }
        return await StoreCbzAsync(job, book, source, stamp, previous, async temp =>
        {
            if (pdfPages.ConvertedFile(book.Info) is { } cached)
            {
                File.Copy(cached, temp);
                comicFiles.ForgetCachedFile(cached);
            }
            else
            {
                await WriteCbzAsync(book, temp, job, cancellationToken);
            }
        }, cancellationToken);
    }

    /// <summary>Makes the smaller copy of a book; false when there is one already</summary>
    private async Task<bool> RunSmallerJobAsync(Job job, CancellationToken cancellationToken)
    {
        var book = await ResolveAsync(job.BookId, cancellationToken);
        job.Describe(book.Info);
        var library = await libraries.GetAsync(book.Info.LibraryId, LibraryAccess.All, cancellationToken) ?? throw new IOException("The library is gone");
        if (!CanMakeSmaller(book.Info) || !StoresCbzs(library))
        {
            throw new IOException("No smaller copy can be made: it needs an archive in a library with a write folder");
        }
        var stamp = await conversions.GetStampAsync(book.Info.Id, cancellationToken) ?? throw new IOException("The book is gone");
        var previous = await conversions.GetStoredAsync(book.Info.Id, cancellationToken);
        if (previous is { Smaller: true } && previous.Stamp == stamp && File.Exists(previous.File))
        {
            return false;
        }
        return await StoreCbzAsync(job, book, library, stamp, previous, async temp =>
        {
            await WriteCbzAsync(book, temp, job, cancellationToken);
            // with less resolution the pages are also lighter to show, whatever the file saves
            if (new FileInfo(temp).Length > book.Info.FileSize * (job.PageSize == SmallerPages.Same ? SmallerShare : 1))
            {
                throw new InvalidDataException("The copy would hardly be smaller than the original");
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Stores the CBZ that <paramref name="write"/> writes (into the temporary file it is given) for the book in the library's write
    /// folder and records it. False when a CBZ a library conversion made before is there already and was only recorded.
    /// </summary>
    private async Task<bool> StoreCbzAsync(Job job, ReadableBook book, Library source, string stamp, StoredConversion? previous, Func<string, Task> write,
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
        var taken = Files(await conversions.ListStoredAsync(source.Id, cancellationToken));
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
            await AddPanelsAsync(book.Info, temp, smaller, cancellationToken);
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

    /// <summary>Whether the library can store its CBZs as books: it has a write folder and is available</summary>
    private static bool StoresCbzs(Library library) => TargetProblem(library) is null;

    /// <summary>Why a library cannot store its CBZs (a <see cref="ConversionTargetCodes"/> code, and the write folder that is missing), or null</summary>
    private static (string Code, string? Folder)? TargetProblem(Library library)
    {
        if (LibraryRoots.WriteFolder(library) is not { } folder)
        {
            return (ConversionTargetCodes.ReadOnly, null);
        }
        if (library.Unavailable)
        {
            return (ConversionTargetCodes.Unavailable, null);
        }
        return Directory.Exists(folder) ? null : (ConversionTargetCodes.WriteFolderMissing, folder);
    }

    /// <summary>
    /// Why a library with <c>convertToCbz</c> stores no CBZ, and what happens instead, in words for the log; null when it has a write
    /// folder or does not convert to CBZ
    /// </summary>
    private string? TargetProblemText(Library library)
    {
        if (!library.ConvertToCbz || TargetProblem(library) is not { } problem)
        {
            return null;
        }
        var reason = problem.Code switch
        {
            ConversionTargetCodes.ReadOnly => "it is read-only and has no write folder",
            ConversionTargetCodes.Unavailable => "it is unavailable",
            _ => $"its write folder {problem.Folder} does not exist",
        };
        return $"No CBZ is stored: {reason}. Its PDFs, EPUBs and solid archives are converted into the conversion cache "
            + (options.ConvertOnScan ? "after each scan" : "when they are first read")
            + " instead. Set a write folder in the library settings.";
    }

    /// <summary>Logs a library's missing write folder once per reason, and forgets it when it is fine again</summary>
    private void NoteTargetProblem(Library library, string? problem)
    {
        lock (_lock)
        {
            if (problem is null)
            {
                if (_targetProblems.Remove(library.Id))
                {
                    logger.LogInformation("Library {Library} stores its converted CBZs as books again", library.Name);
                }
                return;
            }
            if (_targetProblems.TryGetValue(library.Id, out var logged) && logged == problem)
            {
                return;
            }
            _targetProblems[library.Id] = problem;
        }
        logger.LogWarning("Library {Library} converts to CBZ: {Problem}", library.Name, problem);
    }

    private async Task<ReadableBook> ResolveAsync(string bookId, CancellationToken cancellationToken)
    {
        var info = await books.GetFileInfoAsync(bookId, LibraryAccess.System, cancellationToken) ?? throw new IOException("The book is gone");
        var library = await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken) ?? throw new IOException("The library is gone");
        var path = LibraryRoots.ResolveBookPath(info.Url, library);
        if (path is null || !File.Exists(path))
        {
            throw new IOException("The book file is missing");
        }
        return new ReadableBook(info, path);
    }

    /// <summary>
    /// Between two pages: waits while the background work is paused (by an admin, or by the temperature guard on a hot server), so a
    /// large book does not go on for half an hour after the pause. A conversion someone asked for or reads goes on, and so does this
    /// one while such a conversion waits for its turn: books are converted one at a time, so holding it would hold that one too.
    /// </summary>
    private async Task HoldWhilePausedAsync(Job job, CancellationToken cancellationToken)
    {
        while (adminPause.IsPaused)
        {
            lock (_lock)
            {
                if (job.Priority <= ConversionPriority.Reading || _jobs.Values.Any(other => !other.Running && other.Priority <= ConversionPriority.Reading))
                {
                    return;
                }
            }
            await Task.Delay(PausePoll, cancellationToken);
        }
    }

    /// <summary>
    /// A conversion someone asked for or reads does not rest for the processor limit (<see cref="CpuLimiter"/>). Asked again for every
    /// page: opening the book while it is converted counts at once.
    /// </summary>
    private BackgroundPause.WorkScope ExemptWhenAsked(Job job) => adminPause.Track(job, exempt: job.Priority <= ConversionPriority.Reading);

    /// <summary>
    /// Writes the CBZ of a book (<see cref="WriteCbzFileAsync"/>), then lets the operating system drop the source and the new file from
    /// its cache: a conversion run over a library must not leave every file it read and wrote in it (Docker and Synology count the
    /// cache as the container's memory)
    /// </summary>
    private async Task WriteCbzAsync(ReadableBook book, string destination, Job job, CancellationToken cancellationToken)
    {
        try
        {
            await WriteCbzFileAsync(book, destination, job, cancellationToken);
        }
        finally
        {
            comicFiles.ForgetCachedFile(book.Path);
            comicFiles.ForgetCachedFile(destination);
        }
    }

    /// <summary>Writes the CBZ of a book: pages in order (stored, not deflated), then ComicInfo.xml</summary>
    private async Task WriteCbzFileAsync(ReadableBook book, string destination, Job job, CancellationToken cancellationToken)
    {
        var pages = await books.GetPageInfosAsync(book.Info.Id, LibraryAccess.System, cancellationToken) ?? throw new IOException("The book is gone");
        job.PagesTotal = pages.Count;
        if (IsSequential(book.Info) || job.Kind == ConversionKinds.Smaller)
        {
            await WriteSolidCbzAsync(book, pages, destination, job, cancellationToken);
            return;
        }
        var isPdf = PdfPages.IsPdf(book.Info);
        PdfDocumentInfo? pdfInfo = null;
        if (isPdf)
        {
            try
            {
                pdfInfo = await pdf.InspectAsync(book.Path, PdfPriority.Bulk, cancellationToken);
            }
            catch (PdfException exception)
            {
                logger.LogDebug("No PDF information for book {BookId}: {Reason}", book.Info.Id, exception.Message);
            }
        }
        await using var file = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous);
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
        {
            IComicArchive? epub = isPdf ? null : comicFiles.Open(book.Path, null, BookFormat.Epub);
            try
            {
                foreach (var page in pages)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await HoldWhilePausedAsync(job, cancellationToken);
                    using var asked = ExemptWhenAsked(job);
                    if (isPdf)
                    {
                        // encoded straight into the entry: no page is held in memory
                        await using var entry = await zip.CreateEntry(PdfPages.PdfEntryName(page.Number), CompressionLevel.NoCompression).OpenAsync(cancellationToken);
                        await pdfPages.WriteForConversionAsync(book, page.Number, entry, cancellationToken, job.RaisedLimits ? PdfLimits.Raised : PdfLimits.Normal);
                    }
                    else
                    {
                        var source = PageEntryFinder.Find(epub!, page, pages.Count) ?? throw new IOException("A page of the EPUB is missing");
                        await using var input = epub!.OpenEntry(source);
                        await using var entry = await zip.CreateEntry(PageEntryName(page.Number, page.MediaType), CompressionLevel.NoCompression).OpenAsync(cancellationToken);
                        await input.CopyToAsync(entry, cancellationToken);
                    }
                    job.SetPagesDone(page.Number);
                }
            }
            finally
            {
                epub?.Dispose();
            }
            var comicInfo = await BuildComicInfoAsync(book.Info, pages, pdfInfo, cancellationToken);
            await using var xml = await zip.CreateEntry("ComicInfo.xml", CompressionLevel.Optimal).OpenAsync(cancellationToken);
            await xml.WriteAsync(comicFiles.WriteComicInfo(comicInfo), cancellationToken);
        }
        await file.FlushAsync(cancellationToken);
        file.Flush(flushToDisk: true);
    }

    /// <summary>
    /// The CBZ of a solid archive: one sequential pass over it (<see cref="IComicFiles.Repack"/>), the page images copied byte for byte as
    /// <c>0001.jpg</c> … in page order (stored, not deflated), the archive's own ComicInfo.xml unchanged (or one made from the book's
    /// metadata when it has none) and its other small metadata files. Bounded like the analysis (<see cref="ArchiveLimits"/>) and in
    /// total by 20 times the file size plus 64 MiB, the bound uploads use. A smaller copy is written the same way, but for its
    /// pages, which are written again (<see cref="IImageProcessor.WriteSmaller"/>).
    /// </summary>
    private async Task WriteSolidCbzAsync(ReadableBook book, IReadOnlyList<BookPageInfo> pages, string destination, Job job, CancellationToken cancellationToken)
    {
        var smaller = job.Kind == ConversionKinds.Smaller;
        var comicInfo = await BuildComicInfoAsync(book.Info, pages, null, cancellationToken);
        if (smaller)
        {
            comicInfo.Notes = "Made smaller by StripWolf Server";
        }
        var format = BookFormats.FromMediaType(book.Info.MediaType);
        var repackOptions = new RepackOptions
        {
            MaxTotalBytes = (book.Info.FileSize * 20) + (64L * 1024 * 1024),
            SpillDirectory = paths.ConversionTempPath,
            FallbackComicInfo = comicFiles.WriteComicInfo(comicInfo),
        };
        using var asked = ExemptWhenAsked(job);
        await background.Run(() =>
        {
            using var archive = comicFiles.Open(book.Path, null, format);
            if (smaller)
            {
                var size = SmallerPagesMayShrink(archive) ? job.PageSize : SmallerPages.Same;
                repackOptions = repackOptions with { WritePage = (page, image, target) => WriteSmallerPage(page, image, target, size) };
            }
            if (!archive.IsSolid && !smaller)
            {
                logger.LogInformation("Book {BookId} is no longer a solid archive; it is converted anyway", book.Info.Id);
            }
            var repackPages = PageEntryFinder.Name(archive, pages, pages.Count)
                .ConvertAll(page => new RepackPage(page.FileName, PageEntryName(page.Number, page.MediaType)));
            using var file = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024);
            var result = comicFiles.Repack(archive, repackPages, file, repackOptions, job.SetPagesDone, cancellationToken);
            file.Flush(flushToDisk: true);
            logger.LogDebug("Book {BookId}: {Pages} pages repacked ({Spilled} out of order), metadata files {Files}", book.Info.Id, result.Pages, result.SpilledPages,
                string.Join(", ", result.MetadataFiles));
        }, cancellationToken);
    }

    /// <summary>
    /// The panel frames of an ACBF document are in pixels of the pages: those keep their size, so the frames keep their place
    /// </summary>
    internal static bool SmallerPagesMayShrink(IComicArchive archive) => !archive.Entries.Any(entry => AcbfParser.IsAcbfFileName(entry.Name));

    /// <summary>Writes a page of a smaller copy and returns its entry name, which has the ending of the format it has now</summary>
    private string WriteSmallerPage(RepackPage page, Stream image, Stream target, SmallerPages size) =>
        images.WriteSmaller(image, target, size) is { } written ? Path.GetFileNameWithoutExtension(page.TargetName) + Extension(written.MediaType) : page.TargetName;

    /// <summary>
    /// True when a file that is no book yet (a file of an import folder) is converted to CBZ before it is placed, as the library's
    /// conversions would convert it as a book: a PDF, a comic EPUB, a solid RAR or 7z (when the library converts those) and a standalone
    /// ACBF, in a library that converts to CBZ
    /// </summary>
    public static bool ConvertsBeforePlacing(Library library, BookFormat format, BookAnalysis analysis) =>
        library.ConvertToCbz && analysis.Pages.Count > 0 && format switch
        {
            BookFormat.Pdf => analysis.ContentKind == BookContentKind.Comic || (analysis.ContentKind == BookContentKind.Text && library.ConvertTextBooks),
            BookFormat.Epub => analysis.ContentKind == BookContentKind.Comic,
            BookFormat.Cbr or BookFormat.Cb7 => analysis.IsSolid && library.ConvertSolidArchives,
            BookFormat.Acbf => true,
            _ => false,
        };

    /// <summary>
    /// Converts a file that is no book (yet: a file of an import folder, docs/imports.md) into a CBZ at <paramref name="destination"/>,
    /// the way a book is converted: PDF pages rendered as JPEG, EPUB and archive pages copied byte for byte as <c>0001.jpg</c> … in
    /// page order (stored, not deflated), then <paramref name="comicInfo"/> as ComicInfo.xml (a solid archive's or ACBF's own
    /// ComicInfo.xml is kept, <paramref name="comicInfo"/> only when it has none). Written straight to the file, nothing buffered.
    /// </summary>
    public async Task ConvertFileAsync(string source, BookFormat format, BookAnalysis analysis, ComicInfo comicInfo, string destination,
        CancellationToken cancellationToken)
    {
        var size = new FileInfo(source).Length;
        if (format is BookFormat.Cbr or BookFormat.Cb7 or BookFormat.Acbf)
        {
            var repackPages = analysis.Pages.Select(page => new RepackPage(page.FileName, PageEntryName(page.Number, page.MediaType))).ToList();
            var repackOptions = new RepackOptions
            {
                MaxTotalBytes = (size * 20) + (64L * 1024 * 1024),
                SpillDirectory = paths.ConversionTempPath,
                FallbackComicInfo = comicFiles.WriteComicInfo(comicInfo),
            };
            Directory.CreateDirectory(paths.ConversionTempPath);
            await background.Run(() =>
            {
                using var archive = comicFiles.Open(source, null, format);
                using var file = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024);
                comicFiles.Repack(archive, repackPages, file, repackOptions, null, cancellationToken);
                file.Flush(flushToDisk: true);
            }, cancellationToken);
            return;
        }
        if (format is not (BookFormat.Pdf or BookFormat.Epub))
        {
            throw new ArgumentException($"A {format} file is not converted", nameof(format));
        }
        await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous);
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var epub = format == BookFormat.Epub ? comicFiles.Open(source, null, BookFormat.Epub) : null;
            foreach (var page in analysis.Pages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (epub is null)
                {
                    await using var entry = await zip.CreateEntry(PdfPages.PdfEntryName(page.Number), CompressionLevel.NoCompression).OpenAsync(cancellationToken);
                    await pdfPages.WriteFileForConversionAsync(source, page.Number, entry, cancellationToken);
                }
                else
                {
                    var found = epub.FindEntry(page.FileName) ?? throw new IOException("A page of the EPUB is missing");
                    await using var input = epub.OpenEntry(found);
                    await using var entry = await zip.CreateEntry(PageEntryName(page.Number, page.MediaType), CompressionLevel.NoCompression).OpenAsync(cancellationToken);
                    await input.CopyToAsync(entry, cancellationToken);
                }
            }
            comicInfo.PageCount ??= analysis.Pages.Count;
            await using var xml = await zip.CreateEntry("ComicInfo.xml", CompressionLevel.Optimal).OpenAsync(cancellationToken);
            await xml.WriteAsync(comicFiles.WriteComicInfo(comicInfo), cancellationToken);
        }
        await output.FlushAsync(cancellationToken);
        output.Flush(flushToDisk: true);
    }

    /// <summary>Deletes what a conversion stopped by a crash left in the conversion temp folder (no job runs yet)</summary>
    private void SweepTempFolder()
    {
        try
        {
            foreach (var entry in new DirectoryInfo(paths.ConversionTempPath).EnumerateFileSystemInfos())
            {
                if (entry is DirectoryInfo folder)
                {
                    folder.Delete(recursive: true);
                }
                else
                {
                    entry.Delete();
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("The conversion temp folder could not be cleaned: {Reason}", exception.Message);
        }
    }

    /// <summary>ComicInfo of the CBZ: the book's (and its series') metadata as stored, page types and bookmarks (for PDFs: the outline)</summary>
    private async Task<ComicInfo> BuildComicInfoAsync(BookFileInfo info, IReadOnlyList<BookPageInfo> pages, PdfDocumentInfo? pdfInfo, CancellationToken cancellationToken)
    {
        var book = await books.GetAsync(info.Id, "", LibraryAccess.System, cancellationToken);
        var seriesDto = await series.GetAsync(info.SeriesId, "", LibraryAccess.System, cancellationToken);
        var metadata = book?.Metadata;
        string? Authors(string role)
        {
            var names = metadata?.Authors.Where(author => author.Role == role).Select(author => author.Name).ToList();
            return names is { Count: > 0 } ? string.Join(", ", names) : null;
        }
        // the title the scanner took from the file name (before names were parsed: the name itself) gives way to the PDF's own
        var library = await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken);
        var titleIsFileName = metadata is null || metadata.Title.Length == 0 || metadata.Title == info.Name
            || metadata.Title == BookNameParser.Parse(info.Name, NamingRules.For(library?.NamingLanguages)).DisplayTitle;
        var comicInfo = new ComicInfo
        {
            Title = titleIsFileName && pdfInfo?.Metadata.Title is { } pdfTitle ? pdfTitle : metadata?.Title,
            Series = seriesDto?.Metadata.Title,
            Number = metadata?.Number is { Length: > 0 } number ? number : null,
            Summary = metadata?.Summary is { Length: > 0 } summary ? summary : pdfInfo?.Metadata.Subject,
            Year = metadata?.ReleaseDate?.Year,
            Month = metadata?.ReleaseDate?.Month,
            Day = metadata?.ReleaseDate?.Day,
            Writer = Authors("writer") ?? (metadata is null || metadata.Authors.Count == 0 ? pdfInfo?.Metadata.Author : null),
            Penciller = Authors("penciller"),
            Inker = Authors("inker"),
            Colorist = Authors("colorist"),
            Letterer = Authors("letterer"),
            CoverArtist = Authors("cover"),
            Editor = Authors("editor"),
            Translator = Authors("translator"),
            Publisher = (metadata is null ? seriesDto?.Metadata.Publisher : BookPublisher.Of(metadata, seriesDto?.Metadata).Publisher) is { Length: > 0 } publisher ? publisher : null,
            Genre = seriesDto?.Metadata.Genres is { Count: > 0 } genres ? string.Join(", ", genres) : null,
            Tags = metadata?.Tags is { Count: > 0 } tags ? string.Join(", ", tags) : pdfInfo?.Metadata.Keywords,
            Web = metadata?.Links is { Count: > 0 } links ? string.Join(' ', links.Select(link => link.Url)) : null,
            PageCount = pages.Count,
            LanguageISO = seriesDto?.Metadata.Language is { Length: > 0 } language ? language : null,
            Manga = seriesDto?.Metadata.ReadingDirection == "RIGHT_TO_LEFT" ? Manga.YesAndRightToLeft : null,
            GTIN = metadata?.Isbn is { Length: > 0 } isbn ? isbn : null,
            Notes = "Converted by StripWolf Server from " + SourceOf(info) switch
            {
                ConversionSources.Pdf => "PDF",
                ConversionSources.SolidRar => "a solid RAR archive",
                ConversionSources.Solid7z => "a solid 7z archive",
                _ => "EPUB",
            },
        };
        var isPdf = PdfPages.IsPdf(info);
        var cover = BookPageInfo.CoverPageOf(pages);
        foreach (var page in pages)
        {
            if (page.PageType is not null || page.DoublePage || page.Bookmark is not null || page.Number == cover)
            {
                comicInfo.Pages.Add(new ComicInfoPage
                {
                    Image = page.Number - 1,
                    Type = page.PageType ?? (page.Number == cover ? "FrontCover" : null),
                    DoublePage = page.DoublePage,
                    Bookmark = page.Bookmark,
                    // a PDF page's size is the scaled page box, not always the size of the image in the CBZ (a passed-through JPEG)
                    ImageWidth = isPdf ? null : page.Width,
                    ImageHeight = isPdf ? null : page.Height,
                });
            }
        }
        return comicInfo;
    }

    private static string Extension(string mediaType) => mediaType switch
    {
        "image/png" => ".png",
        "image/gif" => ".gif",
        "image/webp" => ".webp",
        "image/avif" => ".avif",
        "image/bmp" => ".bmp",
        "image/tiff" => ".tif",
        "image/jxl" => ".jxl",
        "image/heif" or "image/heic" => ".heic",
        _ => ".jpg",
    };

    private static string CacheKey(string bookId) => "cache:" + bookId;

    private static string LibraryKey(string bookId) => "library:" + bookId;

    private static string SmallerKey(string bookId) => "smaller:" + bookId;

    private void PruneFailures()
    {
        while (_failureLog.Count > FailureLogMax)
        {
            _failureLog.Remove(_failureLog.Values.MinBy(failure => failure.Time)!.BookId);
        }
        if (_failures.Count < 1000)
        {
            return;
        }
        foreach (var key in _failures.Where(pair => DateTime.UtcNow - pair.Value.Time > FailureMemory).Select(pair => pair.Key).ToList())
        {
            _failures.Remove(key);
        }
    }
}
