using System.Buffers;
using System.Xml;
using StripWolf.Server.Application.ComicFiles;
using StripWolf.Server.Files.Formats;
using StripWolf.Server.Domain.Metadata;
using StripWolf.Formats.Containers;
using StripWolf.Formats.Metadata;

namespace StripWolf.Server.Files.Archives;

/// <summary>
/// A standalone ACBF document (.acbf) seen as an archive: its embedded files (<c>data/binary</c>, base64) are the entries, named by
/// their <c>id</c>. Opening reads the whole document once (metadata, pages and every binary's decoded size); the document itself is
/// in <see cref="Document"/>. XML has no index, so an entry is found by reading the document from the start: like a solid archive
/// (<see cref="IsSolid"/>), <see cref="ReadEntries"/> visits many entries in one pass and the server converts the book to CBZ.
/// Ids are untrusted text: identifiers only, never paths. Not thread-safe (see <see cref="IComicArchive"/>); holds no file open
/// between calls.
/// </summary>
internal sealed class AcbfBookArchive : IComicArchive
{
    private readonly string _path;
    private readonly ArchiveLimits _limits;
    private readonly List<ComicArchiveEntry> _entries = [];

    /// <summary>The binary ordinal (position among all <c>data/binary</c> elements) of each entry.</summary>
    private readonly List<int> _ordinals = [];
    private readonly Dictionary<int, ComicArchiveEntry> _byOrdinal = [];
    private readonly Dictionary<string, ComicArchiveEntry> _byName = new(StringComparer.Ordinal);

