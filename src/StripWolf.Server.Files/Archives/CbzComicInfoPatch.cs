using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace StripWolf.Server.Files.Archives;

/// <summary>
/// Sends a CBZ with another ComicInfo.xml without copying or changing the file (docs/comicinfo.md, "ComicInfo.xml in downloads").
/// Only the ZIP's central directory is read: the result is the file's bytes up to its central directory, with the old ComicInfo.xml
/// entry (local header, data and data descriptor) cut out, then the new ComicInfo.xml as a stored entry, a new central directory
/// (the old records byte for byte with their offsets moved, and one for the new entry) and the end record with the old comment.
/// Every other entry is copied as stored in the file, compressed or not, so the work is a few small reads however large the book;
/// the result's length is known before the first byte is sent, so ranges work.
/// The file is untrusted: a ZIP this cannot patch safely (ZIP64, split archives, prepended data, records that point outside the entry
/// area or share bytes, an encrypted, oddly compressed or too large ComicInfo.xml) gives null, and the caller sends the file as it is.
/// </summary>
public sealed class CbzComicInfoPatch : ICbzComicInfoPatch
{
    private const uint LocalHeaderSignature = 0x04034b50;
    private const uint CentralHeaderSignature = 0x02014b50;
    private const uint EndSignature = 0x06054b50;
    private const uint Zip64LocatorSignature = 0x07064b50;
    private const int LocalHeaderSize = 30;
    private const int CentralHeaderSize = 46;
    private const int EndSize = 22;
    private const ushort Utf8Flag = 1 << 11;
    private const ushort Version20 = 20;

    /// <summary>Largest central directory read (64 MiB: 20,000 entries with long names fit many times)</summary>
    private const int MaxCentralDirectorySize = 64 * 1024 * 1024;

    /// <summary>Files from this size on are left alone: with the new entry the offsets could pass what a ZIP without ZIP64 can hold</summary>
    private const long MaxFileSize = uint.MaxValue - (64L * 1024 * 1024);

    private readonly string _path;
    private readonly long _length;
    private readonly byte[] _centralDirectory;
    private readonly List<Record> _records;
    private readonly long _centralDirectoryOffset;
    private readonly byte[] _comment;
    private readonly Record? _comicInfoRecord;
    private readonly long _comicInfoEnd;
    private readonly DateTime _lastWriteUtc;

    private CbzComicInfoPatch(string path, long length, byte[] centralDirectory, List<Record> records, long centralDirectoryOffset, byte[] comment,
        Record? comicInfoRecord, long comicInfoEnd, byte[]? comicInfo, DateTime lastWriteUtc)
    {
        _path = path;
        _length = length;
        _centralDirectory = centralDirectory;
        _records = records;
        _centralDirectoryOffset = centralDirectoryOffset;
        _comment = comment;
        _comicInfoRecord = comicInfoRecord;
        _comicInfoEnd = comicInfoEnd;
        _lastWriteUtc = lastWriteUtc;
        ComicInfo = comicInfo;
    }

    /// <inheritdoc/>
    public byte[]? ComicInfo { get; }

    /// <summary>One record of the central directory: where it is in <see cref="_centralDirectory"/> and what the patch needs of it</summary>
    private sealed record Record(int Start, int Length, string Name, ushort Flags, ushort Method, ushort Time, ushort Date, uint CompressedSize,
        uint Size, long Offset, int NameStart, int NameLength);

