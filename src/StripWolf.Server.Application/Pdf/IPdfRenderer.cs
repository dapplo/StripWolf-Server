

namespace StripWolf.Server.Application.Pdf;

/// <summary>Port: see the adapter <c>PdfService</c></summary>
public interface IPdfRenderer
{
    /// <summary>The settings in use</summary>
    PdfOptions Options { get; }

    /// <summary>True when the native PDFium library can be loaded (else PDFs stay download-only)</summary>
    bool CanRender { get; }

    /// <summary>Why PDFs cannot be rendered (null when they can)</summary>
    string? CannotRenderReason { get; }

    /// <summary>Requests waiting for the PDFium thread (for tests and diagnostics)</summary>
    int Queued { get; }

    /// <summary>
    /// Page count, page sizes, content kind (from up to <see cref="PdfOptions.ClassificationSamples"/> pages spread over the
    /// document), document information and outline. Nothing is rendered.
    /// </summary>
    /// <exception cref="PdfEncryptedException">A password is needed.</exception>
    /// <exception cref="PdfException">Damaged, no pages or too many pages.</exception>
    Task<PdfDocumentInfo> InspectAsync(string path, PdfPriority priority = PdfPriority.Background, CancellationToken cancellationToken = default);

    /// <summary>
    /// One page (0-based): the page's own JPEG when the page is exactly one upright JPEG image covering it (served without
    /// re-encoding: lossless and fast), else the page rendered with its long edge at <paramref name="longEdge"/> pixels (white
    /// background, annotations drawn). The caller disposes the image.
    /// </summary>
    /// <exception cref="PdfRenderLimitException">Too many objects, a too large image, or the time limit was hit.</exception>
    Task<PdfPageImage> GetPageImageAsync(string path, int pageIndex, int longEdge, PdfPriority priority, CancellationToken cancellationToken = default,
        PdfLimits limits = PdfLimits.Normal);

    /// <summary>
    /// <see cref="GetPageImageAsync"/> written as a JPEG to <paramref name="destination"/>; true when the page's own JPEG was passed
    /// through (false: rendered and encoded with <paramref name="jpegQuality"/>)
    /// </summary>
    Task<bool> WritePageJpegAsync(string path, int pageIndex, int longEdge, int jpegQuality, PdfPriority priority, Stream destination, CancellationToken cancellationToken = default,
        PdfLimits limits = PdfLimits.Normal);

    /// <summary>
    /// Closes the open documents of <paramref name="path"/> (every version of the file), so it can be deleted, moved or replaced:
    /// Windows refuses that while PDFium holds the file open.
    /// </summary>
    Task CloseAsync(string path, CancellationToken cancellationToken = default);

}
