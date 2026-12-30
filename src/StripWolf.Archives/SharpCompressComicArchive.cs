using ArchiveException = StripWolf.Formats.Archives.ArchiveException;
using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Archives.Tar;
using SharpCompress.Common;
using SharpCompress.Readers;
using StripWolf.Formats.Archives;
using StripWolf.Formats.Containers;

namespace StripWolf.Archives;

/// <summary>
/// RAR (CBR), 7-Zip (CB7) and TAR (CBT) archives through SharpCompress. Solid archives are read sequentially
/// (see <see cref="IComicArchive.IsSolid"/>). SharpCompress exceptions are mapped to <see cref="ArchiveException"/>s
/// (<see cref="ArchiveEncryptedException"/>, <see cref="ArchiveMultiVolumeException"/>). Not thread-safe.
/// </summary>
internal sealed class SharpCompressComicArchive : IComicArchive
{
    private readonly Stream _file;
    private readonly bool _leaveOpen;
    private readonly IArchive _archive;
    private readonly ArchiveLimits _limits;
    private readonly List<IArchiveEntry> _archiveEntries = [];
    private readonly List<ComicArchiveEntry> _entries = [];
    private readonly Dictionary<string, ComicArchiveEntry> _byName = new(StringComparer.Ordinal);

    /// <param name="file">A readable, seekable stream that starts with the archive.</param>
    /// <param name="leaveOpen">Whether disposing the archive leaves <paramref name="file"/> open.</param>
    public SharpCompressComicArchive(Stream file, bool leaveOpen, ComicContainer container, ArchiveLimits limits)
    {
        Container = container;
        _limits = limits;
        _file = file;
        _leaveOpen = leaveOpen;
        try
        {
            _archive = Map(() => Open(_file, container));
            Map(() =>
            {
                if (_archive is IRarArchive rar && rar.IsMultipartVolume())
                {
                    throw new ArchiveMultiVolumeException("Multi-volume RAR archives are not supported.");
                }

                IsSolid = _archive.IsSolid;
                var count = 0;
                using var listing = _archive.Entries.GetEnumerator();
                while (true)
                {
                    IArchiveEntry archiveEntry;
                    try
                    {
                        if (!listing.MoveNext())
                        {
                            break;
                        }
                        archiveEntry = listing.Current;
                    }
                    catch (Exception exception) when (_entries.Count > 0 && IsCutOff(exception))
                    {
                        // A RAR cut off at the end (an interrupted download or copy): SharpCompress lists an entry only once it found the
                        // next header, so every entry listed so far is whole. Keep them; the missing tail costs only what was in it
                        Incomplete = "The archive cannot be read past " + _entries[^1].Name + ", it ends early or is damaged there (" + exception.Message + ")";
                        break;
                    }

                    if (++count > limits.MaxEntries)
                    {
                        throw new ArchiveLimitExceededException($"The archive has more than {limits.MaxEntries} entries.");
                    }

                    if (archiveEntry.IsEncrypted)
                    {
                        throw new ArchiveEncryptedException("The archive contains encrypted entries.");
                    }

                    var name = archiveEntry.Key;
                    if (archiveEntry.IsDirectory || string.IsNullOrEmpty(name) || name.Length > limits.MaxEntryNameLength)
                    {
                        continue;
                    }

                    // TAR has no checksum and RAR5 may store another one: SharpCompress reports 0 then
                    var crc = archiveEntry.Crc is > 0 and <= uint.MaxValue && archiveEntry.Size > 0 ? (uint?)(uint)archiveEntry.Crc : null;
                    var entry = new ComicArchiveEntry(_entries.Count, name, Math.Max(0, archiveEntry.Size), crc);
                    _entries.Add(entry);
                    _archiveEntries.Add(archiveEntry);
                    _byName.TryAdd(name, entry);
                }

                return true;
            });
        }
        catch
        {
            _archive?.Dispose();
            if (!leaveOpen)
            {
                _file.Dispose();
            }
            throw;
        }
    }

    public ComicContainer Container { get; }

    public bool IsSolid { get; private set; }

    public string? Incomplete { get; private set; }

    public IReadOnlyList<ComicArchiveEntry> Entries => _entries;

    public ComicArchiveEntry? FindEntry(string name) => _byName.GetValueOrDefault(name);

