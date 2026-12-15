namespace StripWolf.Server.Application.ComicFiles;

/// <summary>
/// A file entry of a book archive. <see cref="Name"/> is untrusted text from the archive: it is an identifier for lookups and
/// display only and must never be used as a file-system path.
/// </summary>
/// <param name="Index">Position among the file entries, in archive (physical) order; identifies the entry even when names repeat.</param>
/// <param name="Name">The entry name as stored in the archive (folders separated by '/' or '\').</param>
/// <param name="Size">The uncompressed size declared by the archive header (untrusted; reading enforces the limit regardless).</param>
/// <param name="Crc32">
/// The CRC-32 of the uncompressed content as the archive header declares it (ZIP, RAR, 7-Zip; untrusted), null when the format
/// stores none (TAR, ACBF, RAR5 entries with another checksum). Free to read: it comes with the entry list, so repeated pages can be
/// found without reading them (docs/architecture.md, "Repeated pages").
/// </param>
public sealed record BookArchiveEntry(int Index, string Name, long Size, uint? Crc32 = null);

/// <summary>Bounds applied when opening and reading archives (zip-bomb guards).</summary>
public sealed class ArchiveLimits
{
    /// <summary>The defaults: 20 000 entries, 200 MB per entry, 1 024 characters per entry name.</summary>
    public static ArchiveLimits Default { get; } = new();

    /// <summary>Archives with more entries (files and folders) are refused.</summary>
    public int MaxEntries { get; init; } = 20_000;

    /// <summary>
    /// A single entry may not be larger than this when read: refused up front when the header declares more, and stopped while
    /// reading when the data turns out larger than this (a lying header).
    /// </summary>
    public long MaxEntrySize { get; init; } = 200L * 1024 * 1024;

    /// <summary>Entries with longer names are ignored.</summary>
    public int MaxEntryNameLength { get; init; } = 1024;
}

/// <summary>An archive cannot be read: damaged, refused by a limit, encrypted or multi-volume.</summary>
public class ArchiveException(string message, Exception? innerException = null) : IOException(message, innerException);

/// <summary>An archive exceeded one of the <see cref="ArchiveLimits"/>.</summary>
public sealed class ArchiveLimitExceededException(string message) : ArchiveException(message);

/// <summary>The archive (or an entry) is encrypted, which is not supported.</summary>
public sealed class ArchiveEncryptedException(string message, Exception? innerException = null) : ArchiveException(message, innerException);

/// <summary>The archive is one volume of a multi-volume set, which is not supported.</summary>
public sealed class ArchiveMultiVolumeException(string message) : ArchiveException(message);
