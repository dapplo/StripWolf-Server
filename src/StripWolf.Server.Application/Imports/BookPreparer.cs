namespace StripWolf.Server.Application.Imports;

/// <summary>
/// The steps a new book file goes through before it is moved into a library, shared by the import folders and the browser uploads
/// that detect their series (docs/imports.md): converted to CBZ first when the library would convert it (so the barcode and OCR read
/// the CBZ, and the CBZ is what is placed), and written with the gaps of its ComicInfo.xml filled (<see cref="PlacedComicInfo"/>).
/// </summary>
public sealed class BookPreparer(ConversionService converter, IComicFiles comicFiles, IPdfRenderer pdf, DiskSpace disk, StripWolfOptions options,
    ILogger<BookPreparer> logger)
{
    /// <summary>Pages without their sizes; a PDF's pages and content kind through PDFium</summary>
    public BookAnalysisOptions AnalysisOptions => new() { AnalyzeDimensions = false, Pdf = pdf };

    /// <summary>
    /// Analyzes a file that is no book yet. A PDF that PDFium cannot read is analyzed as before PDFium (no pages, stored as a
    /// download-only file, as an upload always was), so it is not refused here.
    /// </summary>
    public Task<BookAnalysis> AnalyzeAsync(string path, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            var analysis = comicFiles.Analyze(path, AnalysisOptions, cancellationToken);
            return analysis.Format == BookFormat.Pdf && analysis.Status != MediaStatus.Ready
                ? comicFiles.Analyze(path, new BookAnalysisOptions { AnalyzeDimensions = false }, cancellationToken)
                : analysis;
        }, cancellationToken);

    /// <summary>Analyzes a file with the width and height of every page (read from the image headers), to compare its quality</summary>
    public Task<BookAnalysis> AnalyzeWithSizesAsync(string path, CancellationToken cancellationToken) =>
        Task.Run(() => comicFiles.Analyze(path, new BookAnalysisOptions { AnalyzeDimensions = true }, cancellationToken), cancellationToken);

    /// <summary>
    /// Converts <paramref name="path"/> into the CBZ <paramref name="work"/> when <paramref name="library"/> would convert it
    /// (<see cref="ConversionService.ConvertsBeforePlacing"/>), and reads that. Null when it is not converted: not needed, too little
    /// free space (three times its size), or the conversion failed (then the file is placed as it is and the library converts it
    /// later like any book). <paramref name="label"/> names the file in the log.
    /// </summary>
    public async Task<IsbnScanFile?> ConvertAsync(Library library, string path, BookFormat format, BookAnalysis analysis, string work, string label,
        CancellationToken cancellationToken)
    {
        if (!ConversionService.ConvertsBeforePlacing(library, format, analysis))
        {
            return null;
        }
        var folder = Path.GetDirectoryName(work)!;
        Directory.CreateDirectory(folder);
        // a PDF's rendered pages can be larger than the PDF
        var needed = (new FileInfo(path).Length * 3) + Math.Max(0, options.UploadReserveBytes);
        if (disk.Available(folder) < needed)
        {
            logger.LogWarning("{File} is not converted before it is placed: not enough free disk space", label);
            return null;
        }
        var part = $"{work}.part";
        try
        {
            var comicInfo = analysis.ComicInfo ?? (analysis.Epub?.Metadata is { } metadata ? comicFiles.ToComicInfo(metadata) : new ComicInfo());
            await converter.ConvertFileAsync(path, format, analysis, comicInfo, part, cancellationToken);
            File.Move(part, work, overwrite: true);
            var converted = await AnalyzeAsync(work, cancellationToken);
            if (converted.Pages.Count != analysis.Pages.Count || UploadService.Problem(converted, BookFormat.Cbz, new FileInfo(work).Length) is not null)
            {
                throw new InvalidDataException($"The CBZ has {converted.Pages.Count} readable pages, the file {analysis.Pages.Count}");
            }
            logger.LogInformation("{File} converted to CBZ ({Pages} pages) before it is placed", label, converted.Pages.Count);
            return new IsbnScanFile(work, BookFormat.Cbz, converted);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("{File} could not be converted before it is placed: {Reason}", label, exception.Message);
            Delete(work);
            return null;
        }
        finally
        {
            Delete(part);
        }
    }

    /// <summary>
    /// Writes <paramref name="source"/> to <paramref name="destination"/> (a new file) for placing: a CBZ with the gaps of its
    /// ComicInfo.xml filled, anything else (or a CBZ with nothing to fill) copied as it is. True when ComicInfo.xml was filled.
    /// </summary>
    public async Task<bool> WriteForPlacingAsync(string source, ComicInfoGaps gaps, string destination, CancellationToken cancellationToken)
    {
        if (await TryWriteFilledAsync(source, gaps, destination, cancellationToken))
        {
            return true;
        }
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous);
        await input.CopyToAsync(output, 1024 * 1024, cancellationToken);
        await output.FlushAsync(cancellationToken);
        output.Flush(flushToDisk: true);
        return false;
    }

    /// <summary>
    /// Writes a CBZ <paramref name="source"/> to <paramref name="destination"/> (a new file) with the gaps of its ComicInfo.xml filled;
    /// false (nothing written) for any other file, or when there is nothing to fill
    /// </summary>
    public async Task<bool> TryWriteFilledAsync(string source, ComicInfoGaps gaps, string destination, CancellationToken cancellationToken)
    {
        var size = new FileInfo(source).Length;
        return comicFiles.DetectFormat(source)?.Format == BookFormat.Cbz
            && await PlacedComicInfo.WriteFilledAsync(source, destination, gaps, (size * 20) + (64L * 1024 * 1024), cancellationToken);
    }

    /// <summary>Deletes a work file; a failure is only logged</summary>
    public void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug("{File} could not be deleted: {Reason}", path, exception.Message);
        }
    }
}
