namespace StripWolf.Server.Application.Scanning;

/// <summary>A background task; tasks with the same <see cref="Key"/> are not queued twice</summary>
public abstract record ServerTask
{
    public abstract string Key { get; }

    /// <summary>Runs after every normal task (file hashing)</summary>
    public virtual bool LowPriority => false;

    /// <summary>Runs only when no normal or low-priority task waits (reading barcodes); such a task gives way when one is queued</summary>
    public virtual bool Lowest => false;

    /// <summary>
    /// Network only (the ISBN and UPC catalogue lookup): runs on the worker's own network lane, beside whatever task runs on the main
    /// lane, so the barcode and OCR searches never stop for it and the lookup never waits for hours of searches or scans; it stops
    /// only for an admin's pause (see <see cref="TaskWorker"/>)
    /// </summary>
    public virtual bool NetworkOnly => false;

    /// <summary>
    /// The order within the lowest tier (<see cref="Lowest"/>), smaller first: the barcode search of every library, then
    /// the repeated pages and the ACBF panels (they show no progress, and tasks of one order do not take turns: a barcode search
    /// that gave way to a lookup or to the conversions would otherwise wait behind them for hours), then the OCR (17 times slower
    /// per book than a barcode and finds fewer ISBNs, so it reads only what all barcode searches left).
    /// A lowest task gives way to one of a smaller order (<see cref="TaskQueue.HasWaitingAhead"/>).
    /// </summary>
    public virtual int LowestOrder => 1;

    /// <summary>
    /// What a person asked for on one library, series or comic (emptying the trash, analyzing a comic or a series, refreshing its
    /// metadata, writing a series' details into its files, reading a comic's imprint pages again): it must not wait for the background
    /// work, so it runs at once on its own lane, beside whatever task runs, even while the background work is paused (a pause holds the
    /// server's own work, not what a person asks for now; see <see cref="TaskWorker"/>); it waits only for a task that holds the same
    /// <see cref="ExclusiveLibrary"/> (a scan of its library)
    /// </summary>
    public virtual bool Immediate => false;

    /// <summary>
    /// The library whose files and books the task changes in ways an <see cref="Immediate"/> task must not overlap (a scan and the
    /// emptying of its trash); null for any other task
    /// </summary>
    public virtual string? ExclusiveLibrary => null;

    /// <summary>
    /// The library the task works on, whose <see cref="Library.BackgroundPriority"/> orders it against the tasks of other libraries in
    /// its tier (see <see cref="TaskQueue"/>); null for a task of the whole server
    /// </summary>
    public virtual string? OfLibrary => null;
}

/// <summary>Scan a library folder (deep: re-analyze every book)</summary>
public sealed record ScanLibraryTask(string LibraryId, bool Deep = false) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string? ExclusiveLibrary => LibraryId;

    public override string Key => "scan:" + LibraryId + (Deep ? ":deep" : "");
}

/// <summary>
/// Scan what the file watcher saw change in a library (<see cref="LibraryWatcher.TakeBatch"/>, taken when the task runs, so changes
/// that settle while it waits join it)
/// </summary>
public sealed record ScanChangesTask(string LibraryId) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string? ExclusiveLibrary => LibraryId;

    public override string Key => "changes:" + LibraryId;
}

/// <summary>Re-analyze every book of a library</summary>
public sealed record AnalyzeLibraryTask(string LibraryId) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => "analyze:" + LibraryId;
}

/// <summary>
/// Analyze the books of a library that are still UNKNOWN or OUTDATED, without a walk: the books that uploads and imports stored (one
/// task for all of them), and at startup, for libraries that are not scanned then, what a scan interrupted by a restart left
/// </summary>
public sealed record AnalyzePendingTask(string LibraryId) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => "analyze-pending:" + LibraryId;
}

/// <summary>Re-read ComicInfo.xml of every book and series of a library</summary>
public sealed record RefreshMetadataTask(string LibraryId) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => "metadata:" + LibraryId;
}

/// <summary>
/// Re-analyze the books of one series, or one book (<see cref="BookId"/> set); <see cref="Asked"/>: a person asked for it, so it runs
/// at once (<see cref="ServerTask.Immediate"/>), not after the background work
/// </summary>
public sealed record AnalyzeSeriesTask(string LibraryId, string SeriesId, string? BookId = null, bool Asked = false) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override bool Immediate => Asked;

    public override string? ExclusiveLibrary => Asked ? LibraryId : null;

    public override string Key => BookId is null ? "analyze-series:" + SeriesId : BookKey(BookId);

    /// <summary>The key of the task that analyzes one book</summary>
    public static string BookKey(string bookId) => "analyze-book:" + bookId;
}

