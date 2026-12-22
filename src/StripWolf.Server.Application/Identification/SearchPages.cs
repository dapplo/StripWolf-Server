namespace StripWolf.Server.Application.Identification;

/// <summary>
/// The pages of one book for its search (<see cref="Barcodes.BarcodeSearch"/>, <see cref="TextSearch"/>), wherever they come from: the
/// book's file (<see cref="SearchPageFiles"/>), or on a helper the server (docs/helpers.md). Used by one search at a time.
/// </summary>
public interface ISearchPages : IAsyncDisposable
{
    /// <summary>
    /// One page; the caller disposes it. A PDF page without a converted CBZ is rendered with its long edge at
    /// <paramref name="pdfLongEdge"/> pixels unless it is a JPEG of its own. Throws when the page cannot be read.
    /// </summary>
    Task<SearchPage> ReadAsync(BookPageInfo page, int pdfLongEdge, CancellationToken cancellationToken);
}

/// <summary>A page of a search: its encoded image, or the pixels of a rendered PDF page (exactly one of the two)</summary>
public sealed class SearchPage : IDisposable
{
    private readonly IDisposable _owned;

    /// <summary>An encoded image, positioned at its start</summary>
    public SearchPage(Stream encoded) => _owned = Encoded = encoded;

    /// <summary>A rendered PDF page</summary>
    public SearchPage(PdfPageImage rendered) => _owned = Rendered = rendered;

    /// <summary>The encoded image (seekable), null for a rendered page</summary>
    public Stream? Encoded { get; }

    /// <summary>The rendered pixels, null for an encoded image</summary>
    public PdfPageImage? Rendered { get; }

    public void Dispose() => _owned.Dispose();
}

/// <summary>Opens the pages of a book for its search from the book's file on this machine</summary>
public sealed class SearchPageFiles(PageFiles files, PdfPages pdfPages, IPdfRenderer pdf)
{
    /// <summary>The pages of <paramref name="book"/>; the search may want <paramref name="wanted"/> of them (fetched in one pass from a solid archive, <see cref="PagesAhead"/>)</summary>
    public ISearchPages Open(ReadableBook book, IReadOnlyCollection<BookPageInfo> wanted) =>
        PdfPages.IsPdf(book.Info) ? new PdfFile(pdfPages, pdf, book) : new ArchiveFile(files, book, files.Ahead(book, wanted));

    private sealed class ArchiveFile(PageFiles files, ReadableBook book, PagesAhead? ahead) : ISearchPages
    {
        public async Task<SearchPage> ReadAsync(BookPageInfo page, int pdfLongEdge, CancellationToken cancellationToken) =>
            new(await files.ReadPageAsync(book, page, cancellationToken, ahead));

        public ValueTask DisposeAsync() => ahead?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    private sealed class PdfFile(PdfPages pdfPages, IPdfRenderer pdf, ReadableBook book) : ISearchPages
    {
        public async Task<SearchPage> ReadAsync(BookPageInfo page, int pdfLongEdge, CancellationToken cancellationToken)
        {
            if (await pdfPages.ReadConvertedAsync(book, page.Number, cancellationToken) is { } converted)
            {
                return new SearchPage(converted);
            }
            var image = await pdf.GetPageImageAsync(book.Path, page.Number - 1, pdfLongEdge, PdfPriority.Bulk, cancellationToken);
            if (!image.IsJpeg)
            {
                return new SearchPage(image);
            }
            using (image)
            {
                // copied into pooled blocks, not into one array on the large object heap
                var jpeg = new PooledBufferStream();
                jpeg.Write(image.Jpeg.Span);
                jpeg.Position = 0;
                return new SearchPage(jpeg);
            }
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
