namespace StripWolf.Server.Application.Pdf;

/// <summary>What a PDF or EPUB holds, decided at analysis without rendering (exposed as <c>media.contentKind</c>)</summary>
public enum BookContentKind
{
    /// <summary>Not decided (mixed content, vector drawings, nothing sampled)</summary>
    Unknown,

    /// <summary>Image based: each page is essentially one picture with little or no text</summary>
    Comic,

    /// <summary>A text book (reflowable EPUB, or a PDF whose pages are mostly text)</summary>
    Text,
}

/// <summary>API names of <see cref="BookContentKind"/>: COMIC, TEXT, UNKNOWN</summary>
public static class BookContentKinds
{
    public const string Comic = "COMIC";
    public const string Text = "TEXT";
    public const string Unknown = "UNKNOWN";

    public static string ToApiName(this BookContentKind kind) => kind switch
    {
        BookContentKind.Comic => Comic,
        BookContentKind.Text => Text,
        _ => Unknown,
    };
}

/// <summary>Which limits a page is rendered with</summary>
public enum PdfLimits
{
    /// <summary><see cref="PdfOptions.MaxImagePixels"/>, <see cref="PdfOptions.MaxScanImagePixels"/> and the time limit of the priority</summary>
    Normal = 0,

    /// <summary>
    /// An admin asked to try anyway (a conversion that failed on a limit): <see cref="PdfOptions.RaisedImagePixels"/>,
    /// <see cref="PdfOptions.RaisedScanImagePixels"/>, <see cref="PdfOptions.RaisedRenderTimeout"/>
    /// </summary>
    Raised = 1,
}

/// <summary>Which work the single PDFium thread does first: the page a reader waits for, then analysis, then bulk conversion</summary>
public enum PdfPriority
{
    Interactive = 0,
    Background = 1,
    Bulk = 2,
}

/// <summary>Bounds and defaults of <c>PdfService</c> (hostile PDFs must not pin the CPU or exhaust memory)</summary>
public sealed class PdfOptions
{
    /// <summary>Documents with more pages are refused at analysis</summary>
    public int MaxPages { get; init; } = 5000;

    /// <summary>The long edge of a rendered page in pixels</summary>
    public int RenderLongEdge { get; init; } = 2000;

    /// <summary>
    /// A rendered page never has more pixels; a larger image inside a page that PDFium has to decode in full (Flate, LZW, raw, a
    /// progressive JPEG) is refused before rendering
    /// </summary>
    public long MaxImagePixels { get; init; } = 100_000_000;

    /// <summary>
    /// The limit for images that PDFium decodes in parts: a baseline JPEG (line by line, scaled down), JPEG 2000 (at a reduced
    /// resolution), CCITT and JBIG2 (one bit per pixel). High resolution scans have 150 to 400 megapixels.
    /// </summary>
    public long MaxScanImagePixels { get; init; } = 800_000_000;

    /// <summary>A render taking longer is aborted (checked between PDFium's progressive steps)</summary>
    public TimeSpan RenderTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// <see cref="MaxImagePixels"/> when an admin asked to try a page anyway (<see cref="PdfLimits.Raised"/>): a Flate image of 400
    /// megapixels takes about 2.4 GB while it is rendered
    /// </summary>
    public long RaisedImagePixels { get; init; } = 400_000_000;

    /// <summary><see cref="MaxScanImagePixels"/> with <see cref="PdfLimits.Raised"/></summary>
    public long RaisedScanImagePixels { get; init; } = 1_600_000_000;

    /// <summary>The time limit of renders with <see cref="PdfLimits.Raised"/></summary>
    public TimeSpan RaisedRenderTimeout { get; init; } = TimeSpan.FromMinutes(8);