    /// <summary>The layout of the CBZ at <paramref name="path"/>, null when it cannot be patched (see the class)</summary>
    public static CbzComicInfoPatch? Prepare(string path, ArchiveLimits? limits = null)
    {
        limits ??= ArchiveLimits.Default;
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var length = RandomAccess.GetLength(handle);
            if (length < EndSize || length > MaxFileSize)
            {
                return null;
            }

            // the end record: the last signature whose comment reaches exactly to the end of the file
            var tailLength = (int)Math.Min(length, EndSize + ushort.MaxValue);
            var tail = new byte[tailLength];
            ReadExactly(handle, tail, length - tailLength);
            var end = -1;
            for (var i = tailLength - EndSize; i >= 0; i--)
            {
                if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i)) == EndSignature &&
                    i + EndSize + BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20)) == tailLength)
                {
                    end = i;
                    break;
                }
            }
            if (end < 0)
            {
                return null;
            }
            var endRecord = tail.AsSpan(end, EndSize);
            var disk = BinaryPrimitives.ReadUInt16LittleEndian(endRecord[4..]);
            var directoryDisk = BinaryPrimitives.ReadUInt16LittleEndian(endRecord[6..]);
            var entriesOnDisk = BinaryPrimitives.ReadUInt16LittleEndian(endRecord[8..]);
            var entries = BinaryPrimitives.ReadUInt16LittleEndian(endRecord[10..]);
            var directorySize = BinaryPrimitives.ReadUInt32LittleEndian(endRecord[12..]);
            var directoryOffset = BinaryPrimitives.ReadUInt32LittleEndian(endRecord[16..]);
            var endPosition = length - tailLength + end;
            if (disk != 0 || directoryDisk != 0 || entriesOnDisk != entries || entries == ushort.MaxValue || entries > limits.MaxEntries ||
                directorySize == uint.MaxValue || directoryOffset == uint.MaxValue || directorySize > MaxCentralDirectorySize ||
                directoryOffset + (long)directorySize != endPosition)
            {
                return null;
            }
            if (endPosition >= 20)
            {
                var locator = new byte[4];
                ReadExactly(handle, locator, endPosition - 20);
                if (BinaryPrimitives.ReadUInt32LittleEndian(locator) == Zip64LocatorSignature)
                {
                    return null;
                }
            }
            var comment = tail.AsSpan(end + EndSize).ToArray();

            var directory = new byte[directorySize];
            ReadExactly(handle, directory, directoryOffset);
            var records = ReadRecords(directory, entries);
            if (records is null)
            {
                return null;
            }

            // the entries' bytes must lie one after the other below the central directory, none sharing bytes with another
            var starts = records.Select(record => record.Offset).Order().ToList();
            for (var i = 0; i < starts.Count; i++)
            {
                if (starts[i] >= directoryOffset || (i > 0 && starts[i] == starts[i - 1]))
                {
                    return null;
                }
            }
            long NextStart(long offset)
            {
                var index = starts.BinarySearch(offset);
                return index + 1 < starts.Count ? starts[index + 1] : directoryOffset;
            }

            // the ComicInfo.xml the analysis reads: the shallowest that is no junk
            var comicInfoRecord = records
                .Where(record => record.Name.Length > 0 && !record.Name.EndsWith('/') && ComicInfoParser.IsComicInfoFileName(record.Name) &&
                    !PageEntries.IsJunk(record.Name))
                .OrderBy(record => record.Name.Count(c => c is '/' or '\\'))
                .FirstOrDefault();
            byte[]? comicInfo = null;
            long comicInfoEnd = 0;
            if (comicInfoRecord is not null)
            {
                comicInfoEnd = NextStart(comicInfoRecord.Offset);
                comicInfo = ReadEntry(handle, comicInfoRecord, comicInfoEnd);
                if (comicInfo is null)
                {
                    return null;
                }
            }
            return new CbzComicInfoPatch(path, length, directory, records, directoryOffset, comment, comicInfoRecord, comicInfoEnd, comicInfo,
                File.GetLastWriteTimeUtc(path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <inheritdoc/>
    public Stream Open(byte[] comicInfo)
    {
        ArgumentNullException.ThrowIfNull(comicInfo);
        if (comicInfo.Length > ComicInfoLimits.DefaultMaxBytes)
        {
            throw new ArgumentException("The ComicInfo.xml is too large.", nameof(comicInfo));
        }
        var removedStart = _comicInfoRecord?.Offset ?? _centralDirectoryOffset;
        var removed = _comicInfoRecord is null ? 0 : _comicInfoEnd - removedStart;
        var newEntryOffset = _centralDirectoryOffset - removed;

        byte[] name;
        ushort flags;
        ushort time;
        ushort date;
        if (_comicInfoRecord is { } old)
        {
            name = _centralDirectory.AsSpan(old.NameStart, old.NameLength).ToArray();
            flags = (ushort)(old.Flags & Utf8Flag);
            (time, date) = (old.Time, old.Date);
        }
        else
        {
            name = Encoding.ASCII.GetBytes(ComicInfoParser.FileName);
            flags = 0;
            (time, date) = DosTime(_lastWriteUtc);
        }
        var crc = Crc32.HashToUInt32(comicInfo);

        using var tail = new MemoryStream();
        Span<byte> header = stackalloc byte[CentralHeaderSize];

        // the new entry
        header.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(header, LocalHeaderSignature);
        BinaryPrimitives.WriteUInt16LittleEndian(header[4..], Version20);
        BinaryPrimitives.WriteUInt16LittleEndian(header[6..], flags);
        BinaryPrimitives.WriteUInt16LittleEndian(header[8..], 0);
        BinaryPrimitives.WriteUInt16LittleEndian(header[10..], time);
        BinaryPrimitives.WriteUInt16LittleEndian(header[12..], date);
        BinaryPrimitives.WriteUInt32LittleEndian(header[14..], crc);
        BinaryPrimitives.WriteUInt32LittleEndian(header[18..], (uint)comicInfo.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(header[22..], (uint)comicInfo.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(header[26..], (ushort)name.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(header[28..], 0);
        tail.Write(header[..LocalHeaderSize]);
        tail.Write(name);
        tail.Write(comicInfo);

        // the central directory: the old records in their order with moved offsets, then the new entry's
        var directoryStart = newEntryOffset + tail.Length;
        var count = 0;
        foreach (var record in _records)
        {
            if (record == _comicInfoRecord)
            {
                continue;
            }
            var copy = _centralDirectory.AsSpan(record.Start, record.Length).ToArray();
            if (record.Offset > removedStart)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(42), (uint)(record.Offset - removed));
            }
            tail.Write(copy);
            count++;
        }
        header.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(header, CentralHeaderSignature);
        BinaryPrimitives.WriteUInt16LittleEndian(header[4..], Version20);
        BinaryPrimitives.WriteUInt16LittleEndian(header[6..], Version20);
        BinaryPrimitives.WriteUInt16LittleEndian(header[8..], flags);
        BinaryPrimitives.WriteUInt16LittleEndian(header[10..], 0);
        BinaryPrimitives.WriteUInt16LittleEndian(header[12..], time);
        BinaryPrimitives.WriteUInt16LittleEndian(header[14..], date);
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..], crc);
        BinaryPrimitives.WriteUInt32LittleEndian(header[20..], (uint)comicInfo.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(header[24..], (uint)comicInfo.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(header[28..], (ushort)name.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(header[42..], (uint)newEntryOffset);
        tail.Write(header);
        tail.Write(name);
        count++;
        var directorySize = newEntryOffset + tail.Length - directoryStart;

        Span<byte> endRecord = stackalloc byte[EndSize];
        BinaryPrimitives.WriteUInt32LittleEndian(endRecord, EndSignature);
        BinaryPrimitives.WriteUInt16LittleEndian(endRecord[8..], (ushort)count);
        BinaryPrimitives.WriteUInt16LittleEndian(endRecord[10..], (ushort)count);
        BinaryPrimitives.WriteUInt32LittleEndian(endRecord[12..], (uint)directorySize);
        BinaryPrimitives.WriteUInt32LittleEndian(endRecord[16..], (uint)directoryStart);
        BinaryPrimitives.WriteUInt16LittleEndian(endRecord[20..], (ushort)_comment.Length);
        tail.Write(endRecord);
        tail.Write(_comment);

        var segments = new List<SegmentStream.Segment>();
        if (_comicInfoRecord is null)
        {
            segments.Add(SegmentStream.Segment.FromFile(0, _centralDirectoryOffset));
        }
        else
        {
            segments.Add(SegmentStream.Segment.FromFile(0, removedStart));
            segments.Add(SegmentStream.Segment.FromFile(_comicInfoEnd, _centralDirectoryOffset - _comicInfoEnd));
        }
        segments.Add(SegmentStream.Segment.FromBytes(tail.ToArray()));

        var handle = File.OpenHandle(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (RandomAccess.GetLength(handle) != _length)
        {
            handle.Dispose();
            throw new IOException("The file changed since its layout was read.");
        }
        return new SegmentStream(handle, segments);
    }

    private static List<Record>? ReadRecords(byte[] directory, int entries)
    {
        var records = new List<Record>(entries);
        var position = 0;
        for (var i = 0; i < entries; i++)
        {
            if (position + CentralHeaderSize > directory.Length)
            {
                return null;
            }
            var span = directory.AsSpan(position);
            if (BinaryPrimitives.ReadUInt32LittleEndian(span) != CentralHeaderSignature)
            {
                return null;
            }
            var flags = BinaryPrimitives.ReadUInt16LittleEndian(span[8..]);
            var method = BinaryPrimitives.ReadUInt16LittleEndian(span[10..]);
            var time = BinaryPrimitives.ReadUInt16LittleEndian(span[12..]);
            var date = BinaryPrimitives.ReadUInt16LittleEndian(span[14..]);
            var compressedSize = BinaryPrimitives.ReadUInt32LittleEndian(span[20..]);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(span[24..]);
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(span[28..]);
            var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(span[30..]);
            var commentLength = BinaryPrimitives.ReadUInt16LittleEndian(span[32..]);
            var diskStart = BinaryPrimitives.ReadUInt16LittleEndian(span[34..]);
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(span[42..]);
            var length = CentralHeaderSize + nameLength + extraLength + commentLength;
            if (position + length > directory.Length || diskStart != 0 ||
                compressedSize == uint.MaxValue || size == uint.MaxValue || offset == uint.MaxValue)
            {
                return null;
            }
            var nameBytes = span.Slice(CentralHeaderSize, nameLength);
            // names are only compared: without the UTF-8 flag the bytes are code page 437, which matches Latin-1 for the ASCII names compared
            var name = (flags & Utf8Flag) != 0 ? Encoding.UTF8.GetString(nameBytes) : Encoding.Latin1.GetString(nameBytes);
            records.Add(new Record(position, length, name, flags, method, time, date, compressedSize, size, offset, position + CentralHeaderSize, nameLength));
            position += length;
        }
        return position == directory.Length ? records : null;
    }

    /// <summary>The content of a small entry (stored or deflated, not encrypted), null when it cannot be read within its bounds</summary>
    private static byte[]? ReadEntry(SafeFileHandle handle, Record record, long end)
    {
        if ((record.Flags & 1) != 0 || record.Method is not (0 or 8) || record.Size > ComicInfoLimits.DefaultMaxBytes ||
            record.CompressedSize > ComicInfoLimits.DefaultMaxBytes)
        {
            return null;
        }
        var header = new byte[LocalHeaderSize];
        ReadExactly(handle, header, record.Offset);
        if (BinaryPrimitives.ReadUInt32LittleEndian(header) != LocalHeaderSignature)
        {
            return null;
        }
        var dataStart = record.Offset + LocalHeaderSize + BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(26)) +
            BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(28));
        if (dataStart + record.CompressedSize > end)
        {
            return null;
        }
        var data = new byte[record.CompressedSize];
        ReadExactly(handle, data, dataStart);
        if (record.Method == 0)
        {
            return record.Size == record.CompressedSize ? data : null;
        }
        var content = new byte[record.Size];
        using var inflater = new DeflateStream(new MemoryStream(data), CompressionMode.Decompress);
        inflater.ReadExactly(content);
        // nothing may follow the declared size
        return inflater.ReadByte() < 0 ? content : null;
    }

    private static void ReadExactly(SafeFileHandle handle, Span<byte> buffer, long offset)
    {
        while (!buffer.IsEmpty)
        {
            var read = RandomAccess.Read(handle, buffer, offset);
            if (read <= 0)
            {
                throw new EndOfStreamException();
            }
            buffer = buffer[read..];
            offset += read;
        }
    }

    /// <summary>The MS-DOS time and date of a moment (local time, as ZIP tools write them; 1980 at the earliest)</summary>
    private static (ushort Time, ushort Date) DosTime(DateTime utc)
    {
        var local = utc.ToLocalTime();
        if (local.Year < 1980)
        {
            local = new DateTime(1980, 1, 1);
        }
        else if (local.Year > 2107)
        {
            local = new DateTime(2107, 12, 31, 23, 59, 58);
        }
        var time = (ushort)((local.Hour << 11) | (local.Minute << 5) | (local.Second / 2));
        var date = (ushort)(((local.Year - 1980) << 9) | (local.Month << 5) | local.Day);
        return (time, date);
    }
}
