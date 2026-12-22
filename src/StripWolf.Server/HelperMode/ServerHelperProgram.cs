using StripWolf.Formats.Ocr;
using StripWolf.Helpers;
using StripWolf.Server.Application.Identification;
using StripWolf.Server.Application.Imaging;

namespace StripWolf.Server.HelperMode;

/// <summary>This program as a helper (docs/helpers.md): the page readers, decoders and models of the server, without its catalogue</summary>
internal sealed class ServerHelperProgram(IBarcodeReader barcodeReader, IImageProcessor images, IdentificationWorkers workers, BackgroundThreads background,
    ITextRecognition engine, SearchPageFiles files, ArchiveCache archives, StripWolfOptions options, ILogger<ServerHelperProgram> logger)
    : SearchTools(barcodeReader, images, workers, background, logger), IHelperProgram
{
    private readonly BackgroundThreads _background = background;
    private readonly IdentificationWorkers _workers = workers;

    public string Version => ServerVersion.Current;

    /// <summary>The speed, whatever the settings of a server say (its hours are not this computer's)</summary>
    public string Speed
    {
        get => SearchSpeeds.Known(options.IdentificationSpeed);
        set => (options.IdentificationSpeed, options.IdentificationSlot) = (value, "");
    }

    public bool CanReadText => engine.IsAvailable;

    public int SearchesAtOnce => CanReadText ? _workers.OcrBooks : _workers.Books;

    public Task<ITextReader> LoadTextReaderAsync(int detectionSide, CancellationToken cancellationToken)
    {
        // the same for every search: it is the server's
        options.Ocr.DetectionSide = detectionSide;
        return _background.Run(engine.Load, cancellationToken);
    }

    public ISearchPages? Open(HelperBook book, string? file, string? converted, IReadOnlyCollection<int> wanted)
    {
        var path = file ?? converted!;
        var info = new BookFileInfo(book.Id, "", book.LibraryId, "", path, book.File.Size, book.File.Modified, "", "READY", book.MediaType, book.Pages.Length,
            false, Solid: book.Solid, ConvertedFile: converted);
        var pages = book.Pages.Select(page => new BookPageInfo(page.Number, page.FileName, page.MediaType, page.Width, page.Height, page.FileSize, page.PageType,
            page.DoublePage, page.Bookmark, page.Skip, page.Crc32)).ToList();
        // a place of its own in the archive cache while the book is searched (several are at the same time)
        var place = archives.ReserveForBackgroundWork();
        return new OpenBook(files.Open(new ReadableBook(info, path), pages, wanted), archives, place, file, converted);
    }

    public void ReleaseMemory() => NativeHeap.Trim();

    public void LogWarning(string message, Exception? exception = null) => logger.LogWarning(exception, "{Warning}", message);

    /// <summary>The pages of a book's file, which is closed with them</summary>
    private sealed class OpenBook(ISearchPages pages, ArchiveCache archives, IDisposable place, string? file, string? converted) : ISearchPages
    {
        public Task<SearchPage> ReadAsync(int page, int pdfLongEdge, CancellationToken cancellationToken) => pages.ReadAsync(page, pdfLongEdge, cancellationToken);

        public async ValueTask DisposeAsync()
        {
            await pages.DisposeAsync();
            foreach (var used in new[] { file, converted })
            {
                if (used is not null)
                {
                    archives.ReleaseAfterBackgroundWork(used);
                }
            }
            place.Dispose();
        }
    }
}
