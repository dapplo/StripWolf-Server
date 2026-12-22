namespace StripWolf.Server.Application.Barcodes;

/// <summary>What the barcode search of one book found (<see cref="BarcodeSearch"/>)</summary>
/// <param name="Result">One of <see cref="BarcodeResults"/></param>
/// <param name="Code">The code as stored ("&lt;EAN-13&gt;" or "&lt;EAN-13&gt; &lt;add-on&gt;"), null when none was read</param>
/// <param name="Page">The 1-based page of the code (without one, the book's last page)</param>
/// <param name="UnreadPage">Without a code, the first page that shows a barcode the reader could not read</param>
public sealed record BarcodeScan(string Result, string? Code, int Page, int? UnreadPage)
{
    /// <summary>The ISBN of <see cref="Code"/>, null when it is another number</summary>
    public string? Isbn => Code is { Length: >= 13 } && StripWolf.Formats.Identifiers.Isbn.IsIsbn13(Code[..13]) ? Code[..13] : null;

    /// <summary>The code is no ISBN but an issue UPC with its add-on, which the lookup can ask Metron about</summary>
    public bool IsIssueUpc => Code is not null && Isbn is null && IssueCodes.IsUpc(Gtin.DuplicateKey(Code));
}

/// <summary>
/// Searches the pages of one book (<see cref="BarcodePages"/>: back cover, front cover, the indicia pages) until one has a barcode. It
/// knows no catalogue and stores nothing, so the server's own search (<see cref="BarcodeService"/>) and a helper (docs/helpers.md)
/// find the same.
/// </summary>
public sealed class BarcodeSearch(IBarcodeReader barcodeReader, IImageProcessor images, BackgroundThreads background, ILogger<BarcodeSearch> logger)
{
    /// <summary>Long edge of a PDF page rendered for the search (a PDF without a converted CBZ)</summary>
    public const int PdfRenderLongEdge = 1600;

    /// <summary>The version of the barcode reader (<see cref="IBarcodeReader.Version"/>)</summary>
    public int Version => barcodeReader.Version;

    /// <summary>The pages a search may read, in its order</summary>
    public static IReadOnlyList<BookPageInfo> Pages(IReadOnlyList<BookPageInfo> pages) =>
        [.. BarcodePages.Candidates(pages.Select(entry => entry.Shape).ToList()).Select(number => pages[number - 1])];

    /// <summary>Searches the book with these pages (all of them, in page order; at least one)</summary>
    public async Task<BarcodeScan> SearchAsync(string bookId, IReadOnlyList<BookPageInfo> pageList, ISearchPages pages, CancellationToken cancellationToken)
    {
        var candidates = Pages(pageList);
        // the first page that shows a barcode the reader could not read: the OCR reads its digits (docs/ocr.md, "Close-up of a barcode")
        int? unreadPage = null;
        var failed = 0;
        foreach (var candidate in candidates)
        {
            try
            {
                var (barcode, seen) = await ReadAsync(pages, candidate, cancellationToken);
                if (barcode is not null)
                {
                    return new BarcodeScan(BarcodeResults.Found, barcode.Stored, candidate.Number, null);
                }
                if (seen)
                {
                    unreadPage ??= candidate.Number;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogDebug("Page {Page} of book {BookId} could not be searched for a barcode: {Reason}", candidate.Number, bookId, exception.Message);
                failed++;
            }
        }
        return new BarcodeScan(failed > 0 && failed == candidates.Count ? BarcodeResults.Failed : BarcodeResults.None, null, pageList[^1].Number, unreadPage);
    }

    /// <summary>The barcode of a page, or whether it shows one that could not be read</summary>
    private async Task<(BarcodeResult? Barcode, bool Seen)> ReadAsync(ISearchPages pages, BookPageInfo page, CancellationToken cancellationToken)
    {
        using var source = await pages.ReadAsync(page, PdfRenderLongEdge, cancellationToken);
        if (source.Rendered is { } image)
        {
            return (await background.Run(() => barcodeReader.FindInPixels(image.Pixels.Span, image.Width, image.Height, image.BytesPerPixel), cancellationToken), false);
        }
        return await images.ReadLuminanceAsync(source.Encoded!, barcodeReader.MinLongEdge, Search, cancellationToken, WorkPriority.Background);
    }

    /// <summary>The barcode of a decoded page, or whether it shows one that could not be read</summary>
    private (BarcodeResult? Barcode, bool Seen) Search(LuminanceImage page) =>
        barcodeReader.Find(page) is { } barcode ? (barcode, false) : (null, BarcodeBox.Find(page) is not null);
}
