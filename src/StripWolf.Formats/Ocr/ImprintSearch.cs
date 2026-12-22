using System.Diagnostics;
using StripWolf.Formats.Identifiers;
using StripWolf.Formats.Images;

namespace StripWolf.Formats.Ocr;

/// <summary>What the text search of one book starts from (<see cref="ImprintSearch"/>)</summary>
/// <param name="Pages">What is known of its pages, all of them, in page order (at least one)</param>
/// <param name="Order">The order its pages are tried in (<see cref="ImprintPageOrder.Default"/> without finds to learn from)</param>
/// <param name="MaxTextPages">Text pages read at most; the covers are not counted</param>
public sealed record ImprintSearchBook(IReadOnlyList<BookPageShape> Pages, ImprintPageOrder Order, int MaxTextPages)
{
    /// <summary>What earlier searches of this file kept, by page: those pages are not read again</summary>
    public IReadOnlyDictionary<int, OcrPageText> Kept { get; init; } = new Dictionary<int, OcrPageText>();

    /// <summary>The page with a barcode the barcode search saw but could not read: its digits are read first, from close up</summary>
    public int? UnreadBarcodePage { get; init; }

    /// <summary>The barcode search read a barcode of the book: the front cover is not read for one</summary>
    public bool HasBarcode { get; init; }

    /// <summary>The series codes of the library, for completing the digits read under the bars of other issues</summary>
    public KnownUpcs? Known { get; init; }
}

/// <summary>How a page is read</summary>
public enum TextLook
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

/// <summary>
/// The lines of a page (1-based). With <paramref name="textOnly"/> only when it is a page of text (<see cref="TextPage.IsText"/> of a
/// small copy), null otherwise; read as <paramref name="look"/> says (<see cref="ImprintSearch.Read"/>, null when that gives nothing).
/// </summary>
public delegate Task<List<TextLine>?> ReadPageText(int page, bool textOnly, TextLook look, CancellationToken cancellationToken);

/// <summary>
/// Reads the imprint pages and covers of one book by OCR for its ISBN or issue code: which pages, in which order, and when it is done.
/// It decodes no page, knows no catalogue and stores nothing, so StripWolf Server, its helpers and the StripWolf app find the same.
/// Pages: the text pages among <see cref="ImprintPages.Candidates"/>, then the back cover as a whole, then the front cover when the
/// barcode search found nothing.
/// </summary>
public static class ImprintSearch
{
    /// <summary>The page is decoded for the OCR while its longer edge stays at least this long</summary>
    public const int LongEdge = 1600;

    /// <summary>
    /// The pages a search may read from the file: a solid archive is read once for the ones at its front and once for the ones at its
    /// back, not once per page (the pages of the plan no earlier search kept, the front cover, the page with an unread barcode)
    /// </summary>
    public static IReadOnlyList<int> Pages(ImprintSearchBook book)
    {
        var kept = book.Kept;
        return [.. book.Order.Plan(book.Pages)
            .Where(planned => !kept.TryGetValue(planned.Page, out var known) || (known.Lines is null && planned.BackCover))
            .Select(planned => planned.Page)
            .Concat(book.Pages.Count > 1 && !(kept.TryGetValue(1, out var cover) && cover.Lines is not null) ? [1] : [])
            .Concat(Unread(book) is { } unread ? [unread] : []).Distinct()];
    }

