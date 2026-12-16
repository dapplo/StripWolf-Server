using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using StripWolf.Formats.Archives;
using StripWolf.Formats.Containers;

namespace StripWolf.Archives;

/// <summary>ZIP (CBZ) archives through <see cref="ZipArchive"/>. Not thread-safe (see <see cref="IComicArchive"/>).</summary>
internal sealed class ZipComicArchive : IComicArchive
{
    private readonly Stream _file;
    private readonly bool _leaveOpen;
    private readonly ZipArchive _zip;
    private readonly ArchiveLimits _limits;
    private readonly List<ZipArchiveEntry> _zipEntries = [];
    private readonly List<ComicArchiveEntry> _entries = [];
    private readonly Dictionary<string, ComicArchiveEntry> _byName = new(StringComparer.Ordinal);

    /// <param name="file">A readable, seekable stream that starts with the archive.</param>
    /// <param name="leaveOpen">Whether disposing the archive leaves <paramref name="file"/> open.</param>
    public ZipComicArchive(Stream file, bool leaveOpen, ComicContainer container, ArchiveLimits limits)
    {
        Container = container;
        _limits = limits;
        _file = file;
        _leaveOpen = leaveOpen;
        try
        {
            // ZipArchive reads the whole central directory up front: check the declared entry count before letting it
            var declared = ReadDeclaredEntryCount(_file);
            if (declared > limits.MaxEntries)
            {
                throw new ArchiveLimitExceededException($"The archive declares {declared} entries, more than the limit of {limits.MaxEntries}.");
            }

            _file.Position = 0;
            _zip = new ZipArchive(_file, ZipArchiveMode.Read, leaveOpen: true);
            var count = 0;
            foreach (var zipEntry in _zip.Entries)
            {
                if (++count > limits.MaxEntries)
                {
                    throw new ArchiveLimitExceededException($"The archive has more than {limits.MaxEntries} entries.");
                }

                if (zipEntry.IsEncrypted)
                {
                    throw new ArchiveEncryptedException("The archive contains encrypted entries.");
                }

                var name = zipEntry.FullName;
                if (name.Length == 0 || name.Length > limits.MaxEntryNameLength || name.EndsWith('/') || name.EndsWith('\\'))
                {
                    continue;
                }

                var entry = new ComicArchiveEntry(_entries.Count, name, zipEntry.Length, zipEntry.Length > 0 ? zipEntry.Crc32 : null);
                _entries.Add(entry);
                _zipEntries.Add(zipEntry);
                _byName.TryAdd(name, entry);
            }
        }
        catch
        {
            _zip?.Dispose();
            if (!leaveOpen)
            {
                _file.Dispose();
            }
            throw;
        }
    }

    public ComicContainer Container { get; }

    public bool IsSolid => false;

    public IReadOnlyList<ComicArchiveEntry> Entries => _entries;

    public ComicArchiveEntry? FindEntry(string name) => _byName.GetValueOrDefault(name);

    public Stream OpenEntry(ComicArchiveEntry entry)
    {
        var zipEntry = GetZipEntry(entry);
        if (entry.Size > _limits.MaxEntrySize)
        {
            throw new ArchiveLimitExceededException($"The entry declares {entry.Size} bytes, more than the limit of {_limits.MaxEntrySize}.");
        }

        if (zipEntry.IsEncrypted)
        {
            throw new ArchiveEncryptedException("The archive entry is encrypted.");
        }

        return new LimitedReadStream(zipEntry.Open(), _limits.MaxEntrySize, entry.Size);
    }

    public void ReadEntriesUntil(Func<ComicArchiveEntry, bool> predicate, Func<ComicArchiveEntry, Stream, bool> visitor, CancellationToken cancellationToken = default)
    {
        foreach (var entry in _entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!predicate(entry))
            {
                continue;
            }

            Stream stream;
            try
            {
                stream = OpenEntry(entry);
            }
            catch (InvalidDataException exception)
            {
                // an entry that cannot be decompressed (an unsupported compression method, a damaged local header) costs that entry,
                // not the visit: the visitor's first read throws (FailedEntryStream)
                stream = new FailedEntryStream(exception);
            }
            using (stream)
            {
                if (!visitor(entry, stream))
                {
                    return;
                }
            }
        }
    }

    public void Dispose()
    {
        _zip.Dispose();
        if (!_leaveOpen)
        {
            _file.Dispose();
        }
    }

    private ZipArchiveEntry GetZipEntry(ComicArchiveEntry entry)
    {
        if ((uint)entry.Index >= (uint)_entries.Count || _entries[entry.Index] != entry)
        {
            throw new ArgumentException("The entry does not belong to this archive.", nameof(entry));
        }

        return _zipEntries[entry.Index];
    }

    /// <summary>
    /// Reads the total entry count from the end of central directory record (or its ZIP64 variant).
    /// Returns -1 when no record is found (ZipArchive then reports the damage).
    /// </summary>
    internal static long ReadDeclaredEntryCount(Stream file)
    {
        const int eocdSize = 22;
        const int zip64LocatorSize = 20;
        var length = file.Length;
        if (length < eocdSize)
        {
            return -1;
        }

        var tailLength = (int)Math.Min(length, eocdSize + ushort.MaxValue + zip64LocatorSize);
        // pooled: 64 KiB per opened archive (every analysis, cover and page reader) adds up during a scan
        var rented = ArrayPool<byte>.Shared.Rent(tailLength);
        try
        {
            var tail = rented.AsSpan(0, tailLength);
            file.Position = length - tailLength;
            file.ReadExactly(tail);
            return FindEntryCount(file, length, tail);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static long FindEntryCount(Stream file, long length, ReadOnlySpan<byte> tail)
    {
        const int eocdSize = 22;
        const int zip64LocatorSize = 20;
        var tailLength = tail.Length;

        for (var position = tailLength - eocdSize; position >= 0; position--)
        {
            if (tail[position] != 0x50 || BinaryPrimitives.ReadUInt32LittleEndian(tail[position..]) != 0x06054B50)
            {
                continue;
            }

            long total = BinaryPrimitives.ReadUInt16LittleEndian(tail[(position + 10)..]);
            if (total != ushort.MaxValue)
            {
                return total;
            }

            // ZIP64: the locator right before the record points to the ZIP64 end of central directory record
            var locator = position - zip64LocatorSize;
            if (locator < 0 || BinaryPrimitives.ReadUInt32LittleEndian(tail[locator..]) != 0x07064B50)
            {
                return total;
            }

            var recordOffset = BinaryPrimitives.ReadUInt64LittleEndian(tail[(locator + 8)..]);
            if (recordOffset > (ulong)(length - 56))
            {
                return long.MaxValue;
            }

            Span<byte> record = stackalloc byte[56];
            file.Position = (long)recordOffset;
            file.ReadExactly(record);
            if (BinaryPrimitives.ReadUInt32LittleEndian(record) != 0x06064B50)
            {
                return long.MaxValue;
            }

            var total64 = BinaryPrimitives.ReadUInt64LittleEndian(record[32..]);
            return total64 > long.MaxValue ? long.MaxValue : (long)total64;
        }

        return -1;
    }
}
