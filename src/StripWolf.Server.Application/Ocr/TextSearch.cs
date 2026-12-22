using System.Diagnostics;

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
/// find the same.
/// </summary>
public sealed class TextSearch(IImageProcessor images, IdentificationWorkers workers, BackgroundThreads background, ILogger<TextSearch> logger)
{
    /// <summary>The page is decoded for the OCR while its longer edge stays at least this long (the detection reads it at 1600)</summary>
    internal const int OcrLongEdge = 1600;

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
    public static IReadOnlyList<BookPageInfo> Pages(TextSearchBook book)
    {
        var kept = book.Kept;
        return [.. book.Order.Plan(Shapes(book))
            .Where(planned => !kept.TryGetValue(planned.Page, out var known) || (known.Lines is null && planned.BackCover))
            .Select(planned => book.Pages[planned.Page - 1])
            .Concat(book.Pages.Count > 1 && !(kept.TryGetValue(1, out var cover) && cover.Lines is not null) ? [book.Pages[0]] : [])
            .Concat(Unread(book) is { } unread ? [unread] : []).DistinctBy(page => page.Number)];
    }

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
        var watch = Stopwatch.StartNew();
        var textPages = 0;
        var failed = false;
        // what was read and what could not be, kept with the result (shown on the book page)
        List<int> readPages = [], failedPages = [];
        OcrScan? result = null;
        // the barcode numbers are only taken on the pages a barcode is printed on
        var codePages = BarcodePages.Candidates(Shapes(book));
        IssueCodeInText? code = null;
        int? codePage = null;
        void TakeCode(IReadOnlyList<string> lines, int number)
        {
            if (code?.AddOn is null && codePages.Contains(number) && IssueCodeText.Find(lines, book.Known is null ? null : book.Known.Complete) is { } read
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
        // a page read before gives its lines again, a page turned down is not tested again (docs/ocr.md, "What is kept"); so a search
        // by a new version reads only what no search read before
        List<OcrPageText> learned = [];
        async Task<IReadOnlyList<string>?> LinesAsync(BookPageInfo page, bool textOnly, TextLook? look = null)
        {
            if (book.Kept.TryGetValue(page.Number, out var known))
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
            var read = await ReadAsync(reader, pages, page, textOnly, look ?? (codePages.Contains(page.Number) ? TextLook.AddOns : TextLook.Page), buffer, cancellationToken);
            var lines = read?.ConvertAll(line => line.Text);
            learned.Add(new OcrPageText(page.Number, lines is null ? TextPage.Version : ImprintPages.ReadVersion, lines));
            return lines;
        }
        // a barcode the barcode search saw but could not read: its digits are read first, from close up (docs/ocr.md, "Close-up of a barcode")
        if (Unread(book) is { } unread)
        {
            try
            {
                if (await ReadAsync(reader, pages, unread, textOnly: false, TextLook.CloseUp, buffer, cancellationToken) is { } read)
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
                logger.LogDebug("The barcode on page {Page} of book {BookId} could not be read as text: {Reason}", unread.Number, book.Id, exception.Message);
                failedPages.Add(unread.Number);
            }
        }
        // an ISBN, or an issue of a periodical, which has no ISBN to look for: nothing more to read
        foreach (var (number, backCover) in result is null && code?.AddOn is null ? book.Order.Plan(Shapes(book)) : [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!backCover && textPages >= book.MaxTextPages)
            {
                // enough text pages read; the back cover may still come
                continue;
            }
            var page = book.Pages[number - 1];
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
                logger.LogDebug("Page {Page} of book {BookId} could not be searched for an ISBN: {Reason}", page.Number, book.Id, exception.Message);
                failed = true;
                failedPages.Add(page.Number);
            }
        }
        // the front cover, last and as a whole: where US comics print their UPC, when the barcode search found no barcode at all
        // (it reads the front cover too, and a barcode it read is better than its digits read as text); a cover with nothing that
        // looks like a barcode has no such digits and is not read
        if (result is null && code?.AddOn is null && book.Pages.Count > 1 && !book.HasBarcode)
        {
            try
            {
                if (await LinesAsync(book.Pages[0], textOnly: false, TextLook.FrontCover) is { } lines)
                {
                    readPages.Add(1);
                    TakeCode(lines, 1);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogDebug("The front cover of book {BookId} could not be searched for a barcode number: {Reason}", book.Id, exception.Message);
                failedPages.Add(1);
            }
        }
        result ??= new OcrScan(textPages > 0 ? OcrResults.None : failed ? OcrResults.Failed : OcrResults.NoTextPage, null, null, null, textPages, 0);
        return result with
        {
            Seconds = watch.Elapsed.TotalSeconds,
            Code = code?.Stored,
            CodePage = code is null ? null : codePage,
            ReadPages = [.. readPages.Distinct()],
            FailedPages = failedPages,
            PageTexts = learned,
        };
    }

    private static List<BookPageShape> Shapes(TextSearchBook book) => book.Pages.Select(entry => entry.Shape).ToList();

    private static BookPageInfo? Unread(TextSearchBook book) =>
        book.UnreadBarcodePage is { } number && number >= 1 && number <= book.Pages.Count ? book.Pages[number - 1] : null;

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
                return !textOnly || TextPage.IsText(ImprintPages.Reduce(grey, TextPage.MinLongEdge)) ? ImprintPages.Reduce(grey, OcrLongEdge) : (LuminanceImage?)null;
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

    /// <summary>The lines of a page</summary>
    private static List<TextLine>? Read(ITextReader reader, LuminanceImage page, TextLook look, CancellationToken cancellationToken) => look switch
    {
        TextLook.CloseUp => BarcodeCloseUp.Read(reader, page, cancellationToken),
        TextLook.FrontCover when !BarcodeBox.MayShow(page) => null,
        TextLook.AddOns or TextLook.FrontCover => IssueCodeZoom.Read(reader, page, cancellationToken),
        _ => reader.Read(page, out _, cancellationToken),
    };
}

/// <summary>How a page is read</summary>
internal enum TextLook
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
