using StripWolf.Server.Core.Archives;
using StripWolf.Server.Core.Formats;
using StripWolf.Server.Core.Images;
using StripWolf.Server.Core.Metadata;
using StripWolf.Server.Core.Sorting;

namespace StripWolf.Server.Core.Analysis;

/// <summary>
/// Analyzes a book file like Komga's <c>BookAnalyzer</c>: detects the real format by magic bytes, lists the image entries in
/// natural order with their sniffed media types (and optionally their dimensions, from the headers only), reads ComicInfo.xml
/// and skips junk (<c>__MACOSX</c>, dot-files, non-images).
/// PDF and EPUB are recognized but their pages are not supported yet: they come back UNSUPPORTED with their media type, so
/// the scanner can still list them for download.
/// Stateless and thread-safe; each call opens and closes the file. Synchronous (file I/O and header parsing); run it on a
/// background worker.
/// </summary>
public static class BookAnalyzer
{
    /// <summary>Bytes read from each image entry when only the media type is needed.</summary>
    private const int SniffBytes = PageMediaTypes.SniffHeaderSize;

    /// <summary>Bytes read from each image entry for its dimensions; enough for the headers of nearly all files.</summary>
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

            if (!BookFormats.IsComicArchive(format.Format))
            {
                return Failure(format, MediaStatus.Unsupported, MediaComments.UnsupportedMediaType, $"Pages of {format.Format} files are not supported yet.");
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
            return Failure(format, MediaStatus.Error, MediaComments.UnknownError, exception.GetType().Name + ": " + exception.Message);
        }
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
        IBookArchive archive;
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
            // The shallowest ComicInfo.xml wins (normally the one in the root)
            BookArchiveEntry? comicInfoEntry = null;
            var candidates = new HashSet<int>();
            var failed = new List<string>();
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
                else if (IsPageCandidate(entry.Name))
                {
                    if (entry.Size > options.Limits.MaxEntrySize)
                    {
                        failed.Add(entry.Name);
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

            var pages = new List<(BookArchiveEntry Entry, string MediaType, int? Width, int? Height)>();
            ComicInfo? comicInfo = null;
            try
            {
                archive.ReadEntries(
                    entry => candidates.Contains(entry.Index) || entry == comicInfoEntry,
                    (entry, stream) =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (entry == comicInfoEntry)
                        {
                            comicInfo = entry.Size <= options.MaxComicInfoBytes ? ComicInfoParser.Parse(stream, options.MaxComicInfoBytes) : null;
                            return;
                        }

                        try
                        {
                            var page = AnalyzePage(entry, stream, options.AnalyzeDimensions);
                            if (page is { } value)
                            {
                                pages.Add((entry, value.MediaType, value.Width, value.Height));
                            }
                            else if (PageMediaTypes.IsImageFileName(entry.Name))
                            {
                                // An image by name but not by content; entries without extension that are no images are just files
                                failed.Add(entry.Name);
                            }
                            else
                            {
                                files.Add(new BookMediaFile(entry.Name, null, entry.Size));
                            }
                        }
                        catch (Exception exception) when (exception is ArchiveLimitExceededException or InvalidDataException)
                        {
                            failed.Add(entry.Name);
                        }
                    },
                    cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException or NotSupportedException)
            {
                return Failure(format, MediaStatus.Error, MediaComments.EntriesError, exception.Message);
            }

            pages.Sort((x, y) => NaturalPathComparer.Instance.Compare(x.Entry.Name, y.Entry.Name));
            var bookPages = new List<BookPage>(pages.Count);
            foreach (var (entry, mediaType, width, height) in pages)
            {
                bookPages.Add(new BookPage(bookPages.Count + 1, entry.Name, mediaType, width, height, entry.Size));
            }

            files.Sort((x, y) => NaturalPathComparer.Instance.Compare(x.FileName, y.FileName));
            failed.Sort(NaturalPathComparer.Instance);
            var errorSummary = failed.Count > 0 ? $"{MediaComments.SomeEntriesFailed} [{string.Join(", ", failed)}]" : null;

            if (bookPages.Count == 0)
            {
                return new BookAnalysis
                {
                    Format = format.Format,
                    MediaType = format.MediaType,
                    Status = MediaStatus.Error,
                    Comment = MediaComments.NoPages,
                    Detail = errorSummary ?? "The archive contains no images.",
                    Files = files,
                    ComicInfo = comicInfo,
                    ComicInfoEntryName = comicInfo is null ? null : comicInfoEntry?.Name,
                };
            }

            return new BookAnalysis
            {
                Format = format.Format,
                MediaType = format.MediaType,
                Status = MediaStatus.Ready,
                Comment = errorSummary,
                Detail = errorSummary,
                Pages = bookPages,
                Files = files,
                ComicInfo = comicInfo,
                ComicInfoEntryName = comicInfo is null ? null : comicInfoEntry?.Name,
            };
        }
    }

    /// <summary>Sniffs the media type and (optionally) reads the dimensions of one entry; null when it is not an image.</summary>
    private static (string MediaType, int? Width, int? Height)? AnalyzePage(BookArchiveEntry entry, Stream stream, bool analyzeDimensions)
    {
        var buffer = new byte[analyzeDimensions ? IdentifyPrefixBytes : SniffBytes];
        var length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        var prefix = buffer.AsSpan(0, length);
        var mediaType = PageMediaTypes.Sniff(prefix);
        if (mediaType is null)
        {
            return null;
        }

        if (!analyzeDimensions || mediaType is "image/avif" or "image/jxl")
        {
            return (mediaType, null, null);
        }

        var details = ImageService.Identify(prefix);
        if (details is null && length == buffer.Length)
        {
            // The header did not fit into the prefix (e.g. a TIFF with its directory at the end): read the rest, bounded by the entry limit
            using var whole = new MemoryStream();
            whole.Write(prefix);
            stream.CopyTo(whole);
            details = ImageService.Identify(whole.GetBuffer().AsSpan(0, (int)whole.Length));
        }

        return (mediaType, details?.Width, details?.Height);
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
