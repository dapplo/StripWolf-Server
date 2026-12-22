namespace StripWolf.Server.Application.Identification;

/// <summary>Opens the pages of a book for its search from the book's file on this machine</summary>
public sealed class SearchPageFiles(PageFiles files, PdfPages pdfPages, IPdfRenderer pdf)
{
    /// <summary>
    /// The pages of <paramref name="book"/>, <paramref name="pages"/> being all of them in page order; the search may want the ones
    /// with the numbers <paramref name="wanted"/> (fetched in one pass from a solid archive, <see cref="PagesAhead"/>)
    /// </summary>
    public ISearchPages Open(ReadableBook book, IReadOnlyList<BookPageInfo> pages, IReadOnlyCollection<int> wanted) =>
        PdfPages.IsPdf(book.Info) ? new PdfFile(pdfPages, pdf, book) : new ArchiveFile(files, book, pages, files.Ahead(book, [.. wanted.Select(number => pages[number - 1])]));

    private sealed class ArchiveFile(PageFiles files, ReadableBook book, IReadOnlyList<BookPageInfo> pages, PagesAhead? ahead) : ISearchPages
    {
        public async Task<SearchPage> ReadAsync(int page, int pdfLongEdge, CancellationToken cancellationToken) =>
            new(await files.ReadPageAsync(book, pages[page - 1], cancellationToken, ahead));

        public ValueTask DisposeAsync() => ahead?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    private sealed class PdfFile(PdfPages pdfPages, IPdfRenderer pdf, ReadableBook book) : ISearchPages
    {
        public async Task<SearchPage> ReadAsync(int page, int pdfLongEdge, CancellationToken cancellationToken)
        {
            if (await pdfPages.ReadConvertedAsync(book, page, cancellationToken) is { } converted)
            {
                return new SearchPage(converted);
            }
            var image = await pdf.GetPageImageAsync(book.Path, page - 1, pdfLongEdge, PdfPriority.Bulk, cancellationToken);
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