    /// <summary>The time limit of <see cref="PdfPriority.Bulk"/> renders (conversions, barcode and OCR work), which nobody waits for</summary>
    public TimeSpan BulkRenderTimeout { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>Requests waiting for the PDFium thread; more are refused with <see cref="PdfBusyException"/></summary>
    public int MaxQueuedRequests { get; init; } = 256;

    /// <summary>Pages sampled (spread over the document) to classify it</summary>
    public int ClassificationSamples { get; init; } = 10;

    /// <summary>Page objects (including those nested in forms) looked at per page; a page with more is not rendered</summary>
    public int MaxPageObjects { get; init; } = 200_000;

    /// <summary>A passthrough JPEG larger than this is rendered instead</summary>
    public int MaxPassthroughBytes { get; init; } = 64 * 1024 * 1024;

    /// <summary>Documents kept open between requests (consecutive pages do not re-parse the file)</summary>
    public int OpenDocuments { get; init; } = 2;

    /// <summary>An open document unused this long is closed</summary>
    public TimeSpan DocumentIdle { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// An open document is closed once this much image data was read through it (PDFium keeps loaded stream data until the
    /// document closes; a conversion reads every page). The next request opens it again, which costs a few milliseconds.
    /// </summary>
    public long DocumentLoadedBytes { get; init; } = 48L * 1024 * 1024;
}

/// <summary>A PDF outline entry (bookmark) flattened in document order</summary>
/// <param name="Title">The title (bounded, control characters removed)</param>
/// <param name="PageIndex">0-based target page, or -1 when the entry has no page in this document</param>
/// <param name="Depth">0 for top-level entries</param>
public sealed record PdfOutlineEntry(string Title, int PageIndex, int Depth);

/// <summary>The PDF document information dictionary values the server uses</summary>
public sealed record PdfMetadata(string? Title, string? Author, string? Subject, string? Keywords);

/// <summary>The analysis result of a PDF: no rendering, a few sampled pages for the classification</summary>
/// <param name="Samples">The sampled pages and what each looked like, in page order: why <paramref name="ContentKind"/> is what it is</param>
public sealed record PdfDocumentInfo(
    int PageCount,
    IReadOnlyList<PdfPageSize> PageSizes,
    BookContentKind ContentKind,
    PdfMetadata Metadata,
    IReadOnlyList<PdfOutlineEntry> Outline,
    IReadOnlyList<StripWolf.Server.Domain.ContentSample>? Samples = null);

/// <summary>A page's size in points (1/72 inch) after its rotation</summary>
public readonly record struct PdfPageSize(float Width, float Height)
{
    /// <summary>The pixel size of this page rendered with its long edge at <paramref name="longEdge"/>, bounded by <paramref name="maxPixels"/></summary>
    public (int Width, int Height) Scaled(int longEdge, long maxPixels)
    {
        var w = Math.Max(Width, 1f);
        var h = Math.Max(Height, 1f);
        double scale = longEdge / Math.Max(w, h);
        var pixels = (double)w * scale * h * scale;
        if (pixels > maxPixels)
        {
            scale *= Math.Sqrt(maxPixels / pixels);
        }
        return (Math.Clamp((int)Math.Round(w * scale), 1, 65_535), Math.Clamp((int)Math.Round(h * scale), 1, 65_535));
    }
}

/// <summary>The layout of a rendered page's pixels</summary>
public enum PdfPixelFormat
{
    /// <summary>3 bytes per pixel: blue, green, red</summary>
    Bgr24,

    /// <summary>4 bytes per pixel: blue, green, red, unused (PDFium's BGRx)</summary>
    Bgrx32,
}

/// <summary>
/// A page image from the PDFium thread: either the page's own JPEG (<see cref="IsJpeg"/>, <see cref="Jpeg"/>, served unchanged) or
/// rendered pixels (<see cref="Pixels"/> in <see cref="Format"/>, <see cref="Width"/> × <see cref="Height"/>, rows without padding)
/// to be encoded by the caller. The bytes live in native memory (<see cref="NativeBuffer"/>), not on the GC heap: dispose the image
/// as soon as it is encoded or written.
/// </summary>
public sealed class PdfPageImage : IDrawnPage
{
    private readonly NativeBuffer _buffer;
    private readonly int _length;

    public PdfPageImage(NativeBuffer buffer, int length, bool isJpeg, int width, int height, PdfPixelFormat format)
    {
        _buffer = buffer;
        _length = length;
        IsJpeg = isJpeg;
        Width = width;
        Height = height;
        Format = format;
    }

    /// <summary>True for the page's own JPEG (<see cref="Jpeg"/>); false for rendered pixels</summary>
    public bool IsJpeg { get; }

    /// <summary>The page's own JPEG; empty for a rendered page</summary>
    public Memory<byte> Jpeg => IsJpeg ? _buffer.Memory[.._length] : Memory<byte>.Empty;

    /// <summary>The rendered pixels; empty for a JPEG</summary>
    public Memory<byte> Pixels => IsJpeg ? Memory<byte>.Empty : _buffer.Memory[.._length];

    ReadOnlyMemory<byte> IDrawnPage.Pixels => Pixels;

    /// <summary>The layout of <see cref="Pixels"/></summary>
    public PdfPixelFormat Format { get; }

    /// <summary>Bytes per pixel of <see cref="Pixels"/></summary>
    public int BytesPerPixel => Format == PdfPixelFormat.Bgr24 ? 3 : 4;

    /// <summary>Width of the rendered page in pixels (0 for a JPEG)</summary>
    public int Width { get; }

    /// <summary>Height of the rendered page in pixels (0 for a JPEG)</summary>
    public int Height { get; }

    /// <summary>Frees the native memory</summary>
    public void Dispose() => ((IDisposable)_buffer).Dispose();
}

/// <summary>The PDF cannot be read: damaged, encrypted, too many pages</summary>
public class PdfException(string message, Exception? innerException = null) : IOException(message, innerException);

/// <summary>The PDF is protected by a user password (or an unsupported security handler)</summary>
public sealed class PdfEncryptedException(string message) : PdfException(message);

/// <summary>A page took longer than <see cref="PdfOptions.RenderTimeout"/> or needs more than the limits allow</summary>
public sealed class PdfRenderLimitException(string message) : PdfException(message);

/// <summary>Too many requests are waiting for the PDFium thread</summary>
public sealed class PdfBusyException() : PdfException("Too many PDF requests are waiting");

/// <summary>The native PDFium library is not available on this system</summary>
public sealed class PdfUnavailableException(string message, Exception? innerException = null) : PdfException(message, innerException);
