using StripWolf.Formats.Containers;

namespace StripWolf.Formats.Archives;

/// <summary>
/// A comic archive opened from a file (ZIP, RAR, 7-Zip, TAR or a standalone ACBF), listing its file entries and reading them as
/// streams. The readers themselves are in the package Dapplo.StripWolf.Archives (<c>StripWolf.Archives.ComicArchive.Open</c>); this
/// package only holds what a caller needs to use one, so code that reads pages does not depend on the decompressors.
/// <para>
/// <b>Not thread-safe</b>: an instance and the streams it returns share one file handle and decoder state. Use it from one
/// thread at a time and read one entry stream at a time (dispose it before opening the next).
/// </para>
/// <para>
/// Entry names are untrusted and never touch the file system. Bounds from <see cref="ArchiveLimits"/>: the entry count is
/// checked when opening, the entry size when reading (streams throw <see cref="ArchiveLimitExceededException"/>).
/// </para>
/// </summary>
public interface IComicArchive : IDisposable
{
    /// <summary>The container format (<see cref="ComicContainer.Epub"/> for an EPUB opened as an archive).</summary>
    ComicContainer Container { get; }

    /// <summary>
    /// True for solid RAR/7-Zip archives: an entry can only be decompressed after all entries before it, so
    /// <see cref="OpenEntry"/> is O(entries before it); prefer <see cref="ReadEntries"/> to visit many entries.
    /// </summary>
    bool IsSolid { get; }

    /// <summary>The file entries (folders excluded), in archive (physical) order.</summary>
    IReadOnlyList<ComicArchiveEntry> Entries { get; }

    /// <summary>
    /// Why the listing stopped before the end of the archive (a file cut off during a download or copy: its last entries are
    /// missing), or null when the whole archive was listed. <see cref="Entries"/> then holds only the complete entries before it.
    /// </summary>
    string? Incomplete => null;

    /// <summary>Finds the first file entry with exactly this name (ordinal comparison), or null.</summary>
    ComicArchiveEntry? FindEntry(string name);

    /// <summary>
    /// Opens an entry for reading. The stream is forward-only and throws <see cref="ArchiveLimitExceededException"/> past
    /// <see cref="ArchiveLimits.MaxEntrySize"/>. Dispose it before using the archive again.
    /// </summary>
    /// <exception cref="ArchiveLimitExceededException">The declared size exceeds the limit.</exception>
    /// <exception cref="ArchiveException">The entry cannot be decompressed.</exception>
    Stream OpenEntry(ComicArchiveEntry entry);

    /// <summary>
    /// Visits the entries selected by <paramref name="predicate"/> in archive order, each with a stream that is only valid during
    /// the callback (the visitor need not read it to the end). Efficient for solid archives (one sequential pass). In a non-solid
    /// archive an entry that cannot be decompressed gets a <see cref="FailedEntryStream"/>, so it costs that entry, not the visit.
    /// </summary>
    void ReadEntries(Func<ComicArchiveEntry, bool> predicate, Action<ComicArchiveEntry, Stream> visitor, CancellationToken cancellationToken = default) =>
        ReadEntriesUntil(predicate, (entry, stream) =>
        {
            visitor(entry, stream);
            return true;
        }, cancellationToken);

    /// <summary>
    /// Like <see cref="ReadEntries"/>, but stops as soon as <paramref name="visitor"/> returns false: a solid archive is then not
    /// decompressed any further (a reader that wants a page and the few after it).
    /// </summary>
    void ReadEntriesUntil(Func<ComicArchiveEntry, bool> predicate, Func<ComicArchiveEntry, Stream, bool> visitor, CancellationToken cancellationToken = default);
}
