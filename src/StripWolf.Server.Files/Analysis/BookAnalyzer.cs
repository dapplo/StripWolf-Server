using System.Globalization;
using System.Buffers;
using StripWolf.Server.Files.Archives;
using StripWolf.Formats.Epub;
using StripWolf.Server.Domain.Formats;
using StripWolf.Server.Files.Formats;
using StripWolf.Server.Application.Imaging;
using StripWolf.Server.Files.Images;
using StripWolf.Server.Application.IO;
using StripWolf.Server.Domain.Metadata;
using StripWolf.Formats.Metadata;
using StripWolf.Server.Application.Pdf;
using StripWolf.Server.Files.Pdf;
using StripWolf.Formats.Sorting;

namespace StripWolf.Server.Files.Analysis;

/// <summary>
/// Analyzes a book file like Komga's <c>BookAnalyzer</c>: detects the real format by magic bytes, lists the image entries in
/// natural order with their sniffed media types (and optionally their dimensions, from the headers only), reads ComicInfo.xml
/// and skips junk (<c>__MACOSX</c>, dot-files, non-images).
/// PDFs are inspected with PDFium (<see cref="BookAnalysisOptions.Pdf"/>: page count, page sizes, content kind; nothing rendered);
/// EPUBs are read with <see cref="EpubReader"/>: comic EPUBs (fixed layout or one image per document) get their images as pages
/// in spine order, text EPUBs come back UNSUPPORTED (download only) with their metadata and cover.
/// Stateless and thread-safe; each call opens and closes the file. Synchronous (file I/O and header parsing); run it on a
/// background worker.
/// </summary>
public static class BookAnalyzer
{
    /// <summary>Bytes read from each image entry when only the media type is needed.</summary>
    private const int SniffBytes = PageMediaTypes.SniffHeaderSize;

    /// <summary>Bytes read first from each image entry for its dimensions, and per refill; enough for most JPEG, PNG, WebP and GIF headers.</summary>
    private const int FirstIdentifyBytes = 16 * 1024;

    /// <summary>The pooled buffer per page: the prefix plus room for a refill (a JPEG's segments that do not fit are skipped, not kept).</summary>
    private const int IdentifyPrefixBytes = 64 * 1024;

