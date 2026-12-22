namespace StripWolf.Server.Application.Ocr;

/// <summary>What the text search of one book starts from (<see cref="TextSearch"/>)</summary>
/// <param name="Id">The book, for the log</param>
/// <param name="Pages">Its pages, all of them, in page order (at least one)</param>
/// <param name="Order">The order its library's pages are tried in</param>
/// <param name="MaxTextPages">Text pages read at most (<see cref="OcrSettings.MaxTextPages"/> of the server)</param>
public sealed record TextSearchBook(string Id, IReadOnlyList<BookPageInfo> Pages, ImprintPageOrder Order, int MaxTextPages)
{
    /// <summary>What earlier searches of this file kept, by page: those pages are not read again (docs/ocr.md, "What is kept")</summary>
    public IReadOnlyDictionary<int, OcrPageText> Kept { get; init; } = new Dictionary<int, OcrPageText>();

    /// <summary>The page with a barcode the barcode search saw but could not read: its digits are read first, from close up</summary>
    public int? UnreadBarcodePage { get; init; }

    /// <summary>The barcode search read a barcode of the book: the front cover is not read for one</summary>
    public bool HasBarcode { get; init; }

    /// <summary>The series codes of the library, for completing the digits read under the bars of other issues</summary>
    public KnownUpcs? Known { get; init; }
}

/// <summary>
/// Reads the imprint pages and covers of one book by OCR for its ISBN or issue code (which pages, and in which order:
/// <see cref="OcrService"/>). It knows no catalogue and stores nothing, so the server's own search and a helper (docs/helpers.md)
/// find the same. Which pages are read and what counts is in the shared <see cref="ImprintSearch"/>; here they are decoded and take turns.
/// </summary>
public sealed class TextSearch(IImageProcessor images, IdentificationWorkers workers, BackgroundThreads background, ILogger<TextSearch> logger)
{
    /// <summary>Long edge of a PDF page rendered for the search (a PDF without a converted CBZ)</summary>
    public const int PdfRenderLongEdge = 2000;

    /// <summary>
    /// As many pages read by OCR at a time as the library's search reads books (<see cref="IdentificationWorkers.OcrBooks"/>),
    /// whoever reads them: the search, and an import or an upload identifying a new file (<see cref="OcrService.FindIsbnAsync"/>) at
    /// the same time take turns per page, so their working memory (about 150 MB a page) adds up to no more than the setting allows
    /// </summary>
    private readonly PriorityGate _recognition = new(() => workers.OcrBooks, reservedSlots: 0);

    /// <summary>
    /// The pages a search may read from the file: a solid archive is read once for the ones at its front and once for the ones at its
    /// back, not once per page (the pages of the plan no earlier search kept, the front cover, the page with an unread barcode)
    /// </summary>
    public static IReadOnlyList<BookPageInfo> Pages(TextSearchBook book) => [.. ImprintSearch.Pages(Shared(book)).Select(page => book.Pages[page - 1])];

    /// <summary>
    /// Searches one book. The result's <see cref="OcrScan.Seconds"/> are this search's alone.
    /// </summary>
    /// <param name="reader">The models of the caller (not shared by two searches at the same time)</param>
    /// <param name="book">The book and what is known about it</param>
    /// <param name="pages">Its pages</param>
    /// <param name="buffer">The pixel buffer of the caller, at least as many bytes as asked for; never shared by two searches that run
    /// at the same time</param>
    /// <param name="cancellationToken">Stops the search</param>
    public async Task<OcrScan> SearchAsync(ITextReader reader, TextSearchBook book, ISearchPages pages, Func<int, byte[]> buffer, CancellationToken cancellationToken)
    {
        return await ImprintSearch.SearchAsync(Shared(book),
            (page, textOnly, look, token) => ReadAsync(reader, pages, book.Pages[page - 1], textOnly, look, buffer, token),
            (page, exception) => logger.LogDebug("Page {Page} of book {BookId} could not be searched for an ISBN: {Reason}", page, book.Id, exception.Message),
            cancellationToken);
    }

    private static ImprintSearchBook Shared(TextSearchBook book) => new(book.Pages.Select(page => page.Shape).ToList(), book.Order, book.MaxTextPages)
    {
        Kept = book.Kept,
        UnreadBarcodePage = book.UnreadBarcodePage,
        HasBarcode = book.HasBarcode,
        Known = book.Known,
    };

    /// <summary>The lines of a page, read by OCR; null when <paramref name="textOnly"/> and the page is not one of text only</summary>
    /// <remarks>A close-up gives null when it shows no number, a front cover when it shows no barcode</remarks>
    private async Task<List<TextLine>?> ReadAsync(ITextReader reader, ISearchPages pages, BookPageInfo page, bool textOnly, TextLook look, Func<int, byte[]> buffer,
        CancellationToken cancellationToken)
    {
        using var source = await pages.ReadAsync(page, PdfRenderLongEdge, cancellationToken);
        if (source.Rendered is { } image)
        {
            var textPage = await background.Run(() =>
            {
                var grey = ImprintPages.FromPixels(image.Pixels.Span, image.Width, image.Height, image.BytesPerPixel, buffer(image.Width * image.Height));
                return !textOnly || TextPage.IsText(ImprintPages.Reduce(grey, TextPage.MinLongEdge)) ? ImprintPages.Reduce(grey, ImprintSearch.LongEdge) : (LuminanceImage?)null;
            }, cancellationToken);
            return textPage is { } text ? await RecognizeAsync(reader, text, look, cancellationToken) : null;
        }
        return await ReadTextAsync(reader, source.Encoded!, textOnly, buffer, look, cancellationToken);
    }

    /// <summary>
    /// The lines of an encoded page of text only; null when the page is not one (decoded small first, large only for the OCR;
    /// <paramref name="textOnly"/> false: any page, decoded once)
    /// </summary>
    internal async Task<List<TextLine>?> ReadTextAsync(ITextReader reader, Stream page, bool textOnly, Func<int, byte[]> buffer, TextLook look,
        CancellationToken cancellationToken)
    {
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
        var grey = await images.ReadLuminanceAsync(page, ImprintSearch.LongEdge,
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
        return await background.Run(() => ImprintSearch.Read(reader, page, look, cancellationToken), cancellationToken);
    }
}
