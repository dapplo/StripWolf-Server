using System.Buffers;
using System.IO.Compression;

namespace StripWolf.Server.Files.Archives;

/// <summary>
/// Repacks a comic archive (meant for solid RAR and 7-Zip) into a CBZ with <b>one sequential pass</b> over the source
/// (<see cref="IComicArchive.ReadEntries"/>, never random access): the pages are stored (not deflated: images are compressed already)
/// byte for byte under the caller's names in the given order, followed by ComicInfo.xml (the source's shallowest one, unchanged) and
/// the other small metadata files (<c>.xml .txt .nfo .json .acbf</c>, final path component only, sanitized). Pages that come before
/// their turn in the source's physical order are spilled to temporary files and written when their turn comes, so the CBZ's entries
/// are in page order while memory stays bounded (one copy buffer plus the small metadata files). An ACBF document keeps its frames:
/// its image hrefs are changed to the pages' new names (<see cref="AcbfRewriter"/>), and a standalone .acbf gets a copy of itself
/// without the embedded images as <c>book.acbf</c> (docs/acbf.md). With <see cref="RepackOptions.WritePage"/> the page images are
/// written by the caller instead of copied (a smaller copy of an oversized book).
/// <para>
/// Source entry names are untrusted: they are only looked up, never used as paths; metadata names are reduced to one sanitized
/// component and junk (<c>__MACOSX</c>, dot files) is skipped. Every entry is bounded by <see cref="ArchiveLimits.MaxEntrySize"/>
/// (the stream throws past it) and all of them together by <see cref="RepackOptions.MaxTotalBytes"/>.
/// </para>
/// </summary>
public static class CbzRepacker
{
    /// <summary>The name of the ACBF document a CBZ made from a standalone .acbf gets.</summary>
    public const string StandaloneAcbfName = StripWolf.Archives.CbzPanelWriter.StandaloneAcbfName;

    private static readonly HashSet<string> MetadataExtensions = new(StringComparer.OrdinalIgnoreCase) { ".xml", ".txt", ".nfo", ".json", ".acbf" };

    /// <summary>Repacks <paramref name="archive"/> into <paramref name="output"/> (a new, empty, writable stream).</summary>
    /// <param name="progress">Called with the number of pages written so far.</param>
    /// <exception cref="ArchiveException">A page is missing, the archive is damaged or encrypted, or a limit was exceeded.</exception>
    public static RepackResult Repack(IComicArchive archive, IReadOnlyList<RepackPage> pages, Stream output, RepackOptions options,
        Action<int>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(options);
        if (pages.Count == 0)
        {
            throw new ArchiveException("The book has no pages to repack.");
        }

        // Which page positions each source entry fills (a name may be listed twice when the archive repeats it)
        var positions = new Dictionary<int, List<int>>();
        for (var i = 0; i < pages.Count; i++)
        {
            var entry = archive.FindEntry(pages[i].EntryName) ?? throw new ArchiveException($"Page {i + 1} is missing from the archive.");
            if (entry.Size > options.Limits.MaxEntrySize)
            {
                throw new ArchiveLimitExceededException($"Page {i + 1} declares {entry.Size} bytes, more than the limit of {options.Limits.MaxEntrySize}.");
            }
            if (!positions.TryGetValue(entry.Index, out var list))
            {
                positions[entry.Index] = list = [];
            }
            list.Add(i);
        }
        var metadata = SelectMetadata(archive, positions, options);
        // the pages with the names they get in the CBZ
        var renamed = pages.ToArray();

        var spillFolder = Path.Join(options.SpillDirectory, "repack-" + Guid.NewGuid().ToString("N"));
        var spilled = new Dictionary<int, string>();
        var metadataBytes = new Dictionary<int, byte[]>();
        long total = 0;
        var next = 0;
        var spillCount = 0;
        var buffer = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);

