using StripWolf.Server.Configuration;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Core.Analysis;
using StripWolf.Server.Core.Archives;
using StripWolf.Server.Core.Formats;
using StripWolf.Server.Core.Hashing;
using StripWolf.Server.Core.Images;
using StripWolf.Server.Core.Metadata;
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
    ThumbnailRepository thumbnails,
    ReadListRepository readLists,
    ThumbnailFiles thumbnailFiles,
    ImageService images,
    StripWolfOptions options,
    ILogger<BookProcessor> logger)
{
    /// <summary>Analyzes a book and stores everything derived from it</summary>
    public async Task<BookProcessResult> ProcessAsync(BookFileInfo book, LibraryDto library, CancellationToken cancellationToken)
    {
        var path = LibraryRoots.ResolveBookPath(book.Url, library.Root);
        BookAnalysis analysis;
        if (path is null)
        {
            analysis = new BookAnalysis { Status = MediaStatus.Error, Comment = MediaComments.FileNotFound, Detail = "The file is missing or outside the library root" };
        }
        else
        {
            var analysisOptions = new BookAnalysisOptions { AnalyzeDimensions = library.AnalyzeDimensions };
            analysis = await Task.Run(() => BookAnalyzer.Analyze(path, analysisOptions, cancellationToken), cancellationToken);
        }

        if (analysis.Status != MediaStatus.Ready)
        {
            logger.LogWarning("Book {BookId} ({Name}) is {Status}: {Comment} {Detail}", book.Id, book.Name, analysis.Status.ToKomgaName(), analysis.Comment, analysis.Detail);
        }

        await scans.SaveAnalysisAsync(book.Id, new MediaAnalysis(
            analysis.Status.ToKomgaName(),
            analysis.MediaType ?? "",
            analysis.Comment ?? "",
            analysis.Pages.Select(page => new MediaPageInput(page.FileName, page.MediaType, page.Width, page.Height, page.Size)).ToList()), cancellationToken);

        SeriesPatch? seriesPatch = null;
        if (analysis.ComicInfo is { } comicInfo)
        {
            await ApplyBookMetadataAsync(book.Id, comicInfo, library, cancellationToken);
            seriesPatch = ComicInfoMapping.ToSeriesPatch(comicInfo, library.ImportComicInfoSeriesAppendVolume);
        }

        var ready = analysis.Status == MediaStatus.Ready && analysis.Pages.Count > 0;
        if (ready && path is not null && analysis.Format is { } format)
        {
            await GenerateCoverAsync(book.Id, path, format, analysis.Pages[0].FileName, cancellationToken);
        }
        return new BookProcessResult(ready, seriesPatch);
    }

    /// <summary>Applies a book's ComicInfo (book metadata and read lists, per the library's import flags)</summary>
    public async Task ApplyBookMetadataAsync(string bookId, ComicInfo comicInfo, LibraryDto library, CancellationToken cancellationToken)
    {
        if (library.ImportComicInfoBook)
        {
            await scans.ApplyBookMetadataAsync(bookId, ComicInfoMapping.ToBookMetadata(comicInfo), cancellationToken);
        }
        if (library.ImportComicInfoReadList)
        {
            foreach (var entry in ComicInfoMapping.ToReadLists(comicInfo))
            {
                await readLists.AddBookByNameAsync(entry.Name, bookId, entry.Number, cancellationToken);
            }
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
        if (LibraryRoots.ResolveBookPath(book.Url, library.Root) is not { } path)
        {
            return;
        }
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

    private async Task GenerateCoverAsync(string bookId, string path, BookFormat format, string entryName, CancellationToken cancellationToken)
    {
        try
        {
            var thumbnail = await thumbnailFiles.WriteAsync("b", bookId, ThumbnailType.Generated, async destination =>
            {
                using var archive = BookArchive.Open(path, null, format);
                var entry = archive.FindEntry(entryName) ?? throw new InvalidDataException("The first page is gone");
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