    /// <summary>Searches one book. The result's <see cref="OcrScan.Seconds"/> are this search's alone.</summary>
    /// <param name="book">The book and what is known about it</param>
    /// <param name="read">Reads a page</param>
    /// <param name="unreadable">Told about a page that could not be read (its number and why); the search goes on</param>
    /// <param name="cancellationToken">Stops the search</param>
    public static async Task<OcrScan> SearchAsync(ImprintSearchBook book, ReadPageText read, Action<int, Exception>? unreadable = null,
        CancellationToken cancellationToken = default)
    {
        var watch = Stopwatch.StartNew();
        var textPages = 0;
        var failed = false;
        // what was read and what could not be, kept with the result (shown on the book page)
        List<int> readPages = [], failedPages = [];
        OcrScan? result = null;
        // the barcode numbers are only taken on the pages a barcode is printed on
        var codePages = BarcodePages.Candidates(book.Pages);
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
        async Task<IReadOnlyList<string>?> LinesAsync(int page, bool textOnly, TextLook? look = null)
        {
            if (book.Kept.TryGetValue(page, out var known))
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
            var found = await read(page, textOnly, look ?? (codePages.Contains(page) ? TextLook.AddOns : TextLook.Page), cancellationToken);
            var lines = found?.ConvertAll(line => line.Text);
            learned.Add(new OcrPageText(page, lines is null ? TextPage.Version : ImprintPages.ReadVersion, lines));
            return lines;
        }
        // a barcode the barcode search saw but could not read: its digits are read first, from close up (docs/ocr.md, "Close-up of a barcode")
        if (Unread(book) is { } unread)
        {
            try
            {
                if (await read(unread, false, TextLook.CloseUp, cancellationToken) is { } close)
                {
                    var lines = close.ConvertAll(line => line.Text);
                    readPages.Add(unread);
                    if (Found(lines, backCover: true, unread) is { } found)
                    {
                        result = found;
                    }
                    else
                    {
                        TakeCode(lines, unread);
                    }
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                unreadable?.Invoke(unread, exception);
                failedPages.Add(unread);
            }
        }
        // an ISBN, or an issue of a periodical, which has no ISBN to look for: nothing more to read
        foreach (var (number, backCover) in result is null && code?.AddOn is null ? book.Order.Plan(book.Pages) : [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!backCover && textPages >= book.MaxTextPages)
            {
                // enough text pages read; the back cover may still come
                continue;
            }
            var page = number;
            try
            {
                // the back cover: a picture, so read as a whole, and its numbers under the barcode (an ISBN-10 with hyphens counts)
                if (await LinesAsync(page, textOnly: !backCover) is not { } lines)
                {
                    continue;
                }
                readPages.Add(page);
                if (!backCover)
                {
                    textPages++;
                }
                if (Found(lines, backCover, page) is { } found)
                {
                    result = found;
                    break;
                }
                TakeCode(lines, page);
                if (code?.AddOn is not null)
                {
                    // an issue of a periodical: it has no ISBN to look for
                    break;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                unreadable?.Invoke(page, exception);
                failed = true;
                failedPages.Add(page);
            }
        }
        // the front cover, last and as a whole: where US comics print their UPC, when the barcode search found no barcode at all
        // (it reads the front cover too, and a barcode it read is better than its digits read as text); a cover with nothing that
        // looks like a barcode has no such digits and is not read
        if (result is null && code?.AddOn is null && book.Pages.Count > 1 && !book.HasBarcode)
        {
            try
            {
                if (await LinesAsync(1, textOnly: false, TextLook.FrontCover) is { } lines)
                {
                    readPages.Add(1);
                    TakeCode(lines, 1);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                unreadable?.Invoke(1, exception);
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

    private static int? Unread(ImprintSearchBook book) =>
        book.UnreadBarcodePage is { } number && number >= 1 && number <= book.Pages.Count ? number : null;

    /// <summary>The lines of a decoded page (its longer edge about <see cref="LongEdge"/>)</summary>
    /// <remarks>A close-up gives null when it shows no number, a front cover when it shows no barcode</remarks>
    public static List<TextLine>? Read(ITextReader reader, LuminanceImage page, TextLook look, CancellationToken cancellationToken) => look switch
    {
        TextLook.CloseUp => BarcodeCloseUp.Read(reader, page, cancellationToken),
        TextLook.FrontCover when !BarcodeBox.MayShow(page) => null,
        TextLook.AddOns or TextLook.FrontCover => IssueCodeZoom.Read(reader, page, cancellationToken),
        _ => reader.Read(page, out _, cancellationToken),
    };
}