/// <summary>
/// Read the files of a library again that an admin asked for as a whole list ("Check all again" of the ignored files): one task for all
/// of them, which takes them from <see cref="FileRechecks"/> and shows how many are left. Background work, unlike "Check again" of one
/// file (<see cref="AnalyzeSeriesTask"/> with <see cref="AnalyzeSeriesTask.Asked"/>), which runs beside it.
/// </summary>
public sealed record CheckFilesAgainTask(string LibraryId) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => "check-again:" + LibraryId;
}

/// <summary>
/// Re-read ComicInfo.xml of the books of one series, or of one book (<see cref="BookId"/> set); <see cref="Asked"/>: a person asked
/// for it, so it runs at once (<see cref="ServerTask.Immediate"/>)
/// </summary>
public sealed record RefreshSeriesMetadataTask(string LibraryId, string SeriesId, string? BookId = null, bool Asked = false) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override bool Immediate => Asked;

    public override string? ExclusiveLibrary => Asked ? LibraryId : null;

    public override string Key => BookId is null ? "metadata-series:" + SeriesId : "metadata-book:" + BookId;
}

/// <summary>Hard-delete the soft-deleted series and books of a library</summary>
public sealed record EmptyTrashTask(string LibraryId) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => "trash:" + LibraryId;

    public override bool Immediate => true;

    public override string? ExclusiveLibrary => LibraryId;
}

/// <summary>Hash the files of a library that have no hash yet</summary>
public sealed record HashLibraryTask(string LibraryId) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => "hash:" + LibraryId;

    public override bool LowPriority => true;
}

/// <summary>Queue the conversions to CBZ of a library with convertToCbz (the conversions themselves run on the conversion worker)</summary>
public sealed record ConvertLibraryTask(string LibraryId) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => "convert:" + LibraryId;

    public override bool LowPriority => true;
}

/// <summary>
/// Let the books of a library take over the results of uploaded identification files for their file hash (see
/// <see cref="Identification.KnownIdentificationService"/>): database work only, ahead of the barcode search and the OCR
/// </summary>
public sealed record ApplyIdentificationFileTask(string LibraryId) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => "identification-file:" + LibraryId;

    public override bool LowPriority => true;
}

/// <summary>
/// Search the covers and indicia pages of the books of a library that have no ISBN for a barcode (library option importBarcodeIsbn),
/// after its scan and conversions (see <see cref="Barcodes.BarcodeService"/>)
/// </summary>
public sealed record ReadBarcodesTask(string LibraryId) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => "barcodes:" + LibraryId;

    public override bool Lowest => true;

    public override int LowestOrder => 1;
}

/// <summary>
/// Find the repeated pages of a library (library option hashPages): read the page checksums its archives declare where they are
/// missing and hash the pages whose checksum repeats in other books (see <see cref="PageHashes.PageHashService"/>)
/// </summary>
public sealed record HashPagesTask(string LibraryId) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => "page-hashes:" + LibraryId;

    public override bool Lowest => true;

    public override int LowestOrder => 2;
}

/// <summary>
/// Read the ACBF panels of the books of a library analyzed before panels were kept (the entry list and the .acbf only; see
/// <see cref="Panels.PanelService"/>); nothing to do once every book was read
/// </summary>
public sealed record ReadPanelsTask(string LibraryId) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => "panels:" + LibraryId;

    public override bool Lowest => true;

    public override int LowestOrder => 2;
}

/// <summary>
/// Read the ISBN on the imprint page of the books of a library that still have none after the barcode search, by OCR (library
/// option importOcrIsbn), after its scan, conversions and barcodes (see <see cref="Ocr.OcrService"/>)
/// </summary>
public sealed record ReadIsbnTextTask(string LibraryId) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => "ocr:" + LibraryId;

    public override bool Lowest => true;

    public override int LowestOrder => 3;
}

/// <summary>
/// Fill empty metadata of the books of a library from online catalogues by their ISBN or issue UPC (library option
/// lookupIsbnMetadata), on the worker's network lane beside the scans and searches (see <see cref="IsbnLookup.IsbnLookupService"/>)
/// </summary>
public sealed record LookupIsbnTask(string LibraryId) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => "isbn-lookup:" + LibraryId;

    public override bool NetworkOnly => true;
}

