using StripWolf.Formats.Archives;
using StripWolf.Formats.Containers;

namespace StripWolf.Archives;

/// <summary>
/// Opens comic archives (ZIP, RAR 4 and 5, 7-Zip, TAR; an EPUB as the ZIP it is) the way StripWolf Server reads them: the format
/// from the content, bounded by <see cref="ArchiveLimits"/>, damaged files read as far as they go (one broken entry costs that
/// entry, a RAR cut off at the end keeps its complete entries, old RAR 2.x archives with a header comment open), and every failure
/// an <see cref="ArchiveException"/> with a reason.
/// </summary>
public static class ComicArchive
{
    /// <summary>
    /// Opens a comic archive. The format is detected from the content (<see cref="ComicContainerDetector"/>) unless given; pass a
    /// format detected earlier to skip the detection read.
    /// The file stays open until the archive is disposed.
    /// </summary>
    /// <exception cref="NotSupportedException">The file is not an archive (a PDF, a standalone ACBF document or unknown).</exception>
    /// <exception cref="ArchiveLimitExceededException">The archive has too many entries.</exception>
    /// <exception cref="ArchiveEncryptedException">The archive is encrypted.</exception>
    /// <exception cref="ArchiveMultiVolumeException">The archive is a volume of a multi-volume set.</exception>
    /// <exception cref="ArchiveException">The archive is damaged (base of the exceptions above).</exception>
    /// <exception cref="InvalidDataException">The ZIP archive is damaged (thrown by <see cref="System.IO.Compression.ZipArchive"/>).</exception>
    public static IComicArchive Open(string path, ArchiveLimits? limits = null, ComicContainer? container = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        limits ??= ArchiveLimits.Default;
        var actual = container ?? ComicContainerDetector.Detect(path)?.Container
            ?? throw new NotSupportedException("The file is not a supported archive.");
        if (!CanOpen(actual))
        {
            throw new NotSupportedException($"{actual} files are not archives.");
        }

        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 16 * 1024, FileOptions.RandomAccess);
        return Create(file, leaveOpen: false, actual, limits);
    }

    /// <summary>
    /// Opens a comic archive from a readable, seekable stream that starts with the archive (a file opened another way, such as an
    /// Android content URI, or a download kept in memory). Like <see cref="Open(string, ArchiveLimits?, ComicContainer?)"/>
    /// otherwise; the stream must stay usable as long as the archive is.
    /// </summary>
    /// <param name="leaveOpen">Whether disposing the archive leaves <paramref name="stream"/> open.</param>
    /// <exception cref="ArgumentException">The stream cannot read or seek.</exception>
    public static IComicArchive Open(Stream stream, bool leaveOpen = false, ArchiveLimits? limits = null, ComicContainer? container = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead || !stream.CanSeek)
        {
            throw new ArgumentException("The stream must be readable and seekable.", nameof(stream));
        }

        limits ??= ArchiveLimits.Default;
        stream.Position = 0;
        var actual = container ?? ComicContainerDetector.Detect(stream)?.Container
            ?? throw new NotSupportedException("The stream is not a supported archive.");
        if (!CanOpen(actual))
        {
            throw new NotSupportedException($"{actual} files are not archives.");
        }

        return Create(stream, leaveOpen, actual, limits);
    }

    private static IComicArchive Create(Stream file, bool leaveOpen, ComicContainer container, ArchiveLimits limits) => container switch
    {
        // An EPUB is a ZIP container: opening it lists its files
        ComicContainer.Zip or ComicContainer.Epub => new ZipComicArchive(file, leaveOpen, container, limits),
        _ => new SharpCompressComicArchive(file, leaveOpen, container, limits),
    };

    /// <summary>True for the containers the <c>Open</c> methods read.</summary>
    public static bool CanOpen(ComicContainer container) =>
        container is ComicContainer.Zip or ComicContainer.Epub or ComicContainer.Rar or ComicContainer.SevenZip or ComicContainer.Tar;
}
