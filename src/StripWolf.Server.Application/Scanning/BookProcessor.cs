using StripWolf.Formats.Panels;
using System.Diagnostics;

namespace StripWolf.Server.Application.Scanning;

/// <summary>Outcome of processing one book: whether it is readable and what its ComicInfo says about the series</summary>
/// <param name="Problem">The analysis ended in ERROR or UNSUPPORTED (not a text EPUB, which is download-only by design)</param>
/// <param name="Ignored">The book is out of the catalogue now (a text book, or ignored by an admin; docs/architecture.md, "Text books and the ignored files list")</param>
public sealed record BookProcessResult(bool Ready, SeriesPatch? SeriesPatch, bool Problem = false, bool Ignored = false);

/// <summary>What <see cref="BookProcessor.MeasureAsync"/> read and how long each step of the book took</summary>
public readonly record struct ScanMeasure(long Bytes, TimeSpan Read, TimeSpan Analysis, TimeSpan Cover);

/// <summary>
/// The per-book steps of a scan: analyze the file (<see cref="IComicFiles"/>), store media and pages, apply ComicInfo
/// to the book (unless locked, honouring the library's import flags), add it to read lists, generate the cover thumbnail.
/// A scan runs these steps for several books at once (<see cref="ScanSettings"/>), so this class keeps no state per book.
/// </summary>
public sealed class BookProcessor(
    IComicFiles comicFiles,
    IScanRepository scans,
    IBookRepository books,
    IThumbnailRepository thumbnails,
    IReadListRepository readLists,
    IDamagedPageRepository damagedPages,
    ThumbnailFiles thumbnailFiles,
    IImageProcessor images,
    IPdfRenderer pdf,
    TaskQueue queue,
    StripWolfOptions options,
    Infrastructure.BackgroundThreads background,
    ILogger<BookProcessor> logger)
{
    /// <summary>
    /// The largest file that <see cref="ProcessAsync(BookFileInfo, Library, CancellationToken, bool, bool, SemaphoreSlim?, int)"/> reads through without hashing it: above it the analysis reads only the parts
    /// it needs (a large PDF or EPUB needs few of its bytes)
    /// </summary>
    public const long ReadThroughMaxBytes = 512L * 1024 * 1024;

    /// <summary>
    /// The limit on a scan's whole-file reads in flight at once (<see cref="ScanSettings.DiskReads"/>: the library's
    /// <see cref="Library.ScanDiskReads"/>, else the server's <see cref="StripWolfOptions.ScanDiskReads"/>); null: no limit, also when
    /// the limit is not below the workers. One per scan, shared by its workers.
    /// </summary>
    public static SemaphoreSlim? CreateDiskReadLimit(ScanSettings settings) =>
        settings.DiskReads > 0 && settings.DiskReads < settings.Workers ? new SemaphoreSlim(settings.DiskReads) : null;

    /// <summary>
    /// Analyzes a book and stores everything derived from it. With <paramref name="hash"/> the file is hashed first: one
    /// sequential read in large pieces that leaves the file in the page cache for the analysis and the cover, instead of a second
    /// pass over the library later. With <paramref name="readThrough"/> and no hash the file is read the same way without hashing
    /// (up to <see cref="ReadThroughMaxBytes"/>): on a NAS disk one sequential read costs less than a small read for every page.
    /// That read waits for a place in <paramref name="diskReads"/> (<see cref="CreateDiskReadLimit"/>) and reads
    /// <paramref name="readSize"/> bytes at a time (0: the library's <see cref="ScanSettings.ReadKilobytes"/>).
    /// The series aggregates are not refreshed; the caller does that once per series.
    /// </summary>
    public async Task<BookProcessResult> ProcessAsync(BookFileInfo book, Library library, CancellationToken cancellationToken, bool hash = false,
        bool readThrough = false, SemaphoreSlim? diskReads = null, int readSize = 0)
    {
        var path = LibraryRoots.ResolveBookPath(book.Url, library);
        readSize = readSize > 0 ? readSize : ScanSettings.For(library, options).ReadBytes;
        try
        {
            return await ProcessAsync(book, library, path, hash, readThrough, diskReads, readSize, cancellationToken);
        }
        finally
        {
            if (path is not null)
            {
                // done with the file: a scan must not leave the whole library in the operating system's cache, which Docker and
                // Synology count as the container's memory
                comicFiles.ForgetCachedFile(path);
            }
        }
    }

    private async Task<BookProcessResult> ProcessAsync(BookFileInfo book, Library library, string? path, bool hash, bool readThrough,
        SemaphoreSlim? diskReads, int readSize, CancellationToken cancellationToken)
    {
        BookAnalysis analysis;
        if (path is null)
        {
            analysis = new BookAnalysis { Status = MediaStatus.Error, Comment = MediaComments.FileNotFound, Detail = "The file is missing or outside the library root" };
        }
        else
        {
            // a hang guard: a stalled share must not keep the book (and every book after it) from being analyzed
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (options.AnalysisTimeoutMinutes > 0)
            {
                limit.CancelAfter(TimeSpan.FromMinutes(options.AnalysisTimeoutMinutes));
            }
            try
            {
                if (hash || (readThrough && book.FileSize <= ReadThroughMaxBytes))
                {
                    // the disk streams this file alone or with few others (ScanDiskReads); the other workers analyze books already read
                    if (diskReads is not null)
                    {
                        await diskReads.WaitAsync(limit.Token);
                    }
                    try
                    {
                        if (hash)
                        {
                            await HashAsync(book, path, readSize, limit.Token);
                        }
                        else
                        {
                            await ReadThroughAsync(path, readSize, limit.Token);
                        }
                    }
                    finally
                    {
                        diskReads?.Release();
                    }
                }
                var analysisOptions = new BookAnalysisOptions { AnalyzeDimensions = library.AnalyzeDimensions, Pdf = pdf };
                analysis = await background.Run(() => comicFiles.Analyze(path, analysisOptions, limit.Token), limit.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                analysis = new BookAnalysis
                {
                    Status = MediaStatus.Error,
                    Comment = MediaComments.UnknownError,
                    Detail = $"The analysis took longer than {options.AnalysisTimeoutMinutes} minutes",
                };
            }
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
        var saved = await scans.SaveAnalysisAsync(book.Id, new MediaAnalysis(
            analysis.Status.ToKomgaName(),
            analysis.MediaType ?? "",
            analysis.Comment ?? "",
            analysis.Pages.Select((page, i) => new MediaPageInput(page.FileName, page.MediaType, page.Width ?? pageData[i].Width, page.Height ?? pageData[i].Height,
                page.Size, PageType: pageData[i].Type, DoublePage: pageData[i].DoublePage, Bookmark: pageData[i].Bookmark ?? outline.GetValueOrDefault(i), Crc32: page.Crc32,
                AcbfPanels: analysis.PageFrames is { } frames && i < frames.Count
                    ? AcbfPanels.FromFrames(frames[i], page.Width ?? pageData[i].Width, page.Height ?? pageData[i].Height)
                    : null)).ToList(),
            EpubDivinaCompatible: analysis.Format == BookFormat.Epub && analysis.Status == MediaStatus.Ready,
            ContentKind: analysis.ContentKind?.ToApiName(), Solid: analysis.IsSolid, Detail: analysis.Detail,
            ContentSamples: analysis.Pdf?.Samples),
            cancellationToken);

        SeriesPatch? seriesPatch = null;
        if (analysis.ComicInfo is { } comicInfo)
        {
            await ApplyBookMetadataAsync(book.Id, comicInfo, library, cancellationToken, refreshSeries: false);
            seriesPatch = ComicInfoMapping.ToSeriesPatch(comicInfo, library.ImportComicInfoSeriesAppendVolume);
        }
        else if (analysis.Epub is { } epub)
        {
            // EPUB package metadata, with Komga's importEpubBook / importEpubSeries switches (the comicInfo block stays empty)
            var fromEpub = comicFiles.ToComicInfo(epub.Metadata);
            if (library.ImportEpubBook)
            {
                await scans.ApplyBookMetadataAsync(book.Id, ComicInfoMapping.ToBookMetadata(fromEpub), cancellationToken, refreshSeries: false);
            }
            if (library.ImportEpubSeries)
            {
                seriesPatch = ComicInfoMapping.ToSeriesPatch(fromEpub, appendVolume: false);
            }
        }
        else if (analysis.Pdf is { } pdfInfo && PdfMetadataFallback.From(pdfInfo.Metadata, book.Name) is { } fromPdf)
        {
            // a PDF's own title, author, subject and keywords fill only what is still empty (docs/architecture.md, "PDF metadata");
            // the title replaces the one made from a file name without a title of its own, as for catalogue lookups
            var parsed = BookNameParser.Parse(book.Name, NamingRules.For(library.NamingLanguages));
            await scans.ApplyPdfMetadataAsync(book.Id, fromPdf, parsed.Title is null ? parsed.CleanName : null, cancellationToken, refreshSeries: false);
        }
        if (analysis.ComicInfo is null || !library.ImportComicInfoBook)
        {
            await scans.SaveComicInfoAsync(book.Id, null, cancellationToken);
        }

        var ready = analysis.Status == MediaStatus.Ready && analysis.Pages.Count > 0;
        if (ready && path is not null && analysis.Format is not null)
        {
            // the first page typed FrontCover, else the first one readers show, by the stored pages: they know a person's page types and
            // the skipped repeated pages (a new analysis keeps their hashes); the part of it a person chose, else the automatic choice
            var cover = await books.GetPageInfosAsync(book.Id, LibraryAccess.System, cancellationToken) is { } stored && stored.Count == analysis.Pages.Count
                ? BookPageInfo.CoverPageOf(stored)
                : ComicInfoPages.CoverPage(pageData.Select(data => data.Type).ToList());
            var sizes = analysis.Pages.Select((page, i) => (page.Width ?? pageData[i].Width, page.Height ?? pageData[i].Height)).ToList();
            var crop = await CoverCropAsync(book.Id, cover, sizes, analysis.ComicInfo?.GetReadingDirection() == ReadingDirections.RightToLeft, cancellationToken);
            if (analysis.Format is BookFormat.Pdf)
            {
                await GeneratePdfCoverAsync(book.Id, path, cover, crop, cancellationToken);
            }
            else
            {
                await GenerateCoverAsync(book.Id, path, analysis.Format, Entry(analysis.Pages[cover - 1].FileName), cover, crop, cancellationToken);
            }
        }
        else if (path is not null && analysis.Format is BookFormat.Epub && analysis.CoverEntryName is { } coverEntry)
        {
            // a text EPUB keeps its cover image
            await GenerateCoverAsync(book.Id, path, BookFormat.Epub, Entry(coverEntry), 0, default, cancellationToken);
        }
        await CheckDamagedPagesAsync(book.Id, path, analysis, cancellationToken);
        if (ready && (library.ConvertToCbz || options.ConvertOnScan) && (analysis.Format is BookFormat.Pdf or BookFormat.Epub || analysis.IsSolid))
        {
            queue.Enqueue(new ConvertLibraryTask(library.Id));
        }
        return new BookProcessResult(ready, seriesPatch, analysis.Status != MediaStatus.Ready && analysis.ContentKind != BookContentKind.Text,
            saved?.IgnoredReason is not null);
    }

    /// <summary>
    /// The analysis reads only the start of each page, so it cannot tell that a damaged page was repaired: the pages of a book with a
    /// known damaged page are read completely, and what is known about it is replaced by what that finds
    /// </summary>
    private async Task CheckDamagedPagesAsync(string bookId, string? path, BookAnalysis analysis, CancellationToken cancellationToken)
    {
        if (!await damagedPages.AnyAsync(bookId, cancellationToken))
        {
            return;
        }
        List<DamagedPage> found = [];
        if (path is not null && analysis is { Status: MediaStatus.Ready, Format: { } format and not BookFormat.Pdf })
        {
            try
            {
                found = await background.Run(() => ReadCompletely(path, format, analysis.Pages, cancellationToken), cancellationToken);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                logger.LogWarning("The damaged pages of book {BookId} could not be checked again: {Reason}", bookId, exception.Message);
                return;
            }
        }
        await damagedPages.ReplaceAsync(bookId, found, cancellationToken);
    }

    /// <summary>
    /// Reads every page in one pass and returns the damaged ones; when the pass ends at a damaged entry (a solid archive), the pages
    /// behind it cannot be read either
    /// </summary>
    private List<DamagedPage> ReadCompletely(string path, BookFormat format, IReadOnlyList<BookPage> pages, CancellationToken cancellationToken)
    {
        var found = new List<DamagedPage>();
        var left = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < pages.Count; i++)
        {
            left.TryAdd(pages[i].FileName, i + 1);
        }
        try
        {
            using var archive = comicFiles.Open(path, null, format);
            archive.ReadEntriesUntil(entry => left.ContainsKey(entry.Name), (entry, stream) =>
            {
                try
                {
                    stream.CopyTo(Stream.Null);
                }
                catch (Exception exception) when (PageDamage.Is(exception))
                {
                    found.Add(PageDamage.Describe(left[entry.Name], entry.Name, exception));
                }
                left.Remove(entry.Name);
                return left.Count > 0;
            }, cancellationToken);
        }
        catch (Exception exception) when (PageDamage.Is(exception))
        {
            found.AddRange(left.Select(page => PageDamage.Describe(page.Value, page.Key, exception)));
        }
        return found;
    }

    /// <summary>
    /// Records that processing a book failed with an unexpected exception: its media becomes ERROR (Komga's ERR_1005) with the
    /// exception's type and message as detail, unless the analysis was stored already (then the stored result stays). A book is
    /// never left UNKNOWN by a failure, so scans do not retry it forever or stop at it.
    /// </summary>
    public async Task<BookProcessResult> RecordFailureAsync(BookFileInfo book, Exception exception, CancellationToken cancellationToken)
    {
        logger.LogError(exception, "Analyzing book {BookId} ({Name}) failed", book.Id, book.Name);
        var saved = await scans.SaveAnalysisAsync(book.Id, new MediaAnalysis(MediaStatus.Error.ToKomgaName(), "", MediaComments.UnknownError, [],
            Detail: $"{exception.GetType().Name}: {exception.Message}"), cancellationToken, onlyIfPending: true);
        return new BookProcessResult(false, null, Problem: true, Ignored: saved?.IgnoredReason is not null);
    }

    /// <summary>Applies a book's ComicInfo (book metadata and read lists, per the library's import flags)</summary>
    public async Task ApplyBookMetadataAsync(string bookId, ComicInfo comicInfo, Library library, CancellationToken cancellationToken, bool refreshSeries = true)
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
    public async Task RefreshPagesAsync(string bookId, string path, ComicInfo comicInfo, Library library, CancellationToken cancellationToken)
    {
        if (!library.ImportComicInfoBook || await books.GetPageInfosAsync(bookId, LibraryAccess.System, cancellationToken) is not { Count: > 0 } pages)
        {
            return;
        }
        var result = await scans.ApplyPageMetadataAsync(bookId, ComicInfoMapping.ToPageMetadata(pages.Count, comicInfo), cancellationToken);
        if (result.Found && result.CoverPage != result.PreviousCoverPage && result.CoverPage <= pages.Count)
        {
            await GenerateCoverAsync(bookId, path, pages, result.CoverPage, cancellationToken);
        }
    }

    /// <summary>
    /// Makes the cover of a book from page <paramref name="coverPage"/> again (a person changed which page is the front cover or which
    /// part of it the cover shows), with the crop a person chose or the automatic one. False when the book's file or page is not there
    /// (the cover stays as it was).
    /// </summary>
    public async Task<bool> RegenerateCoverAsync(BookFileInfo info, Library library, int coverPage, CancellationToken cancellationToken)
    {
        if (LibraryRoots.ResolveBookPath(info.Url, library) is { } path
            && await books.GetPageInfosAsync(info.Id, LibraryAccess.System, cancellationToken) is { } pages && coverPage >= 1 && coverPage <= pages.Count)
        {
            return await GenerateCoverAsync(info.Id, path, pages, coverPage, cancellationToken, pdf: string.Equals(info.MediaType, "application/pdf", StringComparison.OrdinalIgnoreCase));
        }
        return false;
    }

    /// <summary>
    /// The part of the cover page (1-based <paramref name="coverPage"/> of <paramref name="sizes"/>) a book's cover is made from: the crop
    /// a person chose (null: the whole page), else <see cref="CoverCrop.Automatic"/> (a wrap-around scan's front cover, from the page
    /// sizes: the cover is made from it moved to the spine's fold found in the pixels, see <see cref="CoverPart.AlignToFold"/>)
    /// </summary>
    private async Task<CoverPart> CoverCropAsync(string bookId, int coverPage, IReadOnlyList<(int? Width, int? Height)> sizes, bool rightToLeft,
        CancellationToken cancellationToken)
    {
        var setting = await thumbnails.GetBookCoverSettingAsync(bookId, cancellationToken);
        return new CoverPart(ChooseCrop(setting, coverPage, sizes, rightToLeft, useFold: false), AlignToFold: setting is not { Chosen: true });
    }

    /// <summary>The crop a cover is made from; <see cref="AlignToFold"/>: it is the automatic one, to be moved to the spine's fold</summary>
    private readonly record struct CoverPart(CoverCrop? Crop, bool AlignToFold);

    /// <summary>
    /// The crop of a cover: the one a person chose (<paramref name="setting"/>), else the automatic one from the page sizes (right to
    /// left when the series or <paramref name="rightToLeft"/> says so); with <paramref name="useFold"/>, as it was moved to the spine's
    /// fold when the cover was made (<see cref="BookCoverSetting.Fold"/>, while it is from the same cover page and at the same edge)
    /// </summary>
    public static CoverCrop? ChooseCrop(BookCoverSetting? setting, int coverPage, IReadOnlyList<(int? Width, int? Height)> sizes, bool rightToLeft = false,
        bool useFold = true)
    {
        if (setting is { Chosen: true })
        {
            return setting.Crop;
        }
        if (coverPage < 1 || coverPage > sizes.Count)
        {
            return null;
        }
        var cover = sizes[coverPage - 1];
        var automatic = CoverCrop.Automatic(cover.Width, cover.Height, sizes.Where((_, i) => i != coverPage - 1), rightToLeft || setting?.RightToLeft == true);
        return useFold && automatic is not null && setting is { Fold: { } fold } && setting.FoldPage == coverPage && SameEdge(fold, automatic)
            ? fold
            : automatic;
    }

    // both crops lie at the page's left edge, or both at its right edge
    private static bool SameEdge(CoverCrop a, CoverCrop b) =>
        Math.Abs(a.Left) < 1e-6 == Math.Abs(b.Left) < 1e-6 && Math.Abs(a.Left + a.Width - 1) < 1e-6 == Math.Abs(b.Left + b.Width - 1) < 1e-6;

    private async Task<bool> GenerateCoverAsync(string bookId, string path, IReadOnlyList<BookPageInfo> pages, int coverPage, CancellationToken cancellationToken,
        bool pdf = false)
    {
        var crop = await CoverCropAsync(bookId, coverPage, pages.Select(page => (page.Width, page.Height)).ToList(), false, cancellationToken);
        return pdf
            ? await GeneratePdfCoverAsync(bookId, path, coverPage, crop, cancellationToken)
            : await GenerateCoverAsync(bookId, path, null, archive => PageEntryFinder.Find(archive, pages[coverPage - 1], pages.Count), coverPage, crop, cancellationToken);
    }

    /// <summary>
    /// Reads the metadata of a book without a full analysis (metadata refresh, series aggregation): its ComicInfo.xml, else its ACBF
    /// document mapped to ComicInfo (docs/acbf.md); null when absent or unreadable
    /// </summary>
    public ComicInfo? ReadComicInfo(string path)
    {
        try
        {
            using var archive = comicFiles.Open(path);
            return comicFiles.ReadMetadata(archive);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogDebug(exception, "Could not read the metadata of {File}", Path.GetFileName(path));
            return null;
        }
    }

    /// <summary>Computes and stores the XXH128 hash of a book file</summary>
    public async Task HashAsync(BookFileInfo book, Library library, CancellationToken cancellationToken)
    {
        if (LibraryRoots.ResolveBookPath(book.Url, library) is { } path)
        {
            try
            {
                await HashAsync(book, path, ScanSettings.For(library, options).ReadBytes, cancellationToken);
            }
            finally
            {
                comicFiles.ForgetCachedFile(path);
            }
        }
    }

    private async Task HashAsync(BookFileInfo book, string path, int readSize, CancellationToken cancellationToken)
    {
        try
        {
            // a sequential read on a background thread, not async reads that each hold a pool thread while the disk answers
            var hash = await background.Run(() => comicFiles.ComputeHash(path, cancellationToken, readSize), cancellationToken);
            if (await scans.ApplyFileHashAsync(book.Id, hash, cancellationToken)
                && await scans.TakeOverTrashedTwinAsync(book.Id, cancellationToken) is { } takeOver)
            {
                // a copy whose original was deleted: the original's book (progress, metadata, lists) now has this file
                thumbnailFiles.Delete(takeOver.RemovedThumbnailFiles);
                logger.LogInformation("Book {BookId} is the moved file of book {KeptId} (same hash); the older book keeps its history", book.Id, takeOver.KeptBookId);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Could not hash book {BookId}: {Reason}", book.Id, exception.Message);
        }
    }

    private async Task ReadThroughAsync(string path, int readSize, CancellationToken cancellationToken)
    {
        try
        {
            await background.Run(() => comicFiles.ReadThrough(path, cancellationToken, readSize), cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // only a warm-up: the analysis reports what is wrong with the file
            logger.LogDebug("Could not read {File} ahead of its analysis: {Reason}", Path.GetFileName(path), exception.Message);
        }
    }

    private async Task<bool> GeneratePdfCoverAsync(string bookId, string path, int coverPage, CoverPart crop, CancellationToken cancellationToken)
    {
        try
        {
            CoverCrop? used = null;
            var thumbnail = await thumbnailFiles.WriteAsync("b", bookId, ThumbnailType.Generated,
                async destination => { var details = await WritePdfCoverAsync(path, coverPage - 1, crop, destination, cancellationToken); used = details.Crop; return details; },
                cancellationToken);
            var added = await thumbnails.AddAsync(ThumbnailOwner.Book, bookId, thumbnail with { Page = coverPage > 0 ? coverPage : null }, select: false, replaceSameType: true, cancellationToken);
            thumbnailFiles.Delete(added.RemovedFiles);
            await RememberFoldAsync(bookId, coverPage, crop, used, cancellationToken);
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("No cover for book {BookId}: {Reason}", bookId, exception.Message);
            return false;
        }
    }

    /// <summary>The archive entry of a known name</summary>
    private static Func<IComicArchive, ComicArchiveEntry?> Entry(string name) => archive => archive.FindEntry(name);

    private async Task<bool> GenerateCoverAsync(string bookId, string path, BookFormat? format, Func<IComicArchive, ComicArchiveEntry?> findEntry, int coverPage, CoverPart crop,
        CancellationToken cancellationToken)
    {
        try
        {
            CoverCrop? used = null;
            var thumbnail = await thumbnailFiles.WriteAsync("b", bookId, ThumbnailType.Generated,
                async destination => { var details = await WriteCoverAsync(path, format, findEntry, crop, destination, cancellationToken, coverPage > 0 ? (bookId, coverPage) : null); used = details.Crop; return details; },
                cancellationToken);
            var added = await thumbnails.AddAsync(ThumbnailOwner.Book, bookId, thumbnail with { Page = coverPage > 0 ? coverPage : null }, select: false, replaceSameType: true, cancellationToken);
            thumbnailFiles.Delete(added.RemovedFiles);
            await RememberFoldAsync(bookId, coverPage, crop, used, cancellationToken);
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("No cover for book {BookId}: {Reason}", bookId, exception.Message);
            return false;
        }
    }

    /// <summary>
    /// Keeps the automatic crop as it was moved to the spine's fold (<see cref="BookCoverSetting.Fold"/>), so the cover dialog and the 3D
    /// book know the part the cover shows; forgets it for a cover that is not an automatic wrap-around crop
    /// </summary>
    private Task RememberFoldAsync(string bookId, int coverPage, CoverPart crop, CoverCrop? used, CancellationToken cancellationToken) =>
        crop.AlignToFold ? thumbnails.SetBookCoverFoldAsync(bookId, coverPage, crop.Crop is null ? null : used, cancellationToken) : Task.CompletedTask;

    private async Task<ImageDetails> WritePdfCoverAsync(string path, int pageIndex, CoverPart part, Stream destination, CancellationToken cancellationToken)
    {
        var crop = part.Crop;
        await using var page = new PooledBufferStream();
        // Rendered at twice the cover box (enough for a sharp thumbnail; a page's own JPEG is used as it is), larger by the crop's share
        var side = Math.Max(options.ThumbnailWidth, options.ThumbnailHeight) * 2;
        if (crop is { IsWholePage: false })
        {
            side = (int)Math.Ceiling(side * Math.Min(4, 1 / Math.Min(crop.Width, crop.Height)));
        }
        await pdf.WritePageJpegAsync(path, pageIndex, side, 90, PdfPriority.Background, page, cancellationToken);
        page.Position = 0;
        return await images.CreateThumbnailAsync(page, destination, options.ThumbnailWidth, options.ThumbnailHeight, cancellationToken, WorkPriority.Background, crop,
            alignCropToFold: part.AlignToFold);
    }

    private async Task<ImageDetails> WriteCoverAsync(string path, BookFormat? format, Func<IComicArchive, ComicArchiveEntry?> findEntry, CoverPart crop, Stream destination, CancellationToken cancellationToken,
        (string BookId, int Number)? recordDamageAs = null)
    {
        await using var source = await ReadCoverPageRecordingDamageAsync(path, format, findEntry, recordDamageAs, cancellationToken);
        return await images.CreateThumbnailAsync(source, destination, options.ThumbnailWidth, options.ThumbnailHeight, cancellationToken, WorkPriority.Background, crop.Crop,
            alignCropToFold: crop.AlignToFold);
    }

    /// <summary>
    /// The bytes of a cover page, positioned at the start; the caller disposes them. A damaged one is recorded for the page
    /// <paramref name="recordDamageAs"/> names (docs/architecture.md, "Damaged pages").
    /// </summary>
    private async Task<PooledBufferStream> ReadCoverPageRecordingDamageAsync(string path, BookFormat? format, Func<IComicArchive, ComicArchiveEntry?> findEntry,
        (string BookId, int Number)? recordDamageAs, CancellationToken cancellationToken)
    {
        string? reading = null;
        try
        {
            // opened and read on a background thread (the archive directory and the entry are file reads)
            return await background.Run(() =>
            {
                using var archive = comicFiles.Open(path, null, format);
                var entry = findEntry(archive) ?? throw new InvalidDataException("The cover page is gone");
                if (entry.Size > images.MaxSourceBytes)
                {
                    throw new ImageTooLargeException($"The cover page is larger than the limit of {images.MaxSourceBytes} bytes.");
                }
                reading = entry.Name;
                var buffer = new PooledBufferStream();
                try
                {
                    using var stream = archive.OpenEntry(entry);
                    stream.CopyTo(buffer);
                    buffer.Position = 0;
                    return buffer;
                }
                catch
                {
                    buffer.Dispose();
                    throw;
                }
            }, cancellationToken);
        }
        catch (Exception exception) when (recordDamageAs is not null && reading is not null && PageDamage.Is(exception))
        {
            await damagedPages.RecordAsync(recordDamageAs.Value.BookId, PageDamage.Describe(recordDamageAs.Value.Number, reading, exception), cancellationToken);
            throw;
        }
    }

    /// <summary>
    /// The file work of <see cref="ProcessAsync(BookFileInfo, Library, CancellationToken, bool, bool, SemaphoreSlim?, int)"/> on one
    /// book with <paramref name="settings"/>, storing nothing (a scan test run, <see cref="ScanTestService"/>): the whole-file read
    /// (hashing it when the library hashes files, the hash is thrown away), the analysis and the cover (encoded, then thrown away).
    /// The file is dropped from the operating system's cache before and after, so every run reads it from the disk. Returns the
    /// bytes the file has and how long each step took (the wait for a place among the disk reads is not counted); a book that cannot
    /// be read counts like in a scan (its failure is part of the time).
    /// </summary>
    public async Task<ScanMeasure> MeasureAsync(BookFileInfo book, Library library, ScanSettings settings, SemaphoreSlim? diskReads, CancellationToken cancellationToken)
    {
        if (LibraryRoots.ResolveBookPath(book.Url, library) is not { } path)
        {
            return default;
        }
        comicFiles.ForgetCachedFile(path);
        long readTicks = 0, analysisTicks = 0, coverTicks = 0;
        try
        {
            if (library.HashFiles || book.FileSize <= ReadThroughMaxBytes)
            {
                if (diskReads is not null)
                {
                    await diskReads.WaitAsync(cancellationToken);
                }
                var reading = Stopwatch.GetTimestamp();
                try
                {
                    await background.Run(() =>
                    {
                        if (library.HashFiles)
                        {
                            comicFiles.ComputeHash(path, cancellationToken, settings.ReadBytes);
                        }
                        else
                        {
                            comicFiles.ReadThrough(path, cancellationToken, settings.ReadBytes);
                        }
                    }, cancellationToken);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // as in a scan: the analysis reports what is wrong with the file
                }
                finally
                {
                    readTicks = Stopwatch.GetElapsedTime(reading).Ticks;
                    diskReads?.Release();
                }
            }
            var analysisOptions = new BookAnalysisOptions { AnalyzeDimensions = library.AnalyzeDimensions, Pdf = pdf };
            var analyzing = Stopwatch.GetTimestamp();
            var analysis = await background.Run(() => comicFiles.Analyze(path, analysisOptions, cancellationToken), cancellationToken);
            analysisTicks = Stopwatch.GetElapsedTime(analyzing).Ticks;
            if (analysis.Status == MediaStatus.Ready && analysis.Pages.Count > 0 && analysis.Format is { } format)
            {
                var covering = Stopwatch.GetTimestamp();
                var pageData = ComicInfoPages.Map(analysis.Pages.Count, library.ImportComicInfoBook ? analysis.ComicInfo : null);
                var cover = ComicInfoPages.CoverPage(pageData.Select(data => data.Type).ToList());
                try
                {
                    if (format is BookFormat.Pdf)
                    {
                        await WritePdfCoverAsync(path, cover - 1, default, Stream.Null, cancellationToken);
                    }
                    else
                    {
                        await WriteCoverAsync(path, format, Entry(analysis.Pages[cover - 1].FileName), default, Stream.Null, cancellationToken);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // a scan goes on without a cover too
                }
                coverTicks = Stopwatch.GetElapsedTime(covering).Ticks;
            }
            return new ScanMeasure(book.FileSize, new TimeSpan(readTicks), new TimeSpan(analysisTicks), new TimeSpan(coverTicks));
        }
        finally
        {
            comicFiles.ForgetCachedFile(path);
        }
    }
}
