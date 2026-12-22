using System.Diagnostics;

namespace StripWolf.Server.Application.Barcodes;

/// <summary>
/// Reads the EAN-13 barcode on the back cover, else the front cover or the indicia pages (<see cref="BarcodePages"/>) of books without an ISBN (library option <c>importBarcodeIsbn</c>, Komga's name) and
/// stores a valid ISBN found there as the book's ISBN with the source <c>BARCODE</c> (docs/architecture.md, "Barcodes").
/// <para>
/// Cheap and last: it runs as a task of the lowest priority (<see cref="ReadBarcodesTask"/>), queued when an analysis of the library
/// ended and at startup, so after the scan, the covers, hashing and the conversion queueing; it waits while conversions run, gives
/// way (queues itself again) as soon as another task is queued, and pauses between books while someone reads (at most
/// <see cref="BookSearchRunner.MaxReaderPause"/> per book, see <see cref="BookSearchRunner"/>). Several books at the same time
/// (<see cref="IdentificationWorkers.Books"/>, the server's identification speed), one while someone reads; the page is decoded as
/// greyscale, reduced by halves to about <see cref="IBarcodeReader.MinLongEdge"/> pixels, on the background threads through the
/// image slots (readers first).
/// </para>
/// <para>
/// Resumable: each scanned book gets a row in <c>book_barcode</c> with the file state and the reader version, so a cancelled or
/// interrupted run continues with the books not done, and an unchanged book is never read twice (unless nothing was found and
/// <see cref="IBarcodeReader.Version"/> grew).
/// </para>
/// </summary>
public sealed class BarcodeService(
    IBarcodeReader barcodeReader,
    ILibraryRepository libraries,
    IBookRepository books,
    IBarcodeRepository barcodes,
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
    KnownIdentificationService known,
    BackgroundThreads background,
    TimeProvider clock,
    ILogger<BarcodeService> logger)
{
    /// <summary>Long edge of a PDF page rendered for the search (a PDF without a converted CBZ)</summary>
    private const int PdfRenderLongEdge = 1600;

    /// <summary>
    /// Whether a run would find books to search (<see cref="Scanning.UnfinishedWork"/>). Like a run that finds none, it shows the
    /// library's whole stored search on its last task when there is nothing to search (deleted books leave the counts).
    /// </summary>
    public async Task<bool> HasWorkAsync(Library library, CancellationToken cancellationToken)
    {
        if (library is not { Unavailable: false, ImportBarcodeIsbn: true })
        {
            return false;
        }
        if ((await barcodes.ListPendingAsync(library.Id, barcodeReader.Version, cancellationToken)).Count > 0)
        {
            return true;
        }
        if (progressTracker.Find(library.Id) is { } current)
        {
            current.BarcodesStarted(await barcodes.CountAsync(library.Id, barcodeReader.Version, cancellationToken));
        }
        return false;
    }

    /// <summary>
    /// Searches the covers of the library's books that need it, <see cref="IdentificationWorkers.Books"/> at the same time. Returns
    /// early (and queues the task again) when other work is queued or that number changed; the books done so far keep their result.
    /// </summary>
    public async Task RunAsync(string libraryId, CancellationToken cancellationToken)
    {
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken);
        if (library is not { Unavailable: false, ImportBarcodeIsbn: true })
        {
            return;
        }
        // books whose file has results from an identification file take them over first: those need no reading (and no waiting)
        await known.ApplyAsync(library, cancellationToken);
        if (!await runner.WaitForConversionsAsync(Self, cancellationToken))
        {
            Yield(libraryId);
            return;
        }
        var pending = await barcodes.ListPendingAsync(libraryId, barcodeReader.Version, cancellationToken);
        // counted with the library's last task (like its conversions, also after it ended), else as a task of its own; the counts
        // are the library's whole stored search, so books searched before (moved ones too) stay counted and deleted ones leave
        var current = progressTracker.Find(libraryId);
        if (pending.Count == 0)
        {
            current?.BarcodesStarted(await barcodes.CountAsync(libraryId, barcodeReader.Version, cancellationToken));
            return;
        }
        var own = current is null;
        var progress = current ?? progressTracker.Start(libraryId, ScanKinds.Barcodes, 1, ScanPhases.Analyzing);
        progress.BarcodesStarted(await barcodes.CountAsync(libraryId, barcodeReader.Version, cancellationToken));
        var count = workers.Books;
        logger.LogInformation("Reading the barcodes of {Count} books of library {Library}, {Workers} at the same time", pending.Count, library.Name, count);
        var lookupBatch = new IsbnLookupBatch();
        var watch = Stopwatch.StartNew();
        int done = 0, found = 0, upcs = 0;
        // every book read ahead leaves the file cache again, searched or not
        using var booksAhead = readAhead.Begin(library, count);
        try
        {
            var finished = await runner.RunAsync(Self, pending, count, () => workers.Books, async (_, bookId, token) =>
            {
                bool isbn, upc;
                try
                {
                    (isbn, upc) = await ScanAsync(library, bookId, token);
                }
                finally
                {
                    booksAhead.Done(bookId);
                }
                Interlocked.Increment(ref done);
                if (isbn)
                {
                    Interlocked.Increment(ref found);
                }
                if (isbn || upc)
                {
                    // an issue UPC is looked up too (Metron, docs/isbn-lookup.md "UPC lookup"; the lookup skips it without an account)
                    if (upc)
                    {
                        Interlocked.Increment(ref upcs);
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
                progress.BarcodeDone(isbn, upc);
            }, cancellationToken, booksAhead.Next);
            if (!finished)
            {
                logger.LogInformation("Reading barcodes of library {Library} paused after {Done} books: other work is queued", library.Name, done);
                Yield(libraryId);
            }
        }
        finally
        {
            if (own)
            {
                progress.End(cancellationToken.IsCancellationRequested ? ScanPhases.Cancelled : ScanPhases.Done);
            }
            if (done > 0 && library.ImportOcrIsbn)
            {
                // the books without a barcode ISBN are the OCR's now (it reads only books searched for a barcode)
                queue.Enqueue(new ReadIsbnTextTask(libraryId));
            }
            if (found + upcs > 0 && library.LookupIsbnMetadata)
            {
                // the new ISBNs (and UPCs) can be looked up
                queue.Enqueue(new LookupIsbnTask(libraryId));
            }
            if (done > 0)
            {
                logger.LogInformation("Read the barcodes of {Done} books of library {Library} in {Seconds:0.0} s: {Found} ISBNs and {Upcs} issue UPCs found",
                    done, library.Name, watch.Elapsed.TotalSeconds, found, upcs);
            }
        }
    }

    /// <summary>
    /// Searches one book's pages (<see cref="BarcodePages"/>: back cover, front cover, the indicia pages) until one has a barcode,
    /// and stores the result: whether the book got an ISBN, and whether, without one, the barcode is an issue UPC (with its 5-digit
    /// add-on: <see cref="IssueCodes"/>) that the lookup can ask Metron about
    /// </summary>
    /// <remarks><paramref name="store"/> false (an identification test): every page is searched as for a book never searched before
    /// and nothing is stored; the result says what would have been found</remarks>
    internal async Task<(bool Isbn, bool Upc)> ScanAsync(Library library, string bookId, CancellationToken cancellationToken, bool store = true)
    {
        if (await books.GetFileInfoAsync(bookId, LibraryAccess.System, cancellationToken) is not { MediaStatus: "READY", PageCount: > 0 } info
            || LibraryRoots.ResolveBookPath(info.Url, library) is not { } path || !File.Exists(path)
            || await books.GetPageInfosAsync(bookId, LibraryAccess.System, cancellationToken) is not { Count: > 0 } pageList)
        {
            // gone or changed meanwhile: the next scan sees it
            return (false, false);
        }
        var candidates = BarcodePages.Candidates(pageList.ConvertAll(entry => entry.Shape));
        var book = new ReadableBook(info, path);
        var cached = archives.Contains(path);
        // a place of its own in the archive cache while the book is searched (several are at the same time)
        using var place = archives.ReserveForBackgroundWork();
        BarcodeResult? barcode = null;
        // the first page that shows a barcode the reader could not read: the OCR reads its digits (docs/ocr.md, "Close-up of a barcode")
        int? unreadPage = null;
        var page = pageList[^1];
        var failed = 0;
        // a solid archive is read once for all its candidate pages, not once per page
        await using var ahead = pages.Ahead(book, [.. candidates.Select(number => pageList[number - 1])]);
        try
        {
            foreach (var number in candidates)
            {
                var candidate = pageList[number - 1];
                try
                {
                    (barcode, var seen) = await ReadAsync(book, candidate, ahead, cancellationToken);
                    if (seen)
                    {
                        unreadPage ??= candidate.Number;
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogDebug("Page {Page} of book {BookId} could not be searched for a barcode: {Reason}", candidate.Number, bookId, exception.Message);
                    failed++;
                    continue;
                }
                if (barcode is not null)
                {
                    page = candidate;
                    break;
                }
            }
        }
        finally
        {
            if (!cached)
            {
                // an archive opened only for these pages is closed again (it would push out a reader's archive and keep the file
                // open for nothing), and nobody reads the book: its file leaves the operating system's cache (a run over the library
                // would fill it)
                archives.ReleaseAfterBackgroundWork(path);
            }
        }
        var result = barcode is not null ? BarcodeResults.Found
            : failed > 0 && failed == candidates.Count ? BarcodeResults.Failed
            : BarcodeResults.None;
        if (!store)
        {
            return (barcode?.Isbn is not null, barcode is { Isbn: null } && IssueCodes.IsUpc(Gtin.DuplicateKey(barcode.Stored)));
        }
        var isbn = await barcodes.SaveAsync(bookId, info.FileSize, info.FileLastModified, barcodeReader.Version, result, barcode?.Stored, page.Number, barcode?.Isbn,
            barcode is null ? unreadPage : null, cancellationToken);
        return (isbn, !isbn && barcode is not null && IssueCodes.IsUpc(Gtin.DuplicateKey(barcode.Stored)));
    }

    /// <summary>The barcode of a decoded page, or whether it shows one that could not be read</summary>
    private (BarcodeResult? Barcode, bool Seen) Search(LuminanceImage page) =>
        barcodeReader.Find(page) is { } barcode ? (barcode, false) : (null, BarcodeBox.Find(page) is not null);

    /// <summary>
    /// The barcode of a page, or whether it shows one that could not be read: a PDF page from its converted CBZ or rendered (not
    /// cached), any other page from the archive
    /// </summary>
    private async Task<(BarcodeResult? Barcode, bool Seen)> ReadAsync(ReadableBook book, BookPageInfo page, PagesAhead? ahead, CancellationToken cancellationToken)
    {
        if (PdfPages.IsPdf(book.Info))
        {
            await using (var converted = await pdfPages.ReadConvertedAsync(book, page.Number, cancellationToken))
            {
                if (converted is not null)
                {
                    return await images.ReadLuminanceAsync(converted, barcodeReader.MinLongEdge, Search, cancellationToken, WorkPriority.Background);
                }
            }
            using var image = await pdf.GetPageImageAsync(book.Path, page.Number - 1, PdfRenderLongEdge, PdfPriority.Bulk, cancellationToken);
            if (image.IsJpeg)
            {
                // copied into pooled blocks, not into one array on the large object heap
                await using var jpeg = new PooledBufferStream();
                jpeg.Write(image.Jpeg.Span);
                jpeg.Position = 0;
                return await images.ReadLuminanceAsync(jpeg, barcodeReader.MinLongEdge, Search, cancellationToken, WorkPriority.Background);
            }
            return (await background.Run(() => barcodeReader.FindInPixels(image.Pixels.Span, image.Width, image.Height, image.BytesPerPixel), cancellationToken), false);
        }
        // an archive opened for this is closed by the caller once the book's pages are searched
        await using (var bytes = await pages.ReadPageAsync(book, page, cancellationToken, ahead))
        {
            return await images.ReadLuminanceAsync(bytes, barcodeReader.MinLongEdge, Search, cancellationToken, WorkPriority.Background);
        }
    }

    /// <summary>This search as a task, for <see cref="Scanning.TaskQueue.HasWaitingAhead"/> (its order is the same for every library)</summary>
    private static readonly ReadBarcodesTask Self = new(string.Empty);

    /// <summary>Queues the task again (it runs when nothing else waits)</summary>
    private void Yield(string libraryId) => queue.GiveWay(new ReadBarcodesTask(libraryId));
}