            void WritePage(int position, Stream source)
            {
                if (options.WritePage is { } write)
                {
                    using var image = new PooledBufferStream();
                    Copy(source, image);
                    image.Position = 0;
                    WriteAnew(position, image, write);
                    return;
                }
                using var target = zip.CreateEntry(pages[position].TargetName, CompressionLevel.NoCompression).Open();
                Copy(source, target);
            }

            void WriteAnew(int position, Stream image, Func<RepackPage, Stream, Stream, string> write)
            {
                // its name is known only once it is written
                using var written = new PooledBufferStream();
                var name = write(pages[position], image, written);
                renamed[position] = pages[position] with { TargetName = name };
                written.Position = 0;
                using var target = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
                written.CopyTo(target);
            }

            void Copy(Stream source, Stream target)
            {
                int read;
                while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += read;
                    if (total > options.MaxTotalBytes)
                    {
                        throw new ArchiveLimitExceededException($"The archive unpacks to more than {options.MaxTotalBytes} bytes.");
                    }
                    target.Write(buffer, 0, read);
                }
            }

            void Drain()
            {
                while (next < pages.Count && spilled.TryGetValue(next, out var file))
                {
                    using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan))
                    {
                        // already counted against the total when it was spilled
                        if (options.WritePage is { } write)
                        {
                            WriteAnew(next, stream, write);
                        }
                        else
                        {
                            using var target = zip.CreateEntry(pages[next].TargetName, CompressionLevel.NoCompression).Open();
                            stream.CopyTo(target, buffer.Length);
                        }
                    }
                    spilled.Remove(next);
                    if (!spilled.ContainsValue(file))
                    {
                        File.Delete(file);
                    }
                    next++;
                    progress?.Invoke(next);
                }
            }

            archive.ReadEntries(entry => positions.ContainsKey(entry.Index) || metadata.ContainsKey(entry.Index), (entry, stream) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (metadata.TryGetValue(entry.Index, out var metadataName))
                {
                    var isAcbf = AcbfParser.IsAcbfFileName(metadataName);
                    if (ReadSmall(stream, isAcbf ? options.MaxAcbfBytes : options.MaxMetadataFileBytes) is { } bytes)
                    {
                        total += bytes.Length;
                        metadataBytes[entry.Index] = bytes;
                    }
                    return;
                }

                var wanted = positions[entry.Index];
                if (wanted.Count == 1 && wanted[0] == next)
                {
                    WritePage(next, stream);
                    next++;
                    progress?.Invoke(next);
                }
                else
                {
                    // Not its turn yet (or needed more than once): park it in a temporary file
                    Directory.CreateDirectory(spillFolder);
                    var file = Path.Join(spillFolder, entry.Index.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    using (var target = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1))
                    {
                        Copy(stream, target);
                    }
                    foreach (var position in wanted)
                    {
                        spilled[position] = file;
                    }
                    spillCount += wanted.Count;
                }
                Drain();
            }, cancellationToken);

            Drain();
            if (next < pages.Count)
            {
                throw new ArchiveException($"Page {next + 1} could not be read from the archive.");
            }

            var kept = new List<string>();
            var comicInfoFromSource = metadata.Any(pair => pair.Value == ComicInfoParser.FileName && metadataBytes.ContainsKey(pair.Key));
            if (!comicInfoFromSource && options.FallbackComicInfo is { } fallback)
            {
                WriteSmall(zip, ComicInfoParser.FileName, fallback);
                kept.Add(ComicInfoParser.FileName);
            }
            foreach (var (index, name) in metadata)
            {
                if (metadataBytes.TryGetValue(index, out var bytes))
                {
                    // after the pages: their names are final now
                    WriteSmall(zip, name, AcbfParser.IsAcbfFileName(name) ? RenamePages(bytes, archive.Entries.First(entry => entry.Index == index).Name, renamed, options) : bytes);
                    kept.Add(name);
                }
            }
            if (archive is AcbfBookArchive acbf)
            {
                var names = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var page in renamed)
                {
                    names.TryAdd(page.EntryName, page.TargetName);
                }
                if (acbf.WritePageDocument(names, (int)Math.Min(options.MaxAcbfBytes, int.MaxValue)) is { } document)
                {
                    WriteSmall(zip, StandaloneAcbfName, document);
                    kept.Add(StandaloneAcbfName);
                }
            }
            return new RepackResult(pages.Count, kept, total, spillCount, comicInfoFromSource);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            try
            {
                if (Directory.Exists(spillFolder))
                {
                    Directory.Delete(spillFolder, recursive: true);
                }
            }
            catch (IOException)
            {
                // a leftover in the temp folder is swept with it
            }
        }
    }

    /// <summary>
    /// The metadata files to keep, by source entry index, in CBZ order: the shallowest ComicInfo.xml (as <c>ComicInfo.xml</c>), then
    /// other small text metadata files under their sanitized final name component; never a page, junk or a name taken twice
    /// </summary>
    private static Dictionary<int, string> SelectMetadata(IComicArchive archive, Dictionary<int, List<int>> pages, RepackOptions options)
    {
        ComicArchiveEntry? comicInfo = null;
        var others = new List<ComicArchiveEntry>();
        foreach (var entry in archive.Entries)
        {
            var limit = AcbfParser.IsAcbfFileName(entry.Name) ? options.MaxAcbfBytes : options.MaxMetadataFileBytes;
            if (pages.ContainsKey(entry.Index) || BookAnalyzer.IsJunkEntry(entry.Name) || entry.Size > limit)
            {
                continue;
            }
            if (ComicInfoParser.IsComicInfoFileName(entry.Name))
            {
                if (comicInfo is null || Depth(entry.Name) < Depth(comicInfo.Name))
                {
                    comicInfo = entry;
                }
            }
            else if (MetadataExtensions.Contains(Path.GetExtension(entry.Name)))
            {
                others.Add(entry);
            }
        }

        // ordered: Dictionary keeps insertion order while nothing is removed
        var selected = new Dictionary<int, string>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ComicInfoParser.FileName };
        if (comicInfo is not null)
        {
            selected[comicInfo.Index] = ComicInfoParser.FileName;
        }
        foreach (var entry in others)
        {
            if (selected.Count >= options.MaxMetadataFiles)
            {
                break;
            }
            var name = FileNameSanitizer.Sanitize(entry.Name.Replace('\\', '/'), "");
            if (name.Length > 0 && MetadataExtensions.Contains(Path.GetExtension(name)) && names.Add(name))
            {
                selected[entry.Index] = name;
            }
        }
        return selected;
    }

    /// <summary>
    /// An ACBF document of the source with its image hrefs changed to the pages' names in the CBZ (it lands in the CBZ's root, like the
    /// pages); unchanged when it cannot be read.
    /// </summary>
    private static byte[] RenamePages(byte[] document, string entryName, IReadOnlyList<RepackPage> pages, RepackOptions options)
    {
        var resolve = AcbfPages.Resolver(entryName, pages.Select(page => page.EntryName).ToList());
        using var source = new MemoryStream(document, writable: false);
        return AcbfRewriter.Rewrite(source, href => resolve(href) is { } index ? pages[index].TargetName : null, dropData: false,
            (int)Math.Min(options.MaxAcbfBytes * 2, int.MaxValue)) ?? document;
    }

    /// <summary>Reads a small entry whole; null when it turns out larger than <paramref name="max"/> (a lying header)</summary>
    private static byte[]? ReadSmall(Stream stream, long max)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            if (buffer.Length + read > max)
            {
                return null;
            }
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    private static void WriteSmall(ZipArchive zip, string name, byte[] bytes)
    {
        using var target = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        target.Write(bytes);
    }

    private static int Depth(string name) => name.AsSpan().Count('/') + name.AsSpan().Count('\\');
}