    public Stream OpenEntry(ComicArchiveEntry entry)
    {
        var archiveEntry = GetArchiveEntry(entry);
        CheckDeclared(entry, archiveEntry);
        return Map(() =>
        {
            if (!IsSolid)
            {
                // RAR decompresses the whole entry here (SharpCompress' RarStream), so its decoder crashes surface here
                return Map(() => new LimitedReadStream(Entry(archiveEntry.OpenEntryStream()), _limits.MaxEntrySize, entry.Size), onlySharpCompress: true);
            }

            // Solid: decompress sequentially up to the entry; the reader lives as long as the returned stream
            var reader = _archive.ExtractAllEntries();
            try
            {
                var position = -1;
                while (MoveToNextEntry(reader))
                {
                    if (reader.Entry.IsDirectory || string.IsNullOrEmpty(reader.Entry.Key) || reader.Entry.Key.Length > _limits.MaxEntryNameLength)
                    {
                        continue;
                    }

                    position++;
                    if (position == entry.Index && reader.Entry.Key == entry.Name)
                    {
                        return new LimitedReadStream(Entry(reader.OpenEntryStream()), _limits.MaxEntrySize, entry.Size, reader);
                    }
                }

                throw new ArchiveException("The entry was not found in the solid archive.");
            }
            catch
            {
                reader.Dispose();
                throw;
            }
        });
    }

    public void ReadEntriesUntil(Func<ComicArchiveEntry, bool> predicate, Func<ComicArchiveEntry, Stream, bool> visitor, CancellationToken cancellationToken = default)
    {
        if (!IsSolid)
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
                catch (ArchiveException exception) when (exception is not ArchiveEncryptedException and not ArchiveMultiVolumeException
                                                             and not ArchiveLimitExceededException)
                {
                    // Non-solid: every entry is decompressed on its own, so one that fails costs that entry, not the visit
                    stream = new FailedEntryStream(exception);
                }
                using (stream)
                {
                    if (!Map(() => visitor(entry, stream)))
                    {
                        return;
                    }
                }
            }

