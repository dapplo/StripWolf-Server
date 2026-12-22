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
    PageReader pages,
    ArchiveCache archives,
    PdfPages pdfPages,
    IPdfRenderer pdf,
    IImageProcessor images,
    TaskQueue queue,
    ScanProgressTracker progressTracker,
    BookSearchRunner runner,
    IdentificationWorkers workers,
    BookReadAhead readAhead,
    KnownIdentificationService knownResults,
    BackgroundThreads background,
    StripWolfOptions options,
    TimeProvider clock,
    ILogger<OcrService> logger)
{
    /// <summary>The page is decoded for the OCR while its longer edge stays at least this long (the detection reads it at 1600)</summary>
    internal const int OcrLongEdge = 1600;

    /// <summary>Long edge of a PDF page rendered for the search (a PDF without a converted CBZ)</summary>
    private const int PdfRenderLongEdge = 2000;

    /// <summary>
    /// As many pages read by OCR at a time as the library's search reads books (<see cref="IdentificationWorkers.OcrBooks"/>),
    /// whoever reads them: the search, and an import or an upload identifying a new file (<see cref="FindIsbnAsync"/>) at the same
    /// time take turns per page, so their working memory (about 150 MB a page) adds up to no more than the setting allows
    /// </summary>
    private readonly PriorityGate _recognition = new(() => workers.OcrBooks, reservedSlots: 0);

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
        if (!await runner.WaitForConversionsAsync(Self, cancellationToken))
        {
            Yield(libraryId);
            return;
        }
        // the books most likely to hold a code first (the ones of series where a code was found), so a long run finds most early
        var pending = new EvidenceOrder(await ocr.ListPendingAsync(libraryId, ImprintPages.Version, barcodeReader.Version, cancellationToken));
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
            var finished = await runner.RunAsync(Self, pending, count, () => workers.OcrBooks, async (worker, bookId, token) =>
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
    /// runs: with models and a pixel buffer of its own (the pages still take turns with the library's run, see <see cref="_recognition"/>)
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
    /// Searches one book and stores the result: whether the book got an ISBN, whether, without one, a UPC with its add-on was read
    /// (<see cref="IssueCodes"/>, for the lookup), and the text pages read
    /// </summary>
    /// <remarks><paramref name="buffer"/>: the pixel buffer of the caller, at least as many bytes as asked for (null: a new one per
    /// page); never shared by two searches that run at the same time. <paramref name="store"/> false (an identification test): the
    /// book is read as if no search had kept anything of it, and nothing is stored; the result says what would have been found</remarks>
    internal async Task<(bool Isbn, bool Upc, int TextPages)> ScanAsync(ITextReader reader, Library library, string bookId, ImprintPageOrder order,
        CancellationToken cancellationToken, KnownUpcs? known = null, Func<int, byte[]>? buffer = null, bool store = true)
    {
        buffer ??= static length => new byte[length];
        if (await books.GetFileInfoAsync(bookId, LibraryAccess.System, cancellationToken) is not { MediaStatus: "READY", PageCount: > 0 } info
            || LibraryRoots.ResolveBookPath(info.Url, library) is not { } path || !File.Exists(path)
            || await books.GetPageInfosAsync(bookId, LibraryAccess.System, cancellationToken) is not { Count: > 0 } pageList)
        {
            // gone or changed meanwhile: the next scan sees it
            return (false, false, 0);
        }
        var book = new ReadableBook(info, path);
        var watch = Stopwatch.StartNew();
        var maxTextPages = Math.Max(1, options.Ocr.MaxTextPages);
        var textPages = 0;
        var failed = false;
        // what was read and what could not be, kept with the result (shown on the book page)
        List<int> readPages = [], failedPages = [];
        OcrScan? result = null;
        var shapes = pageList.ConvertAll(entry => entry.Shape);
        // the barcode numbers are only taken on the pages a barcode is printed on
        var codePages = BarcodePages.Candidates(shapes);
        IssueCodeInText? code = null;
        int? codePage = null;
        void TakeCode(IReadOnlyList<string> lines, int number)
        {
            if (code?.AddOn is null && codePages.Contains(number) && IssueCodeText.Find(lines, known is null ? null : known.Complete) is { } read
                && (code is null || read.AddOn is not null))
            {
                code = read;
                codePage = number;
            }
        }
        OcrScan? Found(IReadOnlyList<string> lines, bool backCover, int number) =>
            IsbnText.Ranked(lines, backCover) is [var isbn, ..] ranked
                ? new OcrScan(OcrResults.Found, isbn.Isbn, number, isbn.Line, textPages, watch.Elapsed.TotalSeconds)
                {
                    // the others too (a digital album prints its print edition's): the lookup tries each, the duplicates match them
                    Isbns = ranked.ConvertAll(found => found.Isbn),
                }
                : null;
        // what earlier searches of this file kept: a page read before gives its lines again, a page turned down is not tested again
        // (docs/ocr.md, "What is kept"); so a search by a new version reads only what no search read before
        var kept = store
            ? await ocr.GetPagesAsync(bookId, info.FileSize, info.FileLastModified, ImprintPages.ReadVersion, TextPage.Version, cancellationToken)
            : new Dictionary<int, OcrPageText>();
        List<OcrPageText> learned = [];
        // a solid archive is read once for the pages at its front and once for the ones at its back, not once per page: the
        // pages of the plan no earlier search kept, and the front cover
        var plan = order.Plan(shapes);
        // a barcode the barcode search saw but could not read: its digits are read first, from close up (docs/ocr.md, "Close-up of a barcode")
        var unread = await barcodes.GetUnreadPageAsync(bookId, info.FileSize, info.FileLastModified, cancellationToken) is { } seen && seen <= pageList.Count
            ? pageList[seen - 1]
            : null;
        await using var ahead = pages.Ahead(book, [.. plan
            .Where(planned => !kept.TryGetValue(planned.Page, out var known) || (known.Lines is null && planned.BackCover))
            .Select(planned => pageList[planned.Page - 1])
            .Concat(pageList.Count > 1 && !(kept.TryGetValue(1, out var cover) && cover.Lines is not null) ? [pageList[0]] : [])
            .Concat(unread is null ? [] : [unread]).DistinctBy(page => page.Number)]);
        async Task<IReadOnlyList<string>?> LinesAsync(BookPageInfo page, bool textOnly, TextLook? look = null)
        {
            if (kept.TryGetValue(page.Number, out var known))
            {
                if (known.Lines is not null)
                {
                    return known.Lines;
                }
                if (textOnly)
                {
                    return null;
                }
            }
            var read = await ReadTextAsync(reader, book, page, buffer, cancellationToken, textOnly, look ?? (codePages.Contains(page.Number) ? TextLook.AddOns : TextLook.Page), ahead);
            var lines = read?.ConvertAll(line => line.Text);
            learned.Add(new OcrPageText(page.Number, lines is null ? TextPage.Version : ImprintPages.ReadVersion, lines));
            return lines;
        }
        var cached = archives.Contains(book.Path);
        // a place of its own in the archive cache while the book is searched (several are at the same time)
        using var place = archives.ReserveForBackgroundWork();
        try
        {
            if (unread is not null)
            {
                try
                {
                    if (await ReadTextAsync(reader, book, unread, buffer, cancellationToken, textOnly: false, TextLook.CloseUp, ahead) is { } read)
                    {
                        var lines = read.ConvertAll(line => line.Text);
                        readPages.Add(unread.Number);
                        if (Found(lines, backCover: true, unread.Number) is { } found)
                        {
                            result = found;
                        }
                        else
                        {
                            TakeCode(lines, unread.Number);
                        }
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogDebug("The barcode on page {Page} of book {BookId} could not be read as text: {Reason}", unread.Number, bookId, exception.Message);
                    failedPages.Add(unread.Number);
                }
            }
            // an ISBN, or an issue of a periodical, which has no ISBN to look for: nothing more to read
            foreach (var (number, backCover) in result is null && code?.AddOn is null ? plan : [])
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!backCover && textPages >= maxTextPages)
                {
                    // enough text pages read; the back cover may still come
                    continue;
                }
                var page = pageList[number - 1];
                try
                {
                    // the back cover: a picture, so read as a whole, and its numbers under the barcode (an ISBN-10 with hyphens counts)
                    if (await LinesAsync(page, textOnly: !backCover) is not { } lines)
                    {
                        continue;
                    }
                    readPages.Add(page.Number);
                    if (!backCover)
                    {
                        textPages++;
                    }
                    if (Found(lines, backCover, page.Number) is { } found)
                    {
                        result = found;
                        break;
                    }
                    TakeCode(lines, page.Number);
                    if (code?.AddOn is not null)
                    {
                        // an issue of a periodical: it has no ISBN to look for
                        break;
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogDebug("Page {Page} of book {BookId} could not be searched for an ISBN: {Reason}", page.Number, bookId, exception.Message);
                    failed = true;
                    failedPages.Add(page.Number);
                }
            }
            // the front cover, last and as a whole: where US comics print their UPC, when the barcode search found no barcode at all
            // (it reads the front cover too, and a barcode it read is better than its digits read as text); a cover with nothing that
            // looks like a barcode has no such digits and is not read
            if (result is null && code?.AddOn is null && pageList.Count > 1 && await barcodes.GetFoundAsync(bookId, cancellationToken) is null)
            {
                try
                {
                    if (await LinesAsync(pageList[0], textOnly: false, TextLook.FrontCover) is { } lines)
                    {
                        readPages.Add(1);
                        TakeCode(lines, 1);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogDebug("The front cover of book {BookId} could not be searched for a barcode number: {Reason}", bookId, exception.Message);
                    failedPages.Add(1);
                }
            }
        }
        finally
        {
            if (!cached && (learned.Count > 0 || failedPages.Count > 0))
            {
                // the archive cache is for readers: an archive opened only for this search is closed again right away, and the
                // file leaves the operating system's cache (a search that took every page from what was kept opened nothing)
                archives.ReleaseAfterBackgroundWork(book.Path);
            }
        }
        result ??= new OcrScan(textPages > 0 ? OcrResults.None : failed ? OcrResults.Failed : OcrResults.NoTextPage, null, null, null, textPages,
            watch.Elapsed.TotalSeconds);
        // a search that builds on what earlier ones kept adds its time to theirs: "What the OCR costs" stays what the book cost in all
        var before = kept.Count > 0 ? (await ocr.GetAsync(bookId, cancellationToken, info.FileSize, info.FileLastModified))?.Seconds ?? 0 : 0;
        result = result with
        {
            Seconds = result.Seconds + before,
            Code = code?.Stored,
            CodePage = code is null ? null : codePage,
            ReadPages = [.. readPages.Distinct()],
            FailedPages = failedPages,
            PageTexts = learned,
        };
        if (!store)
        {
            return (result.Isbn is not null, result.Isbn is null && code is not null && IssueCodes.IsUpc(Gtin.DuplicateKey(code.Stored)), textPages);
        }
        if (code?.AddOn is not null)
        {
            // the next issues of the series can be completed from it
            known?.Add(code.Code);
        }
        var stored = await ocr.SaveAsync(bookId, info.FileSize, info.FileLastModified, ImprintPages.Version, result, cancellationToken);
        var upc = !stored && result.Isbn is null && code is not null && IssueCodes.IsUpc(Gtin.DuplicateKey(code.Stored));
        return (stored, upc, textPages);
    }

    /// <summary>The lines of a page of text only, read by OCR; null when the page is not one (<paramref name="textOnly"/> false: any page)</summary>
    /// <remarks>A close-up gives null when it shows no number, a front cover when it shows no barcode</remarks>
    private async Task<List<TextLine>?> ReadTextAsync(ITextReader reader, ReadableBook book, BookPageInfo page, Func<int, byte[]> buffer,
        CancellationToken cancellationToken, bool textOnly = true, TextLook look = TextLook.Page, PagesAhead? ahead = null)
    {
        if (PdfPages.IsPdf(book.Info))
        {
            await using (var converted = await pdfPages.ReadConvertedAsync(book, page.Number, cancellationToken))
            {
                if (converted is not null)
                {
                    return await ReadTextAsync(reader, converted, cancellationToken, textOnly, buffer, look);
                }
            }
            using var image = await pdf.GetPageImageAsync(book.Path, page.Number - 1, PdfRenderLongEdge, PdfPriority.Bulk, cancellationToken);
            if (image.IsJpeg)
            {
                await using var jpeg = new PooledBufferStream();
                jpeg.Write(image.Jpeg.Span);
                jpeg.Position = 0;
                return await ReadTextAsync(reader, jpeg, cancellationToken, textOnly, buffer, look);
            }
            var textPage = await background.Run(() =>
            {
                var grey = ImprintPages.FromPixels(image.Pixels.Span, image.Width, image.Height, image.BytesPerPixel, buffer(image.Width * image.Height));
                return !textOnly || TextPage.IsText(ImprintPages.Reduce(grey, TextPage.MinLongEdge)) ? ImprintPages.Reduce(grey, OcrLongEdge) : (LuminanceImage?)null;
            }, cancellationToken);
            return textPage is { } text ? await RecognizeAsync(reader, text, look, cancellationToken) : null;
        }
        await using var bytes = await pages.ReadPageAsync(book, page, cancellationToken, ahead);
        return await ReadTextAsync(reader, bytes, cancellationToken, textOnly, buffer, look);
    }

    /// <summary>
    /// The lines of an encoded page of text only; null when the page is not one (decoded small first, large only for the OCR;
    /// <paramref name="textOnly"/> false: any page, decoded once)
    /// </summary>
    private async Task<List<TextLine>?> ReadTextAsync(ITextReader reader, Stream page, CancellationToken cancellationToken, bool textOnly = true,
        Func<int, byte[]>? buffer = null, TextLook look = TextLook.Page)
    {
        buffer ??= static length => new byte[length];
        if (textOnly)
        {
            var start = page.CanSeek ? page.Position : 0;
            var isText = await images.ReadLuminanceAsync(page, TextPage.MinLongEdge, TextPage.IsText, cancellationToken, WorkPriority.Background);
            if (!isText)
            {
                return null;
            }
            if (!page.CanSeek)
            {
                throw new InvalidOperationException("The page cannot be read twice.");
            }
            page.Position = start;
        }
        // the decoder's buffer is reused for the next page: the pixels are copied out for the OCR, which runs outside the image slot
        var grey = await images.ReadLuminanceAsync(page, OcrLongEdge,
            image =>
            {
                var length = image.Width * image.Height;
                var pixels = buffer(length);
                image.Pixels.AsSpan(0, length).CopyTo(pixels);
                return new LuminanceImage(pixels, image.Width, image.Height);
            }, cancellationToken, WorkPriority.Background);
        return await RecognizeAsync(reader, grey, look, cancellationToken);
    }

    /// <summary>The lines of a decoded page, read on a background thread, as many pages at a time as <see cref="_recognition"/> lets in</summary>
    private async Task<List<TextLine>?> RecognizeAsync(ITextReader reader, LuminanceImage page, TextLook look, CancellationToken cancellationToken)
    {
        using var turn = await _recognition.EnterAsync(WorkPriority.Background, cancellationToken);
        return await background.Run(() => Read(reader, page, look, cancellationToken), cancellationToken);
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
                return await ReadTextAsync(reader, bytes, cancellationToken, textOnly, Buffer);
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

    /// <summary>The lines of a page</summary>
    private static List<TextLine>? Read(ITextReader reader, LuminanceImage page, TextLook look, CancellationToken cancellationToken) => look switch
    {
        TextLook.CloseUp => BarcodeCloseUp.Read(reader, page, cancellationToken),
        TextLook.FrontCover when !BarcodeBox.MayShow(page) => null,
        TextLook.AddOns or TextLook.FrontCover => IssueCodeZoom.Read(reader, page, cancellationToken),
        _ => reader.Read(page, out _, cancellationToken),
    };

    /// <summary>How a page is read</summary>
    private enum TextLook
    {
        /// <summary>The page as a whole</summary>
        Page,

        /// <summary>The page as a whole, and an add-on without its code from closer (<see cref="IssueCodeZoom"/>): a page a barcode may be printed on</summary>
        AddOns,

        /// <summary>Like <see cref="AddOns"/>, but not at all when nothing on the page looks like a barcode (<see cref="BarcodeBox.MayShow"/>)</summary>
        FrontCover,

        /// <summary>Only the barcode on it, from close up (<see cref="BarcodeCloseUp"/>)</summary>
        CloseUp,
    }

    /// <summary>This search as a task, for <see cref="Scanning.TaskQueue.HasWaitingAhead"/> (its order is the same for every library)</summary>
    private static readonly ReadIsbnTextTask Self = new(string.Empty);

    /// <summary>Queues the task again (it runs when nothing else waits)</summary>
    private void Yield(string libraryId) => queue.GiveWay(new ReadIsbnTextTask(libraryId));
}
