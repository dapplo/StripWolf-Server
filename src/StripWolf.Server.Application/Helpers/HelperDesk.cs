using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using StripWolf.Server.Application.Barcodes;

namespace StripWolf.Server.Application.Helpers;

/// <summary>What the admin page shows of a helper</summary>
/// <param name="Helper">The stored helper, with the counts of this run of the server added</param>
/// <param name="State">One of <see cref="HelperStates"/></param>
/// <param name="Program">Its program version, null until it reported to this run of the server</param>
/// <param name="Holding">The books it works on or has waiting</param>
/// <param name="BooksPerMinute">Books it finished per minute over the last minutes, null when it finished none</param>
public sealed record HelperStatus(Helper Helper, string State, string? Program, int Holding, double? BooksPerMinute)
{
    /// <summary>The libraries of the books it has, the one with the most books first; empty when it has none</summary>
    public IReadOnlyList<string> LibraryIds { get; init; } = [];

    /// <summary>In the state <see cref="HelperStates.OtherVersion"/>: which of the two needs an update</summary>
    public HelperFit Fit { get; init; } = HelperFit.Same;

    /// <summary>In the state <see cref="HelperStates.Waiting"/>: it gets no books until the conversions to CBZ are done</summary>
    public bool WaitsForConversions { get; init; }
}

/// <summary>The states of a helper</summary>
public static class HelperStates
{
    /// <summary>It has books</summary>
    public const string Working = "WORKING";

    /// <summary>It is connected and waits for books</summary>
    public const string Waiting = "WAITING";

    /// <summary>It is connected, but its program finds codes in another way than this server: one of the two needs an update</summary>
    public const string OtherVersion = "OTHER_VERSION";

    /// <summary>It is not connected</summary>
    public const string Away = "AWAY";
}