/// <summary>
/// Search the catalogues by title for the books of a library still without an ISBN or UPC after the barcode and OCR searches (library
/// option matchIsbnByTitle), on the worker's network lane (see <see cref="IsbnLookup.TitleMatchService"/>). A run searches each
/// catalogue at most once and plans the next run for when the catalogue may be asked again, so the lane is never held for long.
/// </summary>
public sealed record MatchIsbnByTitleTask(string LibraryId) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => "title-match:" + LibraryId;

    public override bool NetworkOnly => true;
}

/// <summary>
/// Fill in the details of the issues that books of matched series were matched to, and line up the new books of those series with
/// their volume (docs/isbn-lookup.md, "Find in catalogue", see <see cref="IsbnLookup.SeriesMatchService"/>): for one series at once on
/// the quick lane (<see cref="SeriesId"/> set: an admin applied a match), else for the library on the network lane beside the scans
/// </summary>
public sealed record FillMatchedIssuesTask(string LibraryId, string? SeriesId = null) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => SeriesId is null ? "catalogue-match:" + LibraryId : "catalogue-match-series:" + SeriesId;

    public override bool NetworkOnly => SeriesId is null;

    /// <summary>A person's series runs at once</summary>
    public override bool Immediate => SeriesId is not null;
}

/// <summary>
/// Find the issue lists of a library's numbered series in the Grand Comics Database by their names (docs/missing-books.md, "Issue
/// lists found by themselves", see <see cref="IsbnLookup.VolumeSearchService"/>), on the network lane. A run searches a few series and
/// plans the next run, so the lane is never held for long and the catalogue's daily limit is left to people too.
/// </summary>
public sealed record FindIssueListsTask(string LibraryId) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => "issue-lists:" + LibraryId;

    public override bool NetworkOnly => true;
}

/// <summary>
/// Look up on the remote servers which of them have the missing books of a library's series (docs/missing-books.md, see
/// <see cref="MissingBooks.MissingBooksService"/>): on the network lane beside the scans, or for one series at once on the quick lane
/// (<see cref="SeriesId"/> set: an admin pressed "Check now")
/// </summary>
public sealed record FindMissingBooksTask(string LibraryId, string? SeriesId = null) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => SeriesId is null ? "missing-books:" + LibraryId : "missing-books-series:" + SeriesId;

    public override bool NetworkOnly => SeriesId is null;

    /// <summary>A person's series runs at once</summary>
    public override bool Immediate => SeriesId is not null;
}

/// <summary>
/// Write the details of the books into their files (docs/comicinfo.md, "Writing details into the files"): every book of one series
/// (<see cref="SeriesId"/> set, a person asked for it), else the books of the library whose details changed since their file was last
/// compared with them (the library option <see cref="Library.WriteDetailsToFiles"/>, after the other work)
/// </summary>
public sealed record WriteDetailsTask(string LibraryId, string? SeriesId = null) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => SeriesId is null ? "write-details:" + LibraryId : "write-details-series:" + SeriesId;

    public override bool LowPriority => SeriesId is null;

    /// <summary>A person's series runs at once</summary>
    public override bool Immediate => SeriesId is not null;

    public override string? ExclusiveLibrary => SeriesId is null ? null : LibraryId;
}

/// <summary>
/// Read the imprint pages of one comic again, because a person asked for it (docs/ocr.md, "A book's search"): at once
/// (<see cref="ServerTask.Immediate"/>), not after the library's whole OCR search, which waits for every other task
/// </summary>
public sealed record ReadBookIsbnTextTask(string LibraryId, string BookId) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => BookKey(BookId);

    public override bool Immediate => true;

    /// <summary>The key of the task of a book</summary>
    public static string BookKey(string bookId) => "ocr-book:" + bookId;
}

/// <summary>
/// Make the covers of a library's wrap-around scans again from their front cover (docs/architecture.md, "Covers"), after the scans
/// (see <see cref="Covers.CoverService"/>); nothing to do once every such cover was looked at. <see cref="AfterBookId"/>: where a run that
/// gave way stopped (the books up to it were looked at), so it goes on there instead of asking for the first ones again.
/// </summary>
public sealed record CropWideCoversTask(string LibraryId, string? AfterBookId = null) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => "crop-covers:" + LibraryId;

    public override bool LowPriority => true;
}

