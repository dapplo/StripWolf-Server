using System.Diagnostics;

namespace StripWolf.Server.Application.Ocr;

/// <summary>
/// Reads the ISBN printed on the imprint page of books that still have none after the barcode search (library option
/// <c>importOcrIsbn</c>, docs/ocr.md) and stores it as the book's ISBN with the source <c>OCR</c>.
/// <para>
/// Which pages: the front and back pages of <see cref="ImprintPages.Candidates"/>, each first decoded small and tested by
/// <see cref="TextPage"/> (a page of text only, no panels); only such pages are read by OCR, at most
/// <see cref="OcrSettings.MaxTextPages"/> per book, and the search stops at the first page with an ISBN (<see cref="IsbnText"/>).
/// Then, when none had one, the back cover (the last page) as a whole, without the text page test: the numbers printed under a
/// barcode that the barcode search could not read.
/// </para>
/// <para>
/// Cheap and last, like the barcode search (<see cref="Barcodes.BarcodeService"/>): a task of the lowest priority
/// (<see cref="ReadIsbnTextTask"/>) that waits while conversions run, gives way as soon as another task is queued, and pauses
/// between books while someone reads. The decoding goes through the image slots (readers first), the OCR runs on one background
/// thread of low priority. The models are loaded for one run and unloaded at its end.
/// </para>
/// <para>
/// Resumable: each searched book gets a row in <c>book_ocr</c> with the file state and the reader version, so an interrupted run
/// continues with the books not done, and an unchanged book is never read twice (unless nothing was found and
/// <see cref="ImprintPages.Version"/> grew).
/// </para>
/// </summary>
public sealed class OcrService(
    ILibraryRepository libraries,
    IBookRepository books,
    IComicFiles comicFiles,
    IOcrRepository ocr,
    IBarcodeReader barcodeReader,
    ITextRecognition engine,
    PageReader pages,
    ArchiveCache archives,
    PdfPages pdfPages,
    IPdfRenderer pdf,
    IImageProcessor images,
    ConversionService conversions,
    TaskQueue queue,
    ScanProgressTracker progressTracker,
    ServerActivity activity,
    BackgroundThreads background,
    StripWolfOptions options,
    TimeProvider clock,
    ILogger<OcrService> logger)
{
    /// <summary>The page is decoded for the OCR while its longer edge stays at least this long (the detection reads it at 1600)</summary>
    internal const int OcrLongEdge = 1600;

    /// <summary>Long edge of a PDF page rendered for the search (a PDF without a converted CBZ)</summary>
    private const int PdfRenderLongEdge = 2000;

    /// <summary>How often a run waiting for conversions checks the queues</summary>
    private static readonly TimeSpan ConversionPoll = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The pixels of the page being read, reused from page to page of a run (one run at a time: the task worker runs one task) and
    /// dropped at its end, instead of a new array of several MB on the large object heap per page
    /// </summary>
    private byte[]? _pixels;

    /// <summary>
    /// Searches the imprint pages of the library's books that need it, one book at a time. Returns early (and queues the task
    /// again) when other work is queued; the books done so far keep their result.
    /// </summary>
    public async Task RunAsync(string libraryId, CancellationToken cancellationToken)
    {
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken);
        if (library is not { Unavailable: false, ImportOcrIsbn: true } || !engine.IsAvailable)
        {
            return;
        }
        if (!await WaitForConversionsAsync(cancellationToken))
        {
            Yield(libraryId);
            return;
        }
        var pending = await ocr.ListPendingAsync(libraryId, ImprintPages.Version, barcodeReader.Version, cancellationToken);
        if (pending.Count == 0)
        {
            // nothing to read: the library's last task still shows where the search stands (deleted books leave the counts)
            progressTracker.Find(libraryId)?.OcrStarted(await ocr.CountAsync(libraryId, ImprintPages.Version, barcodeReader.Version, cancellationToken));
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
        // counted with the library's last task (like its barcodes), else as a task of its own
        var current = progressTracker.Find(libraryId);
        var own = current is null;
        var progress = current ?? progressTracker.Start(libraryId, ScanKinds.Ocr, 1, ScanPhases.Analyzing);
        // the library's whole stored search, like the barcodes
        progress.OcrStarted(await ocr.CountAsync(libraryId, ImprintPages.Version, barcodeReader.Version, cancellationToken));
        // the pages most likely to hold the ISBN first, learned from the library's finds so far
        var order = await PageOrderAsync(libraryId, cancellationToken);
        logger.LogInformation("Reading the imprint pages of {Count} books of library {Library} by OCR ({Order} page order, {Finds} finds)", pending.Count,
            library.Name, order.Learned ? "learned" : "fixed", order.Finds);
        var lookupBatch = new IsbnLookupBatch();
        var watch = Stopwatch.StartNew();
        int done = 0, found = 0, textPages = 0;
        try
        {
            foreach (var bookId in pending)
            {
                if (queue.HasWaitingAhead(Self) || !await WaitForConversionsAsync(cancellationToken) || !await WaitForReadersAsync(cancellationToken))
                {
                    logger.LogInformation("Reading imprint pages of library {Library} paused after {Done} books: other work is queued", library.Name, done);
                    Yield(libraryId);
                    return;
                }
                var (isbn, read) = await ScanAsync(reader, library.Root, bookId, order, cancellationToken);
                done++;
                textPages += read;
                if (isbn)
                {
                    found++;
                    if (library.LookupIsbnMetadata && lookupBatch.Found(clock))
                    {
                        // the ISBNs found so far are looked up now; this search gives way to the lookup and resumes after it
                        queue.Enqueue(new LookupIsbnTask(libraryId));
                    }
                }
                progress.OcrBookDone(isbn);
            }
        }
        finally
        {
            reader.Dispose();
            _pixels = null;
            if (own)
            {
                progress.End(cancellationToken.IsCancellationRequested ? ScanPhases.Cancelled : ScanPhases.Done);
            }
            if (found > 0 && library.LookupIsbnMetadata)
            {
                // the new ISBNs can be looked up
                queue.Enqueue(new LookupIsbnTask(libraryId));
            }
            if (done > 0)
            {
                logger.LogInformation("Read the imprint pages of {Done} books of library {Library} in {Seconds:0.0} s: {Pages} text pages read, {Found} ISBNs found",
                    done, library.Name, watch.Elapsed.TotalSeconds, textPages, found);
            }
        }
    }

    /// <summary>The order the library's imprint page candidates are tried in (<see cref="ImprintPageOrder"/>)</summary>
    public async Task<ImprintPageOrder> PageOrderAsync(string libraryId, CancellationToken cancellationToken) =>
        ImprintPageOrder.From(await ocr.FoundPagesAsync(libraryId, cancellationToken));

    /// <summary>Searches one book and stores the result; true when the book got an ISBN, and the text pages read</summary>
    internal async Task<(bool Isbn, int TextPages)> ScanAsync(ITextReader reader, string root, string bookId, ImprintPageOrder order, CancellationToken cancellationToken)
    {
        if (await books.GetFileInfoAsync(bookId, LibraryAccess.System, cancellationToken) is not { MediaStatus: "READY", PageCount: > 0 } info
            || LibraryRoots.ResolveBookPath(info.Url, root) is not { } path || !File.Exists(path)
            || await books.GetPageInfosAsync(bookId, LibraryAccess.System, cancellationToken) is not { Count: > 0 } pageList)
        {
            // gone or changed meanwhile: the next scan sees it
            return (false, 0);
        }
        var book = new ReadableBook(info, path);
        var watch = Stopwatch.StartNew();
        var maxTextPages = Math.Max(1, options.Ocr.MaxTextPages);
        var textPages = 0;
        var failed = false;
        OcrScan? result = null;
        var cached = archives.Contains(book.Path);
        try
        {
            foreach (var number in order.Candidates(pageList.Count))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = pageList[number - 1];
                try
                {
                    if (await ReadTextAsync(reader, book, page, cancellationToken) is not { } lines)
                    {
                        continue;
                    }
                    textPages++;
                    if (IsbnText.Find(lines.Select(line => line.Text)) is { } isbn)
                    {
                        result = new OcrScan(OcrResults.Found, isbn.Isbn, page.Number, isbn.Line, textPages, watch.Elapsed.TotalSeconds);
                        break;
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogDebug("Page {Page} of book {BookId} could not be searched for an ISBN: {Reason}", page.Number, bookId, exception.Message);
                    failed = true;
                }
                if (textPages >= maxTextPages)
                {
                    break;
                }
            }
            if (result is null && pageList.Count >= 2)
            {
                // the back cover: a picture, so read as a whole, and its numbers under the barcode (an ISBN-10 with hyphens counts)
                cancellationToken.ThrowIfCancellationRequested();
                var page = pageList[^1];
                try
                {
                    if (await ReadTextAsync(reader, book, page, cancellationToken, textOnly: false) is { } lines
                        && IsbnText.Find(lines.Select(line => line.Text), backCover: true) is { } isbn)
                    {
                        result = new OcrScan(OcrResults.Found, isbn.Isbn, page.Number, isbn.Line, textPages, watch.Elapsed.TotalSeconds);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogDebug("The back cover of book {BookId} could not be searched for an ISBN: {Reason}", bookId, exception.Message);
                    failed = true;
                }
            }
        }
        finally
        {
            if (!cached)
            {
                // the archive cache is for readers: an archive opened only for this search is closed again right away, and the
                // file leaves the operating system's cache
                archives.ReleaseAfterBackgroundWork(book.Path);
            }
        }
        result ??= new OcrScan(textPages > 0 ? OcrResults.None : failed ? OcrResults.Failed : OcrResults.NoTextPage, null, null, null, textPages,
            watch.Elapsed.TotalSeconds);
        var stored = await ocr.SaveAsync(bookId, info.FileSize, info.FileLastModified, ImprintPages.Version, result, cancellationToken);
        return (stored, textPages);
    }

    /// <summary>The lines of a page of text only, read by OCR; null when the page is not one (<paramref name="textOnly"/> false: any page)</summary>
    private async Task<List<TextLine>?> ReadTextAsync(ITextReader reader, ReadableBook book, BookPageInfo page, CancellationToken cancellationToken,
        bool textOnly = true)
    {
        if (PdfPages.IsPdf(book.Info))
        {
            await using (var converted = await pdfPages.ReadConvertedAsync(book, page.Number, cancellationToken))
            {
                if (converted is not null)
                {
                    return await ReadTextAsync(reader, converted, cancellationToken, textOnly);
                }
            }
            using var image = await pdf.GetPageImageAsync(book.Path, page.Number - 1, PdfRenderLongEdge, PdfPriority.Bulk, cancellationToken);
            if (image.IsJpeg)
            {
                await using var jpeg = new PooledBufferStream();
                jpeg.Write(image.Jpeg.Span);
                jpeg.Position = 0;
                return await ReadTextAsync(reader, jpeg, cancellationToken, textOnly);
            }
            return await background.Run(() =>
            {
                var grey = ImprintPages.FromPixels(image.Pixels.Span, image.Width, image.Height, image.BytesPerPixel, Pixels(image.Width * image.Height));
                return !textOnly || TextPage.IsText(ImprintPages.Reduce(grey, TextPage.MinLongEdge))
                    ? reader.Read(ImprintPages.Reduce(grey, OcrLongEdge), out _, cancellationToken)
                    : null;
            }, cancellationToken);
        }
        await using var bytes = await pages.ReadPageAsync(book, page, cancellationToken);
        return await ReadTextAsync(reader, bytes, cancellationToken, textOnly);
    }

    /// <summary>
    /// The lines of an encoded page of text only; null when the page is not one (decoded small first, large only for the OCR;
    /// <paramref name="textOnly"/> false: any page, decoded once)
    /// </summary>
    private async Task<List<TextLine>?> ReadTextAsync(ITextReader reader, Stream page, CancellationToken cancellationToken, bool textOnly = true,
        Func<int, byte[]>? buffer = null)
    {
        buffer ??= Pixels;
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
        return await background.Run(() => reader.Read(grey, out _, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Searches the imprint pages and the back cover of an archive that is no book yet (a file of an import folder, converted to CBZ
    /// when it needed converting) for an ISBN, like <see cref="ScanAsync"/> searches a book's; nothing is stored. Null when none is
    /// found or the OCR is not available here. Loads the OCR models for the call (a few hundred MB while it runs).
    /// </summary>
    public async Task<string?> FindIsbnAsync(string path, BookFormat format, IReadOnlyList<BookPage> pageList, CancellationToken cancellationToken)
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
            foreach (var number in ImprintPages.Candidates(pageList.Count))
            {
                if (await ReadAsync(pageList[number - 1], textOnly: true) is not { } lines)
                {
                    continue;
                }
                if (IsbnText.Find(lines.Select(line => line.Text)) is { } isbn)
                {
                    return isbn.Isbn;
                }
                if (++textPages >= maxTextPages)
                {
                    break;
                }
            }
            if (pageList.Count >= 2 && await ReadAsync(pageList[^1], textOnly: false) is { } back
                && IsbnText.Find(back.Select(line => line.Text), backCover: true) is { } found)
            {
                return found.Isbn;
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
        }
    }

    /// <summary>The page buffer of the run, at least <paramref name="length"/> bytes</summary>
    private byte[] Pixels(int length)
    {
        if (_pixels is null || _pixels.Length < length)
        {
            _pixels = new byte[length];
        }
        return _pixels;
    }

    /// <summary>This search as a task, for <see cref="Scanning.TaskQueue.HasWaitingAhead"/> (its order is the same for every library)</summary>
    private static readonly ReadIsbnTextTask Self = new(string.Empty);

    /// <summary>Queues the task again (it runs when nothing else waits)</summary>
    private void Yield(string libraryId) => queue.Enqueue(new ReadIsbnTextTask(libraryId));

    /// <summary>Waits while conversions run or wait (not while they are paused for disk space); false when another task was queued meanwhile (the run gives way)</summary>
    private async Task<bool> WaitForConversionsAsync(CancellationToken cancellationToken)
    {
        while (conversions.Busy)
        {
            if (queue.HasWaitingAhead(Self))
            {
                return false;
            }
            await Task.Delay(ConversionPoll, clock, cancellationToken);
        }
        return true;
    }

    /// <summary>
    /// Pauses while someone reads, at most <see cref="Barcodes.BarcodeService.MaxReaderPause"/>; false when another task was queued
    /// meanwhile (the run gives way)
    /// </summary>
    private async Task<bool> WaitForReadersAsync(CancellationToken cancellationToken)
    {
        var start = clock.GetTimestamp();
        while (activity.IsInteractive && clock.GetElapsedTime(start) < Barcodes.BarcodeService.MaxReaderPause)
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