/// <summary>
/// Shares the barcode and text searches with the helpers (docs/helpers.md): hands out books, a few at a time, and stores the results
/// they send back exactly as the server's own searches do.
/// <para>
/// A book goes out once, for both searches in one go: the helper searches it for a barcode, and when that finds no code reads its text,
/// so its file travels over the network once. The books come from the same queues the server's own searches take theirs from
/// (<see cref="SharedSearches"/>), so nobody searches a book the other has. A book is only lent: a helper that does not report for
/// <see cref="HelperProtocol.Lease"/> loses its books, and they are searched by whoever comes next. What was lent is kept in memory
/// alone: after a restart every book without a stored result is simply waiting again.
/// </para>
/// <para>
/// Helpers get books when the server's own searches would run too: not while an admin paused the background work, while scans,
/// analyses, hashing or conversions run, or while an identification test measures. A pause because the server is hot does not stop
/// them: handing out books costs next to nothing, and its own work waits. While someone reads they get one book at a time, as the disks are shared.
/// </para>
/// </summary>
public sealed class HelperDesk(
    SharedSearches searches,
    HelperPresence presence,
    IHelperRepository helpers,
    ILibraryRepository libraries,
    IBookRepository books,
    IBarcodeRepository barcodes,
    IOcrRepository ocr,
    BarcodeService barcodeService,
    OcrService ocrService,
    BarcodeSearch barcodeSearch,
    KnownIdentificationService known,
    ConversionQueue conversions,
    PdfPages pdfPages,
    SearchPageFiles pageFiles,
    IImageProcessor images,
    ArchiveCache archives,
    IdentificationWorkers workers,
    TaskQueue queue,
    BackgroundPause pause,
    ServerActivity activity,
    ScanProgressTracker progressTracker,
    StripWolfOptions options,
    TimeProvider clock,
    ILogger<HelperDesk> logger)
{
    /// <summary>A helper that reported within this time is connected (it reports at least every <see cref="HelperProtocol.Report"/>, or asks again after the wait it was told)</summary>
    private static readonly TimeSpan Connected = TimeSpan.FromSeconds(90);

    /// <summary>A helper with another version asks only now and then</summary>
    private static readonly TimeSpan ConnectedOtherVersion = HelperWorker.VersionWait + Connected;

    /// <summary>
    /// The waiting books are read again from the database: soon when none is left, and now and then while some are or there were none
    /// (after a scan the server's own search reads them into the same queue)
    /// </summary>
    private static readonly TimeSpan RefillEmpty = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Refill = TimeSpan.FromMinutes(15);

    /// <summary>What a helper knows about a library is sent again after this time (its finds grow with the search)</summary>
    private static readonly TimeSpan LibraryFacts = TimeSpan.FromMinutes(10);

    /// <summary>The books per minute are those of this time</summary>
    private static readonly TimeSpan RateWindow = TimeSpan.FromMinutes(10);

    /// <summary>The waiting books of a library no helper sent results for are counted again after this time: a scan may have found new ones</summary>
    private static readonly TimeSpan CountAgain = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan WaitForReader = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan WaitForBooks = TimeSpan.FromSeconds(10);

    /// <summary>JPEG quality of a rendered PDF page sent to a helper: high, its small print is read</summary>
    private const int PageQuality = 90;

    private readonly ConcurrentDictionary<string, Active> _active = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, LibraryWork> _libraries = new(StringComparer.Ordinal);

    /// <summary>The archives the helpers read through the server</summary>
    private readonly HelperFiles _files = new(archives);

    /// <summary>What waits, as the helpers are told; null until it was counted</summary>
    private HelperWaiting[]? _waiting;

    /// <summary>A book a helper has</summary>
    private sealed record Loan(ReadableBook Book, Library Library, IReadOnlyList<BookPageInfo> Pages, SearchKind Kind, bool Text, bool UsesKept);

    /// <summary>A helper that reported to this run of the server</summary>
    private sealed class Active(Helper helper)
    {
        /// <summary>One request of a helper at a time (and none while its books are taken back)</summary>
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public ConcurrentDictionary<string, Loan> Loans { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, long> LibrariesSent { get; } = new(StringComparer.Ordinal);

        public Queue<long> Finished { get; } = new();

        public string Name { get; } = helper.Name;

        public long First { get; set; }

        public long Seen;

        public DateTime SeenAt { get; set; }

        public string? Program { get; set; }

        public HelperFit Fit { get; set; }

        /// <summary>Not written to the database yet</summary>
        public int Books, Codes;

        public DateTime? Noted { get; set; }

        public bool Removed { get; set; }
    }

    /// <summary>What the helpers' results left to do for a library (<see cref="TidyAsync"/>)</summary>
    private sealed class LibraryWork
    {
        /// <summary>Results were stored: the counts shown changed</summary>
        public bool Changed;

        /// <summary>Codes to look up</summary>
        public bool Found;

        /// <summary>Books came back, or can only be searched here: the server's own search takes them</summary>
        public bool Barcodes, Text;

        /// <summary>The books waiting for each search when they were counted last (<see cref="Counted"/>)</summary>
        public int BarcodesLeft, TextsLeft;

        /// <summary>When that was, null before</summary>
        public long? Counted;
    }

    /// <summary>Answers a <c>POST helper/work</c> (see <see cref="HelperWorkRequest"/>)</summary>
    public async Task<HelperWorkAnswer> WorkAsync(Helper helper, HelperWorkRequest request, CancellationToken cancellationToken)
    {
        var active = _active.GetOrAdd(helper.Id, static (_, from) => new Active(from), helper);
        await active.Gate.WaitAsync(cancellationToken);
        try
        {
            if (active.Removed)
            {
                throw ServiceException.NotFound();
            }
            var now = clock.GetTimestamp();
            if (active.Program is null)
            {
                logger.LogInformation("The helper {Helper} is connected (version {Version})", active.Name, request.Program);
                active.First = now;
            }
            Volatile.Write(ref active.Seen, now);
            active.SeenAt = clock.GetUtcNow().UtcDateTime;
            active.Program = request.Program is { Length: > 0 } program ? program[..Math.Min(program.Length, 60)] : "?";
            var versions = HelperVersions.Of(barcodeSearch.Version);
            // a program that names no versions is none this server knows: it is the one to update
            active.Fit = request.Versions?.Fits(versions) ?? HelperFit.HelperOlder;
            if (active.Fit != HelperFit.Same)
            {
                ReturnAll(active);
                return Answer(HelperRefusals.Version, [], [], [], HelperWorker.VersionWait);
            }
            foreach (var result in request.Results ?? [])
            {
                await StoreAsync(helper.Id, active, result, cancellationToken);
            }
            var holding = (request.Holding ?? []).ToHashSet(StringComparer.Ordinal);
            foreach (var bookId in active.Loans.Keys.Where(bookId => !holding.Contains(bookId)))
            {
                // given up, or lent with an answer that never arrived
                Return(active, bookId);
            }
            string[] taken = [.. holding.Where(bookId => !active.Loans.ContainsKey(bookId)).Take(HelperProtocol.MaxBooks)];
            var (lent, wait) = await LendAsync(helper.Id, active, request, cancellationToken);
            presence.Set(helper.Id, active.Loans.Count);
            var facts = await FactsAsync(active, request.Libraries ?? [], cancellationToken);
            return Answer(null, lent, facts, taken, wait);

            HelperWorkAnswer Answer(string? refused, List<HelperBook> books, List<HelperLibrary> facts, string[] taken, TimeSpan wait) =>
                new(refused, versions, ServerVersion.Current, [.. books], [.. facts], taken, (int)wait.TotalSeconds,
                    Volatile.Read(ref _waiting), pause.PausedSince is not null, ConvertingFirst);
        }
        finally
        {
            active.Gate.Release();
        }
    }

    /// <summary>
    /// A page of a book the helper has, for a helper without the file: the encoded image (a rendered PDF page as JPEG). The caller
    /// disposes it. 404 <see cref="ServiceException"/> for another book or a page that cannot be read.
    /// </summary>
    public async Task<Stream> OpenPageAsync(string helperId, string bookId, int number, CancellationToken cancellationToken)
    {
        if (!_active.TryGetValue(helperId, out var active) || !active.Loans.TryGetValue(bookId, out var loan) || number < 1 || number > loan.Pages.Count)
        {
            throw ServiceException.NotFound();
        }
        _files.Use(bookId, loan.Book.Path);
        try
        {
            await using var pages = pageFiles.Open(loan.Book, loan.Pages, []);
            var page = await pages.ReadAsync(number, TextSearch.PdfRenderLongEdge, cancellationToken);
            if (page.Encoded is { } encoded)
            {
                return encoded;
            }
            using (page)
            {
                var jpeg = new PooledBufferStream();
                try
                {
                    await images.EncodeAsJpegAsync((PdfPageImage)page.Drawn!, PageQuality, jpeg, cancellationToken);
                    jpeg.Position = 0;
                    return jpeg;
                }
                catch
                {
                    await jpeg.DisposeAsync();
                    throw;
                }
            }
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or ServiceException))
        {
            logger.LogDebug("Page {Page} of book {BookId} could not be read for the helper {Helper}: {Reason}", number, bookId, active.Name, exception.Message);
            throw ServiceException.NotFound("The page cannot be read");
        }
        finally
        {
            if (!active.Loans.ContainsKey(bookId))
            {
                // came back while its page was read
                _files.Done(bookId);
            }
        }
    }

    /// <summary>The folders of the libraries whose books a helper may get, each with a few of its files</summary>
    public async Task<HelperFolders> FoldersAsync(CancellationToken cancellationToken)
    {
        var folders = new List<HelperFolder>();
        foreach (var library in (await libraries.ListAsync(LibraryAccess.All, cancellationToken)).Where(library => library.ImportBarcodeIsbn || library.ImportOcrIsbn))
        {
            foreach (var path in new[] { library.Root, library.WritePath }.OfType<string>().Where(path => path.Length > 0))
            {
                folders.Add(new HelperFolder(library.Name, path) { Samples = [.. await helpers.SampleFilesAsync(library.Id, path, cancellationToken)] });
            }
        }
        return new HelperFolders([.. folders]);
    }

    /// <summary>Every helper with what it does now</summary>
    public async Task<List<HelperStatus>> ListAsync(CancellationToken cancellationToken)
    {
        var list = new List<HelperStatus>();
        foreach (var helper in await helpers.ListAsync(cancellationToken))
        {
            if (!_active.TryGetValue(helper.Id, out var active) || active.Program is null)
            {
                list.Add(new HelperStatus(helper, HelperStates.Away, null, 0, null));
                continue;
            }
            var quiet = clock.GetElapsedTime(Volatile.Read(ref active.Seen));
            var holding = active.Loans.Count;
            var state = active.Fit != HelperFit.Same ? quiet < ConnectedOtherVersion ? HelperStates.OtherVersion : HelperStates.Away
                : quiet >= Connected ? HelperStates.Away
                : holding > 0 ? HelperStates.Working
                : HelperStates.Waiting;
            list.Add(new HelperStatus(
                helper with
                {
                    LastSeen = active.SeenAt,
                    Books = helper.Books + Volatile.Read(ref active.Books),
                    Codes = helper.Codes + Volatile.Read(ref active.Codes),
                },
                state, active.Program, state == HelperStates.Away ? 0 : holding, state == HelperStates.Working ? Rate(active) : null)
            {
                LibraryIds = state == HelperStates.Working
                    ? [.. active.Loans.Values.CountBy(loan => loan.Library.Id).OrderByDescending(entry => entry.Value).ThenBy(entry => entry.Key, StringComparer.Ordinal).Select(entry => entry.Key)]
                    : [],
                Fit = state == HelperStates.OtherVersion ? active.Fit : HelperFit.Same,
                WaitsForConversions = state == HelperStates.Waiting && ConvertingFirst,
            });
        }
        return list;
    }

    /// <summary>Removes a helper: its key stops working and its books go to others. False when there is none with this id.</summary>
    public async Task<bool> RemoveAsync(string helperId, CancellationToken cancellationToken)
    {
        var removed = await helpers.DeleteAsync(helperId, cancellationToken);
        if (_active.TryGetValue(helperId, out var active))
        {
            await active.Gate.WaitAsync(cancellationToken);
            try
            {
                active.Removed = true;
                ReturnAll(active);
                presence.Set(helperId, 0);
                _active.TryRemove(helperId, out _);
            }
            finally
            {
                active.Gate.Release();
            }
        }
        return removed;
    }

    /// <summary>
    /// What is due every few seconds (<see cref="HelperDeskService"/>): takes the books of helpers that went away back, starts the
    /// server's own searches for what they left, looks up the codes found, and writes the helpers' counts
    /// </summary>
    public async Task TidyAsync(CancellationToken cancellationToken)
    {
        foreach (var (id, active) in _active)
        {
            await active.Gate.WaitAsync(cancellationToken);
            try
            {
                if (active.Loans.IsEmpty is false && clock.GetElapsedTime(Volatile.Read(ref active.Seen)) >= HelperProtocol.Lease)
                {
                    logger.LogInformation("The helper {Helper} is gone, its {Count} books are searched by others", active.Name, active.Loans.Count);
                    ReturnAll(active);
                    presence.Set(id, 0);
                }
                await NoteAsync(id, active, cancellationToken);
            }
            finally
            {
                active.Gate.Release();
            }
        }
        foreach (var search in presence.TakeResting())
        {
            queue.Enqueue(search);
        }
        foreach (var (libraryId, work) in _libraries)
        {
            await FollowUpAsync(libraryId, work, cancellationToken);
        }
        if (_active.Values.Any(active => clock.GetElapsedTime(Volatile.Read(ref active.Seen)) < Connected))
        {
            await CountWaitingAsync(cancellationToken);
        }
    }

    /// <summary>What the libraries have waiting, for the helpers' own pages: <see cref="FollowUpAsync"/> counted the ones results came for</summary>
    private async Task CountWaitingAsync(CancellationToken cancellationToken)
    {
        var waiting = new List<HelperWaiting>();
        foreach (var library in Searched(await libraries.ListAsync(LibraryAccess.All, cancellationToken)).OrderByDescending(library => library.BackgroundPriority))
        {
            var work = _libraries.GetOrAdd(library.Id, _ => new LibraryWork());
            if (work.Counted is not { } counted || clock.GetElapsedTime(counted) >= CountAgain)
            {
                await CountAsync(library, work, cancellationToken);
            }
            waiting.Add(new HelperWaiting(library.Id, library.Name, work.BarcodesLeft, work.TextsLeft));
        }
        Volatile.Write(ref _waiting, [.. waiting]);
    }

    private async Task<(IsbnSearchCounts? Barcodes, IsbnSearchCounts? Texts)> CountAsync(Library library, LibraryWork work, CancellationToken cancellationToken)
    {
        var barcode = library.ImportBarcodeIsbn ? await barcodes.CountAsync(library.Id, barcodeSearch.Version, cancellationToken) : null;
        var text = library.ImportOcrIsbn ? await ocr.CountAsync(library.Id, ImprintPages.Version, barcodeSearch.Version, cancellationToken) : null;
        (work.BarcodesLeft, work.TextsLeft, work.Counted) = (barcode?.Pending ?? 0, text?.Pending ?? 0, clock.GetTimestamp());
        return (barcode, text);
    }

    /// <summary>The libraries whose books are searched now</summary>
    private static IEnumerable<Library> Searched(IEnumerable<Library> libraries) =>
        libraries.Where(library => !library.Unavailable && (library.ImportBarcodeIsbn || library.ImportOcrIsbn));

    /// <summary>Writes the counts of every helper (at the end of the server)</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        foreach (var (id, active) in _active)
        {
            await NoteAsync(id, active, cancellationToken);
        }
    }

    private async Task NoteAsync(string id, Active active, CancellationToken cancellationToken)
    {
        if (active.Removed || active.SeenAt == default)
        {
            return;
        }
        var (finished, codes) = (Interlocked.Exchange(ref active.Books, 0), Interlocked.Exchange(ref active.Codes, 0));
        // a helper that only waits is noted when it leaves and once an hour: the disk of the database may sleep meanwhile
        if (finished > 0 || active.Noted is not { } noted
            || (active.SeenAt != noted && (clock.GetElapsedTime(Volatile.Read(ref active.Seen)) >= Connected || active.SeenAt - noted > TimeSpan.FromHours(1))))
        {
            await helpers.NoteAsync(id, active.SeenAt, finished, codes, cancellationToken);
            active.Noted = active.SeenAt;
        }
    }

    private async Task FollowUpAsync(string libraryId, LibraryWork work, CancellationToken cancellationToken)
    {
        if (await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken) is not { } library)
        {
            _libraries.TryRemove(libraryId, out _);
            searches.Remove(libraryId);
            return;
        }
        if (Interlocked.Exchange(ref work.Barcodes, false))
        {
            queue.Enqueue(new ReadBarcodesTask(libraryId));
        }
        if (Interlocked.Exchange(ref work.Text, false))
        {
            queue.Enqueue(new ReadIsbnTextTask(libraryId));
        }
        if (Interlocked.Exchange(ref work.Found, false) && library.LookupIsbnMetadata)
        {
            queue.Enqueue(new LookupIsbnTask(libraryId));
        }
        if (Interlocked.Exchange(ref work.Changed, false))
        {
            // counted anew, not up: the text search's total changes with every barcode search that finds nothing
            var current = progressTracker.Find(libraryId);
            var progress = current ?? progressTracker.Start(libraryId, ScanKinds.Barcodes, 1, ScanPhases.Analyzing);
            var (barcode, text) = await CountAsync(library, work, cancellationToken);
            if (barcode is not null)
            {
                progress.BarcodesStarted(barcode);
            }
            if (text is not null)
            {
                progress.OcrStarted(text);
            }
            if (current is null)
            {
                progress.End(ScanPhases.Done);
            }
        }
    }

    /// <summary>Stores a result of a helper, when the book is lent to it</summary>
    private async Task StoreAsync(string helperId, Active active, HelperResult result, CancellationToken cancellationToken)
    {
        if (result.BookId is not { } bookId || !active.Loans.TryGetValue(bookId, out var loan))
        {
            return;
        }
        var (search, text) = (searches.Of(loan.Kind, loan.Library.Id), searches.Of(SearchKind.Text, loan.Library.Id));
        var work = _libraries.GetOrAdd(loan.Library.Id, _ => new LibraryWork());
        var barcode = result.Barcode?.ToKnown();
        var read = result.Text?.ToKnown();
        if (result.Unreadable || (loan.Kind == SearchKind.Barcode ? barcode is null || (result.Text is not null && read is null) : read is null))
        {
            if (!result.Unreadable)
            {
                logger.LogWarning("The helper {Helper} sent a result for book {BookId} that is not valid; the server searches it", active.Name, bookId);
            }
            TryEnd(active, bookId, out _);
            search.LeaveToServer(bookId);
            ForServer(work, loan.Kind);
            return;
        }
        var info = loan.Book.Info;
        bool isbn = false, upc = false;
        // no run of the text search takes the book between the two results
        var both = loan.Kind == SearchKind.Barcode && read is not null && text.TryTake(bookId);
        try
        {
            if (barcode is not null && loan.Kind == SearchKind.Barcode)
            {
                (isbn, upc) = await barcodeService.StoreAsync(info,
                    new BarcodeScan(barcode.Result, barcode.Code, barcode.Page, result.UnreadBarcodePage is { } page && page >= 1 && page <= loan.Pages.Count ? page : null),
                    cancellationToken);
                if (read is null && loan.Library.ImportOcrIsbn && barcode.Code is null && !loan.Text)
                {
                    // a helper that cannot read text: the server's search does
                    Volatile.Write(ref work.Text, true);
                }
            }
            if (read is not null)
            {
                var (textIsbn, textUpc) = await ocrService.StoreAsync(info, read.Scan, loan.UsesKept, null, cancellationToken);
                (isbn, upc) = (isbn || textIsbn, upc || textUpc);
                if (textIsbn || textUpc)
                {
                    text.Found(bookId);
                }
            }
        }
        finally
        {
            if (both)
            {
                text.Done(bookId);
            }
        }
        TryEnd(active, bookId, out _);
        search.Done(bookId);
        Volatile.Write(ref work.Changed, true);
        if (isbn || upc)
        {
            Volatile.Write(ref work.Found, true);
            Interlocked.Increment(ref active.Codes);
        }
        Interlocked.Increment(ref active.Books);
        lock (active.Finished)
        {
            active.Finished.Enqueue(clock.GetTimestamp());
            DropOld(active.Finished);
        }
        logger.LogDebug("The helper {Helper} ({HelperId}) searched book {BookId}: {Result}", active.Name, helperId, bookId, isbn ? "ISBN" : upc ? "UPC" : "none");
    }

    /// <summary>The conversions go first: no book is lent until they are done. While the server is too hot they rest, so they hold up nothing</summary>
    private bool ConvertingFirst => !pause.IsPaused && conversions.Busy;

    /// <summary>Lends the helper up to as many books as it wants</summary>
    private async Task<(List<HelperBook> Books, TimeSpan Wait)> LendAsync(string helperId, Active active, HelperWorkRequest request, CancellationToken cancellationToken)
    {
        var lent = new List<HelperBook>();
        var wanted = Math.Min(request.Wanted, HelperProtocol.MaxBooks - active.Loans.Count);
        if (wanted <= 0)
        {
            return (lent, TimeSpan.Zero);
        }
        // while the server is too hot its own work waits, so nothing of it is in the way
        if (pause.PausedSince is not null || workers.Measuring || (!pause.IsPaused && queue.HasWorkBeforeSearches) || ConvertingFirst)
        {
            return (lent, WaitForBooks);
        }
        var reading = activity.IsInteractive;
        if (reading)
        {
            wanted = 1;
        }
        // as the server's own searches: the libraries of a higher priority first, in each priority the barcodes before the text
        foreach (var priority in Searched(await libraries.ListAsync(LibraryAccess.All, cancellationToken))
            .GroupBy(library => library.BackgroundPriority).OrderByDescending(group => group.Key))
        {
            foreach (var kind in new[] { SearchKind.Barcode, SearchKind.Text })
            {
                foreach (var library in priority.Where(library => kind == SearchKind.Barcode ? library.ImportBarcodeIsbn : library.ImportOcrIsbn && request.CanReadText))
                {
                    var search = searches.Of(kind, library.Id);
                    while (lent.Count < wanted && await TakeAsync(search, kind, library, cancellationToken) is { } bookId)
                    {
                        HelperBook? book = null;
                        try
                        {
                            book = await LendAsync(active, library, kind, bookId, request.CanReadText, cancellationToken);
                        }
                        catch
                        {
                            search.Return(bookId);
                            throw;
                        }
                        if (book is null)
                        {
                            // gone or changed meanwhile: the next scan sees it
                            search.Done(bookId);
                            continue;
                        }
                        lent.Add(book);
                    }
                    if (lent.Count >= wanted)
                    {
                        logger.LogDebug("Lent {Count} books to the helper {Helper} ({HelperId})", lent.Count, active.Name, helperId);
                        return (lent, reading ? WaitForReader : TimeSpan.Zero);
                    }
                }
            }
        }
        return (lent, WaitForBooks);
    }

    /// <summary>The next book of a search, which is read from the database again when it is due</summary>
    private async Task<string?> TakeAsync(SharedSearch search, SearchKind kind, Library library, CancellationToken cancellationToken)
    {
        async Task<IBookQueue> ReadAsync()
        {
            // books whose file has results from an identification file take them over first: those need no reading
            await known.ApplyAsync(library, cancellationToken);
            return kind == SearchKind.Barcode
                ? await barcodeService.PendingAsync(library.Id, cancellationToken)
                : await ocrService.PendingAsync(library.Id, cancellationToken);
        }
        await search.FillAsync(ReadAsync, cancellationToken, Refill);
        return search.TakeForHelper()
            ?? (await search.FillAsync(ReadAsync, cancellationToken, search.WasEmpty ? Refill : RefillEmpty) ? search.TakeForHelper() : null);
    }

    private async Task<HelperBook?> LendAsync(Active active, Library library, SearchKind kind, string bookId, bool canReadText, CancellationToken cancellationToken)
    {
        if (await books.GetFileInfoAsync(bookId, LibraryAccess.System, cancellationToken) is not { MediaStatus: "READY", PageCount: > 0 } info
            || LibraryRoots.ResolveBookPath(info.Url, library) is not { } path || !File.Exists(path)
            || await books.GetPageInfosAsync(bookId, LibraryAccess.System, cancellationToken) is not { Count: > 0 } pages)
        {
            return null;
        }
        var text = kind == SearchKind.Text;
        if (!text && canReadText && library.ImportOcrIsbn)
        {
            // only a barcode reader's new version: the text was read before and is not read again
            var before = await ocr.GetAsync(bookId, cancellationToken, info.FileSize, info.FileLastModified);
            text = before is null || (before.Result != OcrResults.Found && before.ReaderVersion < ImprintPages.Version);
        }
        KeptPageValue[]? kept = null;
        int? unread = null;
        var hasBarcode = false;
        if (text)
        {
            var input = await ocrService.InputAsync(info, pages, ImprintPageOrder.Default, null, kept: true, cancellationToken);
            kept = input.Kept.Count == 0 ? null : [.. input.Kept.Values.Select(page => new KeptPageValue(page.Page, page.Version, page.Lines is null ? null : [.. page.Lines]))];
            (unread, hasBarcode) = (input.UnreadBarcodePage, input.HasBarcode);
        }
        HelperFile? converted = null;
        if ((ConvertibleBooks.IsSequential(info) || PdfPages.IsPdf(info)) && pdfPages.ConvertedFile(info) is { } cbz && new FileInfo(cbz) is { Exists: true } file)
        {
            converted = new HelperFile(cbz, file.Length, file.LastWriteTimeUtc);
        }
        active.Loans[bookId] = new Loan(new ReadableBook(info, path), library, pages, kind, canReadText && library.ImportOcrIsbn, kept is not null);
        return new HelperBook(bookId, library.Id, kind == SearchKind.Barcode, text, new HelperFile(path, info.FileSize, info.FileLastModified), converted,
            info.MediaType, info.Solid, [.. pages.Select(ToWire)], kept, unread, hasBarcode);
    }

    private static HelperBookPage ToWire(BookPageInfo page) => new(page.Number, page.FileName, page.MediaType, page.Width, page.Height, page.FileSize, page.PageType,
        page.DoublePage, page.Bookmark, page.Skip, page.Crc32);

    /// <summary>What the helper needs to know of the libraries of its books and does not have (or has for too long)</summary>
    private async Task<List<HelperLibrary>> FactsAsync(Active active, string[] has, CancellationToken cancellationToken)
    {
        var facts = new List<HelperLibrary>();
        foreach (var library in active.Loans.Values.Where(loan => loan.Text).Select(loan => loan.Library.Id).Distinct(StringComparer.Ordinal).ToList())
        {
            if (has.Contains(library, StringComparer.Ordinal) && active.LibrariesSent.TryGetValue(library, out var sent) && clock.GetElapsedTime(sent) < LibraryFacts)
            {
                continue;
            }
            active.LibrariesSent[library] = clock.GetTimestamp();
            facts.Add(new HelperLibrary(library,
                [.. (await ocr.FoundPagesAsync(library, cancellationToken)).Select(find => new HelperFind(find.Page, find.PageCount, find.Count))],
                [.. await ocr.KnownUpcsAsync(library, cancellationToken)], Math.Max(1, options.Ocr.MaxTextPages), options.Ocr.DetectionSide));
        }
        return facts;
    }

    private void ReturnAll(Active active)
    {
        foreach (var bookId in active.Loans.Keys)
        {
            Return(active, bookId);
        }
    }

    /// <summary>The helper has the book no more</summary>
    private bool TryEnd(Active active, string bookId, [NotNullWhen(true)] out Loan? loan)
    {
        var lent = active.Loans.TryRemove(bookId, out loan);
        _files.Done(bookId);
        return lent;
    }

    private void Return(Active active, string bookId)
    {
        if (TryEnd(active, bookId, out var loan))
        {
            searches.Of(loan.Kind, loan.Library.Id).Return(bookId);
            ForServer(_libraries.GetOrAdd(loan.Library.Id, _ => new LibraryWork()), loan.Kind);
        }
    }

    /// <summary>The server's own search may have ended while the book was lent: it starts again for it</summary>
    private static void ForServer(LibraryWork work, SearchKind kind)
    {
        if (kind == SearchKind.Barcode)
        {
            Volatile.Write(ref work.Barcodes, true);
        }
        else
        {
            Volatile.Write(ref work.Text, true);
        }
    }

    private void DropOld(Queue<long> finished)
    {
        while (finished.TryPeek(out var first) && clock.GetElapsedTime(first) > RateWindow)
        {
            finished.Dequeue();
        }
    }

    private double? Rate(Active active)
    {
        lock (active.Finished)
        {
            DropOld(active.Finished);
            if (active.Finished.Count == 0)
            {
                return null;
            }
            var since = clock.GetElapsedTime(active.First);
            var minutes = Math.Max(0.5, (since < RateWindow ? since : RateWindow).TotalMinutes);
            return Math.Round(active.Finished.Count / minutes, 1);
        }
    }
}

/// <summary>Runs <see cref="HelperDesk.TidyAsync"/> every few seconds</summary>
public sealed class HelperDeskService(HelperDesk desk, TimeProvider clock, ILogger<HelperDeskService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(20);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await desk.TidyAsync(stoppingToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogWarning(exception, "The helpers' work could not be tidied up");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // the server stops
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await desk.StopAsync(cancellationToken);
    }
}