/// <summary>
/// Make the covers of a library again whose book has another cover page than the one they were made from: a scanner's page in front of
/// the cover was marked as a repeated page to skip, or no longer is (docs/architecture.md, "Covers"; see
/// <see cref="Covers.CoverService.RemakeOutdatedCoversAsync"/>). <see cref="Asked"/>: an admin decided on a page just now, so it runs at
/// once (<see cref="ServerTask.Immediate"/>); else after the scans, giving way as <see cref="CropWideCoversTask"/> does.
/// </summary>
public sealed record RemakeCoversTask(string LibraryId, string? AfterBookId = null, bool Asked = false) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => "remake-covers:" + LibraryId + (Asked ? ":asked" : "");

    public override bool LowPriority => !Asked;

    public override bool Immediate => Asked;
}

/// <summary>
/// Make the covers of books a person selected again from the automatic choice (docs/architecture.md, "Covers"; <c>POST covers/automatic</c>):
/// at once (<see cref="ServerTask.Immediate"/>), one task per library and request. Not kept over a restart: the person sees the covers
/// unchanged and asks again.
/// </summary>
public sealed record AutomaticCoversTask(string LibraryId, IReadOnlyList<string> BookIds, Guid Request) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => "auto-covers:" + LibraryId + ":" + Request.ToString("N");

    public override bool Immediate => true;
}

/// <summary>
/// Look for the work the libraries have left (a stop interrupted it, or it was never done) and queue only the passes that have some
/// (<see cref="UnfinishedWork"/>): one task at the start instead of a pass of every kind for every library that would only end at once
/// </summary>
public sealed record FindUnfinishedWorkTask : ServerTask
{
    public override string Key => "unfinished-work";
}

/// <summary>
/// The database cleanup (<see cref="DatabaseCleanup"/>): once a day by itself as a low-priority task, or at once on the quick lane when
/// an admin asks for it (<paramref name="Manual"/>, "Clean up now"); one key for both, so asking while the daily run waits moves it to
/// the quick lane as the manual run and asking twice queues it once
/// </summary>
public sealed record MaintenanceTask(bool Manual = false) : ServerTask
{
    public override string Key => "maintenance";

    public override bool LowPriority => !Manual;

    public override bool Immediate => Manual;
}

/// <summary>
/// The bounded, de-duplicating queue of the background worker's main lane: normal tasks first, then low-priority ones, then the lowest
/// (<see cref="ServerTask.Lowest"/>: they check <see cref="HasWaitingAbove"/> between steps and give way). Within a tier the tasks of
/// a library with a higher <see cref="Library.BackgroundPriority"/> (<paramref name="priorities"/>) go first, else the order they were
/// queued in; in the lowest tier the library's priority decides before the <see cref="ServerTask.LowestOrder"/> (a high library's OCR goes before a low library's barcode search). The
/// order is decided when a task is taken, so a changed priority counts for the tasks already queued.
/// <see cref="ServerTask.Immediate"/> tasks wait in a queue of their own for the worker's second lane, <see cref="ServerTask.NetworkOnly"/>
/// tasks (the catalogue lookups, by library priority) in one for its network lane. <see cref="WaitForIdleAsync"/> completes when nothing is queued or running (used by tests and the shutdown log). While an admin
/// paused the background work (<paramref name="pause"/>) the lowest tasks give way too, and the worker takes nothing.
/// </summary>
public sealed class TaskQueue(ILogger<TaskQueue> logger, BackgroundPause? pause = null, LibraryPriorities? priorities = null)
{
    /// <summary>More queued tasks are refused (they are cheap to request again)</summary>
    public const int Capacity = 1000;

    private readonly object _lock = new();
    private readonly LinkedList<ServerTask> _normal = new();
    private readonly LinkedList<ServerTask> _low = new();
    private readonly LinkedList<ServerTask> _lowest = new();
    private readonly LinkedList<ServerTask> _immediate = new();
    private readonly LinkedList<ServerTask> _network = new();
    private readonly HashSet<string> _queuedKeys = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _available = new(0);
    private readonly SemaphoreSlim _immediateAvailable = new(0);
    private readonly SemaphoreSlim _networkAvailable = new(0);
    private readonly List<ServerTask> _runningTasks = [];
    private int _running;
    private TaskCompletionSource _idle = CompletedSource();

    /// <summary>Queued plus running tasks</summary>
    public int Pending
    {
        get
        {
            lock (_lock)
            {
                return _normal.Count + _low.Count + _lowest.Count + _immediate.Count + _network.Count + _running;
            }
        }
    }

    /// <summary>An admin paused the background work (a running lookup on the network lane then stops and queues itself again)</summary>
    public bool IsPaused => pause?.IsPaused == true;

