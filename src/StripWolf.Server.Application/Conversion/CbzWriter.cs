using StripWolf.Formats.Panels;
using System.IO.Compression;

namespace StripWolf.Server.Application.Conversion;

/// <summary>
/// Writes the CBZ of a book, or of a file that is no book yet, to the path it is given; where that is and what is recorded about it is up to
/// the caller. The page images are stored uncompressed (they are compressed already), followed by a ComicInfo.xml from the book's
/// metadata (for PDFs: the outline as page bookmarks, the PDF title and author when the book has none). A solid archive is repacked in one
/// sequential pass (<see cref="IComicFiles.Repack"/>): its page images are copied unchanged, so afterwards every page can be read
/// without decompressing the pages before it. A smaller copy writes the pages again (<see cref="IImageProcessor.WriteSmaller"/>).
/// </summary>
public sealed class CbzWriter(
    IComicFiles comicFiles,
    IImageProcessor images,
    IPdfRenderer pdf,
    PdfPages pdfPages,
    IBookRepository books,
    ISeriesRepository series,
    ILibraryRepository libraries,
    IPanelRepository panels,
    ServerPaths paths,
    BackgroundThreads background,
    ConversionQueue queue,
    ILogger<CbzWriter> logger)
{
    /// <summary>
    /// Writes the CBZ of a book (<see cref="WriteFileAsync"/>), then lets the operating system drop the source and the new file from
    /// its cache: a conversion run over a library must not leave every file it read and wrote in it (Docker and Synology count the
    /// cache as the container's memory)
    /// </summary>
    internal async Task WriteAsync(ReadableBook book, string destination, QueuedConversion job, CancellationToken cancellationToken)
    {
        try
        {
            await WriteFileAsync(book, destination, job, cancellationToken);
        }
        finally
        {
            comicFiles.ForgetCachedFile(book.Path);
            comicFiles.ForgetCachedFile(destination);
        }
    }

    /// <summary>Writes the CBZ of a book: pages in order (stored, not deflated), then ComicInfo.xml</summary>
    private async Task WriteFileAsync(ReadableBook book, string destination, QueuedConversion job, CancellationToken cancellationToken)
    {
        var pages = await books.GetPageInfosAsync(book.Info.Id, LibraryAccess.System, cancellationToken) ?? throw new IOException("The book is gone");
        job.PagesTotal = pages.Count;
        if (ConvertibleBooks.IsSequential(book.Info) || ConvertibleBooks.IsPlainArchive(book.Info) || job.Kind == ConversionKinds.Smaller)
        {
            await RepackAsync(book, pages, destination, job, cancellationToken);
            return;
        }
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
            IComicArchive? epub = isPdf ? null : comicFiles.Open(book.Path, null, BookFormat.Epub);
            try
            {
                foreach (var page in pages)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await queue.HoldWhilePausedAsync(job, cancellationToken);
                    using var asked = queue.ExemptWhenAsked(job);
                    if (isPdf)
                    {
                        // encoded straight into the entry: no page is held in memory
                        await using var entry = await zip.CreateEntry(PdfPages.PdfEntryName(page.Number), CompressionLevel.NoCompression).OpenAsync(cancellationToken);
                        await pdfPages.WriteForConversionAsync(book, page.Number, entry, cancellationToken, job.RaisedLimits ? PdfLimits.Raised : PdfLimits.Normal);
                    }
                    else
                    {
                        var source = PageEntryFinder.Find(epub!, page, pages.Count) ?? throw new IOException("A page of the EPUB is missing");
                        await using var input = epub!.OpenEntry(source);
                        await using var entry = await zip.CreateEntry(ConvertedPages.PageEntryName(page.Number, page.MediaType), CompressionLevel.NoCompression).OpenAsync(cancellationToken);
                        await input.CopyToAsync(entry, cancellationToken);
                    }
                    job.SetPagesDone(page.Number);
                }
            }
            finally
            {
                epub?.Dispose();
            }
            var comicInfo = await BuildComicInfoAsync(book.Info, pages, pdfInfo, cancellationToken);
            await using var xml = await zip.CreateEntry("ComicInfo.xml", CompressionLevel.Optimal).OpenAsync(cancellationToken);
            await xml.WriteAsync(comicFiles.WriteComicInfo(comicInfo), cancellationToken);
        }
        await file.FlushAsync(cancellationToken);
        file.Flush(flushToDisk: true);
    }

    /// <summary>
    /// The CBZ of an archive: one sequential pass over it (<see cref="IComicFiles.Repack"/>), the page images copied byte for byte as
    /// <c>0001.jpg</c> … in page order (stored, not deflated), the archive's own ComicInfo.xml unchanged (or one made from the book's
    /// metadata when it has none) and its other small metadata files. Bounded like the analysis (<see cref="ArchiveLimits"/>) and in
    /// total by 20 times the file size plus 64 MiB, the bound uploads use. A smaller copy is written the same way, but for its
    /// pages, which are written again (<see cref="IImageProcessor.WriteSmaller"/>).
    /// </summary>
    private async Task RepackAsync(ReadableBook book, IReadOnlyList<BookPageInfo> pages, string destination, QueuedConversion job, CancellationToken cancellationToken)
    {
        var smaller = job.Kind == ConversionKinds.Smaller;
        var comicInfo = await BuildComicInfoAsync(book.Info, pages, null, cancellationToken);
        if (smaller)
        {
            comicInfo.Notes = "Made smaller by StripWolf Server";
        }
        var format = BookFormats.FromMediaType(book.Info.MediaType);
        var repackOptions = new RepackOptions
        {
            MaxTotalBytes = (book.Info.FileSize * 20) + (64L * 1024 * 1024),
            SpillDirectory = paths.ConversionTempPath,
            FallbackComicInfo = comicFiles.WriteComicInfo(comicInfo),
        };
        using var asked = queue.ExemptWhenAsked(job);
        await background.Run(() =>
        {
            using var archive = comicFiles.Open(book.Path, null, format);
            if (smaller)
            {
                var size = SmallerPagesMayShrink(archive) ? job.PageSize : SmallerPages.Same;
                repackOptions = repackOptions with { WritePage = (page, image, target) => WriteSmallerPage(page, image, target, size) };
            }
            if (book.Info.Solid && !archive.IsSolid && !smaller)
            {
                logger.LogInformation("Book {BookId} is no longer a solid archive; it is converted anyway", book.Info.Id);
            }
            var repackPages = PageEntryFinder.Name(archive, pages, pages.Count)
                .ConvertAll(page => new RepackPage(page.FileName, ConvertedPages.PageEntryName(page.Number, page.MediaType)));
            using var file = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024);
            var result = comicFiles.Repack(archive, repackPages, file, repackOptions, job.SetPagesDone, cancellationToken);
            file.Flush(flushToDisk: true);
            logger.LogDebug("Book {BookId}: {Pages} pages repacked ({Spilled} out of order), metadata files {Files}", book.Info.Id, result.Pages, result.SpilledPages,
                string.Join(", ", result.MetadataFiles));
        }, cancellationToken);
    }

    /// <summary>
    /// The panel frames of an ACBF document are in pixels of the pages: those keep their size, so the frames keep their place
    /// </summary>
    internal static bool SmallerPagesMayShrink(IComicArchive archive) => !archive.Entries.Any(entry => AcbfParser.IsAcbfFileName(entry.Name));

    /// <summary>Writes a page of a smaller copy and returns its entry name, which has the ending of the format it has now</summary>
    private string WriteSmallerPage(RepackPage page, Stream image, Stream target, SmallerPages size) =>
        images.WriteSmaller(image, target, size) is { } written ? Path.GetFileNameWithoutExtension(page.TargetName) + ConvertedPages.Extension(written.MediaType) : page.TargetName;

    /// <summary>
    /// Converts a file that is no book (yet: a file of an import folder, docs/imports.md) into a CBZ at <paramref name="destination"/>,
    /// the way a book is converted: PDF pages rendered as JPEG, EPUB and archive pages copied byte for byte as <c>0001.jpg</c> … in
    /// page order (stored, not deflated), then <paramref name="comicInfo"/> as ComicInfo.xml (a solid archive's or ACBF's own
    /// ComicInfo.xml is kept, <paramref name="comicInfo"/> only when it has none). Written straight to the file, nothing buffered.
    /// </summary>
    public async Task ConvertFileAsync(string source, BookFormat format, BookAnalysis analysis, ComicInfo comicInfo, string destination,
        CancellationToken cancellationToken)
    {
        var size = new FileInfo(source).Length;
        if (format is BookFormat.Cbr or BookFormat.Cb7 or BookFormat.Cbt or BookFormat.Acbf)
        {
            var repackPages = analysis.Pages.Select(page => new RepackPage(page.FileName, ConvertedPages.PageEntryName(page.Number, page.MediaType))).ToList();
            var repackOptions = new RepackOptions
            {
                MaxTotalBytes = (size * 20) + (64L * 1024 * 1024),
                SpillDirectory = paths.ConversionTempPath,
                FallbackComicInfo = comicFiles.WriteComicInfo(comicInfo),
            };
            Directory.CreateDirectory(paths.ConversionTempPath);
            await background.Run(() =>
            {
                using var archive = comicFiles.Open(source, null, format);
                using var file = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024);
                comicFiles.Repack(archive, repackPages, file, repackOptions, null, cancellationToken);
                file.Flush(flushToDisk: true);
            }, cancellationToken);
            return;
        }
        if (format is not (BookFormat.Pdf or BookFormat.Epub))
        {
            throw new ArgumentException($"A {format} file is not converted", nameof(format));
        }
        await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous);
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var epub = format == BookFormat.Epub ? comicFiles.Open(source, null, BookFormat.Epub) : null;
            foreach (var page in analysis.Pages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (epub is null)
                {
                    await using var entry = await zip.CreateEntry(PdfPages.PdfEntryName(page.Number), CompressionLevel.NoCompression).OpenAsync(cancellationToken);
                    await pdfPages.WriteFileForConversionAsync(source, page.Number, entry, cancellationToken);
                }
                else
                {
                    var found = epub.FindEntry(page.FileName) ?? throw new IOException("A page of the EPUB is missing");
                    await using var input = epub.OpenEntry(found);
                    await using var entry = await zip.CreateEntry(ConvertedPages.PageEntryName(page.Number, page.MediaType), CompressionLevel.NoCompression).OpenAsync(cancellationToken);
                    await input.CopyToAsync(entry, cancellationToken);
                }
            }
            comicInfo.PageCount ??= analysis.Pages.Count;
            await using var xml = await zip.CreateEntry("ComicInfo.xml", CompressionLevel.Optimal).OpenAsync(cancellationToken);
            await xml.WriteAsync(comicFiles.WriteComicInfo(comicInfo), cancellationToken);
        }
        await output.FlushAsync(cancellationToken);
        output.Flush(flushToDisk: true);
    }

    /// <summary>
    /// Writes the book's checked panels that are not from its file into a CBZ just made for the write folder (docs/panels.md), so a
    /// stored CBZ carries them and a new conversion keeps them. Nothing happens without such panels; a failure only costs the panels.
    /// </summary>
    internal async Task AddPanelsAsync(BookFileInfo info, string cbz, bool smaller, CancellationToken cancellationToken)
    {
        var stored = await panels.GetBookPanelsAsync(info.Id, cancellationToken);
        var edits = await panels.GetPageEditsAsync(info.Id, cancellationToken);
        if (!stored.Any(page => page.Reviewed && page.Source != StripWolf.Server.Domain.Panels.PanelSources.Acbf) && edits.Count == 0)
        {
            return;
        }
        var pages = await books.GetPageInfosAsync(info.Id, LibraryAccess.System, cancellationToken) ?? [];
        var written = smaller ? await background.Run(() => ConvertedPages.Read(comicFiles, cbz, pages, cancellationToken), cancellationToken) : pages;
        var filePages = Panels.PanelFilePages.Of(written, stored, edits, page => smaller ? page.FileName : ConvertedPages.ConvertedEntryName(info, page.Number, page.MediaType));
        var withPanels = cbz + ".panels";
        try
        {
            await background.Run(() =>
            {
                using (var output = new FileStream(withPanels, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024))
                {
                    comicFiles.WritePanels(cbz, filePages, output, cancellationToken);
                    output.Flush(flushToDisk: true);
                }
                File.Move(withPanels, cbz, overwrite: true);
            }, cancellationToken);
            logger.LogInformation("Book {BookId}: its checked panels and page types are in its CBZ", info.Id);
        }
        catch (NothingToWriteException)
        {
            // only page types, which its ComicInfo.xml has from the conversion already
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Book {BookId}: the panels could not be written into its CBZ: {Reason}", info.Id, exception.Message);
        }
        finally
        {
            File.Delete(withPanels);
        }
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
        // the title the scanner took from the file name (before names were parsed: the name itself) gives way to the PDF's own
        var library = await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken);
        var titleIsFileName = metadata is null || metadata.Title.Length == 0 || metadata.Title == info.Name
            || metadata.Title == BookNameParser.Parse(info.Name, NamingRules.For(library?.NamingLanguages)).DisplayTitle;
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
            Publisher = (metadata is null ? seriesDto?.Metadata.Publisher : BookPublisher.Of(metadata, seriesDto?.Metadata).Publisher) is { Length: > 0 } publisher ? publisher : null,
            Genre = seriesDto?.Metadata.Genres is { Count: > 0 } genres ? string.Join(", ", genres) : null,
            Tags = metadata?.Tags is { Count: > 0 } tags ? string.Join(", ", tags) : pdfInfo?.Metadata.Keywords,
            Web = metadata?.Links is { Count: > 0 } links ? string.Join(' ', links.Select(link => link.Url)) : null,
            PageCount = pages.Count,
            LanguageISO = seriesDto?.Metadata.Language is { Length: > 0 } language ? language : null,
            Manga = seriesDto?.Metadata.ReadingDirection == "RIGHT_TO_LEFT" ? Manga.YesAndRightToLeft : null,
            GTIN = metadata?.Isbn is { Length: > 0 } isbn ? isbn : null,
            Notes = "Converted by StripWolf Server from " + ConvertibleBooks.SourceOf(info) switch
            {
                ConversionSources.Pdf => "PDF",
                ConversionSources.SolidRar => "a solid RAR archive",
                ConversionSources.Solid7z => "a solid 7z archive",
                ConversionSources.Rar => "a RAR archive",
                ConversionSources.SevenZip => "a 7z archive",
                ConversionSources.Tar => "a TAR archive",
                _ => "EPUB",
            },
        };
        var isPdf = PdfPages.IsPdf(info);
        var cover = BookPageInfo.CoverPageOf(pages);
        foreach (var page in pages)
        {
            if (page.PageType is not null || page.DoublePage || page.Bookmark is not null || page.Number == cover)
            {
                comicInfo.Pages.Add(new ComicInfoPage
                {
                    Image = page.Number - 1,
                    Type = page.PageType ?? (page.Number == cover ? "FrontCover" : null),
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
}
