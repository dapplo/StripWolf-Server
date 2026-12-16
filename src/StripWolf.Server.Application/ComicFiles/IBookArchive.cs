using StripWolf.Server.Application.ComicFiles;

namespace StripWolf.Server.Application.ComicFiles;

/// <summary>
/// A comic archive opened from a file (ZIP, RAR, 7-Zip or TAR), listing its file entries and reading them as streams.
/// <para>
/// <b>Not thread-safe</b>: an instance and the streams it returns share one file handle and decoder state. Use it from one
/// thread at a time and read one entry stream at a time (dispose it before opening the next). The host serializes access
/// per archive (e.g. an LRU of open archives with a lock per entry).
/// </para>
/// <para>
/// Entry names are untrusted and never touch the file system. Bounds from <see cref="ArchiveLimits"/>: the entry count is
/// checked when opening, the entry size when reading (streams throw <see cref="ArchiveLimitExceededException"/>).
/// </para>
/// </summary>
public interface IBookArchive : IDisposable
{
    /// <summary>The archive format.</summary>
    BookFormat Format { get; }

    /// <summary>
    /// True for solid RAR/7-Zip archives: an entry can only be decompressed after all entries before it, so
    /// <see cref="OpenEntry"/> is O(entries before it); prefer <see cref="ReadEntries"/> to visit many entries.
    /// </summary>
    bool IsSolid { get; }

    /// <summary>The file entries (folders excluded), in archive (physical) order.</summary>
    IReadOnlyList<BookArchiveEntry> Entries { get; }

    /// <summary>
    /// Why the listing stopped before the end of the archive (a file cut off during a download or copy: its last entries are
    /// missing), or null when the whole archive was listed. <see cref="Entries"/> then holds only the complete entries before it.
    /// </summary>
    string? Incomplete => null;

    /// <summary>Finds the first file entry with exactly this name (ordinal comparison), or null.</summary>
    BookArchiveEntry? FindEntry(string name);

    /// <summary>
    /// Opens an entry for reading. The stream is forward-only and throws <see cref="ArchiveLimitExceededException"/> past
    /// <see cref="ArchiveLimits.MaxEntrySize"/>. Dispose it before using the archive again.
    /// </summary>
    /// <exception cref="ArchiveLimitExceededException">The declared size exceeds the limit.</exception>
    Stream OpenEntry(BookArchiveEntry entry);

    /// <summary>
    /// Visits the entries selected by <paramref name="predicate"/> in archive order, each with a stream that is only valid during
    /// the callback (the visitor need not read it to the end). Efficient for solid archives (one sequential pass).
    /// </summary>
    void ReadEntries(Func<BookArchiveEntry, bool> predicate, Action<BookArchiveEntry, Stream> visitor, CancellationToken cancellationToken = default);
}