    /// <summary>
    /// A normal or low-priority task waits, or the background work is paused (a task of the lowest priority then stops and queues
    /// itself again)
    /// </summary>
    public bool HasWaitingAbove
    {
        get
        {
            if (pause?.IsPaused == true)
            {
                return true;
            }
            lock (_lock)
            {
                return _normal.Count + _low.Count > 0;
            }
        }
    }

    /// <summary>
    /// A task that changes what the catalogue knows about the files is queued or running: a scan, analysis, file hashing, conversion,
    /// metadata refresh, or a barcode or OCR search for ISBNs. A remote sync waits for these, so it compares with a catalogue that has
    /// every file, its hash and its ISBN. The ISBN catalogue lookup is not counted: it finds no ISBNs, only data for known ones, and
    /// waits for a catalogue's quota to come back; nor is the title search, which runs for days at one search a minute and finds only
    /// guesses (<see cref="MatchIsbnByTitleTask"/>)
    /// </summary>
    public bool HasFileWork
    {
        get
        {
            lock (_lock)
            {
                return _normal.Count + _low.Count + _immediate.Count > 0 || _lowest.Any(FindsFileFacts) || _runningTasks.Any(FindsFileFacts);
            }
        }
    }

    /// <summary>
    /// Work on the main lane that goes before the searches for codes is queued or running: a scan, analysis, hashing. The helpers get no
    /// books meanwhile (docs/helpers.md), as the server's own searches wait too: both would read from the same disks.
    /// </summary>
    public bool HasWorkBeforeSearches
    {
        get
        {
            lock (_lock)
            {
                return _normal.Count + _low.Count > 0 || _runningTasks.Any(task => task is { Lowest: false, NetworkOnly: false, Immediate: false });
            }
        }
    }

    private static bool FindsFileFacts(ServerTask task) => task is not (LookupIsbnTask or MatchIsbnByTitleTask or FillMatchedIssuesTask or FindIssueListsTask or FindMissingBooksTask);

    /// <summary>
    /// For a task that gives way between steps (the crop of wide covers; the barcode, OCR, repeated pages and panel searches): the
    /// background work is paused, or a waiting task goes before <paramref name="running"/>: one of a higher tier (a normal task for
    /// a low-priority one; a normal or low-priority task for a lowest one), or one of the same tier that ranks before it (a library with
    /// a higher priority, and in the lowest tier also a smaller <see cref="ServerTask.LowestOrder"/>, see <see cref="LowestRank"/>).
    /// A task of another library with the same priority is not ahead: a library's work is finished before the next one's starts,
    /// the libraries do not take turns. <paramref name="running"/> may name no library (a service passes one task for every library):
    /// the running task of its type then stands for it.
    /// </summary>
    public bool HasWaitingAhead(ServerTask running)
    {
        if (pause?.IsPaused == true)
        {
            return true;
        }
        lock (_lock)
        {
            if (string.IsNullOrEmpty(running.OfLibrary) && _runningTasks.Find(task => task.GetType() == running.GetType()) is { } actual)
            {
                running = actual;
            }
            if (running.Lowest)
            {
                if (_normal.Count + _low.Count > 0)
                {
                    return true;
                }
                var rank = LowestRank(running);
                return _lowest.Any(task => LowestRank(task).CompareTo(rank) < 0);
            }
            var priority = PriorityOf(running);
            if (running.LowPriority)
            {
                return _normal.Count > 0 || _low.Any(task => PriorityOf(task) > priority);
            }
            return _normal.Any(task => PriorityOf(task) > priority);
        }
    }

    /// <summary>
    /// Queues <paramref name="task"/> again after it gave way (<see cref="HasWaitingAhead"/>, or the admin's pause): ahead of the
    /// waiting tasks of its tier and rank, so it goes on as soon as what it gave way to is done, before a library of the same
    /// priority starts. False when the same task is already queued or the queue is full (like <see cref="Enqueue(ServerTask)"/>).
    /// </summary>
    public bool GiveWay(ServerTask task) => Enqueue(task, resume: true);

    /// <summary>The order of the lowest tasks, smaller first: by library priority (higher first), then by <see cref="ServerTask.LowestOrder"/></summary>
    private (int Priority, int Order) LowestRank(ServerTask task) => (-PriorityOf(task), task.LowestOrder);

    private int PriorityOf(ServerTask task) => priorities?.Of(task.OfLibrary) ?? LibraryPriority.Normal;