    /// <exception cref="ArchiveException">The document is not ACBF, not well-formed or exceeds a limit.</exception>
    public AcbfBookArchive(string path, ArchiveLimits limits)
    {
        _path = path;
        _limits = limits;
        var scratch = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            var ordinal = 0;
            using var reader = CreateReader();
            Document = AcbfParser.Read(reader, binary =>
            {
                var current = ordinal++;
                if (current >= limits.MaxEntries)
                {
                    throw new ArchiveLimitExceededException($"The document has more than {limits.MaxEntries} embedded files.");
                }
                var id = Attribute(binary, "id");
                long size = 0;
                if (!binary.IsEmptyElement)
                {
                    int read;
                    while ((read = binary.ReadElementContentAsBase64(scratch, 0, scratch.Length)) > 0)
                    {
                        size += read;
                    }
                }
                else
                {
                    binary.Read();
                }
                if (id is null || id.Length > limits.MaxEntryNameLength)
                {
                    return;
                }
                var entry = new ComicArchiveEntry(_entries.Count, id, size);
                _entries.Add(entry);
                _ordinals.Add(current);
                _byOrdinal[current] = entry;
                _byName.TryAdd(id, entry);
            });
        }
        catch (Exception exception) when (exception is XmlException or InvalidDataException or FormatException or InvalidOperationException)
        {
            throw new ArchiveException("The ACBF document cannot be read: " + exception.Message, exception);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(scratch);
        }
    }

    /// <summary>The document's metadata and pages (embedded files not included).</summary>
    public AcbfDocument Document { get; }

    public ComicContainer Container => ComicContainer.Acbf;

    public bool IsSolid => true;

    public IReadOnlyList<ComicArchiveEntry> Entries => _entries;

    public ComicArchiveEntry? FindEntry(string name) => _byName.GetValueOrDefault(name);

    public Stream OpenEntry(ComicArchiveEntry entry)
    {
        var ordinal = OrdinalOf(entry);
        if (entry.Size > _limits.MaxEntrySize)
        {
            throw new ArchiveLimitExceededException($"The entry declares {entry.Size} bytes, more than the limit of {_limits.MaxEntrySize}.");
        }
        var reader = CreateReader();
        try
        {
            var found = false;
            Walk(reader, (current, binary) =>
            {
                found = current == ordinal;
                if (!found)
                {
                    binary.Skip();
                }
                return !found;
            });
            if (!found)
            {
                throw new ArchiveException("The embedded file is gone from the document.");
            }
            return new LimitedReadStream(new Base64ElementStream(reader), _limits.MaxEntrySize, entry.Size);
        }
        catch (Exception exception) when (exception is XmlException or FormatException)
        {
            reader.Dispose();
            throw new ArchiveException("The ACBF document cannot be read: " + exception.Message, exception);
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    public void ReadEntriesUntil(Func<ComicArchiveEntry, bool> predicate, Func<ComicArchiveEntry, Stream, bool> visitor, CancellationToken cancellationToken = default)
    {
        try
        {
            using var reader = CreateReader();
            Walk(reader, (ordinal, binary) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!_byOrdinal.TryGetValue(ordinal, out var entry) || !predicate(entry))
                {
                    binary.Skip();
                    return true;
                }
                if (entry.Size > _limits.MaxEntrySize)
                {
                    throw new ArchiveLimitExceededException($"The entry declares {entry.Size} bytes, more than the limit of {_limits.MaxEntrySize}.");
                }
                var content = new Base64ElementStream(binary, ownsReader: false);
                bool goOn;
                using (var limited = new LimitedReadStream(content, _limits.MaxEntrySize, entry.Size))
                {
                    goOn = visitor(entry, limited);
                }
                content.Drain();
                return goOn;
            });
        }
        catch (Exception exception) when (exception is XmlException or FormatException)
        {
            throw new ArchiveException("The ACBF document cannot be read: " + exception.Message, exception);
        }
    }

    public void Dispose()
    {
    }

    /// <summary>
    /// A copy of the document for a CBZ made from it (docs/acbf.md): everything but <c>data</c> (the embedded files), each image href
    /// <c>#id</c> of an embedded page replaced by that page's name in the CBZ, so ACBF readers (the StripWolf app's guided reading)
    /// find the frames of every page. Null when the copy would exceed <paramref name="maxBytes"/> or the document cannot be read.
    /// </summary>
    /// <param name="pageNames">Entry name (binary id) to name in the CBZ, for the pages.</param>
    public byte[]? WritePageDocument(IReadOnlyDictionary<string, string> pageNames, int maxBytes)
    {
        using var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan);
        return AcbfRewriter.Rewrite(file, href => AcbfPages.EmbeddedId(href) is { } id ? pageNames.GetValueOrDefault(id) : null, dropData: true, maxBytes);
    }

    private int OrdinalOf(ComicArchiveEntry entry)
    {
        if ((uint)entry.Index >= (uint)_entries.Count || _entries[entry.Index] != entry)
        {
            throw new ArgumentException("The entry does not belong to this archive.", nameof(entry));
        }
        return _ordinals[entry.Index];
    }

    private XmlReader CreateReader()
    {
        var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan);
        try
        {
            // keeps whitespace inside base64 text harmless and comments out of the copy
            return XmlReader.Create(file, AcbfParser.CreateSettings());
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Visits every <c>binary</c> of every <c>data</c> element of the root in document order with its ordinal, the reader on its start
    /// tag. The callback consumes the element and returns true to go on, or returns false (without consuming it) to stop there.
    /// </summary>
    private static void Walk(XmlReader reader, Func<int, XmlReader, bool> binary)
    {
        reader.MoveToContent();
        if (reader.IsEmptyElement)
        {
            return;
        }
        var ordinal = 0;
        reader.Read();
        while (!reader.EOF)
        {
            if (reader.NodeType != XmlNodeType.Element || reader.Depth != 1)
            {
                reader.Read();
                continue;
            }
            if (reader.LocalName != "data" || reader.IsEmptyElement)
            {
                reader.Skip();
                continue;
            }
            reader.Read();
            while (!reader.EOF && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == 1))
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "binary")
                {
                    if (!binary(ordinal++, reader))
                    {
                        return;
                    }
                }
                else if (reader.NodeType == XmlNodeType.Element)
                {
                    reader.Skip();
                }
                else
                {
                    reader.Read();
                }
            }
            reader.Read();
        }
    }

    private static string? Attribute(XmlReader reader, string localName)
    {
        if (reader.MoveToFirstAttribute())
        {
            do
            {
                if (reader.LocalName == localName)
                {
                    var value = reader.Value.Trim();
                    reader.MoveToElement();
                    return value.Length == 0 ? null : value;
                }
            }
            while (reader.MoveToNextAttribute());
            reader.MoveToElement();
        }
        return null;
    }

    /// <summary>The decoded content of the base64 element the reader is on, read forward only; disposes the reader when it owns it.</summary>
    private sealed class Base64ElementStream(XmlReader reader, bool ownsReader = true) : Stream
    {
        private bool _done;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_done || count == 0)
            {
                return 0;
            }
            if (reader.NodeType == XmlNodeType.Element && reader.IsEmptyElement)
            {
                reader.Read();
                _done = true;
                return 0;
            }
            var read = reader.ReadElementContentAsBase64(buffer, offset, count);
            _done = read == 0;
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            var rented = ArrayPool<byte>.Shared.Rent(buffer.Length);
            try
            {
                var read = Read(rented, 0, buffer.Length);
                rented.AsSpan(0, read).CopyTo(buffer);
                return read;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }

        /// <summary>Reads to the end of the element, so the reader is past it.</summary>
        public void Drain()
        {
            var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                while (Read(buffer, 0, buffer.Length) > 0)
                {
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && ownsReader)
            {
                reader.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
