using System.Buffers;
using System.IO.Compression;
using StripWolf.Formats.Archives;
using StripWolf.Formats.Images;
using StripWolf.Formats.Metadata;
using StripWolf.Formats.Panels;

namespace StripWolf.Archives;

/// <summary>
/// Writes panels into a CBZ (the server's "Save panels into the file", docs/panels.md, and the StripWolf app's panel fixes): copies the
/// ZIP entry by entry into a new one, with the ACBF document a reader uses (the shallowest <c>.acbf</c> that is no junk) replaced by a copy with the new frames
/// (<see cref="AcbfRewriter.ReplaceFrames"/>: metadata, text layers and jumps stay), or, when the CBZ has none, a new
/// <see cref="StandaloneAcbfName"/> that lists every page in book order (<see cref="AcbfWriter"/>; a document of only panels,
/// <see cref="AcbfDocument.IsPanelDocument"/>, so the book keeps its metadata and page order). Every other entry keeps its name, time and
/// content; stored entries stay stored, the others are deflated again. Entry names are untrusted and only compared, never used as paths;
/// every entry is bounded by <see cref="ArchiveLimits.MaxEntrySize"/> and all together by the <c>maxTotalBytes</c> of <see cref="Write"/>.
/// </summary>
public static class CbzPanelWriter
{
    /// <summary>The name of the ACBF document written into a CBZ that has none</summary>
    public const string StandaloneAcbfName = "book.acbf";