    /// <summary>Takes the task of <paramref name="list"/> that goes first (the first of the highest priority, see <see cref="TaskQueue"/>)</summary>
    private ServerTask TakeFirst(LinkedList<ServerTask> list, bool lowest)
    {
        var best = list.First!;
        if (priorities is not null)
        {
            for (var node = best.Next; node is not null; node = node.Next)
            {
                var better = lowest ? LowestRank(node.Value).CompareTo(LowestRank(best.Value)) < 0 : PriorityOf(node.Value) > PriorityOf(best.Value);
                if (better)
                {
                    best = node;
                }
            }
        }
        list.Remove(best);
        return best.Value;
    }

    /// <summary>
    /// Raised after a task was queued, taken or finished (outside the lock); handlers must return at once (the event hub only sets a
    /// flag)
    /// </summary>
    public event Action? Changed;

    /// <summary>
    /// The running tasks, then the queued ones in the order they would run on their lane (the order of <see cref="TakeFirst"/>): what
    /// <see cref="CountByType"/> counts, for the admin's list of what the server is busy with
    /// </summary>
    public IReadOnlyList<BackgroundTaskInfo> Describe()
    {
        lock (_lock)
        {
            var list = new List<BackgroundTaskInfo>(_running + _immediate.Count + _normal.Count + _low.Count + _lowest.Count + _network.Count);
            list.AddRange(_runningTasks.Select(task => Info(task, running: true)));
            foreach (var (queue, lowest) in new[] { (_immediate, false), (_normal, false), (_low, false), (_lowest, true), (_network, false) })
            {
                list.AddRange(InRunOrder(queue, lowest).Select(task => Info(task, running: false)));
            }
            return list;
        }
    }

    private BackgroundTaskInfo Info(ServerTask task, bool running) => new(TypeName(task), task.OfLibrary, running, running && pause?.IsHolding(task) == true);

    /// <summary>The simple type name of a task (<c>ScanLibrary</c>, <c>ReadBarcodes</c>, ...), as the <c>TaskQueueStatus</c> event names it</summary>
    private static string TypeName(ServerTask task)
    {
        var name = task.GetType().Name;
        return name.EndsWith("Task", StringComparison.Ordinal) ? name[..^4] : name;
    }

    /// <summary>The tasks of <paramref name="list"/> in the order <see cref="TakeFirst"/> takes them (a stable sort: queued order within a rank)</summary>
    private IEnumerable<ServerTask> InRunOrder(LinkedList<ServerTask> list, bool lowest)
    {
        if (priorities is null)
        {
            return list;
        }
        return lowest ? list.OrderBy(LowestRank) : list.OrderByDescending(PriorityOf);
    }

