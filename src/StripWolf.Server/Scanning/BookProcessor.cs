using StripWolf.Server.Configuration;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Core.Analysis;
using StripWolf.Server.Core.Archives;
using StripWolf.Server.Core.Epub;
using StripWolf.Server.Core.Formats;
using StripWolf.Server.Core.Hashing;
using StripWolf.Server.Core.Images;
using StripWolf.Server.Core.IO;
using StripWolf.Server.Core.Metadata;
using StripWolf.Server.Core.Pdf;
using StripWolf.Server.Data;
using StripWolf.Server.Data.Repositories;
using StripWolf.Server.Reading;

namespace StripWolf.Server.Scanning;

/// <summary>Outcome of processing one book: whether it is readable and what its ComicInfo says about the series</summary>
public sealed record BookProcessResult(bool Ready, SeriesPatch? SeriesPatch);

/// <summary>
/// The per-book steps of a scan: analyze the file (Core's <see cref="BookAnalyzer"/>), store media and pages, apply ComicInfo
/// to the book (unless locked, honouring the library's import flags), add it to read lists, generate the cover thumbnail.
/// Runs on the single background worker, one book at a time.
/// </summary>
public sealed class BookProcessor(
    ScanRepository scans,
    BookRepository books,
    ThumbnailRepository thumbnails,
    ReadListRepository readLists,
    ThumbnailFiles thumbnailFiles,
    ImageService images,
    PdfService pdf,
    TaskQueue queue,
    StripWolfOptions options,
    ILogger<BookProcessor> logger)
{
    /// <summary>
    /// Analyzes a book and stores everything derived from it. With <paramref name="hash"/> the file is hashed first: one
    /// sequential read that leaves the file in the page cache for the analysis and the cover, instead of a second pass over the
    /// library later. The series aggregates are not refreshed; the caller does that once per series.
    /// </summary>
    public async Task<BookProcessResult> ProcessAsync(BookFileInfo book, LibraryDto library, CancellationToken cancellationToken, bool hash = false)
    {
        var path = LibraryRoots.ResolveBookPath(book.Url, library.Root);
        BookAnalysis analysis;
        if (path is null)
        {
            analysis = new BookAnalysis { Status = MediaStatus.Error, Comment = MediaComments.FileNotFound, Detail = "The file is missing or outside the library root" };
        }
        else
        {
            if (hash)
            {
                await HashAsync(book, path, cancellationToken);
            }
            var analysisOptions = new BookAnalysisOptions { AnalyzeDimensions = library.AnalyzeDimensions, Pdf = pdf };
            analysis = await Task.Run(() => BookAnalyzer.Analyze(path, analysisOptions, cancellationToken), cancellationToken);
        }

        if (analysis.Status != MediaStatus.Ready)
        {
            // a text EPUB is download-only by design, not a problem
            logger.Log(analysis.ContentKind == BookContentKind.Text ? LogLevel.Information : LogLevel.Warning,
                "Book {BookId} ({Name}) is {Status}: {Comment} {Detail}", book.Id, book.Name, analysis.Status.ToKomgaName(), analysis.Comment, analysis.Detail);
        }

        // ComicInfo's <Pages>: types, double page, bookmark; declared dimensions only where the server measured none
        var pageData = ComicInfoPages.Map(analysis.Pages.Count, library.ImportComicInfoBook ? analysis.ComicInfo : null);
        // A PDF's outline gives its pages bookmarks (the first entry pointing at a page wins)
        var outline = new Dictionary<int, string>();
        foreach (var entry in analysis.Pdf?.Outline ?? [])
        {
            if (entry.PageIndex >= 0 && entry.PageIndex < analysis.Pages.Count)
            {
                outline.TryAdd(entry.PageIndex, entry.Title);
            }
        }
        await scans.SaveAnalysisAsync(book.Id, new MediaAnalysis(
            analysis.Status.ToKomgaName(),
            analysis.MediaType ?? "",
            analysis.Comment ?? "",
            analysis.Pages.Select((page, i) => new MediaPageInput(page.FileName, page.MediaType, page.Width ?? pageData[i].Width, page.Height ?? pageData[i].Height,
                page.Size, PageType: pageData[i].Type, DoublePage: pageData[i].DoublePage, Bookmark: pageData[i].Bookmark ?? outline.GetValueOrDefault(i))).ToList(),
            EpubDivinaCompatible: analysis.Format == BookFormat.Epub && analysis.Status == MediaStatus.Ready,
            ContentKind: analysis.ContentKind?.ToApiName(), Solid: analysis.IsSolid), cancellationToken);

        SeriesPatch? seriesPatch = null;
        if (analysis.ComicInfo is { } comicInfo)
        {
            await ApplyBookMetadataAsync(book.Id, comicInfo, library, cancellationToken, refreshSeries: false);
            seriesPatch = ComicInfoMapping.ToSeriesPatch(comicInfo, library.ImportComicInfoSeriesAppendVolume);
        }
        else if (analysis.Epub is { } epub)
        {
            // EPUB package metadata, with Komga's importEpubBook / importEpubSeries switches (the comicInfo block stays empty)
            var fromEpub = EpubReader.ToComicInfo(epub.Metadata);
            if (library.ImportEpubBook)
            {
                await scans.ApplyBookMetadataAsync(book.Id, ComicInfoMapping.ToBookMetadata(fromEpub), cancellationToken, refreshSeries: false);
            }
            if (library.ImportEpubSeries)
            {
                seriesPatch = ComicInfoMapping.ToSeriesPatch(fromEpub, appendVolume: false);
            }
        }
        if (analysis.ComicInfo is null || !library.ImportComicInfoBook)
        {
            await scans.SaveComicInfoAsync(book.Id, null, cancellationToken);
        }

        var ready = analysis.Status == MediaStatus.Ready && analysis.Pages.Count > 0;
        if (ready && path is not null && analysis.Format is BookFormat.Pdf)
        {
            var cover = ComicInfoPages.CoverPage(pageData.Select(data => data.Type).ToList());
            await GeneratePdfCoverAsync(book.Id, path, cover - 1, cancellationToken);
        }
        else if (ready && path is not null && analysis.Format is { } format)
        {
            // the first page typed FrontCover, else the first image
            var cover = ComicInfoPages.CoverPage(pageData.Select(data => data.Type).ToList());
            await GenerateCoverAsync(book.Id, path, format, analysis.Pages[cover - 1].FileName, cancellationToken);
        }
        else if (path is not null && analysis.Format is BookFormat.Epub && analysis.CoverEntryName is { } coverEntry)
        {
            // a text EPUB keeps its cover image
            await GenerateCoverAsync(book.Id, path, BookFormat.Epub, coverEntry, cancellationToken);
        }
        if (ready && (library.ConvertToCbz || options.ConvertOnScan) && (analysis.Format is BookFormat.Pdf or BookFormat.Epub || analysis.IsSolid))
        {
            queue.Enqueue(new ConvertLibraryTask(library.Id));
        }
        return new BookProcessResult(ready, seriesPatch);
    }

    /// <summary>Applies a book's ComicInfo (book metadata and read lists, per the library's import flags)</summary>
    public async Task ApplyBookMetadataAsync(string bookId, ComicInfo comicInfo, LibraryDto library, CancellationToken cancellationToken, bool refreshSeries = true)
    {
        if (library.ImportComicInfoBook)
        {
            await scans.ApplyBookMetadataAsync(bookId, ComicInfoMapping.ToBookMetadata(comicInfo), cancellationToken, refreshSeries);
            await scans.SaveComicInfoAsync(bookId, ComicInfoMapping.ToComicInfoInput(comicInfo), cancellationToken);
        }
        if (library.ImportComicInfoReadList)
        {
            foreach (var entry in ComicInfoMapping.ToReadLists(comicInfo))
            {
                await readLists.AddBookByNameAsync(entry.Name, bookId, entry.Number, cancellationToken);
            }
        }
    }

    /// <summary>
    /// Metadata refresh of an analyzed book: applies ComicInfo's page information to the stored pages and regenerates the cover
    /// when the FrontCover page changed (per the library's ComicInfo book import flag)
    /// </summary>
    public async Task RefreshPagesAsync(string bookId, string path, ComicInfo comicInfo, LibraryDto library, CancellationToken cancellationToken)
    {
        if (!library.ImportComicInfoBook || await books.GetPageInfosAsync(bookId, LibraryAccess.System, cancellationToken) is not { Count: > 0 } pages)
        {
            return;
        }
        var result = await scans.ApplyPageMetadataAsync(bookId, ComicInfoMapping.ToPageMetadata(pages.Count, comicInfo), cancellationToken);
        if (result.Found && result.CoverPage != result.PreviousCoverPage && result.CoverPage <= pages.Count)
        {
            await GenerateCoverAsync(bookId, path, null, pages[result.CoverPage - 1].FileName, cancellationToken);
        }
    }

    /// <summary>Reads ComicInfo.xml of a book without a full analysis (metadata refresh, series aggregation); null when absent or unreadable</summary>
    public ComicInfo? ReadComicInfo(string path)
    {
        try
        {
            using var archive = BookArchive.Open(path);
            var entry = archive.Entries
                .Where(candidate => ComicInfoParser.IsComicInfoFileName(candidate.Name))
                .OrderBy(candidate => candidate.Name.Length)
                .FirstOrDefault();
            if (entry is null)
            {
                return null;
            }
            using var stream = archive.OpenEntry(entry);
            return ComicInfoParser.Parse(stream);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogDebug(exception, "Could not read ComicInfo.xml of {File}", Path.GetFileName(path));
            return null;
        }
    }

    /// <summary>Computes and stores the XXH128 hash of a book file</summary>
    public async Task HashAsync(BookFileInfo book, LibraryDto library, CancellationToken cancellationToken)
    {
        if (LibraryRoots.ResolveBookPath(book.Url, library.Root) is { } path)
        {
            await HashAsync(book, path, cancellationToken);
        }
    }

    private async Task HashAsync(BookFileInfo book, string path, CancellationToken cancellationToken)
    {
        try
        {
            var hash = await FileHasher.ComputeXxh128Async(path, cancellationToken);
            await scans.SetFileHashAsync(book.Id, hash, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Could not hash book {BookId}: {Reason}", book.Id, exception.Message);
        }
    }

    /// <summary>
    /// Makes a book's generated cover again for the current cover box (after <c>ThumbnailWidth</c>/<c>ThumbnailHeight</c> changed): from
    /// the book's cover page when the book is READY, otherwise (a text EPUB's cover image, a missing file) by scaling the stored cover
    /// down when it is larger than the box. Failures are logged and leave the old cover.
    /// </summary>
    public async Task RegenerateCoverAsync(BookFileInfo book, string? path, CancellationToken cancellationToken)
    {
        if (book.MediaStatus == "READY" && path is not null && File.Exists(path)
            && await books.GetPageInfosAsync(book.Id, LibraryAccess.System, cancellationToken) is { Count: > 0 } pages)
        {
            var cover = ComicInfoPages.CoverPage(pages.Select(page => page.PageType).ToList());
            var format = BookFormats.FromMediaType(book.MediaType);
            if (format == BookFormat.Pdf)
            {
                await GeneratePdfCoverAsync(book.Id, path, cover - 1, cancellationToken);
            }
            else
            {
                await GenerateCoverAsync(book.Id, path, format, pages[cover - 1].FileName, cancellationToken);
            }
            return;
        }
        var stored = (await thumbnails.ListAsync(ThumbnailOwner.Book, book.Id, cancellationToken)).FirstOrDefault(thumbnail => thumbnail.Type == ThumbnailType.Generated);
        if (stored is null || (stored.Width <= options.ThumbnailWidth && stored.Height <= options.ThumbnailHeight) || thumbnailFiles.Find(stored.FileName) is not { } file)
        {
            return;
        }
        try
        {
            var thumbnail = await thumbnailFiles.WriteAsync("b", book.Id, ThumbnailType.Generated, async destination =>
            {
                await using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 16 * 1024, FileOptions.Asynchronous);
                return await images.CreateThumbnailAsync(source, destination, options.ThumbnailWidth, options.ThumbnailHeight, cancellationToken);
            }, cancellationToken);
            var added = await thumbnails.AddAsync(ThumbnailOwner.Book, book.Id, thumbnail, select: stored.Selected, replaceSameType: true, cancellationToken);
            thumbnailFiles.Delete(added.RemovedFiles);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("The cover of book {BookId} could not be scaled down: {Reason}", book.Id, exception.Message);
        }
    }

    private async Task GeneratePdfCoverAsync(string bookId, string path, int pageIndex, CancellationToken cancellationToken)
    {
        try
        {
            var thumbnail = await thumbnailFiles.WriteAsync("b", bookId, ThumbnailType.Generated, async destination =>
            {
                await using var page = new PooledBufferStream();
                // Rendered at twice the cover box (enough for a sharp thumbnail; a page's own JPEG is used as it is)
                await pdf.WritePageJpegAsync(path, pageIndex, Math.Max(options.ThumbnailWidth, options.ThumbnailHeight) * 2, 90, PdfPriority.Background, page, cancellationToken);
                page.Position = 0;
                return await images.CreateThumbnailAsync(page, destination, options.ThumbnailWidth, options.ThumbnailHeight, cancellationToken);
            }, cancellationToken);
            var added = await thumbnails.AddAsync(ThumbnailOwner.Book, bookId, thumbnail, select: false, replaceSameType: true, cancellationToken);
            thumbnailFiles.Delete(added.RemovedFiles);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("No cover for book {BookId}: {Reason}", bookId, exception.Message);
        }
    }

    private async Task GenerateCoverAsync(string bookId, string path, BookFormat? format, string entryName, CancellationToken cancellationToken)
    {
        try
        {
            var thumbnail = await thumbnailFiles.WriteAsync("b", bookId, ThumbnailType.Generated, async destination =>
            {
                using var archive = BookArchive.Open(path, null, format);
                var entry = archive.FindEntry(entryName) ?? throw new InvalidDataException("The cover page is gone");
                await using var source = archive.OpenEntry(entry);
                return await images.CreateThumbnailAsync(source, destination, options.ThumbnailWidth, options.ThumbnailHeight, cancellationToken);
            }, cancellationToken);
            var added = await thumbnails.AddAsync(ThumbnailOwner.Book, bookId, thumbnail, select: false, replaceSameType: true, cancellationToken);
            thumbnailFiles.Delete(added.RemovedFiles);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("No cover for book {BookId}: {Reason}", bookId, exception.Message);
        }
    }
}