    /// <summary>Writes the copy of <paramref name="path"/> to <paramref name="output"/> (a new, empty, writable stream).</summary>
    /// <exception cref="ArchiveException">Not a readable ZIP, encrypted, over a limit, or its ACBF document cannot be read.</exception>
    public static PanelFileResult Write(string path, IReadOnlyList<PanelFilePage> pages, Stream output, ArchiveLimits? limits = null,
        long maxTotalBytes = 0, int maxAcbfBytes = ComicInfoLimits.AcbfDefaultMaxBytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(output);
        limits ??= ArchiveLimits.Default;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan);
        if (maxTotalBytes <= 0)
        {
            // the bound uploads and conversions use
            maxTotalBytes = (file.Length * 20) + (64L * 1024 * 1024);
        }
        ZipArchive source;
        try
        {
            source = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (InvalidDataException exception)
        {
            throw new ArchiveException("The book is not a readable ZIP archive.", exception);
        }
        using (source)
        {
            if (source.Entries.Count > limits.MaxEntries)
            {
                throw new ArchiveLimitExceededException($"The archive has more than {limits.MaxEntries} entries.");
            }
            var documentEntry = source.Entries
                .Where(entry => entry.Name.Length > 0 && AcbfParser.IsAcbfFileName(entry.FullName) && !PageEntries.IsJunk(entry.FullName))
                .OrderBy(entry => Depth(entry.FullName))
                .FirstOrDefault();

            var frames = Frames(source, pages, limits);
            byte[]? document = null;
            string? documentName = null;
            var written = 0;
            if (frames.Any(page => page is not null))
            {
                if (documentEntry is null)
                {
                    documentName = StandaloneAcbfName;
                    (document, written) = NewDocument(pages, frames);
                }
                else
                {
                    documentName = documentEntry.FullName;
                    (document, written) = ReplacedDocument(documentEntry, pages, frames, maxAcbfBytes);
                }
            }
            else
            {
                documentEntry = null;
            }

            // the page types a person set go into the ComicInfo.xml the analysis reads (its Image indexes the natural page order, which
            // is the book's order when it has one); a CBZ without one keeps its types on the server
            var comicInfoEntry = source.Entries
                .Where(entry => entry.Name.Length > 0 && ComicInfoParser.IsComicInfoFileName(entry.FullName) && !PageEntries.IsJunk(entry.FullName))
                .OrderBy(entry => Depth(entry.FullName))
                .FirstOrDefault();
            var types = new Dictionary<int, ComicInfoPageType>();
            for (var i = 0; i < pages.Count; i++)
            {
                if (pages[i].Type is { } type)
                {
                    types[i] = type;
                }
            }
            byte[]? comicInfo = null;
            if (comicInfoEntry is not null && types.Count > 0)
            {
                comicInfo = ComicInfoRewriter.SetPageTypes(ReadSmall(comicInfoEntry, ComicInfoLimits.DefaultMaxBytes), types)
                    ?? throw new ArchiveException("The book's ComicInfo.xml cannot be read.");
            }
            else
            {
                comicInfoEntry = null;
                types.Clear();
            }
            if (document is null && comicInfo is null)
            {
                throw new NothingToWriteException();
            }

            var buffer = ArrayPool<byte>.Shared.Rent(81920);
            long total = 0;
            try
            {
                using var target = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
                if (source.Comment.Length > 0)
                {
                    target.Comment = source.Comment;
                }
                var replacedName = false;
                foreach (var entry in source.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (entry.IsEncrypted)
                    {
                        throw new ArchiveEncryptedException("The archive is encrypted.");
                    }
                    if (entry == comicInfoEntry)
                    {
                        WriteDocument(target, entry.FullName, comicInfo!, entry.LastWriteTime);
                        continue;
                    }
                    if (document is not null && (entry == documentEntry || (documentEntry is null && entry.FullName == documentName)))
                    {
                        // the new document takes the old one's place (or that of a junk entry of the same name)
                        if (!replacedName)
                        {
                            WriteDocument(target, documentName!, document, entry.LastWriteTime);
                            replacedName = true;
                        }
                        continue;
                    }
                    if (entry.Length > limits.MaxEntrySize)
                    {
                        throw new ArchiveLimitExceededException($"An entry declares {entry.Length} bytes, more than the limit of {limits.MaxEntrySize}.");
                    }
                    // a folder entry has no name part and no content
                    var stored = entry.Name.Length == 0 || entry.CompressedLength >= entry.Length;
                    var copy = target.CreateEntry(entry.FullName, stored ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                    copy.LastWriteTime = entry.LastWriteTime;
                    copy.ExternalAttributes = entry.ExternalAttributes;
                    if (entry.Comment.Length > 0)
                    {
                        copy.Comment = entry.Comment;
                    }
                    using var input = OpenEntry(entry);
                    using var stream = copy.Open();
                    long length = 0;
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        length += read;
                        total += read;
                        if (length > limits.MaxEntrySize || total > maxTotalBytes)
                        {
                            throw new ArchiveLimitExceededException("The archive unpacks to more than its limit.");
                        }
                        stream.Write(buffer, 0, read);
                    }
                }
                if (document is not null && !replacedName)
                {
                    WriteDocument(target, documentName!, document, DateTimeOffset.Now);
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
            return new PanelFileResult(documentName, document is not null && documentEntry is null, written, types.Count);
        }
    }

    /// <summary>
    /// The frames of each page in pixels (null: keep the document's): the size from the image's header in the archive, else the stored
    /// size; null for a page whose size is unknown
    /// </summary>
    private static IReadOnlyList<AcbfFrame>?[] Frames(ZipArchive source, IReadOnlyList<PanelFilePage> pages, ArchiveLimits limits)
    {
        var byName = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var entry in source.Entries)
        {
            byName.TryAdd(entry.FullName, entry);
        }
        var result = new IReadOnlyList<AcbfFrame>?[pages.Count];
        var header = ArrayPool<byte>.Shared.Rent(HeaderBytes);
        try
        {
            for (var i = 0; i < pages.Count; i++)
            {
                if (pages[i].Panels is not { } panels)
                {
                    continue;
                }
                var (width, height) = (pages[i].Width ?? 0, pages[i].Height ?? 0);
                if (byName.TryGetValue(pages[i].EntryName, out var entry) && entry.Length <= limits.MaxEntrySize && !entry.IsEncrypted)
                {
                    using var stream = OpenEntry(entry);
                    var length = stream.ReadAtLeast(header.AsSpan(0, HeaderBytes), HeaderBytes, throwOnEndOfStream: false);
                    if (ImageHeaders.Read(header.AsSpan(0, length)) is { Status: ImageHeaderStatus.Found } found)
                    {
                        (width, height) = (found.Width, found.Height);
                    }
                }
                if (width > 0 && height > 0)
                {
                    result[i] = AcbfPanels.ToFrames(panels, width, height);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(header);
        }
        return result;
    }

    /// <summary>How much of a page is read for its size (a JPEG whose frame header comes later falls back to the stored size)</summary>
    private const int HeaderBytes = 64 * 1024;

    /// <summary>A metadata entry as bytes, at most <paramref name="maxBytes"/> (a lying header is caught while reading)</summary>
    private static byte[] ReadSmall(ZipArchiveEntry entry, int maxBytes)
    {
        if (entry.Length > maxBytes)
        {
            throw new ArchiveLimitExceededException($"{entry.FullName} is larger than the limit.");
        }
        using var input = OpenEntry(entry);
        using var copy = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (copy.Length + read > maxBytes)
            {
                throw new ArchiveLimitExceededException($"{entry.FullName} is larger than the limit.");
            }
            copy.Write(buffer, 0, read);
        }
        return copy.ToArray();
    }

    private static Stream OpenEntry(ZipArchiveEntry entry)
    {
        try
        {
            return entry.Open();
        }
        catch (InvalidDataException exception)
        {
            throw new ArchiveException("An entry of the archive cannot be read.", exception);
        }
    }

    private static void WriteDocument(ZipArchive target, string name, byte[] document, DateTimeOffset time)
    {
        var entry = target.CreateEntry(name, CompressionLevel.Optimal);
        entry.LastWriteTime = time;
        using var stream = entry.Open();
        stream.Write(document);
    }

    /// <summary>A new document of only pages and frames: every page in book order, the first one as the cover page</summary>
    private static (byte[] Document, int Pages) NewDocument(IReadOnlyList<PanelFilePage> pages, IReadOnlyList<AcbfFrame>?[] frames)
    {
        if (pages.Count == 0)
        {
            throw new ArchiveException("The book has no pages.");
        }
        using var stream = new MemoryStream();
        AcbfWriter.Write(stream, pages.Select((page, index) => new AcbfPage(Href(page.EntryName, ""), frames[index] ?? [], index == 0)).ToList());
        return (stream.ToArray(), frames.Count(page => page is not null));
    }

    /// <summary>The book's document with the frames of the given pages replaced; pages it does not list are added to its body</summary>
    private static (byte[] Document, int Pages) ReplacedDocument(ZipArchiveEntry entry, IReadOnlyList<PanelFilePage> pages, IReadOnlyList<AcbfFrame>?[] frames,
        int maxAcbfBytes)
    {
        if (entry.Length > maxAcbfBytes)
        {
            throw new ArchiveLimitExceededException("The book's ACBF document is larger than the limit.");
        }
        var original = ReadSmall(entry, maxAcbfBytes);
        AcbfDocument? parsed;
        using (var stream = new MemoryStream(original, writable: false))
        {
            parsed = AcbfParser.Parse(stream, maxAcbfBytes);
        }
        if (parsed is null)
        {
            throw new ArchiveException("The book's ACBF document cannot be read.");
        }

        var resolve = AcbfPages.Resolver(entry.FullName, pages.Select(page => page.EntryName).ToList());
        var listed = new bool[pages.Count];
        foreach (var page in parsed.Pages)
        {
            if (resolve(page.ImageHref) is { } index)
            {
                listed[index] = true;
            }
        }
        var folder = entry.FullName.Replace('\\', '/');
        folder = folder.Contains('/', StringComparison.Ordinal) ? folder[..(folder.LastIndexOf('/') + 1)] : "";
        var added = new List<AcbfPage>();
        var written = new HashSet<int>();
        for (var i = 0; i < pages.Count; i++)
        {
            if (!listed[i])
            {
                // every page it does not list, in book order, so the order a reader makes of the document stays the book's
                added.Add(new AcbfPage(Href(pages[i].EntryName, folder), frames[i] ?? []));
                if (frames[i] is not null)
                {
                    written.Add(i);
                }
            }
        }
        if (!listed.Contains(true))
        {
            // a document that matches no page (embedded or external images only) is not the book's page list: leave it alone
            throw new ArchiveException("The book's ACBF document does not describe the pages of the archive.");
        }
        using var source = new MemoryStream(original, writable: false);
        var document = AcbfRewriter.ReplaceFrames(source, href =>
        {
            if (resolve(href) is { } index && frames[index] is { } pageFrames)
            {
                written.Add(index);
                return pageFrames;
            }
            return null;
        }, added, maxAcbfBytes * 2) ?? throw new ArchiveException("The book's ACBF document cannot be rewritten.");
        return (document, written.Count);
    }

    /// <summary>The href of a page entry, relative to the document's folder when it lies in it, else from the archive root; escaped</summary>
    internal static string Href(string entryName, string documentFolder)
    {
        var name = entryName.Replace('\\', '/').TrimStart('/');
        if (documentFolder.Length > 0 && name.StartsWith(documentFolder, StringComparison.OrdinalIgnoreCase))
        {
            name = name[documentFolder.Length..];
        }
        return string.Join('/', name.Split('/').Select(Uri.EscapeDataString));
    }

    private static int Depth(string name) => name.AsSpan().Count('/') + name.AsSpan().Count('\\');
}