    /// <summary>
    /// Queued and running tasks by type, with Komga's simple type names (<c>ScanLibrary</c>, <c>AnalyzeSeries</c>, ...) for the
    /// <c>TaskQueueStatus</c> event
    /// </summary>
    public Dictionary<string, int> CountByType()
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        lock (_lock)
        {
            foreach (var task in _immediate.Concat(_normal).Concat(_low).Concat(_lowest).Concat(_network).Concat(_runningTasks))
            {
                var name = TypeName(task);
                counts[name] = counts.GetValueOrDefault(name) + 1;
            }
        }
        return counts;
    }

    /// <summary>
    /// What a library's conversions wait for while its <see cref="ConvertLibraryTask"/> is queued but has not run yet (it queues
    /// them only after the scan's other work): <see cref="Domain.ConversionStartsAfter.Hashing"/> while the library's
    /// files are hashed or wait to be, <see cref="Domain.ConversionStartsAfter.Tasks"/> for any other task ahead; null
    /// when no such task is queued
    /// </summary>
    public string? ConversionsStartAfter(string libraryId)
    {
        lock (_lock)
        {
            if (!_queuedKeys.Contains(new ConvertLibraryTask(libraryId).Key))
            {
                return null;
            }
            var hash = new HashLibraryTask(libraryId).Key;
            return _queuedKeys.Contains(hash) || _runningTasks.Any(task => task.Key == hash)
                ? Domain.ConversionStartsAfter.Hashing
                : Domain.ConversionStartsAfter.Tasks;
        }
    }

    /// <summary>Queues a task; false when the same task is already queued or the queue is full</summary>
    public bool Enqueue(ServerTask task) => Enqueue(task, resume: false);

    /// <summary>Queues a task behind the others of its tier, or with <paramref name="resume"/> ahead of those of its rank (<see cref="GiveWay"/>)</summary>
    private bool Enqueue(ServerTask task, bool resume)
    {
        bool promoted;
        lock (_lock)
        {
            // a person asks for what already waits as the server's own work: it moves to the lane that runs at once
            promoted = _queuedKeys.Contains(task.Key) && task.Immediate && Promote(task);
        }
        if (promoted)
        {
            Changed?.Invoke();
            return true;
        }
        lock (_lock)
        {
            if (_queuedKeys.Contains(task.Key))
            {
                return false;
            }
            if (_normal.Count + _low.Count + _lowest.Count + _immediate.Count + _network.Count >= Capacity)
            {
                logger.LogWarning("The task queue is full, {Task} was dropped", task.Key);
                return false;
            }
            _queuedKeys.Add(task.Key);
            if (task.Immediate)
            {
                _immediate.AddLast(task);
            }
            else if (task.NetworkOnly)
            {
                AddTo(_network, task, resume);
            }
            else if (task.Lowest)
            {
                // after the lowest tasks of a smaller order and, unless it resumes, of the same order (a search that gives way queues
                // itself again ahead of the searches of its order and of a later one: all barcodes are read before the OCR starts, and
                // the library it searched is finished before the next one of the same priority)
                var before = _lowest.First;
                while (before is not null && (before.Value.LowestOrder < task.LowestOrder || (!resume && before.Value.LowestOrder == task.LowestOrder)))
                {
                    before = before.Next;
                }
                if (before is null)
                {
                    _lowest.AddLast(task);
                }
                else
                {
                    _lowest.AddBefore(before, task);
                }
            }
            else
            {
                AddTo(task.LowPriority ? _low : _normal, task, resume);
            }
            if (_idle.Task.IsCompleted)
            {
                _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
        (task.Immediate ? _immediateAvailable : task.NetworkOnly ? _networkAvailable : _available).Release();
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Adds a task of a tier without an order of its own: last, or first when it resumes (<see cref="TakeFirst"/> takes the first of the
    /// highest priority, so it goes on before the other libraries of its priority)
    /// </summary>
    private static void AddTo(LinkedList<ServerTask> list, ServerTask task, bool resume)
    {
        if (resume)
        {
            list.AddFirst(task);
        }
        else
        {
            list.AddLast(task);
        }
    }

    /// <summary>
    /// Replaces a queued task of the main lane by <paramref name="task"/> (same key) on the immediate lane; false when it is not there
    /// (it waits on another lane), or when the main lane already took the turn it was counted for (it runs soon anyway). Under the lock.
    /// </summary>
    private bool Promote(ServerTask task)
    {
        foreach (var list in new[] { _normal, _low, _lowest })
        {
            for (var node = list.First; node is not null; node = node.Next)
            {
                if (node.Value.Key != task.Key || node.Value.Immediate)
                {
                    continue;
                }
                // its turn on the main lane is given back first, so that lane never finds its lists empty
                if (!_available.Wait(0))
                {
                    return false;
                }
                list.Remove(node);
                _immediate.AddLast(task);
                _immediateAvailable.Release();
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Takes the next <see cref="ServerTask.Immediate"/> task (for the worker's second lane, which must call <see cref="Done"/> with it
    /// afterwards)
    /// </summary>
    public async Task<ServerTask> DequeueImmediateAsync(CancellationToken cancellationToken)
    {
        await _immediateAvailable.WaitAsync(cancellationToken);
        ServerTask task;
        lock (_lock)
        {
            task = _immediate.First!.Value;
            _immediate.RemoveFirst();
            _queuedKeys.Remove(task.Key);
            _running++;
            _runningTasks.Add(task);
        }
        Changed?.Invoke();
        return task;
    }

    /// <summary>
    /// Takes the next <see cref="ServerTask.NetworkOnly"/> task, of the library with the highest priority first (for the worker's
    /// network lane, which must call <see cref="Done"/> with it afterwards)
    /// </summary>
    public async Task<ServerTask> DequeueNetworkAsync(CancellationToken cancellationToken)
    {
        await _networkAvailable.WaitAsync(cancellationToken);
        ServerTask task;
        lock (_lock)
        {
            task = TakeFirst(_network, lowest: false);
            _queuedKeys.Remove(task.Key);
            _running++;
            _runningTasks.Add(task);
        }
        Changed?.Invoke();
        return task;
    }

    /// <summary>Takes the next task that is neither <see cref="ServerTask.Immediate"/> nor <see cref="ServerTask.NetworkOnly"/> (the worker must call <see cref="Done"/> with it afterwards)</summary>
    public async Task<ServerTask> DequeueAsync(CancellationToken cancellationToken)
    {
        await _available.WaitAsync(cancellationToken);
        ServerTask task;
        lock (_lock)
        {
            var list = _normal.Count > 0 ? _normal : _low.Count > 0 ? _low : _lowest;
            task = TakeFirst(list, lowest: ReferenceEquals(list, _lowest));
            _queuedKeys.Remove(task.Key);
            _running++;
            _runningTasks.Add(task);
        }
        Changed?.Invoke();
        return task;
    }

    /// <summary>The worker finished <paramref name="task"/> (taken with <see cref="DequeueAsync"/>)</summary>
    public void Done(ServerTask task)
    {
        lock (_lock)
        {
            _running--;
            _runningTasks.Remove(task);
            if (_running == 0 && _normal.Count == 0 && _low.Count == 0 && _lowest.Count == 0 && _immediate.Count == 0 && _network.Count == 0)
            {
                _idle.TrySetResult();
            }
        }
        Changed?.Invoke();
    }

    /// <summary>The running tasks, then the queued ones in the order they would run (saved at shutdown, see <see cref="PendingTasks"/>)</summary>
    public IReadOnlyList<ServerTask> Snapshot()
    {
        lock (_lock)
        {
            return [.. _runningTasks, .. _immediate, .. _normal, .. _low, .. _lowest, .. _network];
        }
    }

    /// <summary>The tasks taken by the worker's lanes (a task taken while the background work is paused waits for the resume)</summary>
    public IReadOnlyList<ServerTask> Running()
    {
        lock (_lock)
        {
            return [.. _runningTasks];
        }
    }

    /// <summary>A task with this key waits in the queue (not counting a running one)</summary>
    public bool IsQueued(string key)
    {
        lock (_lock)
        {
            return _queuedKeys.Contains(key);
        }
    }

    /// <summary>The task with this key waits or runs on the quick lane (<see cref="ServerTask.Immediate"/>), which a pause does not hold</summary>
    public bool IsImmediate(string key)
    {
        lock (_lock)
        {
            return _immediate.Any(task => task.Key == key) || _runningTasks.Exists(task => task.Key == key && task.Immediate);
        }
    }

    /// <summary>A task with this key runs now</summary>
    public bool IsRunning(string key)
    {
        lock (_lock)
        {
            return _runningTasks.Exists(task => task.Key == key);
        }
    }

    /// <summary>Completes when no task is queued or running</summary>
    public Task WaitForIdleAsync(CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            return _idle.Task.WaitAsync(cancellationToken);
        }
    }

    private static TaskCompletionSource CompletedSource()
    {
        var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.SetResult();
        return source;
    }
}

/// <summary>
/// Replace the originals of a library with their converted files, because an admin asked for it
/// (<see cref="Conversion.OriginalsService"/>). Not saved at a stop: deleting files goes on only when a person asks again.
/// </summary>
public sealed record ReplaceOriginalsTask(string LibraryId) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => "replace-originals:" + LibraryId;

    /// <summary>A person asked for it: at once, but not beside a scan of the library</summary>
    public override bool Immediate => true;

    public override string? ExclusiveLibrary => LibraryId;
}

/// <summary>
/// Move the books in a library's write folder into its root, because an admin asked for it
/// (<see cref="Uploads.WriteFolderMoves"/>). Not saved at a stop, like <see cref="ReplaceOriginalsTask"/>.
/// </summary>
public sealed record MoveIntoLibraryTask(string LibraryId) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => "move-into-library:" + LibraryId;

    /// <summary>A person asked for it: at once, but not beside a scan of the library</summary>
    public override bool Immediate => true;

    public override string? ExclusiveLibrary => LibraryId;
}

/// <summary>
/// Move the series folders of a run an admin approved, or with <paramref name="Undo"/> back (<see cref="Libraries.FolderArrangement"/>). Not
/// saved at a stop, like <see cref="ReplaceOriginalsTask"/>.
/// </summary>
public sealed record ArrangeFilesTask(string LibraryId, long ArrangementId, bool Undo = false) : ServerTask
{
    public override string? OfLibrary => LibraryId;

    public override string Key => KeyOf(LibraryId);

    /// <summary>A person asked for it: at once, but not beside a scan of the library</summary>
    public override bool Immediate => true;

    public override string? ExclusiveLibrary => LibraryId;

    public static string KeyOf(string libraryId) => "arrange-files:" + libraryId;
}