    /// <summary>Analyzes a book file. Never throws except for cancellation.</summary>
    public static BookAnalysis Analyze(string path, BookAnalysisOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        options ??= BookAnalysisOptions.Default;

        DetectedBookFormat? detected;
        try
        {
            detected = BookFormatDetector.Detect(path);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return Failure(null, MediaStatus.Error, MediaComments.FileNotFound, exception.Message);
        }
        catch (UnauthorizedAccessException exception)
        {
            return Failure(null, MediaStatus.Error, MediaComments.AccessDenied, exception.Message);
        }
        catch (IOException exception)
        {
            return Failure(null, MediaStatus.Error, MediaComments.AccessDenied, exception.Message);
        }

        if (detected is not { } format)
        {
            return Failure(null, MediaStatus.Unsupported, MediaComments.UnsupportedMediaType, "The content is not a supported book format.",
                BookFormats.UnknownMediaType);
        }

        try
        {
            // As Komga: a .epub that is a plain ZIP is an EPUB only when it has the EPUB structure, otherwise it is broken
            if (format.Format == BookFormat.Cbz && BookFormats.FromExtension(path) == BookFormat.Epub)
            {
                if (!LooksLikeEpub(path, options.Limits))
                {
                    return Failure(format, MediaStatus.Error, MediaComments.EpubWrongMediaType, "The .epub file is a ZIP archive without EPUB structure.");
                }

                format = new DetectedBookFormat(BookFormat.Epub, BookFormats.EpubMediaType);
            }

            if (format.Format == BookFormat.Pdf)
            {
                return AnalyzePdf(path, format, options, cancellationToken);
            }

            if (format.Format == BookFormat.Epub)
            {
                return AnalyzeEpub(path, format, options, cancellationToken);
            }

            if (format.Format == BookFormat.Acbf)
            {
                return AnalyzeAcbf(path, format, options, cancellationToken);
            }

            if (!BookFormats.IsComicArchive(format.Format))
            {
                return Failure(format, MediaStatus.Unsupported, MediaComments.UnsupportedMediaType, $"Pages of {format.Format} files are not supported.");
            }

            return AnalyzeArchive(path, format, options, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return Failure(format, MediaStatus.Error, MediaComments.FileNotFound, exception.Message);
        }
        catch (UnauthorizedAccessException exception)
        {
            return Failure(format, MediaStatus.Error, MediaComments.AccessDenied, exception.Message);
        }
        catch (Exception exception)
        {
            return Failure(format, MediaStatus.Error, MediaComments.UnknownError, Explain(exception));
        }
    }

    /// <summary>
    /// What went wrong, for an admin: the exception's type and message, and the innermost cause when it adds something (archive
    /// readers wrap the real problem, such as a CRC error, in a generic exception)
    /// </summary>
    internal static string Explain(Exception exception)
    {
        var text = $"{exception.GetType().Name}: {exception.Message}";
        var inner = exception.GetBaseException();
        if (!ReferenceEquals(inner, exception) && !string.IsNullOrWhiteSpace(inner.Message) && !text.Contains(inner.Message, StringComparison.Ordinal))
        {
            text += $" ({inner.GetType().Name}: {inner.Message})";
        }
        return text.Length > MaxExplanationLength ? text[..MaxExplanationLength] + "…" : text;
    }

    /// <summary><see cref="Explain"/> with the archive entry the reader was at (or had read last), when it got to one</summary>
    private static string While(string? entry, bool finished, Exception exception) => entry switch
    {
        null => Explain(exception),
        _ when finished => $"After \"{entry}\": {Explain(exception)}",
        _ => $"While reading \"{entry}\": {Explain(exception)}",
    };

    private const int MaxExplanationLength = 500;

    private static BookAnalysis AnalyzePdf(string path, DetectedBookFormat format, BookAnalysisOptions options, CancellationToken cancellationToken)
    {
        if (options.Pdf is not { } pdf || !PdfService.IsAvailable)
        {
            return Failure(format, MediaStatus.Unsupported, MediaComments.UnsupportedMediaType, "PDF support (PDFium) is not available.");
        }
        PdfDocumentInfo info;
        try
        {
            info = pdf.InspectAsync(path, PdfPriority.Background, cancellationToken).GetAwaiter().GetResult();
        }
        catch (PdfEncryptedException exception)
        {
            return Failure(format, MediaStatus.Unsupported, MediaComments.Encrypted, exception.Message);
        }
        catch (PdfUnavailableException exception)
        {
            return Failure(format, MediaStatus.Unsupported, MediaComments.UnsupportedMediaType, exception.Message);
        }
        catch (PdfException exception)
        {
            return Failure(format, MediaStatus.Error, MediaComments.EntriesError, exception.Message);
        }
        var pages = new List<BookPage>(info.PageCount);
        for (var i = 0; i < info.PageCount; i++)
        {
            // The size a rendered page has (PDF page box scaled to the long edge); a passed-through JPEG has the same aspect ratio
            var (width, height) = info.PageSizes[i].Scaled(pdf.Options.RenderLongEdge, pdf.Options.MaxImagePixels);
            pages.Add(new BookPage(i + 1, "", "image/jpeg", width, height, 0));
        }
        return new BookAnalysis
        {
            Format = format.Format,
            MediaType = format.MediaType,
            Status = MediaStatus.Ready,
            Pages = pages,
            ContentKind = info.ContentKind,
            Pdf = info,
        };
    }

    private static BookAnalysis AnalyzeEpub(string path, DetectedBookFormat format, BookAnalysisOptions options, CancellationToken cancellationToken)
    {
        EpubPackage package;
        try
        {
            package = EpubReader.Read(path, options.Limits.MaxEntries, options.Limits.MaxEntryNameLength, cancellationToken);
        }
        catch (Exception exception) when (exception is EpubException or InvalidDataException or ArchiveException)
        {
            return Failure(format, MediaStatus.Error, MediaComments.EntriesError, exception.Message);
        }
        if (!package.IsComic)
        {
            return new BookAnalysis
            {
                Format = format.Format,
                MediaType = format.MediaType,
                Status = MediaStatus.Unsupported,
                Comment = MediaComments.UnsupportedMediaType,
                Detail = "A text EPUB: download only.",
                ContentKind = package.IsComic ? BookContentKind.Comic : BookContentKind.Text,
                Epub = package,
                CoverEntryName = package.CoverEntry,
            };
        }

        using var archive = BookArchive.Open(path, options.Limits, BookFormat.Epub);
        var byName = new Dictionary<string, ComicArchiveEntry>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
        {
            byName.TryAdd(entry.Name, entry);
        }
        var wanted = new HashSet<int>();
        var failed = new List<string>();
        foreach (var name in package.PageEntries)
        {
            if (byName.TryGetValue(name, out var entry) && entry.Size <= options.Limits.MaxEntrySize)
            {
                wanted.Add(entry.Index);
            }
        }
        var details = new Dictionary<int, (string MediaType, int? Width, int? Height)>();
        archive.ReadEntries(entry => wanted.Contains(entry.Index), (entry, stream) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (AnalyzePage(stream, options.AnalyzeDimensions) is { } page)
                {
                    details[entry.Index] = page;
                }
            }
            catch (Exception exception) when (exception is ArchiveLimitExceededException or InvalidDataException)
            {
                // listed as failed below
            }
        }, cancellationToken);

