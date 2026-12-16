using StripWolf.Server.Application.Barcodes;
using StripWolf.Server.Application.Ocr;

namespace StripWolf.Server.Application.Imports;

/// <summary>The file the ISBN is searched in (barcode, OCR): the CBZ a file was converted to before it is placed, or the file itself</summary>
public sealed record IsbnScanFile(string Path, BookFormat Format, BookAnalysis Analysis);

/// <summary>
/// Works out which series a book file belongs to: the clues it gives about itself (ComicInfo.xml, EPUB metadata, file and folder
/// name and, when asked and the library allows them, its barcode's ISBN and the online catalogues for that ISBN) and the plan they
/// make among the library's series. Shared by the import folders and browser uploads (docs/imports.md).
/// </summary>
public sealed class BookIdentifier(
    IImportRepository repository,
    IComicFiles comicFiles,
    IBarcodeReader barcodeReader,
    IImageProcessor images,
    IBookCatalogues catalogues,
    OcrService ocr,
    ILogger<BookIdentifier> logger)
{
    /// <summary>
    /// What the file says about itself (<paramref name="relativePath"/>: its path in the import folder, or just the file name), and
    /// with <paramref name="isbnSources"/> what its ISBN says (barcode, imprint-page OCR and catalogues, when the library allows
    /// them). The barcode and the OCR read <paramref name="scanFile"/> when given (the CBZ the file was converted to: a PDF's or solid
    /// archive's pages are read there once, not rendered or decompressed twice), else the file itself.
    /// </summary>
    public async Task<List<ImportClue>> CluesAsync(Library library, string path, string relativePath, BookFormat format, BookAnalysis analysis, NamingRules rules,
        bool isbnSources, CancellationToken cancellationToken, IsbnScanFile? scanFile = null)
    {
        var clues = new List<ImportClue>();
        if (analysis.ComicInfo is { } comicInfo)
        {
            clues.Add(new ImportClue(ImportSources.ComicInfo, Clean(comicInfo.Series), Clean(comicInfo.Number), Clean(comicInfo.Title), Isbn.Normalize(comicInfo.GTIN)));
        }
        if (analysis.Epub?.Metadata is { } metadata)
        {
            var fromEpub = comicFiles.ToComicInfo(metadata);
            clues.Add(new ImportClue(ImportSources.Epub, Clean(fromEpub.Series), Clean(fromEpub.Number), Clean(fromEpub.Title),
                Isbn.Normalize(metadata.Isbn) ?? Isbn.Normalize(fromEpub.GTIN)));
        }
        var baseName = BaseName(relativePath);
        var parsed = BookNameParser.Parse(baseName, rules);
        clues.Add(new ImportClue(ImportSources.FileName, parsed.Series, parsed.Number, parsed.Title));
        var parent = relativePath.Contains('/') ? relativePath[..relativePath.LastIndexOf('/')] : null;
        if (parent is not null)
        {
            var folderName = parent.Contains('/') ? parent[(parent.LastIndexOf('/') + 1)..] : parent;
            clues.Add(new ImportClue(ImportSources.Folder, SeriesNameChooser.Choose(folderName, [parsed.Series], rules)));
        }

        var isbn = clues.Select(clue => clue.Isbn).FirstOrDefault(value => value is not null);
        if (!isbnSources)
        {
            return clues;
        }
        var scan = scanFile ?? new IsbnScanFile(path, format, analysis);
        // a solid archive or a PDF that is not converted is not searched (reading its pages costs too much here; the library's
        // searches find its ISBN once it is a book)
        var searchable = !scan.Analysis.IsSolid && scan.Analysis.Pages.Count > 0 && scan.Format is not (BookFormat.Pdf or BookFormat.Acbf);
        if (isbn is null && library.ImportBarcodeIsbn && searchable)
        {
            isbn = await ReadBarcodeAsync(scan.Path, scan.Format, scan.Analysis.Pages, cancellationToken);
            if (isbn is not null)
            {
                clues.Add(new ImportClue(ImportSources.Barcode, Isbn: isbn));
            }
        }
        if (isbn is null && library.ImportOcrIsbn && searchable)
        {
            // the library's learned page order (docs/ocr.md, "Learned order")
            var order = await ocr.PageOrderAsync(library.Id, cancellationToken);
            isbn = await ocr.FindIsbnAsync(scan.Path, scan.Format, scan.Analysis.Pages, order, cancellationToken);
            if (isbn is not null)
            {
                clues.Add(new ImportClue(ImportSources.Ocr, Isbn: isbn));
            }
        }
        if (isbn is not null && library.LookupIsbnMetadata)
        {
            foreach (var source in catalogues.SourcesFor(isbn))
            {
                if (catalogues.BlockedUntil(source) is not null)
                {
                    continue;
                }
                var answer = await catalogues.LookupAsync(source, isbn, cancellationToken);
                if (answer is { Outcome: CatalogueOutcome.Found, Record: { } record } && (record.Series is not null || record.Title is not null))
                {
                    clues.Add(new ImportClue(ImportSources.Catalogue, Clean(record.Series), Clean(record.Number), Clean(record.Title), isbn, source));
                    if (record.Series is not null)
                    {
                        break;
                    }
                }
            }
        }
        return clues;
    }

    /// <summary>The ISBN of the first barcode on the pages the library's search reads (<see cref="BarcodePages"/>), if that is one</summary>
    private async Task<string?> ReadBarcodeAsync(string path, BookFormat format, IReadOnlyList<BookPage> pages, CancellationToken cancellationToken)
    {
        try
        {
            using var archive = comicFiles.Open(path, format: format);
            foreach (var number in BarcodePages.Candidates(pages.Count))
            {
                if (archive.FindEntry(pages[number - 1].FileName) is not { } entry)
                {
                    continue;
                }
                await using var page = archive.OpenEntry(entry);
                if (await images.ReadLuminanceAsync(page, barcodeReader.MinLongEdge, barcodeReader.Find, cancellationToken, WorkPriority.Background) is { } result)
                {
                    // the first barcode is the book's: a UPC on the front cover is not an ISBN, and no other page holds one then
                    return result.Isbn;
                }
            }
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogDebug(exception, "The barcode of {Path} could not be read", path);
            return null;
        }
    }

    /// <summary>
    /// Plans where a file goes (<see cref="ImportPlanner"/>) among the library's series, with the numbers taken in the series it
    /// points at
    /// </summary>
    public async Task<ImportPlan> PlanAsync(Library library, IReadOnlyList<ImportClue> clues, string baseName, NamingRules rules, CancellationToken cancellationToken)
    {
        var series = (await repository.SeriesAsync(library.Id, cancellationToken))
            .Select(entry => entry.Candidate with { Folder = UploadService.RelativeSeriesFolder(library, entry.Url) })
            .ToList();
        // only the series the plan points at needs its numbers: planned once without, then again with them
        var numbers = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        var plan = ImportPlanner.Plan(clues, series, id => numbers.TryGetValue(id, out var set) ? set : new HashSet<string>(), baseName, rules);
        if (plan.Target?.SeriesId is { } seriesId)
        {
            var taken = (await repository.NumbersAsync(seriesId, cancellationToken)).Select(ImportPlanner.NormalizeNumber).OfType<string>().ToHashSet(StringComparer.Ordinal);
            numbers[seriesId] = taken;
            plan = ImportPlanner.Plan(clues, series, id => numbers.TryGetValue(id, out var set) ? set : new HashSet<string>(), baseName, rules);
        }
        return plan;
    }

    /// <summary>The file name without folder and book extension</summary>
    public static string BaseName(string relative)
    {
        var name = relative.Contains('/') ? relative[(relative.LastIndexOf('/') + 1)..] : relative;
        while (BookFormats.IsBookFile(name))
        {
            name = name[..^Path.GetExtension(name).Length];
        }
        return name;
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