            return;
        }

        var damagedAt = Map(() =>
        {
            using var reader = _archive.ExtractAllEntries();
            var position = -1;
            // past the last listed entry a cut-off archive has only the broken tail left
            while (position < _entries.Count - 1 && MoveToNextEntry(reader))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reader.Entry.IsDirectory || string.IsNullOrEmpty(reader.Entry.Key) || reader.Entry.Key.Length > _limits.MaxEntryNameLength)
                {
                    continue;
                }

                position++;
                if (position >= _entries.Count)
                {
                    break;
                }

                var entry = _entries[position];
                if (reader.Entry.Key != entry.Name)
                {
                    throw new ArchiveException("The solid archive's entries changed while reading it.");
                }

                if (!predicate(entry))
                {
                    continue;
                }

                CheckDeclared(entry, _archiveEntries[position]);
                using (var stream = new LimitedReadStream(Entry(reader.OpenEntryStream()), _limits.MaxEntrySize, entry.Size))
                {
                    if (!visitor(entry, stream))
                    {
                        break;
                    }
                }
                if (reader.Cancelled)
                {
                    // the visitor handled a damaged entry; SharpCompress (0.51 on) ends the pass of a solid archive there
                    return position;
                }
            }

            return -1;
        });
        if (damagedAt >= 0 && damagedAt < _entries.Count - 1)
        {
            ReadEntriesAfterDamage(damagedAt + 1, predicate, visitor, cancellationToken);
        }
    }

    /// <summary>
    /// The entries from index <paramref name="start"/> on of a solid archive with a damaged entry before them. In a RAR most of them are
    /// whole: they need the damaged entry's data only where they repeat some of it, and their own checksums tell. So a second pass
    /// decompresses the entries one by one, over the damaged ones. In any other format the rest cannot be read.
    /// </summary>
    private void ReadEntriesAfterDamage(int start, Func<ComicArchiveEntry, bool> predicate, Func<ComicArchiveEntry, Stream, bool> visitor,
        CancellationToken cancellationToken)
    {
        if (Container != ComicContainer.Rar)
        {
            foreach (var entry in _entries.Skip(start).Where(predicate))
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var failed = new FailedEntryStream(new ArchiveException("The entry cannot be read: the solid archive is damaged before it."));
                if (!visitor(entry, failed))
                {
                    return;
                }
            }
            return;
        }

        // an archive of its own: its decoder starts afresh and goes from entry to entry
        _file.Position = 0;
        using var archive = Map(() => Open(_file, Container));
        var archiveEntries = Map(() => archive.Entries
            .Where(e => !e.IsDirectory && !string.IsNullOrEmpty(e.Key) && e.Key.Length <= _limits.MaxEntryNameLength)
            .Take(_entries.Count).ToList());
        for (var position = 0; position < archiveEntries.Count; position++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = _entries[position];
            var wanted = position >= start && predicate(entry);
            if (wanted)
            {
                CheckDeclared(entry, archiveEntries[position]);
            }

            SharpCompressEntryStream stream;
            try
            {
                stream = Map(() => Entry(archiveEntries[position].OpenEntryStream()), onlySharpCompress: true);
            }
            catch (ArchiveException exception)
            {
                using var failed = new FailedEntryStream(exception);
                if (wanted && !visitor(entry, failed))
                {
                    return;
                }
                continue;
            }
            using (stream)
            {
                if (wanted)
                {
                    // not disposed here: the rest of the entry is read below
                    if (!visitor(entry, new LimitedReadStream(stream, _limits.MaxEntrySize, entry.Size)))
                    {
                        return;
                    }
                }
                if (!stream.Failed)
                {
                    try
                    {
                        // the next entry continues where this one ends
                        stream.CopyTo(Stream.Null);
                    }
                    catch (ArchiveException) when (!wanted)
                    {
                    }
                }
            }
        }
    }

    public void Dispose()
    {
        _archive.Dispose();
        if (!_leaveOpen)
        {
            _file.Dispose();
        }
    }

    private void CheckDeclared(ComicArchiveEntry entry, IArchiveEntry archiveEntry)
    {
        if (entry.Size > _limits.MaxEntrySize)
        {
            throw new ArchiveLimitExceededException($"The entry declares {entry.Size} bytes, more than the limit of {_limits.MaxEntrySize}.");
        }

        if (archiveEntry.IsEncrypted)
        {
            throw new ArchiveEncryptedException("The archive entry is encrypted.");
        }
    }

    private IArchiveEntry GetArchiveEntry(ComicArchiveEntry entry)
    {
        if ((uint)entry.Index >= (uint)_entries.Count || _entries[entry.Index] != entry)
        {
            throw new ArgumentException("The entry does not belong to this archive.", nameof(entry));
        }

        return _archiveEntries[entry.Index];
    }

    private SharpCompressEntryStream Entry(Stream stream) => new(stream, synchronous: IsSolid || Container == ComicContainer.SevenZip);

    // decompresses what was not read of the entry before
    private static bool MoveToNextEntry(IReader reader) => Map(reader.MoveToNextEntry, onlySharpCompress: true);

    /// <summary>
    /// True for the reader errors of an archive whose file ends too early (SharpCompress seeks to the next header past the end), not
    /// for encryption or multi-volume archives, which stay errors of the whole archive
    /// </summary>
    private static bool IsCutOff(Exception exception) =>
        exception is EndOfStreamException
        || exception is SharpCompressException and not CryptographicException and not MultiVolumeExtractionException
            and not MultipartStreamRequiredException;

    private static IArchive Open(Stream file, ComicContainer container)
    {
        var options = new ReaderOptions { LeaveStreamOpen = true };
        return container switch
        {
            ComicContainer.Rar => RarArchive.OpenArchive(file, options),
            ComicContainer.SevenZip => SevenZipArchive.OpenArchive(file, options),
            ComicContainer.Tar => TarArchive.OpenArchive(file, options),
            _ => throw new ArgumentOutOfRangeException(nameof(container), container, "Not a SharpCompress archive format."),
        };
    }

    /// <summary>
    /// Runs an archive operation, translating SharpCompress exceptions into <see cref="ArchiveException"/>s. With
    /// <paramref name="onlySharpCompress"/> (no code of ours runs inside) index, null and not-supported errors are the decompressor's too.
    /// </summary>
    private static T Map<T>(Func<T> operation, bool onlySharpCompress = false)
    {
        try
        {
            return operation();
        }
        catch (Exception exception) when (Translate(exception, onlySharpCompress) is { } translated)
        {
            throw translated;
        }
    }

    /// <summary>
    /// The <see cref="ArchiveException"/> a SharpCompress exception stands for, also one thrown while an entry is read
    /// (<see cref="SharpCompressEntryStream"/>); null for any other exception. <paramref name="onlySharpCompress"/>: see <see cref="Map"/>.
    /// </summary>
    internal static ArchiveException? Translate(Exception exception, bool onlySharpCompress) => exception switch
    {
        CryptographicException => new ArchiveEncryptedException("The archive is encrypted.", exception),
        MultiVolumeExtractionException or MultipartStreamRequiredException => new ArchiveMultiVolumeException("Multi-volume archives are not supported."),
        SharpCompressException => new ArchiveException("The archive could not be read: " + exception.Message, exception),
        // A decompressor crash inside SharpCompress on bytes it does not expect (seen: RAR 2.9 filter code at the end of its
        // 32 KiB input buffer, in files unrar reads fine, https://github.com/adamhathcock/sharpcompress/issues/1536). The entry cannot be read by this server
        IndexOutOfRangeException or ArgumentOutOfRangeException or NullReferenceException when onlySharpCompress =>
            new ArchiveException($"SharpCompress failed to decompress the entry ({exception.GetType().Name}: {exception.Message})", exception),
        // a compression the library does not know, or a damaged RAR filter that looks like one ("Custom RAR VM filters are not supported")
        NotSupportedException when onlySharpCompress => new ArchiveException("The archive could not be read: " + exception.Message, exception),
        // an entry that ends too early is damage too, unlike the other I/O errors (the disk, the network), which stay what they are
        EndOfStreamException when onlySharpCompress => new ArchiveException("The archive could not be read: " + exception.Message, exception),
        _ => null,
    };
}
