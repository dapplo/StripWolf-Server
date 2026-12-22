using StripWolf.Formats.Images;

namespace StripWolf.Formats.Ocr;

/// <summary>
/// Which pages of a book may be its imprint page (publisher, credits, copyright and the ISBN; docs/ocr.md, "Which pages"), and
/// greyscale helpers for rendered pages. Thread-safe.
/// </summary>
public static class ImprintPages
{
    /// <summary>
    /// The version of the OCR search. Stored with every result, so a book searched without success by an older version is searched
    /// once more by a better one; raise it when the page choice, the text page test, the models or the ISBN rules improve.
    /// </summary>
    /// <remarks>
    /// 3 also reads the barcode numbers (UPCs) on the covers and indicia pages; 4 takes an ISBN-13 without a label and labels that
    /// name the edition ("ISBN (PDF):", "ISBN der Printausgabe:"), so books with two ISBNs, which earlier versions left without
    /// one, are read again; 5 reads "ISBN" on a line of its own before the number, "ISBN/CIP", a full-width colon and a number run
    /// straight into the word before it ("ISBN SOFTCOVER9789088862847"); 6 reads text pages with one picture beside the text (a photo
    /// of the authors above the imprint, <see cref="TextPage"/>); 7 finds the back cover behind pages a scanner added after it
    /// (<see cref="AddedPagesVersion"/>); 8 reads the digits at a barcode the barcode search saw but could not read
    /// (<see cref="CloseUpVersion"/>)
    /// </remarks>
    public const int Version = 8;

    /// <summary>
    /// The version that finds the back cover behind added pages (<see cref="BookCovers.BackCoverCandidates"/>). It reads other pages
    /// only of books whose last page is marked or has another shape than the front cover, so only those are searched again.
    /// </summary>
    public const int AddedPagesVersion = 7;

    /// <summary>
    /// The version that takes a close-up of a barcode whose bars could not be read (<see cref="BarcodeCloseUp"/>). Only books in which
    /// the barcode search saw such a barcode are searched again.
    /// </summary>
    public const int CloseUpVersion = 8;

    /// <summary>
    /// The version of how a page becomes lines of text: the models, the detection and the recognition, the closer look at an
    /// add-on (<see cref="IssueCodeZoom"/>). The lines of every page read are kept with it (<c>book_ocr_page</c>, docs/ocr.md,
    /// "What is kept"), and a later search of the book (a new <see cref="Version"/>) takes them from there instead of reading the
    /// page again. Raise it only when the same page would give other lines: every page is then read again.
    /// </summary>
    public const int ReadVersion = 1;

    /// <summary>The front pages looked at, after the cover: German and Dutch albums have the imprint on page 2 to about 6</summary>
    public const int FrontPages = 12;

    /// <summary>The back pages looked at, before the back cover: French albums often have it on the last inner page</summary>
    public const int BackPages = 3;

    /// <summary>
    /// The page numbers (1-based) to look at, in this order: pages 2 to <see cref="FrontPages"/> + 1, then the last
    /// <see cref="BackPages"/> pages before the back cover, nearest to it first. The covers themselves are left out (the back cover is
    /// the barcode search's), and so is everything of books with fewer than 3 pages.
    /// </summary>
    public static IReadOnlyList<int> Candidates(int pageCount)
    {
        if (pageCount < 3)
        {
            return [];
        }
        var pages = new List<int>(FrontPages + BackPages);
        var lastFront = Math.Min(FrontPages + 1, pageCount - 1);
        for (var page = 2; page <= lastFront; page++)
        {
            pages.Add(page);
        }
        for (var page = pageCount - 1; page > lastFront && page >= pageCount - BackPages; page--)
        {
            pages.Add(page);
        }
        return pages;
    }

    /// <summary>
    /// Rendered pixels (a PDF page: BGR or BGRA rows without padding) as luminance (ITU-R BT.601 weights) into
    /// <paramref name="target"/>, which must hold <paramref name="width"/> × <paramref name="height"/> bytes
    /// </summary>
    public static LuminanceImage FromPixels(ReadOnlySpan<byte> pixels, int width, int height, int bytesPerPixel, byte[] target)
    {
        var length = width * height;
        if (width <= 0 || height <= 0 || pixels.Length < length * bytesPerPixel || target.Length < length)
        {
            throw new ArgumentException("The pixels do not fit the size.", nameof(pixels));
        }
        for (int i = 0, p = 0; i < length; i++, p += bytesPerPixel)
        {
            target[i] = (byte)((pixels[p] * 29 + pixels[p + 1] * 150 + pixels[p + 2] * 77) >> 8);
        }
        return new LuminanceImage(target, width, height);
    }

    /// <summary>
    /// The page reduced by halves (each pixel the mean of a square) while its longer edge stays at least <paramref name="minLongEdge"/>
    /// pixels: a new image, or the page itself when it is small enough
    /// </summary>
    public static LuminanceImage Reduce(LuminanceImage page, int minLongEdge)
    {
        var divisor = 1;
        while (Math.Max(page.Width, page.Height) / (divisor * 2) >= minLongEdge)
        {
            divisor *= 2;
        }
        if (divisor == 1)
        {
            return page;
        }
        int width = page.Width / divisor, height = page.Height / divisor, area = divisor * divisor;
        var pixels = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var sum = 0;
                for (var dy = 0; dy < divisor; dy++)
                {
                    var row = page.Pixels.AsSpan((y * divisor + dy) * page.Width + x * divisor, divisor);
                    foreach (var value in row)
                    {
                        sum += value;
                    }
                }
                pixels[y * width + x] = (byte)(sum / area);
            }
        }
        return new LuminanceImage(pixels, width, height);
    }
}
