using System.Diagnostics;

namespace StripWolf.Server.Application.Ocr;

/// <summary>
/// Reads the ISBN printed on the imprint page of books that still have none after the barcode search (library option
/// <c>importOcrIsbn</c>, docs/ocr.md) and stores it as the book's ISBN with the source <c>OCR</c>.
/// <para>
/// Which pages: the front and back pages of <see cref="ImprintPages.Candidates"/>, each first decoded small and tested by
/// <see cref="TextPage"/> (a page of text only, no panels); only such pages are read by OCR, at most
/// <see cref="OcrSettings.MaxTextPages"/> per book, and the search stops at the first page with an ISBN (<see cref="IsbnText"/>).
/// Then, when none had one, the back cover (<see cref="BookCovers.BackCoverCandidates"/>) as a whole, without the text page test: the numbers printed under a
/// barcode that the barcode search could not read.
/// </para>
/// <para>
/// Barcode numbers too (docs/ocr.md, "Finding UPCs"): on the pages the barcode search looks at (<see cref="BarcodePages"/>: the
/// covers and pages 2 and 3), the lines are also searched for a UPC or another EAN-13 with its 5-digit add-on
/// (<see cref="IssueCodeText"/>); when the book has no ISBN and the barcode search found no barcode at all, the front cover is read as
/// a whole for it at the end (US comics print the UPC there). The number goes to the book's GTINs with the source <c>OCR</c>: it
/// groups duplicates and the UPC lookup asks Metron for it. A code with its add-on ends the search (an issue of a periodical has no
/// ISBN).
/// </para>
/// <para>
/// Cheap and last, like the barcode search (<see cref="Barcodes.BarcodeService"/>): a task of the lowest priority
/// (<see cref="ReadIsbnTextTask"/>) that waits while conversions run, gives way as soon as another task is queued, and pauses
/// between books while someone reads (<see cref="BookSearchRunner"/>). Several books at the same time
/// (<see cref="IdentificationWorkers.OcrBooks"/>: the server's identification speed, less on a machine with little memory), each
/// with models and a page buffer of its own. The decoding goes through the image slots (readers first), the OCR runs on background
/// threads of low priority, one per book. The models are loaded for one run and unloaded at its end.
/// </para>
/// <para>
/// Resumable: each searched book gets a row in <c>book_ocr</c> with the file state and the reader version, so an interrupted run
/// continues with the books not done, and an unchanged book is never searched twice (unless nothing was found and
/// <see cref="ImprintPages.Version"/> grew).
/// </para>
/// <para>
/// What a search read is kept per page (<c>book_ocr_page</c>: the lines of each page read, and the pages the text page test turned
/// down), so the search by a new version takes them from there and opens the file only for pages no search looked at before: new
/// rules for finding an ISBN in the lines cost a pass over the database, not over the library (docs/ocr.md, "What is kept").
/// </para>
/// </summary>
public sealed class OcrService(
    ILibraryRepository libraries,
    IBookRepository books,
    IComicFiles comicFiles,
    IOcrRepository ocr,
    IBarcodeRepository barcodes,
    IBarcodeReader barcodeReader,
    ITextRecognition engine,
    TextSearch search,
    SearchPageFiles pageFiles,
    ArchiveCache archives,
    TaskQueue queue,
    ScanProgressTracker progressTracker,
    BookSearchRunner runner,
    IdentificationWorkers workers,
    BookReadAhead readAhead,
    KnownIdentificationService knownResults,
    SharedSearches searches,
    Helpers.HelperPresence helpers,
    BackgroundThreads background,
    StripWolfOptions options,
    TimeProvider clock,
    ILogger<OcrService> logger)
{
    /// <summary>
    /// Whether a run would find books to read (<see cref="Scanning.UnfinishedWork"/>). Like a run that finds none, it shows the
    /// library's whole stored search on its last task when there is nothing to read (deleted books leave the counts).
    /// </summary>
    public async Task<bool> HasWorkAsync(Library library, CancellationToken cancellationToken)
    {
        if (library is not { Unavailable: false, ImportOcrIsbn: true } || !engine.IsAvailable)
        {
            return false;
        }
        if ((await ocr.ListPendingAsync(library.Id, ImprintPages.Version, barcodeReader.Version, cancellationToken)).Count > 0)
        {
            return true;
        }
        if (progressTracker.Find(library.Id) is { } current)
        {
            current.OcrStarted(await ocr.CountAsync(library.Id, ImprintPages.Version, barcodeReader.Version, cancellationToken));
        }
        return false;
    }

    /// <summary>
    /// Searches the imprint pages of the library's books that need it, <see cref="IdentificationWorkers.OcrBooks"/> at the same
    /// time. Returns early (and queues the task again) when other work is queued or that number changed; the books done so far keep
    /// their result.
    /// </summary>
    public async Task RunAsync(string libraryId, CancellationToken cancellationToken)
    {
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken);
        if (library is not { Unavailable: false, ImportOcrIsbn: true })
        {
            return;
        }
        // books whose file has results from an identification file take them over first: those need no reading (and no waiting)
        await knownResults.ApplyAsync(library, cancellationToken);
        if (!engine.IsAvailable)
        {
            return;
        }
        if (helpers.ServerRests)
        {
            helpers.Rest(new ReadIsbnTextTask(libraryId));
            return;
        }
        if (!await runner.WaitForConversionsAsync(Self, cancellationToken))
        {
            Yield(libraryId);
            return;
        }
        // helpers take books from it too (docs/helpers.md)
        var pending = searches.Of(SearchKind.Text, libraryId);
        await pending.FillAsync(async () => await PendingAsync(libraryId, cancellationToken), cancellationToken);
        if (pending.Count == 0)
        {
            // nothing to read: the library's last task still shows where the search stands (deleted books leave the counts)
            progressTracker.Find(libraryId)?.OcrStarted(await ocr.CountAsync(libraryId, ImprintPages.Version, barcodeReader.Version, cancellationToken));
            return;
        }
        // each book read at the same time has models and a page buffer of its own (a reader is not thread-safe); the first models
        // are loaded here, so models that cannot be loaded end the run before it shows any progress
        var count = workers.OcrBooks;
        var readers = new ITextReader?[count];
        var buffers = new byte[]?[count];
        try
        {
            readers[0] = await background.Run(engine.Load, cancellationToken);
        }
        catch (InvalidDataException exception)
        {
            logger.LogError("The OCR models could not be loaded: {Reason}", exception.Message);
            return;
        }
        // counted with the library's last task (like its barcodes), else as a task of its own
        var current = progressTracker.Find(libraryId);
        var own = current is null;
        var progress = current ?? progressTracker.Start(libraryId, ScanKinds.Ocr, 1, ScanPhases.Analyzing);
        // the library's whole stored search, like the barcodes
        progress.OcrStarted(await ocr.CountAsync(libraryId, ImprintPages.Version, barcodeReader.Version, cancellationToken));
        // the pages most likely to hold the ISBN first, learned from the library's finds so far
        var order = await PageOrderAsync(libraryId, cancellationToken);
        logger.LogInformation("Reading the imprint pages of {Count} books of library {Library} by OCR, {Workers} at the same time ({Order} page order, {Finds} finds)",
            pending.Count, library.Name, count, order.Learned ? "learned" : "fixed", order.Finds);
        // the series codes of the library, for completing the digits read under the bars of other issues
        var known = new KnownUpcs(await ocr.KnownUpcsAsync(libraryId, cancellationToken));
        var lookupBatch = new IsbnLookupBatch();
        var watch = Stopwatch.StartNew();
        int done = 0, found = 0, upcs = 0, textPages = 0;
        // every book read ahead leaves the file cache again, searched or not
        using var booksAhead = readAhead.Begin(library, count);
        try
        {
            var finished = await runner.RunAsync(Self, pending, count, () => helpers.ServerRests ? 0 : workers.OcrBooks, async (worker, bookId, token) =>
            {
                var reader = readers[worker] ??= await background.Run(engine.Load, token);
                // the worker's page buffer, reused from page to page instead of a new array of several MB on the large object heap
                byte[] Buffer(int length) => buffers[worker] is { } pixels && pixels.Length >= length ? pixels : buffers[worker] = new byte[length];
                bool isbn, upc;
                int read;
                try
                {
                    (isbn, upc, read) = await ScanAsync(reader, library, bookId, order, token, known, Buffer);
                }
                finally
                {
                    pending.Done(bookId);
                    // also a search that took every page from what earlier ones kept and opened no file
                    booksAhead.Done(bookId);
                }
                Interlocked.Increment(ref done);
                Interlocked.Add(ref textPages, read);
                if (upc)
                {
                    Interlocked.Increment(ref upcs);
                }
                if (isbn || upc)
                {
                    // the other books of its series are read next
                    pending.Found(bookId);
                    if (isbn)
                    {
                        Interlocked.Increment(ref found);
                    }
                    bool lookup;
                    lock (lookupBatch)
                    {
                        lookup = library.LookupIsbnMetadata && lookupBatch.Found(clock);
                    }
                    if (lookup)
                    {
                        // the ISBNs found so far are looked up now, on the worker's network lane beside this search (which goes on)
                        queue.Enqueue(new LookupIsbnTask(libraryId));
                    }
                }
                progress.OcrBookDone(isbn, upc);
                // ONNX Runtime and the decoder leave their freed working memory in the C heap; given back after each book, the
                // process does not creep up over a run of thousands of books
                NativeHeap.Trim();
            }, cancellationToken, booksAhead.Next);
            if (!finished)
            {
                logger.LogInformation("Reading imprint pages of library {Library} paused after {Done} books: other work is queued", library.Name, done);
                Yield(libraryId);
            }
        }
        finally
        {
            foreach (var reader in readers)
            {
                reader?.Dispose();
            }
            Array.Clear(buffers);
            NativeHeap.Trim();
            if (own)
            {
                progress.End(cancellationToken.IsCancellationRequested ? ScanPhases.Cancelled : ScanPhases.Done);
            }
            if ((found > 0 || upcs > 0) && library.LookupIsbnMetadata)
            {
                // the new ISBNs and UPCs can be looked up
                queue.Enqueue(new LookupIsbnTask(libraryId));
            }
            if (done > 0)
            {
                logger.LogInformation("Read the imprint pages of {Done} books of library {Library} in {Seconds:0.0} s: {Pages} text pages read, {Found} ISBNs and {Upcs} issue UPCs found",
                    done, library.Name, watch.Elapsed.TotalSeconds, textPages, found, upcs);
            }
        }
    }

    /// <summary>
    /// Forgets the stored search of a book and queues its library's search, which reads the book again (docs/ocr.md, "A book's
    /// search"). False when the library does not search with OCR, the OCR cannot run here, or the book has an ISBN of its own (from
    /// its file, its barcode, a user or the OCR), which a search would not replace.
    /// </summary>
    public async Task<bool> ReadAgainAsync(Book book, CancellationToken cancellationToken)
    {
        var library = await libraries.GetAsync(book.LibraryId, LibraryAccess.All, cancellationToken);
        if (library is not { Unavailable: false, ImportOcrIsbn: true } || !engine.IsAvailable
            || !(book.Metadata.Isbn.Length == 0 || book.Metadata.IsbnSource == IsbnSources.Matched) || book.Metadata.IsbnLock)
        {
            return false;
        }
        // forgotten first: the library's run, which may reach the book meanwhile, reads it too, and the page shows no old result
        await ocr.ForgetAsync(book.Id, cancellationToken);
        // nor does the record of an identification file put the old result back
        await knownResults.ForgetAsync(book.Id, cancellationToken);
        queue.Enqueue(new ReadBookIsbnTextTask(book.LibraryId, book.Id));
        return true;
    }

    /// <summary>
    /// Reads the imprint pages of one comic a person asked about (<see cref="ReadBookIsbnTextTask"/>), at once and beside whatever
    /// runs: with models and a pixel buffer of its own (the pages still take turns with the library's run, see <see cref="TextSearch"/>)
    /// and without waiting for conversions, readers or the comic's barcode search. Its result is stored like the run's (an ISBN only
    /// while the comic has none of its own, see <see cref="IOcrRepository.SaveAsync"/>).
    /// </summary>
    public async Task ReadBookAsync(string libraryId, string bookId, CancellationToken cancellationToken)
    {
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken);
        if (library is not { Unavailable: false, ImportOcrIsbn: true } || !engine.IsAvailable)
        {
            return;
        }
        ITextReader reader;
        try
        {
            reader = await background.Run(engine.Load, cancellationToken);
        }
        catch (InvalidDataException exception)
        {
            logger.LogError("The OCR models could not be loaded: {Reason}", exception.Message);
            return;
        }
        byte[]? own = null;
        byte[] Buffer(int length) => own is not null && own.Length >= length ? own : own = new byte[length];
        try
        {
            var order = await PageOrderAsync(libraryId, cancellationToken);
            var known = new KnownUpcs(await ocr.KnownUpcsAsync(libraryId, cancellationToken));
            var (isbn, upc, _) = await ScanAsync(reader, library, bookId, order, cancellationToken, known, Buffer);
            logger.LogInformation("Read the imprint pages of book {BookId} again by OCR: {Result}", bookId, isbn ? "ISBN found" : upc ? "issue UPC found" : "no ISBN");
            if ((isbn || upc) && library.LookupIsbnMetadata)
            {
                queue.Enqueue(new LookupIsbnTask(libraryId));
            }
        }
        finally
        {
            reader.Dispose();
            NativeHeap.Trim();
        }
    }

    /// <summary>The order the library's imprint page candidates are tried in (<see cref="ImprintPageOrder"/>)</summary>
    public async Task<ImprintPageOrder> PageOrderAsync(string libraryId, CancellationToken cancellationToken) =>
        ImprintPageOrder.From(await ocr.FoundPagesAsync(libraryId, cancellationToken));

    /// <summary>What the library's stored searches cost so far, per result (docs/ocr.md, "What it costs")</summary>
    public Task<List<OcrTimes>> TimesAsync(string libraryId, CancellationToken cancellationToken) => ocr.TimesAsync(libraryId, cancellationToken);

    /// <summary>
    /// The books of a library that need the search, the ones most likely to hold a code first (the ones of series where a code was
    /// found), so a long run finds most early
    /// </summary>
    internal async Task<IBookQueue> PendingAsync(string libraryId, CancellationToken cancellationToken) =>
        new EvidenceOrder(await ocr.ListPendingAsync(libraryId, ImprintPages.Version, barcodeReader.Version, cancellationToken));

    /// <summary>
    /// Searches one book and stores the result: whether the book got an ISBN, whether, without one, a UPC with its add-on was read
    /// (<see cref="IssueCodes"/>, for the lookup), and the text pages read
    /// </summary>
    /// <remarks><paramref name="buffer"/>: the pixel buffer of the caller, at least as many bytes as asked for (null: a new one per
    /// page); never shared by two searches that run at the same time. <paramref name="store"/> false (an identification test): the
    /// book is read as if no search had kept anything of it, and nothing is stored; the result says what would have been found</remarks>
    internal async Task<(bool Isbn, bool Upc, int TextPages)> ScanAsync(ITextReader reader, Library library, string bookId, ImprintPageOrder order,
        CancellationToken cancellationToken, KnownUpcs? known = null, Func<int, byte[]>? buffer = null, bool store = true)
    {
        if (await books.GetFileInfoAsync(bookId, LibraryAccess.System, cancellationToken) is not { MediaStatus: "READY", PageCount: > 0 } info
            || LibraryRoots.ResolveBookPath(info.Url, library) is not { } path || !File.Exists(path)
            || await books.GetPageInfosAsync(bookId, LibraryAccess.System, cancellationToken) is not { Count: > 0 } pageList)
        {
            // gone or changed meanwhile: the next scan sees it
            return (false, false, 0);
        }
        var input = await InputAsync(info, pageList, order, known, store, cancellationToken);
        var book = new ReadableBook(info, path);
        var wanted = TextSearch.Pages(input);
        await using var source = pageFiles.Open(book, pageList, wanted);
        var cached = archives.Contains(book.Path);
        // a place of its own in the archive cache while the book is searched (several are at the same time)
        using var place = archives.ReserveForBackgroundWork();
        OcrScan scan;
        try
        {
            scan = await search.SearchAsync(reader, input, source, buffer ?? (static length => new byte[length]), cancellationToken);
        }
        finally
        {
            if (!cached && wanted.Count > 0)
            {
                // the archive cache is for readers: an archive opened only for this search is closed again right away, and the
                // file leaves the operating system's cache (a search that takes every page from what was kept opens nothing)
                archives.ReleaseAfterBackgroundWork(book.Path);
            }
        }
        if (!store)
        {
            return (scan.Isbn is not null, scan.Isbn is null && scan.IsIssueUpc, scan.Pages);
        }
        var (isbn, upc) = await StoreAsync(info, scan, input.Kept.Count > 0, known, cancellationToken);
        return (isbn, upc, scan.Pages);
    }

    /// <summary>What the search of a book starts from; <paramref name="kept"/> false: as if no search had kept anything of it</summary>
    internal async Task<TextSearchBook> InputAsync(BookFileInfo info, IReadOnlyList<BookPageInfo> pageList, ImprintPageOrder order, KnownUpcs? known, bool kept,
        CancellationToken cancellationToken) =>
        new(info.Id, pageList.Select(page => page.Shape).ToList(), order, Math.Max(1, options.Ocr.MaxTextPages))
        {
            Kept = kept
                ? await ocr.GetPagesAsync(info.Id, info.FileSize, info.FileLastModified, ImprintPages.ReadVersion, TextPage.Version, cancellationToken)
                : new Dictionary<int, OcrPageText>(),
            UnreadBarcodePage = await barcodes.GetUnreadPageAsync(info.Id, info.FileSize, info.FileLastModified, cancellationToken),
            HasBarcode = await barcodes.GetFoundAsync(info.Id, cancellationToken) is not null,
            Known = known,
        };

    /// <summary>
    /// Stores what a search of the file state <paramref name="info"/> found; <paramref name="usedKept"/>: it built on pages earlier
    /// searches kept. Whether the book got an ISBN, and whether, without one, a UPC for the lookup.
    /// </summary>
    internal async Task<(bool Isbn, bool Upc)> StoreAsync(BookFileInfo info, OcrScan scan, bool usedKept, KnownUpcs? known, CancellationToken cancellationToken)
    {
        if (usedKept)
        {
            // it adds its time to theirs: "What the OCR costs" stays what the book cost in all
            var before = (await ocr.GetAsync(info.Id, cancellationToken, info.FileSize, info.FileLastModified))?.Seconds ?? 0;
            scan = scan with { Seconds = scan.Seconds + before };
        }
        if (scan.Code is { Length: > 13 } code)
        {
            // the next issues of the series can be completed from it
            known?.Add(code[..13]);
        }
        var stored = await ocr.SaveAsync(info.Id, info.FileSize, info.FileLastModified, ImprintPages.Version, scan, cancellationToken);
        return (stored, !stored && scan.Isbn is null && scan.IsIssueUpc);
    }

    /// <summary>
    /// Searches the imprint pages and the back cover of an archive that is no book yet (a file of an import folder, converted to CBZ
    /// when it needed converting) for an ISBN, like <see cref="ScanAsync"/> searches a book's; nothing is stored. Null when none is
    /// found or the OCR is not available here. Loads the OCR models for the call (a few hundred MB while it runs).
    /// </summary>
    public async Task<string?> FindIsbnAsync(string path, BookFormat format, IReadOnlyList<BookPage> pageList, ImprintPageOrder order,
        CancellationToken cancellationToken)
    {
        if (!engine.IsAvailable || pageList.Count == 0)
        {
            return null;
        }
        ITextReader reader;
        try
        {
            reader = await background.Run(engine.Load, cancellationToken);
        }
        catch (InvalidDataException exception)
        {
            logger.LogError("The OCR models could not be loaded: {Reason}", exception.Message);
            return null;
        }
        // its own buffer: the library's search may run at the same time
        byte[]? own = null;
        byte[] Buffer(int length) => own is not null && own.Length >= length ? own : own = new byte[length];
        try
        {
            using var archive = comicFiles.Open(path, null, format);
            async Task<List<TextLine>?> ReadAsync(BookPage page, bool textOnly)
            {
                if (archive.FindEntry(page.FileName) is not { } entry)
                {
                    return null;
                }
                await using var bytes = new PooledBufferStream();
                await using (var input = archive.OpenEntry(entry))
                {
                    await input.CopyToAsync(bytes, cancellationToken);
                }
                bytes.Position = 0;
                return await search.ReadTextAsync(reader, bytes, textOnly, Buffer, TextLook.Page, cancellationToken);
            }
            var maxTextPages = Math.Max(1, options.Ocr.MaxTextPages);
            var textPages = 0;
            foreach (var (number, backCover) in order.Plan(pageList.Select(entry => entry.Shape).ToList()))
            {
                if (!backCover && textPages >= maxTextPages)
                {
                    continue;
                }
                if (await ReadAsync(pageList[number - 1], textOnly: !backCover) is not { } lines)
                {
                    continue;
                }
                if (IsbnText.Find(lines.Select(line => line.Text), backCover) is { } isbn)
                {
                    return isbn.Isbn;
                }
                if (!backCover)
                {
                    textPages++;
                }
            }
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogDebug("The imprint pages of {Path} could not be searched for an ISBN: {Reason}", path, exception.Message);
            return null;
        }
        finally
        {
            reader.Dispose();
            NativeHeap.Trim();
        }
    }

    /// <summary>This search as a task, for <see cref="Scanning.TaskQueue.HasWaitingAhead"/> (its order is the same for every library)</summary>
    private static readonly ReadIsbnTextTask Self = new(string.Empty);

    /// <summary>Queues the task again (it runs when nothing else waits)</summary>
    private void Yield(string libraryId) => queue.GiveWay(new ReadIsbnTextTask(libraryId));
}
