namespace StripWolf.Server.Application.Identification;

/// <summary>What the shared searches (<see cref="BarcodeSearch"/>, <see cref="TextSearch"/>) need of the server: its image decoder, barcode reader and background threads</summary>
public class SearchTools(IBarcodeReader barcodeReader, IImageProcessor images, IdentificationWorkers workers, BackgroundThreads background, ILogger<SearchTools> logger) : ISearchTools
{
    /// <summary>
    /// As many pages read by OCR at a time as the library's search reads books (<see cref="IdentificationWorkers.OcrBooks"/>),
    /// whoever reads them: the search, and an import or an upload identifying a new file (<see cref="OcrService.FindIsbnAsync"/>) at
    /// the same time take turns per page, so their working memory (about 150 MB a page) adds up to no more than the setting allows
    /// </summary>
    private readonly PriorityGate _recognition = new(() => workers.OcrBooks, reservedSlots: 0);

    public int BarcodeVersion => barcodeReader.Version;

    public int BarcodeLongEdge => barcodeReader.MinLongEdge;

    public BarcodeResult? FindBarcode(LuminanceImage page) => barcodeReader.Find(page);

    public BarcodeResult? FindBarcode(ReadOnlySpan<byte> pixels, int width, int height, int bytesPerPixel) => barcodeReader.FindInPixels(pixels, width, height, bytesPerPixel);

    public Task<T> ReadGreyAsync<T>(Stream encoded, int minLongEdge, Func<LuminanceImage, T> work, CancellationToken cancellationToken) =>
        images.ReadLuminanceAsync(encoded, minLongEdge, work, cancellationToken, WorkPriority.Background);

    public Task<T> RunAsync<T>(Func<T> work, CancellationToken cancellationToken) => background.Run(work, cancellationToken);

    public async Task<T> RecognizeAsync<T>(Func<T> work, CancellationToken cancellationToken)
    {
        using var turn = await _recognition.EnterAsync(WorkPriority.Background, cancellationToken);
        return await background.Run(work, cancellationToken);
    }

    public void LogDetail(string message) => logger.LogDebug("{Detail}", message);
}