        var pages = new List<BookPage>();
        foreach (var name in package.PageEntries)
        {
            if (byName.TryGetValue(name, out var entry) && details.TryGetValue(entry.Index, out var page))
            {
                pages.Add(new BookPage(pages.Count + 1, entry.Name, page.MediaType, page.Width, page.Height, entry.Size, entry.Crc32));
            }
            else
            {
                failed.Add(name);
            }
        }
        var errorSummary = failed.Count > 0 ? $"{MediaComments.SomeEntriesFailed} [{string.Join(", ", failed.Distinct())}]" : null;
        if (pages.Count == 0)
        {
            return new BookAnalysis
            {
                Format = format.Format,
                MediaType = format.MediaType,
                Status = MediaStatus.Error,
                Comment = MediaComments.NoPages,
                Detail = errorSummary ?? "The EPUB has no readable page images.",
                ContentKind = package.IsComic ? BookContentKind.Comic : BookContentKind.Text,
                Epub = package,
            };
        }
        return new BookAnalysis
        {
            Format = format.Format,
            MediaType = format.MediaType,
            Status = MediaStatus.Ready,
            Comment = errorSummary,
            Detail = errorSummary,
            Pages = pages,
            ContentKind = package.IsComic ? BookContentKind.Comic : BookContentKind.Text,
            Epub = package,
            CoverEntryName = package.CoverEntry,
        };
    }

    /// <summary>
    /// A standalone ACBF document: the pages are the embedded images the cover page and the body name (<c>#id</c>), in that order (an
    /// image named twice is shown twice, as ACBF viewers do); when they name none, every embedded image in document order. Its
    /// metadata becomes the book's ComicInfo. Without embedded images (pages are files next to the document) it is UNSUPPORTED.
    /// </summary>
    private static BookAnalysis AnalyzeAcbf(string path, DetectedBookFormat format, BookAnalysisOptions options, CancellationToken cancellationToken)
    {
        AcbfBookArchive archive;
        try
        {
            archive = new AcbfBookArchive(path, options.Limits);
        }
        catch (ArchiveException exception)
        {
            return Failure(format, MediaStatus.Error, MediaComments.EntriesError, exception.Message);
        }

        using (archive)
        {
            var document = archive.Document;
            var order = new List<(ComicArchiveEntry Entry, AcbfPage? Page)>();
            foreach (var page in document.Pages)
            {
                if (AcbfPages.EmbeddedId(page.ImageHref) is { } id && archive.FindEntry(id) is { } entry)
                {
                    order.Add((entry, page));
                }
            }
            if (order.Count == 0)
            {
                order.AddRange(archive.Entries.Select(entry => (entry, (AcbfPage?)null)));
            }
            if (order.Count == 0)
            {
                return Failure(format, MediaStatus.Unsupported, MediaComments.UnsupportedMediaType,
                    "The ACBF document embeds no images (its pages are separate files).");
            }

            var wanted = new HashSet<int>();
            var failed = new List<string>();
            foreach (var (entry, _) in order)
            {
                if (entry.Size > options.Limits.MaxEntrySize)
                {
                    failed.Add(entry.Name);
                }
                else
                {
                    wanted.Add(entry.Index);
                }
            }
            var details = new Dictionary<int, (string MediaType, int? Width, int? Height)>();
            try
            {
                ((IComicArchive)archive).ReadEntries(entry => wanted.Contains(entry.Index), (entry, stream) =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        if (AnalyzePage(stream, options.AnalyzeDimensions) is { } page)
                        {
                            details[entry.Index] = page;
                        }
                    }
                    catch (Exception exception) when (exception is ArchiveLimitExceededException or InvalidDataException)
                    {
                        // listed as failed below
                    }
                }, cancellationToken);
            }
            catch (ArchiveException exception)
            {
                return Failure(format, MediaStatus.Error, MediaComments.EntriesError, exception.Message);
            }

            var pages = new List<BookPage>();
            var acbfPages = new List<AcbfPage?>();
            var files = new List<BookMediaFile>();
            foreach (var (entry, page) in order)
            {
                if (details.TryGetValue(entry.Index, out var image))
                {
                    pages.Add(new BookPage(pages.Count + 1, entry.Name, image.MediaType, image.Width, image.Height, entry.Size));
                    acbfPages.Add(page);
                }
                else if (page is not null || wanted.Contains(entry.Index))
                {
                    // named as a page, or the fallback took it: an embedded file that is no image is a file when nothing named it
                    if (page is null)
                    {
                        files.Add(new BookMediaFile(entry.Name, null, entry.Size));
                    }
                    else
                    {
                        failed.Add(entry.Name);
                    }
                }
            }
            var errorSummary = failed.Count > 0 ? $"{MediaComments.SomeEntriesFailed} [{string.Join(", ", failed.Distinct())}]" : null;
            var comicInfo = document.ToComicInfo(acbfPages);
            IReadOnlyList<IReadOnlyList<AcbfFrame>>? pageFrames = acbfPages.Exists(page => page is { Frames.Count: > 0 })
                ? acbfPages.ConvertAll(page => page?.Frames ?? (IReadOnlyList<AcbfFrame>)[])
                : null;
            if (pages.Count == 0)
            {
                return new BookAnalysis
                {
                    Format = format.Format,
                    MediaType = format.MediaType,
                    Status = MediaStatus.Error,
                    Comment = MediaComments.NoPages,
                    Detail = errorSummary ?? "The ACBF document has no readable page images.",
                    IsSolid = true,
                    Files = files,
                    ComicInfo = comicInfo,
                    Acbf = document,
                };
            }
            return new BookAnalysis
            {
                Format = format.Format,
                MediaType = format.MediaType,
                Status = MediaStatus.Ready,
                Comment = errorSummary,
                Detail = errorSummary,
                Pages = pages,
                IsSolid = true,
                Files = files,
                ComicInfo = comicInfo,
                Acbf = document,
                PageFrames = pageFrames,
            };
        }
    }

    /// <summary>
    /// The metadata of an open archive without a full analysis (metadata refresh, series aggregation): its ComicInfo.xml (the one with
    /// the shortest name), else its ACBF document mapped to ComicInfo with the page order the analysis gives (pages are taken by file
    /// name here, not sniffed). Null when it has neither or they cannot be read.
    /// </summary>
    /// <exception cref="ArchiveException">The archive cannot be read.</exception>
    public static ComicInfo? ReadMetadata(IComicArchive archive, BookAnalysisOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(archive);
        options ??= BookAnalysisOptions.Default;
        var comicInfoEntry = archive.Entries
            .Where(entry => ComicInfoParser.IsComicInfoFileName(entry.Name) && !IsJunkEntry(entry.Name))
            .OrderBy(entry => entry.Name.Length)
            .FirstOrDefault();
        if (comicInfoEntry is not null && comicInfoEntry.Size <= options.MaxComicInfoBytes)
        {
            using var stream = archive.OpenEntry(comicInfoEntry);
            if (ComicInfoParser.Parse(stream, options.MaxComicInfoBytes) is { } comicInfo)
            {
                return comicInfo;
            }
        }

        if (archive is AcbfBookArchive standalone)
        {
            var pages = new List<AcbfPage?>();
            foreach (var page in standalone.Document.Pages)
            {
                if (AcbfPages.EmbeddedId(page.ImageHref) is { } id && standalone.FindEntry(id) is not null)
                {
                    pages.Add(page);
                }
            }
            return standalone.Document.ToComicInfo(pages.Count > 0 ? pages : null);
        }

        var acbfEntry = archive.Entries
            .Where(entry => AcbfParser.IsAcbfFileName(entry.Name) && !IsJunkEntry(entry.Name))
            .OrderBy(entry => Depth(entry.Name))
            .FirstOrDefault();
        if (acbfEntry is null || acbfEntry.Size > options.MaxAcbfBytes)
        {
            return null;
        }
        AcbfDocument? acbf;
        using (var stream = archive.OpenEntry(acbfEntry))
        {
            acbf = AcbfParser.Parse(stream, options.MaxAcbfBytes);
        }
        if (acbf is null || acbf.IsPanelDocument)
        {
            return null;
        }
        var names = archive.Entries
            .Where(entry => !IsJunkEntry(entry.Name) && PageMediaTypes.IsImageFileName(entry.Name))
            .Select(entry => entry.Name)
            .Order(NaturalPathComparer.Instance)
            .ToList();
        return acbf.ToComicInfo(AcbfPages.Order(acbf, acbfEntry.Name, names)?.Select(page => page.Page).ToList());
    }

    /// <summary>True when an entry is junk that is never a page: anything in a <c>__MACOSX</c> folder, dot-files and dot-folders.</summary>
    public static bool IsJunkEntry(string name)
    {
        foreach (var segment in name.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment.StartsWith('.') || segment.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static BookAnalysis AnalyzeArchive(string path, DetectedBookFormat format, BookAnalysisOptions options, CancellationToken cancellationToken)
    {
        IComicArchive archive;
        try
        {
            archive = BookArchive.Open(path, options.Limits, format.Format);
        }
        catch (ArchiveEncryptedException exception)
        {
            return Failure(format, MediaStatus.Unsupported, MediaComments.Encrypted, exception.Message);
        }
        catch (ArchiveMultiVolumeException exception)
        {
            return Failure(format, MediaStatus.Unsupported, MediaComments.MultiVolume, exception.Message);
        }
        catch (Exception exception) when (exception is InvalidDataException or ArchiveException)
        {
            return Failure(format, MediaStatus.Error, MediaComments.EntriesError, exception.Message);
        }
        catch (IOException exception) when (exception is not FileNotFoundException and not DirectoryNotFoundException)
        {
            return Failure(format, MediaStatus.Error, MediaComments.EntriesError, exception.Message);
        }

        using (archive)
        {
            // The shallowest ComicInfo.xml wins (normally the one in the root); the same for an ACBF document
            ComicArchiveEntry? comicInfoEntry = null;
            ComicArchiveEntry? acbfEntry = null;
            var candidates = new HashSet<int>();
            var failed = new List<string>();
            // why each failed entry failed, for the detail an admin sees on the ignored files list
            var reasons = new Dictionary<string, string>(StringComparer.Ordinal);
            var files = new List<BookMediaFile>();
            foreach (var entry in archive.Entries)
            {
                if (IsJunkEntry(entry.Name))
                {
                    continue;
                }

                if (ComicInfoParser.IsComicInfoFileName(entry.Name))
                {
                    if (comicInfoEntry is null || Depth(entry.Name) < Depth(comicInfoEntry.Name))
                    {
                        comicInfoEntry = entry;
                    }

                    files.Add(new BookMediaFile(entry.Name, "application/xml", entry.Size));
                }
                else if (AcbfParser.IsAcbfFileName(entry.Name))
                {
                    if (acbfEntry is null || Depth(entry.Name) < Depth(acbfEntry.Name))
                    {
                        acbfEntry = entry;
                    }

                    files.Add(new BookMediaFile(entry.Name, "application/xml", entry.Size));
                }
                else if (IsPageCandidate(entry.Name))
                {
                    if (entry.Size > options.Limits.MaxEntrySize)
                    {
                        failed.Add(entry.Name);
                        reasons[entry.Name] = string.Create(CultureInfo.InvariantCulture, $"{entry.Size:N0} bytes, over the page limit of {options.Limits.MaxEntrySize:N0}");
                    }
                    else
                    {
                        candidates.Add(entry.Index);
                    }
                }
                else
                {
                    files.Add(new BookMediaFile(entry.Name, GuessFileMediaType(entry.Name), entry.Size));
                }
            }

            var pages = new List<(ComicArchiveEntry Entry, string MediaType, int? Width, int? Height)>();
            ComicInfo? comicInfo = null;
            AcbfDocument? acbf = null;
            // the entry being read, or the last one read: a reader failure between entries names where it happened
            string? reading = null;
            var finished = false;
            try
            {
                archive.ReadEntries(
                    entry => candidates.Contains(entry.Index) || entry == comicInfoEntry || entry == acbfEntry,
                    (entry, stream) =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        reading = entry.Name;
                        finished = false;
                        if (entry == comicInfoEntry)
                        {
                            comicInfo = entry.Size <= options.MaxComicInfoBytes ? ComicInfoParser.Parse(stream, options.MaxComicInfoBytes) : null;
                            finished = true;
                            return;
                        }

                        if (entry == acbfEntry)
                        {
                            acbf = entry.Size <= options.MaxAcbfBytes ? AcbfParser.Parse(stream, options.MaxAcbfBytes) : null;
                            finished = true;
                            return;
                        }

                        try
                        {
                            var page = AnalyzePage(stream, options.AnalyzeDimensions);
                            if (page is { } value)
                            {
                                pages.Add((entry, value.MediaType, value.Width, value.Height));
                            }
                            else if (PageMediaTypes.IsImageFileName(entry.Name))
                            {
                                // An image by name but not by content; entries without extension that are no images are just files
                                failed.Add(entry.Name);
                                reasons[entry.Name] = "not an image";
                            }
                            else
                            {
                                files.Add(new BookMediaFile(entry.Name, null, entry.Size));
                            }
                        }
                        catch (Exception exception) when (exception is not OperationCanceledException and not OutOfMemoryException)
                        {
                            // One damaged page (a CRC error, a broken deflate stream, a decoder failure on its header) costs that page,
                            // not the book: it is listed with its reason and the other pages stay readable
                            failed.Add(entry.Name);
                            reasons[entry.Name] = Explain(exception);
                        }
                        finished = true;
                    },
                    cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException or NotSupportedException)
            {
                return Failure(format, MediaStatus.Error, MediaComments.EntriesError, While(reading, finished, exception));
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // the archive reader failed between entries: name the entry it was at, an "unknown error" alone helps nobody
                return Failure(format, MediaStatus.Error, MediaComments.UnknownError, While(reading, finished, exception));
            }

            pages.Sort((x, y) => NaturalPathComparer.Instance.Compare(x.Entry.Name, y.Entry.Name));

            // Without ComicInfo.xml, an ACBF document gives the metadata and the page order (ComicInfo's Pages index the natural order,
            // so with a ComicInfo.xml the order stays natural and ACBF is not used). A document of only panels (written by the panel
            // editor or the app, docs/panels.md) lists the pages in natural order and has no metadata: the file name gives it.
            AcbfDocument? usedAcbf = null;
            if (comicInfo is null && acbf is not null && acbfEntry is not null && !acbf.IsPanelDocument)
            {
                var ordered = AcbfPages.Order(acbf, acbfEntry.Name, pages.ConvertAll(page => page.Entry.Name));
                if (ordered is not null)
                {
                    pages = ordered.Select(page => pages[page.Source]).ToList();
                }
                comicInfo = acbf.ToComicInfo(ordered?.Select(page => page.Page).ToList());
                usedAcbf = acbf;
            }

            var bookPages = new List<BookPage>(pages.Count);
            foreach (var (entry, mediaType, width, height) in pages)
            {
                bookPages.Add(new BookPage(bookPages.Count + 1, entry.Name, mediaType, width, height, entry.Size, entry.Crc32));
            }
            // the panel frames, also when a ComicInfo.xml gives the metadata (docs/panels.md)
            var pageFrames = acbf is not null && acbfEntry is not null ? PageFrames(acbf, acbfEntry.Name, bookPages) : null;

            files.Sort((x, y) => NaturalPathComparer.Instance.Compare(x.FileName, y.FileName));
            failed.Sort(NaturalPathComparer.Instance);
            var errorSummary = failed.Count > 0 ? $"{MediaComments.SomeEntriesFailed} [{string.Join(", ", failed)}]" : null;
            var failedDetail = failed.Count > 0
                ? "Pages that could not be read: " + string.Join("; ", failed.Select(name => reasons.TryGetValue(name, out var why) ? $"{name} ({why})" : name))
                : null;
            if (archive.Incomplete is { } incomplete)
            {
                // the pages before the cut are fine: the book stays readable, the detail says the file is damaged
                failedDetail = failedDetail is null ? incomplete : failedDetail + ". " + incomplete;
            }

            if (bookPages.Count == 0)
            {
                return new BookAnalysis
                {
                    Format = format.Format,
                    MediaType = format.MediaType,
                    Status = MediaStatus.Error,
                    Comment = MediaComments.NoPages,
                    Detail = failedDetail ?? "The archive contains no images.",
                    IsSolid = archive.IsSolid,
                    Files = files,
                    ComicInfo = comicInfo,
                    ComicInfoEntryName = comicInfo is null || usedAcbf is not null ? null : comicInfoEntry?.Name,
                    Acbf = usedAcbf,
                    AcbfEntryName = usedAcbf is null ? null : acbfEntry?.Name,
                };
            }

            return new BookAnalysis
            {
                Format = format.Format,
                MediaType = format.MediaType,
                Status = MediaStatus.Ready,
                Comment = errorSummary,
                Detail = failedDetail,
                Pages = bookPages,
                IsSolid = archive.IsSolid,
                Files = files,
                ComicInfo = comicInfo,
                ComicInfoEntryName = comicInfo is null || usedAcbf is not null ? null : comicInfoEntry?.Name,
                Acbf = usedAcbf,
                AcbfEntryName = usedAcbf is null ? null : acbfEntry?.Name,
                PageFrames = pageFrames,
            };
        }
    }

    /// <summary>
    /// The panel frames of an open book's ACBF document for its stored pages (the books analyzed before frames were kept, docs/panels.md):
    /// the shallowest <c>.acbf</c> of an archive, or the document of a standalone ACBF. Null when it has none, it cannot be read or it
    /// has no frames.
    /// </summary>
    /// <exception cref="ArchiveException">The archive cannot be read.</exception>
    public static IReadOnlyList<IReadOnlyList<AcbfFrame>>? ReadPageFrames(IComicArchive archive, IReadOnlyList<BookPage> pages, BookAnalysisOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(archive);
        options ??= BookAnalysisOptions.Default;
        if (archive is AcbfBookArchive standalone)
        {
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < pages.Count; i++)
            {
                index.TryAdd(pages[i].FileName, i);
            }
            var result = new IReadOnlyList<AcbfFrame>[pages.Count];
            var any = false;
            foreach (var page in standalone.Document.Pages)
            {
                if (page.Frames.Count > 0 && AcbfPages.EmbeddedId(page.ImageHref) is { } id && standalone.FindEntry(id) is { } entry
                    && index.TryGetValue(entry.Name, out var at) && result[at] is null)
                {
                    result[at] = page.Frames;
                    any = true;
                }
            }
            if (!any)
            {
                return null;
            }
            for (var i = 0; i < result.Length; i++)
            {
                result[i] ??= [];
            }
            return result;
        }

        var acbfEntry = archive.Entries
            .Where(entry => AcbfParser.IsAcbfFileName(entry.Name) && !IsJunkEntry(entry.Name))
            .OrderBy(entry => Depth(entry.Name))
            .FirstOrDefault();
        if (acbfEntry is null || acbfEntry.Size > options.MaxAcbfBytes)
        {
            return null;
        }
        AcbfDocument? document;
        using (var stream = archive.OpenEntry(acbfEntry))
        {
            document = AcbfParser.Parse(stream, options.MaxAcbfBytes);
        }
        return document is null ? null : PageFrames(document, acbfEntry.Name, pages);
    }

    /// <summary>
    /// The frames of each page (by the document's hrefs, as the page order is matched); null when no listed page has frames. A page the
    /// document lists twice takes the frames of its first listing.
    /// </summary>
    internal static IReadOnlyList<IReadOnlyList<AcbfFrame>>? PageFrames(AcbfDocument document, string documentEntryName, IReadOnlyList<BookPage> pages)
    {
        if (!document.HasFrames)
        {
            return null;
        }
        var resolve = AcbfPages.Resolver(documentEntryName, pages.Select(page => page.FileName).ToList());
        var result = new IReadOnlyList<AcbfFrame>[pages.Count];
        var any = false;
        foreach (var page in document.Pages)
        {
            if (page.Frames.Count > 0 && resolve(page.ImageHref) is { } index && result[index] is null)
            {
                result[index] = page.Frames;
                any = true;
            }
        }
        if (!any)
        {
            return null;
        }
        for (var i = 0; i < result.Length; i++)
        {
            result[i] ??= [];
        }
        return result;
    }

    /// <summary>Sniffs the media type and (optionally) reads the dimensions of one entry; null when it is not an image.</summary>
    private static (string MediaType, int? Width, int? Height)? AnalyzePage(Stream stream, bool analyzeDimensions)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(IdentifyPrefixBytes);
        try
        {
            return AnalyzePage(stream, analyzeDimensions, buffer);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static (string MediaType, int? Width, int? Height)? AnalyzePage(Stream stream, bool analyzeDimensions, byte[] buffer)
    {
        // Only as much of the entry as its header needs: 16 KiB first (enough for almost every page), more only when the header says so
        var wanted = analyzeDimensions ? FirstIdentifyBytes : SniffBytes;
        var length = stream.ReadAtLeast(buffer.AsSpan(0, wanted), wanted, throwOnEndOfStream: false);
        var mediaType = PageSniffer.Sniff(buffer.AsSpan(0, length));
        if (mediaType is null)
        {
            return null;
        }

        if (!analyzeDimensions || mediaType is "image/avif" or "image/jxl")
        {
            return (mediaType, null, null);
        }

        // Our own header parser (JPEG, PNG, GIF, WebP, BMP, QOI): no exception for a prefix that ends too early
        var header = ImageHeaders.Read(buffer.AsSpan(0, length));
        var dropped = false;
        if (header.Status == ImageHeaderStatus.NeedMoreData)
        {
            header = ReadMore(stream, buffer, length, header, out length, out dropped);
        }
        switch (header.Status)
        {
            case ImageHeaderStatus.Found:
                return (mediaType, header.Width, header.Height);
            case ImageHeaderStatus.NeedMoreData:
                // the entry ends before its dimensions (truncated)
                return (mediaType, null, null);
            case ImageHeaderStatus.Invalid when dropped:
                // a malformed JPEG found after skipping segments that were not kept: nothing left to show ImageSharp
                return (mediaType, null, null);
        }

        // Formats the parser does not read (TIFF, TGA, ...) and headers it calls malformed: ImageSharp on the whole entry, bounded by the
        // entry limit (a TIFF may have its directory at the end)
        using var whole = new PooledBufferStream();
        whole.Write(buffer, 0, length);
        stream.CopyTo(whole);
        whole.Position = 0;
        var details = ImageDetection.Identify(whole);
        return (mediaType, details?.Width, details?.Height);
    }

    /// <summary>
    /// Reads on until the header is complete: for JPEG, segments before the frame header that do not fit (EXIF, ICC profiles,
    /// thumbnails) are skipped in the stream without being kept, so the buffer never holds more than one refill; other formats get one
    /// longer prefix. <paramref name="dropped"/> tells whether bytes of the entry were skipped (the buffer no longer starts at the
    /// entry's start).
    /// </summary>
    private static ImageHeader ReadMore(Stream stream, byte[] buffer, int length, ImageHeader header, out int newLength, out bool dropped)
    {
        dropped = false;
        if (header.MediaType != "image/jpeg")
        {
            if (length < buffer.Length)
            {
                length += stream.ReadAtLeast(buffer.AsSpan(length), buffer.Length - length, throwOnEndOfStream: false);
                header = ImageHeaders.Read(buffer.AsSpan(0, length));
            }
            newLength = length;
            return header;
        }

        while (header.Status == ImageHeaderStatus.NeedMoreData)
        {
            var resume = header.Resume;
            if (resume >= length)
            {
                if (!Skip(stream, buffer, resume - length))
                {
                    break;
                }
                length = 0;
                dropped = true;
            }
            else if (resume > 0)
            {
                buffer.AsSpan((int)resume, length - (int)resume).CopyTo(buffer);
                length -= (int)resume;
                dropped = true;
            }
            else if (length == buffer.Length)
            {
                // no progress possible (a buffer of fill bytes)
                header = ImageHeader.Invalid(header.MediaType);
                break;
            }
            var read = stream.ReadAtLeast(buffer.AsSpan(length, Math.Min(buffer.Length - length, FirstIdentifyBytes)), 1, throwOnEndOfStream: false);
            if (read == 0)
            {
                break;
            }
            length += read;
            header = ImageHeaders.ContinueJpeg(buffer.AsSpan(0, length));
        }
        newLength = length;
        return header;
    }

    /// <summary>Reads and discards <paramref name="count"/> bytes; false when the stream ends first</summary>
    private static bool Skip(Stream stream, byte[] buffer, long count)
    {
        while (count > 0)
        {
            var read = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, count));
            if (read == 0)
            {
                return false;
            }
            count -= read;
        }
        return true;
    }

    /// <summary>Entries that may be pages: an image extension, or no extension at all (sniffed by content).</summary>
    private static bool IsPageCandidate(string name) =>
        PageMediaTypes.IsImageFileName(name) || !Path.HasExtension(name.AsSpan(name.AsSpan().LastIndexOfAny('/', '\\') + 1));

    private static int Depth(string name) => name.AsSpan().Count('/') + name.AsSpan().Count('\\');

    private static string? GuessFileMediaType(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".xml" or ".acbf" => "application/xml",
        ".txt" or ".nfo" => "text/plain",
        ".json" => "application/json",
        ".htm" or ".html" or ".xhtml" => "text/html",
        ".css" => "text/css",
        _ => null,
    };

    /// <summary>True when the ZIP has an EPUB mimetype entry or an OCF container.</summary>
    private static bool LooksLikeEpub(string path, ArchiveLimits limits)
    {
        try
        {
            using var archive = BookArchive.Open(path, limits, BookFormat.Cbz);
            if (archive.FindEntry("META-INF/container.xml") is not null)
            {
                return true;
            }

            if (archive.FindEntry("mimetype") is { Size: < 256 } mimetype)
            {
                using var stream = archive.OpenEntry(mimetype);
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd().Trim() == BookFormats.EpubMediaType;
            }

            return false;
        }
        catch (Exception exception) when (exception is InvalidDataException or ArchiveException)
        {
            return false;
        }
    }

    private static BookAnalysis Failure(DetectedBookFormat? format, MediaStatus status, string comment, string detail, string? mediaType = null) => new()
    {
        Format = format?.Format,
        MediaType = format?.MediaType ?? mediaType,
        Status = status,
        Comment = comment,
        Detail = detail,
    };
}
