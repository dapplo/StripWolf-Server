using System.IO.Compression;
using StripWolf.Server.Configuration;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Core.Archives;
using StripWolf.Server.Core.Formats;
using StripWolf.Server.Core.Library;
using StripWolf.Server.Core.Metadata;
using StripWolf.Server.Core.Pdf;
using StripWolf.Server.Data;
using StripWolf.Server.Data.Repositories;
using StripWolf.Server.Infrastructure;
using StripWolf.Server.Reading;
using StripWolf.Server.Scanning;
using StripWolf.Server.Uploads;

namespace StripWolf.Server.Conversion;

/// <summary>Who waits for a conversion: an explicit request first, then a reader who opened the book, then library conversions</summary>
public enum ConversionPriority
{
    Requested = 0,
    Reading = 1,
    Library = 2,
}

/// <summary>
/// Converts PDFs and comic EPUBs to CBZ in the background, one book at a time (all PDF rendering goes through the single PDFium
/// thread anyway, at the lowest priority so readers come first).
/// <list type="bullet">
/// <item><b>Cache conversions</b> (a reader opened a PDF, or a client asked for <c>?format=cbz</c>): the CBZ goes to
/// <c>DataPath/cache/converted/{bookId}-{stamp}.cbz</c> (bounded LRU). Once it exists, the PDF's pages are served from it and the
/// book's rendered pages are dropped from the page cache.</item>
/// <item><b>Library conversions</b> (library option <c>convertToCbz</c>): after a scan every PDF/comic EPUB without a current CBZ is
/// converted and stored as a real book through <see cref="LibraryFiles"/>: next to the original in a writable library, else in the
/// library's <c>convertTargetLibraryId</c>. The CBZ supersedes its source (hidden, never deleted). The source's file state is
/// recorded, so rescans do not convert twice; a changed source is converted again, replacing the old CBZ.</item>
/// </list>
/// A CBZ stores the page images uncompressed (they are compressed already) plus a ComicInfo.xml from the book's metadata (for PDFs:
/// the outline as page bookmarks, the PDF title and author when the book has none). Jobs and failures are in memory: a restart
/// forgets them (a reader or the next scan starts them again).
/// </summary>
public sealed class ConversionService(
    PdfService pdf,
    PdfPages pdfPages,
    CacheFolders caches,
    BookRepository books,
    SeriesRepository series,
    LibraryRepository libraries,
    ConversionRepository conversions,
    UploadRepository uploads,
    LibraryScanner scanner,
    TaskQueue queue,
    ServerPaths paths,
    StripWolfOptions options,
    ILogger<ConversionService> logger) : BackgroundService
{
    public const string StateNone = "none";
    public const string StateQueued = "queued";
    public const string StateRunning = "running";
    public const string StateReady = "ready";
    public const string StateFailed = "failed";
    public const string StateUnsupported = "unsupported";

    private static readonly TimeSpan FailureMemory = TimeSpan.FromMinutes(10);

    private readonly object _lock = new();
    private readonly Dictionary<string, Job> _jobs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (DateTime Time, string Reason)> _failures = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _signal = new(0);
    private long _sequence;

    private sealed class Job(string key, string bookId, bool library, ConversionPriority priority, long sequence)
    {
        public readonly string Key = key;
        public readonly string BookId = bookId;
        public readonly bool Library = library;
        public ConversionPriority Priority = priority;
        public long Sequence = sequence;
        public bool Running;
        public int PagesDone;
        public int PagesTotal;
    }

    /// <summary>True for books that can be converted: READY PDFs, READY comic EPUBs</summary>
    public static bool CanConvert(BookFileInfo info) =>
        info.MediaStatus == "READY" && info.PageCount > 0 && !info.Deleted
        && (PdfPages.IsPdf(info) || (PdfPages.IsEpub(info) && info.ContentKind == BookContentKinds.Comic));

    /// <summary>The state of a book's conversion (cache or library)</summary>
    public ConversionStatusDto GetStatus(BookFileInfo info)
    {
        if (!CanConvert(info))
        {
            return new ConversionStatusDto(info.Id, StateUnsupported, 0, info.PageCount);
        }
        if (pdfPages.ConvertedFile(info) is { } file)
        {
            return new ConversionStatusDto(info.Id, StateReady, info.PageCount, info.PageCount, new FileInfo(file).Length);
        }
        lock (_lock)
        {
            foreach (var key in new[] { CacheKey(info.Id), LibraryKey(info.Id) })
            {
                if (_jobs.TryGetValue(key, out var job))
                {
                    return new ConversionStatusDto(info.Id, job.Running ? StateRunning : StateQueued, job.PagesDone, job.PagesTotal > 0 ? job.PagesTotal : info.PageCount);
                }
            }
            if (_failures.TryGetValue(CacheKey(info.Id), out var failure) && DateTime.UtcNow - failure.Time < FailureMemory)
            {
                return new ConversionStatusDto(info.Id, StateFailed, 0, info.PageCount, null, failure.Reason);
            }
        }
        return new ConversionStatusDto(info.Id, StateNone, 0, info.PageCount);
    }

    /// <summary>
    /// Starts the cache conversion of a book (or moves a waiting one up to <paramref name="priority"/>) and returns its state.
    /// A failure is remembered for ten minutes; an explicit request (<see cref="ConversionPriority.Requested"/>) retries it.
    /// </summary>
    /// <exception cref="ApiException">503 when too many conversions are waiting.</exception>
    public ConversionStatusDto Request(BookFileInfo info, ConversionPriority priority)
    {
        if (!CanConvert(info) || pdfPages.ConvertedFile(info) is not null)
        {
            return GetStatus(info);
        }
        var key = CacheKey(info.Id);
        lock (_lock)
        {
            if (_jobs.TryGetValue(key, out var existing))
            {
                if (priority < existing.Priority)
                {
                    existing.Priority = priority;
                }
            }
            else
            {
                if (_failures.TryGetValue(key, out var failure) && DateTime.UtcNow - failure.Time < FailureMemory && priority != ConversionPriority.Requested)
                {
                    return GetStatus(info);
                }
                _failures.Remove(key);
                if (_jobs.Count >= Math.Max(1, options.ConversionQueueMax))
                {
                    throw new ApiException(StatusCodes.Status503ServiceUnavailable, "Too many conversions are waiting, try again later");
                }
                _jobs[key] = new Job(key, info.Id, library: false, priority, _sequence++);
                _signal.Release();
            }
        }
        return GetStatus(info);
    }

    /// <summary>Queues the library conversions of every PDF/comic EPUB of a library that has no current CBZ (library option convertToCbz)</summary>
    public async Task QueueLibraryAsync(string libraryId, CancellationToken cancellationToken)
    {
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken);
        if (library is not { ConvertToCbz: true, Unavailable: false })
        {
            return;
        }
        if (await TargetLibraryAsync(library, cancellationToken) is null)
        {
            logger.LogWarning("Library {Library} converts to CBZ but has no writable target library; nothing is converted", library.Name);
            return;
        }
        var candidates = await conversions.ListCandidatesAsync(libraryId, library.ConvertTextBooks, cancellationToken);
        var queued = 0;
        lock (_lock)
        {
            foreach (var candidate in candidates)
            {
                var key = LibraryKey(candidate.BookId);
                if (_jobs.ContainsKey(key) || (_failures.TryGetValue(key, out var failure) && DateTime.UtcNow - failure.Time < FailureMemory))
                {
                    continue;
                }
                _jobs[key] = new Job(key, candidate.BookId, library: true, ConversionPriority.Library, _sequence++);
                _signal.Release();
                queued++;
            }
        }
        if (queued > 0)
        {
            logger.LogInformation("Library {Library}: {Count} books queued for conversion to CBZ", library.Name, queued);
        }
    }

    /// <summary>Completes when no conversion is waiting or running (tests)</summary>
    public async Task WaitForIdleAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            lock (_lock)
            {
                if (_jobs.Count == 0)
                {
                    return;
                }
            }
            await Task.Delay(50, cancellationToken);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _signal.WaitAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            Job? job;
            lock (_lock)
            {
                job = _jobs.Values.Where(candidate => !candidate.Running).OrderBy(candidate => candidate.Priority).ThenBy(candidate => candidate.Sequence).FirstOrDefault();
                if (job is null)
                {
                    continue;
                }
                job.Running = true;
            }
            try
            {
                if (job.Library)
                {
                    await RunLibraryJobAsync(job, stoppingToken);
                }
                else
                {
                    await RunCacheJobAsync(job, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                var reason = exception is PdfException or IOException or ApiException or InvalidDataException ? exception.Message : exception.GetType().Name;
                logger.LogWarning("Converting book {BookId} to CBZ failed: {Reason}", job.BookId, exception.Message);
                lock (_lock)
                {
                    _failures[job.Key] = (DateTime.UtcNow, reason);
                    PruneFailures();
                }
            }
            finally
            {
                lock (_lock)
                {
                    _jobs.Remove(job.Key);
                }
            }
        }
    }

    private async Task RunCacheJobAsync(Job job, CancellationToken cancellationToken)
    {
        var book = await ResolveAsync(job.BookId, cancellationToken);
        if (!CanConvert(book.Info) || pdfPages.ConvertedFile(book.Info) is not null)
        {
            return;
        }
        var temp = caches.Converted.NewTempPath();
        try
        {
            await WriteCbzAsync(book, temp, job, cancellationToken);
            // Older CBZs of this book (an earlier state of its file) go
            caches.Converted.RemoveByPrefix(book.Info.Id + "-");
            if (!caches.Converted.Commit(pdfPages.ConvertedName(book.Info), temp))
            {
                throw new IOException("The CBZ is larger than the whole conversion cache (ConvertedCacheMaxBytes)");
            }
            // The pages now come from the CBZ
            caches.Pages.RemoveByPrefix(book.Info.Id + "-");
            logger.LogInformation("Book {BookId} converted to CBZ ({Pages} pages)", book.Info.Id, book.Info.PageCount);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private async Task RunLibraryJobAsync(Job job, CancellationToken cancellationToken)
    {
        var book = await ResolveAsync(job.BookId, cancellationToken);
        var source = await libraries.GetAsync(book.Info.LibraryId, LibraryAccess.All, cancellationToken) ?? throw new IOException("The library is gone");
        if (!source.ConvertToCbz || !CanConvert(book.Info)
            || (book.Info.ContentKind == BookContentKinds.Text && !(source.ConvertTextBooks && PdfPages.IsPdf(book.Info))))
        {
            return;
        }
        var target = await TargetLibraryAsync(source, cancellationToken) ?? throw new IOException("No writable target library for the conversion");
        var stamp = await conversions.GetStampAsync(book.Info.Id, cancellationToken) ?? throw new IOException("The book is gone");
        var previous = await conversions.FindConvertedAsync(book.Info.Id, cancellationToken);
        if (previous?.Stamp == stamp)
        {
            return;
        }
        if (await uploads.FindLiveReplacementAsync(book.Info.Id, cancellationToken) is { } replacement && replacement != previous?.BookId)
        {
            logger.LogInformation("Book {BookId} is superseded by an upload; it is not converted", book.Info.Id);
            return;
        }

        // Where the CBZ goes: next to the original (same writable library) or in the target library's folder of the series
        string folder;
        var baseName = FileNameSanitizer.BookBaseName(Path.GetFileName(book.Info.Url), "Book");
        if (target.Id == source.Id)
        {
            folder = Path.GetDirectoryName(book.Path) ?? throw new IOException("Invalid book path");
        }
        else
        {
            var root = PathSafety.GetCanonicalPath(source.Root);
            var parent = Path.GetDirectoryName(book.Path);
            var seriesFolder = parent is null || PathSafety.GetCanonicalPath(parent) == root ? null : FileNameSanitizer.Sanitize(Path.GetFileName(parent), "Converted");
            folder = LibraryFiles.EnsureSeriesFolder(target, seriesFolder ?? (string.IsNullOrEmpty(target.OneshotsDirectory) ? null : FileNameSanitizer.Sanitize(target.OneshotsDirectory, "_oneshots")));
        }
        var destination = LibraryFiles.ResolveFile(target, folder, baseName + ".cbz");
        var overwrite = previous is not null && previous.Url == destination;
        if (!overwrite && File.Exists(destination))
        {
            throw new IOException($"{Path.GetFileName(destination)} already exists in the target folder; the conversion is not stored");
        }

        var temp = Path.Join(paths.ConversionTempPath, Guid.NewGuid().ToString("N") + ".cbz");
        try
        {
            if (pdfPages.ConvertedFile(book.Info) is { } cached)
            {
                File.Copy(cached, temp);
            }
            else
            {
                await WriteCbzAsync(book, temp, job, cancellationToken);
            }
            LibraryFiles.MoveInto(target, temp, destination, overwrite);
        }
        finally
        {
            File.Delete(temp);
        }

        var registered = await scanner.ScanFileAsync(target, destination, CancellationToken.None)
            ?? throw new IOException("The converted file was not registered");
        await conversions.RecordAsync(registered.BookId, book.Info.Id, stamp, book.Info.PageCount, CancellationToken.None);
        queue.Enqueue(new AnalyzeSeriesTask(target.Id, registered.SeriesId, registered.BookId));
        logger.LogInformation("Book {BookId} converted to CBZ as book {Converted} in library {Library}", book.Info.Id, registered.BookId, target.Name);
    }

    /// <summary>The library the CBZs of <paramref name="library"/> go to: its convertTargetLibraryId when writable, else itself when writable</summary>
    public async Task<LibraryDto?> TargetLibraryAsync(LibraryDto library, CancellationToken cancellationToken)
    {
        if (library.ConvertTargetLibraryId is { } targetId)
        {
            var target = await libraries.GetAsync(targetId, LibraryAccess.All, cancellationToken);
            return target is { Writable: true, Unavailable: false } ? target : null;
        }
        return library.Writable ? library : null;
    }

    private async Task<ReadableBook> ResolveAsync(string bookId, CancellationToken cancellationToken)
    {
        var info = await books.GetFileInfoAsync(bookId, LibraryAccess.System, cancellationToken) ?? throw new IOException("The book is gone");
        var library = await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken) ?? throw new IOException("The library is gone");
        var path = LibraryRoots.ResolveBookPath(info.Url, library.Root);
        if (path is null || !File.Exists(path))
        {
            throw new IOException("The book file is missing");
        }
        return new ReadableBook(info, path);
    }

    /// <summary>Writes the CBZ of a book: pages in order (stored, not deflated), then ComicInfo.xml</summary>
    private async Task WriteCbzAsync(ReadableBook book, string destination, Job job, CancellationToken cancellationToken)
    {
        var pages = await books.GetPageInfosAsync(book.Info.Id, LibraryAccess.System, cancellationToken) ?? throw new IOException("The book is gone");
        job.PagesTotal = pages.Count;
        var isPdf = PdfPages.IsPdf(book.Info);
        PdfDocumentInfo? pdfInfo = null;
        if (isPdf)
        {
            try
            {
                pdfInfo = await pdf.InspectAsync(book.Path, PdfPriority.Bulk, cancellationToken);
            }
            catch (PdfException exception)
            {
                logger.LogDebug("No PDF information for book {BookId}: {Reason}", book.Info.Id, exception.Message);
            }
        }
        await using var file = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous);
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
        {
            IBookArchive? epub = isPdf ? null : BookArchive.Open(book.Path, null, BookFormat.Epub);
            try
            {
                foreach (var page in pages)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (isPdf)
                    {
                        var bytes = await pdfPages.GetForConversionAsync(book, page.Number, cancellationToken);
                        await using var entry = await zip.CreateEntry(PdfPages.PdfEntryName(page.Number), CompressionLevel.NoCompression).OpenAsync(cancellationToken);
                        await entry.WriteAsync(bytes, cancellationToken);
                    }
                    else
                    {
                        var source = epub!.FindEntry(page.FileName) ?? throw new IOException("A page of the EPUB is missing");
                        await using var input = epub.OpenEntry(source);
                        await using var entry = await zip.CreateEntry(page.Number.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) + Extension(page.MediaType),
                            CompressionLevel.NoCompression).OpenAsync(cancellationToken);
                        await input.CopyToAsync(entry, cancellationToken);
                    }
                    job.PagesDone = page.Number;
                }
            }
            finally
            {
                epub?.Dispose();
            }
            var comicInfo = await BuildComicInfoAsync(book.Info, pages, pdfInfo, cancellationToken);
            await using var xml = await zip.CreateEntry("ComicInfo.xml", CompressionLevel.Optimal).OpenAsync(cancellationToken);
            await xml.WriteAsync(ComicInfoWriter.Write(comicInfo), cancellationToken);
        }
        await file.FlushAsync(cancellationToken);
        file.Flush(flushToDisk: true);
    }

    /// <summary>ComicInfo of the CBZ: the book's (and its series') metadata as stored, page types and bookmarks (for PDFs: the outline)</summary>
    private async Task<ComicInfo> BuildComicInfoAsync(BookFileInfo info, IReadOnlyList<BookPageInfo> pages, PdfDocumentInfo? pdfInfo, CancellationToken cancellationToken)
    {
        var book = await books.GetAsync(info.Id, "", LibraryAccess.System, cancellationToken);
        var seriesDto = await series.GetAsync(info.SeriesId, "", LibraryAccess.System, cancellationToken);
        var metadata = book?.Metadata;
        string? Authors(string role)
        {
            var names = metadata?.Authors.Where(author => author.Role == role).Select(author => author.Name).ToList();
            return names is { Count: > 0 } ? string.Join(", ", names) : null;
        }
        var titleIsFileName = metadata is null || metadata.Title.Length == 0 || metadata.Title == info.Name;
        var comicInfo = new ComicInfo
        {
            Title = titleIsFileName && pdfInfo?.Metadata.Title is { } pdfTitle ? pdfTitle : metadata?.Title,
            Series = seriesDto?.Metadata.Title,
            Number = metadata?.Number is { Length: > 0 } number ? number : null,
            Summary = metadata?.Summary is { Length: > 0 } summary ? summary : pdfInfo?.Metadata.Subject,
            Year = metadata?.ReleaseDate?.Year,
            Month = metadata?.ReleaseDate?.Month,
            Day = metadata?.ReleaseDate?.Day,
            Writer = Authors("writer") ?? (metadata is null || metadata.Authors.Count == 0 ? pdfInfo?.Metadata.Author : null),
            Penciller = Authors("penciller"),
            Inker = Authors("inker"),
            Colorist = Authors("colorist"),
            Letterer = Authors("letterer"),
            CoverArtist = Authors("cover"),
            Editor = Authors("editor"),
            Translator = Authors("translator"),
            Publisher = seriesDto?.Metadata.Publisher is { Length: > 0 } publisher ? publisher : null,
            Genre = seriesDto?.Metadata.Genres is { Count: > 0 } genres ? string.Join(", ", genres) : null,
            Tags = metadata?.Tags is { Count: > 0 } tags ? string.Join(", ", tags) : pdfInfo?.Metadata.Keywords,
            Web = metadata?.Links is { Count: > 0 } links ? string.Join(' ', links.Select(link => link.Url)) : null,
            PageCount = pages.Count,
            LanguageISO = seriesDto?.Metadata.Language is { Length: > 0 } language ? language : null,
            Manga = seriesDto?.Metadata.ReadingDirection == "RIGHT_TO_LEFT" ? Manga.YesAndRightToLeft : null,
            GTIN = metadata?.Isbn is { Length: > 0 } isbn ? isbn : null,
            Notes = "Converted by StripWolf Server from " + (PdfPages.IsPdf(info) ? "PDF" : "EPUB"),
        };
        var isPdf = PdfPages.IsPdf(info);
        foreach (var page in pages)
        {
            if (page.PageType is not null || page.DoublePage || page.Bookmark is not null || page.Number == 1)
            {
                comicInfo.Pages.Add(new ComicInfoPage
                {
                    Image = page.Number - 1,
                    Type = page.PageType ?? (page.Number == 1 ? "FrontCover" : null),
                    DoublePage = page.DoublePage,
                    Bookmark = page.Bookmark,
                    // a PDF page's size is the scaled page box, not always the size of the image in the CBZ (a passed-through JPEG)
                    ImageWidth = isPdf ? null : page.Width,
                    ImageHeight = isPdf ? null : page.Height,
                });
            }
        }
        return comicInfo;
    }

    private static string Extension(string mediaType) => mediaType switch
    {
        "image/png" => ".png",
        "image/gif" => ".gif",
        "image/webp" => ".webp",
        "image/avif" => ".avif",
        "image/bmp" => ".bmp",
        "image/tiff" => ".tif",
        "image/jxl" => ".jxl",
        "image/heif" or "image/heic" => ".heic",
        _ => ".jpg",
    };

    private static string CacheKey(string bookId) => "cache:" + bookId;

    private static string LibraryKey(string bookId) => "library:" + bookId;

    private void PruneFailures()
    {
        if (_failures.Count < 1000)
        {
            return;
        }
        foreach (var key in _failures.Where(pair => DateTime.UtcNow - pair.Value.Time > FailureMemory).Select(pair => pair.Key).ToList())
        {
            _failures.Remove(key);
        }
    }
}
